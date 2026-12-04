using MySpace.Core.Library;

namespace MySpace.Services;

/// <summary>
/// This PC's app behaviour (not synced): Discord status, the tray, new-episode alerts and downloads.
/// Kept in the local database; "Start with Windows" lives in the registry (see StartWithWindows).
/// </summary>
public sealed class DesktopSettings(LibraryStore store)
{
    /// <summary>Show what's playing on Discord, like the old desktop app (on by default there too).</summary>
    public bool Discord { get; private set; } = true;

    /// <summary>The close button hides the window to the tray instead of quitting. Off by default.</summary>
    public bool CloseToTray { get; private set; }

    /// <summary>Tell me when a title on my Watching or Reading list gets a new episode or chapter.</summary>
    public bool NewEpisodeAlerts { get; private set; } = true;

    /// <summary>Picture height episodes are downloaded at (the best the server has up to this).</summary>
    public int DownloadQuality { get; private set; } = 720;

    /// <summary>Heights offered for downloads.</summary>
    public static readonly int[] DownloadQualities = [360, 720, 1080];

    /// <summary>The server whole-series downloads come from (title page): Sora or Noor.</summary>
    public string DownloadServer { get; private set; } = AppServices.DownloadEpisodeSource;

    /// <summary>Delete a download a day after its episode is marked watched (or its chapter read). Off by default.</summary>
    public bool RemoveWatchedDownloads { get; private set; }

    public event Action? Changed;

    public async Task LoadAsync()
    {
        Discord = await store.GetValueAsync("desktop.discord") != "off";
        CloseToTray = await store.GetValueAsync("desktop.tray") == "on";
        NewEpisodeAlerts = await store.GetValueAsync("desktop.alerts") != "off";
        DownloadQuality = int.TryParse(await store.GetValueAsync("desktop.dlquality"), out var q) && DownloadQualities.Contains(q) ? q : 720;
        RemoveWatchedDownloads = await store.GetValueAsync("desktop.dlremove") == "on";
        DownloadServer = await store.GetValueAsync("desktop.dlserver") is { } server && AppServices.DownloadSources.Contains(server) ? server : AppServices.DownloadEpisodeSource;
    }

    public Task SetDiscordAsync(bool on) => SetAsync("desktop.discord", on, () => Discord = on);
    public Task SetCloseToTrayAsync(bool on) => SetAsync("desktop.tray", on, () => CloseToTray = on);
    public Task SetNewEpisodeAlertsAsync(bool on) => SetAsync("desktop.alerts", on, () => NewEpisodeAlerts = on);

    public Task SetRemoveWatchedDownloadsAsync(bool on) => SetAsync("desktop.dlremove", on, () => RemoveWatchedDownloads = on);

    public async Task SetDownloadServerAsync(string server)
    {
        if (!AppServices.DownloadSources.Contains(server)) return;
        DownloadServer = server;
        await store.SetValueAsync("desktop.dlserver", server);
        Changed?.Invoke();
    }

    public async Task SetDownloadQualityAsync(int height)
    {
        if (!DownloadQualities.Contains(height)) return;
        DownloadQuality = height;
        await store.SetValueAsync("desktop.dlquality", height.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Changed?.Invoke();
    }

    private async Task SetAsync(string key, bool on, Action apply)
    {
        apply();
        await store.SetValueAsync(key, on ? "on" : "off");
        Changed?.Invoke();
    }
}
