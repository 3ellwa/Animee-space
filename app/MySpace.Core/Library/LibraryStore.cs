using System.Globalization;
using Microsoft.Data.Sqlite;
using MySpace.Core.Data;
using MySpace.Core.Sites;

namespace MySpace.Core.Library;

/// <summary>What a pending upload looked like when it was sent: the row and the local edit count.</summary>
public sealed record PendingRow(LibraryRow Row, long Rev);

/// <summary>
/// Your library on this PC, for all three services. Works signed out; when signed in,
/// <see cref="LibrarySync"/> keeps it in step with the account. Every change is stamped with the
/// server's clock (learned from each reply) so "newest wins" agrees with the website.
/// </summary>
public sealed class LibraryStore(AppDatabase db, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private long? _clockOffset;

    /// <summary>Raised after any change, local or from a sync (the site that changed).</summary>
    public event Action<Site>? Changed;

    // ---------- clock ----------

    public async Task<long> ServerNowAsync(CancellationToken ct = default)
    {
        _clockOffset ??= long.TryParse(await GetValueAsync("clock.offset", ct).ConfigureAwait(false), out var o) ? o : 0;
        return _time.GetUtcNow().ToUnixTimeSeconds() + _clockOffset.Value;
    }

    public async Task LearnClockAsync(long serverNow, CancellationToken ct = default)
    {
        if (serverNow <= 0) return;
        var offset = serverNow - _time.GetUtcNow().ToUnixTimeSeconds();
        if (offset == _clockOffset) return;
        _clockOffset = offset;
        await SetValueAsync("clock.offset", offset.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
    }

    // ---------- reading ----------

    public Task<LibraryEntry?> GetAsync(Site site, string id, CancellationToken ct = default)
        => db.RunAsync(c =>
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT {Columns} FROM library WHERE site = $site AND id = $id";
            cmd.Parameters.AddWithValue("$site", (int)site);
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            return r.Read() ? Read(r) : null;
        }, ct);

    /// <summary>Every non-empty entry, newest change first; <paramref name="site"/> null = all services.</summary>
    public Task<List<LibraryEntry>> AllAsync(Site? site = null, CancellationToken ct = default)
        => db.RunAsync(c =>
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT {Columns} FROM library WHERE (s <> 0 OR ep <> 0 OR w IS NOT NULL)"
                + (site is null ? "" : " AND site = $site") + " ORDER BY u DESC, id";
            if (site is not null) cmd.Parameters.AddWithValue("$site", (int)site);
            using var r = cmd.ExecuteReader();
            var list = new List<LibraryEntry>();
            while (r.Read()) list.Add(Read(r));
            return list;
        }, ct);

    // ---------- local changes ----------

    /// <summary>
    /// Applies a change made on this PC: <paramref name="edit"/> receives the current entry (or a new
    /// one) and modifies it; the result is stamped, marked for upload and saved.
    /// </summary>
    public async Task<LibraryEntry> UpdateAsync(Site site, string id, Action<LibraryEntry> edit, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var now = await ServerNowAsync(ct).ConfigureAwait(false);
        var entry = await db.RunAsync(c =>
        {
            using var tx = c.BeginTransaction();
            var current = Select(c, tx, site, id) ?? new LibraryEntry { Site = site, Id = id };
            edit(current);
            current.Updated = Math.Max(now, current.Updated);
            Upsert(c, tx, current, dirty: true, bumpRev: true);
            tx.Commit();
            return current;
        }, ct).ConfigureAwait(false);
        Changed?.Invoke(site);
        return entry;
    }

    /// <summary>Removes a title from your library (list, progress and watched episodes) everywhere.</summary>
    public Task RemoveAsync(Site site, string id, CancellationToken ct = default)
        => UpdateAsync(site, id, e => { e.S = 0; e.Episode = 0; e.Time = 0; e.Duration = 0; e.WatchedEpisodes.Clear(); }, ct);

    /// <summary>Stores the title and cover shown in the library (local only, never uploaded).</summary>
    public async Task RememberTitleAsync(Site site, string id, string? name, string? cover, string? format, int? total, int? year, CancellationToken ct = default)
    {
        await db.RunAsync(c =>
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE library SET name = $name, cover = $cover, format = $format, total = $total, year = $year WHERE site = $site AND id = $id";
            cmd.Parameters.AddWithValue("$site", (int)site);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$name", (object?)name ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cover", (object?)cover ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$format", (object?)format ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$total", (object?)total ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$year", (object?)year ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Restores a backup file into its service's list, the way the website does (store.js
    /// restoreBackup). <paramref name="replace"/> false ("add"): a title already on the list or
    /// started here keeps its copy when that's at least as new as the backup's. true ("replace"):
    /// every title's list status and progress is cleared first. Watched episodes are never lost:
    /// the backup's are added to the ones here. Restored rows upload with the next sync.
    /// Returns how many titles were restored.
    /// </summary>
    public async Task<int> ImportBackupAsync(LibraryBackup backup, bool replace, CancellationToken ct = default)
    {
        var now = await ServerNowAsync(ct).ConfigureAwait(false);
        var restored = await db.RunAsync(c =>
        {
            using var tx = c.BeginTransaction();
            if (replace)
            {
                var all = new List<LibraryEntry>();
                using (var cmd = c.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = $"SELECT {Columns} FROM library WHERE site = $site";
                    cmd.Parameters.AddWithValue("$site", (int)backup.Site);
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) all.Add(Read(r));
                }
                foreach (var e in all)
                {
                    e.S = 0; e.Episode = 0; e.Time = 0; e.Duration = 0;
                    e.Updated = Math.Max(now, e.Updated);
                    Upsert(c, tx, e, dirty: true, bumpRev: true);
                }
            }
            var count = 0;
            foreach (var item in backup.Entries)
            {
                var current = Select(c, tx, backup.Site, item.Id);
                if (!replace && current is not null && (current.S != 0 || current.Episode != 0) && current.Updated >= item.Updated) continue;
                var entry = current ?? new LibraryEntry { Site = backup.Site, Id = item.Id };
                entry.S = item.S;
                entry.Episode = item.Episode;
                entry.Time = item.Time;
                entry.Duration = item.Duration;
                entry.WatchedEpisodes.UnionWith(item.Watched);
                entry.Updated = Math.Max(now, entry.Updated);
                Upsert(c, tx, entry, dirty: true, bumpRev: true);
                if (item.Name is not null)
                {
                    using var meta = c.CreateCommand();
                    meta.Transaction = tx;
                    meta.CommandText = """
                        UPDATE library SET name = $name, cover = COALESCE($cover, cover), format = COALESCE($format, format),
                          total = COALESCE($total, total), year = COALESCE($year, year)
                        WHERE site = $site AND id = $id
                        """;
                    meta.Parameters.AddWithValue("$site", (int)backup.Site);
                    meta.Parameters.AddWithValue("$id", item.Id);
                    meta.Parameters.AddWithValue("$name", item.Name);
                    meta.Parameters.AddWithValue("$cover", (object?)item.Cover ?? DBNull.Value);
                    meta.Parameters.AddWithValue("$format", (object?)item.Format ?? DBNull.Value);
                    meta.Parameters.AddWithValue("$total", (object?)item.Total ?? DBNull.Value);
                    meta.Parameters.AddWithValue("$year", (object?)item.Year ?? DBNull.Value);
                    meta.ExecuteNonQuery();
                }
                count++;
            }
            tx.Commit();
            return count;
        }, ct).ConfigureAwait(false);
        if (restored > 0 || replace) Changed?.Invoke(backup.Site);
        return restored;
    }

    /// <summary>Forgets everything stored on this PC (used when signing out with "remove from this PC").</summary>
    public async Task ClearAsync(CancellationToken ct = default)
    {
        await db.RunAsync(c =>
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DELETE FROM library";
            cmd.ExecuteNonQuery();
        }, ct).ConfigureAwait(false);
        foreach (var site in Enum.GetValues<Site>()) Changed?.Invoke(site);
    }

    // ---------- sync support ----------

    public Task<int> DirtyCountAsync(Site site, CancellationToken ct = default)
        => db.RunAsync(c =>
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM library WHERE site = $site AND dirty = 1";
            cmd.Parameters.AddWithValue("$site", (int)site);
            return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }, ct);

    /// <summary>Up to <paramref name="limit"/> rows waiting to be uploaded, with their edit counts.</summary>
    public Task<List<PendingRow>> PendingAsync(Site site, int limit, CancellationToken ct = default)
        => db.RunAsync(c =>
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT {Columns}, rev FROM library WHERE site = $site AND dirty = 1 ORDER BY u LIMIT $limit";
            cmd.Parameters.AddWithValue("$site", (int)site);
            cmd.Parameters.AddWithValue("$limit", limit);
            using var r = cmd.ExecuteReader();
            var list = new List<PendingRow>();
            while (r.Read()) list.Add(new PendingRow(ToRow(Read(r)), r.GetInt64(r.FieldCount - 1)));
            return list;
        }, ct);

    /// <summary>
    /// Applies the server's reply to an upload. Rows edited again while the request was in flight
    /// (their rev moved on) stay marked for upload and keep the local values.
    /// </summary>
    public async Task<int> CompleteUploadAsync(Site site, IReadOnlyList<PendingRow> sent, IReadOnlyList<LibraryRow> reply, CancellationToken ct = default)
    {
        var changed = 0;
        await db.RunAsync(c =>
        {
            using var tx = c.BeginTransaction();
            var revs = sent.ToDictionary(p => p.Row.A, p => p.Rev, StringComparer.Ordinal);
            var stillSame = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (id, rev) in revs)
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE library SET dirty = 0 WHERE site = $site AND id = $id AND rev = $rev";
                cmd.Parameters.AddWithValue("$site", (int)site);
                cmd.Parameters.AddWithValue("$id", id);
                cmd.Parameters.AddWithValue("$rev", rev);
                if (cmd.ExecuteNonQuery() > 0) stillSame.Add(id);
            }
            foreach (var row in reply)
                if (stillSame.Contains(row.A) && Adopt(c, tx, site, row)) changed++;
            tx.Commit();
        }, ct).ConfigureAwait(false);
        if (changed > 0) Changed?.Invoke(site);
        return changed;
    }

    /// <summary>
    /// Merges the full server library after a download. Local rows that are newer, hold watched
    /// episodes the server lacks, or exist only here are marked for upload.
    /// </summary>
    public async Task<int> MergeDownloadAsync(Site site, IReadOnlyList<LibraryRow> rows, CancellationToken ct = default)
    {
        var changed = 0;
        await db.RunAsync(c =>
        {
            using var tx = c.BeginTransaction();
            var onServer = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in rows)
            {
                if (string.IsNullOrEmpty(row.A)) continue;
                onServer.Add(row.A);
                var local = Select(c, tx, site, row.A);
                if (local is not null && (local.Updated > row.U || !local.WatchedEpisodes.IsSubsetOf(Watched.Decode(row.W))))
                    SetDirty(c, tx, site, row.A);
                if (Adopt(c, tx, site, row)) changed++;
            }
            using (var cmd = c.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT id FROM library WHERE site = $site AND dirty = 0";
                cmd.Parameters.AddWithValue("$site", (int)site);
                var localOnly = new List<string>();
                using (var r = cmd.ExecuteReader())
                    while (r.Read()) if (!onServer.Contains(r.GetString(0))) localOnly.Add(r.GetString(0));
                foreach (var id in localOnly) SetDirty(c, tx, site, id);
            }
            tx.Commit();
        }, ct).ConfigureAwait(false);
        if (changed > 0) Changed?.Invoke(site);
        return changed;
    }

    /// <summary>Takes a server row in, the way the website does (store.js adoptRow).</summary>
    private static bool Adopt(SqliteConnection c, SqliteTransaction tx, Site site, LibraryRow row)
    {
        var local = Select(c, tx, site, row.A);
        var serverWatched = Watched.Decode(row.W);
        if (local is not null && local.Updated > row.U)
        {
            // Ours is newer: keep it, but never lose episodes watched elsewhere.
            if (serverWatched.IsSubsetOf(local.WatchedEpisodes)) return false;
            local.WatchedEpisodes.UnionWith(serverWatched);
            Upsert(c, tx, local, dirty: null, bumpRev: false);
            return true;
        }
        if (row.Deleted)
        {
            if (local is null) return false;
            using var del = c.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM library WHERE site = $site AND id = $id";
            del.Parameters.AddWithValue("$site", (int)site);
            del.Parameters.AddWithValue("$id", row.A);
            del.ExecuteNonQuery();
            return true;
        }
        var entry = local ?? new LibraryEntry { Site = site, Id = row.A };
        var before = local is null ? "" : $"{local.S},{local.Episode},{local.Time},{local.WatchedEpisodes.Count}";
        entry.S = row.S;
        entry.Episode = row.Ep;
        entry.Time = row.T;
        entry.Duration = row.D;
        entry.WatchedEpisodes.UnionWith(serverWatched);
        entry.Updated = row.U;
        Upsert(c, tx, entry, dirty: null, bumpRev: false);
        return $"{entry.S},{entry.Episode},{entry.Time},{entry.WatchedEpisodes.Count}" != before;
    }

    public static LibraryRow ToRow(LibraryEntry e) => new()
    {
        A = e.Id, S = e.S, Ep = e.Episode, T = e.Time, D = e.Duration, W = Watched.Encode(e.WatchedEpisodes), U = e.Updated,
    };

    // ---------- small settings (kv) ----------

    public Task<string?> GetValueAsync(string key, CancellationToken ct = default)
        => db.RunAsync(c =>
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT value FROM kv WHERE key = $key";
            cmd.Parameters.AddWithValue("$key", key);
            return cmd.ExecuteScalar() as string;
        }, ct);

    public Task SetValueAsync(string key, string? value, CancellationToken ct = default)
        => db.RunAsync(c =>
        {
            using var cmd = c.CreateCommand();
            if (value is null)
            {
                cmd.CommandText = "DELETE FROM kv WHERE key = $key";
            }
            else
            {
                cmd.CommandText = "INSERT INTO kv (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value";
                cmd.Parameters.AddWithValue("$value", value);
            }
            cmd.Parameters.AddWithValue("$key", key);
            cmd.ExecuteNonQuery();
        }, ct);

    // ---------- SQL helpers ----------

    private const string Columns = "site, id, s, ep, t, d, w, u, name, cover, format, total, year";

    private static LibraryEntry Read(SqliteDataReader r) => new()
    {
        Site = (Site)r.GetInt32(0),
        Id = r.GetString(1),
        S = r.GetInt32(2),
        Episode = r.GetInt32(3),
        Time = r.GetInt32(4),
        Duration = r.GetInt32(5),
        WatchedEpisodes = Watched.Decode(r.IsDBNull(6) ? null : r.GetString(6)),
        Updated = r.GetInt64(7),
        Name = r.IsDBNull(8) ? null : r.GetString(8),
        Cover = r.IsDBNull(9) ? null : r.GetString(9),
        Format = r.IsDBNull(10) ? null : r.GetString(10),
        TotalEpisodes = r.IsDBNull(11) ? null : r.GetInt32(11),
        Year = r.IsDBNull(12) ? null : r.GetInt32(12),
    };

    private static LibraryEntry? Select(SqliteConnection c, SqliteTransaction tx, Site site, string id)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"SELECT {Columns} FROM library WHERE site = $site AND id = $id";
        cmd.Parameters.AddWithValue("$site", (int)site);
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        return r.Read() ? Read(r) : null;
    }

    private static void SetDirty(SqliteConnection c, SqliteTransaction tx, Site site, string id)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE library SET dirty = 1 WHERE site = $site AND id = $id";
        cmd.Parameters.AddWithValue("$site", (int)site);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <param name="dirty">true/false sets the upload mark; null leaves it as it is.</param>
    private static void Upsert(SqliteConnection c, SqliteTransaction tx, LibraryEntry e, bool? dirty, bool bumpRev)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO library (site, id, s, ep, t, d, w, u, dirty, rev)
            VALUES ($site, $id, $s, $ep, $t, $d, $w, $u, COALESCE($dirty, 0), $rev)
            ON CONFLICT (site, id) DO UPDATE SET
              s = excluded.s, ep = excluded.ep, t = excluded.t, d = excluded.d, w = excluded.w, u = excluded.u,
              dirty = COALESCE($dirty, library.dirty),
              rev = library.rev + $rev
            """;
        cmd.Parameters.AddWithValue("$site", (int)e.Site);
        cmd.Parameters.AddWithValue("$id", e.Id);
        cmd.Parameters.AddWithValue("$s", e.S);
        cmd.Parameters.AddWithValue("$ep", e.Episode);
        cmd.Parameters.AddWithValue("$t", e.Time);
        cmd.Parameters.AddWithValue("$d", e.Duration);
        cmd.Parameters.AddWithValue("$w", (object?)Watched.Encode(e.WatchedEpisodes) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$u", e.Updated);
        cmd.Parameters.AddWithValue("$dirty", dirty is null ? DBNull.Value : dirty.Value ? 1 : 0);
        cmd.Parameters.AddWithValue("$rev", bumpRev ? 1 : 0);
        cmd.ExecuteNonQuery();
    }
}
