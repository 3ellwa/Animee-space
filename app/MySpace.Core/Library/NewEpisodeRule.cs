namespace MySpace.Core.Library;

/// <summary>
/// Which episode to look for, as the website's notifications do (public/js/inbox.js): titles you
/// follow (🔔) or have on Watching, still airing; the episode after the last one you watched, or,
/// for a followed title not started yet, after what was out when the app first saw it; and after
/// one already announced, so next week's shows up.
/// </summary>
public static class NewEpisodeRule
{
    public const int MaxTitles = 24;

    public static bool Watches(LibraryEntry entry) => entry.IsFollowing || entry.Status == ListStatus.Watching;

    /// <summary>
    /// The episode to check, or null when there's nothing to go on yet (followed, never watched,
    /// no baseline: the caller records what's out now and checks next time).
    /// </summary>
    public static int? NextToCheck(LibraryEntry entry, int? baseline, int lastAnnounced)
    {
        int? from = entry.WatchedEpisodes.Count > 0 ? entry.WatchedEpisodes.Max() : baseline;
        if (from is null) return null;
        return Math.Max(from.Value, lastAnnounced) + 1;
    }
}
