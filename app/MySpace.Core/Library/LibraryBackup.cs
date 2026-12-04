using System.Text.Json;
using System.Text.Json.Nodes;
using MySpace.Core.Api;
using MySpace.Core.Sites;

namespace MySpace.Core.Library;

/// <summary>One title from a backup file.</summary>
public sealed record BackupEntry(
    string Id, int S, int Episode, int Time, int Duration, IReadOnlyList<int> Watched, long Updated,
    string? Name, string? Cover, string? Format, int? Total, int? Year);

/// <summary>
/// The websites' backup file ("Download my list" in Settings on animee, cinemee and mangee, also in
/// the old desktop app): { app, version, exported, library: [{ a, s, ep, t, d, w, u, m }], history }.
/// <c>app</c> says which service the list belongs to. The same file comes out of
/// <see cref="Write"/>, so a backup made in the app restores on the website too.
/// Watch history (the website's recently-watched strip) isn't kept by the app and is ignored.
/// </summary>
public sealed record LibraryBackup(Site Site, IReadOnlyList<BackupEntry> Entries)
{
    // The website's names for its files (public/js/site.js, BRAND.backup).
    private static readonly Dictionary<string, Site> Apps = new(StringComparer.Ordinal)
    {
        ["animee-space"] = Site.Animee,
        ["cinemee"] = Site.Cinemee,
        ["mangee"] = Site.Mangee,
    };

    private const int RatingShift = 7;
    private const int MaxWatched = 8000;

    public static string FileTag(Site site) => Apps.First(p => p.Value == site).Key;

    /// <summary>Reads a backup file. Throws <see cref="FormatException"/> with a message to show when it isn't one.</summary>
    public static LibraryBackup Parse(string json)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(json); }
        catch (JsonException) { throw new FormatException("That file isn't a my space backup (it isn't valid JSON)."); }
        if (root is not JsonObject obj || obj["app"]?.GetValueKind() != JsonValueKind.String
            || !Apps.TryGetValue((string)obj["app"]!, out var site) || obj["library"] is not JsonArray library)
            throw new FormatException("That file isn't a my space backup. Use \"Download my list\" in the website's Settings to make one.");

        var entries = new List<BackupEntry>();
        foreach (var node in library)
        {
            if (node is not JsonObject row) continue;
            var id = Text(row["a"]);
            if (id is null || id.Length is < 1 or > 12 || !id.All(char.IsAsciiDigit)) continue;
            var watched = row["w"] is JsonArray w
                ? w.Select(Int).Where(n => n is > 0 and <= MaxWatched).Select(n => n!.Value).Distinct().Order().ToArray()
                : [];
            var meta = row["m"] as JsonObject;
            entries.Add(new BackupEntry(
                id, CleanStatus(Int(row["s"]) ?? 0),
                Math.Max(0, Int(row["ep"]) ?? 0), Math.Max(0, Int(row["t"]) ?? 0), Math.Max(0, Int(row["d"]) ?? 0),
                watched, Math.Max(0, Long(row["u"]) ?? 0),
                Clip(Text(meta?["title"]), 300), ImageAddress.Clean(SiteInfo.Of(site).Host, Text(meta?["cover"])), Clip(Text(meta?["format"]), 40),
                Int(meta?["episodes"]) is > 0 and var total ? total : null, Int(meta?["year"]) is > 1900 and < 3000 and var year ? year : null));
        }
        return new LibraryBackup(site, entries);
    }

    /// <summary>The file for <paramref name="site"/>'s list, the same shape the website writes.</summary>
    public static string Write(Site site, IEnumerable<LibraryEntry> entries, DateTimeOffset now)
    {
        var library = new JsonArray();
        foreach (var e in entries)
        {
            var meta = e.Name is null ? null : new JsonObject
            {
                ["title"] = e.Name, ["cover"] = e.Cover, ["format"] = e.Format, ["episodes"] = e.TotalEpisodes, ["year"] = e.Year,
            };
            library.Add(new JsonObject
            {
                ["a"] = e.Id, ["s"] = e.S, ["ep"] = e.Episode, ["t"] = e.Time, ["d"] = e.Duration,
                ["w"] = new JsonArray(e.WatchedEpisodes.Select(n => (JsonNode)n).ToArray()), ["u"] = e.Updated, ["m"] = meta,
            });
        }
        var file = new JsonObject
        {
            ["app"] = FileTag(site), ["version"] = 1, ["exported"] = now.UtcDateTime.ToString("o"),
            ["library"] = library, ["history"] = new JsonArray(),
        };
        return file.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Keeps only the parts of a status the website knows (store.js cleanBackupStatus).</summary>
    internal static int CleanStatus(int value)
    {
        var status = (value & 7) <= 6 ? value & 7 : 0;
        var rating = (value >> RatingShift) & 15;
        const int flags = LibraryEntry.FavouriteBit | LibraryEntry.LangSetBit | LibraryEntry.LangDubBit | LibraryEntry.FollowBit;
        return status | (value & flags) | ((rating <= 10 ? rating : 0) << RatingShift);
    }

    private static string? Text(JsonNode? n) => n?.GetValueKind() switch
    {
        JsonValueKind.String => (string)n!,
        JsonValueKind.Number => n!.ToJsonString(),
        _ => null,
    };

    private static long? Long(JsonNode? n) => n?.GetValueKind() == JsonValueKind.Number && n.AsValue().TryGetValue<double>(out var d) && double.IsFinite(d)
        ? (long)Math.Clamp(Math.Floor(d), long.MinValue, long.MaxValue) : null;

    private static int? Int(JsonNode? n) => Long(n) is { } l ? (int)Math.Clamp(l, int.MinValue, int.MaxValue) : null;

    private static string? Clip(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Length <= max ? s : s[..max];
}
