namespace MySpace.Core.Playback;

/// <summary>
/// "3ellwa" (aniembed.se), the website's first animee server: its own web player, addressed by
/// AniList id, sub or dub. It runs sandboxed without ads, says "ready" once the episode loads and
/// reports progress every 5 s. Asked from this PC, as the website's visitors' browsers do.
/// </summary>
public sealed class AniEmbedSource(HttpClient http, AniListIds aniList) : IEpisodeSource
{
    public static readonly Uri Origin = new("https://aniembed.se");

    public string Id => "aniembed";
    public string Name => "3ellwa";
    public bool OffersDub => true;

    public async Task<PlaybackStream> GetStreamAsync(AnimeTitle title, int episode, bool dub, CancellationToken ct = default)
    {
        var al = await aniList.GetAsync(title.Id, ct).ConfigureAwait(false)
            ?? throw new PlaybackException("this title isn't on AniList, which this server needs.");
        var page = PageUrl(al, episode, dub);

        // Its page loads even for a missing episode and then says "Couldn't load the player".
        using var request = new HttpRequestMessage(HttpMethod.Get, page);
        request.Headers.Accept.ParseAdd("text/html");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if ((int)response.StatusCode >= 500) throw new PlaybackException("is having trouble right now.");
            var html = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if ((int)response.StatusCode == 404 || MissingEpisode(html))
                throw new PlaybackException($"doesn't have episode {episode}{(dub ? " in dub" : "")}.");
        }
        catch (Exception error) when (error is HttpRequestException || (error is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new PlaybackException("couldn't be reached.", error);
        }

        return new PlaybackStream(Name, episode, page, new Dictionary<string, string>(), [], [], dub)
        {
            Embed = new EmbedInfo(Origin, Sandboxed: true, SaysReady: true, StartParameter: "t"),
        };
    }

    public static Uri PageUrl(string aniListId, int episode, bool dub)
        => new(Origin, $"/e/{Uri.EscapeDataString(aniListId)}/{episode}?lang={(dub ? "dub" : "sub")}&autoplay=1");

    internal static bool MissingEpisode(string html)
        => System.Text.RegularExpressions.Regex.IsMatch(html, @"Couldn.t load the player", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
}
