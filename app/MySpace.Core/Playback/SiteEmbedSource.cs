using MySpace.Core.Api;

namespace MySpace.Core.Playback;

/// <summary>
/// One of a site's own servers whose web player the site resolves (cinemee's 3ellwa, JoJo and
/// Altair). The site only gives the player page's address; the video plays from the server to
/// this PC. The address must be on the host this server is known by, or it isn't used.
/// </summary>
public sealed class SiteEmbedSource(SiteApiClient site, string id, string name, string host, EmbedInfo embed) : IEpisodeSource
{
    public string Id => id;
    public string Name => name;
    public bool OffersDub => false;

    public async Task<PlaybackStream> GetStreamAsync(AnimeTitle title, int episode, bool dub, CancellationToken ct = default)
    {
        Uri page;
        try { (page, _) = await site.GetEmbedAsync(title.Id, episode, id, dub, ct).ConfigureAwait(false); }
        catch (ApiException error) { throw new PlaybackException(error.Status is { } s && (int)s < 500 ? "doesn't have this." : "couldn't be reached.", error); }
        if (!string.Equals(page.Host, host, StringComparison.OrdinalIgnoreCase) && !page.Host.EndsWith("." + host, StringComparison.OrdinalIgnoreCase))
            throw new PlaybackException("sent a player from somewhere unexpected.");
        return new PlaybackStream(name, episode, page, new Dictionary<string, string>(), [], [], false)
        {
            Embed = embed with { Origin = new Uri(page.GetLeftPart(UriPartial.Authority)) },
        };
    }

    /// <summary>cinemee's servers, in the website's order; all three run sandboxed without ads.</summary>
    public static IReadOnlyList<IEpisodeSource> Cinemee(SiteApiClient site) =>
    [
        // vidnext: resumes with startAt, reports progress (vidnest-player messages).
        new SiteEmbedSource(site, "vidnext", "3ellwa", "vidnext.pro", new EmbedInfo(new Uri("https://vidnext.pro"), Sandboxed: true, SaysReady: false, StartParameter: "startAt")),
        // VidCore: says when it plays and ends; its big centre button is the ad layer, so play from its bar.
        new SiteEmbedSource(site, "vidcore", "JoJo", "vidcore.org", new EmbedInfo(new Uri("https://vidcore.org"), Sandboxed: true, SaysReady: false, StartParameter: "startAt")),
        // Vipserver (found through an EgyBest copy): Arabic subtitles burned in; refuses to play if it sees where it's embedded.
        new SiteEmbedSource(site, "egybest", "Altair", "vipserver.liiivideo.com", new EmbedInfo(new Uri("https://vipserver.liiivideo.com"), Sandboxed: true, SaysReady: false, StartParameter: null) { NoReferrer = true }),
    ];
}
