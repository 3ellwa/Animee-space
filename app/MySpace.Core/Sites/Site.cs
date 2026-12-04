namespace MySpace.Core.Sites;

/// <summary>The three services. Each has its own host, catalogue and per-account data.</summary>
public enum Site { Animee, Cinemee, Mangee }

public sealed record SiteInfo(Site Site, string Name, string Label, Uri Host, string AccentHex)
{
    public static readonly SiteInfo Animee = new(Site.Animee, "animee", "Anime", new Uri("https://animee.space/"), "#C6FF3D");
    public static readonly SiteInfo Cinemee = new(Site.Cinemee, "cinemee", "Movies & TV", new Uri("https://cinemee.animee.space/"), "#FF3D52");
    public static readonly SiteInfo Mangee = new(Site.Mangee, "mangee", "Manga", new Uri("https://mangee.animee.space/"), "#FFE81F");

    public static IReadOnlyList<SiteInfo> All { get; } = [Animee, Cinemee, Mangee];

    public static SiteInfo Of(Site site) => site switch
    {
        Site.Animee => Animee,
        Site.Cinemee => Cinemee,
        Site.Mangee => Mangee,
        _ => throw new ArgumentOutOfRangeException(nameof(site)),
    };

    /// <summary>The site whose <see cref="Name"/> this is ("animee"), or null.</summary>
    public static SiteInfo? TryParse(string? name) => All.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal));

    /// <summary>Manga is read, everything else is watched.</summary>
    public bool IsReading => Site == Site.Mangee;

    /// <summary>Word for one entry of a title: episode or chapter.</summary>
    public string UnitName => IsReading ? "Chapter" : "Episode";
}

/// <summary>The catalogue lists every site's API offers (functions/_lib/providers/*.js LISTS), with this site's own wording.</summary>
public sealed record CatalogueList(string Key, string Label);

public static class CatalogueLists
{
    public static IReadOnlyList<CatalogueList> For(Site site) => site switch
    {
        Site.Animee =>
        [
            new("popular", "Most popular"), new("airing", "Top airing"), new("season", "This season"),
            new("upcoming", "Upcoming"), new("favorite", "Most loved"), new("completed", "Recently completed"),
        ],
        Site.Cinemee =>
        [
            new("popular", "Trending this week"), new("season", "In cinemas"), new("airing", "On TV this week"),
            new("upcoming", "Coming to cinemas"), new("favorite", "Top rated"), new("completed", "Ended series"),
        ],
        Site.Mangee =>
        [
            new("airing", "Latest updates"), new("popular", "Most followed"), new("season", "New on mangee"),
            new("upcoming", "Top rated, ongoing"), new("favorite", "Top rated"), new("completed", "Completed"),
        ],
        _ => [],
    };

}
