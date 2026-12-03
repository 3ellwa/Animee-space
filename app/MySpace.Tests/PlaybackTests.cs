using MySpace.Core.Playback;

namespace MySpace.Tests;

public sealed class TitleMatcherTests
{
    private sealed record Hit(string Name);

    private static Candidate<Hit> C(string name, int? year) => new(new Hit(name), [name], year);

    [Fact]
    public void Picks_the_same_season_and_refuses_other_years()
    {
        var title = new AnimeTitle("1", ["Frieren: Beyond Journey's End Season 2", "Sousou no Frieren 2nd Season"], 2026, "TV", 10, false);
        var best = TitleMatcher.Choose(title, [C("Sousou no Frieren", 2023), C("Sousou no Frieren 2nd Season", 2026)]);
        Assert.Equal("Sousou no Frieren 2nd Season", best?.Name);

        var old = new AnimeTitle("2", ["Sousou no Frieren"], 2023, "TV", 28, true);
        Assert.Null(TitleMatcher.Choose(old, [C("Sousou no Frieren", 2030)]));
    }

    [Fact]
    public void Refuses_a_weak_or_tied_match()
    {
        var title = new AnimeTitle("3", ["Spy x Family"], 2022, "TV", 12, true);
        Assert.Null(TitleMatcher.Choose(title, [C("Totally Different Show", 2022)]));
        Assert.Null(TitleMatcher.Choose(title, [C("Spy x Family!", 2022), C("Spy x Family?", 2022)]));
    }

    [Fact]
    public void Normalises_accents_and_symbols()
        => Assert.Equal("pokemon and friends", TitleMatcher.Normalize("Pokémon & Friends!"));
}

public sealed class KickAssAnimePlayerPageTests
{
    [Fact]
    public void Reads_the_stream_and_subtitles_from_the_player_page()
    {
        const string html = """
            <astro-island props="{&quot;manifest&quot;:[0,&quot;https://hls.krussdomi.com/manifest/abc/master.m3u8&quot;],&quot;subtitles&quot;:[1,[[0,{&quot;language&quot;:[0,&quot;eng&quot;],&quot;name&quot;:[0,&quot;English&quot;],&quot;src&quot;:[0,&quot;https://subst.krussdomi.com/abc/1.vtt&quot;]}]]],&quot;chapters&quot;:[0,null]}"></astro-island>
            """;
        var props = KickAssAnimeSource.ParsePlayerProps(html)!;
        Assert.Equal("https://hls.krussdomi.com/manifest/abc/master.m3u8", (string?)props["manifest"]);
        Assert.Equal("English", (string?)props["subtitles"]![0]!["name"]);
        Assert.Equal("eng", (string?)props["subtitles"]![0]!["language"]);
    }

    [Theory]
    [InlineData("//bl.krussdomi.com/playlist/x/master.m3u8", "https://bl.krussdomi.com/playlist/x/master.m3u8")]
    [InlineData("https:///subbl.krussdomi.com/x/en.srt", "https://subbl.krussdomi.com/x/en.srt")]
    [InlineData("https://evil.example/x.m3u8", null)]
    [InlineData("http://hls.krussdomi.com/x.m3u8", null)]
    public void Only_https_addresses_on_the_video_host_are_used(string raw, string? expected)
        => Assert.Equal(expected, KickAssAnimeSource.HostUrl(raw)?.ToString());

    [Fact]
    public void A_page_without_a_stream_gives_nothing()
        => Assert.Null(KickAssAnimeSource.ParsePlayerProps("<html><body>Sorry</body></html>"));
}

public class HlsVariantTests
{
    [Fact]
    public void Qualities_are_read_from_the_master_playlist_best_first()
    {
        const string master = """
            #EXTM3U
            #EXT-X-STREAM-INF:AVERAGE-BANDWIDTH=400000,BANDWIDTH=520000,RESOLUTION=854x480,CODECS="avc1.4d401f"
            480/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=2200000,RESOLUTION=1920x1080
            1080/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=1100000,RESOLUTION=1280x720
            720/index.m3u8
            #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="a",NAME="English"
            """;
        var variants = HlsVariants.Parse(master);
        Assert.Equal(["1080p", "720p", "480p"], variants.Select(v => v.Label));
        Assert.Equal(520000u, variants[2].Bandwidth);
    }

    [Fact]
    public void A_media_playlist_has_no_qualities()
        => Assert.Empty(HlsVariants.Parse("#EXTM3U\n#EXTINF:4.0,\nseg1.ts\n"));

    [Fact]
    public void A_variant_without_resolution_is_named_by_bitrate()
        => Assert.Equal("922 kbps", HlsVariants.Parse("#EXT-X-STREAM-INF:BANDWIDTH=922000\nx.m3u8").Single().Label);
}

public class HlsPlaylistFixTests
{
    [Fact]
    public void Addresses_without_a_scheme_get_https_and_their_hosts_are_listed()
    {
        const string media = "#EXTM3U\n#EXTINF:6.0,\n//st1.a.xyz/x/000.jpg\n#EXTINF:6.0,\n//st1.b.xyz/x/001.jpg\n";
        var (fixedText, hosts) = HlsPlaylistFix.Rewrite(media);
        Assert.Contains("\nhttps://st1.a.xyz/x/000.jpg\n", fixedText);
        Assert.Contains("\nhttps://st1.b.xyz/x/001.jpg\n", fixedText);
        Assert.Equal(["st1.a.xyz", "st1.b.xyz"], hosts);
    }

    [Fact]
    public void Attributes_and_relative_addresses_are_kept_working()
    {
        const string master = "#EXTM3U\r\n#EXT-X-MEDIA:TYPE=AUDIO,URI=\"//h.example/a.m3u8\",NAME=\"English\"\r\n#EXT-X-STREAM-INF:BANDWIDTH=1\r\nvideo/playlist.m3u8\r\n";
        var (fixedText, hosts) = HlsPlaylistFix.Rewrite(master);
        Assert.Contains("URI=\"https://h.example/a.m3u8\",NAME=\"English\"", fixedText);
        Assert.Contains("\nvideo/playlist.m3u8\n", fixedText);
        Assert.Empty(hosts);
    }

    [Fact]
    public void A_working_mirror_can_replace_every_host()
    {
        var (fixedText, _) = HlsPlaylistFix.Rewrite("#EXTM3U\n//st1.a.xyz/x/000.jpg\n//st1.b.xyz/x/001.jpg\n", _ => "st1.good.xyz");
        Assert.Equal("#EXTM3U\nhttps://st1.good.xyz/x/000.jpg\nhttps://st1.good.xyz/x/001.jpg\n", fixedText);
    }
}

public class EmbedTests
{
    [Fact]
    public void Aniembed_progress_and_end_are_read()
    {
        var progress = EmbedEvents.Parse("""{"source":"aniembed","version":1,"name":"progress","data":{"currentTime":125.5,"duration":1420}}""")!;
        Assert.Equal(EmbedEventKind.Progress, progress.Kind);
        Assert.Equal(125.5, progress.Time);
        Assert.Equal(1420, progress.Duration);
        Assert.Equal(EmbedEventKind.Ended, EmbedEvents.Parse("""{"source":"aniembed","version":1,"name":"ended","data":{}}""")!.Kind);
        // Any other word from it still means the episode loaded.
        Assert.Equal(EmbedEventKind.Ready, EmbedEvents.Parse("""{"source":"aniembed","version":1,"name":"hello"}""")!.Kind);
    }

    [Fact]
    public void Other_shapes_and_strings_are_read_and_unknown_ones_ignored()
    {
        Assert.Equal(EmbedEventKind.Pause, EmbedEvents.Parse("""{"channel":"animeembed","version":1,"event":"pause","data":{"time":"30"}}""")!.Kind);
        var player = EmbedEvents.Parse("\"{\\\"type\\\":\\\"PLAYER_EVENT\\\",\\\"data\\\":{\\\"event\\\":\\\"timeupdate\\\",\\\"currentTime\\\":12}}\"")!;
        Assert.Equal((EmbedEventKind.Progress, 12.0), (player.Kind, player.Time));
        Assert.Null(EmbedEvents.Parse("""{"source":"aniembed","version":1,"type":"command","name":"seek"}"""));
        Assert.Null(EmbedEvents.Parse("""{"hello":"world"}"""));
        Assert.Null(EmbedEvents.Parse("not json"));
    }

    [Fact]
    public void Vidcore_play_and_end_are_read()
    {
        Assert.Equal(EmbedEventKind.Play, EmbedEvents.Parse("""{"event":"vidcore:play"}""")!.Kind);
        var end = EmbedEvents.Parse("""{"type":"vidcore:ended","info":"{\"duration\":5400}"}""")!;
        Assert.Equal((EmbedEventKind.Ended, 5400.0), (end.Kind, end.Duration));
    }

    [Fact]
    public void AniList_answers_and_missing_episodes_are_recognised()
    {
        Assert.Equal("176496", AniListIds.Parse("""{"data":{"Media":{"id":176496,"isAdult":false}}}"""));
        Assert.Null(AniListIds.Parse("""{"data":{"Media":{"id":5,"isAdult":true}}}"""));
        Assert.Null(AniListIds.Parse("""{"data":{"Media":null}}"""));
        Assert.True(AniEmbedSource.MissingEpisode("<p>Couldn't load the player</p>"));
        Assert.False(AniEmbedSource.MissingEpisode("<div id=player></div>"));
        Assert.Equal("https://aniembed.se/e/176496/3?lang=dub&autoplay=1", AniEmbedSource.PageUrl("176496", 3, true).ToString());
    }
}
