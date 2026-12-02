using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MySpace.Core.Playback;

/// <summary>What a source needs to find a title on its own site.</summary>
public sealed record AnimeTitle(string Id, IReadOnlyList<string> Names, int? Year, string? Format, int? Episodes, bool IsFinished);

/// <summary>A source's search result, reduced to what matching looks at.</summary>
public sealed record Candidate<T>(T Item, IReadOnlyList<string> Names, int? Year);

/// <summary>
/// Picks the search result that is clearly the same title, or none. A port of the website's
/// matcher (functions/_lib/providers/matching.js): normalised titles, edit distance and shared
/// words, years more than two apart never match, and a near tie is refused rather than guessed.
/// </summary>
public static partial class TitleMatcher
{
    public const double MinScore = 0.78;
    public const double MinLead = 0.025;

    public static T? Choose<T>(AnimeTitle title, IEnumerable<Candidate<T>> candidates) where T : class
    {
        var known = title.Names.Select(n => n?.Trim()).Where(n => !string.IsNullOrEmpty(n)).Cast<string>().ToList();
        if (known.Count == 0) return null;
        var scored = candidates
            .Select(c =>
            {
                var score = c.Names.Max(name => known.Max(k => Score(k, name)));
                if (title.Year is { } y && c.Year is { } cy && Math.Abs(y - cy) > 2) score = 0;
                return (c.Item, Score: score);
            })
            .OrderByDescending(x => x.Score)
            .ToList();
        if (scored.Count == 0 || scored[0].Score < MinScore) return null;
        if (scored.Count > 1 && scored[0].Score - scored[1].Score < MinLead && !ReferenceEquals(scored[0].Item, scored[1].Item)) return null;
        return scored[0].Item;
    }

    public static string Normalize(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var decomposed = value.Normalize(NormalizationForm.FormKD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(ch);
        var lower = sb.ToString().ToLowerInvariant().Replace("&", " and ");
        return Spaces().Replace(NonWord().Replace(lower, " "), " ").Trim();
    }

    public static double Score(string left, string right)
    {
        var a = Normalize(left);
        var b = Normalize(right);
        if (a.Length == 0 || b.Length == 0) return 0;
        if (a == b) return 1;
        var edit = 1 - (double)EditDistance(a, b) / Math.Max(a.Length, b.Length);
        var aa = a.Split(' ').ToHashSet();
        var bb = b.Split(' ').ToHashSet();
        var shared = aa.Count(bb.Contains);
        var token = (double)shared / Math.Max(aa.Count, bb.Count);
        return Math.Max(edit, token * 0.94);
    }

    private static int EditDistance(string a, string b)
    {
        var row = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) row[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            var prev = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var temp = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), prev + (a[i - 1] == b[j - 1] ? 0 : 1));
                prev = temp;
            }
        }
        return row[b.Length];
    }

    [GeneratedRegex("[^a-z0-9]+")] private static partial Regex NonWord();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}
