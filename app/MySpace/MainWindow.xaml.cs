using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using MySpace.Core.Sites;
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
    public void ShowStart() => NavView.SelectedItem = NavView.MenuItems[0];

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
            case "animee": Navigation.GoSection(typeof(BrowsePage), Site.Animee); break;
            case "cinemee": Navigation.GoSection(typeof(BrowsePage), Site.Cinemee); break;
            case "mangee": Navigation.GoSection(typeof(BrowsePage), Site.Mangee); break;
            case "schedule": Navigation.GoSection(typeof(SchedulePage)); break;
        }
    }

    /// <summary>Keeps the highlighted section in step with the page shown (also after Back).</summary>
    private void OnNavigated()
    {
        AppTitleBar.IsBackButtonEnabled = Navigation.CanGoBack;
        var tag = ContentFrame.Content switch
        {
            HomePage => "home",
            BrowsePage page => page.Site.ToString().ToLowerInvariant(),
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
