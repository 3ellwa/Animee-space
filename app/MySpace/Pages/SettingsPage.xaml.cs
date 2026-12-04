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
        RemoveWatchedSwitch.IsOn = _desktop.RemoveWatchedDownloads;
        if (DownloadQualityBox.Items.Count == 0)
            foreach (var height in DesktopSettings.DownloadQualities) DownloadQualityBox.Items.Add(new ComboBoxItem { Content = $"{height}p", Tag = height });
        DownloadQualityBox.SelectedItem = DownloadQualityBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is int h && h == _desktop.DownloadQuality);
        ShowDownloadQuality();
        ShowDownloads();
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

    // ---------- downloads ----------

    private void ShowDownloadQuality()
    {
        var height = _desktop.DownloadQuality;
        var size = Core.Downloads.DownloadEstimate.Describe(Core.Downloads.DownloadEstimate.EpisodeBytes(height, 24));
        var noor = Core.Downloads.DownloadEstimate.Describe(Core.Downloads.DownloadEstimate.EpisodeBytes(DownloadActions.NoorHeight, 24));
        DownloadQualityInfo.Text = $"About {size} for a 24-minute episode. The best the server has up to {height}p is downloaded; Noor has only 1080p (about {noor}). Chapters download at the reader's quality.";
    }

    private async void OnDownloadQualityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_showing || DownloadQualityBox.SelectedItem is not ComboBoxItem { Tag: int height }) return;
        await _desktop.SetDownloadQualityAsync(height);
        ShowDownloadQuality();
    }

    private async void OnRemoveWatchedToggled(object sender, RoutedEventArgs e)
    {
        if (_showing) return;
        await _desktop.SetRemoveWatchedDownloadsAsync(RemoveWatchedSwitch.IsOn);
        if (RemoveWatchedSwitch.IsOn) _ = AppServices.Get<DownloadCleanup>().RunAsync();
    }

    private void ShowDownloads()
    {
        var downloads = AppServices.Get<Core.Downloads.DownloadManager>();
        var items = downloads.Items;
        var bytes = downloads.Folder.TotalBytes();
        var count = items.Count(r => r.IsDone);
        DownloadsInfo.Text = (items.Count == 0 ? "Nothing downloaded yet." : $"{count:N0} downloaded, {DownloadsPage.Size(bytes)}.")
            + $" Kept in {AppServices.DownloadsFolder}. Uninstalling my space leaves them there; delete them here first if you want the space back.";
        DeleteDownloadsButton.IsEnabled = items.Count > 0 || bytes > 0;
    }

    private async void OnOpenDownloads(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppServices.DownloadsFolder);
        await Windows.System.Launcher.LaunchFolderPathAsync(AppServices.DownloadsFolder);
    }

    private async void OnDeleteAllDownloads(object sender, RoutedEventArgs e)
    {
        var downloads = AppServices.Get<Core.Downloads.DownloadManager>();
        var confirm = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ElementTheme.Dark,
            Title = "Delete all downloads?",
            Content = $"Every downloaded episode and chapter ({DownloadsPage.Size(downloads.Folder.TotalBytes())}) is removed from this PC, and downloads in progress stop. Your lists and progress stay.",
            PrimaryButtonText = "Delete all",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        DeleteDownloadsButton.IsEnabled = false;
        try
        {
            await downloads.DeleteAllAsync();
            Log.Info("downloads: deleted all");
        }
        catch (IOException error) { Log.Warn("downloads: couldn't delete everything", error); }
        ShowDownloads();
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

    // ---------- backup file ----------

    /// <summary>Largest backup file read (the website's are a few hundred KB even for big lists).</summary>
    private const long MaxBackupBytes = 20 * 1024 * 1024;

    private async void OnRestoreBackup(object sender, RoutedEventArgs e)
    {
        var replace = (sender as FrameworkElement)?.Tag as string == "replace";
        var picker = new Windows.Storage.Pickers.FileOpenPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Downloads };
        picker.FileTypeFilter.Add(".json");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;

        Core.Library.LibraryBackup backup;
        try
        {
            if (new FileInfo(file.Path).Length > MaxBackupBytes) throw new FormatException("That file is too big to be a my space backup.");
            backup = Core.Library.LibraryBackup.Parse(await File.ReadAllTextAsync(file.Path));
        }
        catch (FormatException error) { BackupInfo.Text = error.Message; return; }
        catch (IOException error)
        {
            Log.Warn("backup: couldn't read the file", error);
            BackupInfo.Text = $"Couldn't read that file: {error.Message}";
            return;
        }

        var service = Core.Sites.SiteInfo.Of(backup.Site).Label;
        if (replace)
        {
            var confirm = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ElementTheme.Dark,
                Title = $"Replace your {service} list?",
                Content = $"Every title's list status and progress in {service} is cleared, then the {backup.Entries.Count:N0} titles in this file are put back. Episodes you've watched stay ticked."
                    + (_account.IsSignedIn ? " Your account gets the same change with the next sync." : ""),
                PrimaryButtonText = "Replace",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        }

        RestoreButton.IsEnabled = false;
        try
        {
            var restored = await AppServices.Get<Core.Library.LibraryStore>().ImportBackupAsync(backup, replace);
            Log.Info($"backup: restored {restored} of {backup.Entries.Count} {backup.Site} titles ({(replace ? "replace" : "add")})");
            BackupInfo.Text = restored == 0
                ? $"Nothing new to restore: everything in that file is already in your {service} list."
                : $"{restored:N0} title{(restored == 1 ? "" : "s")} restored to {service}." + (_account.IsSignedIn ? " They sync to your account in a moment." : "");
            if (_account.IsSignedIn && restored > 0) _ = _account.SyncAllAsync();
        }
        finally { RestoreButton.IsEnabled = true; }
    }

    private async void OnSaveBackup(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string tag || !Enum.TryParse<Core.Sites.Site>(tag, out var site)) return;
        var info = Core.Sites.SiteInfo.Of(site);
        var entries = await AppServices.Get<Core.Library.LibraryStore>().AllAsync(site);
        if (entries.Count == 0) { BackupInfo.Text = $"Your {info.Label} list is empty: nothing to save."; return; }

        var picker = new Windows.Storage.Pickers.FileSavePicker
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Downloads,
            SuggestedFileName = $"{Core.Library.LibraryBackup.FileTag(site)}-backup-{DateTime.Now:yyyy-MM-dd}",
        };
        picker.FileTypeChoices.Add("Backup file", [".json"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        try
        {
            await File.WriteAllTextAsync(file.Path, Core.Library.LibraryBackup.Write(site, entries, DateTimeOffset.UtcNow));
            Log.Info($"backup: saved {entries.Count} {site} titles");
            BackupInfo.Text = $"Saved {entries.Count:N0} title{(entries.Count == 1 ? "" : "s")} from {info.Label} to {file.Name}.";
        }
        catch (IOException error)
        {
            Log.Warn("backup: couldn't save the file", error);
            BackupInfo.Text = $"Couldn't save the file: {error.Message}";
        }
    }

    private async void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppServices.DataFolder);
        await Windows.System.Launcher.LaunchFolderPathAsync(AppServices.DataFolder);
    }
}
