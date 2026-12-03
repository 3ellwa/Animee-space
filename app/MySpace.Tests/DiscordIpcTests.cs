using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using MySpace.Core.Presence;

namespace MySpace.Tests;

/// <summary>A stand-in for the Discord app's pipe: checks what the app sends, frame by frame.</summary>
public sealed class DiscordIpcTests
{
    private static async Task<(int Op, string Body)> ReadFrameAsync(Stream pipe, CancellationToken ct)
    {
        var header = new byte[8];
        await pipe.ReadExactlyAsync(header, ct);
        var body = new byte[BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4))];
        await pipe.ReadExactlyAsync(body, ct);
        return (BinaryPrimitives.ReadInt32LittleEndian(header), Encoding.UTF8.GetString(body));
    }

    private static async Task SendAsync(Stream pipe, int op, string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var frame = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, op);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), body.Length);
        body.CopyTo(frame, 8);
        await pipe.WriteAsync(frame);
    }

    [Fact]
    public async Task HandshakeActivityPingAndUpdates()
    {
        var prefix = $"myspace-test-{Guid.NewGuid():N}-";
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var server = new NamedPipeServerStream(prefix + "0", PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var log = new List<string>();
        await using var ipc = new DiscordIpc("123", 42, m => { lock (log) log.Add(m); }, prefix, TimeSpan.FromMilliseconds(200));

        // Set before connecting: sent once Discord says it's ready.
        _ = ipc.SetActivityAsync(new JsonObject { ["details"] = "first" });
        ipc.Start();
        await server.WaitForConnectionAsync(cts.Token);

        var handshake = await ReadFrameAsync(server, cts.Token);
        Assert.Equal(0, handshake.Op);
        Assert.Equal("123", (string)JsonNode.Parse(handshake.Body)!["client_id"]!);

        await SendAsync(server, 1, """{"cmd":"DISPATCH","evt":"READY","data":{"v":1}}""");
        var first = await ReadFrameAsync(server, cts.Token);
        Assert.Equal(1, first.Op);
        var message = JsonNode.Parse(first.Body)!;
        Assert.Equal("SET_ACTIVITY", (string)message["cmd"]!);
        Assert.Equal(42, (int)message["args"]!["pid"]!);
        Assert.Equal("first", (string)message["args"]!["activity"]!["details"]!);

        // Discord pings and, before reading the answer, writes something else: no deadlock.
        await SendAsync(server, 3, "\"ping-1\"");
        var other = SendAsync(server, 1, """{"cmd":"SET_ACTIVITY","data":{},"nonce":"x"}""");
        var pong = await ReadFrameAsync(server, cts.Token);
        Assert.Equal((4, "\"ping-1\""), pong);
        await other;

        // The pipe has no buffer: a write finishes only once this side reads it.
        var sending = ipc.SetActivityAsync(new JsonObject { ["details"] = "second" });
        var second = await ReadFrameAsync(server, cts.Token);
        await sending;
        Assert.Equal("second", (string)JsonNode.Parse(second.Body)!["args"]!["activity"]!["details"]!);

        sending = ipc.SetActivityAsync(null);
        var cleared = JsonNode.Parse((await ReadFrameAsync(server, cts.Token)).Body)!;
        await sending;
        Assert.Null(cleared["args"]!["activity"]);
    }
}
