using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using MySpace.Core.Account;
using MySpace.Core.Api;
using MySpace.Core.Downloads;
using MySpace.Core.Library;
using MySpace.Core.Models;
using MySpace.Core.Playback;
using MySpace.Core.Presence;
using MySpace.Core.Sites;
using MySpace.Services;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.Streaming.Adaptive;
using PointerDeviceType = Microsoft.UI.Input.PointerDeviceType;
using VirtualKey = Windows.System.VirtualKey;
using WinHttp = Windows.Web.Http;

namespace MySpace.Pages;

/// <summary>
/// The native player. Streams play straight from the source to this PC with Windows' own HLS
/// engine. If a server can't find or play the episode, the next one is tried. Progress, watched
/// episodes and list status are saved the way the website saves them. The controls follow the
/// website's 3ellwa player: glass pills, a chaptered seek bar, a tabbed settings panel, hold for
/// 2x, and feedback bubbles for every key.
/// </summary>
public sealed partial class PlayerPage : Page
{
    private static readonly TimeSpan SaveEvery = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan HideAfter = TimeSpan.FromSeconds(3);
    private static readonly string[] Aspects = ["auto", "16:9", "4:3", "21:9", "fill"];

    private const string PlayGlyph = "", PauseGlyph = "";

    private readonly LibraryService _library = AppServices.Get<LibraryService>();
    private readonly AccountService _account = AppServices.Get<AccountService>();
    private readonly PlayerSettings _settings = AppServices.Get<PlayerSettings>();
    private readonly DownloadManager _downloads = AppServices.Get<DownloadManager>();
    private IReadOnlyList<IEpisodeSource> _sources = [];
    private Dictionary<int, string> _episodeLabels = [];
    private Dictionary<int, Episode> _episodeInfo = [];
    private readonly Presence _presence = AppServices.Get<Presence>();
    private readonly DispatcherQueueTimer _presenceTimer;
    private readonly DispatcherQueue _ui = DispatcherQueue.GetForCurrentThread();
    private readonly DispatcherQueueTimer _saveTimer;
    private readonly DispatcherQueueTimer _hideTimer;
    private readonly DispatcherQueueTimer _upNextTimer;
    private readonly DispatcherQueueTimer _noteTimer;
    private readonly DispatcherQueueTimer _feedbackTimer;
    private readonly DispatcherQueueTimer _seekBubbleTimer;
    private readonly DispatcherQueueTimer _holdTimer;
    private readonly DispatcherQueueTimer _settingsSaveTimer;

    private PlayRequest _request = null!;
    private Title? _title;
    private AnimeTitle? _match;
    private List<int> _episodes = [];
    private int _episode;
    private bool _dub;
    private IEpisodeSource? _source;
    private PlaybackStream? _stream;
    private MediaPlayer? _player;
    private MediaPlaybackItem? _item;
    private AdaptiveMediaSource? _adaptive;
    private CancellationTokenSource? _loading;
    private double _resumeAt;
    private bool _startedCounted;
    private bool _statusChecked;
    private PlayerWindowMode _mode = PlayerWindowMode.Normal;
    private int _upNextLeft;
    private readonly HashSet<string> _failedSources = [];
    private readonly HashSet<SkipRange> _autoSkipped = [];
    private IReadOnlyList<HlsVariant> _variants = [];
    private uint? _lockedBitrate;

    // Controls and pointer
    private bool _showRemaining;
    private bool _overControls;
    private bool _cursorHidden;
    private bool _surfacePressed;
    private bool _holding;
    private bool _suppressTap;
    private bool _lastTapToggled;
    private bool _suppressSettings = true; // until the constructor has made the timers
    private double _seekAccumulated;
    private string _tab = "quality";

    // Seek bar
    private sealed record Segment(double Start, double End, string? Name, Rectangle Back, Rectangle Loaded, Rectangle Played);
    private readonly List<Segment> _segments = [];
    private double _segmentsFor = -1;
    private bool _seekDragging;
    private bool _seekHover;
    private double _dragTo;

    public PlayerPage()
    {
        InitializeComponent();
        _saveTimer = Timer(SaveEvery, repeat: true, async () => await SaveProgressAsync());
        // Discord status, refreshed like the website's "now playing" (only changes are sent).
        _presenceTimer = Timer(TimeSpan.FromSeconds(5), repeat: true, PublishNow);
        _hideTimer = Timer(HideAfter, repeat: false, HideChrome);
        _upNextTimer = Timer(TimeSpan.FromSeconds(1), repeat: true, TickUpNext);
        _noteTimer = Timer(TimeSpan.FromSeconds(4), repeat: false, () => Note.IsOpen = false);
        _feedbackTimer = Timer(TimeSpan.FromMilliseconds(900), repeat: false, () => { if (!_holding) Feedback.Opacity = 0; });
        _seekBubbleTimer = Timer(TimeSpan.FromMilliseconds(700), repeat: false, () => { SeekBackBubble.Opacity = 0; SeekForwardBubble.Opacity = 0; _seekAccumulated = 0; });
        _holdTimer = Timer(TimeSpan.FromMilliseconds(450), repeat: false, StartHold);
        _settingsSaveTimer = Timer(TimeSpan.FromMilliseconds(600), repeat: false, () => _ = _settings.SaveAsync());

        foreach (var faded in new UIElement[] { TopBar, BottomBar, BottomShade, Feedback, SeekBackBubble, SeekForwardBubble })
            faded.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(180) };

        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += OnPreviewKeyUp;
        // The video surface and buttons mark pointer events handled; listen to those too so moving
        // the mouse always brings the controls back.
        Root.AddHandler(PointerMovedEvent, new PointerEventHandler(OnPointerMoved), handledEventsToo: true);
        Root.AddHandler(PointerPressedEvent, new PointerEventHandler(OnPointerMoved), handledEventsToo: true);
        BuildAspectChoices();
        SelectTab("quality");
        _suppressSettings = false;
    }

    private DispatcherQueueTimer Timer(TimeSpan interval, bool repeat, Action tick)
    {
        var timer = _ui.CreateTimer();
        timer.Interval = interval;
        timer.IsRepeating = repeat;
        timer.Tick += (_, _) => tick();
        return timer;
    }

    // ---------- page lifetime ----------

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is not PlayRequest request) return;
        _request = request;
        _episode = request.Episode;
        _sources = AppServices.Get<PlaybackSources>().For(request.Site);
        DownloadPill.Visibility = request.Site == Site.Animee ? Visibility.Visible : Visibility.Collapsed;
        _downloads.Changed += OnDownloadChanged;
        _downloads.ListChanged += OnDownloadListChanged;
        await _settings.LoadAsync();
        ShowSettings();
        await StartAsync();
    }

    protected override async void OnNavigatingFrom(NavigatingCancelEventArgs e)
    {
        base.OnNavigatingFrom(e);
        _loading?.Cancel();
        _downloads.Changed -= OnDownloadChanged;
        _downloads.ListChanged -= OnDownloadListChanged;
        foreach (var timer in new[] { _saveTimer, _presenceTimer, _hideTimer, _upNextTimer, _noteTimer, _feedbackTimer, _seekBubbleTimer, _holdTimer })
            timer.Stop();
        SetWindowMode(PlayerWindowMode.Normal);
        SetCursorHidden(false);
        if (_settingsSaveTimer.IsRunning) { _settingsSaveTimer.Stop(); await _settings.SaveAsync(); }
        _presence.Browsing(_request.Site);
        await SaveProgressAsync();
        ClosePlayer();
        EmbedView.Close(); // ends the web player's browser process
        _ = _account.FlushAsync();
    }

    private async Task StartAsync()
    {
        ShowStatus("Finding the episode…", busy: true);
        try
        {
            var sites = AppServices.Get<SiteClients>();
            var saved = _downloads.Items.FirstOrDefault(r => r.IsDone && r.Kind == DownloadKind.Episode && r.Site == SiteInfo.Of(_request.Site).Name && r.TitleId == _request.Id && r.Match is not null);
            try
            {
                _title = (await sites[_request.Site].GetTitleAsync(_request.Id)).Value;
                _match = new AnimeTitle(_title.Id,
                    new[] { _title.Name, _title.NameRomaji, _title.NameNative }.Where(n => !string.IsNullOrWhiteSpace(n)).Cast<string>().Distinct().ToList(),
                    _title.Year, _title.Format, _title.Episodes, string.Equals(_title.Status, "FINISHED", StringComparison.OrdinalIgnoreCase));
            }
            catch (ApiException) when (saved is not null)
            {
                // Offline, never opened here before: what was saved with the download is enough to play it.
                _title = new Title { Id = saved.TitleId, Name = saved.TitleName, Cover = saved.Cover, Format = saved.Format, Year = saved.Year, Episodes = saved.Match!.Episodes };
                _match = saved.Match.ToAnimeTitle();
                _episodes = [.. _downloads.Items.Where(r => r.IsDone && r.Kind == DownloadKind.Episode && r.Site == saved.Site && r.TitleId == saved.TitleId).Select(r => r.Number).Order()];
            }
            TitleText.Text = _title.DisplayName;
            try
            {
                var list = (await sites[_request.Site].GetEpisodesAsync(_request.Id)).Value;
                _episodes = list.Episodes.Select(ep => ep.Number).Where(n => n > 0).Distinct().Order().ToList();
                // TV on cinemee: "S2 · E1" for an episode numbered straight through the seasons.
                _episodeLabels = list.Episodes.Where(ep => ep.Season is not null && ep.Label is not null)
                    .GroupBy(ep => ep.Number).ToDictionary(g => g.Key, g => g.First().Label!);
                _episodeInfo = list.Episodes.Where(ep => ep.Number > 0).GroupBy(ep => ep.Number).ToDictionary(g => g.Key, g => g.First());
            }
            catch (ApiException error) { Log.Warn("player: episode list unavailable", error); }

            // Audio: what you chose for this title last time, else the account's "prefer dub".
            var entry = await _library.GetAsync(_request.Site, _request.Id);
            _dub = entry?.Language switch { "dub" => true, "sub" => false, _ => ((_account.Prefs ?? 0) & 4) != 0 };
            if (!_sources.Any(s => s.OffersDub)) _dub = false; // movies and TV: one version
            if (_settings.SmartResume && entry is { Episode: var ep, Time: > 10 } && ep == _episode && (entry.Duration == 0 || entry.Time < entry.Duration - 30))
                _resumeAt = entry.Time;
            await PlayAsync();
        }
        catch (ApiException error)
        {
            Log.Warn("player: title unavailable", error);
            ShowStatus(error.Message, busy: false, retry: true);
        }
    }

    // ---------- choosing and opening a stream ----------

    /// <summary>Servers in the order to try: the account's "prefer AnimeParadise" moves JoJo first for subtitled.</summary>
    private IEnumerable<IEpisodeSource> Order()
    {
        var list = Available(_dub).ToList();
        // The downloaded copy always comes first.
        if (!_dub && ((_account.Prefs ?? 0) & 8) != 0) list = [.. list.OrderBy(s => s is DownloadedSource ? 0 : s.Id == "animeparadise" ? 1 : 2)];
        return list;
    }

    /// <summary>The servers for this episode: the downloaded copy only when this episode is downloaded (with a dub, for dub).</summary>
    private IEnumerable<IEpisodeSource> Available(bool dub) => _sources.Where(s => (!dub || s.OffersDub) && (s is not DownloadedSource local
        || (dub ? local.HasDub(_request.Id, _episode) : local.Has(_request.Id, _episode))));

    private async Task PlayAsync(IEpisodeSource? only = null)
    {
        if (_match is null) return;
        _loading?.Cancel();
        var cts = _loading = new CancellationTokenSource();
        ClosePlayer();
        _startedCounted = false;
        _statusChecked = false;
        _autoSkipped.Clear();
        CancelUpNext();
        UpdateEpisodeText();
        BuildServerList();

        var problems = new List<string>();
        foreach (var source in only is null ? Order().Where(s => !_failedSources.Contains(s.Id)) : [only])
        {
            ShowStatus($"Loading episode {_episode} from {source.Name}…", busy: true);
            try
            {
                var stream = await source.GetStreamAsync(_match, _episode, _dub, cts.Token);
                if (cts.IsCancellationRequested) return;
                if (stream.Embed is not null ? await OpenEmbedAsync(source, stream, cts.Token) : await OpenAsync(source, stream, cts.Token)) return;
                problems.Add($"{source.Name}: the video wouldn't start.");
            }
            catch (PlaybackException error)
            {
                Log.Info($"player: {source.Id} ep {_episode} {(_dub ? "dub" : "sub")}: {error.Message}");
                problems.Add($"{source.Name}: {error.Message}");
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { return; }
        }
        if (cts.IsCancellationRequested) return;
        var hint = _dub ? " Try Sub, or another episode." : "";
        ShowStatus($"Episode {_episode} couldn't be played.{hint}\n\n{string.Join("\n", problems)}", busy: false, retry: true);
        // Another server may have it: keep the server button in sight, not only behind the gear.
        if (_sources.Count > 1)
        {
            ServerPill.Visibility = Visibility.Visible;
            ServerName.Text = "Servers";
        }
    }

    private async Task<bool> OpenAsync(IEpisodeSource source, PlaybackStream stream, CancellationToken ct)
    {
        var isLocal = stream.Manifest.Host == DownloadedSource.Host;
        var http = new WinHttp.HttpClient(isLocal ? new LocalHlsFilter(_downloads.Folder) : new HlsHttpFilter(stream.Headers));
        var created = await AdaptiveMediaSource.CreateFromUriAsync(stream.Manifest, http);
        if (ct.IsCancellationRequested) return true;
        // A playlist that briefly came back as an error page fails the whole stream; one more go.
        if (created.Status is AdaptiveMediaSourceCreationStatus.ManifestParseFailure or AdaptiveMediaSourceCreationStatus.ManifestDownloadFailure)
        {
            Log.Info($"player: {source.Id} stream refused ({created.Status}), trying once more");
            try { await Task.Delay(TimeSpan.FromSeconds(2), ct); } catch (OperationCanceledException) { return true; }
            created = await AdaptiveMediaSource.CreateFromUriAsync(stream.Manifest, http);
            if (ct.IsCancellationRequested) return true;
        }
        if (created.Status != AdaptiveMediaSourceCreationStatus.Success)
        {
            Log.Warn($"player: {source.Id} stream refused: {created.Status} {created.ExtendedError?.Message}");
            return false;
        }

        _adaptive = created.MediaSource;
        // Windows starts at the lowest quality and climbs slowly. Start instead at the best one the
        // connection measured last time can carry (or a middle one the first time), so a slow line
        // doesn't wait half a minute for a 1080p first chunk.
        if (StartBitrate(_adaptive.AvailableBitrates, _settings.Bandwidth) is { } start) _adaptive.InitialBitrate = start;
        var lastDownload = DateTime.UtcNow;
        _adaptive.DownloadCompleted += (_, _) => lastDownload = DateTime.UtcNow;
        var media = MediaSource.CreateFromAdaptiveMediaSource(_adaptive);
        await AddSubtitlesAsync(media, stream, ct);
        if (ct.IsCancellationRequested) return true;

        var item = new MediaPlaybackItem(media);
        var display = item.GetDisplayProperties();
        display.Type = MediaPlaybackType.Video;
        display.VideoProperties.Title = _title?.DisplayName ?? "";
        display.VideoProperties.Subtitle = $"Episode {_episode}";
        item.ApplyDisplayProperties(display);
        item.AudioTracksChanged += (_, _) => _ui.TryEnqueue(ChooseAudio);
        item.TimedMetadataTracksChanged += (_, _) => _ui.TryEnqueue(BuildSubtitleList);

        var opened = new TaskCompletionSource<bool>();
        var player = new MediaPlayer { AutoPlay = true, Volume = Math.Min(_settings.Volume, 1), IsMuted = _settings.Muted };
        AttachBoost(player);
        player.CommandManager.NextBehavior.EnablingRule = MediaCommandEnablingRule.Always;
        player.CommandManager.PreviousBehavior.EnablingRule = MediaCommandEnablingRule.Always;
        player.CommandManager.NextReceived += (_, e) => { e.Handled = true; _ui.TryEnqueue(() => GoTo(NextEpisode())); };
        player.CommandManager.PreviousReceived += (_, e) => { e.Handled = true; _ui.TryEnqueue(() => GoTo(PreviousEpisode())); };
        player.MediaOpened += (_, _) => opened.TrySetResult(true);
        player.MediaFailed += (_, e) =>
        {
            Log.Warn($"player: {source.Id} media failed: {e.Error} {e.ErrorMessage} {e.ExtendedErrorCode?.Message}");
            if (!opened.TrySetResult(false)) _ui.TryEnqueue(() => OnFailedWhilePlaying(source));
        };
        player.MediaEnded += (_, _) => _ui.TryEnqueue(async () => await OnEndedAsync());
        player.VolumeChanged += (_, _) => _ui.TryEnqueue(ShowVolume);
        player.IsMutedChanged += (_, _) => _ui.TryEnqueue(ShowVolume);
        player.PlaybackSession.PlaybackStateChanged += (s, _) => _ui.TryEnqueue(() => OnStateChanged(s.PlaybackState));
        player.PlaybackSession.PositionChanged += (s, _) => _ui.TryEnqueue(() => OnPosition(s.Position.TotalSeconds));
        player.PlaybackSession.NaturalDurationChanged += (_, _) => _ui.TryEnqueue(() => DrawSeekBar());
        player.Source = item;

        _player = player;
        _item = item;
        _source = source;
        _stream = stream;
        Player.SetMediaPlayer(player);

        // Wait while video keeps arriving; give up after 25 s with nothing new (or 2 minutes in all).
        var began = DateTime.UtcNow;
        while (!opened.Task.IsCompleted && !ct.IsCancellationRequested
            && DateTime.UtcNow - lastDownload < TimeSpan.FromSeconds(25) && DateTime.UtcNow - began < TimeSpan.FromMinutes(2))
        {
            try { await Task.WhenAny(opened.Task, Task.Delay(TimeSpan.FromSeconds(1), ct)); }
            catch (OperationCanceledException) { break; }
        }
        var ok = opened.Task.IsCompleted && opened.Task.Result;
        if (!ok && !ct.IsCancellationRequested)
            Log.Warn($"player: {source.Id} ep {_episode} didn't start in {(DateTime.UtcNow - began).TotalSeconds:0} s (last data {(DateTime.UtcNow - lastDownload).TotalSeconds:0} s ago)");
        if (ct.IsCancellationRequested) return true;
        if (!ok)
        {
            ClosePlayer();
            return false;
        }

        if (_resumeAt > 0)
        {
            player.PlaybackSession.Position = TimeSpan.FromSeconds(_resumeAt);
            ShowNote($"Resumed at {Clock(_resumeAt)}.", InfoBarSeverity.Informational);
            _resumeAt = 0;
        }
        player.PlaybackSession.PlaybackRate = _settings.Speed;
        _adaptive.PlaybackBitrateChanged += (_, _) => _ui.TryEnqueue(BuildQualityList);
        _lockedBitrate = null;
        _variants = [];
        if (!isLocal) _ = LoadQualitiesAsync(stream, ct);

        HideStatus();
        // Keys go to the player page, not the search box that had focus before. The page itself takes
        // focus so no button lights up or shows its tooltip.
        Focus(FocusState.Programmatic);
        ChooseAudio();
        BuildSubtitleList();
        BuildServerList();
        BuildQualityList();
        ShowVolume();
        _segmentsFor = -1;
        DrawSeekBar();
        _saveTimer.Start();
        _presenceTimer.Start();
        ShowChrome();
        Log.Info($"player: playing {source.Id} ep {_episode} {(_dub ? "dub" : "sub")}");
        return true;
    }

    /// <summary>Subtitle files are fetched by the app (the host wants its own headers) and handed to Windows.</summary>
    private static async Task AddSubtitlesAsync(MediaSource media, PlaybackStream stream, CancellationToken ct)
    {
        if (stream.Subtitles.Count == 0) return;
        var http = AppServices.Get<HttpClient>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var downloads = stream.Subtitles.Take(24).Select(async track =>
        {
            try
            {
                // Downloaded episodes keep their subtitles next to the video.
                if (track.Url.IsFile) return (track, await File.ReadAllBytesAsync(track.Url.LocalPath, timeout.Token));
                using var request = new HttpRequestMessage(HttpMethod.Get, track.Url);
                foreach (var (name, value) in stream.Headers) request.Headers.TryAddWithoutValidation(name, value);
                using var response = await http.SendAsync(request, timeout.Token);
                if (!response.IsSuccessStatusCode) { Log.Warn($"subtitle {track.Label}: HTTP {(int)response.StatusCode}"); return null; }
                var bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token);
                return (track, bytes);
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException)
            {
                Log.Warn($"subtitle {track.Label} not loaded: {error.Message}");
                return ((SubtitleTrack, byte[])?)null;
            }
        });
        foreach (var result in await Task.WhenAll(downloads))
        {
            if (result is not var (track, bytes)) continue;
            var memory = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await memory.WriteAsync(bytes.AsBuffer());
            memory.Seek(0);
            var text = TimedTextSource.CreateFromStream(memory, track.Language);
            text.Resolved += (_, e) =>
            {
                if (e.Error is not null) { Log.Warn($"subtitle {track.Label}: {e.Error.ErrorCode}"); return; }
                foreach (var t in e.Tracks) t.Label = track.Label;
            };
            media.ExternalTimedTextSources.Add(text);
        }
    }

    private void ClosePlayer()
    {
        _saveTimer.Stop();
        _presenceTimer.Stop();
        CloseEmbed();
        Player.SetMediaPlayer(null);
        _player?.Dispose();
        _player = null;
        _item = null;
        _adaptive = null;
        _stream = null;
        _variants = [];
        SkipButton.Visibility = Visibility.Collapsed;
        Buffering.Visibility = Visibility.Collapsed;
        CenterPlay.Visibility = Visibility.Collapsed;
        UpdatePlayIcons();
    }

    private async void OnFailedWhilePlaying(IEpisodeSource source)
    {
        // The stream broke mid-episode: keep the place and move on to the next server.
        _resumeAt = CurrentTime();
        _failedSources.Add(source.Id);
        ShowNote($"{source.Name} stopped playing; trying another server.", InfoBarSeverity.Warning);
        await PlayAsync();
    }

    // ---------- quality ----------

    /// <summary>Reads the stream's qualities (heights) from its master playlist, fetched the way the player fetches it.</summary>
    private async Task LoadQualitiesAsync(PlaybackStream stream, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, stream.Manifest);
            foreach (var (name, value) in stream.Headers) request.Headers.TryAddWithoutValidation(name, value);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var response = await AppServices.Get<HttpClient>().SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode) { Log.Info($"player: qualities: HTTP {(int)response.StatusCode}"); return; }
            var variants = HlsVariants.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            if (ct.IsCancellationRequested || _stream != stream) return;
            _variants = variants;
            // The quality chosen before, if this stream has it (else the nearest below it).
            if (_settings.Quality is { } height && Qualities().Where(v => v.Height <= height).OrderByDescending(v => v.Height).FirstOrDefault() is { } pick)
                SetQuality(pick.Bandwidth, remember: false);
            BuildQualityList();
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            Log.Info($"player: qualities not read: {error.Message}");
        }
    }

    private IEnumerable<HlsVariant> Qualities()
    {
        if (_adaptive is null) return [];
        var available = _adaptive.AvailableBitrates.ToHashSet();
        var named = _variants.Where(v => available.Contains(v.Bandwidth)).ToList();
        // Every bitrate Windows can switch to, named by height where the playlist says it.
        var unnamed = available.Where(b => named.All(v => v.Bandwidth != b)).Select(b => new HlsVariant(b, null));
        return named.Concat(unnamed).OrderByDescending(v => v.Height ?? 0).ThenByDescending(v => v.Bandwidth);
    }

    private void BuildQualityList()
    {
        QualityList.Children.Clear();
        if (_adaptive is null) { QualityList.Children.Add(PanelMessage("Nothing is playing.")); return; }
        var qualities = Qualities().ToList();
        var current = qualities.FirstOrDefault(v => v.Bandwidth == _adaptive.CurrentPlaybackBitrate);
        QualityList.Children.Add(Row("Auto", current?.Label, _lockedBitrate is null, () => SetQuality(null)));
        foreach (var quality in qualities)
            QualityList.Children.Add(Row(quality.Label, quality.Height is null ? null : $"{quality.Bandwidth / 1000} kbps", _lockedBitrate == quality.Bandwidth, () => SetQuality(quality.Bandwidth)));
        if (qualities.Count <= 1) QualityList.Children.Add(PanelMessage("This server sends one quality for this episode."));
        else if (_adaptive.InboundBitsPerSecond > 0)
            QualityList.Children.Add(PanelMessage($"Your connection to this server: about {_adaptive.InboundBitsPerSecond / 1_000_000.0:0.#} Mbps. Auto picks what that can keep playing without stopping."));
    }

    private void SetQuality(uint? bitrate, bool remember = true)
    {
        if (_adaptive is null) return;
        try
        {
            // Widen first so the new range is never empty.
            _adaptive.DesiredMinBitrate = null;
            _adaptive.DesiredMaxBitrate = null;
            if (bitrate is { } b)
            {
                _adaptive.DesiredMaxBitrate = b;
                _adaptive.DesiredMinBitrate = b;
            }
            _lockedBitrate = bitrate;
            var chosen = bitrate is null ? null : Qualities().FirstOrDefault(v => v.Bandwidth == bitrate);
            if (remember)
            {
                // Kept for the next episodes: a height, since bitrates differ between streams.
                _settings.Quality = bitrate is null ? null : chosen?.Height;
                SaveSettingsSoon();
                ShowFeedback("", $"Quality {(bitrate is null ? "Auto" : chosen?.Label ?? "")}");
            }
        }
        catch (ArgumentException error) { Log.Warn("player: quality refused", error); }
        BuildQualityList();
    }

    // ---------- audio and subtitles ----------

    private static bool IsEnglish(string? lang) => lang is not null && lang.StartsWith("en", StringComparison.OrdinalIgnoreCase);
    private static bool IsJapanese(string? lang) => lang is not null && (lang.StartsWith("ja", StringComparison.OrdinalIgnoreCase) || lang.StartsWith("jp", StringComparison.OrdinalIgnoreCase));

    private void ChooseAudio()
    {
        if (_item is null || _item.AudioTracks.Count == 0) return;
        var tracks = _item.AudioTracks;
        var want = Enumerable.Range(0, tracks.Count).FirstOrDefault(i => _dub ? IsEnglish(tracks[i].Language) : IsJapanese(tracks[i].Language), -1);
        if (want >= 0 && tracks.SelectedIndex != want) tracks.SelectedIndex = want;
        // Subtitles follow: on for Japanese audio, off for the dub.
        PickSubtitle(_dub ? null : PreferredSubtitle());
    }

    private int? PreferredSubtitle()
    {
        if (_item is null) return null;
        var tracks = _item.TimedMetadataTracks;
        for (var i = 0; i < tracks.Count; i++) if (IsEnglish(tracks[i].Language) || tracks[i].Label == "English") return i;
        return tracks.Count > 0 ? 0 : null;
    }

    private int? ShownSubtitle()
    {
        var tracks = _item?.TimedMetadataTracks;
        if (tracks is null) return null;
        for (var i = 0; i < tracks.Count; i++)
            if (tracks.GetPresentationMode((uint)i) == TimedMetadataTrackPresentationMode.PlatformPresented) return i;
        return null;
    }

    private void BuildSubtitleList()
    {
        SubtitleList.Children.Clear();
        var tracks = _item?.TimedMetadataTracks;
        if (tracks is null || tracks.Count == 0)
        {
            SubtitleList.Children.Add(Row("Off", null, true, () => { }));
            SubtitleList.Children.Add(PanelMessage(_dub ? "No subtitles with the dub on this server." : "This server sent no subtitles for this episode."));
            UpdateCaptionsButton();
            return;
        }
        var shown = ShownSubtitle();
        if (!_dub && shown is null && !_subtitlesChosen) { PickSubtitle(PreferredSubtitle()); return; }
        SubtitleList.Children.Add(Row("Off", null, shown is null, () => { _subtitlesChosen = true; PickSubtitle(null); }));
        for (var i = 0; i < tracks.Count; i++)
        {
            var index = i;
            var label = string.IsNullOrEmpty(tracks[i].Label) ? tracks[i].Language : tracks[i].Label;
            SubtitleList.Children.Add(Row(label, null, shown == i, () => { _subtitlesChosen = true; PickSubtitle(index); }));
        }
        UpdateCaptionsButton();
    }

    private bool _subtitlesChosen;

    private void PickSubtitle(int? index)
    {
        if (_item is null) return;
        var tracks = _item.TimedMetadataTracks;
        for (var i = 0; i < tracks.Count; i++)
            tracks.SetPresentationMode((uint)i, i == index ? TimedMetadataTrackPresentationMode.PlatformPresented : TimedMetadataTrackPresentationMode.Disabled);
        BuildSubtitleList();
    }

    private void UpdateCaptionsButton()
    {
        var any = _item?.TimedMetadataTracks.Count > 0;
        var on = ShownSubtitle() is not null;
        CaptionsButton.IsEnabled = any;
        CaptionsIcon.Opacity = on ? 1 : 0.55;
        AutomationProperties.SetName(CaptionsButton, on ? "Subtitles on" : "Subtitles off");
    }

    private void ToggleSubtitles()
    {
        if (_item is not { TimedMetadataTracks.Count: > 0 }) return;
        var on = ShownSubtitle() is not null;
        _subtitlesChosen = true;
        PickSubtitle(on ? null : PreferredSubtitle());
        ShowFeedback("", on ? "Subtitles off" : "Subtitles on");
    }

    private async Task RememberLanguageAsync()
    {
        if (_title is null) return;
        try { await _library.EditAsync(_title, e => e.Language = _dub ? "dub" : "sub"); }
        catch (Exception error) { Log.Error("saving the audio choice failed", error); }
    }

    // ---------- servers (Sub and Dub, as on the website) ----------

    private void BuildServerList()
    {
        ServerList.Children.Clear();
        var hasDub = _sources.Any(s => s.OffersDub);
        foreach (var dub in hasDub ? new[] { false, true } : [false])
        {
            if (hasDub) ServerList.Children.Add(Header(dub ? "DUB" : "SUB"));
            var any = false;
            foreach (var source in Available(dub))
            {
                any = true;
                var detail = _failedSources.Contains(source.Id) ? "didn't play" : null;
                ServerList.Children.Add(Row(source.Name, detail, _source == source && _dub == dub && IsOpen, () => ChooseServer(source, dub)));
            }
            if (!any) ServerList.Children.Add(PanelMessage("No server here has a dub."));
        }
    }

    private async void ChooseServer(IEpisodeSource source, bool dub)
    {
        if (_match is null || (source == _source && dub == _dub && IsOpen)) return;
        var changedLanguage = dub != _dub;
        _dub = dub;
        if (changedLanguage) await RememberLanguageAsync();
        // Same stream with both audio tracks: just switch.
        if (source == _source && _item is not null && _item.AudioTracks.Any(t => dub ? IsEnglish(t.Language) : IsJapanese(t.Language)))
        {
            _subtitlesChosen = false;
            ChooseAudio();
            BuildServerList();
            ShowFeedback("", dub ? "English dub" : "Japanese with subtitles");
            return;
        }
        // Another language may be timed differently, so the dub starts at the beginning.
        _resumeAt = changedLanguage && dub ? 0 : CurrentTime();
        _failedSources.Remove(source.Id);
        _subtitlesChosen = false;
        CloseSettings();
        await PlayAsync(source);
    }

    // ---------- progress (same rules as the website's player) ----------

    private void OnStateChanged(MediaPlaybackState state)
    {
        UpdatePlayIcons();
        PublishNow();
        Buffering.Visibility = state is MediaPlaybackState.Buffering or MediaPlaybackState.Opening && StatusPanel.Visibility == Visibility.Collapsed
            ? Visibility.Visible : Visibility.Collapsed;
        if (state == MediaPlaybackState.Playing)
        {
            if (!_startedCounted) { _startedCounted = true; _ = MarkStartedAsync(); }
            ShowChrome();
        }
        else if (state == MediaPlaybackState.Paused)
        {
            ShowChrome(keep: true);
            _ = SaveProgressAsync();
        }
    }

    /// <summary>An episode counts as watched as soon as it starts playing, as on the website.</summary>
    private async Task MarkStartedAsync()
    {
        if (_title is null) return;
        var ep = _episode;
        try
        {
            await _library.EditAsync(_title, e =>
            {
                e.WatchedEpisodes.Add(ep);
                e.Episode = ep;
                e.Language = _dub ? "dub" : "sub";
            });
        }
        catch (Exception error) { Log.Error("saving watched failed", error); }
    }

    /// <summary>The highest quality that fits in 80% of the measured speed; 5 Mbps is assumed before any measurement.</summary>
    internal static uint? StartBitrate(IReadOnlyList<uint> available, double measured)
    {
        if (available.Count == 0) return null;
        var budget = (measured > 0 ? measured : 5_000_000) * 0.8;
        var fits = available.Where(b => b <= budget).ToList();
        return fits.Count > 0 ? fits.Max() : available.Min();
    }

    private void RememberBandwidth()
    {
        // Reading a download from disk says nothing about the connection.
        if (_adaptive is not { InboundBitsPerSecond: > 0 } a || _source is DownloadedSource) return;
        var now = (double)a.InboundBitsPerSecond;
        _settings.Bandwidth = _settings.Bandwidth > 0 ? _settings.Bandwidth * 0.6 + now * 0.4 : now;
        SaveSettingsSoon();
    }

    private async Task SaveProgressAsync()
    {
        RememberBandwidth();
        if (_title is null || !IsOpen) return;
        var time = (int)CurrentTime();
        var duration = (int)(_player?.PlaybackSession.NaturalDuration.TotalSeconds ?? _embedDuration);
        if (time <= 0) return;
        var ep = _episode;
        var moveToWatching = false;
        try
        {
            await _library.EditAsync(_title, e =>
            {
                e.Episode = ep;
                e.Time = time;
                e.Duration = duration;
                // Two minutes in: Plan to watch / On hold become Watching.
                if (time > 120 && !_statusChecked && e.Status is ListStatus.Planning or ListStatus.OnHold)
                {
                    e.Status = ListStatus.Watching;
                    moveToWatching = true;
                }
            });
            if (time > 120) _statusChecked = true;
            if (moveToWatching) ShowNote("Moved to Watching on your list.", InfoBarSeverity.Success);
        }
        catch (Exception error) { Log.Error("saving progress failed", error); }
    }

    private async Task OnEndedAsync()
    {
        _saveTimer.Stop();
        if (_title is not null)
        {
            var ep = _episode;
            var last = _episodes.Count > 0 ? _episodes[^1] : _title.Episodes ?? 0;
            var complete = _match?.IsFinished == true && ep >= last && last > 0;
            try
            {
                await _library.EditAsync(_title, e =>
                {
                    e.WatchedEpisodes.Add(ep);
                    e.Episode = ep;
                    e.Time = 0;
                    if (complete && e.Status != ListStatus.Completed) e.Status = ListStatus.Completed;
                });
                if (complete) ShowNote("Finished! Moved to Completed on your list.", InfoBarSeverity.Success);
            }
            catch (Exception error) { Log.Error("saving the finished episode failed", error); }
            _ = _account.FlushAsync();
        }
        if (NextEpisode() is { } n && _settings.AutoplayNext) StartUpNext(n);
    }

    // ---------- position: time, seek bar, skip opening / ending ----------

    private void OnPosition(double seconds)
    {
        UpdateTime(seconds);
        if (!_seekDragging) DrawSeekBar(seconds);

        var range = _stream?.Skips.FirstOrDefault(s => seconds >= s.Start && seconds < s.End - 1);
        if (range is null) { SkipButton.Visibility = Visibility.Collapsed; return; }
        // Auto-skip jumps over each part once; seeking back into it later plays it.
        if (_settings.AutoSkip && _player is not null && _autoSkipped.Add(range))
        {
            _player.PlaybackSession.Position = TimeSpan.FromSeconds(range.End);
            ShowFeedback("", $"Skipped {range.Kind.ToLowerInvariant()}");
            return;
        }
        SkipButton.Content = $"Skip {range.Kind.ToLowerInvariant()}";
        SkipButton.Tag = range.End;
        SkipButton.Visibility = Visibility.Visible;
    }

    private void OnSkip(object sender, RoutedEventArgs e)
    {
        if (_player is not null && SkipButton.Tag is double end) _player.PlaybackSession.Position = TimeSpan.FromSeconds(end);
        SkipButton.Visibility = Visibility.Collapsed;
    }

    private void UpdateTime(double position)
    {
        var duration = Duration();
        TimeText.Text = duration <= 0
            ? Clock(position)
            : _showRemaining ? $"-{Clock(Math.Max(0, duration - position))} / {Clock(duration)}" : $"{Clock(position)} / {Clock(duration)}";
    }

    private void OnTimeClick(object sender, RoutedEventArgs e)
    {
        _showRemaining = !_showRemaining;
        var label = _showRemaining ? "Show current time" : "Show remaining time";
        AutomationProperties.SetName(TimeButton, label);
        ToolTipService.SetToolTip(TimeButton, label);
        UpdateTime(Position());
    }

    private double Duration() => _player?.PlaybackSession.NaturalDuration.TotalSeconds ?? 0;
    private double Position() => _player?.PlaybackSession.Position.TotalSeconds ?? 0;

    /// <summary>
    /// The bar is split at the opening and ending, like chapters. Each piece shows what's loaded
    /// and what's played; it grows while the pointer is over it.
    /// </summary>
    private void DrawSeekBar(double? at = null)
    {
        var duration = Duration();
        var width = SeekBar.ActualWidth;
        if (duration <= 0 || width <= 0)
        {
            SeekTrack.Children.Clear();
            _segments.Clear();
            SeekThumb.Opacity = 0;
            return;
        }
        var key = duration * 100000 + width;
        if (_segmentsFor != key) BuildSegments(duration);
        _segmentsFor = key;

        var position = at ?? Position();
        var loadedTo = position;
        if (_player is not null)
            foreach (var range in _player.PlaybackSession.GetBufferedRanges())
                if (range.Start.TotalSeconds <= position + 1 && range.End.TotalSeconds > loadedTo) loadedTo = range.End.TotalSeconds;

        var height = _seekHover || _seekDragging ? 8.0 : 5.0;
        var top = (SeekTrack.Height - height) / 2;
        for (var i = 0; i < _segments.Count; i++)
        {
            var s = _segments[i];
            var x0 = s.Start / duration * width + (i > 0 ? 1.5 : 0);
            var x1 = s.End / duration * width - (i < _segments.Count - 1 ? 1.5 : 0);
            var w = Math.Max(0, x1 - x0);
            var span = Math.Max(0.001, s.End - s.Start);
            foreach (var (rect, fraction) in new[] { (s.Back, 1.0), (s.Loaded, (loadedTo - s.Start) / span), (s.Played, (position - s.Start) / span) })
            {
                rect.Width = w * Math.Clamp(fraction, 0, 1);
                rect.Height = height;
                Canvas.SetLeft(rect, x0);
                Canvas.SetTop(rect, top);
            }
        }
        SeekThumb.Margin = new Thickness(Math.Clamp(position / duration, 0, 1) * width - SeekThumb.Width / 2, 0, 0, 0);
        SeekThumb.Opacity = _seekHover || _seekDragging ? 1 : 0;
    }

    private void BuildSegments(double duration)
    {
        SeekTrack.Children.Clear();
        _segments.Clear();
        var cuts = new List<(double Start, double End, string? Name)>();
        var at = 0.0;
        foreach (var skip in (_stream?.Skips ?? []).Where(s => s.End > s.Start && s.Start < duration).OrderBy(s => s.Start))
        {
            var start = Math.Max(at, skip.Start);
            var end = Math.Min(duration, skip.End);
            if (end <= start) continue;
            if (start > at + 1) cuts.Add((at, start, null));
            cuts.Add((start, end, skip.Kind));
            at = end;
        }
        if (duration > at) cuts.Add((at, duration, null));
        foreach (var (start, end, name) in cuts)
        {
            Rectangle Bar(string color) => new() { Fill = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(Convert.ToByte(color[..2], 16), 255, 255, 255)), RadiusX = 2, RadiusY = 2 };
            var segment = new Segment(start, end, name, Bar("33"), Bar("4D"), Bar("FF"));
            SeekTrack.Children.Add(segment.Back);
            SeekTrack.Children.Add(segment.Loaded);
            SeekTrack.Children.Add(segment.Played);
            _segments.Add(segment);
        }
    }

    private double SeekTimeAt(PointerRoutedEventArgs e)
    {
        var x = e.GetCurrentPoint(SeekBar).Position.X;
        return Math.Clamp(x / Math.Max(1, SeekBar.ActualWidth), 0, 1) * Duration();
    }

    private void ShowSeekPreview(PointerRoutedEventArgs e, double time)
    {
        if (Duration() <= 0) { SeekPreview.Visibility = Visibility.Collapsed; return; }
        SeekPreviewText.Text = Clock(time);
        var chapter = _stream?.Skips.FirstOrDefault(s => time >= s.Start && time < s.End)?.Kind;
        SeekPreviewChapter.Text = chapter ?? "";
        SeekPreviewChapter.Visibility = chapter is null ? Visibility.Collapsed : Visibility.Visible;
        SeekPreview.Visibility = Visibility.Visible;
        SeekPreview.UpdateLayout();
        var x = e.GetCurrentPoint(Root).Position.X;
        var top = SeekBar.TransformToVisual(Root).TransformPoint(default).Y;
        var left = Math.Clamp(x - SeekPreview.ActualWidth / 2, 8, Math.Max(8, Root.ActualWidth - SeekPreview.ActualWidth - 8));
        SeekPreview.Margin = new Thickness(left, 0, 0, Root.ActualHeight - top + 4);
    }

    private void OnSeekEntered(object sender, PointerRoutedEventArgs e) { _seekHover = true; DrawSeekBar(); }

    private void OnSeekExited(object sender, PointerRoutedEventArgs e)
    {
        _seekHover = false;
        if (!_seekDragging) SeekPreview.Visibility = Visibility.Collapsed;
        DrawSeekBar();
    }

    private void OnSeekMoved(object sender, PointerRoutedEventArgs e)
    {
        var time = SeekTimeAt(e);
        ShowSeekPreview(e, time);
        if (_seekDragging) { _dragTo = time; DrawSeekBar(time); UpdateTime(time); }
    }

    private void OnSeekPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_player is null || Duration() <= 0) return;
        _seekDragging = SeekBar.CapturePointer(e.Pointer);
        _dragTo = SeekTimeAt(e);
        DrawSeekBar(_dragTo);
        ShowSeekPreview(e, _dragTo);
        e.Handled = true;
    }

    private void OnSeekReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_seekDragging) return;
        _seekDragging = false;
        SeekBar.ReleasePointerCaptures();
        if (_player is not null) _player.PlaybackSession.Position = TimeSpan.FromSeconds(_dragTo);
        if (!_seekHover) SeekPreview.Visibility = Visibility.Collapsed;
        DrawSeekBar(_dragTo);
        ShowChrome();
    }

    private void OnSeekSizeChanged(object sender, SizeChangedEventArgs e) => DrawSeekBar();

    // ---------- episodes ----------

    private int? NextEpisode()
    {
        if (_episodes.Count > 0) return _episodes.FirstOrDefault(n => n > _episode) is var n && n > 0 ? n : null;
        var total = _title?.AvailableEpisodes ?? _title?.Episodes;
        return total is null || _episode < total ? _episode + 1 : null;
    }

    private int? PreviousEpisode()
    {
        if (_episodes.Count > 0) return _episodes.LastOrDefault(n => n < _episode) is var n && n > 0 ? n : null;
        return _episode > 1 ? _episode - 1 : null;
    }

    private async void GoTo(int? episode)
    {
        if (episode is not { } n || n == _episode) return;
        await SaveProgressAsync();
        _episode = n;
        _resumeAt = 0;
        _failedSources.Clear();
        _subtitlesChosen = false;
        await PlayAsync();
    }

    /// <summary>Tells the Discord status what's on screen (see Presence; unchanged states aren't re-sent).</summary>
    private void PublishNow()
    {
        if (_title is null || !IsOpen) return;
        var total = _episodes.Count > 0 ? _episodes[^1] : _title.Episodes;
        var movie = _request.Site == Site.Cinemee && total == 1;
        _episodeInfo.TryGetValue(_episode, out var info);
        var name = info?.Name is { Length: > 0 } n && !System.Text.RegularExpressions.Regex.IsMatch(n, @"^Episode \d+$") ? n : "";
        var duration = _player is not null ? Duration() : _embedDuration;
        bool? paused = _player is not null
            ? _player.PlaybackSession.PlaybackState != MediaPlaybackState.Playing
            : _embedPaused;
        var host = SiteInfo.Of(_request.Site).Host;
        _presence.Show(new NowPlaying(
            _request.Site,
            Reading: false,
            Title: _title.Name ?? "",
            Episode: movie ? "" : info?.Label ?? $"Episode {_episode}",
            EpisodeTitle: name,
            Season: info?.Season,
            Number: info is { Season: not null, EpisodeInSeason: { } inSeason } ? inSeason : _episode,
            Time: _player is not null || _embedTime > 0 ? CurrentTime() : null,
            Duration: duration > 0 ? duration : null,
            Paused: paused,
            Cover: Uri.TryCreate(host, _title.Cover, out var cover) ? cover.ToString() : null,
            Url: DiscordActivity.TitleUrl(_request.Site, _request.Id, _title.Name)));
    }

    private void UpdateEpisodeText()
    {
        var total = _episodes.Count > 0 ? _episodes[^1] : _title?.Episodes;
        EpisodeText.Text = _request.Site == Site.Cinemee && total == 1 ? "Movie"
            : _episodeLabels.TryGetValue(_episode, out var label) ? $"{label} · episode {_episode} of {total}"
            : total is > 0 ? $"Episode {_episode} of {total}" : $"Episode {_episode}";
        PrevButton.IsEnabled = PreviousEpisode() is not null;
        NextButton.IsEnabled = NextEpisode() is not null;
        UpdateDownloadButton();
    }

    private void OnNext(object sender, RoutedEventArgs e) => GoTo(NextEpisode());
    private void OnPrevious(object sender, RoutedEventArgs e) => GoTo(PreviousEpisode());

    private void StartUpNext(int next)
    {
        _upNextLeft = 8;
        UpNextText.Text = $"Episode {next} in {_upNextLeft} s";
        UpNext.Visibility = Visibility.Visible;
        ShowChrome(keep: true);
        _upNextTimer.Start();
    }

    private void TickUpNext()
    {
        _upNextLeft--;
        if (_upNextLeft <= 0) { CancelUpNext(); GoTo(NextEpisode()); return; }
        UpNextText.Text = $"Episode {NextEpisode()} in {_upNextLeft} s";
    }

    private void CancelUpNext()
    {
        _upNextTimer.Stop();
        UpNext.Visibility = Visibility.Collapsed;
    }

    private void OnCancelUpNext(object sender, RoutedEventArgs e) => CancelUpNext();

    // ---------- play, seek, volume, speed ----------

    private void TogglePlay()
    {
        if (_player is null) return;
        if (_player.PlaybackSession.PlaybackState is MediaPlaybackState.Paused or MediaPlaybackState.None) _player.Play(); else _player.Pause();
    }

    private void OnPlayPause(object sender, RoutedEventArgs e) => TogglePlay();

    /// <summary>The big button in the middle shows while paused, as on the website's player.</summary>
    private void UpdateCenterPlay()
        => CenterPlay.Visibility = _player?.PlaybackSession.PlaybackState == MediaPlaybackState.Paused
            && StatusPanel.Visibility == Visibility.Collapsed && UpNext.Visibility == Visibility.Collapsed
            ? Visibility.Visible : Visibility.Collapsed;

    private void UpdatePlayIcons()
    {
        // Loading or buffering counts as playing: the button then pauses.
        var playing = _player?.PlaybackSession.PlaybackState is MediaPlaybackState.Playing or MediaPlaybackState.Buffering or MediaPlaybackState.Opening;
        PlayIcon.Glyph = CenterPlayIcon.Glyph = playing ? PauseGlyph : PlayGlyph;
        var label = playing ? "Pause" : "Play";
        AutomationProperties.SetName(PlayButton, label);
        AutomationProperties.SetName(CenterPlay, label);
        ToolTipService.SetToolTip(PlayButton, $"{label} (K)");
        UpdateCenterPlay();
    }

    private void Seek(double seconds)
    {
        if (_player is null) return;
        var s = _player.PlaybackSession;
        var target = Math.Clamp(s.Position.TotalSeconds + seconds, 0, Math.Max(0, s.NaturalDuration.TotalSeconds - 1));
        s.Position = TimeSpan.FromSeconds(target);
        // Presses in a row add up: −10 s, −20 s, …
        if (_seekAccumulated != 0 && Math.Sign(_seekAccumulated) != Math.Sign(seconds)) _seekAccumulated = 0;
        _seekAccumulated += seconds;
        var back = _seekAccumulated < 0;
        (back ? SeekBackText : SeekForwardText).Text = $"{(back ? "−" : "+")}{Math.Abs(_seekAccumulated):0} s";
        SeekBackBubble.Opacity = back ? 1 : 0;
        SeekForwardBubble.Opacity = back ? 0 : 1;
        _seekBubbleTimer.Stop();
        _seekBubbleTimer.Start();
        UpdateTime(target);
        DrawSeekBar(target);
    }

    private void SeekTo(double fraction)
    {
        if (_player is null || Duration() <= 0) return;
        _player.PlaybackSession.Position = TimeSpan.FromSeconds(Math.Clamp(fraction, 0, 1) * Math.Max(0, Duration() - 1));
    }

    private void OnBack10(object sender, RoutedEventArgs e) => Seek(-10);
    private void OnForward10(object sender, RoutedEventArgs e) => Seek(10);

    // ---------- volume and audio boost ----------
    // One level from 0 to 2 (200%): up to 1 it's the player's own volume; above 1 the player stays
    // at full volume and the boost effect (MySpaceAudio.dll, see app.manifest) adds the gain.

    private const string BoostEffect = "MySpaceAudio.BoostEffect";
    private const double MaxLevel = 2;
    private readonly Windows.Foundation.Collections.PropertySet _boost = new() { ["Gain"] = 1.0 };
    private bool _boostWorks = true;
    private double _level = 1;

    private void AttachBoost(MediaPlayer player)
    {
        _level = _boostWorks ? Math.Clamp(_settings.Volume, 0, MaxLevel) : Math.Min(_settings.Volume, 1);
        _boost["Gain"] = Math.Max(1, _level);
        if (!_boostWorks) return;
        try { player.AddAudioEffect(BoostEffect, effectOptional: true, _boost); }
        catch (Exception error)
        {
            // Without it the volume simply tops out at 100%.
            _boostWorks = false;
            _level = Math.Min(_level, 1);
            Log.Warn("player: audio boost unavailable", error);
        }
        VolumeSlider.Maximum = _boostWorks ? MaxLevel * 100 : 100;
    }

    private void SetLevel(double level)
    {
        if (_player is null) return;
        _level = Math.Clamp(Math.Round(level, 2), 0, _boostWorks ? MaxLevel : 1);
        _boost["Gain"] = Math.Max(1, _level);
        _player.IsMuted = false;
        _player.Volume = Math.Min(_level, 1);
        ShowVolume();
    }

    private string LevelText() => $"{(int)Math.Round(_level * 100)}%{(_level > 1 ? " (boost)" : "")}";

    private void SetVolume(double delta)
    {
        if (_player is null) return;
        SetLevel(_level + delta);
        ShowFeedback(VolumeGlyph(), LevelText());
    }

    private void OnMute(object sender, RoutedEventArgs e) => ToggleMute();

    private void ToggleMute()
    {
        if (_player is null) return;
        _player.IsMuted = !_player.IsMuted;
        ShowFeedback(VolumeGlyph(), _player.IsMuted ? "Muted" : LevelText());
    }

    private string VolumeGlyph() => _player is null || _player.IsMuted || _level == 0 ? ""
        : _level < 0.34 ? "" : _level < 0.67 ? "" : "";

    private bool _syncingVolume;

    /// <summary>Volume or mute changed (keys, the slider, or Windows): show it and remember it.</summary>
    private void ShowVolume()
    {
        if (_player is null) return;
        // Changed outside the app (Windows' media controls): that's the new level, boost off.
        if (Math.Abs(_player.Volume - Math.Min(_level, 1)) > 0.005)
        {
            _level = _player.Volume;
            _boost["Gain"] = 1.0;
        }
        VolumeIcon.Glyph = VolumeGlyph();
        AutomationProperties.SetName(MuteButton, _player.IsMuted ? "Unmute" : "Mute");
        ToolTipService.SetToolTip(VolumePill, _level > 1 ? $"Boosted to {(int)Math.Round(_level * 100)}%" : null);
        _syncingVolume = true;
        VolumeSlider.Value = Math.Round(_level * 100);
        _syncingVolume = false;
        if (_settings.Volume != _level || _settings.Muted != _player.IsMuted)
        {
            _settings.Volume = _level;
            _settings.Muted = _player.IsMuted;
            SaveSettingsSoon();
        }
    }

    private void OnVolumeSliderChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_syncingVolume || _player is null) return;
        SetLevel(e.NewValue / 100);
    }

    private void OnVolumeEntered(object sender, PointerRoutedEventArgs e) { VolumeSlider.Width = 90; VolumeSlider.Opacity = 1; }

    private void OnVolumeExited(object sender, PointerRoutedEventArgs e)
    {
        if (VolumeSlider.FocusState != FocusState.Unfocused) return;
        VolumeSlider.Width = 0;
        VolumeSlider.Opacity = 0;
    }

    private void SetSpeed(double speed)
    {
        speed = Math.Clamp(Math.Round(speed / 0.05) * 0.05, 0.25, 2);
        _settings.Speed = speed;
        if (_player is not null && !_holding) _player.PlaybackSession.PlaybackRate = speed;
        _suppressSettings = true;
        SpeedSlider.Value = speed;
        _suppressSettings = false;
        SpeedText.Text = SpeedLabel(speed);
        SaveSettingsSoon();
    }

    private static string SpeedLabel(double speed) => $"{speed:0.##}x";

    private void OnSpeedChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_suppressSettings) return;
        SetSpeed(e.NewValue);
    }

    private void OnSpeedNormal(object sender, RoutedEventArgs e) => SetSpeed(1);

    // Hold the video (mouse or touch) to play at 2x until you let go.
    private void StartHold()
    {
        if (!_surfacePressed || _player?.PlaybackSession.PlaybackState != MediaPlaybackState.Playing) return;
        _holding = true;
        _player.PlaybackSession.PlaybackRate = Math.Max(2, _settings.Speed);
        _feedbackTimer.Stop();
        FeedbackIcon.Glyph = "";
        FeedbackText.Text = $"{SpeedLabel(Math.Max(2, _settings.Speed))} while held";
        Feedback.Opacity = 1;
    }

    private void EndHold()
    {
        if (!_holding) return;
        _holding = false;
        if (_player is not null) _player.PlaybackSession.PlaybackRate = _settings.Speed;
        Feedback.Opacity = 0;
    }

    // ---------- the video surface: tap, double tap, hold ----------

    private void OnSurfacePressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Surface);
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed) return;
        _surfacePressed = true;
        Surface.CapturePointer(e.Pointer);
        _holdTimer.Stop();
        _holdTimer.Start();
    }

    private void OnSurfaceReleased(object sender, PointerRoutedEventArgs e)
    {
        _holdTimer.Stop();
        _surfacePressed = false;
        Surface.ReleasePointerCaptures();
        if (_holding)
        {
            EndHold();
            _suppressTap = true;
        }
    }

    private void OnSurfaceTapped(object sender, TappedRoutedEventArgs e)
    {
        _lastTapToggled = false;
        if (_suppressTap) { _suppressTap = false; return; }
        if (SettingsPanel.Visibility == Visibility.Visible) { CloseSettings(); return; }
        // A mouse click plays or pauses; on touch the first tap only shows the controls.
        if (e.PointerDeviceType != PointerDeviceType.Mouse && TopBar.Opacity < 1) { ShowChrome(); return; }
        TogglePlay();
        _lastTapToggled = true;
        ShowChrome();
    }

    private void OnSurfaceDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // The first tap already played or paused; put that back.
        if (_lastTapToggled) TogglePlay();
        _lastTapToggled = false;
        if (e.PointerDeviceType == PointerDeviceType.Touch)
        {
            var x = e.GetPosition(Surface).X / Math.Max(1, Surface.ActualWidth);
            if (x < 0.33) { Seek(-10); return; }
            if (x > 0.67) { Seek(10); return; }
        }
        SetWindowMode(_mode == PlayerWindowMode.FullScreen ? PlayerWindowMode.Normal : PlayerWindowMode.FullScreen);
    }

    // ---------- keyboard ----------

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Typing in a box keeps its keys; a slider keeps its arrows.
        var focused = FocusManager.GetFocusedElement(XamlRoot);
        if (focused is TextBox or ComboBox) return;
        if (focused is Slider && e.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down) return;
        var shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        var handled = true;
        switch (e.Key)
        {
            case VirtualKey.Space or VirtualKey.K or VirtualKey.GamepadA:
                if (focused is Button && e.Key == VirtualKey.Space && focused != this) { handled = false; break; }
                TogglePlay();
                break;
            case VirtualKey.Left or VirtualKey.J: Seek(-10); break;
            case VirtualKey.Right or VirtualKey.L: Seek(10); break;
            case VirtualKey.Up: SetVolume(0.05); break;
            case VirtualKey.Down: SetVolume(-0.05); break;
            case VirtualKey.M: ToggleMute(); break;
            case VirtualKey.F or VirtualKey.F11:
                SetWindowMode(_mode == PlayerWindowMode.FullScreen ? PlayerWindowMode.Normal : PlayerWindowMode.FullScreen);
                break;
            case VirtualKey.I:
                SetWindowMode(_mode == PlayerWindowMode.PictureInPicture ? PlayerWindowMode.Normal : PlayerWindowMode.PictureInPicture);
                break;
            case VirtualKey.Escape:
                if (SettingsPanel.Visibility == Visibility.Visible) CloseSettings();
                else if (_mode != PlayerWindowMode.Normal) SetWindowMode(PlayerWindowMode.Normal);
                else Navigation.GoBack();
                break;
            case VirtualKey.N: GoTo(NextEpisode()); break;
            case VirtualKey.P: GoTo(PreviousEpisode()); break;
            case VirtualKey.S when SkipButton.Visibility == Visibility.Visible: OnSkip(this, new RoutedEventArgs()); break;
            case VirtualKey.S when _embedActive: OnServerButton(this, new RoutedEventArgs()); break;
            case VirtualKey.C: ToggleSubtitles(); break;
            case VirtualKey.Home: SeekTo(0); break;
            case VirtualKey.End: SeekTo(1); break;
            case (VirtualKey)190 when shift: SetSpeed(_settings.Speed + 0.25); ShowFeedback("", SpeedLabel(_settings.Speed)); break; // >
            case (VirtualKey)188 when shift: SetSpeed(_settings.Speed - 0.25); ShowFeedback("", SpeedLabel(_settings.Speed)); break; // <
            case >= VirtualKey.Number0 and <= VirtualKey.Number9: SeekTo((e.Key - VirtualKey.Number0) / 10.0); break;
            case >= VirtualKey.NumberPad0 and <= VirtualKey.NumberPad9: SeekTo((e.Key - VirtualKey.NumberPad0) / 10.0); break;
            default: handled = false; break;
        }
        if (handled) { e.Handled = true; ShowChrome(); }
    }

    /// <summary>Space was used for play/pause; don't let a focused button also click on key up.</summary>
    private void OnPreviewKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Space && FocusManager.GetFocusedElement(XamlRoot) is not (TextBox or ComboBox or Button)) e.Handled = true;
    }

    // ---------- window: full screen and picture in picture ----------

    private void OnFullScreen(object sender, RoutedEventArgs e)
        => SetWindowMode(_mode == PlayerWindowMode.FullScreen ? PlayerWindowMode.Normal : PlayerWindowMode.FullScreen);

    private void OnPictureInPicture(object sender, RoutedEventArgs e)
        => SetWindowMode(_mode == PlayerWindowMode.PictureInPicture ? PlayerWindowMode.Normal : PlayerWindowMode.PictureInPicture);

    private void SetWindowMode(PlayerWindowMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        App.MainWindow?.SetPlayerMode(mode);
        var full = mode == PlayerWindowMode.FullScreen;
        FullScreenIcon.Glyph = full ? "" : "";
        AutomationProperties.SetName(FullScreenButton, full ? "Exit full screen" : "Full screen");
        AutomationProperties.SetName(PipButton, mode == PlayerWindowMode.PictureInPicture ? "Exit picture in picture" : "Picture in picture");
        // The small window keeps only play, the seek bar, and the way back.
        var compact = mode == PlayerWindowMode.PictureInPicture ? Visibility.Collapsed : Visibility.Visible;
        foreach (var element in new UIElement[] { TopBar, VolumePill, TimePill, Back10Button, Forward10Button, CaptionsButton, SettingsButton })
            element.Visibility = compact;
        if (compact == Visibility.Collapsed) CloseSettings();
        if (_embedActive) ApplyEmbedFrame();
        ShowFeedback(mode switch { PlayerWindowMode.FullScreen => "", PlayerWindowMode.PictureInPicture => "", _ => "" },
            mode switch { PlayerWindowMode.FullScreen => "Full screen", PlayerWindowMode.PictureInPicture => "Picture in picture", _ => "Window" });
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e) => ApplyAspect();

    // ---------- settings panel ----------

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        if (SettingsPanel.Visibility == Visibility.Visible) { CloseSettings(); return; }
        BuildQualityList();
        BuildSubtitleList();
        BuildServerList();
        SettingsPanel.Visibility = Visibility.Visible;
        ShowChrome(keep: true);
    }

    private void CloseSettings()
    {
        if (SettingsPanel.Visibility != Visibility.Visible) return;
        SettingsPanel.Visibility = Visibility.Collapsed;
        Focus(FocusState.Programmatic);
        ShowChrome();
    }

    private void OnTab(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tab }) SelectTab(tab);
    }

    private void SelectTab(string tab)
    {
        _tab = tab;
        QualityList.Visibility = tab == "quality" ? Visibility.Visible : Visibility.Collapsed;
        SubtitleList.Visibility = tab == "subtitles" ? Visibility.Visible : Visibility.Collapsed;
        SettingsList.Visibility = tab == "settings" ? Visibility.Visible : Visibility.Collapsed;
        ServerList.Visibility = tab == "servers" ? Visibility.Visible : Visibility.Collapsed;
        foreach (var button in new[] { QualityTab, SubtitlesTab, SettingsTab, ServersTab })
        {
            var on = (string)button.Tag == tab;
            button.Background = new SolidColorBrush(on ? Microsoft.UI.ColorHelper.FromArgb(0x26, 255, 255, 255) : Microsoft.UI.Colors.Transparent);
            button.Foreground = new SolidColorBrush(on ? Microsoft.UI.Colors.White : Microsoft.UI.ColorHelper.FromArgb(0xB3, 255, 255, 255));
            AutomationProperties.SetName(button, on ? $"{button.Content} (selected)" : (string)button.Content);
        }
    }

    private void ShowSettings()
    {
        _suppressSettings = true;
        AutoplaySwitch.IsOn = _settings.AutoplayNext;
        ResumeSwitch.IsOn = _settings.SmartResume;
        AutoSkipSwitch.IsOn = _settings.AutoSkip;
        SpeedSlider.Value = _settings.Speed;
        SpeedText.Text = SpeedLabel(_settings.Speed);
        _suppressSettings = false;
        BuildAspectChoices();
        ApplyAspect();
    }

    private void OnSettingToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressSettings) return;
        _settings.AutoplayNext = AutoplaySwitch.IsOn;
        _settings.SmartResume = ResumeSwitch.IsOn;
        _settings.AutoSkip = AutoSkipSwitch.IsOn;
        SaveSettingsSoon();
    }

    private void SaveSettingsSoon()
    {
        _settingsSaveTimer.Stop();
        _settingsSaveTimer.Start();
    }

    private void BuildAspectChoices()
    {
        AspectChoices.Children.Clear();
        foreach (var aspect in Aspects)
        {
            var on = _settings.Aspect == aspect;
            var label = aspect switch { "auto" => "Auto", "fill" => "Fill", _ => aspect };
            var chip = new Button
            {
                Content = label,
                Padding = new Thickness(10, 4, 10, 4),
                CornerRadius = new CornerRadius(7),
                FontSize = 12,
                Background = new SolidColorBrush(on ? Microsoft.UI.ColorHelper.FromArgb(0x33, 255, 255, 255) : Microsoft.UI.ColorHelper.FromArgb(0x0F, 255, 255, 255)),
            };
            AutomationProperties.SetName(chip, on ? $"Aspect {label} (selected)" : $"Aspect {label}");
            chip.Click += (_, _) =>
            {
                _settings.Aspect = aspect;
                SaveSettingsSoon();
                BuildAspectChoices();
                ApplyAspect();
                ShowFeedback("", $"Aspect {label}");
            };
            AspectChoices.Children.Add(chip);
        }
    }

    /// <summary>Auto keeps the video's shape, Fill crops to the window, a ratio stretches to that shape.</summary>
    private void ApplyAspect()
    {
        double? ratio = _settings.Aspect switch { "16:9" => 16.0 / 9, "4:3" => 4.0 / 3, "21:9" => 21.0 / 9, _ => null };
        if (ratio is not { } r)
        {
            Player.Stretch = _settings.Aspect == "fill" ? Stretch.UniformToFill : Stretch.Uniform;
            Player.Width = Player.Height = double.NaN;
            return;
        }
        var w = Root.ActualWidth;
        var h = Root.ActualHeight;
        if (w <= 0 || h <= 0) return;
        Player.Stretch = Stretch.Fill;
        if (w / h > r) { Player.Height = h; Player.Width = h * r; }
        else { Player.Width = w; Player.Height = w / r; }
    }

    // Rows and headers in the panel lists.
    private static Button Row(string text, string? detail, bool selected, Action click)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock { Text = text, FontSize = 13, FontWeight = selected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (detail is not null) right.Children.Add(new TextBlock { Text = detail, FontSize = 11, Foreground = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0x80, 255, 255, 255)), VerticalAlignment = VerticalAlignment.Center });
        right.Children.Add(new FontIcon { Glyph = "", FontSize = 12, Opacity = selected ? 1 : 0 });
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        var button = new Button
        {
            Content = grid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(selected ? Microsoft.UI.ColorHelper.FromArgb(0x14, 255, 255, 255) : Microsoft.UI.Colors.Transparent),
        };
        AutomationProperties.SetName(button, selected ? $"{text} (selected)" : text);
        button.Click += (_, _) => click();
        return button;
    }

    private TextBlock Header(string text) => new() { Text = text, Style = (Style)Resources["PanelHeader"] };

    private TextBlock PanelMessage(string text) => new() { Text = text, Margin = new Thickness(12, 6, 12, 6), Style = (Style)Resources["PanelNote"] };

    // ---------- chrome, cursor, feedback ----------

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e) => ShowChrome();

    private void OnControlsEntered(object sender, PointerRoutedEventArgs e) { _overControls = true; ShowChrome(); }

    private void OnControlsExited(object sender, PointerRoutedEventArgs e) { _overControls = false; ShowChrome(); }

    private void ShowChrome(bool keep = false)
    {
        SetCursorHidden(false);
        foreach (var element in new UIElement[] { TopBar, BottomBar, BottomShade })
        {
            element.Opacity = 1;
            element.IsHitTestVisible = element != BottomShade;
        }
        UpdateCenterPlay();
        _hideTimer.Stop();
        if (!keep && _player?.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) _hideTimer.Start();
    }

    private void HideChrome()
    {
        if (_player?.PlaybackSession.PlaybackState != MediaPlaybackState.Playing || UpNext.Visibility == Visibility.Visible) return;
        // Stay while the pointer is on the controls, a panel or menu is open, or the bar is dragged.
        if (_overControls || _seekDragging || SettingsPanel.Visibility == Visibility.Visible
            || VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot).Count > 0) { _hideTimer.Start(); return; }
        foreach (var element in new UIElement[] { TopBar, BottomBar, BottomShade })
        {
            element.Opacity = 0;
            element.IsHitTestVisible = false;
        }
        CenterPlay.Visibility = Visibility.Collapsed;
        SeekPreview.Visibility = Visibility.Collapsed;
        VolumeSlider.Width = 0;
        VolumeSlider.Opacity = 0;
        SetCursorHidden(true);
    }

    [DllImport("user32.dll")]
    private static extern int ShowCursor(bool show);

    private void SetCursorHidden(bool hidden)
    {
        if (_cursorHidden == hidden) return;
        _cursorHidden = hidden;
        ShowCursor(!hidden);
    }

    private void ShowFeedback(string glyph, string text)
    {
        if (_holding) return;
        FeedbackIcon.Glyph = glyph;
        FeedbackText.Text = text;
        Feedback.Opacity = 1;
        _feedbackTimer.Stop();
        _feedbackTimer.Start();
    }

    private void OnCaptions(object sender, RoutedEventArgs e) => ToggleSubtitles();

    // ---------- status ----------

    private void ShowStatus(string text, bool busy, bool retry = false)
    {
        StatusPanel.Visibility = Visibility.Visible;
        StatusText.Text = text;
        Spinner.IsActive = busy;
        Spinner.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        RetryButton.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
        Buffering.Visibility = Visibility.Collapsed;
        CenterPlay.Visibility = Visibility.Collapsed;
    }

    private void HideStatus() => StatusPanel.Visibility = Visibility.Collapsed;

    private void ShowNote(string text, InfoBarSeverity severity)
    {
        Note.Message = text;
        Note.Severity = severity;
        Note.IsOpen = true;
        _noteTimer.Stop();
        _noteTimer.Start();
    }

    private async void OnRetry(object sender, RoutedEventArgs e)
    {
        _failedSources.Clear();
        if (_match is null) await StartAsync(); else await PlayAsync();
    }

    private void OnBack(object sender, RoutedEventArgs e) => Navigation.GoBack();

    private static string Clock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }
}
