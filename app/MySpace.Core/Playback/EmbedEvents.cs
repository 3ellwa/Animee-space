using System.Globalization;
using System.Text.Json;

namespace MySpace.Core.Playback;

public enum EmbedEventKind { Other, Ready, Play, Pause, Progress, Seeked, Ended, Error }

/// <summary>What a server's web player said, in seconds where it gave a time.</summary>
public sealed record EmbedEvent(EmbedEventKind Kind, double? Time, double? Duration);

/// <summary>
/// Reads the messages servers' web players post to their page, in the shapes the website's player
/// understands: aniembed ({source:'aniembed', version:1, name, data}), animeembed
/// ({channel:'animeembed', version:1, event, data}) and PLAYER_EVENT / vidnest-player.
/// Anything else is ignored. The caller has already checked who sent it.
/// </summary>
public static class EmbedEvents
{
    public static EmbedEvent? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            // Some players post a JSON string rather than an object.
            if (root.ValueKind == JsonValueKind.String) return Parse(root.GetString() ?? "");
            return root.ValueKind == JsonValueKind.Object ? Read(root) : null;
        }
        catch (JsonException) { return null; }
    }

    private static EmbedEvent? Read(JsonElement m)
    {
        var aniembed = Str(m, "source") == "aniembed" && Num(m, "version") == 1 && Str(m, "type") != "command";
        var animeembed = Str(m, "channel") == "animeembed" && Num(m, "version") == 1;
        if (aniembed || animeembed)
        {
            var name = (aniembed ? Str(m, "name") : Str(m, "event")) ?? "";
            var d = m.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object ? data : default;
            var time = d.ValueKind == JsonValueKind.Object ? Num(d, "currentTime") ?? Num(d, "time") ?? Num(d, "position") : null;
            var duration = d.ValueKind == JsonValueKind.Object ? Num(d, "duration") : null;
            // Any word from these players means the episode loaded.
            return new EmbedEvent(Kind(name, EmbedEventKind.Ready), Valid(time), Valid(duration));
        }
        // vidcore: {event or type: 'vidcore:play' | 'vidcore:ended', info} (info may be a JSON string).
        var vidcore = Str(m, "event") ?? Str(m, "type") ?? "";
        if (vidcore.StartsWith("vidcore:", StringComparison.Ordinal))
        {
            var info = m.TryGetProperty("info", out var i) ? i : default;
            if (info.ValueKind == JsonValueKind.String)
            {
                try { using var inner = JsonDocument.Parse(info.GetString() ?? ""); info = inner.RootElement.Clone(); }
                catch (JsonException) { info = default; }
            }
            var time = info.ValueKind == JsonValueKind.Object ? Num(info, "time") ?? Num(info, "currentTime") : null;
            var duration = info.ValueKind == JsonValueKind.Object ? Num(info, "duration") : null;
            return new EmbedEvent(Kind(vidcore[8..], EmbedEventKind.Other), Valid(time), Valid(duration));
        }
        if (Str(m, "type") == "PLAYER_EVENT" || Str(m, "source") == "vidnest-player")
        {
            var state = Str(m, "type") == "PLAYER_EVENT" && m.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object ? data : m;
            var name = Str(m, "event") ?? Str(state, "event") ?? Str(m, "name") ?? "";
            var time = Num(state, "currentTime") ?? Num(state, "current_time") ?? Num(state, "time");
            return new EmbedEvent(Kind(name, EmbedEventKind.Other), Valid(time), Valid(Num(state, "duration")));
        }
        return null;
    }

    private static EmbedEventKind Kind(string name, EmbedEventKind otherwise) => name.ToLowerInvariant() switch
    {
        "ready" or "loaded" => EmbedEventKind.Ready,
        "play" or "playing" => EmbedEventKind.Play,
        "pause" or "paused" => EmbedEventKind.Pause,
        "progress" or "timeupdate" or "time" => EmbedEventKind.Progress,
        "seeked" => EmbedEventKind.Seeked,
        "ended" or "end" or "complete" => EmbedEventKind.Ended,
        "error" => EmbedEventKind.Error,
        _ => otherwise,
    };

    private static double? Valid(double? v) => v is { } x && double.IsFinite(x) && x >= 0 && x < 86400 ? x : null;

    private static string? Str(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        return v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;
    }
}
