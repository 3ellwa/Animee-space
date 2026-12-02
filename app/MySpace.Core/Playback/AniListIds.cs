using System.Text.Json;

namespace MySpace.Core.Playback;

/// <summary>
/// A title's AniList id, found from its MAL id (the sites' ids). Some servers address shows by
/// AniList id. The website asks AniList from the browser because AniList refuses Cloudflare's
/// servers; the app asks from this PC. A match never changes, so it's kept; a miss isn't.
/// </summary>
public sealed class AniListIds(HttpClient http, IMatchCache cache)
{
    private static readonly Uri GraphQl = new("https://graphql.anilist.co");

    /// <summary>The AniList id, or null when AniList has no (non-adult) match.</summary>
    public async Task<string?> GetAsync(string malId, CancellationToken ct = default)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(malId ?? "", @"^\d{1,12}$")) return null;
        var key = $"anilist:{malId}";
        if (await cache.GetAsync(key, ct).ConfigureAwait(false) is { Length: > 0 } saved) return saved;

        // The id is digits only (checked above), so it can go into the query as is.
        const string Query = "query ($m: Int) { Media(idMal: $m, type: ANIME) { id isAdult } }";
        using var request = new HttpRequestMessage(HttpMethod.Post, GraphQl)
        {
            Content = new StringContent("{\"query\":\"" + Query + "\",\"variables\":{\"m\":" + malId + "}}", System.Text.Encoding.UTF8, "application/json"),
        };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false); }
        catch (Exception error) when (error is HttpRequestException || (error is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new PlaybackException("AniList couldn't be reached.", error);
        }
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if ((int)response.StatusCode == 404) return null;
            if (!response.IsSuccessStatusCode)
                throw new PlaybackException((int)response.StatusCode == 429 ? "AniList is busy right now." : "AniList answered with an error.");
            var id = Parse(body);
            if (id is not null) await cache.SetAsync(key, id, ct).ConfigureAwait(false);
            return id;
        }
    }

    internal static string? Parse(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("data", out var data) || !data.TryGetProperty("Media", out var media)
                || media.ValueKind != JsonValueKind.Object) return null;
            if (media.TryGetProperty("isAdult", out var adult) && adult.ValueKind == JsonValueKind.True) return null;
            return media.TryGetProperty("id", out var id) && id.TryGetInt64(out var value) && value > 0 ? value.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        }
        catch (JsonException) { return null; }
    }
}
