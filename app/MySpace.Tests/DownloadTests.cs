using System.Collections.Concurrent;
using System.Net;
using System.Text;
using MySpace.Core.Downloads;
using MySpace.Core.Playback;
using MySpace.Core.Sites;

namespace MySpace.Tests;

public sealed class DownloadTests : IDisposable
{
    // The shape Sora's video host sends: video-only qualities, each language its own playlist,
    // listed again for the other qualities, and pieces spread over mirror hosts as "//host/path".
    private const string Master = """
        #EXTM3U
        #EXT-X-INDEPENDENT-SEGMENTS
        #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="stereo",NAME="Hindi",LANGUAGE="hin",CHANNELS="2",URI="a-hin/playlist.m3u8"
        #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="stereo",NAME="English",LANGUAGE="eng",CHANNELS="2",URI="a-eng/playlist.m3u8"
        #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="stereo",NAME="Japanese",DEFAULT=YES,LANGUAGE="jpn",CHANNELS="2",URI="a-jpn/playlist.m3u8"
        #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="stereo",NAME="English",LANGUAGE="eng",CHANNELS="2",URI="a-eng2/playlist.m3u8"
        #EXT-X-STREAM-INF:BANDWIDTH=5292617,AVERAGE-BANDWIDTH=1354371,CODECS="avc1.4D401F,mp4a.40.2",RESOLUTION=1280x720,FRAME-RATE=23.976,AUDIO="stereo"
        v720/playlist.m3u8
        #EXT-X-STREAM-INF:BANDWIDTH=13678814,CODECS="avc1.4D4828,mp4a.40.2",RESOLUTION=1920x1080,FRAME-RATE=23.976,AUDIO="stereo"
        v1080/playlist.m3u8
        #EXT-X-STREAM-INF:BANDWIDTH=1809230,CODECS="avc1.4D401E,mp4a.40.2",RESOLUTION=640x360,FRAME-RATE=23.976,AUDIO="stereo"
        v360/playlist.m3u8
        """;

    private static string Media(string name) => $"""
        #EXTM3U
        #EXT-X-VERSION:6
        #EXT-X-TARGETDURATION:6
        #EXT-X-PLAYLIST-TYPE:VOD
        #EXTINF:6.006,
        //mirror-a.example/{name}/000.jpg
        #EXTINF:6.006,
        //mirror-b.example/{name}/001.jpg
        #EXTINF:2.5,
        //mirror-a.example/{name}/002.jpg
        #EXT-X-ENDLIST
        """;

    private static readonly Uri Manifest = new("https://hls.example/manifest/abc/master.m3u8");
    private readonly string _root = Path.Combine(Path.GetTempPath(), "myspace-dl-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static byte[] Piece(int packets = 3)
    {
        var bytes = new byte[188 * packets];
        for (var i = 0; i < packets; i++) bytes[i * 188] = 0x47;
        return bytes;
    }

    /// <summary>A fake video host. <paramref name="broken"/> hosts refuse every piece.</summary>
    private sealed class Host(Func<Uri, HttpResponseMessage?>? extra = null, params string[] broken) : HttpMessageHandler
    {
        public ConcurrentQueue<Uri> Asked { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            Asked.Enqueue(uri);
            if (extra?.Invoke(uri) is { } special) return Task.FromResult(special);
            if (request.Headers.TryGetValues("Origin", out var origin) && origin.Single() != "https://player.example")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            var path = uri.AbsolutePath;
            HttpResponseMessage answer =
                uri == Manifest ? Text(Master)
                : path.EndsWith("playlist.m3u8", StringComparison.Ordinal) ? Text(Media(path.Split('/')[^2]))
                : path.EndsWith(".jpg", StringComparison.Ordinal) && broken.Contains(uri.Host) ? new HttpResponseMessage(HttpStatusCode.Forbidden)
                : path.EndsWith(".jpg", StringComparison.Ordinal) ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Piece()) }
                : path.EndsWith(".vtt", StringComparison.Ordinal) && !path.Contains("missing", StringComparison.Ordinal) ? Text("WEBVTT\n\n00:00.000 --> 00:01.000\nHello\n")
                : new HttpResponseMessage(HttpStatusCode.NotFound);
            return Task.FromResult(answer);
        }

        private static HttpResponseMessage Text(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8) };
    }

    private static PlaybackStream Stream() => new("Sora", 1, Manifest,
        new Dictionary<string, string> { ["Origin"] = "https://player.example" },
        [new SubtitleTrack("English", "en", new Uri("https://subs.example/en.vtt")), new SubtitleTrack("Broken", "de", new Uri("https://subs.example/missing.vtt"))],
        [new SkipRange("op", 10, 100)], HasDubAudio: false);

    private DownloadRecord NewRecord(DownloadFolder folder, int? maxHeight = 720) => new()
    {
        Kind = DownloadKind.Episode, Site = "animee", TitleId = "52991", TitleName = "Frieren", Number = 1, Label = "Episode 1",
        MaxHeight = maxHeight, Folder = folder.FolderFor(Site.Animee, "52991", DownloadKind.Episode, 1),
    };

    private static EpisodeDownloader Downloader(HttpMessageHandler host) => new(new HttpClient(host)) { Backoff = _ => TimeSpan.Zero };

    [Fact]
    public void Reads_the_master_playlist()
    {
        var master = HlsPlaylist.ParseMaster(Master, Manifest);
        Assert.Equal([720, 1080, 360], master.Variants.Select(v => v.Height));
        Assert.Equal(new Uri("https://hls.example/manifest/abc/v720/playlist.m3u8"), master.Variants[0].Uri);
        Assert.Equal("stereo", master.Variants[0].AudioGroup);
        Assert.Equal(4, master.Audio.Count);
        Assert.True(master.Audio[2].IsDefault);

        var media = HlsPlaylist.ParseMedia(Media("v720"), master.Variants[0].Uri);
        Assert.Equal(3, media.Segments.Count);
        Assert.Equal(new Uri("https://mirror-b.example/v720/001.jpg"), media.Segments[1].Uri);
        Assert.Equal(2.5, media.Segments[2].Duration);
    }

    [Theory]
    [InlineData("#EXTM3U\n#EXT-X-KEY:METHOD=AES-128,URI=\"k\"\n#EXTINF:6,\na.ts\n")]
    [InlineData("#EXTM3U\n#EXT-X-MAP:URI=\"init.mp4\"\n#EXTINF:6,\na.m4s\n")]
    [InlineData("<html>Attention Required</html>")]
    [InlineData("#EXTM3U\n#EXT-X-ENDLIST\n")]
    public void Refuses_streams_it_cant_save(string playlist)
        => Assert.Throws<FormatException>(() => HlsPlaylist.ParseMedia(playlist, Manifest));

    [Fact]
    public void Picks_the_quality_asked_for_and_japanese_plus_english()
    {
        var master = HlsPlaylist.ParseMaster(Master, Manifest);
        Assert.Equal(720, EpisodeDownloader.ChooseVariant(master.Variants, 720)!.Height);
        Assert.Equal(1080, EpisodeDownloader.ChooseVariant(master.Variants, 1080)!.Height);
        Assert.Equal(360, EpisodeDownloader.ChooseVariant(master.Variants, 480)!.Height);
        Assert.Equal(360, EpisodeDownloader.ChooseVariant(master.Variants, 240)!.Height); // nothing fits: the smallest
        var audio = EpisodeDownloader.ChooseAudio(master.Audio, "stereo");
        Assert.Equal(["jpn", "eng"], audio.Select(a => a.Language));
        Assert.EndsWith("a-eng/playlist.m3u8", audio[1].Uri.AbsolutePath); // the first English, not the repeat
    }

    [Fact]
    public async Task Saves_an_episode_the_player_can_read_back()
    {
        var folder = new DownloadFolder(_root);
        var record = NewRecord(folder);
        var host = new Host();
        var reports = new ConcurrentBag<DownloadProgress>();

        await Downloader(host).RunAsync(Stream(), record, new SyncProgress(reports.Add), CancellationToken.None);

        Assert.Equal(9, record.Parts); // 3 pieces each: video, Japanese, English
        Assert.Equal(9, record.PartsDone);
        Assert.Equal(720, record.Height);
        Assert.Equal(["jpn", "eng"], record.AudioLanguages);
        Assert.True(record.HasDub);
        Assert.Equal("English", Assert.Single(record.Subtitles).Label);
        Assert.Single(record.Skips);
        Assert.Contains(reports, r => r.Done == 9 && r.Total == 9);

        var master = await File.ReadAllTextAsync(Path.Combine(record.Folder, "master.m3u8"));
        Assert.Contains("RESOLUTION=1280x720", master);
        Assert.Contains("LANGUAGE=\"jpn\",DEFAULT=YES", master);
        Assert.Contains("URI=\"audio1.m3u8\"", master);
        Assert.DoesNotContain("example", master);
        var video = await File.ReadAllTextAsync(Path.Combine(record.Folder, "video.m3u8"));
        Assert.Contains("video/0002.ts", video);
        Assert.Contains("#EXT-X-ENDLIST", video);
        Assert.True(File.Exists(Path.Combine(record.Folder, "audio0", "0002.ts")));
        Assert.Equal(9 * Piece().Length + new FileInfo(Path.Combine(record.Folder, "subs", "00.vtt")).Length, record.Bytes);
        Assert.Empty(Directory.EnumerateFiles(record.Folder, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Moves_to_another_mirror_when_one_refuses()
    {
        var folder = new DownloadFolder(_root);
        var record = NewRecord(folder);
        var host = new Host(null, "mirror-b.example");

        await Downloader(host).RunAsync(Stream(), record, null, CancellationToken.None);

        Assert.Equal(9, record.PartsDone);
        Assert.Contains(host.Asked, u => u.Host == "mirror-a.example" && u.AbsolutePath.EndsWith("/001.jpg", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Refuses_pieces_that_arent_video_and_carries_on_after_a_stop()
    {
        var folder = new DownloadFolder(_root);
        var record = NewRecord(folder);
        // Every copy of one piece is an error page: the download fails…
        var bad = new Host(u => u.AbsolutePath == "/v720/002.jpg" ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>nope</html>") } : null);
        await Assert.ThrowsAsync<PlaybackException>(() => Downloader(bad).RunAsync(Stream(), record, null, CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(record.Folder, "video", "0002.ts")));
        // (Pieces fetched alongside it may or may not have finished when it stopped.)
        var kept = Directory.EnumerateFiles(record.Folder, "*.ts", SearchOption.AllDirectories).Count();
        Assert.True(kept >= 1);

        // …and the next run only asks for what's missing.
        var good = new Host();
        await Downloader(good).RunAsync(Stream(), record, null, CancellationToken.None);
        var pieces = good.Asked.Where(u => u.AbsolutePath.EndsWith(".jpg", StringComparison.Ordinal)).ToList();
        Assert.Equal(9 - kept, pieces.Count);
        Assert.Contains(pieces, u => u.AbsolutePath == "/v720/002.jpg");
        Assert.Equal(9, record.PartsDone);
    }

    [Fact]
    public async Task A_single_playlist_stream_is_saved_as_it_is()
    {
        var folder = new DownloadFolder(_root);
        var record = NewRecord(folder);
        var single = new Uri("https://hls.example/only/v720/playlist.m3u8");
        var stream = Stream() with { Manifest = single, Subtitles = [] };

        await Downloader(new Host()).RunAsync(stream, record, null, CancellationToken.None);

        Assert.Equal(3, record.PartsDone);
        Assert.Empty(record.AudioLanguages);
        var master = await File.ReadAllTextAsync(Path.Combine(record.Folder, "master.m3u8"));
        Assert.DoesNotContain("EXT-X-MEDIA", master);
        Assert.Contains("video.m3u8", master);
    }

    [Fact]
    public async Task The_folder_lists_finds_and_deletes_downloads()
    {
        var folder = new DownloadFolder(_root);
        var record = NewRecord(folder);
        record.State = DownloadState.Done;
        record.Added = DateTimeOffset.UnixEpoch;
        folder.Save(record);
        var other = NewRecord(folder);
        other.Number = 2;
        other.Folder = folder.FolderFor(Site.Animee, "52991", DownloadKind.Episode, 2);
        other.State = DownloadState.Paused;
        other.Added = DateTimeOffset.UnixEpoch.AddDays(1);
        folder.Save(other);

        Assert.Equal([2, 1], folder.All().Select(r => r.Number));
        Assert.NotNull(folder.FindDone(Site.Animee, "52991", DownloadKind.Episode, 1));
        Assert.Null(folder.FindDone(Site.Animee, "52991", DownloadKind.Episode, 2)); // not finished
        Assert.Null(folder.Find(Site.Mangee, "52991", DownloadKind.Episode, 1));
        Assert.Throws<ArgumentException>(() => folder.FolderFor(Site.Animee, "..\\x", DownloadKind.Episode, 1));

        folder.Delete(record);
        folder.Delete(other);
        Assert.Empty(folder.All());
        Assert.False(Directory.Exists(Path.Combine(_root, "animee", "52991")));
        await Task.CompletedTask;
    }

    [Fact]
    public void The_player_reads_downloads_through_a_made_up_address_that_stays_in_the_folder()
    {
        var folder = new DownloadFolder(_root);
        var record = NewRecord(folder);
        record.State = DownloadState.Done;
        record.HasDub = true;
        record.Subtitles = [new SavedSubtitle("English", "en", "subs/00.vtt")];
        folder.Save(record);
        Directory.CreateDirectory(Path.Combine(record.Folder, "subs"));
        File.WriteAllText(Path.Combine(record.Folder, "subs", "00.vtt"), "WEBVTT\n");
        var source = new DownloadedSource(folder, Site.Animee);
        var title = new AnimeTitle("52991", ["Frieren"], 2023, "TV", 28, true);

        var stream = source.GetStreamAsync(title, 1, dub: true).Result;

        Assert.Equal("https://downloads.myspace.invalid/animee/52991/ep-1/master.m3u8", stream.Manifest.ToString());
        Assert.True(stream.Subtitles.Single().Url.IsFile);
        Assert.Equal(Path.Combine(record.Folder, "video.m3u8"), DownloadedSource.FileFor(folder, new Uri(stream.Manifest, "video.m3u8")));
        Assert.Equal(Path.Combine(record.Folder, "video", "0000.ts"), DownloadedSource.FileFor(folder, new Uri(stream.Manifest, "video/0000.ts")));
        Assert.Null(DownloadedSource.FileFor(folder, new Uri(stream.Manifest, "download.json")));
        Assert.Null(DownloadedSource.FileFor(folder, new Uri("https://downloads.myspace.invalid/%2e%2e/%2e%2e/secret.ts")));
        Assert.Null(DownloadedSource.FileFor(folder, new Uri("https://downloads.myspace.invalid/animee/..%5C..%5Cx.ts")));
        Assert.Null(DownloadedSource.FileFor(folder, new Uri("https://example.com/animee/52991/ep-1/video.m3u8")));
        Assert.True(source.Has("52991", 1));
        Assert.False(source.Has("52991", 2));
        Assert.ThrowsAsync<PlaybackException>(() => source.GetStreamAsync(title, 2, dub: false)).Wait();
    }

    [Fact]
    public async Task Saves_a_chapter_and_gets_new_page_addresses_when_old_ones_expire()
    {
        var folder = new DownloadFolder(_root);
        var record = new DownloadRecord
        {
            Kind = DownloadKind.Chapter, Site = "mangee", TitleId = "7", TitleName = "X", Number = 3,
            Folder = folder.FolderFor(Site.Mangee, "7", DownloadKind.Chapter, 3),
        };
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3], png = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10];
        var host = new Host(u => u.Host != "img.example" ? null
            : u.Query.Contains("old", StringComparison.Ordinal) && u.AbsolutePath == "/2" ? new HttpResponseMessage(HttpStatusCode.Forbidden)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(u.AbsolutePath == "/2" ? png : jpeg) });
        var asked = 0;
        Task<IReadOnlyList<string>> Pages(bool fresh, CancellationToken ct)
        {
            var round = Interlocked.Increment(ref asked) == 1 ? "old" : "new";
            return Task.FromResult<IReadOnlyList<string>>([$"https://img.example/1?{round}", $"https://img.example/2?{round}", $"https://img.example/3?{round}"]);
        }

        await new ChapterDownloader(new HttpClient(host)) { Backoff = _ => TimeSpan.Zero }.RunAsync(Pages, record, null, CancellationToken.None);

        Assert.Equal(["001.jpg", "002.png", "003.jpg"], record.Pages);
        Assert.Equal(2, asked);
        Assert.Equal(jpeg.Length * 2 + png.Length, record.Bytes);
    }

    [Fact]
    public void Knows_images_by_their_bytes()
    {
        Assert.Equal(".jpg", ChapterDownloader.ImageExtension([0xFF, 0xD8, 0xFF, 0xDB]));
        Assert.Equal(".webp", ChapterDownloader.ImageExtension("RIFF\0\0\0\0WEBPVP8 "u8));
        Assert.Null(ChapterDownloader.ImageExtension("<html>"u8));
    }

    // ---------- the queue ----------

    /// <summary>A video host whose pieces wait for <see cref="Release"/> (to catch a download mid-way).</summary>
    private sealed class SlowHost : HttpMessageHandler
    {
        private readonly Host _inner = new();
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FirstPiece { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Release() => _gate.TrySetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith(".jpg", StringComparison.Ordinal))
            {
                FirstPiece.TrySetResult();
                await _gate.Task.WaitAsync(ct);
            }
            return await new HttpMessageInvoker(_inner).SendAsync(request, ct);
        }
    }

    private DownloadManager Manager(HttpMessageHandler host, Func<DownloadRecord, CancellationToken, Task<PlaybackStream>>? stream = null)
    {
        var http = new HttpClient(host);
        return new DownloadManager(new DownloadFolder(_root),
            new EpisodeDownloader(http) { Backoff = _ => TimeSpan.Zero }, new ChapterDownloader(http) { Backoff = _ => TimeSpan.Zero },
            stream ?? ((_, _) => Task.FromResult(Stream())),
            (_, _, _) => Task.FromResult<IReadOnlyList<string>>([]))
        { EpisodeFreeSpace = 0, ChapterFreeSpace = 0 };
    }

    private static readonly MySpace.Core.Models.Title Frieren = new() { Id = "52991", Name = "Frieren", Cover = "https://img.example/f.jpg" };
    private static readonly AnimeTitle FrierenMatch = new("52991", ["Frieren"], 2023, "TV", 28, true);

    private static async Task Within(Func<bool> condition)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition()) await Task.Delay(10, limit.Token);
    }

    [Fact]
    public async Task The_queue_downloads_and_the_next_start_finds_it_done()
    {
        var manager = Manager(new Host());
        manager.Start();
        manager.AddEpisode(Frieren, FrierenMatch, 1, "Episode 1", 720, "kickassanime");
        await manager.IdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        var done = manager.Find(Site.Animee, "52991", DownloadKind.Episode, 1)!;
        Assert.Equal(DownloadState.Done, done.State);
        Assert.Equal(9, done.PartsDone);
        Assert.Equal("Frieren", done.TitleName);

        var again = Manager(new Host());
        again.Start();
        var found = Assert.Single(again.Items);
        Assert.Equal(DownloadState.Done, found.State);
        Assert.Equal(["jpn", "eng"], found.AudioLanguages);
        Assert.Equal("Frieren", found.Match!.Names.Single());
    }

    [Fact]
    public async Task Pause_stops_a_download_and_resume_finishes_it()
    {
        var host = new SlowHost();
        var manager = Manager(host);
        manager.Start();
        var record = manager.AddEpisode(Frieren, FrierenMatch, 1, "Episode 1", 720, "kickassanime");
        await host.FirstPiece.Task.WaitAsync(TimeSpan.FromSeconds(10));

        manager.Pause(record);
        await Within(() => manager.Find(Site.Animee, "52991", DownloadKind.Episode, 1)!.State == DownloadState.Paused);
        await manager.IdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(DownloadState.Paused, new DownloadFolder(_root).Find(Site.Animee, "52991", DownloadKind.Episode, 1)!.State);

        host.Release();
        manager.Resume(record);
        await Within(() => manager.Find(Site.Animee, "52991", DownloadKind.Episode, 1)!.State == DownloadState.Done);
    }

    [Fact]
    public async Task Deleting_while_downloading_stops_it_and_removes_the_files()
    {
        var host = new SlowHost();
        var manager = Manager(host);
        manager.Start();
        var record = manager.AddEpisode(Frieren, FrierenMatch, 1, "Episode 1", 720, "kickassanime");
        manager.AddEpisode(Frieren, FrierenMatch, 2, "Episode 2", 720, "kickassanime");
        await host.FirstPiece.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await manager.DeleteAsync(record).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(Directory.Exists(record.Folder));
        Assert.Null(manager.Find(Site.Animee, "52991", DownloadKind.Episode, 1));
        host.Release();
        await Within(() => manager.Find(Site.Animee, "52991", DownloadKind.Episode, 2)?.State == DownloadState.Done);
        Assert.False(Directory.Exists(record.Folder)); // not brought back by the stopped download
    }

    [Fact]
    public async Task An_interrupted_download_carries_on_at_the_next_start()
    {
        var folder = new DownloadFolder(_root);
        var record = NewRecord(folder);
        record.State = DownloadState.Downloading;
        record.SourceId = "kickassanime";
        record.Match = SavedTitle.From(FrierenMatch);
        folder.Save(record);

        var manager = Manager(new Host());
        manager.Start();

        await Within(() => manager.Find(Site.Animee, "52991", DownloadKind.Episode, 1)?.State == DownloadState.Done);
    }

    [Fact]
    public async Task A_failed_download_says_why()
    {
        var manager = Manager(new Host(), (_, _) => throw new PlaybackException("Episode 1 isn't available here yet."));
        manager.Start();
        manager.AddEpisode(Frieren, FrierenMatch, 1, "Episode 1", 720, "kickassanime");
        await manager.IdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        var failed = manager.Find(Site.Animee, "52991", DownloadKind.Episode, 1)!;
        Assert.Equal(DownloadState.Failed, failed.State);
        Assert.Equal("Episode 1 isn't available here yet.", failed.Error);
    }

    [Fact]
    public void Discontinuities_survive_the_local_copy()
    {
        var media = HlsPlaylist.ParseMedia("#EXTM3U\n#EXTINF:6,\na.ts\n#EXT-X-DISCONTINUITY\n#EXTINF:6,\nb.ts\n", Manifest);
        Assert.True(media.Segments[1].Discontinuity);
        var local = HlsPlaylist.WriteMedia(media, i => $"video/{i:D4}.ts");
        Assert.Contains("#EXT-X-DISCONTINUITY\n#EXTINF:6,\nvideo/0001.ts", local);
    }

    [Fact]
    public void Tracks_without_a_language_go_by_their_name()
    {
        // One Piece on Sora: one track called "Default", no LANGUAGE. Others name it "English" etc.
        const string named = """
            #EXTM3U
            #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="stereo",NAME="English",URI="a-en/playlist.m3u8"
            #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="stereo",NAME="Japanese",URI="a-ja/playlist.m3u8"
            #EXT-X-STREAM-INF:BANDWIDTH=1809230,RESOLUTION=640x360,AUDIO="stereo"
            v360/playlist.m3u8
            """;
        var audio = EpisodeDownloader.ChooseAudio(HlsPlaylist.ParseMaster(named, Manifest).Audio, "stereo");
        Assert.Equal(["Japanese", "English"], audio.Select(a => a.Name));
        Assert.Equal("jpn", EpisodeDownloader.LanguageFromName(" Japanese "));
        Assert.Equal("eng", EpisodeDownloader.LanguageFromName("English"));
        Assert.Null(EpisodeDownloader.LanguageFromName("Default"));
    }

    [Theory]
    [InlineData("kickassanime", true, new[] { "jpn", "eng" }, "Japanese and English audio")]
    [InlineData("kickassanime", false, new[] { "jpn" }, "Japanese audio only")]
    [InlineData("kickassanime", false, new[] { "eng" }, "English audio only")]
    [InlineData("kickassanime", false, new[] { "und" }, "Original audio")]
    [InlineData("anime4up", false, new[] { "jpn" }, "Japanese with Arabic subtitles")]
    public void Says_what_can_be_heard(string source, bool dub, string[] languages, string expected)
        => Assert.Equal(expected, new DownloadRecord { SourceId = source, HasDub = dub, AudioLanguages = [.. languages] }.AudioSummary);

    [Fact]
    public void Estimates_sizes_roughly()
    {
        Assert.Equal("300 MB", DownloadEstimate.Describe(DownloadEstimate.EpisodeBytes(720, 24)));
        Assert.Equal(DownloadEstimate.EpisodeBytes(720, 24), DownloadEstimate.EpisodeBytes(720, null)); // unknown length: 24 minutes
        Assert.True(DownloadEstimate.EpisodeBytes(1080, 24) > DownloadEstimate.EpisodeBytes(360, 24));
        Assert.Equal("1.2 GB", DownloadEstimate.Describe(4 * DownloadEstimate.EpisodeBytes(720, 24)));
    }

    [Fact]
    public async Task A_batch_is_announced_once_when_the_queue_runs_dry()
    {
        var manager = Manager(new Host());
        var batches = new ConcurrentQueue<IReadOnlyList<DownloadRecord>>();
        var idle = 0;
        manager.BatchFinished += batches.Enqueue;
        manager.Idle += () => Interlocked.Increment(ref idle);
        manager.Start();
        manager.AddEpisode(Frieren, FrierenMatch, 1, "Episode 1", 720, "kickassanime");
        manager.AddEpisode(Frieren, FrierenMatch, 2, "Episode 2", 720, "kickassanime");
        await Within(() => !batches.IsEmpty);
        await manager.IdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        var batch = Assert.Single(batches);
        Assert.Equal([1, 2], batch.Select(r => r.Number).Order());
        Assert.False(manager.IsBusy);
        Assert.True(Volatile.Read(ref idle) >= 1);
    }

    [Fact]
    public async Task Delete_all_removes_every_download()
    {
        var manager = Manager(new Host());
        manager.Start();
        manager.AddEpisode(Frieren, FrierenMatch, 1, "Episode 1", 720, "kickassanime");
        manager.AddEpisode(Frieren, FrierenMatch, 2, "Episode 2", 720, "kickassanime");
        await manager.IdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
        await manager.DeleteAllAsync();
        Assert.Empty(manager.Items);
        Assert.Empty(manager.Folder.All());
    }

    [Fact]
    public async Task Watched_downloads_go_a_day_after_they_were_first_seen_watched()
    {
        var manager = Manager(new Host());
        manager.Start();
        manager.AddEpisode(Frieren, FrierenMatch, 1, "Episode 1", 720, "kickassanime");
        manager.AddEpisode(Frieren, FrierenMatch, 2, "Episode 2", 720, "kickassanime");
        await manager.IdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        var watched = new HashSet<int> { 1, 2 };
        Task<bool> IsWatched(DownloadRecord r) => Task.FromResult(watched.Contains(r.Number));
        var now = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

        Assert.Equal(0, await manager.CleanUpWatchedAsync(IsWatched, TimeSpan.FromDays(1), now)); // noted, kept
        Assert.All(manager.Items, r => Assert.Equal(now, r.WatchedSince));

        watched.Remove(2); // unmarked: starts over
        Assert.Equal(0, await manager.CleanUpWatchedAsync(IsWatched, TimeSpan.FromDays(1), now.AddHours(12)));
        Assert.Null(manager.Find(Site.Animee, "52991", DownloadKind.Episode, 2)!.WatchedSince);

        Assert.Equal(1, await manager.CleanUpWatchedAsync(IsWatched, TimeSpan.FromDays(1), now.AddDays(1)));
        Assert.Equal(2, Assert.Single(manager.Items).Number);

        // The time it was noted survives a restart.
        watched.Add(2);
        await manager.CleanUpWatchedAsync(IsWatched, TimeSpan.FromDays(1), now.AddDays(2));
        var again = Manager(new Host());
        again.Start();
        Assert.Equal(now.AddDays(2), Assert.Single(again.Items).WatchedSince);
    }

    [Fact]
    public async Task One_unlabelled_track_is_saved_as_japanese_without_a_dub()
    {
        // One Piece on Sora: a single audio track called "Default" with no LANGUAGE.
        const string onePiece = """
            #EXTM3U
            #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="stereo",NAME="Default",CHANNELS="2",URI="a-default/playlist.m3u8"
            #EXT-X-STREAM-INF:BANDWIDTH=1809230,CODECS="avc1.4D401E,mp4a.40.2",RESOLUTION=640x360,AUDIO="stereo"
            v360/playlist.m3u8
            """;
        var host = new Host(uri => uri == Manifest ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(onePiece, Encoding.UTF8) } : null);
        var record = NewRecord(new DownloadFolder(_root));

        await Downloader(host).RunAsync(Stream(), record, null, CancellationToken.None);

        Assert.Equal(["jpn"], record.AudioLanguages);
        Assert.False(record.HasDub);
        Assert.Equal("Japanese audio only", record.AudioSummary);
        var master = await File.ReadAllTextAsync(Path.Combine(record.Folder, "master.m3u8"));
        Assert.Contains("LANGUAGE=\"jpn\"", master);
    }

    [Fact]
    public async Task Deleting_everything_mid_queue_starts_nothing_new()
    {
        var host = new SlowHost();
        var started = 0;
        var manager = Manager(host, (_, _) => { Interlocked.Increment(ref started); return Task.FromResult(Stream()); });
        manager.Start();
        for (var n = 1; n <= 4; n++) manager.AddEpisode(Frieren, FrierenMatch, n, $"Episode {n}", 720, "kickassanime");
        await host.FirstPiece.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await manager.DeleteAllAsync().WaitAsync(TimeSpan.FromSeconds(10));
        host.Release();
        await manager.IdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, Volatile.Read(ref started)); // only episode 1 ever asked the server
        Assert.Empty(manager.Items);
        Assert.Empty(manager.Folder.All());
    }

    [Fact]
    public async Task Pausing_many_leaves_none_running()
    {
        var host = new SlowHost();
        var started = 0;
        var manager = Manager(host, (_, _) => { Interlocked.Increment(ref started); return Task.FromResult(Stream()); });
        manager.Start();
        for (var n = 1; n <= 3; n++) manager.AddEpisode(Frieren, FrierenMatch, n, $"Episode {n}", 720, "kickassanime");
        await host.FirstPiece.Task.WaitAsync(TimeSpan.FromSeconds(10));

        manager.PauseMany(manager.Items);
        host.Release();
        await manager.IdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.All(manager.Items, r => Assert.Equal(DownloadState.Paused, r.State));
        Assert.Equal(1, Volatile.Read(ref started));
    }

    [Fact]
    public void Adding_a_whole_series_is_one_list_change()
    {
        var manager = Manager(new Host());
        var changes = 0;
        manager.ListChanged += () => changes++;
        manager.AddEpisodes(Frieren, FrierenMatch, Enumerable.Range(1, 28), 720, "kickassanime");
        Assert.Equal(1, changes);
        Assert.Equal(28, manager.Items.Count);
        Assert.Equal(28, manager.Folder.All().Count());
    }

    [Theory]
    [InlineData(new[] { 1, 2 }, 2, 0, 0, 1, true)]       // an earlier episode
    [InlineData(new[] { 1, 2 }, 2, 600, 1400, 2, false)] // the current one, half watched
    [InlineData(new[] { 1, 2 }, 2, 1300, 1400, 2, true)] // the current one, near the end
    [InlineData(new[] { 1, 2 }, 2, 0, 1400, 2, true)]    // the current one, played to the end
    [InlineData(new[] { 1, 2 }, 2, 0, 0, 2, false)]      // just started, nothing saved yet
    [InlineData(new[] { 1 }, 2, 0, 0, 3, false)]         // not ticked
    public void An_episode_counts_as_watched_once_it_was_played_through(int[] ticked, int current, int time, int duration, int number, bool expected)
    {
        var entry = new MySpace.Core.Library.LibraryEntry { Episode = current, Time = time, Duration = duration, WatchedEpisodes = [.. ticked] };
        Assert.Equal(expected, DownloadManager.IsFinished(entry, number, chapter: false));
    }

    private sealed class SyncProgress(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
    }
}
