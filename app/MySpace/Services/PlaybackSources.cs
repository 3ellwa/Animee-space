using MySpace.Core.Downloads;
using MySpace.Core.Playback;
using MySpace.Core.Sites;

namespace MySpace.Services;

/// <summary>
/// The servers each site's episodes play from, in the order they're tried. mangee is read, not played.
/// <see cref="Downloaded"/> (episodes on this PC) comes first on animee, but only for episodes that are downloaded.
/// </summary>
public sealed class PlaybackSources(IReadOnlyList<IEpisodeSource> animee, IReadOnlyList<IEpisodeSource> cinemee, DownloadedSource downloaded)
{
    public DownloadedSource Downloaded { get; } = downloaded;

    public IReadOnlyList<IEpisodeSource> For(Site site) => site switch
    {
        Site.Animee => [Downloaded, .. animee],
        Site.Cinemee => cinemee,
        _ => [],
    };
}
