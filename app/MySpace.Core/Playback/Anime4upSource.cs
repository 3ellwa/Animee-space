using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MySpace.Core.Playback;

/// <summary>
/// Anime4up's own servers: Japanese audio with Arabic subtitles, as plain HLS. Episodes are found
/// by MyAnimeList id and number (the ids animee uses), on pages that carry the stream address, the
/// subtitle files and the opening/ending times as plain data. The site moves between domains;
/// anime4up.rest always redirects to the current one, which is remembered. Desktop app only.
/// </summary>
public sealed partial class Anime4upSource(HttpClient http, IMatchCache cache) : IEpisodeSource
{
    private static readonly Uri Entry = new("https://anime4up.rest/");
    private const string HostKey = "anime4up:host";
    /// <summary>The site's own servers, best first.</summary>
    private static readonly string[] Servers = ["S1", "S2", "S4"];

    public string Id => "anime4up";
    public string Name => "Noor";
    public bool OffersDub => false;

    public async Task<PlaybackStream> GetStreamAsync(AnimeTitle title, int episode, bool dub, CancellationToken ct = default)
    {
        if (dub) throw new PlaybackException("This server only has Japanese with Arabic subtitles.");
        if (episode < 1 || !IdPattern().IsMatch(title.Id)) throw new PlaybackException("Invalid episode.");
        var problems = 0;
        foreach (var server in Servers)
        {
            var page = await GetPageAsync($"Anime4up-{server}/mal/{title.Id}/{episode}/sub/", ct).ConfigureAwait(false);
            if (page is null) continue;
            var stream = Parse(page.Value.Html, page.Value.Address, episode, Name);
            if (stream is null) { problems++; continue; }
            if (await AnswersAsync(stream.Manifest, ct).ConfigureAwait(false)) return stream;
            problems++;
        }
        throw new PlaybackException(problems > 0 ? "This server's video isn't answering right now." : $"Episode {episode} isn't on this server.");
    }

    /// <summary>The episode's page, or null when the site doesn't have it.</summary>
    private async Task<(string Html, Uri Address)?> GetPageAsync(string path, CancellationToken ct)
    {
        var known = await cache.GetAsync(HostKey, ct).ConfigureAwait(false);
        var bases = new List<Uri>();
        if (known is not null && Uri.TryCreate(known, UriKind.Absolute, out var saved) && saved.Scheme == Uri.UriSchemeHttps) bases.Add(saved);
        bases.Add(Entry); // follows the redirects to wherever the site lives now
        foreach (var root in bases)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(root, path));
                // The pages answer 403 to requests that don't say where they come from.
                request.Headers.Referrer = root;
                request.Headers.Accept.ParseAdd("text/html");
                using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
                var final = response.RequestMessage?.RequestUri ?? request.RequestUri!;
                if (final.Scheme != Uri.UriSchemeHttps) continue;
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                if (!response.IsSuccessStatusCode) continue;
                var html = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var host = new Uri(final.GetLeftPart(UriPartial.Authority) + "/");
                if (!string.Equals(host.ToString(), known, StringComparison.OrdinalIgnoreCase))
                    await cache.SetAsync(HostKey, host.ToString(), ct).ConfigureAwait(false);
                return (html, final);
            }
            catch (Exception error) when (error is HttpRequestException || (error is TaskCanceledException && !ct.IsCancellationRequested)) { }
        }
        throw new PlaybackException("This server couldn't be reached.");
    }

    /// <summary>Reads the stream, subtitles and skip times from an episode page; null if they aren't there.</summary>
    internal static PlaybackStream? Parse(string html, Uri page, int episode, string sourceName)
    {
        if (StreamPattern().Match(html) is not { Success: true } s) return null;
        string? address;
        try { address = JsonSerializer.Deserialize<string>("\"" + s.Groups[1].Value + "\""); }
        catch (JsonException) { return null; }
        if (!Uri.TryCreate(address, UriKind.Absolute, out var manifest) || manifest.Scheme != Uri.UriSchemeHttps) return null;

        var subtitles = new List<SubtitleTrack>();
        if (TracksPattern().Match(html) is { Success: true } t)
        {
            try
            {
                foreach (var track in JsonNode.Parse(t.Groups[1].Value) as JsonArray ?? [])
                {
                    if (!Uri.TryCreate((string?)track?["file"], UriKind.Absolute, out var file) || file.Scheme != Uri.UriSchemeHttps) continue;
                    var language = ((string?)track!["srclang"] ?? "ar").Trim();
                    var label = language.StartsWith("ar", StringComparison.OrdinalIgnoreCase) ? "Arabic" : ((string?)track["label"] ?? "Subtitles").Trim();
                    subtitles.Add(new SubtitleTrack(label, language, file));
                }
            }
            catch (JsonException) { }
        }

        var skips = new List<SkipRange>();
        if (SkipPattern().Match(html) is { Success: true } k)
        {
            try
            {
                if (JsonNode.Parse(k.Groups[1].Value) is JsonObject parts)
                    foreach (var (name, value) in parts)
                    {
                        var kind = name switch { "intro" or "op" or "opening" => "Opening", "outro" or "ed" or "ending" => "Ending", _ => null };
                        if (kind is null || value?["start"] is not JsonValue a || value["end"] is not JsonValue b) continue;
                        if (a.TryGetValue<double>(out var start) && b.TryGetValue<double>(out var end) && end > start && start >= 0 && end - start < 300)
                            skips.Add(new SkipRange(kind, start, end));
                    }
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException) { }
        }

        // No headers needed for the video or the subtitles.
        return new PlaybackStream(sourceName, episode, manifest, new Dictionary<string, string>(), subtitles, skips, HasDubAudio: false);
    }

    /// <summary>The stream's playlist answers (a dead server shows up here, not half a minute into playing).</summary>
    private async Task<bool> AnswersAsync(Uri manifest, CancellationToken ct)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            using var response = await http.GetAsync(manifest, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return false;
            var head = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
            return head.TrimStart('﻿', ' ', '\r', '\n').StartsWith("#EXTM3U", StringComparison.Ordinal);
        }
        catch (Exception error) when (error is HttpRequestException || (error is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return false;
        }
    }

    [GeneratedRegex(@"^\d{1,9}$")] private static partial Regex IdPattern();
    [GeneratedRegex(@"let streamUrl = ""((?:[^""\\]|\\.){1,4000})""")] private static partial Regex StreamPattern();
    [GeneratedRegex(@"const tracks = (\[.{0,8000}?\]);", RegexOptions.Singleline)] private static partial Regex TracksPattern();
    [GeneratedRegex(@"let skipSegments = (\{.{0,2000}?\});", RegexOptions.Singleline)] private static partial Regex SkipPattern();
}
