using MySpace.Core.Downloads;
using MySpace.Core.Library;
using MySpace.Core.Models;
using MySpace.Core.Playback;

namespace MySpace.Services;

/// <summary>What the player, the reader and the title page share about downloads.</summary>
public static class DownloadActions
{
    /// <summary>The title open in the player or reader ("animee/52991"); its downloads are never removed meanwhile.</summary>
    public static volatile string? Open;

    public static string Key(Core.Sites.Site site, string id) => $"{Core.Sites.SiteInfo.Of(site).Name}/{id}";

    /// <summary>How a title is looked up on the episode servers.</summary>
    public static AnimeTitle MatchFor(Title title) => new(title.Id,
        new[] { title.Name, title.NameRomaji, title.NameNative }.Where(n => !string.IsNullOrWhiteSpace(n)).Cast<string>().Distinct().ToList(),
        title.Year, title.Format, title.Episodes, string.Equals(title.Status, "FINISHED", StringComparison.OrdinalIgnoreCase));

    /// <summary>The line under a chapter in the reader: its name and who translated it.</summary>
    public static string ChapterCredit(Episode chapter)
    {
        var parts = new List<string> { chapter.ShortLabel };
        if (!string.IsNullOrWhiteSpace(chapter.Name) && chapter.Name != chapter.ShortLabel && chapter.Name != $"Chapter {chapter.Chapter}") parts.Add(chapter.Name!);
        if (chapter.Groups.Count > 0) parts.Add($"Scanlated by {string.Join(", ", chapter.Groups)}");
        parts.Add("via MangaDex");
        return string.Join(" · ", parts);
    }

    /// <summary>Chapters are downloaded at the quality the reader is set to.</summary>
    public static async Task<bool> FullQualityChaptersAsync()
        => await AppServices.Get<LibraryStore>().GetValueAsync("reader.quality") == "data";

    /// <summary>Icon, short text and tooltip for a download's state (null: not downloaded).</summary>
    public static (string Glyph, string? Text, string Tip) Look(DownloadRecord? record, bool reading) => record?.State switch
    {
        null => ("", null, reading ? "Download to read offline" : "Download to watch offline"),
        DownloadState.Done => ("", null, reading ? "Downloaded: reads from this PC" : "Downloaded: plays from this PC"),
        DownloadState.Downloading => ("", $"{record.Fraction:P0}", "Downloading"),
        DownloadState.Queued => ("", "Waiting", "Waiting for other downloads"),
        DownloadState.Paused => ("", "Paused", "Download paused"),
        _ => ("", "Failed", record.Error ?? "The download failed"),
    };

    /// <summary>"about 300 MB each" for episodes at the download quality.</summary>
    public static string EpisodeEstimate(Title? title, int count = 1)
    {
        var height = AppServices.Get<DesktopSettings>().DownloadQuality;
        var each = DownloadEstimate.EpisodeBytes(height, title?.Duration);
        return count <= 1 ? $"{height}p, about {DownloadEstimate.Describe(each)}"
            : $"{height}p, about {DownloadEstimate.Describe(each)} each ({DownloadEstimate.Describe(each * count)} in all)";
    }
}
