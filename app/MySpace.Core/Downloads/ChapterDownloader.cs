using MySpace.Core.Playback;

namespace MySpace.Core.Downloads;

/// <summary>
/// Saves a manga chapter's pages as numbered image files. Page addresses expire after about 15
/// minutes, so the list is asked for fresh at the start and once more if pages start failing.
/// Pages already saved are kept, so a stopped download carries on.
/// </summary>
public sealed class ChapterDownloader(HttpClient http)
{
    private const int Parallel = 3;
    private const int Tries = 3;

    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public Func<int, TimeSpan> Backoff { get; init; } = attempt => TimeSpan.FromSeconds(attempt * 2);

    /// <param name="getPages">The chapter's page addresses; called with fresh=true for new addresses.</param>
    public async Task RunAsync(Func<bool, CancellationToken, Task<IReadOnlyList<string>>> getPages, DownloadRecord record,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(record.Folder);
        var pages = await getPages(true, ct).ConfigureAwait(false);
        if (pages.Count == 0) throw new PlaybackException("This chapter has no pages to download.");
        if (pages.Count > 2000) throw new PlaybackException("This chapter has too many pages.");
        record.Parts = pages.Count;

        var saved = new string?[pages.Count];
        long bytes = 0;
        for (var i = 0; i < pages.Count; i++)
            if (Existing(record.Folder, i) is { } file) { saved[i] = Path.GetFileName(file); bytes += new FileInfo(file).Length; }
        var done = saved.Count(s => s is not null);
        progress?.Report(new DownloadProgress(done, pages.Count, bytes));

        var refreshed = false;
        var refreshGate = new SemaphoreSlim(1, 1);
        var current = pages;

        await System.Threading.Tasks.Parallel.ForEachAsync(Enumerable.Range(0, pages.Count).Where(i => saved[i] is null),
            new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = ct },
            async (index, token) =>
            {
                for (var attempt = 1; ; attempt++)
                {
                    var list = Volatile.Read(ref current);
                    try
                    {
                        var (name, size) = await SavePageAsync(list[index], record.Folder, index, token).ConfigureAwait(false);
                        saved[index] = name;
                        var now = Interlocked.Increment(ref done);
                        var total = Interlocked.Add(ref bytes, size);
                        progress?.Report(new DownloadProgress(now, pages.Count, total));
                        return;
                    }
                    catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException || (error is OperationCanceledException && !token.IsCancellationRequested))
                    {
                        if (attempt >= Tries) throw new PlaybackException($"Page {index + 1} wouldn't download. Try again later.", error);
                        // The addresses may have expired: get new ones, once for the whole chapter.
                        if (attempt == 2)
                        {
                            await refreshGate.WaitAsync(token).ConfigureAwait(false);
                            try
                            {
                                if (!refreshed)
                                {
                                    refreshed = true;
                                    var fresh = await getPages(true, token).ConfigureAwait(false);
                                    if (fresh.Count == pages.Count) Volatile.Write(ref current, fresh);
                                }
                            }
                            finally { refreshGate.Release(); }
                        }
                        await Task.Delay(Backoff(attempt), token).ConfigureAwait(false);
                    }
                }
            }).ConfigureAwait(false);

        record.Pages = [.. saved.Select(s => s!)];
        record.PartsDone = pages.Count;
        record.Bytes = bytes;
    }

    private static string? Existing(string folder, int index)
        => Extensions.Select(ext => Path.Combine(folder, $"{index + 1:D3}{ext}")).FirstOrDefault(File.Exists);

    private static readonly string[] Extensions = [".jpg", ".png", ".webp", ".gif"];

    private async Task<(string Name, long Size)> SavePageAsync(string address, string folder, int index, CancellationToken ct)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) throw new InvalidDataException("bad page address");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(StallTimeout);
        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)response.StatusCode}", null, response.StatusCode);
        const long MaxPage = 40L * 1024 * 1024;
        if (response.Content.Headers.ContentLength > MaxPage) throw new InvalidDataException("page too large");
        // Read as it arrives; only a stall (nothing for StallTimeout) gives up, not a slow line.
        using var memory = new MemoryStream();
        await using (var body = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false))
        {
            var buffer = new byte[65536];
            while (true)
            {
                limit.CancelAfter(StallTimeout);
                var read = await body.ReadAsync(buffer, limit.Token).ConfigureAwait(false);
                if (read == 0) break;
                memory.Write(buffer, 0, read);
                if (memory.Length > MaxPage) throw new InvalidDataException("page too large");
            }
        }
        var bytes = memory.ToArray();
        var ext = ImageExtension(bytes) ?? throw new InvalidDataException("not an image");
        var name = $"{index + 1:D3}{ext}";
        var file = Path.Combine(folder, name);
        await File.WriteAllBytesAsync(file + ".part", bytes, ct).ConfigureAwait(false);
        File.Move(file + ".part", file, overwrite: true);
        return (name, bytes.Length);
    }

    /// <summary>The file type from the image's first bytes (not from what the server says it is).</summary>
    internal static string? ImageExtension(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return ".jpg";
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == (byte)'P' && b[2] == (byte)'N' && b[3] == (byte)'G') return ".png";
        if (b.Length >= 12 && b[0] == (byte)'R' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'F' && b[8] == (byte)'W' && b[9] == (byte)'E' && b[10] == (byte)'B' && b[11] == (byte)'P') return ".webp";
        if (b.Length >= 6 && b[0] == (byte)'G' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'8') return ".gif";
        return null;
    }
}
