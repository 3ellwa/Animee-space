using MySpace.Core.Library;

namespace MySpace.Services;

/// <summary>
/// This PC's app behaviour (not synced): Discord status, the tray and new-episode alerts.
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

    public event Action? Changed;

    public async Task LoadAsync()
    {
        Discord = await store.GetValueAsync("desktop.discord") != "off";
        CloseToTray = await store.GetValueAsync("desktop.tray") == "on";
        NewEpisodeAlerts = await store.GetValueAsync("desktop.alerts") != "off";
    }

    public Task SetDiscordAsync(bool on) => SetAsync("desktop.discord", on, () => Discord = on);
    public Task SetCloseToTrayAsync(bool on) => SetAsync("desktop.tray", on, () => CloseToTray = on);
    public Task SetNewEpisodeAlertsAsync(bool on) => SetAsync("desktop.alerts", on, () => NewEpisodeAlerts = on);

    private async Task SetAsync(string key, bool on, Action apply)
    {
        apply();
        await store.SetValueAsync(key, on ? "on" : "off");
        Changed?.Invoke();
    }
}
