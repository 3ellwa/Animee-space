using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MySpace.Core.Playback;

/// <summary>How well one subtitle file's timing matches another's, and the shift that makes it match.</summary>
/// <param name="Offset">Seconds to add to the other file's times.</param>
/// <param name="Checked">False when there was nothing to compare with.</param>
/// <param name="Matches">True when most lines line up (after the shift).</param>
public sealed record SubtitleFit(double Offset, bool Checked, bool Matches);

/// <summary>
/// Subtitle files as text: reading them in whatever encoding they came in, turning SRT and ASS into
/// WebVTT, moving every line earlier or later, and lining one file up with another.
/// </summary>
public static partial class SubtitleText
{
    static SubtitleText() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>Text from bytes: a byte-order mark, else UTF-8 if it is valid, else the Windows code page for the text (Arabic files are often Windows-1256).</summary>
    public static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
        catch (DecoderFallbackException) { }
        // Not UTF-8: high bytes mostly in 0xC1–0xFE with few in 0x80–0xBF read as Arabic (1256),
        // otherwise the usual Western code page.
        var arabicish = bytes.Count(b => b >= 0xC1 && b <= 0xFE);
        var high = bytes.Count(b => b >= 0x80);
        var page = high > 0 && arabicish * 10 >= high * 7 ? 1256 : 1252;
        return Encoding.GetEncoding(page).GetString(bytes);
    }

    /// <summary>WebVTT text for a WebVTT, SRT or ASS/SSA file; null when it's none of them.</summary>
    public static string? ToVtt(string text)
    {
        text = text.TrimStart('﻿').Replace("\r\n", "\n").Replace('\r', '\n');
        var start = text.TrimStart();
        if (start.StartsWith("WEBVTT", StringComparison.Ordinal)) return text;
        if (start.StartsWith("[Script Info]", StringComparison.OrdinalIgnoreCase) || AssDialogue().IsMatch(text)) return AssToVtt(text);
        if (SrtTiming().IsMatch(text))
            return "WEBVTT\n\n" + SrtTiming().Replace(text, m => $"{m.Groups[1].Value}.{m.Groups[2].Value} --> {m.Groups[3].Value}.{m.Groups[4].Value}");
        return null;
    }

    private static string AssToVtt(string text)
    {
        var output = new StringBuilder("WEBVTT\n\n");
        // The [Events] Format line says where Start, End and Text are; the usual order otherwise.
        int startAt = 1, endAt = 2, textAt = 9;
        foreach (var line in text.Split('\n'))
        {
            if (line.StartsWith("Format:", StringComparison.OrdinalIgnoreCase) && line.Contains("Text", StringComparison.OrdinalIgnoreCase))
            {
                var names = line[7..].Split(',').Select(n => n.Trim()).ToList();
                startAt = names.FindIndex(n => n.Equals("Start", StringComparison.OrdinalIgnoreCase));
                endAt = names.FindIndex(n => n.Equals("End", StringComparison.OrdinalIgnoreCase));
                textAt = names.FindIndex(n => n.Equals("Text", StringComparison.OrdinalIgnoreCase));
                if (startAt < 0 || endAt < 0 || textAt < 0) (startAt, endAt, textAt) = (1, 2, 9);
                continue;
            }
            if (!line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase)) continue;
            var fields = line[9..].Split(',', textAt + 1);
            if (fields.Length <= textAt) continue;
            if (AssTime(fields[startAt]) is not { } from || AssTime(fields[endAt]) is not { } to || to <= from) continue;
            var words = AssTags().Replace(fields[textAt], "").Replace("\\N", "\n").Replace("\\n", "\n").Replace("\\h", " ").Trim();
            if (words.Length == 0) continue;
            output.Append(Stamp(from, true)).Append(" --> ").Append(Stamp(to, true)).Append('\n').Append(words.Replace("-->", "->")).Append("\n\n");
        }
        return output.ToString();
    }

    private static double? AssTime(string value)
    {
        var m = AssClock().Match(value.Trim());
        if (!m.Success) return null;
        return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 3600 + int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * 60
            + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>Every line of a WebVTT file moved by <paramref name="seconds"/> (later when positive); none before 0.</summary>
    public static string Shift(string vtt, double seconds)
    {
        if (seconds == 0) return vtt;
        return VttTiming().Replace(vtt, m =>
        {
            var from = Math.Max(0, Seconds(m.Groups[1].Value) + seconds);
            var to = Math.Max(0, Seconds(m.Groups[2].Value) + seconds);
            var longForm = m.Groups[1].Value.Count(c => c == ':') == 2;
            return $"{Stamp(from, longForm)} --> {Stamp(to, longForm)}";
        });
    }

    /// <summary>When each line starts, in seconds, in order (WebVTT or SRT).</summary>
    public static List<double> CueStarts(string text)
        => [.. VttTiming().Matches(text.Replace(',', '.')).Select(m => Seconds(m.Groups[1].Value)).Order()];

    /// <summary>
    /// Lines up <paramref name="other"/> with <paramref name="reference"/> (the file made for this
    /// video). The shift is chosen by how many lines then start within 0.3 s of each other (tight,
    /// so busy dialogue doesn't match by chance); shifts come from the most common gaps between
    /// lines up to a minute apart, and one is used only when it clearly beats no shift.
    /// "Matches" (lines within 0.8 s clearly more often than chance) tells a file for the same video
    /// from one that isn't (a different cut or episode); translators time lines differently, so a
    /// steady shift is often not there to find, and then nothing is moved.
    /// </summary>
    public static SubtitleFit Fit(IReadOnlyList<double> reference, IReadOnlyList<double> other)
    {
        if (reference.Count < 20 || other.Count < 20) return new SubtitleFit(0, false, false);
        var sorted = other.Order().ToArray();
        // Every gap between a reference line and another line within a minute of it: the real shift
        // shows up for nearly every line, chance gaps spread out.
        var gaps = reference.SelectMany(r => sorted.Where(o => Math.Abs(r - o) <= 60).Select(o => r - o));
        var candidates = gaps.GroupBy(g => Math.Round(g * 5) / 5).OrderByDescending(g => g.Count()).Take(8).Select(g => g.Key);
        // How much lines match by pure chance, at shifts that are surely wrong.
        double Chance(double within) => ChanceShifts.Average(c => Matching(reference, sorted, c, within));
        var chanceTight = Chance(0.3);
        var none = Matching(reference, sorted, 0, 0.3);
        var (offset, score) = (0.0, none);
        foreach (var candidate in candidates)
        {
            if (Math.Abs(candidate) < 0.3) continue;
            var matching = Matching(reference, sorted, candidate, 0.3);
            if (matching > score) (offset, score) = (candidate, matching);
        }
        // A shift has to beat no shift and stand well clear of chance.
        if (offset != 0 && (score < none + 0.1 || score < 2 * chanceTight || score < chanceTight + 0.15)) offset = 0;
        // The files are about the same video when clearly more lines meet than chance would give.
        var matches = Matching(reference, sorted, offset, 0.8) >= Chance(0.8) + 0.1;
        return new SubtitleFit(Math.Round(offset, 1), true, matches);
    }

    private static readonly double[] ChanceShifts = [13.7, -17.3, 23.9, -29.1, 37.3, -41.9];

    private static double Matching(IReadOnlyList<double> reference, double[] other, double offset, double within)
        => reference.Count(r => Nearest(other, r - offset) is { } o && Math.Abs(r - offset - o) <= within) / (double)reference.Count;

    private static double? Nearest(double[] sorted, double value)
    {
        if (sorted.Length == 0) return null;
        var i = Array.BinarySearch(sorted, value);
        if (i >= 0) return sorted[i];
        i = ~i;
        if (i == 0) return sorted[0];
        if (i == sorted.Length) return sorted[^1];
        return value - sorted[i - 1] <= sorted[i] - value ? sorted[i - 1] : sorted[i];
    }

    private static double Seconds(string stamp)
    {
        var parts = stamp.Replace(',', '.').Split(':');
        var total = 0.0;
        foreach (var part in parts) total = total * 60 + double.Parse(part, CultureInfo.InvariantCulture);
        return total;
    }

    private static string Stamp(double seconds, bool longForm)
    {
        var ms = (long)Math.Round(seconds * 1000);
        var h = ms / 3_600_000; ms %= 3_600_000;
        var m = ms / 60_000; ms %= 60_000;
        var s = ms / 1000; ms %= 1000;
        return longForm || h > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{h:00}:{m:00}:{s:00}.{ms:000}")
            : string.Create(CultureInfo.InvariantCulture, $"{m:00}:{s:00}.{ms:000}");
    }

    [GeneratedRegex(@"((?:\d+:)?\d{1,2}:\d{2}\.\d{3})[ \t]+-->[ \t]+((?:\d+:)?\d{1,2}:\d{2}\.\d{3})")]
    private static partial Regex VttTiming();

    [GeneratedRegex(@"(\d{1,2}:\d{2}:\d{2}),(\d{3})[ \t]*-->[ \t]*(\d{1,2}:\d{2}:\d{2}),(\d{3})")]
    private static partial Regex SrtTiming();

    [GeneratedRegex(@"^Dialogue:", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex AssDialogue();

    [GeneratedRegex(@"^(\d+):(\d{2}):(\d{2}(?:\.\d+)?)$")]
    private static partial Regex AssClock();

    [GeneratedRegex(@"\{[^}]*\}")]
    private static partial Regex AssTags();
}
