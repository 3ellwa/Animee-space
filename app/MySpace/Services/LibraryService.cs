using System.Collections.Concurrent;
using MySpace.Core.Api;
using MySpace.Core.Library;
using MySpace.Core.Models;
using MySpace.Core.Sites;

namespace MySpace.Services;

/// <summary>One library entry ready to show: its title and cover, and what to say about progress.</summary>
public sealed class LibraryItem(LibraryEntry entry, bool unresolved)
{
    public LibraryEntry Entry { get; } = entry;
    public Site Site => Entry.Site;
    public string Id => Entry.Id;
    public SiteInfo Service => SiteInfo.Of(Entry.Site);
    public string Name => Entry.Name ?? (Unresolved ? "Title couldn't be loaded" : "Loading…");
    public string? Cover => Entry.Cover;
    public bool Unresolved { get; } = unresolved;

    /// <summary>"Episode 5 · 12 min left", "Chapter 30", "Plan to watch · 3 of 12"…</summary>
    public string Subtitle
    {
        get
        {
            var e = Entry;
            var unit = Service.UnitName;
            if (e.Episode > 0 && e.IsInProgress)
            {
                var text = $"{Capital(unit)} {e.Episode}";
                if (e.Duration > 0 && e.Time > 0 && Site != Site.Mangee)
                {
                    var left = (int)Math.Ceiling((e.Duration - e.Time) / 60.0);
                    if (left > 0) text += $" · {left} min left";
                }
                return text;
            }
            var parts = new List<string>();
            if (e.Status != ListStatus.None) parts.Add(LibraryEntry.StatusLabel(e.Status, Site));
            if (e.WatchedEpisodes.Count > 0)
                parts.Add(e.TotalEpisodes is > 0 ? $"{e.WatchedEpisodes.Count} of {e.TotalEpisodes}" : $"{e.WatchedEpisodes.Count} {unit.ToLowerInvariant()}s");
            else if (e.Episode > 0) parts.Add($"{Capital(unit)} {e.Episode}");
            return parts.Count > 0 ? string.Join(" · ", parts) : Service.Label;
        }
    }

    public double Progress => Entry.Duration > 0 ? Entry.Progress : 0;
    public bool HasProgress => Entry.IsInProgress && Entry.Duration > 0 && Entry.Time > 0;

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}

/// <summary>
/// The library for the UI: reads from <see cref="LibraryStore"/>, fills in titles and covers for
/// entries synced from another device, and raises <see cref="Changed"/> on the UI thread.
/// </summary>
public sealed class LibraryService
{
    private readonly LibraryStore _store;
    private readonly SiteClients _sites;
    private readonly ConcurrentDictionary<(Site, string), bool> _failed = new();
    private readonly SemaphoreSlim _resolveGate = new(4, 4);
    private int _resolving;

    public LibraryService(LibraryStore store, SiteClients sites)
    {
        _store = store;
        _sites = sites;
        _store.Changed += _ => RaiseChanged();
    }

    /// <summary>Something in the library changed (always raised on the UI thread).</summary>
    public event Action? Changed;

    public LibraryStore Store => _store;

    public Task<LibraryEntry?> GetAsync(Site site, string id) => _store.GetAsync(site, id);

    /// <summary>Every entry (optionally one service), newest change first. Missing titles load in the background.</summary>
    public async Task<List<LibraryItem>> GetItemsAsync(Site? site = null)
    {
        var entries = await _store.AllAsync(site);
        var missing = entries.Where(e => e.Name is null && !_failed.ContainsKey((e.Site, e.Id))).ToList();
        if (missing.Count > 0) _ = ResolveAsync(missing);
        return entries.Select(e => new LibraryItem(e, e.Name is null && _failed.ContainsKey((e.Site, e.Id)))).ToList();
    }

    /// <summary>Started and not finished, across all services, newest first.</summary>
    public async Task<List<LibraryItem>> GetContinueAsync(int max = 20)
        => (await GetItemsAsync()).Where(i => i.Entry.IsInProgress).Take(max).ToList();

    public Task<LibraryEntry> SetStatusAsync(Title title, ListStatus status) => EditAsync(title, e => e.Status = status);
    public Task<LibraryEntry> SetFavouriteAsync(Title title, bool favourite) => EditAsync(title, e => e.IsFavourite = favourite);
    public Task<LibraryEntry> SetRatingAsync(Title title, int rating) => EditAsync(title, e => e.Rating = rating);

    public async Task RemoveAsync(Site site, string id) => await _store.RemoveAsync(site, id);

    /// <summary>Changes an entry and remembers the title's name and cover for the library pages.</summary>
    public async Task<LibraryEntry> EditAsync(Title title, Action<LibraryEntry> edit)
    {
        var entry = await _store.UpdateAsync(title.Site, title.Id, edit);
        await RememberAsync(title);
        RaiseChanged();
        return entry;
    }

    private Task RememberAsync(Title t)
        => _store.RememberTitleAsync(t.Site, t.Id, t.DisplayName, t.Cover, t.Format, t.Episodes, t.Year);

    private async Task ResolveAsync(List<LibraryEntry> entries)
    {
        if (Interlocked.Exchange(ref _resolving, 1) == 1) return;
        var resolved = 0;
        try
        {
            await Task.WhenAll(entries.Select(async e =>
            {
                await _resolveGate.WaitAsync();
                try
                {
                    var title = (await _sites[e.Site].GetTitleAsync(e.Id)).Value;
                    await RememberAsync(title);
                    Interlocked.Increment(ref resolved);
                }
                catch (ApiException error)
                {
                    _failed[(e.Site, e.Id)] = true;
                    Log.Warn($"library title {e.Site}/{e.Id} could not be loaded: {error.Message}");
                }
                finally { _resolveGate.Release(); }
            }));
        }
        finally { Volatile.Write(ref _resolving, 0); }
        // Failed ones are now marked; show them as such, and show the resolved ones.
        RaiseChanged();
    }

    private void RaiseChanged()
    {
        var queue = App.MainWindow?.DispatcherQueue;
        if (queue is null) return;
        if (queue.HasThreadAccess) Changed?.Invoke();
        else queue.TryEnqueue(() => Changed?.Invoke());
    }
}
