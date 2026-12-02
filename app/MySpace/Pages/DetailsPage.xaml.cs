using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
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
        await ViewModel.LoadAsync();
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
