using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

namespace MySpace.Core.Presence;

/// <summary>
/// Talks to the Discord desktop app on this PC over its local pipe (\\.\pipe\discord-ipc-0…9),
/// the way @xhayper/discord-rpc does for the old desktop app: frames are an opcode and a length
/// (4 bytes each, little-endian) followed by JSON. Nothing goes over the network from here.
/// When Discord isn't running it tries again every 20 seconds; the latest activity is sent once
/// it connects. Pings are answered so Discord keeps the connection.
/// </summary>
public sealed class DiscordIpc : IAsyncDisposable
{
    private const int Handshake = 0, Frame = 1, Close = 2, Ping = 3, Pong = 4;
    private static readonly TimeSpan RetryEvery = TimeSpan.FromSeconds(20);

    private readonly string _clientId;
    private readonly string _pipePrefix;
    private readonly TimeSpan _retryEvery;
    private readonly int _pid;
    private readonly Action<string> _log;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private NamedPipeClientStream? _pipe;
    private bool _ready;
    private bool _loggedUnavailable;
    private JsonObject? _pending;     // the latest activity to show (null = clear)
    private bool _hasPending;
    private Task? _loop;

    public DiscordIpc(string clientId, int pid, Action<string> log, string pipePrefix = "discord-ipc-", TimeSpan? retryEvery = null)
    {
        _clientId = clientId;
        _pipePrefix = pipePrefix;
        _retryEvery = retryEvery ?? RetryEvery;
        _pid = pid;
        _log = log;
    }

    public bool IsConnected => _ready;

    public void Start()
    {
        lock (_gate) _loop ??= Task.Run(() => RunAsync(_stop.Token));
    }

    /// <summary>Shows this activity (or clears it with null) now if connected, otherwise once Discord is up.</summary>
    public Task SetActivityAsync(JsonObject? activity)
    {
        lock (_gate) { _pending = activity; _hasPending = true; }
        return FlushAsync();
    }

    private async Task FlushAsync()
    {
        JsonObject? activity;
        lock (_gate)
        {
            if (!_ready || !_hasPending) return;
            activity = _pending;
            _hasPending = false;
        }
        var args = new JsonObject { ["pid"] = _pid };
        if (activity is not null) args["activity"] = activity.DeepClone();
        var message = new JsonObject { ["cmd"] = "SET_ACTIVITY", ["args"] = args, ["nonce"] = Guid.NewGuid().ToString() };
        try { await SendAsync(Frame, message.ToJsonString()).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Discord closed meanwhile: keep it for the next connection.
            lock (_gate) { if (!_hasPending) { _pending = activity; _hasPending = true; } }
            Drop();
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (await ConnectAsync(ct).ConfigureAwait(false))
                {
                    await SendAsync(Handshake, new JsonObject { ["v"] = 1, ["client_id"] = _clientId }.ToJsonString()).ConfigureAwait(false);
                    await ReadAsync(ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception error)
            {
                // Logged, then retried: a broken Discord connection must never take the app down.
                _log($"discord: connection ended ({error.GetType().Name}: {error.Message})");
            }
            Drop();
            try { await Task.Delay(_retryEvery, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task<bool> ConnectAsync(CancellationToken ct)
    {
        for (var i = 0; i < 10; i++)
        {
            var pipe = new NamedPipeClientStream(".", $"{_pipePrefix}{i}", PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(200, ct).ConfigureAwait(false);
                _pipe = pipe;
                _loggedUnavailable = false;
                return true;
            }
            catch (Exception error) when (error is TimeoutException or IOException or UnauthorizedAccessException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
            }
        }
        // Normal when Discord isn't open; said once, not every 20 seconds.
        if (!_loggedUnavailable) { _log("discord: not running, will keep checking"); _loggedUnavailable = true; }
        return false;
    }

    private async Task ReadAsync(CancellationToken ct)
    {
        var pipe = _pipe ?? throw new InvalidOperationException("no pipe");
        var header = new byte[8];
        while (!ct.IsCancellationRequested)
        {
            await pipe.ReadExactlyAsync(header, ct).ConfigureAwait(false);
            var op = BinaryPrimitives.ReadInt32LittleEndian(header);
            var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
            if (length is < 0 or > 1 << 20) throw new IOException($"bad frame length {length}");
            var body = new byte[length];
            await pipe.ReadExactlyAsync(body, ct).ConfigureAwait(false);
            var text = Encoding.UTF8.GetString(body);
            switch (op)
            {
                case Ping:
                    // Not awaited: a write waits until Discord reads it, and Discord may be waiting
                    // to write to us; reading must go on meanwhile.
                    _ = ReplyAsync(Pong, text);
                    break;
                case Close:
                    _log($"discord: closed the connection ({Short(text)})");
                    return;
                case Frame:
                    OnFrame(text);
                    break;
            }
        }
    }

    private void OnFrame(string text)
    {
        JsonNode? message;
        try { message = JsonNode.Parse(text); }
        catch (System.Text.Json.JsonException) { _log("discord: unreadable message"); return; }
        var cmd = message?["cmd"]?.GetValue<string>();
        var evt = message?["evt"]?.GetValue<string>();
        if (cmd == "DISPATCH" && evt == "READY")
        {
            _ready = true;
            _log("discord: connected");
            _ = FlushAsync();
        }
        else if (evt == "ERROR")
            _log($"discord: {cmd} refused ({Short(message?["data"]?.ToJsonString())})");
    }

    private async Task ReplyAsync(int op, string json)
    {
        try { await SendAsync(op, json).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _log($"discord: reply not sent ({error.GetType().Name})");
        }
    }

    private async Task SendAsync(int op, string json)
    {
        var pipe = _pipe ?? throw new InvalidOperationException("not connected");
        var body = Encoding.UTF8.GetBytes(json);
        var frame = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, op);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), body.Length);
        body.CopyTo(frame, 8);
        await _write.WaitAsync().ConfigureAwait(false);
        try
        {
            await pipe.WriteAsync(frame).ConfigureAwait(false);
            await pipe.FlushAsync().ConfigureAwait(false);
        }
        finally { _write.Release(); }
    }

    private void Drop()
    {
        _ready = false;
        var pipe = Interlocked.Exchange(ref _pipe, null);
        pipe?.Dispose();
    }

    private static string Short(string? s) => s is null ? "" : s.Length > 200 ? s[..200] : s;

    public async ValueTask DisposeAsync()
    {
        // Clear what was shown before leaving, so a stale "Watching" doesn't stay up.
        if (_ready)
        {
            lock (_gate) { _pending = null; _hasPending = true; }
            try { await FlushAsync().WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
            catch (TimeoutException) { _log("discord: clearing took too long"); }
        }
        _stop.Cancel();
        Drop();
        if (_loop is not null)
        {
            try { await _loop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        _stop.Dispose();
    }
}
