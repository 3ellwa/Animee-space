using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using MySpace.Core.Playback;
using MySpace.Services;

namespace MySpace.Pages;

/// <summary>
/// Servers that only offer their own web player (no stream the native player can use) play in a
/// locked-down web view: a small page from the app holds the server's player in a frame,
/// sandboxed where the website sandboxes it, and passes on only that frame's messages (ready,
/// progress, ended), which feed the same progress, watched and up-next rules as native playback.
/// Pop-ups, new windows, downloads, permission prompts and any navigation of the page itself are
/// refused. The player's own controls are used; the app keeps the top bar and the server list.
/// </summary>
public sealed partial class PlayerPage
{
    // .invalid never resolves on the internet; WebView2 serves it from the app's own folder.
    private const string EmbedHost = "player.myspace.invalid";
    private static readonly TimeSpan EmbedReadyTimeout = TimeSpan.FromSeconds(25);

    private bool _embedReadyView;
    private bool _embedActive;
    private bool _embedEnded;
    private double _embedTime;
    private double _embedDuration;
    private bool? _embedPaused; // null until the web player says
    private TaskCompletionSource<bool>? _embedStarted;
    private bool _embedFullScreen;

    private bool IsOpen => _player is not null || _embedActive;

    /// <summary>Where the episode is now, whichever way it plays.</summary>
    private double CurrentTime() => _player?.PlaybackSession.Position.TotalSeconds ?? (_embedActive ? _embedTime : 0);

    private async Task EnsureEmbedViewAsync()
    {
        if (_embedReadyView) return;
        // Its own profile under LocalAppData, never beside the exe (Program Files is read-only).
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MySpace", "WebView2");
        var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, folder, new CoreWebView2EnvironmentOptions
        {
            // You chose the episode in the app, so it starts without a second click on the player.
            AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required",
        });
        await EmbedView.EnsureCoreWebView2Async(environment);
        var core = EmbedView.CoreWebView2;
        var settings = core.Settings;
        settings.AreDevToolsEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.AreDefaultScriptDialogsEnabled = false; // no alert/confirm boxes
        core.SetVirtualHostNameToFolderMapping(EmbedHost, Path.Combine(AppContext.BaseDirectory, "Assets", "Player"), CoreWebView2HostResourceAccessKind.Deny);

        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true; // nothing opens: no new window, no tab, no browser
            Log.Info($"player: blocked a pop-up from {Host(e.Uri)}");
        };
        core.NavigationStarting += (_, e) =>
        {
            // The page itself never leaves the app's holder page; frames navigate freely inside it.
            if (e.Uri == "about:blank" || IsHolderPage(e.Uri)) return;
            e.Cancel = true;
            Log.Info($"player: blocked a redirect to {Host(e.Uri)}");
        };
        core.DownloadStarting += (_, e) => { e.Cancel = true; Log.Info("player: blocked a download"); };
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.WebMessageReceived += OnEmbedMessage;
        core.ContainsFullScreenElementChanged += (_, _) => _ui.TryEnqueue(() =>
        {
            _embedFullScreen = core.ContainsFullScreenElement;
            SetWindowMode(_embedFullScreen ? PlayerWindowMode.FullScreen : PlayerWindowMode.Normal);
        });
        core.ProcessFailed += (_, e) =>
        {
            Log.Warn($"player: web player process failed: {e.ProcessFailedKind}");
            _ui.TryEnqueue(() => { if (_embedActive && _source is { } s) OnFailedWhilePlaying(s); });
        };
        _embedReadyView = true;
    }

    private async Task<bool> OpenEmbedAsync(IEpisodeSource source, PlaybackStream stream, CancellationToken ct)
    {
        var embed = stream.Embed!;
        try { await EnsureEmbedViewAsync(); }
        catch (Exception error)
        {
            // WebView2 runtime missing or broken: this server can't be used here.
            Log.Error("player: the web player couldn't start", error);
            return false;
        }
        if (ct.IsCancellationRequested) return true;

        var page = stream.Manifest;
        if (embed.StartParameter is { } start && _resumeAt > 5)
            page = new UriBuilder(page) { Query = $"{page.Query.TrimStart('?')}&{start}={(int)_resumeAt}" }.Uri;
        var holder = $"https://{EmbedHost}/embed.html?src={Uri.EscapeDataString(page.ToString())}"
            + $"&origin={Uri.EscapeDataString(embed.Origin.GetLeftPart(UriPartial.Authority))}&sandbox={(embed.Sandboxed ? 1 : 0)}&noref={(embed.NoReferrer ? 1 : 0)}";

        var started = _embedStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _embedActive = true;
        _embedEnded = false;
        _embedTime = _resumeAt;
        _embedDuration = 0;
        _embedPaused = null;
        _source = source;
        _stream = stream;
        ShowEmbedLayout(true);

        var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnLoaded(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs e) => loaded.TrySetResult(e.IsSuccess);
        EmbedView.CoreWebView2.NavigationCompleted += OnLoaded;
        EmbedView.CoreWebView2.Navigate(holder);
        try
        {
            // Players that say "ready" count only once they do (their page loads even for a missing
            // episode); the others once their page has loaded.
            var waitFor = embed.SaysReady ? started.Task : loaded.Task;
            var finished = await Task.WhenAny(waitFor, Task.Delay(EmbedReadyTimeout, ct));
            if (ct.IsCancellationRequested) return true;
            if (finished != waitFor || !waitFor.Result)
            {
                Log.Warn($"player: {source.Id} ep {_episode} {(_dub ? "dub" : "sub")}: the web player didn't start the episode");
                CloseEmbed();
                return false;
            }
        }
        catch (OperationCanceledException) { return true; }
        finally { EmbedView.CoreWebView2.NavigationCompleted -= OnLoaded; }

        if (_resumeAt > 5 && embed.StartParameter is not null) ShowNote($"Resumed at {Clock(_resumeAt)}.", Microsoft.UI.Xaml.Controls.InfoBarSeverity.Informational);
        _resumeAt = 0;
        HideStatus();
        BuildServerList();
        _saveTimer.Start();
        _presenceTimer.Start();
        Log.Info($"player: playing {source.Id} ep {_episode} {(_dub ? "dub" : "sub")} (web player)");
        return true;
    }

    private void OnEmbedMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        // Only the app's own holder page talks to the app; it only passes on its frame's messages.
        if (!_embedActive || !IsHolderPage(e.Source)) return;
        string text;
        try { text = e.TryGetWebMessageAsString(); }
        catch (ArgumentException) { return; }
        if (EmbedEvents.Parse(text) is not { } message) return;
        _ui.TryEnqueue(() => OnEmbedEvent(message));
    }

    private void OnEmbedEvent(EmbedEvent message)
    {
        if (!_embedActive) return;
        if (message.Duration is > 0 and var duration) _embedDuration = duration;
        if (message.Time is { } time) _embedTime = time;

        if (message.Kind == EmbedEventKind.Error)
        {
            // Before it starts: this server can't play it. After: its own player shows the problem.
            if (!_startedCounted) _embedStarted?.TrySetResult(false);
            return;
        }
        _embedStarted?.TrySetResult(true);
        if (!_startedCounted && (message.Kind is EmbedEventKind.Play or EmbedEventKind.Progress || message.Time > 0))
        {
            _startedCounted = true;
            _ = MarkStartedAsync();
        }
        var wasPaused = _embedPaused;
        if (message.Kind is EmbedEventKind.Play or EmbedEventKind.Progress) _embedPaused = false;
        else if (message.Kind is EmbedEventKind.Pause or EmbedEventKind.Ended) _embedPaused = true;
        if (_embedPaused != wasPaused || message.Kind == EmbedEventKind.Seeked) PublishNow();
        if (message.Kind is EmbedEventKind.Pause or EmbedEventKind.Seeked) _ = SaveProgressAsync();
        if (message.Kind == EmbedEventKind.Ended && !_embedEnded)
        {
            _embedEnded = true;
            if (_embedDuration > 0) _embedTime = _embedDuration;
            _ = OnEndedAsync();
        }
    }

    private void CloseEmbed()
    {
        if (!_embedActive) return;
        _embedActive = false;
        _embedStarted?.TrySetResult(false);
        _embedStarted = null;
        // Stops the video; the view itself is kept for the next episode.
        try { EmbedView.CoreWebView2?.Navigate("about:blank"); }
        catch (Exception error) { Log.Warn("player: clearing the web player failed", error); }
        if (_embedFullScreen) { _embedFullScreen = false; SetWindowMode(PlayerWindowMode.Normal); }
        ShowEmbedLayout(false);
    }

    /// <summary>The web player brings its own controls: the native ones step aside, the server list moves to the top bar.</summary>
    private void ShowEmbedLayout(bool embed)
    {
        var native = embed ? Visibility.Collapsed : Visibility.Visible;
        EmbedView.Visibility = embed ? Visibility.Visible : Visibility.Collapsed;
        Player.Visibility = native;
        Surface.Visibility = native;
        BottomBar.Visibility = native;
        BottomShade.Visibility = native;
        ServerPill.Visibility = embed ? Visibility.Visible : Visibility.Collapsed;
        ServerName.Text = embed ? _source?.Name ?? "" : "";
        foreach (var tab in new[] { QualityTab, SubtitlesTab, SettingsTab }) tab.Visibility = native;
        if (embed) SelectTab("servers");
        else if (_tab == "servers") SelectTab("quality");
        ApplyEmbedFrame();
        if (embed) ShowChrome(keep: true);
    }

    /// <summary>The top bar sits above the web player, except in full screen, where the player has the whole window.</summary>
    private void ApplyEmbedFrame()
    {
        var full = _embedActive && _mode == PlayerWindowMode.FullScreen;
        EmbedView.Margin = new Thickness(0, full || _mode == PlayerWindowMode.PictureInPicture ? 0 : 64, 0, 0);
        if (_embedActive) TopBar.Visibility = full || _mode == PlayerWindowMode.PictureInPicture ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnServerButton(object sender, RoutedEventArgs e)
    {
        if (SettingsPanel.Visibility == Visibility.Visible) { CloseSettings(); return; }
        BuildServerList();
        SelectTab("servers");
        SettingsPanel.Visibility = Visibility.Visible;
    }

    private static bool IsHolderPage(string? uri)
        => Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
            && string.Equals(u.Host, EmbedHost, StringComparison.OrdinalIgnoreCase) && u.AbsolutePath == "/embed.html";

    private static string Host(string? uri) => Uri.TryCreate(uri, UriKind.Absolute, out var u) ? u.Host : "(unknown)";
}
