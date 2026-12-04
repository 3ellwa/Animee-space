using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using MySpace.Core.Api;
using MySpace.Core.Library;
using MySpace.Core.Sites;

namespace MySpace.Services;

/// <summary>
/// Windows notifications for new episodes and chapters, by the website's rule (NewEpisodeRule):
/// checked a minute after start and then every 30 minutes, only while the app runs (also in the
/// tray). Each episode is announced once; several at a time become one notification. Clicking one
/// opens the episode.
/// </summary>
public sealed class EpisodeAlerts : IDisposable
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(30);
    private const string AnnouncedKey = "alerts.announced"; // "site:id:ep" lines, newest last
    private const int AnnouncedKept = 300;

    private readonly DesktopSettings _settings;
    private readonly LibraryStore _store;
    private readonly SiteClients _sites;
    private readonly SemaphoreSlim _running = new(1, 1);
    private ITimer? _timer;
    private bool _registered;

    public EpisodeAlerts(DesktopSettings settings, LibraryStore store, SiteClients sites)
    {
        _settings = settings;
        _store = store;
        _sites = sites;
    }

    /// <summary>Starts the checks (Program.Main has registered with Windows already).</summary>
    public void Start()
    {
        _registered = Program.NotificationsRegistered;
        _timer = TimeProvider.System.CreateTimer(_ => _ = CheckAsync(), null, FirstCheck, Every);
    }

    /// <summary>Opens what a clicked notification points to.</summary>
    public static void Open(IDictionary<string, string> arguments)
    {
        App.ShowWindow();
        if (arguments.TryGetValue("site", out var siteText) && Enum.TryParse<Site>(siteText, out var site)
            && arguments.TryGetValue("id", out var id) && arguments.TryGetValue("ep", out var epText) && int.TryParse(epText, out var ep))
            Navigation.ToEpisode(site, id, ep);
        else if (arguments.ContainsKey("update"))
            App.MainWindow?.RestartForUpdate();
        else if (arguments.ContainsKey("library"))
            Navigation.GoSection(typeof(Pages.LibraryPage));
        else if (arguments.ContainsKey("downloads"))
            Navigation.GoSection(typeof(Pages.DownloadsPage));
    }

    public async Task CheckAsync()
    {
        if (!_registered || !_settings.NewEpisodeAlerts) return;
        if (!await _running.WaitAsync(0)) return;
        try
        {
            var announced = ((await _store.GetValueAsync(AnnouncedKey)) ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
            var found = new List<(LibraryEntry Entry, int Episode)>();
            var checkedCount = 0;
            foreach (var site in SiteInfo.All)
            {
                var entries = (await _store.AllAsync(site.Site))
                    .Where(NewEpisodeRule.Watches)
                    .OrderByDescending(e => e.IsFollowing).ThenByDescending(e => e.Updated)
                    .Take(NewEpisodeRule.MaxTitles);
                foreach (var entry in entries)
                {
                    checkedCount++;
                    if (await CheckOneAsync(site.Site, entry, announced) is { } episode)
                        found.Add((entry, episode));
                }
            }
            Log.Info($"alerts: checked {checkedCount} titles, {found.Count} new");
            if (found.Count == 0) return;
            announced.AddRange(found.Select(f => Key(f.Entry.Site, f.Entry.Id, f.Episode)));
            await _store.SetValueAsync(AnnouncedKey, string.Join('\n', announced.TakeLast(AnnouncedKept)));
            Notify(found);
        }
        catch (Exception error)
        {
            Log.Warn("alerts: check failed, trying again later", error);
        }
        finally { _running.Release(); }
    }

    private async Task<int?> CheckOneAsync(Site site, LibraryEntry entry, List<string> announced)
    {
        var client = _sites[site];
        try
        {
            var title = (await client.GetTitleAsync(entry.Id)).Value;
            if (title.Status != "RELEASING") return null;
            var baselineKey = $"alerts.baseline.{site}:{entry.Id}";
            var baselineText = await _store.GetValueAsync(baselineKey);
            int? baseline = int.TryParse(baselineText, out var b) ? b : null;
            if (entry.WatchedEpisodes.Count == 0 && baseline is null)
            {
                // Followed, never watched: start from what's out now, so only later ones count.
                await _store.SetValueAsync(baselineKey, (title.AvailableEpisodes ?? title.Episodes ?? 0).ToString());
                return null;
            }
            var lastAnnounced = announced
                .Where(k => k.StartsWith($"{site}:{entry.Id}:", StringComparison.Ordinal))
                .Select(k => int.TryParse(k[(k.LastIndexOf(':') + 1)..], out var n) ? n : 0)
                .DefaultIfEmpty(0).Max();
            if (NewEpisodeRule.NextToCheck(entry, baseline, lastAnnounced) is not { } next) return null;
            var available = await client.GetAvailabilityAsync(entry.Id, next);
            return available.Sub || available.Dub ? next : null;
        }
        catch (ApiException error)
        {
            Log.Info($"alerts: skipped {site} {entry.Id} this time ({error.Message})");
            return null;
        }
    }

    private static string Key(Site site, string id, int episode) => $"{site}:{id}:{episode}";

    private static void Notify(List<(LibraryEntry Entry, int Episode)> found)
    {
        AppNotificationBuilder builder;
        if (found.Count <= 3)
        {
            foreach (var (entry, episode) in found)
            {
                var unit = SiteInfo.Of(entry.Site).UnitName;
                builder = new AppNotificationBuilder()
                    .AddArgument("site", entry.Site.ToString())
                    .AddArgument("id", entry.Id)
                    .AddArgument("ep", episode.ToString())
                    .AddText(entry.Name ?? "A title you follow")
                    .AddText($"{unit} {episode} is out");
                Show(builder);
            }
            return;
        }
        var names = string.Join(", ", found.Select(f => f.Entry.Name).Where(n => n is not null).Take(4));
        builder = new AppNotificationBuilder()
            .AddArgument("library", "1")
            .AddText($"{found.Count} new episodes and chapters")
            .AddText(names + (found.Count > 4 ? " and more" : ""));
        Show(builder);
    }

    /// <summary>"my space 2.0.1 is ready": click to restart into it (it also installs on quit).</summary>
    public static void ShowUpdateReady(string version)
    {
        if (!Program.NotificationsRegistered) return;
        Show(new AppNotificationBuilder()
            .AddArgument("update", version)
            .AddText($"{AppInfo.Name} {version} is ready")
            .AddText("Click to restart into it now, or it installs next time you quit."));
    }

    /// <summary>"Episode 3 of Frieren is downloaded", or a batch: click to open Downloads.</summary>
    public static void ShowDownloadsFinished(IReadOnlyList<Core.Downloads.DownloadRecord> finished)
    {
        if (!Program.NotificationsRegistered || finished.Count == 0) return;
        var titles = finished.Select(r => r.TitleName).Distinct().ToList();
        var builder = new AppNotificationBuilder().AddArgument("downloads", "1");
        if (finished.Count == 1)
            builder.AddText($"{finished[0].Label} is downloaded").AddText($"{finished[0].TitleName}: ready to {(finished[0].Kind == Core.Downloads.DownloadKind.Chapter ? "read" : "watch")} offline.");
        else
            builder.AddText($"{finished.Count} downloads finished")
                .AddText(string.Join(", ", titles.Take(3)) + (titles.Count > 3 ? " and more" : "") + ": ready offline.");
        Show(builder);
    }

    /// <summary>The window was closed mid-download: say where the app went.</summary>
    public static void ShowStillDownloading()
    {
        if (!Program.NotificationsRegistered) return;
        Show(new AppNotificationBuilder()
            .AddArgument("downloads", "1")
            .AddText("Still downloading")
            .AddText($"{AppInfo.Name} finishes your downloads in the tray, then closes. Click to see them."));
    }

    private static void Show(AppNotificationBuilder builder)
    {
        try { AppNotificationManager.Default.Show(builder.BuildNotification()); }
        catch (Exception error) { Log.Warn("alerts: Windows didn't show the notification", error); }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        if (_registered)
        {
            try { AppNotificationManager.Default.Unregister(); }
            catch (Exception error) { Log.Warn("alerts: unregistering failed", error); }
        }
    }
}
