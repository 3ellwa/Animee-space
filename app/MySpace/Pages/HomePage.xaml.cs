using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MySpace.Services;
using MySpace.ViewModels;

namespace MySpace.Pages;

public sealed partial class HomePage : Page
{
    public HomePage()
    {
        ViewModel = new HomeViewModel(AppServices.Get<SiteClients>());
        ViewModel.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(HomeViewModel.Spotlight)) Bindings.Update(); };
        InitializeComponent();
    }

    public HomeViewModel ViewModel { get; }

    public Visibility HasSpotlight => ViewModel.Spotlight is null ? Visibility.Collapsed : Visibility.Visible;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadAsync();
    }

    private void OnSpotlightClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Spotlight is { } title) Navigation.ToTitle(title.Site, title.Id);
    }

    private async void OnRefreshRequested(RefreshContainer sender, RefreshRequestedEventArgs args)
    {
        using var deferral = args.GetDeferral();
        await ViewModel.RefreshAsync();
    }
}
