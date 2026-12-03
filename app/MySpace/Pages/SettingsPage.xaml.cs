using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MySpace.Core.Account;
using MySpace.Core.Data;
using MySpace.Dialogs;
using MySpace.Services;

namespace MySpace.Pages;

public sealed partial class SettingsPage : Page
{
    private readonly AccountService _account = AppServices.Get<AccountService>();
    private readonly DesktopSettings _desktop = AppServices.Get<DesktopSettings>();
    private string? _notice;
    private bool _showing; // switches set from saved values don't count as changes

    public SettingsPage()
    {
        InitializeComponent();
        FolderInfo.Text = AppServices.DataFolder;
        VersionInfo.Text = $"{AppInfo.Name} {AppInfo.Version}";
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _account.StateChanged += OnAccountChanged;
        ShowAccount();
        ShowDesktop();
        ShowUpdates(null);
        await ShowCacheAsync();
    }

    private void ShowUpdates(string? message)
    {
        var updates = AppServices.Get<Updates>();
        UpdateInfo.Text = message ?? (updates.ReadyVersion is { } ready
            ? $"my space {ready} is ready. Restart to use it, or it installs next time you quit."
            : updates.IsInstalled ? "Updates download by themselves and install when you quit." : "Running from a build folder: updates work in the installed app.");
        RestartButton.Visibility = updates.ReadyVersion is null ? Visibility.Collapsed : Visibility.Visible;
        CheckUpdatesButton.IsEnabled = updates.IsInstalled;
    }

    private async void OnCheckUpdates(object sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        UpdateInfo.Text = "Checking…";
        var message = await AppServices.Get<Updates>().CheckAsync(byHand: true);
        ShowUpdates(message);
    }

    private void OnRestartForUpdate(object sender, RoutedEventArgs e) => App.MainWindow?.RestartForUpdate();

    private void ShowDesktop()
    {
        _showing = true;
        DiscordSwitch.IsOn = _desktop.Discord;
        AlertsSwitch.IsOn = _desktop.NewEpisodeAlerts;
        TraySwitch.IsOn = _desktop.CloseToTray;
        StartupSwitch.IsOn = StartWithWindows.IsOn;
        _showing = false;
    }

    private async void OnDiscordToggled(object sender, RoutedEventArgs e)
    {
        if (!_showing) await _desktop.SetDiscordAsync(DiscordSwitch.IsOn);
    }

    private async void OnAlertsToggled(object sender, RoutedEventArgs e)
    {
        if (_showing) return;
        await _desktop.SetNewEpisodeAlertsAsync(AlertsSwitch.IsOn);
        if (AlertsSwitch.IsOn) _ = AppServices.Get<EpisodeAlerts>().CheckAsync();
    }

    private async void OnTrayToggled(object sender, RoutedEventArgs e)
    {
        if (!_showing) await _desktop.SetCloseToTrayAsync(TraySwitch.IsOn);
    }

    private void OnStartupToggled(object sender, RoutedEventArgs e)
    {
        if (_showing) return;
        try { StartWithWindows.Set(StartupSwitch.IsOn); }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Log.Warn("start with Windows: couldn't change the start-up entry", error);
        }
        // Show what Windows has now, whether or not the change went through.
        _showing = true;
        StartupSwitch.IsOn = StartWithWindows.IsOn;
        _showing = false;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _account.StateChanged -= OnAccountChanged;
    }

    private void OnAccountChanged() => Ui.Post(ShowAccount);

    private void ShowAccount()
    {
        var signedIn = _account.IsSignedIn;
        AccountName.Text = signedIn ? _account.User!.Name : "Not signed in";
        AccountInfo.Text = !signedIn
            ? (_notice ?? _account.LastSyncError ?? "Your library is kept on this PC. Sign in to sync it with animee, cinemee and mangee on the web and your other devices.")
            : _account.IsOffline ? "Offline: changes are saved here and sync when you're back online."
            : _account.LastSyncError is { } error ? $"Last sync failed: {error}"
            : _account.LastSynced is { } when ? $"Lists and progress synced {Ui.Ago(when)}. The session token is kept in Windows Credential Manager."
            : "Syncing…";
        var on = signedIn ? Visibility.Visible : Visibility.Collapsed;
        var off = signedIn ? Visibility.Collapsed : Visibility.Visible;
        SyncButton.Visibility = SignOutButton.Visibility = on;
        SignInButton.Visibility = CreateButton.Visibility = off;
    }

    private async void OnSignIn(object sender, RoutedEventArgs e)
    {
        _notice = null;
        await SignInDialog.OpenAsync();
    }

    private async void OnCreateAccount(object sender, RoutedEventArgs e) => await SignInDialog.OpenAsync(createAccount: true);

    private async void OnSyncNow(object sender, RoutedEventArgs e)
    {
        SyncButton.IsEnabled = false;
        try { await _account.SyncAllAsync(); }
        finally { SyncButton.IsEnabled = true; }
    }

    private async void OnSignOut(object sender, RoutedEventArgs e)
    {
        var mode = (sender as FrameworkElement)?.Tag as string;
        var remove = mode == "remove";
        var everywhere = mode == "everywhere";
        if (remove || everywhere)
        {
            var confirm = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ElementTheme.Dark,
                Title = remove ? "Remove your library from this PC?" : "Sign out on every device?",
                Content = remove
                    ? "Your lists and progress stay in your account and come back when you sign in again. Anything not yet synced is lost."
                    : "Every browser and app signed in to this account will have to sign in again. Your library on this PC stays.",
                PrimaryButtonText = remove ? "Sign out and remove" : "Sign out everywhere",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        }
        SignOutButton.IsEnabled = false;
        try
        {
            var unsynced = await _account.SignOutAsync(everywhere, remove);
            Log.Info(everywhere ? "signed out everywhere" : "signed out");
            _notice = unsynced > 0 ? $"Signed out. {unsynced} change(s) couldn't be uploaded and stay on this PC; they sync next time you sign in." : null;
            ShowAccount();
        }
        catch (Core.Api.ApiException error)
        {
            Log.Warn("sign out failed", error);
            _notice = null;
            ShowAccount();
            AccountInfo.Text = $"Couldn't sign out everywhere: {error.Message}";
        }
        finally { SignOutButton.IsEnabled = true; }
    }

    private async Task ShowCacheAsync()
    {
        var (entries, bytes) = await AppServices.Get<ResponseCache>().StatsAsync();
        CacheInfo.Text = entries == 0
            ? "Nothing saved yet."
            : $"{entries:N0} saved answers, {bytes / 1024.0 / 1024.0:0.0} MB. Used to open pages instantly and when you're offline; older than 30 days is removed automatically.";
    }

    private async void OnClearCache(object sender, RoutedEventArgs e)
    {
        var removed = await AppServices.Get<ResponseCache>().ClearAsync();
        Log.Info($"cache cleared ({removed} entries)");
        await ShowCacheAsync();
    }

    private async void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppServices.DataFolder);
        await Windows.System.Launcher.LaunchFolderPathAsync(AppServices.DataFolder);
    }
}
