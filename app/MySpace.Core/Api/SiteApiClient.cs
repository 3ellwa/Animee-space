using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using MySpace.Core.Data;
using MySpace.Core.Models;
using MySpace.Core.Sites;

namespace MySpace.Core.Api;

/// <summary>An answer, and whether it is an older saved copy shown because the network failed.</summary>
public sealed record ApiResult<T>(T Value, bool IsStale, DateTimeOffset FetchedAt);

/// <summary>A request the service answered with an error, or that never got an answer.</summary>
public sealed class ApiException(string message, HttpStatusCode? status = null, Exception? inner = null)
    : Exception(message, inner)
{
    public HttpStatusCode? Status { get; } = status;

    /// <summary>No answer at all (offline, DNS, timeout), as opposed to an error answer.</summary>
    public bool IsNetworkFailure => Status is null;
}

/// <summary>
/// The catalogue API of one site (animee, cinemee or mangee). Every site exposes the same routes
/// (functions/api/[[path]].js); this client adds disk caching, limited retries and offline fallback.
/// One client per site, so a failing site never affects the others.
/// </summary>
public sealed class SiteApiClient
{
    // How long a saved answer counts as fresh. Mirrors the Worker's own edge cache lifetimes.
    private static readonly TimeSpan ListTtl = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan SearchTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan TitleTtl = TimeSpan.FromHours(1);
    private static readonly TimeSpan EpisodesTtl = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan ChaptersTtl = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan PagesTtl = TimeSpan.FromMinutes(4);
    private static readonly TimeSpan DayTtl = TimeSpan.FromDays(1);

    private const int MaxAttempts = 3;

    private readonly HttpClient _http;
    private readonly ResponseCache _cache;
    private readonly Func<int, TimeSpan> _backoff;

    public SiteApiClient(SiteInfo site, HttpClient http, ResponseCache cache, Func<int, TimeSpan>? backoff = null)
    {
        Site = site;
        _http = http;
        _cache = cache;
        _backoff = backoff ?? (attempt => TimeSpan.FromMilliseconds(400 * Math.Pow(3, attempt - 1)));
    }

    public SiteInfo Site { get; }

    public Task<ApiResult<TitleList>> GetListAsync(string name, int limit = 24, CancellationToken ct = default)
        => GetTitlesAsync($"api/list/{Uri.EscapeDataString(name)}?limit={limit}", ListTtl, ct);

    public Task<ApiResult<TitleList>> GetHomeAsync(CancellationToken ct = default)
        => GetTitlesAsync("api/home", ListTtl, ct);

    public Task<ApiResult<TitleList>> SearchAsync(SearchQuery query, CancellationToken ct = default)
        => GetTitlesAsync("api/search?" + query.ToQueryString(), SearchTtl, ct);

    /// <summary>One weekday's airing schedule ("monday" … "sunday"). Anime and TV only.</summary>
    public Task<ApiResult<TitleList>> GetScheduleAsync(string day, CancellationToken ct = default)
        => GetTitlesAsync($"api/schedule?day={Uri.EscapeDataString(day)}", ListTtl, ct);

    public async Task<ApiResult<Title>> GetTitleAsync(string id, CancellationToken ct = default)
    {
        var result = await GetAsync($"api/anime/{ValidId(id)}", TitleTtl, ApiJson.Default.Title, ct).ConfigureAwait(false);
        Normalize(result.Value);
        return result;
    }

    /// <summary>Whether episode <paramref name="episode"/> plays yet (sub / dub). Never from the saved copies.</summary>
    public async Task<Availability> GetAvailabilityAsync(string id, int episode, CancellationToken ct = default)
    {
        var body = await FetchAsync($"api/anime/{ValidId(id)}/available?ep={episode}", ct).ConfigureAwait(false);
        return TryParse(body, ApiJson.Default.Availability, out var value)
            ? value
            : throw new ApiException($"{Site.Name} sent an answer the app couldn't read.");
    }

    public Task<ApiResult<EpisodeList>> GetEpisodesAsync(string id, CancellationToken ct = default)
        => GetAsync($"api/anime/{ValidId(id)}/episodes", Site.IsReading ? ChaptersTtl : EpisodesTtl, ApiJson.Default.EpisodeList, ct);

    public async Task<ApiResult<SeasonList>> GetSeasonsAsync(string id, CancellationToken ct = default)
    {
        var result = await GetAsync($"api/anime/{ValidId(id)}/seasons", DayTtl, ApiJson.Default.SeasonList, ct).ConfigureAwait(false);
        foreach (var season in result.Value.Seasons) season.Cover = Absolute(season.Cover);
        return result;
    }

    public async Task<ApiResult<Extras>> GetExtrasAsync(string id, CancellationToken ct = default)
    {
        var result = await GetAsync($"api/anime/{ValidId(id)}/extras", TitleTtl, ApiJson.Default.Extras, ct).ConfigureAwait(false);
        foreach (var title in result.Value.Recommendations) Normalize(title);
        foreach (var person in result.Value.Characters)
        {
            person.Image = Absolute(person.Image);
            if (person.VoiceActor is not null) person.VoiceActor.Image = Absolute(person.VoiceActor.Image);
        }
        return result;
    }

    public async Task<ApiResult<GenreList>> GetGenresAsync(CancellationToken ct = default)
        => await GetAsync("api/genres", DayTtl, ApiJson.Default.GenreList, ct).ConfigureAwait(false);

    /// <summary>
    /// mangee: one chapter's pages, as absolute image addresses on the Worker's proxy.
    /// <paramref name="fullQuality"/>: the original images instead of MangaDex's smaller "data saver" ones.
    /// <paramref name="fresh"/>: skip the saved copy (its page addresses expire after about 15 minutes).
    /// </summary>
    public async Task<ApiResult<ChapterPages>> GetChapterPagesAsync(string episodeId, bool fullQuality = false, bool fresh = false, CancellationToken ct = default)
    {
        if (!Site.IsReading) throw new InvalidOperationException("Only mangee has chapter pages.");
        if (!System.Text.RegularExpressions.Regex.IsMatch(episodeId, @"^\d{1,12}:\d{1,4}$"))
            throw new ArgumentException("Not a chapter reference.", nameof(episodeId));
        var result = await GetAsync($"api/episode/{Uri.EscapeDataString(episodeId)}/pages?quality={(fullQuality ? "data" : "data-saver")}",
            fresh ? TimeSpan.Zero : PagesTtl, ApiJson.Default.ChapterPages, ct).ConfigureAwait(false);
        result.Value.Pages = result.Value.Pages.Select(Absolute).OfType<string>().ToList();
        return result;
    }

    /// <summary>
    /// A server's web player for one episode, as the site resolves it (cinemee turns its straight-through
    /// episode numbers into season and episode for each server). Never saved: some servers' addresses
    /// are made per visit. Only the page address comes from the site; the video plays from the server.
    /// </summary>
    public async Task<(Uri Page, Uri Origin)> GetEmbedAsync(string id, int episode, string server, bool dub, CancellationToken ct = default)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(server ?? "", "^[a-z0-9][a-z0-9_-]{0,39}$")) throw new ArgumentException("Not a server id.", nameof(server));
        if (episode is < 1 or > 5000) throw new ArgumentOutOfRangeException(nameof(episode));
        var body = await FetchAsync($"api/episode/{ValidId(id)}:{episode}/sources?server={server}&category={(dub ? "dub" : "sub")}", ct).ConfigureAwait(false);
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.TryGetProperty("embedUrl", out var page) && page.ValueKind == JsonValueKind.String
                && Uri.TryCreate(page.GetString(), UriKind.Absolute, out var pageUri) && pageUri.Scheme == Uri.UriSchemeHttps)
                return (pageUri, new Uri(pageUri.GetLeftPart(UriPartial.Authority)));
        }
        catch (JsonException) { /* unreadable: below */ }
        throw new ApiException($"{Site.Name} sent no player for this episode.");
    }

    private async Task<ApiResult<TitleList>> GetTitlesAsync(string path, TimeSpan ttl, CancellationToken ct)
    {
        var result = await GetAsync(path, ttl, ApiJson.Default.TitleList, ct).ConfigureAwait(false);
        foreach (var title in result.Value.Results) Normalize(title);
        foreach (var title in result.Value.Recent ?? []) Normalize(title);
        return result;
    }

    /// <summary>
    /// Fresh saved copy → used as is. Otherwise the network (with retries); if that fails, the last
    /// saved copy marked stale; if there is none, the error.
    /// </summary>
    private async Task<ApiResult<T>> GetAsync<T>(string path, TimeSpan ttl, JsonTypeInfo<T> type, CancellationToken ct)
    {
        var key = $"{Site.Name}:{path}";
        var saved = await _cache.GetAsync(key, ct).ConfigureAwait(false);
        if (saved is not null && saved.Age(_cache.Now) < ttl && TryParse(saved.Body, type, out var fresh))
            return new ApiResult<T>(fresh, false, saved.FetchedAt);

        try
        {
            var body = await FetchAsync(path, ct).ConfigureAwait(false);
            if (!TryParse(body, type, out var value))
                throw new ApiException($"{Site.Name} sent an answer the app couldn't read.");
            await _cache.PutAsync(key, body, ct).ConfigureAwait(false);
            return new ApiResult<T>(value, false, _cache.Now);
        }
        catch (ApiException error) when (error.IsNetworkFailure || (int?)error.Status >= 500)
        {
            if (saved is not null && TryParse(saved.Body, type, out var stale))
                return new ApiResult<T>(stale, true, saved.FetchedAt);
            throw;
        }
    }

    private async Task<string> FetchAsync(string path, CancellationToken ct)
    {
        var uri = new Uri(Site.Host, path);
        for (var attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            HttpResponseMessage response;
            try
            {
                response = await _http.GetAsync(uri, ct).ConfigureAwait(false);
            }
            catch (Exception error) when (error is HttpRequestException || (error is TaskCanceledException && !ct.IsCancellationRequested))
            {
                if (attempt < MaxAttempts) { await Task.Delay(_backoff(attempt), ct).ConfigureAwait(false); continue; }
                var what = error is TaskCanceledException ? "didn't answer in time" : "couldn't be reached";
                throw new ApiException($"{Site.Name} {what}. Check your connection.", null, error);
            }

            using (response)
            {
                var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (response.IsSuccessStatusCode) return body;

                var status = (int)response.StatusCode;
                var retryable = status >= 500 || status == 429;
                if (retryable && attempt < MaxAttempts)
                {
                    var wait = _backoff(attempt);
                    if (response.Headers.RetryAfter?.Delta is { } hint && hint < TimeSpan.FromSeconds(5)) wait = hint;
                    await Task.Delay(wait, ct).ConfigureAwait(false);
                    continue;
                }
                throw new ApiException(ErrorMessage(body) ?? $"{Site.Name} answered with an error ({status}).", response.StatusCode);
            }
        }
    }

    private static string? ErrorMessage(string body)
    {
        try { return JsonSerializer.Deserialize(body, ApiJson.Default.ApiError)?.Error; }
        catch (JsonException) { return null; }
    }

    private static bool TryParse<T>(string body, JsonTypeInfo<T> type, out T value)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize(body, type);
            if (parsed is not null) { value = parsed; return true; }
        }
        catch (JsonException) { /* not valid for this type: treated as unreadable */ }
        value = default!;
        return false;
    }

    /// <summary>Ids are plain numbers on every site; anything else never reaches the network.</summary>
    private static string ValidId(string id)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(id ?? "", @"^\d{1,12}$"))
            throw new ArgumentException("Not a title id.", nameof(id));
        return id!;
    }

    /// <summary>Marks the site and makes image addresses absolute (mangee sends "/api/mdimg?…").</summary>
    private void Normalize(Title title)
    {
        title.Site = Site.Site;
        title.Cover = Absolute(title.Cover);
        title.Banner = Absolute(title.Banner);
        foreach (var related in title.Relations) Normalize(related);
    }

    /// <summary>
    /// An image address: only https, or a path on this site's own host; anything else is dropped.
    /// MyAnimeList's WebP pictures (the site's fallback covers) left posters blank in the app, so
    /// they're swapped for the JPEG the same server keeps next to each one.
    /// </summary>
    internal string? Absolute(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;
        if (!Uri.TryCreate(Site.Host, address, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
        if (uri.Host.Equals("cdn.myanimelist.net", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
            return new UriBuilder(uri) { Path = uri.AbsolutePath[..^".webp".Length] + ".jpg" }.Uri.ToString();
        return uri.ToString();
    }
}
