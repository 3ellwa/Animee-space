using MySpace.Core.Playback;
using MySpace.Core.Sites;

namespace MySpace.Core.Downloads;

/// <summary>
/// Episodes downloaded to this PC, played like any other server. The stream's address is on a
/// made-up host (<see cref="Host"/>) that the app's player answers from the downloads folder,
/// so nothing goes to the network.
/// </summary>
public sealed partial class DownloadedSource(DownloadFolder folder, Site site) : IEpisodeSource
{
    /// <summary>".invalid" can never be a real host.</summary>
    public const string Host = "downloads.myspace.invalid";
    public const string SourceId = "downloaded";

    public string Id => SourceId;
    public string Name => "On this PC";
    public bool OffersDub => true;

    public bool Has(string titleId, int episode) => folder.FindDone(site, titleId, DownloadKind.Episode, episode) is not null;

    public bool HasDub(string titleId, int episode) => folder.FindDone(site, titleId, DownloadKind.Episode, episode) is { HasDub: true };

    public Task<PlaybackStream> GetStreamAsync(AnimeTitle title, int episode, bool dub, CancellationToken ct = default)
    {
        var record = folder.FindDone(site, title.Id, DownloadKind.Episode, episode)
            ?? throw new PlaybackException($"Episode {episode} isn't downloaded.");
        if (dub && !record.HasDub) throw new PlaybackException("The downloaded copy has no English dub.");
        var subtitles = record.Subtitles
            .Select(s => folder.FileIn(record, s.File) is { } file && File.Exists(file) ? new SubtitleTrack(s.Label, s.Language, new Uri(file)) : null)
            .OfType<SubtitleTrack>().ToList();
        return Task.FromResult(new PlaybackStream(Name, episode, AddressOf(record), new Dictionary<string, string>(), subtitles, record.Skips, record.HasDub));
    }

    /// <summary>The made-up address of a download's master playlist: https://{Host}/{folder relative to the root}/master.m3u8.</summary>
    public Uri AddressOf(DownloadRecord record)
    {
        var relative = Path.GetRelativePath(folder.Root, record.Folder).Replace('\\', '/');
        var path = string.Join('/', relative.Split('/').Select(Uri.EscapeDataString));
        return new Uri($"https://{Host}/{path}/{EpisodeDownloader.MasterFile}");
    }

    /// <summary>
    /// The file a made-up address points at, or null when it isn't one or would leave the downloads
    /// folder. Only playlists and pieces are served.
    /// </summary>
    public static string? FileFor(DownloadFolder folder, Uri uri)
    {
        if (!string.Equals(uri.Host, Host, StringComparison.OrdinalIgnoreCase)) return null;
        var relative = Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/');
        if (relative.Length == 0 || relative.Contains("..", StringComparison.Ordinal) || relative.Contains(':') || relative.Contains('\\')) return null;
        // {site}/{title id}/ep-{n}/file or {site}/{title id}/ep-{n}/{folder}/file, nothing else.
        var parts = relative.Split('/');
        if (parts.Length is < 4 or > 5 || SiteInfo.TryParse(parts[0]) is null || !DownloadFolder.IsValidId(parts[1])
            || !EpisodeFolder().IsMatch(parts[2]) || parts.Skip(3).Any(p => !PartName().IsMatch(p))) return null;
        var full = Path.GetFullPath(Path.Combine(folder.Root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!folder.IsInside(full)) return null;
        var ext = Path.GetExtension(full);
        return ext.Equals(".m3u8", StringComparison.OrdinalIgnoreCase) || ext.Equals(".ts", StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^ep-\d{1,5}$")] private static partial System.Text.RegularExpressions.Regex EpisodeFolder();
    [System.Text.RegularExpressions.GeneratedRegex(@"^[a-z0-9]{1,16}(\.[a-z0-9]{1,5})?$")] private static partial System.Text.RegularExpressions.Regex PartName();
}
