namespace MySpace.Core.Sites;

public sealed record FilterOption(string? Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// The browse filters each catalogue really supports (searchAnime in tenrai.js / tmdb.js / mangadex.js).
/// Filters a catalogue ignores are not offered at all.
/// </summary>
public sealed record BrowseOptions(IReadOnlyList<FilterOption> Types, IReadOnlyList<FilterOption> Statuses, bool SupportsLetter)
{
    public static readonly IReadOnlyList<FilterOption> Orders =
    [
        new("popular", "Popular"), new("score", "Highest rated"), new("newest", "Newest"),
        new("oldest", "Oldest"), new("title", "Title A–Z"),
    ];

    public static BrowseOptions For(Site site) => site switch
    {
        Site.Animee => new(
            [new(null, "All formats"), new("tv", "TV"), new("movie", "Movie"), new("ova", "OVA"), new("ona", "ONA"), new("special", "Special")],
            [new(null, "Any status"), new("airing", "Airing"), new("complete", "Finished"), new("upcoming", "Upcoming")],
            SupportsLetter: true),
        Site.Cinemee => new(
            [new(null, "Movies & TV"), new("movie", "Movies"), new("tv", "TV series")],
            [],
            SupportsLetter: false),
        Site.Mangee => new(
            [new(null, "All origins"), new("manga", "Manga (Japan)"), new("manhwa", "Manhwa (Korea)"), new("manhua", "Manhua (China)")],
            [new(null, "Any status"), new("airing", "Ongoing"), new("complete", "Completed"), new("upcoming", "On hiatus")],
            SupportsLetter: false),
        _ => throw new ArgumentOutOfRangeException(nameof(site)),
    };
}
