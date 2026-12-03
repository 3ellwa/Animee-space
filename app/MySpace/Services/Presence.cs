using MySpace.Core.Presence;
using MySpace.Core.Sites;

namespace MySpace.Services;

/// <summary>
/// The Discord status: "Watching my space · Frieren · Episode 5". Pages report what's on screen
/// every few seconds (as the website does); only real changes go to Discord (another title,
/// episode or page, play/pause, or a seek), at most one every 4 seconds, because Discord limits
/// how often a status may change.
/// </summary>
public sealed class Presence : IAsyncDisposable
{
    private static readonly TimeSpan MinGap = TimeSpan.FromSeconds(4);
    private static readonly double SeekSlack = 15; // seconds of drift that count as a seek

    private readonly DesktopSettings _settings;
    private readonly DiscordIpc _ipc;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly DateTimeOffset _browsingSince;
    private NowPlaying? _now;
    private Site _browsing = Site.Animee;
    private NowPlaying? _sent;
    private DateTimeOffset _sentAt;
    private bool _sentBrowsing;
    private Site _sentSite;
    private DateTimeOffset _lastSend = DateTimeOffset.MinValue;
    private ITimer? _later;

    public Presence(DesktopSettings settings, TimeProvider time)
    {
        _settings = settings;
        _time = time;
        _browsingSince = time.GetUtcNow();
        _ipc = new DiscordIpc(DiscordActivity.ClientId, Environment.ProcessId, message => Log.Info(message));
        settings.Changed += OnSettingsChanged;
        if (settings.Discord) _ipc.Start();
    }

    /// <summary>Something is playing or being read.</summary>
    public void Show(NowPlaying now)
    {
        lock (_gate) { _now = now; _browsing = now.Site; }
        Push();
    }

    /// <summary>Nothing plays: "Browsing animee".</summary>
    public void Browsing(Site site)
    {
        lock (_gate) { _now = null; _browsing = site; }
        Push();
    }

    /// <summary>Nothing shown at all (window hidden to the tray, or the setting turned off).</summary>
    public void Clear()
    {
        lock (_gate) { _now = null; _sent = null; _sentBrowsing = false; _later?.Dispose(); _later = null; }
        _ = _ipc.SetActivityAsync(null);
    }

    private void OnSettingsChanged()
    {
        if (_settings.Discord) { _ipc.Start(); lock (_gate) { _sent = null; _sentBrowsing = false; } Push(); }
        else Clear();
    }

    private void Push()
    {
        if (!_settings.Discord) return;
        lock (_gate)
        {
            var at = _time.GetUtcNow();
            if (!Differs(at)) return;
            var wait = _lastSend + MinGap - at;
            if (wait > TimeSpan.Zero)
            {
                // Send the latest state when the gap is over (one timer at a time).
                _later ??= _time.CreateTimer(_ => { lock (_gate) { _later?.Dispose(); _later = null; } Push(); }, null, wait, Timeout.InfiniteTimeSpan);
                return;
            }
            var activity = DiscordActivity.Build(_now, _browsing, _browsingSince, at);
            _sent = _now;
            _sentAt = at;
            _sentBrowsing = _now is null;
            _sentSite = _browsing;
            _lastSend = at;
            _ = _ipc.SetActivityAsync(activity);
        }
    }

    /// <summary>Whether Discord shows something other than what's on screen now.</summary>
    private bool Differs(DateTimeOffset at)
    {
        if (_now is null) return !_sentBrowsing || _sentSite != _browsing;
        if (_sent is not { } sent) return true;
        var now = _now;
        if (sent.Site != now.Site || sent.Title != now.Title || sent.Episode != now.Episode || sent.Paused != now.Paused
            || sent.EpisodeTitle != now.EpisodeTitle || sent.Cover != now.Cover)
            return true;
        if (now.Reading) return sent.Time != now.Time || sent.Duration != now.Duration;
        if ((sent.Duration is null) != (now.Duration is null) || (sent.Time is null) != (now.Time is null)) return true;
        // While playing, the shown clock runs on by itself: only a jump (a seek) needs a new one.
        // Paused or unknown: no clock is shown, so the time doesn't matter.
        if (now.Paused == false && now.Time is { } t && sent.Time is { } st)
            return Math.Abs(t - (st + (at - _sentAt).TotalSeconds)) > SeekSlack;
        return false;
    }

    public async ValueTask DisposeAsync()
    {
        _settings.Changed -= OnSettingsChanged;
        lock (_gate) { _later?.Dispose(); _later = null; }
        await _ipc.DisposeAsync();
    }
}
