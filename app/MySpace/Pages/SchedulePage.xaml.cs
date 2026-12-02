using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MySpace.Core.Sites;
using MySpace.Services;
using MySpace.ViewModels;

namespace MySpace.Pages;

/// <summary>What airs each weekday: anime (animee) and TV (cinemee). Manga has no schedule.</summary>
public sealed partial class SchedulePage : Page
{
    private static readonly DayOfWeek[] Week =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    private readonly Dictionary<DayOfWeek, (TitleRowViewModel Anime, TitleRowViewModel Tv)> _days = [];

    public SchedulePage()
    {
        InitializeComponent();
        var today = DateTime.Now.DayOfWeek;
        foreach (var day in Week)
        {
            var item = new SelectorBarItem { Text = day == today ? "Today" : day.ToString()[..3], Tag = day };
            Days.Items.Add(item);
            if (day == today) item.IsSelected = true;
        }
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Show();
    }

    private void OnDayChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) => Show();

    private async void Show()
    {
        if (Days.SelectedItem?.Tag is not DayOfWeek day) return;
        if (!_days.TryGetValue(day, out var rows))
        {
            var sites = AppServices.Get<SiteClients>();
            var name = day.ToString().ToLowerInvariant();
            rows = _days[day] = (
                new TitleRowViewModel("Anime", ct => sites[Site.Animee].GetScheduleAsync(name, ct), 60, SiteInfo.Animee.AccentHex),
                new TitleRowViewModel("TV episodes", ct => sites[Site.Cinemee].GetScheduleAsync(name, ct), 60, SiteInfo.Cinemee.AccentHex));
        }
        AnimeRow.Row = rows.Anime;
        TvRow.Row = rows.Tv;
        await Task.WhenAll(rows.Anime.EnsureLoadedAsync(), rows.Tv.EnsureLoadedAsync());
    }
}
