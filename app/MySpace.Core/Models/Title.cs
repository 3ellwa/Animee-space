using System.Text.Json.Serialization;
using MySpace.Core.Sites;

namespace MySpace.Core.Models;

/// <summary>
/// One title as every site's API returns it (anime, movie, series or manga share one shape).
/// Only fields the API actually sends are here; anything missing stays null and is not shown.
/// </summary>
public sealed class Title
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("mediaType")] public string? MediaType { get; set; }
    [JsonPropertyName("title")] public string? Name { get; set; }
    [JsonPropertyName("titleRomaji")] public string? NameRomaji { get; set; }
    [JsonPropertyName("titleNative")] public string? NameNative { get; set; }
    [JsonPropertyName("cover")] public string? Cover { get; set; }
    [JsonPropertyName("banner")] public string? Banner { get; set; }
    [JsonPropertyName("format")] public string? Format { get; set; }
    [JsonPropertyName("status")] public string? Status { get; set; }
    [JsonPropertyName("episodes"), JsonConverter(typeof(LenientIntConverter))] public int? Episodes { get; set; }
    [JsonPropertyName("availableEpisodes"), JsonConverter(typeof(LenientIntConverter))] public int? AvailableEpisodes { get; set; }
    [JsonPropertyName("seasonCount")] public int? SeasonCount { get; set; }
    [JsonPropertyName("duration")] public int? Duration { get; set; }
    [JsonPropertyName("score")] public double? Score { get; set; }
    [JsonPropertyName("season")] public string? Season { get; set; }
    [JsonPropertyName("year")] public int? Year { get; set; }
    [JsonPropertyName("genres")] public List<string> Genres { get; set; } = [];
    [JsonPropertyName("themes")] public List<string> Themes { get; set; } = [];
    [JsonPropertyName("description")] public string? Description { get; set; }
    [JsonPropertyName("studios")] public List<string> Studios { get; set; } = [];
    [JsonPropertyName("relations")] public List<Title> Relations { get; set; } = [];
    [JsonPropertyName("relation")] public string? Relation { get; set; }
    [JsonPropertyName("source")] public string? Source { get; set; }
    [JsonPropertyName("rating")] public string? AgeRating { get; set; }
    /// <summary>YouTube video id of the trailer, when the source has one.</summary>
    [JsonPropertyName("trailer")] public string? Trailer { get; set; }
    [JsonPropertyName("broadcast")] public Broadcast? Broadcast { get; set; }
    [JsonPropertyName("streamingLinks")] public List<StreamingLink> StreamingLinks { get; set; } = [];

    /// <summary>Which service this title came from (set by the client, not sent by the API).</summary>
    [JsonIgnore] public Site Site { get; set; }

    [JsonIgnore] public string DisplayName => Name ?? NameRomaji ?? NameNative ?? "Untitled";

    /// <summary>"TV · 2013 · 25 episodes": only parts the source supplied.</summary>
    [JsonIgnore]
    public string Subtitle
    {
        get
        {
            var parts = new List<string>();
            var format = Formats.Label(Format);
            if (format is not null) parts.Add(format);
            if (Year is > 0) parts.Add(Year.Value.ToString());
            var count = Episodes is > 0 ? Episodes : AvailableEpisodes is > 0 ? AvailableEpisodes : null;
            if (count is > 1 && Site == Site.Mangee) parts.Add($"{count} chapters");
            else if (count is > 1) parts.Add($"{count} episodes");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>Score out of 10 with one decimal, or null when the source has none.</summary>
    [JsonIgnore] public string? ScoreText => Score is > 0 ? (Score.Value / 10).ToString("0.0") : null;
}

public sealed class Broadcast
{
    [JsonPropertyName("day")] public string? Day { get; set; }
    [JsonPropertyName("time")] public string? Time { get; set; }
    [JsonPropertyName("timezone")] public string? TimeZone { get; set; }
}

public sealed class StreamingLink
{
    [JsonPropertyName("site")] public string? Site { get; set; }
    [JsonPropertyName("url")] public string? Url { get; set; }
}

public static class Formats
{
    public static string? Label(string? format) => format switch
    {
        null or "" => null,
        "TV" => "TV",
        "TV_SHORT" => "TV short",
        "TV_SPECIAL" => "TV special",
        "MOVIE" => "Movie",
        "OVA" => "OVA",
        "ONA" => "ONA",
        "SPECIAL" => "Special",
        "MUSIC" => "Music",
        "MANGA" => "Manga",
        "ONE_SHOT" => "One-shot",
        _ => System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(format.Replace('_', ' ').ToLowerInvariant()),
    };

    public static string? Status(string? status, Site site) => status switch
    {
        "RELEASING" => site == Site.Mangee ? "Ongoing" : "Airing",
        "FINISHED" => site == Site.Mangee ? "Completed" : "Finished",
        "NOT_YET_RELEASED" => "Upcoming",
        "CANCELLED" => "Cancelled",
        "HIATUS" => "On hiatus",
        null or "" => null,
        _ => status,
    };
}
