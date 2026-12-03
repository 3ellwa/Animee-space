using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using MySpace.Core.Account;
using MySpace.Core.Sites;
using MySpace.Dialogs;
using MySpace.Pages;
using MySpace.Services;
using Windows.System;

namespace MySpace;

public sealed partial class MainWindow : Window
{
    private bool _syncingSelection;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        AppWindow.Title = AppInfo.Name;

        Navigation.Attach(ContentFrame);
        Navigation.Navigated += OnNavigated;

        // Keyboard: Ctrl+K / Ctrl+F search, Alt+Left back. Mouse: the back button.
        AddAccelerator(VirtualKey.K, VirtualKeyModifiers.Control, () => SearchBox.Focus(FocusState.Keyboard));
        AddAccelerator(VirtualKey.F, VirtualKeyModifiers.Control, () => SearchBox.Focus(FocusState.Keyboard));
        AddAccelerator(VirtualKey.Left, VirtualKeyModifiers.Menu, Navigation.GoBack);
        Root.PointerPressed += OnPointerPressed;
    }

    /// <summary>Shown as soon as the window exists; the first page loads after services are ready.</summary>
    public void ShowStart()
    {
        NavView.SelectedItem = NavView.MenuItems[0];
        var account = AppServices.Get<AccountService>();
        account.StateChanged += () => Ui.Post(ShowAccount);
        account.SessionExpired += () => Ui.Post(() => Log.Info("session ended by the server"));
        ShowAccount();
        // Coming back to the window picks up changes made on other devices.
        Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated) _ = account.FreshenAsync(TimeSpan.FromMinutes(5));
        };
        // Closing uploads what is waiting (best effort, a couple of seconds at most).
        AppWindow.Closing += async (sender, e) =>
        {
            if (!account.IsSignedIn || _flushedOnClose) return;
            e.Cancel = true;
            _flushedOnClose = true;
            try { await account.FlushAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (TimeoutException) { Log.Warn("closing: sync did not finish in time; changes upload next start"); }
            catch (Exception error) { Log.Warn("closing: sync failed", error); }
            Close();
        };
    }

    private bool _flushedOnClose;

    /// <summary>Full screen for the player: no title bar, no menu, the whole display.</summary>
    /// <summary>How the player wants the window: normal, full screen, or a small always-on-top picture.</summary>
    public void SetPlayerMode(PlayerWindowMode mode)
    {
        var bare = mode != PlayerWindowMode.Normal;
        AppTitleBar.Visibility = bare ? Visibility.Collapsed : Visibility.Visible;
        Root.RowDefinitions[0].Height = bare ? new GridLength(0) : new GridLength(48);
        NavView.IsPaneVisible = !bare;
        switch (mode)
        {
            case PlayerWindowMode.FullScreen:
                AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
                break;
            case PlayerWindowMode.PictureInPicture:
                var overlay = CompactOverlayPresenter.Create();
                overlay.InitialSize = CompactOverlaySize.Medium;
                AppWindow.SetPresenter(overlay);
                break;
            default:
                AppWindow.SetPresenter(AppWindowPresenterKind.Default);
                break;
        }
    }

    private void ShowAccount()
    {
        var account = AppServices.Get<AccountService>();
        AccountItem.Content = account.User?.Name ?? "Sign in";
        ToolTipService.SetToolTip(AccountItem, account.IsSignedIn
            ? (account.IsOffline ? "Signed in · offline" : "Signed in · account settings")
            : "Sign in to sync your library");
    }

    private async void OnNavItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer?.Tag is not "account") return;
        if (AppServices.Get<AccountService>().IsSignedIn) Navigation.GoSection(typeof(SettingsPage));
        else await SignInDialog.OpenAsync();
    }

    private void AddAccelerator(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, e) => { action(); e.Handled = true; };
        Root.KeyboardAccelerators.Add(accelerator);
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Root);
        if (point.Properties.PointerUpdateKind == PointerUpdateKind.XButton1Pressed)
        {
            Navigation.GoBack();
            e.Handled = true;
        }
    }

    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_syncingSelection) return;
        if (args.IsSettingsSelected) { Navigation.GoSection(typeof(SettingsPage)); return; }
        if (args.SelectedItem is not NavigationViewItem item) return;
        switch (item.Tag as string)
        {
            case "home": Navigation.GoSection(typeof(HomePage)); break;
            case "library": Navigation.GoSection(typeof(LibraryPage)); break;
            case "animee": Navigation.GoSection(typeof(BrowsePage), Site.Animee); break;
            case "cinemee": Navigation.GoSection(typeof(BrowsePage), Site.Cinemee); break;
            case "mangee": Navigation.GoSection(typeof(BrowsePage), Site.Mangee); break;
            case "schedule": Navigation.GoSection(typeof(SchedulePage)); break;
        }
    }

    /// <summary>Keeps the highlighted section in step with the page shown (also after Back).</summary>
    private void OnNavigated(object? parameter)
    {
        AppTitleBar.IsBackButtonEnabled = Navigation.CanGoBack;
        var tag = ContentFrame.Content switch
        {
            HomePage => "home",
            LibraryPage => "library",
            // The page reads its site in OnNavigatedTo, after this runs: go by the argument.
            BrowsePage => (parameter is Site site ? site : Site.Animee).ToString().ToLowerInvariant(),
            SchedulePage => "schedule",
            _ => null,
        };
        _syncingSelection = true;
        try
        {
            if (ContentFrame.Content is SettingsPage) NavView.SelectedItem = NavView.SettingsItem;
            else if (tag is not null)
                NavView.SelectedItem = NavView.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == tag);
            else NavView.SelectedItem = null;
        }
        finally { _syncingSelection = false; }
    }

    private void OnBackRequested(TitleBar sender, object args) => Navigation.GoBack();

    private void OnPaneToggleRequested(TitleBar sender, object args) => NavView.IsPaneOpen = !NavView.IsPaneOpen;

    private void OnSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var text = (args.QueryText ?? "").Trim();
        if (text.Length > 0) Navigation.ToSearch(text);
    }
}

public enum PlayerWindowMode { Normal, FullScreen, PictureInPicture }
