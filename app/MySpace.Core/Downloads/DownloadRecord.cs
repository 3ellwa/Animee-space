using System.Text.Json.Serialization;
using MySpace.Core.Playback;

namespace MySpace.Core.Downloads;

public enum DownloadKind { Episode, Chapter }

public enum DownloadState { Queued, Downloading, Paused, Failed, Done }

/// <summary>A subtitle file saved next to an episode.</summary>
public sealed record SavedSubtitle(string Label, string Language, string File);

/// <summary>What a title is called, so a download can be found on a server again and shown offline.</summary>
public sealed record SavedTitle(string Id, List<string> Names, int? Year, string? Format, int? Episodes, bool IsFinished)
{
    public static SavedTitle From(AnimeTitle title) => new(title.Id, [.. title.Names], title.Year, title.Format, title.Episodes, title.IsFinished);
    public AnimeTitle ToAnimeTitle() => new(Id, Names, Year, Format, Episodes, IsFinished);
}

/// <summary>
/// One downloaded (or downloading) episode or chapter, kept as download.json in its folder. File
/// names in it are the app's own (pieces and pages are numbered), never a server's.
/// </summary>
public sealed class DownloadRecord
{
    public int Version { get; set; } = 1;
    public DownloadKind Kind { get; set; }
    public string Site { get; set; } = "";
    public string TitleId { get; set; } = "";
    public string TitleName { get; set; } = "";
    public string? Cover { get; set; }
    public string? Format { get; set; }
    public int? Year { get; set; }
    /// <summary>Episode or chapter number.</summary>
    public int Number { get; set; }
    /// <summary>"Episode 3", "Ch. 12".</summary>
    public string Label { get; set; } = "";

    public DownloadState State { get; set; }
    public string? Error { get; set; }
    public int Parts { get; set; }
    public int PartsDone { get; set; }
    public long Bytes { get; set; }
    public DateTimeOffset Added { get; set; }
    public DateTimeOffset? Finished { get; set; }

    // ---- episodes ----
    /// <summary>The server it came from (its id), so it can be resumed there.</summary>
    public string? SourceId { get; set; }
    public SavedTitle? Match { get; set; }
    /// <summary>Picture height chosen, e.g. 720.</summary>
    public int? Height { get; set; }
    /// <summary>Highest quality to take when (re)starting: the quality setting at the time.</summary>
    public int? MaxHeight { get; set; }
    public List<string> AudioLanguages { get; set; } = [];
    public bool HasDub { get; set; }
    public List<SavedSubtitle> Subtitles { get; set; } = [];
    public List<SkipRange> Skips { get; set; } = [];

    // ---- chapters ----
    public bool FullQuality { get; set; }
    /// <summary>Saved page files in reading order.</summary>
    public List<string> Pages { get; set; } = [];
    /// <summary>Scanlation credit shown in the reader.</summary>
    public string? Credit { get; set; }

    /// <summary>When the app first saw this episode or chapter marked watched (for removing watched downloads).</summary>
    public DateTimeOffset? WatchedSince { get; set; }

    [JsonIgnore] public string Folder { get; set; } = "";

    /// <summary>What can be heard: "Japanese and English audio", "Japanese audio only" and so on.</summary>
    [JsonIgnore]
    public string AudioSummary =>
        SourceId == "anime4up" ? "Japanese with Arabic subtitles"
        : HasDub ? "Japanese and English audio"
        : AudioLanguages.Count > 0 && AudioLanguages.All(EpisodeDownloader.IsEnglish) ? "English audio only"
        : AudioLanguages.Count > 0 && AudioLanguages.All(l => l == "und") ? "Original audio"
        : "Japanese audio only";
    [JsonIgnore] public bool IsDone => State == DownloadState.Done;
    [JsonIgnore] public double Fraction => Parts <= 0 ? 0 : Math.Clamp((double)PartsDone / Parts, 0, 1);

    public DownloadRecord Copy() => (DownloadRecord)MemberwiseClone();
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(DownloadRecord))]
internal sealed partial class DownloadJson : JsonSerializerContext;
