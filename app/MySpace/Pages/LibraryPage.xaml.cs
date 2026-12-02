using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MySpace.Core.Account;
using MySpace.Core.Sites;
using MySpace.Dialogs;
using MySpace.Services;
using MySpace.ViewModels;

namespace MySpace.Pages;

public sealed partial class LibraryPage : Page
{
    private readonly LibraryService _library = AppServices.Get<LibraryService>();
    private readonly AccountService _account = AppServices.Get<AccountService>();

    public LibraryPage()
    {
        ViewModel = new LibraryViewModel(_library, _account);
        InitializeComponent();
        ViewModel.Items.CollectionChanged += (_, _) => UpdateEmpty();
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(LibraryViewModel.IsSignedIn)) Bindings.Update();
        };
    }

    public LibraryViewModel ViewModel { get; }

    public Visibility SignedInVisibility => ViewModel.IsSignedIn ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SignedOutVisibility => ViewModel.IsSignedIn ? Visibility.Collapsed : Visibility.Visible;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _library.Changed += OnLibraryChanged;
        _account.StateChanged += OnAccountChanged;
        await ViewModel.LoadAsync();
        UpdateEmpty();
        _ = _account.FreshenAsync(TimeSpan.FromMinutes(2));
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _library.Changed -= OnLibraryChanged;
        _account.StateChanged -= OnAccountChanged;
    }

    private async void OnLibraryChanged() => await ViewModel.LoadAsync();

    private void OnAccountChanged() => Ui.Post(() =>
    {
        ViewModel.RaiseAccountChanged();
        Bindings.Update();
        SyncButton.IsEnabled = true;
    });

    private void UpdateEmpty()
        => EmptyLine.Visibility = !ViewModel.IsLoading && ViewModel.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void OnServiceChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var tag = sender.SelectedItem?.Tag as string;
        Site? site = tag switch { "animee" => Site.Animee, "cinemee" => Site.Cinemee, "mangee" => Site.Mangee, _ => null };
        // Words follow the service: reading for manga, watching for the rest.
        if (WatchingTab is null || PlanningTab is null) return; // still loading
        WatchingTab.Text = site == Site.Mangee ? "Reading" : "Watching";
        PlanningTab.Text = site == Site.Mangee ? "Plan to read" : "Plan to watch";
        ViewModel.Service = site;
    }

    private void OnViewChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem?.Tag is string tag && Enum.TryParse<LibraryView>(tag, out var view)) ViewModel.View = view;
    }

    private async void OnSyncNow(object sender, RoutedEventArgs e)
    {
        SyncButton.IsEnabled = false;
        try { await ViewModel.SyncNowAsync(); }
        finally { SyncButton.IsEnabled = true; }
    }

    private async void OnSignIn(object sender, RoutedEventArgs e) => await SignInDialog.OpenAsync();
}
