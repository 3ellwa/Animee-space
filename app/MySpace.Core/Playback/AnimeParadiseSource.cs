using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MySpace.Core.Playback;

/// <summary>
/// AnimeParadise ("JoJo" on the website), subtitled only. Its API returns a stream token per
/// episode, played from stream.animeparadise.moe directly, plus WebVTT subtitles and opening /
/// ending times when known.
/// </summary>
public sealed partial class AnimeParadiseSource(HttpClient http, IMatchCache cache) : IEpisodeSource
{
    private static readonly Uri Api = new("https://api.animeparadise.moe/");
    private const string StreamHost = "stream.animeparadise.moe";

    public string Id => "animeparadise";
    public string Name => "JoJo";
    public bool OffersDub => false;

    public async Task<PlaybackStream> GetStreamAsync(AnimeTitle title, int episode, bool dub, CancellationToken ct = default)
    {
        if (dub) throw new PlaybackException("This server only has subtitled episodes.");
        if (episode < 1) throw new PlaybackException("Invalid episode number.");
        var id = await FindShowAsync(title, ct).ConfigureAwait(false);

        var list = await GetJsonAsync($"anime/{id}/episode", ct).ConfigureAwait(false);
        var item = (list["data"] as JsonArray ?? [])
            .FirstOrDefault(e => double.TryParse(e?["number"]?.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var n) && n == episode && e?["uid"] is not null);
        var uid = (string?)item?["uid"];
        if (uid is null || !IdPattern().IsMatch(uid)) throw new PlaybackException($"Episode {episode} isn't available here yet.");

        var detail = await GetJsonAsync($"ep/{Uri.EscapeDataString(uid)}?origin={Uri.EscapeDataString(id)}", ct).ConfigureAwait(false);
        var ep = detail["data"]?["episode"] as JsonObject ?? throw new PlaybackException("This server sent no episode.");
        var token = (string?)ep["streamLink"];
        if (string.IsNullOrEmpty(token)) throw new PlaybackException("This server sent no stream for this episode.");
        var manifest = new Uri($"https://{StreamHost}/m3u8?url={Uri.EscapeDataString(token)}");

        var subtitles = (ep["subData"] as JsonArray ?? [])
            .Select(s => s is JsonObject sub
                && string.Equals((string?)sub["type"], "vtt", StringComparison.OrdinalIgnoreCase)
                && Uri.TryCreate((string?)sub["src"], UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.Host == StreamHost
                ? new SubtitleTrack(((string?)sub["label"] ?? "Subtitles").Trim(), LanguageOf((string?)sub["label"]), u)
                : null)
            .OfType<SubtitleTrack>()
            .ToList();

        var skips = new List<SkipRange>();
        foreach (var kind in new[] { "intro", "outro" })
        {
            var start = ep["skipData"]?[kind]?["start"]?.GetValue<double>() ?? 0;
            var end = ep["skipData"]?[kind]?["end"]?.GetValue<double>() ?? 0;
            if (end > start && end - start < 300) skips.Add(new SkipRange(kind == "intro" ? "Opening" : "Ending", start, end));
        }

        return new PlaybackStream(Name, episode, manifest, new Dictionary<string, string>(), subtitles, skips, HasDubAudio: false);
    }

    private static string LanguageOf(string? label) => label?.Trim().ToLowerInvariant() switch
    {
        "english" => "eng", "italian" => "ita", "portuguese" => "por", "spanish" => "spa", "french" => "fre",
        "german" => "ger", "arabic" => "ara", "russian" => "rus", _ => "und",
    };

    private async Task<string> FindShowAsync(AnimeTitle title, CancellationToken ct)
    {
        var key = $"match.{Id}.{title.Id}";
        if (await cache.GetAsync(key, ct).ConfigureAwait(false) is { Length: > 0 } cached) return cached;

        var seen = new Dictionary<string, Candidate<JsonObject>>(StringComparer.Ordinal);
        foreach (var query in title.Names.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().Take(3))
        {
            var data = await GetJsonAsync($"search?q={Uri.EscapeDataString(query)}&limit=20", ct).ConfigureAwait(false);
            foreach (var r in (data["data"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var id = (string?)r["_id"];
                if (id is null || !IdPattern().IsMatch(id) || seen.ContainsKey(id)) continue;
                var names = new[] { (string?)r["alternativeTitle"]?["english"], (string?)r["title"] }
                    .Where(n => !string.IsNullOrEmpty(n)).Cast<string>().ToList();
                var year = r["animeSeason"]?["year"] is JsonValue y && y.TryGetValue<int>(out var yy) ? yy : (int?)null;
                seen[id] = new Candidate<JsonObject>(r, names, year);
            }
            var best = TitleMatcher.Choose(title, seen.Values);
            if (best is not null)
            {
                var id = (string)best["_id"]!;
                await cache.SetAsync(key, id, ct).ConfigureAwait(false);
                return id;
            }
        }
        throw new PlaybackException("Couldn't find this title on this server.");
    }

    private async Task<JsonObject> GetJsonAsync(string path, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Api, path));
        request.Headers.Accept.ParseAdd("application/json");
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, ct).ConfigureAwait(false); }
        catch (HttpRequestException error) { throw new PlaybackException("Can't reach this server. Check your connection.", error); }
        catch (TaskCanceledException error) when (!ct.IsCancellationRequested) { throw new PlaybackException("This server took too long to answer.", error); }
        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound) throw new PlaybackException("This server doesn't have it.");
            if (!response.IsSuccessStatusCode) throw new PlaybackException($"This server answered with an error ({(int)response.StatusCode}).");
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            try { return JsonNode.Parse(text) as JsonObject ?? throw new PlaybackException("This server sent an answer the app doesn't understand."); }
            catch (JsonException error) { throw new PlaybackException("This server sent an answer the app doesn't understand.", error); }
        }
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")] private static partial Regex IdPattern();
}
