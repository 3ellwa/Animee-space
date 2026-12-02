namespace MySpace.Core.Data;

/// <summary>A cached API answer and how old it is.</summary>
public sealed record CachedBody(string Body, DateTimeOffset FetchedAt)
{
    public TimeSpan Age(DateTimeOffset now) => now - FetchedAt;
}

/// <summary>
/// Catalogue answers kept on disk. Fresh copies are used without asking the network; older copies
/// are kept so the app still has something to show when the connection drops.
/// Account data (library, progress) never goes through here.
/// </summary>
public sealed class ResponseCache(AppDatabase db, TimeProvider? clock = null)
{
    /// <summary>Copies older than this are deleted by <see cref="PruneAsync"/>.</summary>
    public static readonly TimeSpan MaxKeep = TimeSpan.FromDays(30);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public DateTimeOffset Now => _clock.GetUtcNow();

    public Task<CachedBody?> GetAsync(string key, CancellationToken ct = default) => db.RunAsync(c =>
    {
        using var command = c.CreateCommand();
        command.CommandText = "SELECT body, fetched_ms FROM http_cache WHERE key = $key";
        command.Parameters.AddWithValue("$key", key);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new CachedBody(reader.GetString(0), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)))
            : null;
    }, ct);

    public Task PutAsync(string key, string body, CancellationToken ct = default) => db.RunAsync(c =>
    {
        using var command = c.CreateCommand();
        command.CommandText = """
            INSERT INTO http_cache (key, body, fetched_ms) VALUES ($key, $body, $at)
            ON CONFLICT (key) DO UPDATE SET body = excluded.body, fetched_ms = excluded.fetched_ms
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$body", body);
        command.Parameters.AddWithValue("$at", Now.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }, ct);

    /// <summary>Deletes copies older than <see cref="MaxKeep"/>. Returns how many were removed.</summary>
    public Task<int> PruneAsync(CancellationToken ct = default) => db.RunAsync(c =>
    {
        using var command = c.CreateCommand();
        command.CommandText = "DELETE FROM http_cache WHERE fetched_ms < $cutoff";
        command.Parameters.AddWithValue("$cutoff", (Now - MaxKeep).ToUnixTimeMilliseconds());
        return command.ExecuteNonQuery();
    }, ct);

    public Task<int> ClearAsync(CancellationToken ct = default) => db.RunAsync(c =>
    {
        using var command = c.CreateCommand();
        command.CommandText = "DELETE FROM http_cache";
        return command.ExecuteNonQuery();
    }, ct);

    public Task<(int Entries, long Bytes)> StatsAsync(CancellationToken ct = default) => db.RunAsync(c =>
    {
        using var command = c.CreateCommand();
        command.CommandText = "SELECT COUNT(*), COALESCE(SUM(LENGTH(body)), 0) FROM http_cache";
        using var reader = command.ExecuteReader();
        reader.Read();
        return (reader.GetInt32(0), reader.GetInt64(1));
    }, ct);
}
