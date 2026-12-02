using System.Text;

namespace MySpace.Core.Playback;

/// <summary>
/// Rewrites HLS playlists before Windows reads them. Sora's newer hosting writes piece addresses as
/// "//host/path" (no scheme) and spreads the same pieces over several mirror hosts, some of which
/// refuse some connections; making the addresses absolute lets the player point them all at the
/// mirror that works. (Windows itself reads "//host" addresses fine.)
/// </summary>
public static class HlsPlaylistFix
{
    /// <summary>
    /// Gives "//host/path" addresses the https scheme (both bare lines and URI="..." attributes) and,
    /// when <paramref name="swapHost"/> is given, lets it change the host of each absolute address.
    /// Returns the playlist and the hosts its pieces live on.
    /// </summary>
    public static (string Playlist, IReadOnlyList<string> Hosts) Rewrite(string playlist, Func<string, string>? swapHost = null)
    {
        var hosts = new List<string>();
        var output = new StringBuilder(playlist.Length + 256);
        foreach (var rawLine in playlist.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.Length == 0 || line.StartsWith('#'))
            {
                output.Append(FixAttribute(line, swapHost)).Append('\n');
                continue;
            }
            output.Append(FixAddress(line.Trim(), swapHost, hosts)).Append('\n');
        }
        return (output.ToString().TrimEnd('\n') + "\n", hosts);
    }

    private static string FixAddress(string address, Func<string, string>? swapHost, List<string>? hosts)
    {
        if (address.StartsWith("//", StringComparison.Ordinal)) address = "https:" + address;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return address;
        if (hosts is not null && !hosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase)) hosts.Add(uri.Host);
        if (swapHost is null) return address;
        var host = swapHost(uri.Host);
        return string.Equals(host, uri.Host, StringComparison.OrdinalIgnoreCase) ? address : new UriBuilder(uri) { Host = host }.Uri.ToString();
    }

    private static string FixAttribute(string line, Func<string, string>? swapHost)
    {
        var at = line.IndexOf("URI=\"", StringComparison.Ordinal);
        if (at < 0) return line;
        var start = at + 5;
        var end = line.IndexOf('"', start);
        if (end < 0) return line;
        return line[..start] + FixAddress(line[start..end], swapHost, null) + line[end..];
    }
}
