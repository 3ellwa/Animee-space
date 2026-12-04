using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MySpace.Core.Downloads;

/// <summary>One picture quality in a master playlist, with the audio group it plays with.</summary>
public sealed record HlsStreamVariant(Uri Uri, long Bandwidth, int? Height, string? Codecs, string? Resolution, string? FrameRate, string? AudioGroup);

/// <summary>One audio language offered as its own playlist (#EXT-X-MEDIA TYPE=AUDIO).</summary>
public sealed record HlsAudioRendition(Uri Uri, string Group, string Name, string? Language, bool IsDefault);

/// <summary>A master playlist: the qualities and the separate audio languages.</summary>
public sealed record HlsMaster(IReadOnlyList<HlsStreamVariant> Variants, IReadOnlyList<HlsAudioRendition> Audio);

/// <summary>One piece of a media playlist. <paramref name="Discontinuity"/>: the stream's timing restarts here.</summary>
public sealed record HlsSegment(Uri Uri, double Duration, bool Discontinuity = false);

/// <summary>A media playlist: its pieces in order.</summary>
public sealed record HlsMedia(IReadOnlyList<HlsSegment> Segments, double TargetDuration);

/// <summary>
/// Reads the HLS playlists an episode download needs, and writes the local copies the player reads
/// back from disk. Only plain streams are accepted: encrypted pieces (#EXT-X-KEY other than NONE),
/// fMP4 init sections (#EXT-X-MAP) and byte ranges are refused, as the app doesn't download those.
/// </summary>
public static partial class HlsPlaylist
{
    /// <summary>True when the text is a master playlist (lists qualities) rather than a media one.</summary>
    public static bool IsMaster(string text) => text.Contains("#EXT-X-STREAM-INF", StringComparison.Ordinal);

    public static HlsMaster ParseMaster(string text, Uri baseUri)
    {
        RequirePlaylist(text);
        var variants = new List<HlsStreamVariant>();
        var audio = new List<HlsAudioRendition>();
        string? pendingInfo = null;
        foreach (var line in Lines(text))
        {
            if (line.StartsWith("#EXT-X-MEDIA:", StringComparison.Ordinal))
            {
                var a = Attributes(line);
                if (!string.Equals(a.GetValueOrDefault("TYPE"), "AUDIO", StringComparison.Ordinal)) continue;
                if (a.GetValueOrDefault("URI") is not { } uri || Resolve(baseUri, uri) is not { } resolved) continue;
                audio.Add(new HlsAudioRendition(resolved, a.GetValueOrDefault("GROUP-ID") ?? "", a.GetValueOrDefault("NAME") ?? "Audio",
                    a.GetValueOrDefault("LANGUAGE"), string.Equals(a.GetValueOrDefault("DEFAULT"), "YES", StringComparison.Ordinal)));
            }
            else if (line.StartsWith("#EXT-X-STREAM-INF:", StringComparison.Ordinal)) pendingInfo = line;
            else if (!line.StartsWith('#') && pendingInfo is not null)
            {
                var a = Attributes(pendingInfo);
                pendingInfo = null;
                if (Resolve(baseUri, line) is not { } uri) continue;
                long.TryParse(a.GetValueOrDefault("BANDWIDTH"), NumberStyles.None, CultureInfo.InvariantCulture, out var bandwidth);
                var resolution = a.GetValueOrDefault("RESOLUTION");
                int? height = resolution is not null && HeightPattern().Match(resolution) is { Success: true } m
                    && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var h) && h is > 0 and < 10000 ? h : null;
                variants.Add(new HlsStreamVariant(uri, bandwidth, height, a.GetValueOrDefault("CODECS"), resolution,
                    a.GetValueOrDefault("FRAME-RATE"), a.GetValueOrDefault("AUDIO")));
            }
        }
        return new HlsMaster(variants, audio);
    }

    public static HlsMedia ParseMedia(string text, Uri baseUri)
    {
        RequirePlaylist(text);
        var segments = new List<HlsSegment>();
        double target = 0;
        double? duration = null;
        var discontinuity = false;
        foreach (var line in Lines(text))
        {
            if (line == "#EXT-X-DISCONTINUITY") { discontinuity = true; continue; }
            if (line.StartsWith("#EXT-X-KEY:", StringComparison.Ordinal))
            {
                if (!string.Equals(Attributes(line).GetValueOrDefault("METHOD"), "NONE", StringComparison.Ordinal))
                    throw new FormatException("This episode's video is encrypted, so it can't be downloaded.");
            }
            else if (line.StartsWith("#EXT-X-MAP:", StringComparison.Ordinal) || line.StartsWith("#EXT-X-BYTERANGE", StringComparison.Ordinal))
                throw new FormatException("This episode's video is in a format the app can't download yet.");
            else if (line.StartsWith("#EXT-X-TARGETDURATION:", StringComparison.Ordinal))
                double.TryParse(line[22..], NumberStyles.Float, CultureInfo.InvariantCulture, out target);
            else if (line.StartsWith("#EXTINF:", StringComparison.Ordinal))
            {
                var value = line[8..].Split(',')[0];
                duration = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d >= 0 ? d : 0;
            }
            else if (!line.StartsWith('#'))
            {
                if (Resolve(baseUri, line) is { } uri) segments.Add(new HlsSegment(uri, duration ?? 0, discontinuity));
                duration = null;
                discontinuity = false;
            }
        }
        if (segments.Count == 0) throw new FormatException("This episode's playlist has no video pieces.");
        if (target <= 0) target = Math.Ceiling(segments.Max(s => s.Duration));
        return new HlsMedia(segments, target);
    }

    /// <summary>A media playlist over local pieces named by <paramref name="pieceName"/> (relative to the playlist).</summary>
    public static string WriteMedia(HlsMedia media, Func<int, string> pieceName)
    {
        var text = new StringBuilder();
        text.Append("#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-PLAYLIST-TYPE:VOD\n#EXT-X-MEDIA-SEQUENCE:0\n");
        text.Append("#EXT-X-TARGETDURATION:").Append(((int)Math.Ceiling(media.TargetDuration)).ToString(CultureInfo.InvariantCulture)).Append('\n');
        for (var i = 0; i < media.Segments.Count; i++)
        {
            if (media.Segments[i].Discontinuity) text.Append("#EXT-X-DISCONTINUITY\n");
            text.Append("#EXTINF:").Append(media.Segments[i].Duration.ToString("0.######", CultureInfo.InvariantCulture)).Append(",\n");
            text.Append(pieceName(i)).Append('\n');
        }
        return text.Append("#EXT-X-ENDLIST\n").ToString();
    }

    /// <summary>
    /// A master playlist with one quality (<paramref name="videoPlaylist"/>) and the saved audio
    /// languages. Everything written comes from the app, not from the server's text, except
    /// numbers and codec names that are checked first.
    /// </summary>
    public static string WriteMaster(HlsStreamVariant variant, string videoPlaylist, IReadOnlyList<(string Name, string Language, string Playlist, bool IsDefault)> audio)
    {
        var text = new StringBuilder("#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-INDEPENDENT-SEGMENTS\n");
        foreach (var (name, language, playlist, isDefault) in audio)
        {
            text.Append("#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"audio\",NAME=\"").Append(Safe(name)).Append("\",LANGUAGE=\"").Append(Safe(language))
                .Append("\",DEFAULT=").Append(isDefault ? "YES" : "NO").Append(",AUTOSELECT=YES,URI=\"").Append(playlist).Append("\"\n");
        }
        text.Append("#EXT-X-STREAM-INF:BANDWIDTH=").Append(Math.Max(1, variant.Bandwidth).ToString(CultureInfo.InvariantCulture));
        if (variant.Codecs is { } codecs && CodecsPattern().IsMatch(codecs)) text.Append(",CODECS=\"").Append(codecs).Append('"');
        if (variant.Resolution is { } resolution && ResolutionPattern().IsMatch(resolution)) text.Append(",RESOLUTION=").Append(resolution);
        if (variant.FrameRate is { } rate && RatePattern().IsMatch(rate)) text.Append(",FRAME-RATE=").Append(rate);
        if (audio.Count > 0) text.Append(",AUDIO=\"audio\"");
        return text.Append('\n').Append(videoPlaylist).Append('\n').ToString();
    }

    private static string Safe(string value)
    {
        var clean = new string(value.Where(c => c is not ('"' or ',' or '\r' or '\n') && !char.IsControl(c)).ToArray()).Trim();
        return clean.Length == 0 ? "und" : clean[..Math.Min(40, clean.Length)];
    }

    private static void RequirePlaylist(string text)
    {
        if (!text.TrimStart('﻿', ' ', '\r', '\n', '\t').StartsWith("#EXTM3U", StringComparison.Ordinal))
            throw new FormatException("The server didn't send a playlist.");
    }

    private static IEnumerable<string> Lines(string text)
        => text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);

    /// <summary>Addresses are resolved against the playlist; "//host/path" becomes https. Only http(s) is kept.</summary>
    internal static Uri? Resolve(Uri baseUri, string address)
    {
        if (address.StartsWith("//", StringComparison.Ordinal)) address = "https:" + address;
        if (!Uri.TryCreate(baseUri, address, out var uri)) return null;
        return uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp ? uri : null;
    }

    internal static Dictionary<string, string> Attributes(string line)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var colon = line.IndexOf(':');
        if (colon < 0) return result;
        foreach (Match m in AttributePattern().Matches(line[(colon + 1)..]))
            result[m.Groups[1].Value] = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
        return result;
    }

    [GeneratedRegex(@"([A-Z0-9-]+)=(?:""([^""]*)""|([^,]*))")] private static partial Regex AttributePattern();
    [GeneratedRegex(@"\d+x(\d+)")] private static partial Regex HeightPattern();
    [GeneratedRegex(@"^[A-Za-z0-9.,]{1,100}$")] private static partial Regex CodecsPattern();
    [GeneratedRegex(@"^\d{1,5}x\d{1,5}$")] private static partial Regex ResolutionPattern();
    [GeneratedRegex(@"^\d{1,3}(\.\d{1,3})?$")] private static partial Regex RatePattern();
}
