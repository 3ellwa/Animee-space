using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using MySpace.Core.Sites;
using MySpace.Services;
using MySpace.ViewModels;

namespace MySpace.Pages;

/// <summary>Anime, Movies &amp; TV or Manga. One page instance serves all three; each keeps its own state.</summary>
public sealed partial class BrowsePage : Page
{
    private static readonly Dictionary<Site, BrowseViewModel> Models = [];

    public BrowsePage()
    {
        ViewModel = ModelFor(Site.Animee);
        InitializeComponent();
    }

    public BrowseViewModel ViewModel { get; private set; }
    public Site Site => ViewModel.Site.Site;

    public string SourceNote => ViewModel.Site.Site switch
    {
        Site.Animee => "from animee",
        Site.Cinemee => "from cinemee · data by TMDB",
        Site.Mangee => "from mangee · data by MangaDex",
        _ => "",
    };

    public Visibility HasTypes => ViewModel.Options.Types.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HasStatuses => ViewModel.Options.Statuses.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HasLetters => ViewModel.Options.SupportsLetter ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HasError => ViewModel.Error is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility IsEmpty => ViewModel.BrowseStarted && !ViewModel.IsLoading && ViewModel.Error is null && ViewModel.Results.Count == 0
        ? Visibility.Visible : Visibility.Collapsed;

    private static BrowseViewModel ModelFor(Site site)
    {
        if (!Models.TryGetValue(site, out var model))
            Models[site] = model = new BrowseViewModel(AppServices.Get<SiteClients>()[site]);
        return model;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var site = e.Parameter is Site s ? s : Site.Animee;
        ViewModel.PropertyChanged -= OnModelChanged;
        ViewModel = ModelFor(site);
        ViewModel.PropertyChanged += OnModelChanged;
        AccentDot.Fill = new SolidColorBrush(Controls.Colors.FromHex(ViewModel.Site.AccentHex));
        Bindings.Update();
        var tab = ViewModel.IsBrowsing ? BrowseTab : DiscoverTab;
        if (Tabs.SelectedItem != tab) Tabs.SelectedItem = tab; // raises SelectionChanged, which shows it
        else await ShowTabAsync();
    }

    private void OnModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BrowseViewModel.Error) or nameof(BrowseViewModel.IsLoading)) Bindings.Update();
    }

    private async void OnTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) => await ShowTabAsync();

    private async Task ShowTabAsync()
    {
        var browsing = Tabs.SelectedItem == BrowseTab;
        ViewModel.IsBrowsing = browsing;
        DiscoverPanel.Visibility = browsing ? Visibility.Collapsed : Visibility.Visible;
        BrowsePanel.Visibility = browsing ? Visibility.Visible : Visibility.Collapsed;
        if (browsing) await ViewModel.EnsureBrowseAsync();
        else await ViewModel.LoadDiscoverAsync();
    }

    /// <summary>Endless grid: the next page loads before you reach the bottom.</summary>
    private async void OnGridScrolled(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        var remaining = GridScroller.ScrollableHeight - GridScroller.VerticalOffset;
        if (remaining < 800 && ViewModel.HasMore && !ViewModel.IsLoading && ViewModel.Error is null)
            await ViewModel.LoadMoreAsync();
    }
}
