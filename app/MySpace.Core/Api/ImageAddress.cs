namespace MySpace.Core.Api;

/// <summary>Cleans picture addresses coming from a site or a backup file before the app loads them.</summary>
public static class ImageAddress
{
    /// <summary>
    /// Only https, or a path on <paramref name="siteHost"/>; anything else is dropped (null).
    /// MyAnimeList's WebP pictures (the sites' fallback covers) stay blank in the app, so they're
    /// swapped for the JPEG the same server keeps next to each one.
    /// </summary>
    public static string? Clean(Uri siteHost, string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;
        if (!Uri.TryCreate(siteHost, address, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
        if (uri.Host.Equals("cdn.myanimelist.net", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
            return new UriBuilder(uri) { Path = uri.AbsolutePath[..^".webp".Length] + ".jpg" }.Uri.ToString();
        return uri.ToString();
    }
}
