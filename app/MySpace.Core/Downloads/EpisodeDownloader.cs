using System.Text;
using MySpace.Core.Playback;

namespace MySpace.Core.Downloads;

/// <summary>Progress of one download: parts saved of all, and bytes on disk.</summary>
public readonly record struct DownloadProgress(int Done, int Total, long Bytes);

/// <summary>
/// Saves an HLS episode as a local HLS copy the player reads back from disk: one picture quality,
/// the Japanese and English audio when they come as separate playlists, and the subtitle files.
/// Pieces already on disk are kept, so a stopped download carries on where it was. Pieces spread
/// over mirror hosts are asked for on another mirror when one fails.
/// </summary>
public sealed class EpisodeDownloader(HttpClient http)
{
    public const string MasterFile = "master.m3u8";
    private const int Parallel = 4;
    private const int Tries = 4;

    /// <summary>How long a piece may go without a single byte arriving before it's asked for again.</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Waits between tries (tests make it zero).</summary>
    public Func<int, TimeSpan> Backoff { get; init; } = attempt => TimeSpan.FromSeconds(attempt * 2);

    /// <summary>
    /// Downloads <paramref name="stream"/> into <paramref name="record"/>'s folder and fills in the
    /// record (quality, languages, subtitles, size). Throws <see cref="PlaybackException"/> with a
    /// message for people when it can't.
    /// </summary>
    public async Task RunAsync(PlaybackStream stream, DownloadRecord record, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var folder = record.Folder;
        Directory.CreateDirectory(folder);
        var headers = stream.Headers;

        var top = await GetTextAsync(stream.Manifest, headers, ct).ConfigureAwait(false);
        HlsStreamVariant variant;
        List<HlsAudioRendition> audio;
        try
        {
            if (HlsPlaylist.IsMaster(top))
            {
                var master = HlsPlaylist.ParseMaster(top, stream.Manifest);
                variant = ChooseVariant(master.Variants, record.MaxHeight) ?? throw new FormatException("This episode lists no video.");
                audio = ChooseAudio(master.Audio, variant.AudioGroup);
            }
            else
            {
                variant = new HlsStreamVariant(stream.Manifest, 1, null, null, null, null, null);
                audio = [];
            }
        }
        catch (FormatException error) { throw new PlaybackException(error.Message, error); }

        // Every playlist first, so the size of the whole job is known before the pieces.
        var jobs = new List<(HlsMedia Media, string Name)>();
        var video = await GetMediaAsync(variant.Uri, headers, ct).ConfigureAwait(false);
        jobs.Add((video, "video"));
        var audioLines = new List<(string Name, string Language, string Playlist, bool IsDefault)>();
        for (var i = 0; i < audio.Count; i++)
        {
            var media = await GetMediaAsync(audio[i].Uri, headers, ct).ConfigureAwait(false);
            var name = $"audio{i}";
            jobs.Add((media, name));
            // Some streams name the track but leave out its language ("Default", "English").
            var language = audio[i].Language ?? LanguageFromName(audio[i].Name)
                ?? (audio.Count == 1 && !stream.HasDubAudio ? "jpn" : "und");
            audioLines.Add((audio[i].Name, language, name + ".m3u8", IsJapanese(language) || (audio.Count == 1)));
        }
        if (audioLines.Count > 0 && !audioLines.Any(a => a.IsDefault)) audioLines[0] = audioLines[0] with { IsDefault = true };

        foreach (var (media, name) in jobs)
        {
            Directory.CreateDirectory(Path.Combine(folder, name));
            await File.WriteAllTextAsync(Path.Combine(folder, name + ".m3u8"), HlsPlaylist.WriteMedia(media, i => $"{name}/{i:D4}.ts"), ct).ConfigureAwait(false);
        }

        record.Height = variant.Height;
        record.AudioLanguages = [.. audioLines.Select(a => a.Language)];
        record.HasDub = stream.HasDubAudio || audioLines.Any(a => IsEnglish(a.Language));
        record.Skips = [.. stream.Skips];

        // The pieces.
        var pieces = jobs.SelectMany(j => j.Media.Segments.Select((s, i) => (s.Uri, Path: Path.Combine(folder, j.Name, $"{i:D4}.ts")))).ToList();
        var mirrors = new MirrorSet(jobs.SelectMany(j => j.Media.Segments).Select(s => s.Uri.Host));
        record.Parts = pieces.Count;
        var done = 0;
        long bytes = 0;
        foreach (var piece in pieces)
            if (File.Exists(piece.Path)) { done++; bytes += new FileInfo(piece.Path).Length; }
        progress?.Report(new DownloadProgress(done, pieces.Count, bytes));

        await System.Threading.Tasks.Parallel.ForEachAsync(pieces.Where(p => !File.Exists(p.Path)),
            new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = ct },
            async (piece, token) =>
            {
                var size = await SavePieceAsync(piece.Uri, piece.Path, headers, mirrors, token).ConfigureAwait(false);
                var now = Interlocked.Increment(ref done);
                var total = Interlocked.Add(ref bytes, size);
                progress?.Report(new DownloadProgress(now, pieces.Count, total));
            }).ConfigureAwait(false);

        // Subtitles: a missing one doesn't fail the episode.
        record.Subtitles = await SaveSubtitlesAsync(stream, folder, ct).ConfigureAwait(false);
        bytes += record.Subtitles.Sum(s => new FileInfo(Path.Combine(folder, s.File)).Length);

        await File.WriteAllTextAsync(Path.Combine(folder, MasterFile), HlsPlaylist.WriteMaster(variant, "video.m3u8", audioLines), ct).ConfigureAwait(false);
        record.PartsDone = pieces.Count;
        record.Bytes = bytes;
    }

    /// <summary>The best quality at or under <paramref name="maxHeight"/>; the lowest if all are higher.</summary>
    public static HlsStreamVariant? ChooseVariant(IReadOnlyList<HlsStreamVariant> variants, int? maxHeight)
    {
        if (variants.Count == 0) return null;
        var limit = maxHeight ?? 720;
        var fitting = variants.Where(v => (v.Height ?? 0) <= limit).OrderByDescending(v => v.Height ?? 0).ThenByDescending(v => v.Bandwidth).FirstOrDefault();
        return fitting ?? variants.OrderBy(v => v.Height ?? int.MaxValue).ThenBy(v => v.Bandwidth).First();
    }

    /// <summary>
    /// The first Japanese and the first English audio of the chosen quality's group (the same language
    /// can be listed once per quality). If neither is there, the default one.
    /// </summary>
    public static List<HlsAudioRendition> ChooseAudio(IReadOnlyList<HlsAudioRendition> all, string? group)
    {
        var inGroup = all.Where(a => group is null || a.Group == group).ToList();
        if (inGroup.Count == 0) return [];
        var picked = new List<HlsAudioRendition>();
        string? Lang(HlsAudioRendition a) => a.Language ?? LanguageFromName(a.Name);
        if (inGroup.FirstOrDefault(a => IsJapanese(Lang(a))) is { } ja) picked.Add(ja);
        if (inGroup.FirstOrDefault(a => IsEnglish(Lang(a))) is { } en) picked.Add(en);
        if (picked.Count == 0) picked.Add(inGroup.FirstOrDefault(a => a.IsDefault) ?? inGroup[0]);
        return picked;
    }

    /// <summary>The language a track's name says, for tracks without a LANGUAGE attribute.</summary>
    internal static string? LanguageFromName(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        "japanese" or "日本語" or "jpn" or "ja" => "jpn",
        "english" or "eng" or "en" or "english dub" => "eng",
        _ => null,
    };

    internal static bool IsEnglish(string? lang) => lang is not null && lang.StartsWith("en", StringComparison.OrdinalIgnoreCase);
    internal static bool IsJapanese(string? lang) => lang is not null && (lang.StartsWith("ja", StringComparison.OrdinalIgnoreCase) || lang.StartsWith("jp", StringComparison.OrdinalIgnoreCase));

    private async Task<HlsMedia> GetMediaAsync(Uri uri, IReadOnlyDictionary<string, string> headers, CancellationToken ct)
    {
        var text = await GetTextAsync(uri, headers, ct).ConfigureAwait(false);
        try { return HlsPlaylist.ParseMedia(text, uri); }
        catch (FormatException error) { throw new PlaybackException(error.Message, error); }
    }

    private async Task<string> GetTextAsync(Uri uri, IReadOnlyDictionary<string, string> headers, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var request = Request(uri, headers);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(StallTimeout);
                using var response = await http.SendAsync(request, limit.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    var text = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
                    if (text.TrimStart('﻿', ' ', '\r', '\n').StartsWith("#EXTM3U", StringComparison.Ordinal)) return text;
                }
                if (attempt >= Tries) throw new PlaybackException($"The video host didn't send this episode's playlist ({(int)response.StatusCode}).");
            }
            catch (Exception error) when (error is HttpRequestException || (error is OperationCanceledException && !ct.IsCancellationRequested))
            {
                if (attempt >= Tries) throw new PlaybackException("The video host couldn't be reached. Check your connection.", error);
            }
            await Task.Delay(Backoff(attempt), ct).ConfigureAwait(false);
        }
    }

    private async Task<long> SavePieceAsync(Uri uri, string path, IReadOnlyDictionary<string, string> headers, MirrorSet mirrors, CancellationToken ct)
    {
        var part = path + ".part";
        Exception? last = null;
        for (var attempt = 1; attempt <= Tries; attempt++)
        {
            var host = mirrors.Pick(uri.Host, attempt);
            var address = host == uri.Host ? uri : new UriBuilder(uri) { Host = host }.Uri;
            try
            {
                var size = await DownloadToAsync(address, part, headers, ct).ConfigureAwait(false);
                if (!LooksLikeTransportStream(part)) throw new InvalidDataException("not a video piece");
                File.Move(part, path, overwrite: true);
                mirrors.Worked(host);
                return size;
            }
            catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException || (error is OperationCanceledException && !ct.IsCancellationRequested))
            {
                last = error;
                mirrors.Failed(host);
                TryDelete(part);
                if (attempt < Tries) await Task.Delay(Backoff(attempt), ct).ConfigureAwait(false);
            }
        }
        throw new PlaybackException("Part of the video wouldn't download. Try again later.", last);
    }

    /// <summary>Streams a response to a file, giving up when nothing arrives for <see cref="StallTimeout"/>.</summary>
    private async Task<long> DownloadToAsync(Uri uri, string file, IReadOnlyDictionary<string, string> headers, CancellationToken ct)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stall.CancelAfter(StallTimeout);
        using var request = Request(uri, headers);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)response.StatusCode}", null, response.StatusCode);
        await using var body = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
        await using var output = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        var buffer = new byte[81920];
        long total = 0;
        while (true)
        {
            stall.CancelAfter(StallTimeout);
            var read = await body.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
            if (read == 0) break;
            await output.WriteAsync(buffer.AsMemory(0, read), stall.Token).ConfigureAwait(false);
            total += read;
            if (total > 200L * 1024 * 1024) throw new InvalidDataException("piece too large");
        }
        return total;
    }

    /// <summary>An MPEG transport stream: sync byte 0x47 every 188 bytes from the start.</summary>
    internal static bool LooksLikeTransportStream(string file)
    {
        using var stream = File.OpenRead(file);
        if (stream.Length < 188) return false;
        Span<byte> head = stackalloc byte[1];
        foreach (var offset in new long[] { 0, 188, 376 })
        {
            if (offset >= stream.Length) break;
            stream.Position = offset;
            if (stream.Read(head) != 1 || head[0] != 0x47) return false;
        }
        return true;
    }

    private async Task<List<SavedSubtitle>> SaveSubtitlesAsync(PlaybackStream stream, string folder, CancellationToken ct)
    {
        var saved = new List<SavedSubtitle>();
        if (stream.Subtitles.Count == 0) return saved;
        Directory.CreateDirectory(Path.Combine(folder, "subs"));
        var index = 0;
        foreach (var track in stream.Subtitles.Take(24))
        {
            var name = $"subs/{index++:D2}.vtt";
            var file = Path.Combine(folder, name);
            try
            {
                if (!File.Exists(file) && track.Url.IsFile)
                {
                    // Borrowed from another server and already lined up (see SubtitleBorrower).
                    var local = await File.ReadAllBytesAsync(track.Url.LocalPath, ct).ConfigureAwait(false);
                    if (local.Length > 10 * 1024 * 1024 || !LooksLikeSubtitles(local)) continue;
                    await File.WriteAllBytesAsync(file, local, ct).ConfigureAwait(false);
                }
                else if (!File.Exists(file))
                {
                    using var request = Request(track.Url, track.Headers ?? stream.Headers);
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    limit.CancelAfter(StallTimeout);
                    using var response = await http.SendAsync(request, limit.Token).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode) continue;
                    var bytes = await response.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false);
                    if (bytes.Length > 10 * 1024 * 1024 || !LooksLikeSubtitles(bytes)) continue;
                    await File.WriteAllBytesAsync(file, bytes, ct).ConfigureAwait(false);
                }
                saved.Add(new SavedSubtitle(track.Label, track.Language, name));
            }
            catch (Exception error) when (error is HttpRequestException or IOException || (error is OperationCanceledException && !ct.IsCancellationRequested)) { }
        }
        return saved;
    }

    private static bool LooksLikeSubtitles(byte[] bytes)
    {
        var head = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 64)).TrimStart('﻿', ' ', '\r', '\n');
        return head.StartsWith("WEBVTT", StringComparison.Ordinal) || head.StartsWith("1", StringComparison.Ordinal) || head.StartsWith("[Script Info]", StringComparison.Ordinal);
    }

    private static HttpRequestMessage Request(Uri uri, IReadOnlyDictionary<string, string> headers)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        return request;
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>The hosts a playlist's pieces are spread over: the one that last worked first, failing ones last.</summary>
    private sealed class MirrorSet(IEnumerable<string> hosts)
    {
        private readonly List<string> _hosts = hosts.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        private readonly Dictionary<string, int> _failures = new(StringComparer.OrdinalIgnoreCase);
        private readonly Lock _gate = new();
        private string? _good;

        public string Pick(string asked, int attempt)
        {
            lock (_gate)
            {
                if (_hosts.Count <= 1) return asked;
                if (attempt == 1) return _failures.GetValueOrDefault(asked) >= 3 && _good is not null ? _good : asked;
                var order = _hosts.Where(h => !string.Equals(h, asked, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(h => string.Equals(h, _good, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .ThenBy(h => _failures.GetValueOrDefault(h)).ToList();
                return order.Count == 0 ? asked : order[(attempt - 2) % order.Count];
            }
        }

        public void Worked(string host) { lock (_gate) { _good = host; _failures[host] = 0; } }
        public void Failed(string host) { lock (_gate) _failures[host] = _failures.GetValueOrDefault(host) + 1; }
    }
}
