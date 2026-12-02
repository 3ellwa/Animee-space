using Microsoft.Data.Sqlite;

namespace MySpace.Core.Data;

/// <summary>
/// The app's one SQLite file: response cache, library and progress, small settings. All work runs on a
/// background thread behind one lock, so the UI thread never waits on disk.
/// </summary>
public sealed class AppDatabase : IAsyncDisposable
{
    private const int SchemaVersion = 2;
    private readonly SqliteConnection _connection;
    private readonly SemaphoreSlim _lock = new(1, 1);

    private AppDatabase(SqliteConnection connection) => _connection = connection;

    public string Path { get; private init; } = "";

    public static async Task<AppDatabase> OpenAsync(string path, CancellationToken ct = default)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
        }.ToString());
        var db = new AppDatabase(connection) { Path = path };
        await Task.Run(() =>
        {
            connection.Open();
            db.Execute("PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA foreign_keys = ON;");
            db.Migrate();
        }, ct).ConfigureAwait(false);
        return db;
    }

    /// <summary>In-memory database for tests.</summary>
    public static async Task<AppDatabase> OpenInMemoryAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        var db = new AppDatabase(connection) { Path = ":memory:" };
        await Task.Run(() => { connection.Open(); db.Migrate(); }).ConfigureAwait(false);
        return db;
    }

    private void Migrate()
    {
        var version = Convert.ToInt32(Scalar("PRAGMA user_version;"));
        if (version < 1)
        {
            Execute("""
                CREATE TABLE IF NOT EXISTS http_cache (
                  key TEXT PRIMARY KEY,
                  body TEXT NOT NULL,
                  fetched_ms INTEGER NOT NULL
                );
                CREATE INDEX IF NOT EXISTS http_cache_fetched ON http_cache (fetched_ms);
                """);
        }
        if (version < 2)
        {
            // Library: one row per title per site, in the sites' own packed format (see LibraryEntry),
            // plus what the app shows offline. rev counts local edits so a sync reply never
            // overwrites a change made while the request was in flight.
            Execute("""
                CREATE TABLE IF NOT EXISTS library (
                  site INTEGER NOT NULL,
                  id TEXT NOT NULL,
                  s INTEGER NOT NULL DEFAULT 0,
                  ep INTEGER NOT NULL DEFAULT 0,
                  t INTEGER NOT NULL DEFAULT 0,
                  d INTEGER NOT NULL DEFAULT 0,
                  w TEXT,
                  u INTEGER NOT NULL DEFAULT 0,
                  dirty INTEGER NOT NULL DEFAULT 0,
                  rev INTEGER NOT NULL DEFAULT 0,
                  name TEXT, cover TEXT, format TEXT, total INTEGER, year INTEGER,
                  PRIMARY KEY (site, id)
                );
                CREATE INDEX IF NOT EXISTS library_dirty ON library (site, dirty);
                CREATE TABLE IF NOT EXISTS kv (
                  key TEXT PRIMARY KEY,
                  value TEXT NOT NULL
                );
                """);
        }
        if (version != SchemaVersion) Execute($"PRAGMA user_version = {SchemaVersion};");
    }

    /// <summary>Runs <paramref name="work"/> on a background thread with exclusive use of the connection.</summary>
    public async Task<T> RunAsync<T>(Func<SqliteConnection, T> work, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try { return await Task.Run(() => work(_connection), ct).ConfigureAwait(false); }
        finally { _lock.Release(); }
    }

    public Task RunAsync(Action<SqliteConnection> work, CancellationToken ct = default)
        => RunAsync(c => { work(c); return true; }, ct);

    private void Execute(string sql)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private object? Scalar(string sql)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    public async ValueTask DisposeAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try { await _connection.DisposeAsync().ConfigureAwait(false); }
        finally { _lock.Release(); _lock.Dispose(); }
    }
}
