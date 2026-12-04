using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using MySpace.Core.Library;
using MySpace.Core.Sites;
using MySpace.Services;
using MySpace.ViewModels;

namespace MySpace.Pages;

public sealed partial class DetailsPage : Page
{
    public DetailsPage()
    {
        InitializeComponent();
    }

    public DetailsViewModel ViewModel { get; private set; } = null!;

    public Visibility HasError => Show(ViewModel?.Error is not null);
    public Visibility HasTitle => Show(ViewModel?.Title is not null);
    public Visibility HasTrailer => Show(!string.IsNullOrEmpty(ViewModel?.Title?.Trailer));
    public Visibility HasRelatedSeasons => Show(ViewModel?.RelatedSeasons.Count > 0);
    public Visibility HasTvSeasons => Show(ViewModel?.TvSeasons.Count > 1);
    public Visibility HasCast => Show(ViewModel?.Cast.Count > 0);
    public Visibility HasRelated => Show(ViewModel?.Related.Count > 0);
    public Visibility HasRecommendations => Show(ViewModel?.Recommendations.Count > 0);
    public Visibility NoEpisodes => Show(ViewModel is { EpisodesLoading: false, EpisodesError: null, Episodes.Count: 0, Title: not null });

    public string EmptyEpisodesText => ViewModel?.Site.IsReading == true
        ? "No chapters in your languages yet. Licensed series often have none here; see the official links above."
        : "No episodes listed yet.";

    private static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is not TitleRef target) return;
        ViewModel = new DetailsViewModel(AppServices.Get<SiteClients>()[target.Site], target.Id);
        ViewModel.PropertyChanged += (_, _) =>
        {
            Bindings.Update();
            MoreStory.Visibility = Show((ViewModel.Title?.Description?.Length ?? 0) > 420);
        };
        foreach (var list in new System.Collections.Specialized.INotifyCollectionChanged[] { ViewModel.RelatedSeasons, ViewModel.TvSeasons, ViewModel.Cast, ViewModel.Related, ViewModel.Recommendations, ViewModel.Episodes })
            list.CollectionChanged += (_, _) => Bindings.Update();
        ViewModel.Episodes.CollectionChanged += (_, _) => UpdatePlayButton();

        var site = ViewModel.Site;
        AccentDot.Fill = new SolidColorBrush(Controls.Colors.FromHex(site.AccentHex));
        EpisodesTitle.Text = site.IsReading ? "Chapters" : "Episodes";
        CastTitle.Text = site.Site == Site.Cinemee ? "Cast" : "Characters";
        Credit.Text = site.Site switch
        {
            Site.Cinemee => "Movie and TV data from TMDB. This product uses the TMDB API but is not endorsed or certified by TMDB.",
            Site.Mangee => "Manga data and chapters from MangaDex, translated by the scanlation groups named on each chapter.",
            _ => "",
        };
        Bindings.Update();
        BuildLibraryMenus(site);
        StartDownloads();
        await Task.WhenAll(ViewModel.LoadAsync(), ShowLibraryAsync());
    }

    // ---------- episodes ----------

    /// <summary>Every site's episodes open in the app: anime, movies and TV play, manga chapters are read.</summary>
    private bool CanPlay => true;

    private bool IsMovie => ViewModel.Site.Site == Site.Cinemee && ViewModel.Id.EndsWith('1');

    private void OnEpisodePrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is not Grid { Children: [Button button, Button download] } || button.Tag is not int number) return;
        PrepareDownloadButton(download, number);
        button.IsEnabled = CanPlay;
        var watched = _entry?.WatchedEpisodes.Contains(number) == true;
        button.Opacity = watched ? 0.6 : 1;
        var reading = ViewModel.Site.IsReading;
        ToolTipService.SetToolTip(button, CanPlay ? (watched ? (reading ? "Read · read again" : "Watched · play again") : reading ? "Read" : "Play") : null);
    }

    /// <summary>Continue where you were, the next unwatched episode, or episode 1.</summary>
    private int? PlayTarget()
    {
        if (!CanPlay) return null;
        var numbers = ViewModel.Episodes.Select(ep => ep.Number).Where(n => n > 0).Order().ToList();
        if (_entry is { Episode: > 0 } entry)
        {
            var finished = entry.WatchedEpisodes.Contains(entry.Episode) && (entry.Duration == 0 || entry.Time == 0 || entry.Time > entry.Duration * 0.85);
            if (!finished) return entry.Episode;
            var next = numbers.FirstOrDefault(n => n > entry.Episode);
            if (next > 0) return next;
        }
        return numbers.Count > 0 ? numbers[0] : null;
    }

    private void UpdatePlayButton()
    {
        var target = PlayTarget();
        PlayButton.Visibility = target is null ? Visibility.Collapsed : Visibility.Visible;
        if (target is { } n)
        {
            var started = _entry is { Episode: > 0 } e && e.Episode == n && e.Time > 0;
            PlayText.Text = ViewModel.Site.IsReading ? (started ? "Continue reading" : $"Read chapter {n}")
                : IsMovie ? (started ? "Resume" : "Watch")
                : started ? $"Continue episode {n}" : $"Watch episode {n}";
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PlayButton, PlayText.Text);
        }
    }

    private void OnPlay(object sender, RoutedEventArgs e)
    {
        if (PlayTarget() is { } n) Navigation.ToEpisode(ViewModel.Site.Site, ViewModel.Id, n);
    }

    private void OnEpisodeClick(object sender, RoutedEventArgs e)
    {
        if (CanPlay && (sender as FrameworkElement)?.Tag is int number) Navigation.ToEpisode(ViewModel.Site.Site, ViewModel.Id, number);
    }

    // ---------- library ----------

    private static readonly ListStatus[] ListChoices =
        [ListStatus.Watching, ListStatus.Planning, ListStatus.Completed, ListStatus.OnHold, ListStatus.Dropped, ListStatus.NotInterested];

    private LibraryEntry? _entry;

    private void BuildLibraryMenus(SiteInfo site)
    {
        ListMenu.Items.Clear();
        foreach (var status in ListChoices)
        {
            var item = new RadioMenuFlyoutItem { Text = LibraryEntry.StatusLabel(status, site.Site), GroupName = "list", Tag = status };
            item.Click += OnListChoice;
            ListMenu.Items.Add(item);
        }
        ListMenu.Items.Add(new MenuFlyoutSeparator());
        var remove = new MenuFlyoutItem { Text = "Remove from library", Tag = "remove" };
        remove.Click += OnRemoveFromLibrary;
        ListMenu.Items.Add(remove);

        RatingMenu.Items.Clear();
        for (var r = 10; r >= 1; r--)
        {
            var item = new RadioMenuFlyoutItem { Text = $"{r} / 10", GroupName = "rating", Tag = r };
            item.Click += OnRatingChoice;
            RatingMenu.Items.Add(item);
        }
        RatingMenu.Items.Add(new MenuFlyoutSeparator());
        var clear = new MenuFlyoutItem { Text = "Clear rating", Tag = 0 };
        clear.Click += OnRatingChoice;
        RatingMenu.Items.Add(clear);
    }

    private async Task ShowLibraryAsync()
    {
        try { _entry = await AppServices.Get<LibraryService>().GetAsync(ViewModel.Site.Site, ViewModel.Id); }
        catch (Exception error) { Log.Error("reading the library entry failed", error); _entry = null; }
        ShowEntry();
    }

    private void ShowEntry()
    {
        UpdatePlayButton();
        var site = ViewModel.Site.Site;
        var status = _entry?.Status ?? ListStatus.None;
        var listed = status != ListStatus.None;
        ListText.Text = listed ? LibraryEntry.StatusLabel(status, site) : "Add to library";
        ListIcon.Glyph = listed ? "\uE73E" : "\uE710";
        foreach (var item in ListMenu.Items.OfType<RadioMenuFlyoutItem>()) item.IsChecked = item.Tag is ListStatus s && s == status;
        ListMenu.Items.OfType<MenuFlyoutItem>().First(i => i.Tag is "remove").IsEnabled = _entry is { IsEmpty: false };

        var favourite = _entry?.IsFavourite == true;
        FavouriteButton.IsChecked = favourite;
        FavouriteIcon.Glyph = favourite ? "\uEB52" : "\uEB51";
        ToolTipService.SetToolTip(FavouriteButton, favourite ? "Remove from favourites" : "Add to favourites");

        var rating = _entry?.Rating ?? 0;
        RatingText.Text = rating > 0 ? $"{rating} / 10" : "Rate";
        foreach (var item in RatingMenu.Items.OfType<RadioMenuFlyoutItem>()) item.IsChecked = item.Tag is int r && r == rating;
    }

    private async Task EditLibraryAsync(Func<LibraryService, Core.Models.Title, Task<LibraryEntry>> edit)
    {
        if (ViewModel.Title is not { } title) return;
        try { _entry = await edit(AppServices.Get<LibraryService>(), title); }
        catch (Exception error) { Log.Error("library change failed", error); }
        ShowEntry();
    }

    private async void OnListChoice(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ListStatus status)
            await EditLibraryAsync((library, title) => library.SetStatusAsync(title, status));
    }

    private async void OnFavourite(object sender, RoutedEventArgs e)
    {
        var favourite = FavouriteButton.IsChecked == true;
        await EditLibraryAsync((library, title) => library.SetFavouriteAsync(title, favourite));
    }

    private async void OnRatingChoice(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is int rating)
            await EditLibraryAsync((library, title) => library.SetRatingAsync(title, rating));
    }

    private async void OnRemoveFromLibrary(object sender, RoutedEventArgs e)
    {
        try
        {
            await AppServices.Get<LibraryService>().RemoveAsync(ViewModel.Site.Site, ViewModel.Id);
            _entry = null;
        }
        catch (Exception error) { Log.Error("removing from library failed", error); }
        ShowEntry();
    }

    private void OnToggleStory(object sender, RoutedEventArgs e)
    {
        var expanded = Story.MaxLines == 0;
        Story.MaxLines = expanded ? 5 : 0;
        MoreStory.Content = expanded ? "Read more" : "Show less";
    }

    private void OnSeasonClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id }) Navigation.ToTitle(ViewModel.Site.Site, id);
    }

    private async void OnTrailer(object sender, RoutedEventArgs e)
    {
        var id = ViewModel.Title?.Trailer;
        if (id is null || !System.Text.RegularExpressions.Regex.IsMatch(id, "^[A-Za-z0-9_-]{6,20}$")) return;
        await Windows.System.Launcher.LaunchUriAsync(new Uri($"https://www.youtube.com/watch?v={id}"));
    }

    private async void OnOfficialLink(object sender, RoutedEventArgs e)
    {
        // Only https links from the catalogue (already filtered in the view model) open, in the browser.
        if (sender is FrameworkElement { Tag: string url } && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
            await Windows.System.Launcher.LaunchUriAsync(uri);
    }
}
