using MySpace.Core.Playback;

namespace MySpace.Tests;

public sealed class Anime4upTests
{
    // The parts of an Anime4up episode page the app reads (trimmed from a real page, Dec 2026).
    private const string Page = """
        <script>
        let streamUrl = "https://cdn1.friwduh.shop/?token=rJk7Z6_9s\/abc";
        const tracks = [{"file":"https://4f.pnsd77v.shop/vnx-subtitle/644db0.vtt","fallbacks":[],"label":"\u0627\u0644\u0639\u0631\u0628\u064a\u0629","srclang":"ar","kind":"captions","default":true},{"file":"javascript:alert(1)","srclang":"en"}];
        const iframeOnly = false;
        let skipSegments = {"intro":{"start":227,"end":233,"source":"novuscloud"},"outro":{"start":1340,"end":1430},"recap":{"start":1,"end":5}};
        </script>
        """;

    [Fact]
    public void Reads_the_stream_arabic_subtitles_and_skip_times()
    {
        var stream = Anime4upSource.Parse(Page, new Uri("https://4f.pnsd77v.shop/Anime4up-S1/mal/61967/5/sub/"), 5, "Noor")!;

        Assert.Equal("https://cdn1.friwduh.shop/?token=rJk7Z6_9s/abc", stream.Manifest.ToString());
        Assert.Empty(stream.Headers);
        var subtitle = Assert.Single(stream.Subtitles); // the javascript: one is dropped
        Assert.Equal(("Arabic", "ar"), (subtitle.Label, subtitle.Language));
        Assert.Equal([("Opening", 227.0, 233.0), ("Ending", 1340.0, 1430.0)], stream.Skips.Select(s => (s.Kind, s.Start, s.End)));
        Assert.False(stream.HasDubAudio);
    }

    [Theory]
    [InlineData("<html>no player here</html>")]
    [InlineData("let streamUrl = \"http://plain.example/x.m3u8\";")]
    [InlineData("let streamUrl = \"\";")]
    public void Pages_without_a_safe_stream_give_nothing(string html)
        => Assert.Null(Anime4upSource.Parse(html, new Uri("https://example.com/"), 1, "Noor"));

    [Fact]
    public async Task Refuses_dub_requests()
    {
        var source = new Anime4upSource(new HttpClient(new FakeHandler((_, _) => FakeHandler.Offline())), new MemoryMatchCache());
        await Assert.ThrowsAsync<PlaybackException>(() => source.GetStreamAsync(new AnimeTitle("1", ["x"], null, "TV", null, true), 1, dub: true));
    }

    private sealed class MemoryMatchCache : IMatchCache
    {
        private readonly Dictionary<string, string> _values = [];
        public Task<string?> GetAsync(string key, CancellationToken ct = default) => Task.FromResult(_values.GetValueOrDefault(key));
        public Task SetAsync(string key, string value, CancellationToken ct = default) { _values[key] = value; return Task.CompletedTask; }
    }
}
