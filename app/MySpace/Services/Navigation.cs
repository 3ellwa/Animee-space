using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using MySpace.Core.Sites;
using MySpace.Pages;

namespace MySpace.Services;

public sealed record TitleRef(Site Site, string Id);

/// <summary>Moves the main frame between pages. Set up by the main window.</summary>
public static class Navigation
{
    private static Frame? _frame;

    public static event Action? Navigated;

    public static void Attach(Frame frame)
    {
        _frame = frame;
        frame.Navigated += (_, _) => Navigated?.Invoke();
    }

    public static bool CanGoBack => _frame?.CanGoBack ?? false;

    public static void GoBack()
    {
        if (_frame?.CanGoBack == true) _frame.GoBack();
    }

    public static void ToTitle(Site site, string id) => Go(typeof(DetailsPage), new TitleRef(site, id));

    public static void ToSearch(string text) => Go(typeof(SearchPage), text);

    public static void Go(Type page, object? parameter = null)
    {
        if (_frame is null) return;
        // Same page with the same argument: nothing to do (keeps the back stack clean).
        if (_frame.CurrentSourcePageType == page && Equals(_frame.Tag, parameter)) return;
        _frame.Tag = parameter;
        _frame.Navigate(page, parameter, new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromRight });
    }

    /// <summary>Top-level sections replace each other without a slide.</summary>
    public static void GoSection(Type page, object? parameter = null)
    {
        if (_frame is null) return;
        if (_frame.CurrentSourcePageType == page && Equals(_frame.Tag, parameter)) return;
        _frame.Tag = parameter;
        _frame.Navigate(page, parameter, new EntranceNavigationTransitionInfo());
    }
}
