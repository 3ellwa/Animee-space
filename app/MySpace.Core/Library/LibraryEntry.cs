using MySpace.Core.Sites;

namespace MySpace.Core.Library;

/// <summary>List status codes shared with the websites (low 3 bits of <c>s</c>).</summary>
public enum ListStatus { None = 0, Watching = 1, Planning = 2, Completed = 3, OnHold = 4, Dropped = 5, NotInterested = 6 }

/// <summary>
/// One title in your library on one service: list status, flags, progress and watched episodes.
/// The packed fields match the sites' library rows exactly (migrations/0001, store.js), so the same
/// account works in the app and in the browser.
/// </summary>
public sealed class LibraryEntry
{
    public const int FavouriteBit = 8, LangSetBit = 16, LangDubBit = 32, FollowBit = 64;
    private const int RatingShift = 7, RatingMask = 15 << RatingShift;

    public Site Site { get; init; }
    public string Id { get; init; } = "";

    /// <summary>Packed status (see <see cref="Status"/>, flags and rating).</summary>
    public int S { get; set; }
    /// <summary>Last episode / chapter opened (0 = not started).</summary>
    public int Episode { get; set; }
    /// <summary>Seconds into that episode (pages for manga).</summary>
    public int Time { get; set; }
    /// <summary>Length of that episode in seconds (pages for manga).</summary>
    public int Duration { get; set; }
    public SortedSet<int> WatchedEpisodes { get; set; } = [];
    /// <summary>Last change, unix seconds on the server's clock.</summary>
    public long Updated { get; set; }

    // Shown in the app only, never uploaded (the server keeps no titles).
    public string? Name { get; set; }
    public string? Cover { get; set; }
    public string? Format { get; set; }
    public int? TotalEpisodes { get; set; }
    public int? Year { get; set; }

    public ListStatus Status
    {
        get => (ListStatus)(S & 7) is var s && s <= ListStatus.NotInterested ? s : ListStatus.None;
        set => S = (S & ~7) | (int)value;
    }

    public bool IsFavourite
    {
        get => (S & FavouriteBit) != 0;
        set => S = value ? S | FavouriteBit : S & ~FavouriteBit;
    }

    public bool IsFollowing
    {
        get => (S & FollowBit) != 0;
        set => S = value ? S | FollowBit : S & ~FollowBit;
    }

    /// <summary>Your rating 1–10, or 0 when not rated.</summary>
    public int Rating
    {
        get => (S & RatingMask) >> RatingShift is var r && r <= 10 ? r : 0;
        set => S = (S & ~RatingMask) | (Math.Clamp(value, 0, 10) << RatingShift);
    }

    /// <summary>The audio this title was last watched in: null (never chosen), "sub" or "dub".</summary>
    public string? Language
    {
        get => (S & LangSetBit) == 0 ? null : (S & LangDubBit) != 0 ? "dub" : "sub";
        set => S = value switch
        {
            "dub" => S | LangSetBit | LangDubBit,
            "sub" => (S | LangSetBit) & ~LangDubBit,
            _ => S & ~(LangSetBit | LangDubBit),
        };
    }

    /// <summary>On a list or a favourite (shown in My Library).</summary>
    public bool IsOnList => Status is not ListStatus.None and not ListStatus.NotInterested || IsFavourite;

    /// <summary>Nothing worth keeping: the server deletes such rows.</summary>
    public bool IsEmpty => S == 0 && Episode == 0 && WatchedEpisodes.Count == 0;

    /// <summary>Started and not finished: what Continue Watching shows.</summary>
    public bool IsInProgress => Episode > 0 && Status is not ListStatus.Completed and not ListStatus.Dropped and not ListStatus.NotInterested;

    public double Progress => Duration > 0 ? Math.Clamp((double)Time / Duration, 0, 1) : 0;

    public LibraryEntry Clone() => new()
    {
        Site = Site, Id = Id, S = S, Episode = Episode, Time = Time, Duration = Duration,
        WatchedEpisodes = new SortedSet<int>(WatchedEpisodes), Updated = Updated,
        Name = Name, Cover = Cover, Format = Format, TotalEpisodes = TotalEpisodes, Year = Year,
    };

    public static string StatusLabel(ListStatus status, Site site) => status switch
    {
        ListStatus.Watching => site == Site.Mangee ? "Reading" : "Watching",
        ListStatus.Planning => site == Site.Mangee ? "Plan to read" : "Plan to watch",
        ListStatus.Completed => "Completed",
        ListStatus.OnHold => "On hold",
        ListStatus.Dropped => "Dropped",
        ListStatus.NotInterested => "Not interested",
        _ => "Not on a list",
    };
}

/// <summary>A row exactly as /api/me/library and /api/me/sync send and receive it.</summary>
public sealed class LibraryRow
{
    [System.Text.Json.Serialization.JsonPropertyName("a")] public string A { get; set; } = "";
    [System.Text.Json.Serialization.JsonPropertyName("s")] public int S { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("ep")] public int Ep { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("t")] public int T { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("d")] public int D { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("w")] public string? W { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("u")] public long U { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("deleted")] public bool Deleted { get; set; }
}
