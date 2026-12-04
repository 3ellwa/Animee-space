using System.Globalization;
using MySpace.Core.Account;
using MySpace.Core.Library;

namespace MySpace.Services;

/// <summary>
/// The player's own choices, kept on this PC. The first time, autoplay and auto-skip start from
/// the account's settings (or the website's defaults when signed out); after that the player's
/// settings panel owns them. Nothing here is uploaded.
/// </summary>
public sealed class PlayerSettings(LibraryStore store, AccountService account)
{
    public bool AutoplayNext { get; set; } = true;
    public bool AutoSkip { get; set; }
    public bool SmartResume { get; set; } = true;
    public double Speed { get; set; } = 1;
    public double Volume { get; set; } = 1;
    public bool Muted { get; set; }
    public string Aspect { get; set; } = "auto";

    /// <summary>The picture height chosen in Quality (e.g. 1080), or null for Auto.</summary>
    public int? Quality { get; set; }

    /// <summary>The last download speed measured while playing, in bits per second (0 = not yet).</summary>
    public double Bandwidth { get; set; }

    private bool _loaded;

    public async Task LoadAsync()
    {
        if (_loaded) return;
        var prefs = account.Prefs;
        AutoplayNext = await BoolAsync("player.autoplay") ?? (prefs is null || (prefs & 1) != 0);
        AutoSkip = await BoolAsync("player.autoskip") ?? (prefs is { } p && (p & 2) != 0);
        SmartResume = await BoolAsync("player.resume") ?? true;
        Muted = await BoolAsync("player.muted") ?? false;
        Speed = Math.Clamp(await NumberAsync("player.speed") ?? 1, 0.25, 2);
        Volume = Math.Clamp(await NumberAsync("player.volume") ?? 1, 0, 2); // above 1 = audio boost
        Aspect = await store.GetValueAsync("player.aspect") is { } a && a is "auto" or "16:9" or "4:3" or "21:9" or "fill" ? a : "auto";
        Quality = int.TryParse(await store.GetValueAsync("player.quality"), NumberStyles.None, CultureInfo.InvariantCulture, out var q) && q is > 0 and < 10000 ? q : null;
        Bandwidth = Math.Clamp(await NumberAsync("player.bandwidth") ?? 0, 0, 1e10);
        _loaded = true;
    }

    public async Task SaveAsync()
    {
        try
        {
            await store.SetValueAsync("player.autoplay", AutoplayNext ? "1" : "0");
            await store.SetValueAsync("player.autoskip", AutoSkip ? "1" : "0");
            await store.SetValueAsync("player.resume", SmartResume ? "1" : "0");
            await store.SetValueAsync("player.muted", Muted ? "1" : "0");
            await store.SetValueAsync("player.speed", Speed.ToString(CultureInfo.InvariantCulture));
            await store.SetValueAsync("player.volume", Volume.ToString("0.###", CultureInfo.InvariantCulture));
            await store.SetValueAsync("player.aspect", Aspect);
            await store.SetValueAsync("player.quality", Quality?.ToString(CultureInfo.InvariantCulture));
            await store.SetValueAsync("player.bandwidth", Math.Round(Bandwidth).ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception error) { Log.Error("saving player settings failed", error); }
    }

    private async Task<bool?> BoolAsync(string key) => await store.GetValueAsync(key) switch { "1" => true, "0" => false, _ => null };

    private async Task<double?> NumberAsync(string key)
        => double.TryParse(await store.GetValueAsync(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;
}
