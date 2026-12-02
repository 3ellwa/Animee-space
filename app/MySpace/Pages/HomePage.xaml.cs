using System.Collections.ObjectModel;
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

    public ObservableCollection<LibraryItem> Continue { get; } = [];

    public Visibility HasSpotlight => ViewModel.Spotlight is null ? Visibility.Collapsed : Visibility.Visible;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var library = AppServices.Get<LibraryService>();
        library.Changed -= OnLibraryChanged;
        library.Changed += OnLibraryChanged;
        await Task.WhenAll(ViewModel.LoadAsync(), LoadContinueAsync());
    }

    private async void OnLibraryChanged() => await LoadContinueAsync();

    private async Task LoadContinueAsync()
    {
        try
        {
            var items = await AppServices.Get<LibraryService>().GetContinueAsync();
            Continue.Clear();
            foreach (var item in items) Continue.Add(item);
            ContinueSection.Visibility = Continue.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception error)
        {
            // The rest of Home still works; the library problem is in the log.
            Log.Error("continue row failed", error);
        }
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
