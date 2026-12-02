using MySpace.Core.Library;

namespace MySpace.Core.Playback;

/// <summary>Source matches kept in the app database's small key-value table.</summary>
public sealed class StoreMatchCache(LibraryStore store) : IMatchCache
{
    public Task<string?> GetAsync(string key, CancellationToken ct = default) => store.GetValueAsync(key, ct);
    public Task SetAsync(string key, string value, CancellationToken ct = default) => store.SetValueAsync(key, value, ct);
}
