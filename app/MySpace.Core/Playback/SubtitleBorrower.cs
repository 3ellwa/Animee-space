using System.Text;

namespace MySpace.Core.Playback;

/// <summary>
/// Subtitles from another server for the episode playing: Noor has only Arabic, Sora has English
/// (and sometimes more) for the same episodes. Each borrowed file is lined up with the playing
/// server's own subtitles where it can be, saved as a WebVTT file in <paramref name="folder"/>, and
/// labelled with where it came from ("English (Sora)"), or "timing may be off" when it didn't line up.
/// </summary>
public sealed class SubtitleBorrower(HttpClient http, string folder)
{
    /// <summary>The most files taken from the other server.</summary>
    public const int MaxTracks = 12;
    private const int MaxBytes = 5 * 1024 * 1024;

    /// <summary>
    /// The other server's subtitles for this episode, as local files, English first; empty when it
    /// has none or can't be reached (never throws for that: borrowing is extra).
    /// </summary>
    public async Task<IReadOnlyList<SubtitleTrack>> BorrowAsync(IEpisodeSource from, AnimeTitle title, int episode, PlaybackStream playing, CancellationToken ct)
    {
        PlaybackStream other;
        try { other = await from.GetStreamAsync(title, episode, dub: false, ct).ConfigureAwait(false); }
        catch (Exception error) when (error is PlaybackException or HttpRequestException || (error is OperationCanceledException && !ct.IsCancellationRequested)) { return []; }
        if (other.Subtitles.Count == 0) return [];

        // The playing server's own first subtitle file is what "lined up" means.
        List<double>? reference = null;
        if (playing.Subtitles.Count > 0 && await GetTextAsync(playing.Subtitles[0], playing.Headers, ct).ConfigureAwait(false) is { } own)
            reference = SubtitleText.CueStarts(own);

        Directory.CreateDirectory(folder);
        var result = new List<SubtitleTrack>();
        SubtitleFit? fit = null;
        var ordered = other.Subtitles.OrderByDescending(t => IsEnglish(t.Language)).Take(MaxTracks);
        foreach (var track in ordered)
        {
            if (await GetTextAsync(track, other.Headers, ct).ConfigureAwait(false) is not { } text) continue;
            var starts = SubtitleText.CueStarts(text);
            if (starts.Count == 0) continue;
            // One fit for all of them (the same video), from the first that loads (English when there is one).
            fit ??= reference is null ? new SubtitleFit(0, false, false) : SubtitleText.Fit(reference, starts);
            var shifted = SubtitleText.Shift(text, fit.Offset);
            var file = Path.Combine(folder, $"{Guid.NewGuid():N}.vtt");
            await File.WriteAllTextAsync(file, shifted, new UTF8Encoding(false), ct).ConfigureAwait(false);
            var note = fit is { Checked: true, Matches: false } ? ", timing may be off" : "";
            result.Add(new SubtitleTrack($"{track.Label} ({from.Name}{note})", track.Language, new Uri(file)));
        }
        return result;
    }

    /// <summary>A subtitle file as WebVTT text, or null when it can't be had or isn't subtitles.</summary>
    private async Task<string?> GetTextAsync(SubtitleTrack track, IReadOnlyDictionary<string, string> streamHeaders, CancellationToken ct)
    {
        try
        {
            byte[] bytes;
            if (track.Url.IsFile) bytes = await File.ReadAllBytesAsync(track.Url.LocalPath, ct).ConfigureAwait(false);
            else
            {
                if (track.Url.Scheme != Uri.UriSchemeHttps) return null;
                using var request = new HttpRequestMessage(HttpMethod.Get, track.Url);
                foreach (var (name, value) in track.Headers ?? streamHeaders) request.Headers.TryAddWithoutValidation(name, value);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(15));
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxBytes) return null;
                bytes = await response.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false);
            }
            return bytes.Length > MaxBytes ? null : SubtitleText.ToVtt(SubtitleText.Decode(bytes));
        }
        catch (Exception error) when (error is HttpRequestException or IOException || (error is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
    }

    /// <summary>Removes files left by earlier runs (borrowed files are only needed while playing or downloading).</summary>
    public void Clean(TimeSpan olderThan)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var file in Directory.EnumerateFiles(folder, "*.vtt"))
        {
            try { if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > olderThan) File.Delete(file); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool IsEnglish(string language) => language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
}
