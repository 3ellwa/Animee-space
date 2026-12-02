namespace MySpace.Core.Api;

/// <summary>Filters /api/search understands on every site (unknown values are ignored by the server).</summary>
public sealed record SearchQuery
{
    public string? Text { get; init; }
    public int Page { get; init; } = 1;
    /// <summary>popular, score, newest, oldest, title.</summary>
    public string? Order { get; init; }
    public string? Genre { get; init; }
    /// <summary>One letter A–Z for the A–Z browser.</summary>
    public char? Letter { get; init; }
    /// <summary>Anime: tv, movie, ova, ona, special. cinemee: movie, tv.</summary>
    public string? Type { get; init; }
    /// <summary>Anime: airing, complete, upcoming.</summary>
    public string? Status { get; init; }

    public string ToQueryString()
    {
        var parts = new List<string>();
        void Add(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) parts.Add($"{name}={Uri.EscapeDataString(value.Trim())}");
        }
        Add("q", Text is { Length: > 100 } ? Text[..100] : Text);
        if (Page > 1) parts.Add($"page={Math.Min(Page, 500)}");
        Add("order", Order);
        Add("genres", Genre);
        if (Letter is { } letter && char.IsAsciiLetter(letter)) Add("letter", char.ToUpperInvariant(letter).ToString());
        Add("type", Type);
        Add("status", Status);
        return string.Join('&', parts);
    }
}
