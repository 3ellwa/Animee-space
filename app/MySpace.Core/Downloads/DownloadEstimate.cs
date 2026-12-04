namespace MySpace.Core.Downloads;

/// <summary>
/// Rough download sizes, measured on real episodes (Dec 2026): a 24-minute episode is about
/// 150 MB at 360p, 300 MB at 720p and 600 MB at 1080p. Only for "about …" in the app.
/// </summary>
public static class DownloadEstimate
{
    public static long EpisodeBytes(int height, int? minutes)
    {
        var perMinute = height switch { <= 360 => 6.5, <= 480 => 9.0, <= 720 => 12.5, _ => 25.0 } * 1024 * 1024;
        return (long)(perMinute * Math.Clamp(minutes is > 0 ? minutes.Value : 24, 1, 240));
    }

    /// <summary>A chapter is a few MB (data saver) to tens of MB (full quality).</summary>
    public static long ChapterBytes(bool fullQuality) => fullQuality ? 25L << 20 : 8L << 20;

    public static string Describe(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.#} GB",
        _ => $"{Math.Max(1, (bytes + (1L << 19)) >> 20)} MB",
    };
}
