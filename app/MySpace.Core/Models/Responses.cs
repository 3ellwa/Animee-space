using System.Text.Json.Serialization;

namespace MySpace.Core.Models;

public sealed class PageInfo
{
    [JsonPropertyName("currentPage")] public int CurrentPage { get; set; }
    [JsonPropertyName("lastPage")] public int LastPage { get; set; }
    [JsonPropertyName("hasNextPage")] public bool HasNextPage { get; set; }
    [JsonPropertyName("total")] public int? Total { get; set; }
}

/// <summary>/api/list/:name, /api/search, /api/schedule, /api/home ("recent").</summary>
public sealed class TitleList
{
    [JsonPropertyName("results")] public List<Title> Results { get; set; } = [];
    [JsonPropertyName("recent")] public List<Title>? Recent { get; set; }
    [JsonPropertyName("pageInfo")] public PageInfo? PageInfo { get; set; }
    [JsonPropertyName("genres")] public List<string>? Genres { get; set; }
    /// <summary>Search fell back to close matches because nothing matched as typed.</summary>
    [JsonPropertyName("approximate")] public bool Approximate { get; set; }
    [JsonPropertyName("day")] public string? Day { get; set; }

    [JsonIgnore] public IEnumerable<Title> Items => Results.Count > 0 ? Results : Recent ?? [];
}

public sealed class GenreList
{
    [JsonPropertyName("genres")] public List<string> Genres { get; set; } = [];
}

/// <summary>An episode (anime / TV) or chapter (manga). Fields depend on the site.</summary>
public sealed class Episode
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("number")] public int Number { get; set; }
    [JsonPropertyName("title")] public string? Name { get; set; }
    [JsonPropertyName("label")] public string? Label { get; set; }
    [JsonPropertyName("season")] public int? Season { get; set; }
    [JsonPropertyName("episode")] public int? EpisodeInSeason { get; set; }
    [JsonPropertyName("airDate")] public string? AirDate { get; set; }
    [JsonPropertyName("isFiller")] public bool IsFiller { get; set; }
    [JsonPropertyName("isRecap")] public bool IsRecap { get; set; }
    // manga
    [JsonPropertyName("chapter")] public string? Chapter { get; set; }
    [JsonPropertyName("volume")] public string? Volume { get; set; }
    [JsonPropertyName("lang")] public string? Language { get; set; }
    [JsonPropertyName("pages")] public int? Pages { get; set; }
    [JsonPropertyName("groups")] public List<string> Groups { get; set; } = [];

    /// <summary>"S1 · E2" / "Ch. 5" from the API, else "Episode 3".</summary>
    [JsonIgnore] public string ShortLabel => Label ?? $"Episode {Number}";

    [JsonIgnore]
    public string Detail
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Name) && Name != ShortLabel && Name != $"Chapter {Chapter}") parts.Add(Name!);
            if (Groups.Count > 0) parts.Add(string.Join(", ", Groups));
            if (IsFiller) parts.Add("Filler");
            if (IsRecap) parts.Add("Recap");
            return string.Join(" · ", parts);
        }
    }
}

public sealed class EpisodeList
{
    [JsonPropertyName("animeId")] public string TitleId { get; set; } = "";
    [JsonPropertyName("total")] public int Total { get; set; }
    [JsonPropertyName("episodes")] public List<Episode> Episodes { get; set; } = [];
    [JsonPropertyName("langs")] public List<string>? Languages { get; set; }
}

public sealed class SeasonEntry
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("title")] public string? Name { get; set; }
    [JsonPropertyName("format")] public string? Format { get; set; }
    [JsonPropertyName("year")] public int? Year { get; set; }
    [JsonPropertyName("cover")] public string? Cover { get; set; }
    [JsonPropertyName("episodes"), JsonConverter(typeof(LenientIntConverter))] public int? Episodes { get; set; }
    [JsonPropertyName("relation")] public string? Relation { get; set; }
    // cinemee: a TV season within the same title
    [JsonPropertyName("season")] public int? SeasonNumber { get; set; }
    [JsonPropertyName("startEp")] public int? StartEpisode { get; set; }
}

public sealed class SeasonList
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("seasons")] public List<SeasonEntry> Seasons { get; set; } = [];
}

public sealed class Person
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("role")] public string? Role { get; set; }
    [JsonPropertyName("image")] public string? Image { get; set; }
    [JsonPropertyName("va")] public Person? VoiceActor { get; set; }
}

public sealed class Extras
{
    [JsonPropertyName("characters")] public List<Person> Characters { get; set; } = [];
    [JsonPropertyName("recommendations")] public List<Title> Recommendations { get; set; } = [];
}

/// <summary>mangee: one chapter's page images (already on the Worker's /api/mdimg proxy).</summary>
public sealed class ChapterPages
{
    [JsonPropertyName("episode")] public Episode? Chapter { get; set; }
    [JsonPropertyName("quality")] public string? Quality { get; set; }
    [JsonPropertyName("pages")] public List<string> Pages { get; set; } = [];
}

public sealed class ApiError
{
    [JsonPropertyName("error")] public string? Error { get; set; }
}

/// <summary>api/anime/{id}/available?ep=N: whether that episode plays yet.</summary>
public sealed class Availability
{
    [JsonPropertyName("episode")] public int Episode { get; set; }
    [JsonPropertyName("sub")] public bool Sub { get; set; }
    [JsonPropertyName("dub")] public bool Dub { get; set; }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(Title))]
[JsonSerializable(typeof(TitleList))]
[JsonSerializable(typeof(GenreList))]
[JsonSerializable(typeof(EpisodeList))]
[JsonSerializable(typeof(SeasonList))]
[JsonSerializable(typeof(Extras))]
[JsonSerializable(typeof(ChapterPages))]
[JsonSerializable(typeof(ApiError))]
[JsonSerializable(typeof(Availability))]
public sealed partial class ApiJson : JsonSerializerContext;
