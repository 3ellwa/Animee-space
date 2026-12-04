using System.Globalization;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MySpace.Core.Downloads;
using MySpace.Core.Playback;
using MySpace.Services;
using Windows.Media.Core;

namespace MySpace.Pages;

/// <summary>
/// Subtitles in the player: the server's own files, ones borrowed from Sora for Noor (which has
/// only Arabic), files loaded from this PC, and moving them all earlier or later.
/// Every file is handed to Windows as a TimedTextSource whose tracks get a private key as their
/// label ("myspace:3"); the menu shows them by the names kept here. Moving the timing adds new
/// shifted copies and hides the old ones, since Windows can't move a track it already has.
/// </summary>
public sealed partial class PlayerPage
{
    private const string KeyPrefix = "myspace:";
    private const int MaxSubtitleBytes = 5 * 1024 * 1024;

    /// <summary>A subtitle file as fetched or loaded: what Windows gets (shifted when the timing moves).</summary>
    private sealed class ExternalSubtitle(string name, string language, byte[] bytes)
    {
        public string Name { get; } = name;
        public string Language { get; } = language;
        public byte[] Bytes { get; } = bytes;
        private string? _vtt;
        private bool _converted;

        /// <summary>The file as WebVTT text, or null when it can't be read as subtitles (then it can't be moved).</summary>
        public string? Vtt
        {
            get
            {
                if (!_converted) { _vtt = SubtitleText.ToVtt(SubtitleText.Decode(Bytes)); _converted = true; }
                return _vtt;
            }
        }
    }

    private MediaSource? _media;
    private readonly List<ExternalSubtitle> _externals = [];
    private readonly Dictionary<string, (ExternalSubtitle Sub, double Offset)> _subtitleKeys = [];
    private int _nextSubtitleKey;
    /// <summary>Seconds every subtitle is moved by (positive: later). Per episode.</summary>
    private double _subtitleOffset;
    /// <summary>After the timing moves or a file is loaded: the name to show once its track is ready.</summary>
    private string? _subtitleToShow;
    private bool _subtitlesChosen;
    /// <summary>The server's own subtitles win the default (Noor: Arabic before the borrowed English).</summary>
    private bool _ownSubtitlesFirst;
    /// <summary>The language last picked by hand, kept for the next episodes while the app is open.</summary>
    private static string? s_chosenLanguage;
    private DispatcherTimer? _offsetTimer;

    /// <summary>Subtitle files are fetched by the app (each host wants its own headers) and handed to Windows.</summary>
    private async Task AddSubtitlesAsync(MediaSource media, PlaybackStream stream, CancellationToken ct)
    {
        _media = media;
        if (stream.Subtitles.Count == 0) return;
        var http = AppServices.Get<HttpClient>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var downloads = stream.Subtitles.Take(24).Select(async track =>
        {
            try
            {
                // Downloaded episodes and borrowed subtitles are files on this PC.
                if (track.Url.IsFile) return (track, await File.ReadAllBytesAsync(track.Url.LocalPath, timeout.Token));
                using var request = new HttpRequestMessage(HttpMethod.Get, track.Url);
                foreach (var (name, value) in track.Headers ?? stream.Headers) request.Headers.TryAddWithoutValidation(name, value);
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
            if (result is var (track, bytes)) AddSubtitle(new ExternalSubtitle(track.Label, track.Language, bytes));
    }

    /// <summary>Adds a subtitle file at the current timing.</summary>
    private void AddSubtitle(ExternalSubtitle subtitle)
    {
        if (_media is null) return;
        _externals.Add(subtitle);
        AddSource(subtitle, _subtitleOffset);
    }

    private void AddSource(ExternalSubtitle subtitle, double offset)
    {
        if (_media is null) return;
        // Unmoved, Windows gets exactly the bytes the server sent; moved, a shifted WebVTT copy.
        var bytes = offset == 0 ? subtitle.Bytes
            : subtitle.Vtt is { } vtt ? Encoding.UTF8.GetBytes(SubtitleText.Shift(vtt, offset))
            : subtitle.Bytes;
        var key = KeyPrefix + (_nextSubtitleKey++).ToString(CultureInfo.InvariantCulture);
        _subtitleKeys[key] = (subtitle, offset);
        var text = TimedTextSource.CreateFromStream(new MemoryStream(bytes, writable: false).AsRandomAccessStream(), subtitle.Language);
        var media = _media;
        text.Resolved += (_, e) =>
        {
            if (e.Error is not null) { Log.Warn($"subtitle {subtitle.Name}: {e.Error.ErrorCode}"); return; }
            foreach (var t in e.Tracks) t.Label = key;
            _ui.TryEnqueue(() => { if (_media == media) BuildSubtitleList(); });
        };
        media.ExternalTimedTextSources.Add(text);
    }

    private void ResetSubtitles()
    {
        _media = null;
        _externals.Clear();
        _subtitleKeys.Clear();
        _subtitleOffset = 0;
        _subtitleToShow = null;
        _offsetTimer?.Stop();
    }

    // ---------- which tracks show ----------

    /// <summary>The subtitle tracks the menu offers, in order: index in the item, name, language.</summary>
    private List<(int Index, string Name, string Language)> VisibleSubtitles()
    {
        var list = new List<(int, string, string)>();
        var tracks = _item?.TimedMetadataTracks;
        if (tracks is null) return list;
        for (var i = 0; i < tracks.Count; i++)
        {
            var track = tracks[i];
            // The stream's own data tracks (Noor sends one) aren't subtitles.
            if (track.TimedMetadataKind is not (TimedMetadataKind.Subtitle or TimedMetadataKind.Caption)) continue;
            if (_subtitleKeys.TryGetValue(track.Label ?? "", out var known))
            {
                if (known.Offset == _subtitleOffset) list.Add((i, known.Sub.Name, known.Sub.Language));
            }
            else if (!(track.Label ?? "").StartsWith(KeyPrefix, StringComparison.Ordinal) && !string.IsNullOrEmpty(track.Label ?? track.Language))
                list.Add((i, string.IsNullOrEmpty(track.Label) ? track.Language : track.Label, track.Language));
        }
        return list;
    }

    private int? PreferredSubtitle()
    {
        var visible = VisibleSubtitles();
        if (visible.Count == 0) return null;
        if (s_chosenLanguage is { } chosen && visible.FirstOrDefault(v => SameLanguage(v.Language, chosen)) is { Name: not null } again) return again.Index;
        if (_ownSubtitlesFirst) return visible[0].Index;
        if (visible.FirstOrDefault(v => IsEnglish(v.Language) || v.Name == "English") is { Name: not null } english) return english.Index;
        return visible[0].Index;
    }

    private int? ShownSubtitle()
    {
        var tracks = _item?.TimedMetadataTracks;
        if (tracks is null) return null;
        for (var i = 0; i < tracks.Count; i++)
            if (tracks.GetPresentationMode((uint)i) == Windows.Media.Playback.TimedMetadataTrackPresentationMode.PlatformPresented) return i;
        return null;
    }

    private void BuildSubtitleList()
    {
        SubtitleList.Children.Clear();
        var visible = VisibleSubtitles();
        var shown = ShownSubtitle();

        // A moved or loaded file is ready: show it in place of the one that was showing.
        if (_subtitleToShow is { } wanted && visible.FirstOrDefault(v => v.Name == wanted) is { Name: not null } ready)
        {
            _subtitleToShow = null;
            if (shown != ready.Index) { PickSubtitle(ready.Index); return; }
        }
        if (visible.Count > 0 && !_dub && shown is null && !_subtitlesChosen && _subtitleToShow is null)
        {
            if (PreferredSubtitle() is { } preferred) { PickSubtitle(preferred); return; }
        }

        if (visible.Count == 0)
        {
            SubtitleList.Children.Add(Row("Off", null, true, () => { }));
            SubtitleList.Children.Add(PanelMessage(_dub ? "No subtitles with the dub on this server." : "This server sent no subtitles for this episode."));
        }
        else
        {
            var shownVisible = visible.Any(v => v.Index == shown);
            SubtitleList.Children.Add(Row("Off", null, !shownVisible && _subtitleToShow is null, () => { _subtitlesChosen = true; _subtitleToShow = null; PickSubtitle(null); }));
            foreach (var (index, name, language) in visible)
                SubtitleList.Children.Add(Row(name, null, shown == index, () =>
                {
                    _subtitlesChosen = true;
                    _subtitleToShow = null;
                    s_chosenLanguage = language;
                    PickSubtitle(index);
                }));
            if (_externals.Count > 0) SubtitleList.Children.Add(TimingRow());
        }
        if (_media is not null && !_embedActive)
            SubtitleList.Children.Add(Row("Load subtitles from a file…", null, false, () => _ = LoadSubtitleFileAsync()));
        UpdateCaptionsButton();
    }

    private void PickSubtitle(int? index)
    {
        if (_item is null) return;
        var tracks = _item.TimedMetadataTracks;
        for (var i = 0; i < tracks.Count; i++)
            tracks.SetPresentationMode((uint)i, i == index
                ? Windows.Media.Playback.TimedMetadataTrackPresentationMode.PlatformPresented
                : Windows.Media.Playback.TimedMetadataTrackPresentationMode.Disabled);
        BuildSubtitleList();
    }

    private static bool SameLanguage(string? a, string? b) => a is not null && b is not null && ShortLanguage(a) == ShortLanguage(b);

    private static string ShortLanguage(string language)
    {
        var l = language.Trim().ToLowerInvariant();
        var dash = l.IndexOfAny(['-', '_']);
        if (dash > 0) l = l[..dash];
        return l switch
        {
            "eng" => "en", "ara" => "ar", "jpn" => "ja", "jp" => "ja", "por" => "pt", "spa" => "es", "fre" or "fra" => "fr",
            "ger" or "deu" => "de", "ita" => "it", "rus" => "ru", "tur" => "tr", "pol" => "pl", "chi" or "zho" => "zh",
            "kor" => "ko", "ind" => "id", "may" or "msa" => "ms", "tha" => "th", "vie" => "vi",
            _ => l,
        };
    }

    // ---------- timing ----------

    private UIElement TimingRow()
    {
        var grid = new Grid { Margin = new Thickness(12, 8, 12, 4), ColumnSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new TextBlock
        {
            Text = $"Timing  {OffsetText(_subtitleOffset)}",
            FontSize = 13,
            Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(label, "Move the subtitles when they come too early or too late (keys G and H)");
        grid.Children.Add(label);
        AddButton(1, "Earlier", "−", () => MoveSubtitles(-0.25));
        AddButton(2, "Later", "+", () => MoveSubtitles(0.25));
        AddButton(3, "Reset timing", "↺", () => MoveSubtitles(-_subtitleOffset));
        return grid;

        void AddButton(int column, string name, string glyph, Action click)
        {
            var button = new Button { Content = glyph, MinWidth = 36, Padding = new Thickness(8, 4, 8, 4) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, name);
            button.Click += (_, _) => click();
            Grid.SetColumn(button, column);
            grid.Children.Add(button);
        }
    }

    private static string OffsetText(double offset) => offset == 0 ? "on time"
        : string.Create(CultureInfo.InvariantCulture, $"{(offset > 0 ? "+" : "−")}{Math.Abs(offset):0.00} s");

    /// <summary>Moves every subtitle by <paramref name="delta"/> seconds; the new copies are made once the clicks stop.</summary>
    private void MoveSubtitles(double delta)
    {
        if (_externals.Count == 0 || delta == 0) return;
        _subtitleOffset = Math.Clamp(Math.Round(_subtitleOffset + delta, 2), -600, 600);
        ShowFeedback("", _subtitleOffset == 0 ? "Subtitles on time" : $"Subtitles {OffsetText(_subtitleOffset)}");
        if (_offsetTimer is null)
        {
            _offsetTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _offsetTimer.Tick += (_, _) => { _offsetTimer.Stop(); ApplySubtitleOffset(); };
        }
        _offsetTimer.Stop();
        _offsetTimer.Start();
        BuildSubtitleList();
    }

    private void ApplySubtitleOffset()
    {
        if (_media is null) return;
        // Keep showing the same file once its moved copy is ready.
        var shown = ShownSubtitle();
        var tracks = _item?.TimedMetadataTracks;
        if (shown is { } index && tracks is not null && _subtitleKeys.TryGetValue(tracks[index].Label ?? "", out var showing))
            _subtitleToShow = showing.Sub.Name;
        foreach (var subtitle in _externals)
            if (!_subtitleKeys.Values.Any(k => k.Sub == subtitle && k.Offset == _subtitleOffset))
                AddSource(subtitle, _subtitleOffset);
        BuildSubtitleList();
    }

    // ---------- borrowed and loaded files ----------

    /// <summary>Noor has only Arabic: Sora's subtitles for the same episode are added when they arrive.</summary>
    private async Task BorrowSubtitlesAsync(IEpisodeSource playing, PlaybackStream stream, CancellationToken ct)
    {
        if (_match is null || _dub || playing.Id != AppServices.BorrowsSubtitles) return;
        if (_sources.FirstOrDefault(s => s.Id == AppServices.DownloadEpisodeSource) is not { } sora) return;
        var media = _media;
        var match = _match;
        var episode = _episode;
        try
        {
            var borrowed = await Task.Run(() => AppServices.Get<SubtitleBorrower>().BorrowAsync(sora, match, episode, stream, ct), ct);
            if (ct.IsCancellationRequested || _media != media || media is null) return;
            foreach (var track in borrowed)
            {
                var bytes = await File.ReadAllBytesAsync(track.Url.LocalPath, ct);
                if (_media != media) return;
                AddSubtitle(new ExternalSubtitle(track.Label, track.Language, bytes));
            }
            Log.Info($"player: {borrowed.Count} subtitle file(s) borrowed from {sora.Name} for ep {episode}");
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or HttpRequestException) { Log.Warn("player: borrowing subtitles failed", error); }
    }

    /// <summary>"Load subtitles from a file…": an SRT, WebVTT or ASS file from this PC.</summary>
    private async Task LoadSubtitleFileAsync()
    {
        if (_media is null) return;
        var media = _media;
        var picker = new Windows.Storage.Pickers.FileOpenPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Downloads };
        foreach (var type in new[] { ".srt", ".vtt", ".ass", ".ssa" }) picker.FileTypeFilter.Add(type);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        var file = await picker.PickSingleFileAsync();
        if (file is null || _media != media) return;
        byte[] bytes;
        try
        {
            if (new FileInfo(file.Path).Length > MaxSubtitleBytes) { ShowNote("That file is too big to be subtitles.", InfoBarSeverity.Warning); return; }
            bytes = await File.ReadAllBytesAsync(file.Path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Warn("player: couldn't read the subtitle file", error);
            ShowNote($"Couldn't read that file: {error.Message}", InfoBarSeverity.Warning);
            return;
        }
        // Read in its own encoding and handed over as WebVTT, so Arabic files saved as Windows-1256 work too.
        if (SubtitleText.ToVtt(SubtitleText.Decode(bytes)) is not { } vtt || SubtitleText.CueStarts(vtt).Count == 0)
        {
            ShowNote("my space can't read that file as subtitles (SRT, WebVTT or ASS).", InfoBarSeverity.Warning);
            return;
        }
        var name = Path.GetFileNameWithoutExtension(file.Name);
        if (name.Length > 40) name = name[..40] + "…";
        name += " (file)";
        while (_externals.Any(x => x.Name == name)) name += "'";
        _subtitlesChosen = true;
        _subtitleToShow = name;
        AddSubtitle(new ExternalSubtitle(name, "und", Encoding.UTF8.GetBytes(vtt)));
        BuildSubtitleList();
        Log.Info("player: subtitles loaded from a file");
    }
}
