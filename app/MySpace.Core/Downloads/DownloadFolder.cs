using System.Text.Json;
using System.Text.RegularExpressions;
using MySpace.Core.Sites;

namespace MySpace.Core.Downloads;

/// <summary>
/// Where downloads live: {root}\{site}\{title id}\ep-{n} or ch-{n}, each with a download.json and its
/// files. Every path is built from checked numbers and the site's name, never from server text.
/// </summary>
public sealed partial class DownloadFolder(string root)
{
    public const string RecordFile = "download.json";

    public string Root { get; } = Path.GetFullPath(root);

    public static bool IsValidId(string id) => IdPattern().IsMatch(id);

    public string FolderFor(Site site, string titleId, DownloadKind kind, int number)
    {
        if (!IsValidId(titleId)) throw new ArgumentException("Not a title id.", nameof(titleId));
        if (number is < 0 or > 99999) throw new ArgumentOutOfRangeException(nameof(number));
        return Path.Combine(Root, SiteInfo.Of(site).Name, titleId, $"{(kind == DownloadKind.Episode ? "ep" : "ch")}-{number}");
    }

    /// <summary>Every download with a readable record, newest first.</summary>
    public List<DownloadRecord> All()
    {
        var found = new List<DownloadRecord>();
        if (!Directory.Exists(Root)) return found;
        // {site}\{title}\{ep-n}: three levels of folders, never the thousands of pieces inside.
        var options = new EnumerationOptions { IgnoreInaccessible = true };
        foreach (var site in SiteInfo.All.Select(s => Path.Combine(Root, s.Name)).Where(Directory.Exists))
            foreach (var title in Directory.EnumerateDirectories(site, "*", options))
                foreach (var item in Directory.EnumerateDirectories(title, "*", options))
                    if (Read(item) is { } record) found.Add(record);
        return [.. found.OrderByDescending(r => r.Added)];
    }

    public DownloadRecord? Find(Site site, string titleId, DownloadKind kind, int number)
        => IsValidId(titleId) && number is >= 0 and <= 99999 ? Read(FolderFor(site, titleId, kind, number)) : null;

    /// <summary>A finished download, or null.</summary>
    public DownloadRecord? FindDone(Site site, string titleId, DownloadKind kind, int number)
        => Find(site, titleId, kind, number) is { IsDone: true } record ? record : null;

    public DownloadRecord? Read(string folder)
    {
        var file = Path.Combine(folder, RecordFile);
        if (!File.Exists(file)) return null;
        try
        {
            var record = JsonSerializer.Deserialize(File.ReadAllText(file), DownloadJson.Default.DownloadRecord);
            if (record is null || !IsValidId(record.TitleId) || SiteInfo.TryParse(record.Site) is null) return null;
            record.Folder = Path.GetFullPath(folder);
            return record;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Writes the record (to a temporary file first, so a crash never leaves half a record).</summary>
    public void Save(DownloadRecord record)
    {
        Directory.CreateDirectory(record.Folder);
        var file = Path.Combine(record.Folder, RecordFile);
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(record, DownloadJson.Default.DownloadRecord));
        File.Move(temp, file, overwrite: true);
    }

    /// <summary>Removes a download's folder, and its title's folder once that is empty.</summary>
    public void Delete(DownloadRecord record)
    {
        var folder = Path.GetFullPath(record.Folder);
        if (!IsInside(folder)) throw new InvalidOperationException("Not a download folder.");
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        var parent = Path.GetDirectoryName(folder);
        if (parent is not null && IsInside(parent) && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
            Directory.Delete(parent);
    }

    /// <summary>A file inside a download, from a relative name the app wrote; null if it would leave the folder.</summary>
    public string? FileIn(DownloadRecord record, string relative)
    {
        var full = Path.GetFullPath(Path.Combine(record.Folder, relative));
        return full.StartsWith(Path.GetFullPath(record.Folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    /// <summary>True when the path is strictly inside the downloads folder.</summary>
    public bool IsInside(string path)
        => Path.GetFullPath(path).StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public long TotalBytes() => All().Sum(r => r.Bytes);

    [GeneratedRegex(@"^\d{1,12}$")] private static partial Regex IdPattern();
}
