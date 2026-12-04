using MySpace.Core.Downloads;
using MySpace.Core.Library;
using MySpace.Core.Sites;

namespace MySpace.Services;

/// <summary>
/// "Remove watched downloads": a day after an episode is marked watched (or a chapter read), its
/// download goes. Checked a minute after start, every hour and when the library changes.
/// </summary>
public sealed class DownloadCleanup(DownloadManager downloads, DesktopSettings settings, LibraryStore store) : IDisposable
{
    public static readonly TimeSpan After = TimeSpan.FromDays(1);
    private readonly SemaphoreSlim _running = new(1, 1);
    private ITimer? _timer;

    public void Start()
    {
        _timer = TimeProvider.System.CreateTimer(_ => _ = RunAsync(), null, TimeSpan.FromMinutes(1), TimeSpan.FromHours(1));
        store.Changed += changed => { _ = RunAsync(); };
    }

    public async Task RunAsync()
    {
        if (!settings.RemoveWatchedDownloads) return;
        if (!await _running.WaitAsync(0)) return;
        try
        {
            var entries = new Dictionary<(string Site, string Id), LibraryEntry?>();
            var removed = await downloads.CleanUpWatchedAsync(async record =>
            {
                // Open in the player or reader right now: leave it alone.
                if (DownloadActions.Open == $"{record.Site}/{record.TitleId}") return false;
                if (!entries.TryGetValue((record.Site, record.TitleId), out var entry))
                {
                    entry = SiteInfo.TryParse(record.Site) is { } site ? await store.GetAsync(site.Site, record.TitleId) : null;
                    entries[(record.Site, record.TitleId)] = entry;
                }
                return entry is not null && DownloadManager.IsFinished(entry, record.Number, record.Kind == DownloadKind.Chapter);
            }, After, DateTimeOffset.UtcNow);
            if (removed > 0) Log.Info($"downloads: removed {removed} watched");
        }
        catch (Exception error) { Log.Warn("downloads: removing watched ones failed", error); }
        finally { _running.Release(); }
    }

    public void Dispose() => _timer?.Dispose();
}
