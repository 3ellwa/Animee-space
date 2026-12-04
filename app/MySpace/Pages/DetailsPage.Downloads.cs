using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Navigation;
using MySpace.Core.Downloads;
using MySpace.Core.Models;
using MySpace.Core.Sites;
using MySpace.Services;

namespace MySpace.Pages;

/// <summary>
/// Downloads on the title page: a button beside each episode or chapter, and a menu above the list
/// for downloading them all (or the unwatched ones) and deleting this title's downloads.
/// </summary>
public sealed partial class DetailsPage
{
    /// <summary>Above this many at once, say how much space it takes before starting.</summary>
    private const int AskAbove = 12;

    private readonly DownloadManager _downloads = AppServices.Get<DownloadManager>();
    private readonly DispatcherQueue _ui = DispatcherQueue.GetForCurrentThread();
    private readonly Dictionary<int, Button> _downloadButtons = [];

    /// <summary>Anime episodes and manga chapters can be downloaded; movies and TV can't.</summary>
    private bool CanDownload => ViewModel?.Site.Site is Site.Animee or Site.Mangee;

    private bool Reading => ViewModel.Site.IsReading;

    private DownloadKind Kind => Reading ? DownloadKind.Chapter : DownloadKind.Episode;

    private DownloadRecord? DownloadOf(int number) => _downloads.Find(ViewModel.Site.Site, ViewModel.Id, Kind, number);

    private List<DownloadRecord> TitleDownloads()
    {
        var site = ViewModel.Site.Name;
        return [.. _downloads.Items.Where(r => r.Site == site && r.TitleId == ViewModel.Id && r.Kind == Kind)];
    }

    private void StartDownloads()
    {
        DownloadAllButton.Visibility = CanDownload ? Visibility.Visible : Visibility.Collapsed;
        if (!CanDownload) return;
        _downloads.Changed += OnDownloadChanged;
        _downloads.ListChanged += OnDownloadListChanged;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _downloads.Changed -= OnDownloadChanged;
        _downloads.ListChanged -= OnDownloadListChanged;
    }

    private void OnDownloadChanged(DownloadRecord record)
    {
        if (record.TitleId != ViewModel.Id || record.Site != ViewModel.Site.Name) return;
        _ui.TryEnqueue(() => { if (_downloadButtons.TryGetValue(record.Number, out var button)) ShowDownload(button, record.Number); });
    }

    private void OnDownloadListChanged() => _ui.TryEnqueue(() =>
    {
        foreach (var (number, button) in _downloadButtons) ShowDownload(button, number);
    });

    /// <summary>Sets up a row's download button (called from <see cref="OnEpisodePrepared"/>).</summary>
    private void PrepareDownloadButton(Button button, int number)
    {
        if (!CanDownload || number <= 0) { button.Visibility = Visibility.Collapsed; return; }
        button.Visibility = Visibility.Visible;
        _downloadButtons[number] = button;
        ShowDownload(button, number);
    }

    private void OnEpisodeClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        if (args.Element is Grid { Children.Count: 2 } row && row.Children[1] is Button { Tag: int number } button
            && _downloadButtons.TryGetValue(number, out var known) && known == button)
            _downloadButtons.Remove(number);
    }

    private void ShowDownload(Button button, int number)
    {
        if (button.Content is not StackPanel { Children: [FontIcon icon, TextBlock text] }) return;
        var record = DownloadOf(number);
        var (glyph, label, tip) = DownloadActions.Look(record, Reading);
        icon.Glyph = glyph;
        text.Text = label ?? "";
        text.Visibility = label is null ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(button, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tip);
    }

    private async void OnEpisodeDownload(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int number } button) return;
        var record = DownloadOf(number);
        if (record is null) { await QueueAsync([number]); return; }

        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        switch (record.State)
        {
            case DownloadState.Done:
                Add(Reading ? "Read" : "Play", () => Navigation.ToEpisode(ViewModel.Site.Site, ViewModel.Id, number));
                Add("Delete this download", async () => await _downloads.DeleteAsync(record));
                break;
            case DownloadState.Downloading or DownloadState.Queued:
                Add("Pause", () => _downloads.Pause(record));
                Add("Cancel and delete", async () => await _downloads.DeleteAsync(record));
                break;
            default:
                Add(record.State == DownloadState.Failed ? "Try again" : "Resume", () => _downloads.Resume(record));
                Add("Delete", async () => await _downloads.DeleteAsync(record));
                break;
        }
        menu.ShowAt(button);

        void Add(string text, Action click)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) => click();
            menu.Items.Add(item);
        }
    }

    private void OnDownloadAllOpening(object? sender, object e)
    {
        DownloadAllMenu.Items.Clear();
        var numbers = ViewModel.Episodes.Select(ep => ep.Number).Where(n => n > 0).Distinct().Order().ToList();
        var missing = numbers.Where(n => DownloadOf(n) is null).ToList();
        var watched = _entry?.WatchedEpisodes ?? [];
        var unwatched = missing.Where(n => !watched.Contains(n)).ToList();
        var noun = Reading ? "chapters" : "episodes";

        if (missing.Count > 0)
            Add($"Download all {noun}{FromServer} ({missing.Count}, {Estimate(missing.Count)})", async () => await QueueAsync(missing));
        if (unwatched.Count > 0 && unwatched.Count < missing.Count)
            Add($"Download {(Reading ? "unread" : "unwatched")} {noun}{FromServer} ({unwatched.Count}, {Estimate(unwatched.Count)})", async () => await QueueAsync(unwatched));
        if (missing.Count == 0)
            DownloadAllMenu.Items.Add(new MenuFlyoutItem { Text = $"All listed {noun} are downloaded or downloading", IsEnabled = false });

        var mine = TitleDownloads();
        var active = mine.Where(r => r.State is DownloadState.Downloading or DownloadState.Queued).ToList();
        if (active.Count > 0)
            Add($"Pause this title's downloads ({active.Count})", () => _downloads.PauseMany(active));
        if (mine.Count > 0)
        {
            DownloadAllMenu.Items.Add(new MenuFlyoutSeparator());
            Add($"Delete this title's downloads ({mine.Count}, {DownloadsPage.Size(mine.Sum(r => r.Bytes))})", async () => await DeleteTitleDownloadsAsync(mine));
        }
        DownloadAllMenu.Items.Add(new MenuFlyoutSeparator());
        if (!Reading)
        {
            // Which server episodes come from; remembered for next time.
            var settings = AppServices.Get<DesktopSettings>();
            var from = new MenuFlyoutSubItem { Text = "Download from" };
            foreach (var server in new[] { AppServices.DownloadEpisodeSource, AppServices.BorrowsSubtitles })
            {
                var item = new RadioMenuFlyoutItem { Text = DownloadActions.ServerLabel(server), GroupName = "dlserver", IsChecked = settings.DownloadServer == server };
                item.Click += async (_, _) => await settings.SetDownloadServerAsync(server);
                from.Items.Add(item);
            }
            DownloadAllMenu.Items.Add(from);
            Add("Download quality…", () => Navigation.GoSection(typeof(SettingsPage)));
        }
        Add("All downloads", () => Navigation.GoSection(typeof(DownloadsPage)));

        void Add(string text, Action click)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) => click();
            DownloadAllMenu.Items.Add(item);
        }
    }

    /// <summary>" from Noor" (episodes: the server chosen under "Download from").</summary>
    private string FromServer => Reading ? ""
        : AppServices.Get<DesktopSettings>().DownloadServer == AppServices.BorrowsSubtitles ? " from Noor" : " from Sora";

    /// <summary>"about 3.5 GB" for this many episodes or chapters.</summary>
    private string Estimate(int count) => "about " + DownloadEstimate.Describe(count * (Reading
        ? DownloadEstimate.ChapterBytes(fullQuality: false)
        : DownloadEstimate.EpisodeBytes(DownloadActions.HeightFor(AppServices.Get<DesktopSettings>().DownloadServer), ViewModel.Title?.Duration)));

    /// <summary>Puts episodes or chapters in the download queue, asking first when it's a lot.</summary>
    private async Task QueueAsync(IReadOnlyList<int> numbers)
    {
        if (ViewModel.Title is not { } title || numbers.Count == 0) return;
        if (numbers.Count > AskAbove)
        {
            var noun = Reading ? "chapters" : "episodes";
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ElementTheme.Dark,
                Title = $"Download {numbers.Count} {noun}?",
                Content = (Reading ? $"That's {Estimate(numbers.Count)}." : $"At {DownloadActions.EpisodeEstimate(title, numbers.Count)}.")
                    + $" They download one after another, even while you browse; pause or delete them in Downloads.",
                PrimaryButtonText = "Download",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        }

        // A whole series is hundreds of small files to write: off the UI thread, one list change.
        if (Reading)
        {
            var full = await DownloadActions.FullQualityChaptersAsync();
            var wanted = numbers.ToHashSet();
            var chapters = ViewModel.Episodes.Where(c => wanted.Contains(c.Number)).DistinctBy(c => c.Number)
                .Select(c => (c, (string?)DownloadActions.ChapterCredit(c))).ToList();
            await Task.Run(() => _downloads.AddChapters(title, chapters, full));
        }
        else
        {
            var match = DownloadActions.MatchFor(title);
            var server = AppServices.Get<DesktopSettings>().DownloadServer;
            if (server == AppServices.BorrowsSubtitles && numbers.Count > 1 && await NoorProblemAsync(match, numbers[0]) is { } problem)
            {
                var fallback = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    RequestedTheme = ElementTheme.Dark,
                    Title = "Noor can't download this",
                    Content = $"Noor, episode {numbers[0]}: {problem} Download from Sora instead (Japanese and English audio, English subtitles)?",
                    PrimaryButtonText = "Download from Sora",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary,
                };
                if (await fallback.ShowAsync() != ContentDialogResult.Primary) return;
                server = AppServices.DownloadEpisodeSource;
            }
            var height = DownloadActions.HeightFor(server);
            await Task.Run(() => _downloads.AddEpisodes(title, match, numbers, height, server));
        }
    }

    /// <summary>
    /// A quick look before queueing a whole series from Noor: null when it has the episode (or it
    /// can't be told), else why not ("Episode 3 isn't on this server.").
    /// </summary>
    private static async Task<string?> NoorProblemAsync(Core.Playback.AnimeTitle match, int episode)
    {
        var noor = AppServices.Get<PlaybackSources>().For(Site.Animee).FirstOrDefault(s => s.Id == AppServices.BorrowsSubtitles);
        if (noor is null) return "This server isn't available.";
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try { await noor.GetStreamAsync(match, episode, dub: false, limit.Token); return null; }
        catch (Core.Playback.PlaybackException error) { return error.Message; }
        // Slow or offline: let the downloads try and report for themselves.
        catch (Exception error) when (error is OperationCanceledException or HttpRequestException) { return null; }
    }

    private async Task DeleteTitleDownloadsAsync(IReadOnlyList<DownloadRecord> records)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ElementTheme.Dark,
            Title = $"Delete {records.Count} download{(records.Count == 1 ? "" : "s")}?",
            Content = $"{ViewModel.Title?.DisplayName}: the downloaded files ({DownloadsPage.Size(records.Sum(r => r.Bytes))}) are removed from this PC. Your progress stays.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await _downloads.DeleteManyAsync(records);
    }
}
