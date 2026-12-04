using System.Net;
using System.Text;
using MySpace.Core.Playback;

namespace MySpace.Tests;

public sealed class SubtitleTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "myspace-subs-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Reads_files_in_their_own_encoding()
    {
        const string arabic = "مرحبا";
        Assert.Equal(arabic, SubtitleText.Decode([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(arabic)]));
        Assert.Equal(arabic, SubtitleText.Decode(Encoding.UTF8.GetBytes(arabic)));
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var windows1256 = Encoding.GetEncoding(1256).GetBytes("1\n00:00:01,000 --> 00:00:02,000\n" + arabic + " " + arabic + "\n");
        Assert.Contains(arabic, SubtitleText.Decode(windows1256));
        Assert.Equal("café", SubtitleText.Decode(Encoding.GetEncoding(1252).GetBytes("café")));
    }

    [Fact]
    public void Turns_srt_and_ass_into_webvtt()
    {
        var srt = SubtitleText.ToVtt("1\r\n00:00:01,500 --> 00:00:03,250\r\nHello\r\n\r\n2\r\n00:01:00,000 --> 00:01:02,000\r\nBye\r\n")!;
        Assert.StartsWith("WEBVTT", srt);
        Assert.Contains("00:00:01.500 --> 00:00:03.250", srt);
        Assert.Equal([1.5, 60.0], SubtitleText.CueStarts(srt));

        var ass = SubtitleText.ToVtt("""
            [Script Info]
            Title: x

            [Events]
            Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
            Dialogue: 0,0:00:05.10,0:00:07.00,Default,,0,0,0,,{\i1}Hi{\i0}\Nthere, you
            Dialogue: 0,0:00:09.00,0:00:08.00,Default,,0,0,0,,backwards
            Comment: 0,0:00:10.00,0:00:11.00,Default,,0,0,0,,not shown
            """)!;
        Assert.Contains("00:00:05.100 --> 00:00:07.000\nHi\nthere, you", ass);
        Assert.DoesNotContain("backwards", ass);
        Assert.DoesNotContain("not shown", ass);

        const string vtt = "WEBVTT\n\n00:00.980 --> 00:02.620\nfine\n";
        Assert.Equal(vtt, SubtitleText.ToVtt(vtt));
        Assert.Null(SubtitleText.ToVtt("<html>not subtitles</html>"));
    }

    [Fact]
    public void Moves_every_line_and_keeps_the_short_form()
    {
        const string vtt = "WEBVTT\n\n00:00.980 --> 00:02.620\nA\n\n59:59.500 --> 59:59.900\nB\n\n01:02:03.000 --> 01:02:04.000 line:90%\nC\n";
        var later = SubtitleText.Shift(vtt, 1.5);
        Assert.Contains("00:02.480 --> 00:04.120", later);
        Assert.Contains("01:00:01.000 --> 01:00:01.400", later); // past an hour
        Assert.Contains("01:02:04.500 --> 01:02:05.500 line:90%", later); // cue settings stay
        var earlier = SubtitleText.Shift(vtt, -2);
        Assert.Contains("00:00.000 --> 00:00.620", earlier); // never before 0
        Assert.Equal(vtt, SubtitleText.Shift(vtt, 0));
    }

    private static List<double> Lines(int count, double shift = 0, int seed = 1)
    {
        var random = new Random(seed);
        var at = 5.0;
        var list = new List<double>();
        for (var i = 0; i < count; i++) { at += 2 + random.NextDouble() * 6; list.Add(Math.Round(at + shift, 3)); }
        return list;
    }

    [Fact]
    public void Lines_up_files_that_match_or_are_off_by_a_steady_gap()
    {
        var reference = Lines(200);
        var jittered = reference.Select((t, i) => t + (i % 3 - 1) * 0.4).ToList(); // a different translator's timing
        Assert.Equal(new SubtitleFit(0, true, true), SubtitleText.Fit(reference, jittered));

        var late = reference.Select(t => t - 7.0).ToList(); // the other video has 7 s less before the episode
        var fit = SubtitleText.Fit(reference, late);
        Assert.True(fit.Matches);
        Assert.Equal(7.0, fit.Offset, 1);

        Assert.Equal(new SubtitleFit(0, true, false), SubtitleText.Fit(reference, Lines(200, seed: 99)));
        Assert.Equal(new SubtitleFit(0, false, false), SubtitleText.Fit(reference.Take(5).ToList(), late));
    }

    private sealed class FakeSource(PlaybackStream? stream) : IEpisodeSource
    {
        public string Id => "kickassanime";
        public string Name => "Sora";
        public bool OffersDub => true;
        public Task<PlaybackStream> GetStreamAsync(AnimeTitle title, int episode, bool dub, CancellationToken ct = default)
            => stream is null ? throw new PlaybackException("not here") : Task.FromResult(stream);
    }

    private static string Vtt(IEnumerable<double> starts)
    {
        var text = new StringBuilder("WEBVTT\n\n");
        foreach (var s in starts)
            text.Append(TimeSpan.FromSeconds(s).ToString(@"hh\:mm\:ss\.fff")).Append(" --> ").Append(TimeSpan.FromSeconds(s + 1).ToString(@"hh\:mm\:ss\.fff")).Append("\nline\n\n");
        return text.ToString();
    }

    [Fact]
    public async Task Borrows_english_first_lined_up_with_the_playing_servers_own_file()
    {
        var reference = Lines(100);
        var own = Path.Combine(Path.GetTempPath(), $"own-{Guid.NewGuid():N}.vtt");
        await File.WriteAllTextAsync(own, Vtt(reference));
        try
        {
            var asked = new List<HttpRequestMessage>();
            var http = new HttpClient(new FakeHandler((request, _) =>
            {
                asked.Add(request);
                return request.RequestUri!.AbsolutePath switch
                {
                    "/en.vtt" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Vtt(reference.Select(t => t - 3))) },
                    "/pt.vtt" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Vtt(reference.Select(t => t - 3))) },
                    _ => new HttpResponseMessage(HttpStatusCode.NotFound),
                };
            }));
            var soraStream = new PlaybackStream("Sora", 1, new Uri("https://v.example/m.m3u8"), new Dictionary<string, string> { ["Origin"] = "https://krussdomi.com" },
                [new SubtitleTrack("Portuguese", "por", new Uri("https://s.example/pt.vtt")), new SubtitleTrack("English", "eng", new Uri("https://s.example/en.vtt")),
                 new SubtitleTrack("Broken", "de", new Uri("https://s.example/missing.vtt"))], [], HasDubAudio: true);
            var noorStream = new PlaybackStream("Noor", 1, new Uri("https://n.example/m.m3u8"), new Dictionary<string, string>(),
                [new SubtitleTrack("Arabic", "ar", new Uri(own))], [], HasDubAudio: false);

            var borrowed = await new SubtitleBorrower(http, _folder).BorrowAsync(new FakeSource(soraStream), new AnimeTitle("1", ["x"], 2020, "TV", 12, true), 1, noorStream, CancellationToken.None);

            Assert.Equal(["English (Sora)", "Portuguese (Sora)"], borrowed.Select(b => b.Label));
            Assert.All(borrowed, b => Assert.True(b.Url.IsFile));
            Assert.All(asked, r => Assert.Equal("https://krussdomi.com", r.Headers.GetValues("Origin").Single()));
            // Moved 3 s later to meet the Arabic lines.
            var starts = SubtitleText.CueStarts(await File.ReadAllTextAsync(borrowed[0].Url.LocalPath));
            Assert.Equal(reference[0], starts[0], 2);
        }
        finally { File.Delete(own); }
    }

    [Fact]
    public async Task Borrowing_never_fails_the_episode()
    {
        var http = new HttpClient(new FakeHandler((_, _) => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var noor = new PlaybackStream("Noor", 1, new Uri("https://n.example/m.m3u8"), new Dictionary<string, string>(), [], [], HasDubAudio: false);
        var title = new AnimeTitle("1", ["x"], 2020, "TV", 12, true);
        Assert.Empty(await new SubtitleBorrower(http, _folder).BorrowAsync(new FakeSource(null), title, 1, noor, CancellationToken.None));
        var noSubs = noor with { SourceName = "Sora" };
        Assert.Empty(await new SubtitleBorrower(http, _folder).BorrowAsync(new FakeSource(noSubs), title, 1, noor, CancellationToken.None));
    }
}
