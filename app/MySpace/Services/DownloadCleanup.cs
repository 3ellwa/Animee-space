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
            var watched = new Dictionary<(string Site, string Id), SortedSet<int>>();
            var removed = await downloads.CleanUpWatchedAsync(async record =>
            {
                if (!watched.TryGetValue((record.Site, record.TitleId), out var set))
                {
                    set = SiteInfo.TryParse(record.Site) is { } site && await store.GetAsync(site.Site, record.TitleId) is { } entry
                        ? entry.WatchedEpisodes : [];
                    watched[(record.Site, record.TitleId)] = set;
                }
                return set.Contains(record.Number);
            }, After, DateTimeOffset.UtcNow);
            if (removed > 0) Log.Info($"downloads: removed {removed} watched");
        }
        catch (Exception error) { Log.Warn("downloads: removing watched ones failed", error); }
        finally { _running.Release(); }
    }

    public void Dispose() => _timer?.Dispose();
}
