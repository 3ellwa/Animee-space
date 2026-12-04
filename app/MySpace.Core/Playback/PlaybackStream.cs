namespace MySpace.Core.Playback;

/// <summary>A subtitle file. <paramref name="Headers"/>: what its host wants, when not the stream's (borrowed files).</summary>
public sealed record SubtitleTrack(string Label, string Language, Uri Url, IReadOnlyDictionary<string, string>? Headers = null);

/// <summary>A part of the episode that can be skipped (opening, ending), in seconds.</summary>
public sealed record SkipRange(string Kind, double Start, double End);

/// <summary>
/// Everything the player needs for one episode: the HLS manifest, the headers the host expects,
/// subtitle files and skippable parts. Played directly from this PC; nothing goes through the websites.
/// </summary>
public sealed record PlaybackStream(
    string SourceName,
    int Episode,
    Uri Manifest,
    IReadOnlyDictionary<string, string> Headers,
    IReadOnlyList<SubtitleTrack> Subtitles,
    IReadOnlyList<SkipRange> Skips,
    bool HasDubAudio)
{
    /// <summary>
    /// Set when the server only offers its own web player: <see cref="Manifest"/> is then that
    /// player's page, shown in a locked-down web view instead of the native engine.
    /// </summary>
    public EmbedInfo? Embed { get; init; }
}

/// <summary>
/// A server's own web player. <paramref name="Origin"/> is the only origin whose messages are read;
/// <paramref name="Sandboxed"/> runs it without pop-ups or page redirects (only for players tested
/// to still play that way, as on the website). <paramref name="SaysReady"/>: the player posts a message
/// once the episode loads, so silence means it isn't there. <paramref name="StartParameter"/>: the query
/// parameter that makes it start at a time in seconds, if it has one.
/// </summary>
public sealed record EmbedInfo(Uri Origin, bool Sandboxed, bool SaysReady, string? StartParameter)
{
    /// <summary>The frame sends no referrer (players that refuse to play when they see where they're embedded).</summary>
    public bool NoReferrer { get; init; }
}

/// <summary>A source refused or could not find the episode; the message is shown as is.</summary>
public sealed class PlaybackException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A place episodes can be played from natively.</summary>
public interface IEpisodeSource
{
    /// <summary>Stable id, used in saved settings and logs.</summary>
    string Id { get; }

    /// <summary>The neutral name shown on the server button.</summary>
    string Name { get; }

    bool OffersDub { get; }

    Task<PlaybackStream> GetStreamAsync(AnimeTitle title, int episode, bool dub, CancellationToken ct = default);
}

/// <summary>Remembers which title on a source matches ours, so search runs once per title.</summary>
public interface IMatchCache
{
    Task<string?> GetAsync(string key, CancellationToken ct = default);
    Task SetAsync(string key, string value, CancellationToken ct = default);
}
