using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MySpace.Core.Playback;

/// <summary>
/// KickAssAnime (kaa.lt), played natively. One stream per episode carries Japanese and English
/// audio plus subtitle files; the video host (krussdomi.com) only answers requests that say they
/// come from its player, so the app sends that Origin itself. Used by the desktop app only.
/// </summary>
public sealed partial class KickAssAnimeSource(HttpClient http, IMatchCache cache) : IEpisodeSource
{
    private static readonly Uri Api = new("https://kaa.lt/api/");
    private const string PlayerHost = "krussdomi.com";
    private const string Dub = "en-US", Sub = "ja-JP";

    public string Id => "kickassanime";
    public string Name => "Sora";
    public bool OffersDub => true;

    /// <summary>Headers the video and subtitle host expects.</summary>
    public static IReadOnlyDictionary<string, string> StreamHeaders { get; } = new Dictionary<string, string>
    {
        ["Origin"] = "https://krussdomi.com",
        ["Referer"] = "https://krussdomi.com/",
    };

    public async Task<PlaybackStream> GetStreamAsync(AnimeTitle title, int episode, bool dub, CancellationToken ct = default)
    {
        if (episode < 1) throw new PlaybackException("Invalid episode number.");
        var slug = await FindShowAsync(title, ct).ConfigureAwait(false);
        var languages = await GetLanguagesAsync(slug, ct).ConfigureAwait(false);
        var hasDub = languages.Contains(Dub);
        if (dub && !hasDub) throw new PlaybackException("There's no English dub of this title here.");

        // The same stream serves both languages; look the episode up in the language asked for first.
        string[] order = dub ? [Dub, Sub] : [Sub, Dub];
        string? episodeSlug = null, foundIn = null;
        foreach (var lang in order.Where(languages.Contains))
        {
            episodeSlug = await FindEpisodeAsync(slug, episode, lang, ct).ConfigureAwait(false);
            if (episodeSlug is not null) { foundIn = lang; break; }
        }
        if (episodeSlug is null) throw new PlaybackException($"Episode {episode} isn't available here yet.");
        if (dub && foundIn != Dub) throw new PlaybackException($"Episode {episode} isn't dubbed yet.");

        var detail = await GetJsonAsync($"show/{slug}/episode/ep-{episode}-{episodeSlug}", ct).ConfigureAwait(false);
        var player = (detail["servers"] as JsonArray ?? [])
            .Select(s => Uri.TryCreate((string?)s?["src"], UriKind.Absolute, out var u) ? u : null)
            .FirstOrDefault(u => u is not null && u.Scheme == Uri.UriSchemeHttps && (u.Host == PlayerHost || u.Host.EndsWith("." + PlayerHost, StringComparison.Ordinal)))
            ?? throw new PlaybackException("This episode has no playable server here.");

        var props = await GetPlayerPropsAsync(player, ct).ConfigureAwait(false);
        var manifest = HostUrl((string?)props["manifest"]) ?? throw new PlaybackException("The video host sent no stream for this episode.");
        var subtitles = (props["subtitles"] as JsonArray ?? [])
            .Select(s => HostUrl((string?)s?["src"]) is { } u
                ? new SubtitleTrack(((string?)s!["name"] ?? "Subtitles").Trim(), ((string?)s["language"] ?? "und").Trim(), u)
                : null)
            .OfType<SubtitleTrack>()
            .ToList();

        return new PlaybackStream(Name, episode, manifest, StreamHeaders, subtitles, [], HasDubAudio: foundIn == Dub);
    }

    /// <summary>
    /// An https address on the video host, or null. The player page writes some as "//host/…" and
    /// some subtitles as "https:///host/…"; both are read as the https address they mean.
    /// </summary>
    internal static Uri? HostUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        raw = raw.Trim();
        if (raw.StartsWith("//", StringComparison.Ordinal)) raw = "https:" + raw;
        if (raw.StartsWith("https:///", StringComparison.Ordinal)) raw = "https://" + raw["https:///".Length..];
        return Uri.TryCreate(raw, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && IsHost(uri, PlayerHost) ? uri : null;
    }

    private static bool IsHost(Uri uri, string host) => uri.Host == host || uri.Host.EndsWith("." + host, StringComparison.Ordinal);

    // ---------- show and episode lookup ----------

    private async Task<string> FindShowAsync(AnimeTitle title, CancellationToken ct)
    {
        var key = $"match.{Id}.{title.Id}";
        if (await cache.GetAsync(key, ct).ConfigureAwait(false) is { Length: > 0 } cached) return cached;

        var seen = new Dictionary<string, Candidate<JsonObject>>(StringComparer.Ordinal);
        foreach (var query in title.Names.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().Take(3))
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Api, "search"))
            {
                // A plain string body: JsonContent.Create needs reflection the trimmed build removes.
                Content = new StringContent(new JsonObject { ["query"] = query }.ToJsonString(), System.Text.Encoding.UTF8, "application/json"),
            };
            var results = await SendJsonAsync(request, ct).ConfigureAwait(false) as JsonArray ?? [];
            foreach (var r in results.OfType<JsonObject>())
            {
                var slug = (string?)r["slug"];
                if (string.IsNullOrEmpty(slug) || !SlugPattern().IsMatch(slug) || seen.ContainsKey(slug)) continue;
                if (!TypeFits(title.Format, (string?)r["type"])) continue;
                var names = new[] { (string?)r["title_en"], (string?)r["title"] }.Where(n => !string.IsNullOrEmpty(n)).Cast<string>().ToList();
                seen[slug] = new Candidate<JsonObject>(r, names, (int?)r["year"]);
            }
            var best = TitleMatcher.Choose(title, seen.Values);
            if (best is not null)
            {
                var slug = (string)best["slug"]!;
                await cache.SetAsync(key, slug, ct).ConfigureAwait(false);
                return slug;
            }
        }
        throw new PlaybackException("Couldn't find this title on this server.");
    }

    /// <summary>Movies match movies, series match series; a commercial or music video never matches.</summary>
    private static bool TypeFits(string? ours, string? theirs) => (ours?.ToUpperInvariant(), theirs?.ToLowerInvariant()) switch
    {
        (_, "cm" or "music" or "pv") => false,
        ("MOVIE", var t) => t is "movie" or null,
        ("TV" or "TV_SHORT", var t) => t is "tv" or "ona" or null,
        _ => true,
    };

    private async Task<HashSet<string>> GetLanguagesAsync(string slug, CancellationToken ct)
    {
        var data = await GetJsonAsync($"show/{slug}/language", ct).ConfigureAwait(false);
        return (data["result"] as JsonArray ?? []).Select(x => (string?)x).OfType<string>().ToHashSet(StringComparer.Ordinal);
    }

    private async Task<string?> FindEpisodeAsync(string slug, int episode, string lang, CancellationToken ct)
    {
        // ep=N returns the page of the list that holds episode N.
        var data = await GetJsonAsync($"show/{slug}/episodes?ep={episode}&lang={lang}", ct).ConfigureAwait(false);
        var match = (data["result"] as JsonArray ?? [])
            .FirstOrDefault(e => e?["episode_number"] is JsonValue v && v.TryGetValue<double>(out var n) && n == episode);
        var epSlug = (string?)match?["slug"];
        return epSlug is not null && SlugPattern().IsMatch(epSlug) ? epSlug : null;
    }

    // ---------- the player page ----------

    /// <summary>
    /// The player page carries its settings in a props="…" attribute, each value wrapped as
    /// [0, value] or, for lists, [1, [...]]. Unwrapped here into plain JSON.
    /// </summary>
    private async Task<JsonObject> GetPlayerPropsAsync(Uri player, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, player);
        request.Headers.Referrer = new Uri("https://kaa.lt/");
        request.Headers.Accept.ParseAdd("text/html");
        var html = await SendTextAsync(request, ct).ConfigureAwait(false);
        return ParsePlayerProps(html) ?? throw new PlaybackException("The video host changed its player; this server can't play it right now.");
    }

    internal static JsonObject? ParsePlayerProps(string html)
    {
        foreach (Match match in PropsPattern().Matches(html))
        {
            JsonNode? raw;
            try { raw = JsonNode.Parse(WebUtility.HtmlDecode(match.Groups[1].Value)); }
            catch (JsonException) { continue; }
            if (raw is JsonObject obj && obj.ContainsKey("manifest")) return Unwrap(obj) as JsonObject;
        }
        return null;
    }

    private static JsonNode? Unwrap(JsonNode? node) => node switch
    {
        JsonObject obj => new JsonObject(obj.Select(p => KeyValuePair.Create(p.Key, Unwrap(p.Value)))),
        JsonArray { Count: >= 1 } arr when arr[0] is JsonValue tag && tag.TryGetValue<int>(out var kind) => kind switch
        {
            0 => arr.Count > 1 ? Unwrap(arr[1]) : null,
            1 => arr.Count > 1 && arr[1] is JsonArray items ? new JsonArray(items.Select(Unwrap).ToArray()) : new JsonArray(),
            _ => null,
        },
        JsonArray arr => new JsonArray(arr.Select(Unwrap).ToArray()),
        _ => node?.DeepClone(),
    };

    // ---------- HTTP ----------

    private async Task<JsonObject> GetJsonAsync(string path, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Api, path));
        return await SendJsonAsync(request, ct).ConfigureAwait(false) as JsonObject
            ?? throw new PlaybackException("This server sent an answer the app doesn't understand.");
    }

    private async Task<JsonNode?> SendJsonAsync(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.Accept.ParseAdd("application/json");
        var text = await SendTextAsync(request, ct).ConfigureAwait(false);
        try { return JsonNode.Parse(text); }
        catch (JsonException error) { throw new PlaybackException("This server sent an answer the app doesn't understand.", error); }
    }

    private async Task<string> SendTextAsync(HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, ct).ConfigureAwait(false); }
        catch (HttpRequestException error) { throw new PlaybackException("Can't reach this server. Check your connection.", error); }
        catch (TaskCanceledException error) when (!ct.IsCancellationRequested) { throw new PlaybackException("This server took too long to answer.", error); }
        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound) throw new PlaybackException("This server doesn't have it.");
            if (!response.IsSuccessStatusCode) throw new PlaybackException($"This server answered with an error ({(int)response.StatusCode}).");
            return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
    }

    [GeneratedRegex("^[a-z0-9-]{1,120}$")] private static partial Regex SlugPattern();
    [GeneratedRegex("props=\"([^\"]+)\"")] private static partial Regex PropsPattern();
}
