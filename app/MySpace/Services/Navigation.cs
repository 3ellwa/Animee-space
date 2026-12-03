using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using MySpace.Core.Sites;
using MySpace.Pages;

namespace MySpace.Services;

public sealed record TitleRef(Site Site, string Id);

/// <summary>Play this episode (the player picks the server and audio).</summary>
public sealed record PlayRequest(Site Site, string Id, int Episode);

/// <summary>Moves the main frame between pages. Set up by the main window.</summary>
public static class Navigation
{
    private static Frame? _frame;

    /// <summary>Raised with the new page and the argument it was opened with.</summary>
    public static event Action<object?>? Navigated;

    public static void Attach(Frame frame)
    {
        _frame = frame;
        frame.Navigated += (_, e) =>
        {
            // Back and Forward don't go through Go: keep the "already showing this" check honest.
            frame.Tag = e.Parameter;
            Navigated?.Invoke(e.Parameter);
        };
        // A page that can't be built (bad markup, a failing constructor) would otherwise leave
        // the click doing nothing at all.
        frame.NavigationFailed += (_, e) =>
        {
            Log.Error($"couldn't open {e.SourcePageType.Name}", e.Exception);
            e.Handled = true;
        };
    }

    public static bool CanGoBack => _frame?.CanGoBack ?? false;

    public static void GoBack()
    {
        if (_frame?.CanGoBack == true) _frame.GoBack();
    }

    public static void ToTitle(Site site, string id) => Go(typeof(DetailsPage), new TitleRef(site, id));

    public static void ToPlayer(Site site, string id, int episode) => Go(typeof(PlayerPage), new PlayRequest(site, id, episode));

    /// <summary>Movies, TV and anime play; manga chapters open in the reader.</summary>
    public static void ToEpisode(Site site, string id, int episode)
        => Go(site == Site.Mangee ? typeof(ReaderPage) : typeof(PlayerPage), new PlayRequest(site, id, episode));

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
