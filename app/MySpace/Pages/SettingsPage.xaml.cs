using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MySpace.Core.Data;
using MySpace.Services;

namespace MySpace.Pages;

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        InitializeComponent();
        FolderInfo.Text = AppServices.DataFolder;
        VersionInfo.Text = $"{AppInfo.Name} {AppInfo.Version}";
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ShowCacheAsync();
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
