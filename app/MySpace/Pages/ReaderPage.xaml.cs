using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using MySpace.Core.Account;
using MySpace.Core.Api;
using MySpace.Core.Downloads;
using MySpace.Core.Library;
using MySpace.Core.Models;
using MySpace.Core.Presence;
using MySpace.Core.Sites;
using MySpace.Services;
using VirtualKey = Windows.System.VirtualKey;

namespace MySpace.Pages;

/// <summary>
/// mangee's reader, following the website's: one long column you scroll (the default) or one page
/// at a time, smaller "data saver" images or full quality. Your place is saved as the chapter and
/// the page, so Continue opens right there; a chapter counts as read once you reach its last page.
/// Page addresses expire after about 15 minutes; a page that fails to load gets fresh ones once.
/// </summary>
public sealed partial class ReaderPage : Page
{
    private readonly LibraryService _library = AppServices.Get<LibraryService>();
    private readonly LibraryStore _store = AppServices.Get<LibraryStore>();
    private readonly AccountService _account = AppServices.Get<AccountService>();
    private readonly DispatcherQueueTimer _saveTimer;
    private readonly Presence _presence = AppServices.Get<Presence>();
    private readonly DownloadManager _downloads = AppServices.Get<DownloadManager>();
    private readonly DispatcherQueue _ui = DispatcherQueue.GetForCurrentThread();

    private PlayRequest _request = null!;
    private SiteApiClient _site = null!;
    private Title? _title;
    private List<Episode> _chapters = [];
    private Episode? _current;
    private List<string> _pages = [];
    private int _page;
    private bool _scrollMode = true;
    private bool _fullQuality;
    private bool _retried;
    private CancellationTokenSource? _loading;
    /// <summary>Set while the open chapter is read from its download (pages are file paths then).</summary>
    private DownloadRecord? _local;

    public ReaderPage()
    {
        InitializeComponent();
        _saveTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _saveTimer.Interval = TimeSpan.FromSeconds(1);
        _saveTimer.IsRepeating = false;
        _saveTimer.Tick += async (_, _) => await SaveAsync();
        KeyDown += OnKey;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is not PlayRequest request) return;
        _request = request;
        _site = AppServices.Get<SiteClients>()[request.Site];
        _scrollMode = await _store.GetValueAsync("reader.mode") != "pages";
        _fullQuality = await _store.GetValueAsync("reader.quality") == "data";
        UpdateButtons();
        _downloads.Changed += OnDownloadChanged;
        _downloads.ListChanged += OnDownloadListChanged;
        DownloadActions.Open = DownloadActions.Key(Site.Mangee, _request.Id);
        await StartAsync();
    }

    protected override async void OnNavigatingFrom(NavigatingCancelEventArgs e)
    {
        base.OnNavigatingFrom(e);
        _loading?.Cancel();
        _downloads.Changed -= OnDownloadChanged;
        _downloads.ListChanged -= OnDownloadListChanged;
        DownloadActions.Open = null;
        if (_saveTimer.IsRunning) { _saveTimer.Stop(); await SaveAsync(); }
        _ = _account.FlushAsync();
        _presence.Browsing(Site.Mangee);
    }

    private async Task StartAsync()
    {
        ShowStatus("Opening…", busy: true);
        try
        {
            _title = (await _site.GetTitleAsync(_request.Id)).Value;
            TitleText.Text = _title.DisplayName;
            _chapters = (await _site.GetEpisodesAsync(_request.Id)).Value.Episodes.Where(c => c.Number > 0).OrderBy(c => c.Number).ToList();
        }
        catch (ApiException error) when (DownloadedChapters() is { Count: > 0 } saved)
        {
            // Offline and never opened here: the downloaded chapters are enough to read.
            Log.Info($"reader: title unavailable ({error.Message}); reading downloads");
            var first = saved[0];
            _title = new Title { Id = first.TitleId, Name = first.TitleName, Cover = first.Cover, Format = first.Format, Year = first.Year };
            TitleText.Text = _title.DisplayName;
            _chapters = [.. saved.Select(r => new Episode { Id = $"{r.TitleId}:{r.Number}", Number = r.Number, Label = r.Label })];
        }
        catch (ApiException error)
        {
            Log.Warn("reader: title unavailable", error);
            ShowStatus(error.Message, busy: false, retry: true);
            return;
        }
        if (_chapters.Count == 0)
        {
            ShowStatus("No chapters to read here. This series has no English chapters on MangaDex, usually because it's officially licensed.", busy: false);
            return;
        }
        var entry = await _library.GetAsync(_request.Site, _request.Id);
        var chapter = _chapters.FirstOrDefault(c => c.Number == _request.Episode) ?? _chapters[0];
        var startPage = entry is { Episode: var ep, Time: > 0 } && ep == chapter.Number ? entry.Time : 0;
        await OpenChapterAsync(chapter, startPage);
    }

    // ---------- chapters ----------

    private async Task OpenChapterAsync(Episode chapter, int startPage = 0, bool atEnd = false)
    {
        _loading?.Cancel();
        var cts = _loading = new CancellationTokenSource();
        if (_saveTimer.IsRunning) { _saveTimer.Stop(); await SaveAsync(); }
        _current = chapter;
        _retried = false;
        _local = _downloads.Folder.FindDone(Site.Mangee, _request.Id, DownloadKind.Chapter, chapter.Number);
        ChapterText.Text = _local is { Credit: { } savedCredit } && chapter.Groups.Count == 0 ? savedCredit : Credit(chapter);
        UpdateButtons();
        UpdateDownloadButton();
        ShowStatus($"Loading {chapter.ShortLabel}…", busy: true);
        Scroller.Visibility = PagesView.Visibility = Visibility.Collapsed;
        try
        {
            _pages = await LoadPagesAsync(fresh: false, cts.Token);
        }
        catch (Exception error) when (error is ApiException or OperationCanceledException)
        {
            if (cts.IsCancellationRequested) return;
            Log.Warn($"reader: chapter {chapter.Number} didn't load", error);
            ShowStatus($"Couldn't load this chapter: {error.Message}", busy: false, retry: true);
            return;
        }
        if (cts.IsCancellationRequested || _current != chapter) return;
        if (_pages.Count == 0) { ShowStatus("This chapter has no pages here.", busy: false, retry: true); return; }
        _page = atEnd ? _pages.Count - 1 : Math.Clamp(startPage, 0, _pages.Count - 1);
        HideStatus();
        Draw();
        SaveSoon();
        Focus(FocusState.Programmatic);
    }

    private async Task<List<string>> LoadPagesAsync(bool fresh, CancellationToken ct)
    {
        // A downloaded chapter is read from disk.
        if (_local is { } saved && !fresh)
        {
            var files = saved.Pages.Select(p => _downloads.Folder.FileIn(saved, p)).OfType<string>().Where(File.Exists).ToList();
            if (files.Count == saved.Pages.Count && files.Count > 0) return files;
            Log.Warn($"reader: chapter {saved.Number}'s download is missing pages; loading it online");
            _local = null;
            UpdateButtons();
        }
        return (await _site.GetChapterPagesAsync($"{_request.Id}:{_current!.Number}", _fullQuality, fresh, ct)).Value.Pages;
    }

    /// <summary>This title's downloaded chapters, by number.</summary>
    private List<DownloadRecord> DownloadedChapters()
        => [.. _downloads.Items.Where(r => r.IsDone && r.Kind == DownloadKind.Chapter && r.Site == SiteInfo.Of(Site.Mangee).Name && r.TitleId == _request.Id).OrderBy(r => r.Number)];

    /// <summary>A page image, from the web or (downloaded) from a file.</summary>
    private static BitmapImage PageSource(string page, Image? target = null)
    {
        if (!Path.IsPathRooted(page)) return new BitmapImage(new Uri(page));
        var image = new BitmapImage();
        _ = LoadFileAsync(image, page, target);
        return image;
    }

    private static async Task LoadFileAsync(BitmapImage image, string file, Image? target)
    {
        try
        {
            using var stream = File.OpenRead(file).AsRandomAccessStream();
            await image.SetSourceAsync(stream);
            if (target is not null) target.MinHeight = 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            Log.Warn($"reader: downloaded page {Path.GetFileName(file)} didn't open", error);
        }
    }

    private Episode? Neighbour(int step)
    {
        var i = _current is null ? -1 : _chapters.IndexOf(_current);
        var n = i + step;
        return i >= 0 && n >= 0 && n < _chapters.Count ? _chapters[n] : null;
    }

    private static string Credit(Episode chapter) => DownloadActions.ChapterCredit(chapter);

    // ---------- drawing ----------

    private void Draw()
    {
        if (_scrollMode)
        {
            PagesView.Visibility = Visibility.Collapsed;
            Scroller.Visibility = Visibility.Visible;
            Strip.Children.Clear();
            for (var i = 0; i < _pages.Count; i++)
            {
                var image = new Image { Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform, Tag = i, MinHeight = 200 };
                image.Source = PageSource(_pages[i], image);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(image, $"Page {i + 1}");
                image.ImageFailed += OnImageFailed;
                // Once a page has its real height, the reserved space goes.
                image.ImageOpened += (s, _) => ((Image)s).MinHeight = 0;
                Strip.Children.Add(image);
            }
            var next = Neighbour(1);
            EndText.Text = next is null ? "That's the latest chapter here." : $"End of {_current!.ShortLabel}.";
            EndNextButton.Content = next is null ? "" : $"Next: {next.ShortLabel}";
            EndNextButton.Visibility = next is null ? Visibility.Collapsed : Visibility.Visible;
            EndPanel.Visibility = Visibility.Visible;
            var start = _page;
            Scroller.ChangeView(null, 0, null, disableAnimation: true);
            if (start > 0) ScrollToPageWhenLaidOut(start);
        }
        else
        {
            Scroller.Visibility = Visibility.Collapsed;
            PagesView.Visibility = Visibility.Visible;
            ShowPage();
        }
        UpdatePageText();
    }

    /// <summary>Pages above have no height until they load; wait for them before jumping to your page.</summary>
    private async void ScrollToPageWhenLaidOut(int page)
    {
        for (var tries = 0; tries < 40 && _scrollMode && page < Strip.Children.Count; tries++)
        {
            var above = Strip.Children.Take(page).OfType<Image>();
            if (above.All(i => i.MinHeight == 0)) break;
            await Task.Delay(150);
        }
        if (!_scrollMode || page >= Strip.Children.Count) return;
        var target = Strip.Children[page].TransformToVisual(Strip).TransformPoint(new Windows.Foundation.Point(0, 0));
        Scroller.ChangeView(null, target.Y * Scroller.ZoomFactor, null, disableAnimation: true);
        _page = page;
        UpdatePageText();
    }

    private void ShowPage()
    {
        PageImage.Source = PageSource(_pages[_page]);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PageImage, $"Page {_page + 1}");
        // Load the next two now so turning is instant.
        foreach (var n in new[] { _page + 1, _page + 2 })
            if (n < _pages.Count && !Path.IsPathRooted(_pages[n])) _ = new BitmapImage(new Uri(_pages[n])) { CreateOptions = BitmapCreateOptions.None };
        UpdatePageText();
        SaveSoon();
    }

    private void Turn(int step)
    {
        var n = _page + step;
        if (n < 0) { if (Neighbour(-1) is { } prev) _ = OpenChapterAsync(prev, atEnd: true); return; }
        if (n >= _pages.Count)
        {
            if (Neighbour(1) is { } next) _ = OpenChapterAsync(next);
            else ShowStatusBriefly("That's the latest chapter here.");
            return;
        }
        _page = n;
        ShowPage();
    }

    /// <summary>The page in the middle of the window is the page you're on.</summary>
    private void OnScrolled(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (!_scrollMode || Strip.Children.Count == 0) return;
        var middle = Scroller.ActualHeight / 2;
        for (var i = 0; i < Strip.Children.Count; i++)
        {
            var element = (FrameworkElement)Strip.Children[i];
            var top = element.TransformToVisual(Scroller).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            if (top <= middle && top + element.ActualHeight * Scroller.ZoomFactor > middle)
            {
                if (_page != i) { _page = i; UpdatePageText(); SaveSoon(); }
                return;
            }
        }
    }

    private void UpdatePageText()
    {
        PageText.Text = _pages.Count > 0 ? $"{_page + 1} / {_pages.Count}" : "";
        PublishNow();
    }

    /// <summary>Discord status: "Reading · Ch. 12 · page 4 of 20" (pages counted from 1, as on the website).</summary>
    private void PublishNow()
    {
        if (_title is null || _current is null) return;
        var host = SiteInfo.Of(_request.Site).Host;
        _presence.Show(new NowPlaying(
            _request.Site,
            Reading: true,
            Title: _title.Name ?? _title.DisplayName,
            Episode: _current.Label ?? $"Chapter {_current.Number}",
            EpisodeTitle: _current.Name is { Length: > 0 } n && !n.StartsWith("Chapter ", StringComparison.Ordinal) ? n : "",
            Season: null,
            Number: _current.Number,
            Time: _pages.Count > 0 ? _page + 1 : null,
            Duration: _pages.Count > 0 ? _pages.Count : null,
            Paused: null,
            Cover: Uri.TryCreate(host, _title.Cover, out var cover) ? cover.ToString() : null,
            Url: DiscordActivity.TitleUrl(_request.Site, _request.Id, _title.Name)));
    }

    private void UpdateButtons()
    {
        ModeButton.Content = _scrollMode ? "Scroll" : "Pages";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ModeButton, _scrollMode ? "Reading mode: scroll" : "Reading mode: pages");
        // A downloaded chapter reads from this PC at the quality it was saved at; the switch only
        // changes chapters read online (and new downloads).
        QualityButton.Content = _local is { } saved ? (saved.FullQuality ? "Downloaded · full quality" : "Downloaded · data saver")
            : _fullQuality ? "Full quality" : "Data saver";
        QualityButton.IsEnabled = _local is null;
        ToolTipService.SetToolTip(QualityButton, _local is null ? "Smaller images load faster and use less data" : "This chapter reads from the copy on this PC");
        PrevButton.IsEnabled = Neighbour(-1) is not null;
        NextButton.IsEnabled = Neighbour(1) is not null;
    }

    private async void OnImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        // The page server's address expired: fresh addresses once, keeping your place.
        if (_retried || _current is null || _local is not null) return;
        _retried = true;
        Log.Info($"reader: a page didn't load ({e.ErrorMessage}); asking for fresh addresses");
        try
        {
            _pages = await LoadPagesAsync(fresh: true, _loading?.Token ?? default);
            Draw();
        }
        catch (Exception error) when (error is ApiException or OperationCanceledException) { Log.Warn("reader: fresh page addresses failed", error); }
    }

    // ---------- your place ----------

    private void SaveSoon()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private async Task SaveAsync()
    {
        if (_title is null || _current is null || _pages.Count == 0) return;
        var chapter = _current.Number;
        var page = _page;
        var count = _pages.Count;
        try
        {
            await _library.EditAsync(_title, e =>
            {
                e.Episode = chapter;
                e.Time = page;
                e.Duration = count;
                if (page >= count - 1) e.WatchedEpisodes.Add(chapter);
            });
        }
        catch (Exception error) { Log.Error("reader: saving your place failed", error); }
    }

    // ---------- controls ----------

    private void OnPageTapped(object sender, TappedRoutedEventArgs e)
        => Turn(e.GetPosition(PagesView).X < PagesView.ActualWidth / 2 ? -1 : 1);

    private void OnNextChapter(object sender, RoutedEventArgs e) { if (Neighbour(1) is { } c) _ = OpenChapterAsync(c); }
    private void OnPreviousChapter(object sender, RoutedEventArgs e) { if (Neighbour(-1) is { } c) _ = OpenChapterAsync(c); }

    private async void OnMode(object sender, RoutedEventArgs e)
    {
        _scrollMode = !_scrollMode;
        UpdateButtons();
        if (_pages.Count > 0) Draw();
        await _store.SetValueAsync("reader.mode", _scrollMode ? "scroll" : "pages");
    }

    private async void OnQuality(object sender, RoutedEventArgs e)
    {
        _fullQuality = !_fullQuality;
        UpdateButtons();
        await _store.SetValueAsync("reader.quality", _fullQuality ? "data" : "data-saver");
        if (_current is not null) await OpenChapterAsync(_current, _page);
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        var handled = true;
        switch (e.Key)
        {
            case VirtualKey.Right or VirtualKey.Space when !_scrollMode: Turn(1); break;
            case VirtualKey.Left when !_scrollMode: Turn(-1); break;
            case VirtualKey.N: OnNextChapter(this, new RoutedEventArgs()); break;
            case VirtualKey.P: OnPreviousChapter(this, new RoutedEventArgs()); break;
            case VirtualKey.M: OnMode(this, new RoutedEventArgs()); break;
            case VirtualKey.Escape: Navigation.GoBack(); break;
            default: handled = false; break;
        }
        e.Handled = handled;
    }

    private void OnBack(object sender, RoutedEventArgs e) => Navigation.GoBack();

    private async void OnRetry(object sender, RoutedEventArgs e)
    {
        if (_title is null || _chapters.Count == 0) await StartAsync();
        else if (_current is not null) await OpenChapterAsync(_current, _page);
    }

    private void ShowStatus(string text, bool busy, bool retry = false)
    {
        StatusPanel.Visibility = Visibility.Visible;
        StatusText.Text = text;
        Spinner.IsActive = busy;
        Spinner.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        RetryButton.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
    }

    private void HideStatus() => StatusPanel.Visibility = Visibility.Collapsed;

    private async void ShowStatusBriefly(string text)
    {
        ShowStatus(text, busy: false);
        await Task.Delay(2000);
        if (StatusText.Text == text) HideStatus();
    }
}
