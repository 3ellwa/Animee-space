using CommunityToolkit.Mvvm.ComponentModel;
using MySpace.Core.Models;
using MySpace.Core.Sites;
using MySpace.Services;

namespace MySpace.ViewModels;

/// <summary>
/// Home: real lists from all three services, each loading on its own.
/// (Continue watching and your library join once sign-in and sync exist.)
/// </summary>
public sealed partial class HomeViewModel : ObservableObject
{
    public HomeViewModel(SiteClients sites)
    {
        var anime = sites[Site.Animee];
        var cinema = sites[Site.Cinemee];
        var manga = sites[Site.Mangee];
        Rows =
        [
            new("This season in anime", ct => anime.GetListAsync("season", 24, ct), accent: SiteInfo.Animee.AccentHex),
            new("Trending movies & TV", ct => cinema.GetListAsync("popular", 24, ct), accent: SiteInfo.Cinemee.AccentHex),
            new("Latest manga updates", ct => manga.GetListAsync("airing", 24, ct), accent: SiteInfo.Mangee.AccentHex),
            new("Top airing anime", ct => anime.GetListAsync("airing", 24, ct), accent: SiteInfo.Animee.AccentHex),
            new("In cinemas now", ct => cinema.GetListAsync("season", 24, ct), accent: SiteInfo.Cinemee.AccentHex),
            new("Most followed manga", ct => manga.GetListAsync("popular", 24, ct), accent: SiteInfo.Mangee.AccentHex),
        ];
        Rows[0].PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TitleRowViewModel.IsLoading) && !Rows[0].IsLoading)
                Spotlight = Rows[0].Titles.FirstOrDefault(t => t.Banner is not null && t.Description is not null);
        };
    }

    public IReadOnlyList<TitleRowViewModel> Rows { get; }

    /// <summary>The big picture at the top: the first title this season that has art and a story.</summary>
    [ObservableProperty] public partial Title? Spotlight { get; set; }

    public Task LoadAsync() => Task.WhenAll(Rows.Select(r => r.EnsureLoadedAsync()));

    public Task RefreshAsync() => Task.WhenAll(Rows.Select(r => r.LoadAsync()));
}
