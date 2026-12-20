using Microsoft.Windows.AppNotifications;
using Velopack;
using Velopack.Sources;

namespace MySpace.Services;

/// <summary>
/// Updates for the installed app (Velopack). The feed is the GitHub releases of
/// Endermost/Animee-space marked pre-release, so the old Electron app (which only reads the release
/// GitHub calls "latest") never sees them. Checked at start and every 6 hours; a new version
/// downloads in the background and installs when the app quits, or at once with "Restart now".
/// Running from a build folder (not installed) there's nothing to update.
/// </summary>
public sealed class Updates : IDisposable
{
    /// <summary>The one place the feed is named.</summary>
    public const string Repository = "https://github.com/Endermost/Animee-space";

    /// <summary>For testing an update from a local folder of packs (pack.ps1 output) instead of GitHub.</summary>
    private const string LocalFeedVariable = "MYSPACE_UPDATE_FEED";

    private static readonly TimeSpan Every = TimeSpan.FromHours(6);

    private readonly UpdateManager _manager;
    private readonly SemaphoreSlim _busy = new(1, 1);
    private ITimer? _timer;
    private UpdateInfo? _ready;
    private bool _scheduled;

    public Updates()
    {
        var local = Environment.GetEnvironmentVariable(LocalFeedVariable);
        IUpdateSource source = !string.IsNullOrWhiteSpace(local) && Directory.Exists(local)
            ? new SimpleFileSource(new DirectoryInfo(local))
            : new GithubSource(Repository, accessToken: null, prerelease: true);
        _manager = new UpdateManager(source);
    }

    /// <summary>Installed with the installer (only then can it update).</summary>
    public bool IsInstalled => _manager.IsInstalled;

    /// <summary>A downloaded version waiting for a restart, if any.</summary>
    public string? ReadyVersion => _ready?.TargetFullRelease.Version.ToString();

    /// <summary>A new version finished downloading (raised on a background thread).</summary>
    public event Action<string>? Ready;

    public void Start()
    {
        if (!IsInstalled) { Log.Info("updates: not installed (running from a build folder), not checking"); return; }
        _timer = TimeProvider.System.CreateTimer(_ => _ = CheckAsync(byHand: false), null, TimeSpan.FromSeconds(20), Every);
    }

    /// <summary>Checks now; returns what to tell someone who asked ("You have the latest version", …).</summary>
    public async Task<string> CheckAsync(bool byHand)
    {
        if (!IsInstalled) return "Updates work in the installed app.";
        if (_ready is not null) return $"my space {ReadyVersion} is ready. Restart to use it.";
        if (!await _busy.WaitAsync(0)) return "Already checking…";
        try
        {
            var update = await _manager.CheckForUpdatesAsync();
            if (update is null)
            {
                Log.Info($"updates: {AppInfo.Version} is the latest");
                return $"You have the latest version ({AppInfo.Version}).";
            }
            Log.Info($"updates: downloading {update.TargetFullRelease.Version}");
            await _manager.DownloadUpdatesAsync(update);
            _ready = update;
            Log.Info($"updates: {ReadyVersion} ready, installs when the app quits");
            Ready?.Invoke(ReadyVersion!);
            return $"my space {ReadyVersion} is ready. Restart to use it.";
        }
        catch (Exception error)
        {
            // Offline, GitHub rate limit, a bad download: tried again at the next check.
            Log.Warn("updates: check failed", error);
            return byHand ? $"Couldn't check for updates: {error.Message}" : "";
        }
        finally { _busy.Release(); }
    }

    /// <summary>Called on the way out (the real quit, not hiding to the tray): a ready update installs then.</summary>
    public void ApplyOnExit()
    {
        if (_ready is null || _scheduled) return;
        _scheduled = true;
        try { _manager.WaitExitThenApplyUpdates(_ready.TargetFullRelease, silent: true, restart: false); }
        catch (Exception error) { Log.Warn("updates: couldn't schedule the install", error); }
    }

    /// <summary>"Restart now": installs and starts the new version (the caller quits right after).</summary>
    public void ApplyAndRestart()
    {
        if (_ready is null || _scheduled) return;
        _scheduled = true;
        _manager.WaitExitThenApplyUpdates(_ready.TargetFullRelease, silent: true, restart: true);
    }

    /// <summary>
    /// Uninstalling: remove what the app put outside its folder (start-up entry, notification
    /// registration). The library database in %LOCALAPPDATA%\MySpace stays.
    /// </summary>
    public static void CleanUpBeforeUninstall()
    {
        // The log folder is outside the install folder, so it's still there to write to.
        try { StartWithWindows.Set(false); }
        catch (Exception error) { Log.Warn("uninstall: couldn't remove the start-up entry", error); }
        try { AppNotificationManager.Default.UnregisterAll(); }
        catch (Exception error) { Log.Warn("uninstall: couldn't remove the notification registration", error); }
        CloseRunningCopies();
    }

    /// <summary>
    /// The uninstaller doesn't close the app, and a running copy (often hidden in the tray) keeps
    /// its files locked so the folder stays behind. This hook runs in a process of its own, so
    /// every other copy started from this install is ended here.
    /// </summary>
    private static void CloseRunningCopies()
    {
        var self = Environment.ProcessId;
        var path = Environment.ProcessPath;
        foreach (var process in System.Diagnostics.Process.GetProcessesByName("MySpace"))
        {
            using (process)
            {
                try
                {
                    if (process.Id == self || !string.Equals(process.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase)) continue;
                    process.Kill();
                    process.WaitForExit(5000);
                    Log.Info($"uninstall: closed the running app ({process.Id})");
                }
                catch (Exception error) { Log.Warn("uninstall: couldn't close the running app", error); }
            }
        }
    }

    public void Dispose() => _timer?.Dispose();
}
