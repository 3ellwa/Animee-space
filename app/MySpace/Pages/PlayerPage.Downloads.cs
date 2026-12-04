using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MySpace.Core.Downloads;
using MySpace.Core.Sites;
using MySpace.Services;

namespace MySpace.Pages;

/// <summary>The player's download button: this episode's download, and the next few.</summary>
public sealed partial class PlayerPage
{
    private const int DownloadAhead = 5;

    private DownloadRecord? EpisodeDownload(int episode)
        => _request is null || _request.Site != Site.Animee ? null : _downloads.Find(Site.Animee, _request.Id, DownloadKind.Episode, episode);

    private void UpdateDownloadButton()
    {
        if (_request is null || _request.Site != Site.Animee) return;
        var record = EpisodeDownload(_episode);
        (string glyph, string? text, string tip) = record?.State switch
        {
            null => ("", null, "Download to watch offline"),
            DownloadState.Done => ("", null, "Downloaded: plays from this PC"),
            DownloadState.Downloading => ("", $"{record.Fraction:P0}", "Downloading"),
            DownloadState.Queued => ("", "Waiting", "Waiting for other downloads"),
            DownloadState.Paused => ("", "Paused", "Download paused"),
            _ => ("", "Failed", record.Error ?? "The download failed"),
        };
        DownloadIcon.Glyph = glyph;
        DownloadText.Text = text ?? "";
        DownloadText.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(DownloadButton, tip);
    }

    private void OnDownloadChanged(DownloadRecord record)
    {
        if (_request is null || record.TitleId != _request.Id || record.Number != _episode) return;
        _ui.TryEnqueue(UpdateDownloadButton);
    }

    private void OnDownloadListChanged() => _ui.TryEnqueue(UpdateDownloadButton);

    private void OnDownloadMenuOpening(object? sender, object e)
    {
        DownloadMenu.Items.Clear();
        var record = EpisodeDownload(_episode);
        switch (record?.State)
        {
            case null:
                Add($"Download episode {_episode}", DownloadEpisodes(1));
                var ahead = UpcomingEpisodes().Take(DownloadAhead).ToList();
                if (ahead.Count > 0)
                    Add(ahead.Count == 1 ? $"Download episodes {_episode} and {ahead[0]}" : $"Download episodes {_episode} to {ahead[^1]}", DownloadEpisodes(1 + ahead.Count));
                break;
            case DownloadState.Done:
                Add("Delete this download", async () => await DeleteDownloadAsync(record));
                break;
            case DownloadState.Downloading or DownloadState.Queued:
                Add("Pause", () => _downloads.Pause(record));
                Add("Cancel and delete", async () => await DeleteDownloadAsync(record));
                break;
            default:
                Add(record.State == DownloadState.Failed ? "Try again" : "Resume", () => _downloads.Resume(record));
                Add("Delete", async () => await DeleteDownloadAsync(record));
                break;
        }
        DownloadMenu.Items.Add(new MenuFlyoutSeparator());
        Add("All downloads", () => Navigation.GoSection(typeof(DownloadsPage)));

        void Add(string text, Action click)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) => click();
            DownloadMenu.Items.Add(item);
        }
    }

    /// <summary>Episodes after this one that aren't downloaded or downloading yet.</summary>
    private IEnumerable<int> UpcomingEpisodes()
    {
        var known = _episodes.Count > 0 ? _episodes : Enumerable.Range(_episode + 1, Math.Max(0, (_title?.Episodes ?? _episode) - _episode)).ToList();
        return known.Where(n => n > _episode && EpisodeDownload(n) is null);
    }

    private Action DownloadEpisodes(int count) => () =>
    {
        if (_title is null || _match is null) return;
        // The quality picked in the player, at most 1080p; 720p when it's on Auto.
        var maxHeight = _settings.Quality is { } q ? Math.Min(q, 1080) : 720;
        var episodes = new[] { _episode }.Concat(UpcomingEpisodes()).Take(count).ToList();
        // From the server playing now when it can be downloaded from (Noor: Arabic subtitles), else Sora.
        var from = _source is { } playing && AppServices.DownloadSources.Contains(playing.Id) ? playing.Id : AppServices.DownloadEpisodeSource;
        foreach (var n in episodes)
            _downloads.AddEpisode(_title, _match, n, $"Episode {n}", maxHeight, from);
        UpdateDownloadButton();
        ShowNote(episodes.Count == 1
            ? $"Downloading episode {_episode} ({maxHeight}p). It keeps going while you browse; see All downloads."
            : $"Downloading {episodes.Count} episodes ({maxHeight}p), one after another.", InfoBarSeverity.Informational);
    };

    private async Task DeleteDownloadAsync(DownloadRecord record)
    {
        // The episode playing from that copy keeps its files until it's closed; don't pull them away.
        if (_source is DownloadedSource && record.Number == _episode && record.IsDone)
        {
            ShowNote("Close this episode or play it from another server first, then delete the download.", InfoBarSeverity.Warning);
            return;
        }
        await _downloads.DeleteAsync(record);
        UpdateDownloadButton();
    }
}
