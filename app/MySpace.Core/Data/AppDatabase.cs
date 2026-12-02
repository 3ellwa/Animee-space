using Microsoft.Data.Sqlite;

namespace MySpace.Core.Data;

/// <summary>
/// The app's one SQLite file (cache now; library, progress and settings later). All work runs on a
/// background thread behind one lock, so the UI thread never waits on disk.
/// </summary>
public sealed class AppDatabase : IAsyncDisposable
{
    private const int SchemaVersion = 1;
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
