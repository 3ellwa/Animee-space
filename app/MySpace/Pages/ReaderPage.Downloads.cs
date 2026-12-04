using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MySpace.Core.Downloads;
using MySpace.Core.Models;
using MySpace.Core.Sites;
using MySpace.Services;

namespace MySpace.Pages;

/// <summary>The reader's download button: this chapter's download, and the next few.</summary>
public sealed partial class ReaderPage
{
    private const int DownloadAhead = 5;

    private DownloadRecord? ChapterDownload(int number) => _downloads.Find(Site.Mangee, _request.Id, DownloadKind.Chapter, number);

    private void UpdateDownloadButton()
    {
        if (_current is null) return;
        var record = ChapterDownload(_current.Number);
        (string glyph, string? text, string tip) = record?.State switch
        {
            null => ("", null, "Download to read offline"),
            DownloadState.Done => ("", null, "Downloaded: reads from this PC"),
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
        if (record.TitleId != _request.Id || record.Kind != DownloadKind.Chapter || record.Number != _current?.Number) return;
        _ui.TryEnqueue(UpdateDownloadButton);
    }

    private void OnDownloadListChanged() => _ui.TryEnqueue(UpdateDownloadButton);

    private void OnDownloadMenuOpening(object? sender, object e)
    {
        DownloadMenu.Items.Clear();
        if (_current is null || _title is null) return;
        var chapter = _current;
        var record = ChapterDownload(chapter.Number);
        switch (record?.State)
        {
            case null:
                Add($"Download {chapter.ShortLabel}", () => Download([chapter]));
                var ahead = Upcoming().Take(DownloadAhead).ToList();
                if (ahead.Count > 0) Add($"Download this and the next {ahead.Count}", () => Download([chapter, .. ahead]));
                break;
            case DownloadState.Done:
                Add("Delete this download", async () => { await _downloads.DeleteAsync(record); UpdateDownloadButton(); });
                var more = Upcoming().Take(DownloadAhead).ToList();
                if (more.Count > 0) Add($"Download the next {more.Count}", () => Download(more));
                break;
            case DownloadState.Downloading or DownloadState.Queued:
                Add("Pause", () => _downloads.Pause(record));
                Add("Cancel and delete", async () => { await _downloads.DeleteAsync(record); UpdateDownloadButton(); });
                break;
            default:
                Add(record.State == DownloadState.Failed ? "Try again" : "Resume", () => _downloads.Resume(record));
                Add("Delete", async () => { await _downloads.DeleteAsync(record); UpdateDownloadButton(); });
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

    /// <summary>Chapters after this one that aren't downloaded or downloading yet.</summary>
    private IEnumerable<Episode> Upcoming()
    {
        var i = _current is null ? -1 : _chapters.IndexOf(_current);
        return i < 0 ? [] : _chapters.Skip(i + 1).Where(c => ChapterDownload(c.Number) is null);
    }

    private void Download(IReadOnlyList<Episode> chapters)
    {
        if (_title is null) return;
        foreach (var chapter in chapters)
            _downloads.AddChapter(_title, chapter, _fullQuality, Credit(chapter));
        UpdateDownloadButton();
        ShowStatusBriefly(chapters.Count == 1 ? $"Downloading {chapters[0].ShortLabel}." : $"Downloading {chapters.Count} chapters.");
    }
}
