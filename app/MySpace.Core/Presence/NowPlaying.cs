using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MySpace.Core.Sites;

namespace MySpace.Core.Presence;

/// <summary>
/// What is on screen right now, in the shape the website publishes for Discord tools
/// (public/js/nowplaying.js): <see cref="Time"/> and <see cref="Duration"/> are seconds when
/// watching and pages (1-based) when reading; <see cref="Paused"/> null means unknown.
/// </summary>
public sealed record NowPlaying(
    Site Site,
    bool Reading,
    string Title,
    string Episode,
    string EpisodeTitle,
    int? Season,
    int? Number,
    double? Time,
    double? Duration,
    bool? Paused,
    string? Cover,
    string? Url);

/// <summary>
/// Turns <see cref="NowPlaying"/> into a Discord activity, as desktop/discord.js does, so the
/// app and the old desktop app look the same on a Discord profile.
/// </summary>
public static partial class DiscordActivity
{
    /// <summary>The Discord application "animee" that owns the presence.</summary>
    public const string ClientId = "1574094254597341214";

    private const int Watching = 3;      // activity type "Watching"
    private const int ShowDetails = 2;   // the status line shows the title instead of the app's name

    public static string Logo(Site site) => new Uri(SiteInfo.Of(site).Host, "icons/icon-512.png").ToString();

    /// <summary>The activity for this moment; <paramref name="browsingSince"/> starts the clock when nothing plays.</summary>
    public static JsonObject Build(NowPlaying? now, Site browsing, DateTimeOffset browsingSince, DateTimeOffset at)
    {
        if (now is null || string.IsNullOrWhiteSpace(now.Title))
        {
            var site = SiteInfo.Of(browsing).Name;
            return new JsonObject
            {
                ["type"] = Watching,
                ["details"] = Clip($"Browsing {site}"),
                ["timestamps"] = new JsonObject { ["start"] = browsingSince.ToUnixTimeMilliseconds() },
                ["assets"] = new JsonObject { ["large_image"] = Logo(browsing), ["large_text"] = "my space" },
            };
        }

        var name = SiteInfo.Of(now.Site).Name;
        var assets = new JsonObject
        {
            ["large_image"] = IsHttps(now.Cover) ? now.Cover : Logo(now.Site),
            ["large_text"] = Clip($"on {name}"),
            ["small_image"] = Logo(now.Site),
            ["small_text"] = Clip(name),
        };
        var activity = new JsonObject
        {
            ["type"] = Watching,
            ["status_display_type"] = ShowDetails,
            ["details"] = Clip(now.Title),
        };

        if (now.Reading)
        {
            var page = now.Time is > 0 && now.Duration is > 0 ? $"page {Whole(now.Time.Value)} of {Whole(now.Duration.Value)}" : "";
            activity["state"] = Clip(Join(now.Episode, page) is { Length: > 0 } s ? s : "Reading");
            activity["timestamps"] = new JsonObject { ["start"] = browsingSince.ToUnixTimeMilliseconds() };
        }
        else
        {
            var state = Join(now.Episode, now.EpisodeTitle) is { Length: > 0 } s ? s : "Movie";
            // Discord turns "Season 2, Episode 5" into "S2E5" on Watching cards.
            if (now.Number is { } n && now.Episode.Length > 0)
                assets["large_text"] = now.Season is { } season ? $"Season {season}, Episode {n}" : $"Episode {n}";
            if (now.Paused == true)
                state = $"{state} (paused)";
            else if (now.Time is { } time && now.Duration is > 0 && now.Paused == false)
            {
                // Only a clock that is known to be running gets a progress bar.
                var start = at.ToUnixTimeMilliseconds() - (long)(time * 1000);
                activity["timestamps"] = new JsonObject { ["start"] = start, ["end"] = start + (long)(now.Duration.Value * 1000) };
            }
            activity["state"] = Clip(state);
        }
        activity["assets"] = assets;
        if (IsHttps(now.Url))
            activity["buttons"] = new JsonArray(new JsonObject { ["label"] = now.Reading ? "Read it on my space" : "Watch it on my space", ["url"] = now.Url });
        return activity;
    }

    /// <summary>Discord rejects text over 128 characters and under 2.</summary>
    public static string Clip(string? text)
    {
        var s = text ?? "";
        if (s.Length < 2) s = s.PadRight(2);
        return s.Length > 128 ? s[..125] + "..." : s;
    }

    /// <summary>The title's page on its website, as the website links it (animeHref in public/js/app.js).</summary>
    public static string TitleUrl(Site site, string id, string? englishTitle)
    {
        var kind = site switch
        {
            Site.Cinemee => id.EndsWith('1') ? "movie" : "tv",
            Site.Mangee => "manga",
            _ => "anime",
        };
        var slug = Slugify(englishTitle);
        return new Uri(SiteInfo.Of(site).Host, $"{kind}/{Uri.EscapeDataString(id)}{(slug.Length > 0 ? "/" + slug : "")}").ToString();
    }

    /// <summary>The website's slugify: accents dropped, lower case, "&amp;" as "and", dashes between words, 80 characters.</summary>
    public static string Slugify(string? text)
    {
        var plain = new StringBuilder();
        foreach (var c in (text ?? "").Normalize(NormalizationForm.FormKD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark || c < '̀' || c > 'ͯ')
                plain.Append(c);
        var s = plain.ToString().ToLowerInvariant().Replace("&", " and ");
        s = NotSlug().Replace(s, "-").Trim('-');
        return s.Length > 80 ? s[..80] : s;
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotSlug();

    private static bool IsHttps(string? url) => url is not null && url.StartsWith("https://", StringComparison.Ordinal);
    private static string Whole(double v) => ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture);
    private static string Join(params string[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));
}
