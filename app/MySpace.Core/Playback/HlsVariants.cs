using System.Globalization;
using System.Text.RegularExpressions;

namespace MySpace.Core.Playback;

/// <summary>One quality of an HLS stream: its bitrate (as Windows reports it) and picture height.</summary>
public sealed record HlsVariant(uint Bandwidth, int? Height)
{
    public string Label => Height is { } h ? $"{h}p" : $"{Bandwidth / 1000} kbps";
}

/// <summary>Reads the qualities listed in an HLS master playlist (#EXT-X-STREAM-INF lines).</summary>
public static partial class HlsVariants
{
    public static IReadOnlyList<HlsVariant> Parse(string playlist)
    {
        var found = new Dictionary<uint, HlsVariant>();
        foreach (var line in playlist.Split('\n'))
        {
            if (!line.StartsWith("#EXT-X-STREAM-INF:", StringComparison.Ordinal)) continue;
            var bandwidth = Bandwidth().Match(line);
            if (!bandwidth.Success || !uint.TryParse(bandwidth.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var bps) || bps == 0) continue;
            var resolution = Resolution().Match(line);
            int? height = resolution.Success && int.TryParse(resolution.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var h) && h is > 0 and < 10000 ? h : null;
            found[bps] = new HlsVariant(bps, height);
        }
        return [.. found.Values.OrderByDescending(v => v.Height ?? 0).ThenByDescending(v => v.Bandwidth)];
    }

    // BANDWIDTH, not AVERAGE-BANDWIDTH: the attribute list starts after the colon or a comma.
    [GeneratedRegex(@"[:,]BANDWIDTH=(\d+)")] private static partial Regex Bandwidth();
    [GeneratedRegex(@"RESOLUTION=\d+x(\d+)")] private static partial Regex Resolution();
}
