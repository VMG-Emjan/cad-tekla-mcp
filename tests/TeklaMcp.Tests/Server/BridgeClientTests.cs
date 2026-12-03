using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using TeklaMcp.Core.Protocol;
using TeklaMcp.Server.Bridge;

namespace TeklaMcp.Tests.Server;

/// <summary>
/// In-memory bridge: a script decides which lines answer each request (including "cancel" requests).
/// A line "DELAY:ms" pauses the answer stream; a null script result closes the connection.
/// </summary>
internal sealed class ScriptedConnection(Func<BridgeRequest, IEnumerable<string>?> script) : IBridgeConnection
{
    private readonly Channel<string?> _lines = Channel.CreateUnbounded<string?>();

    public bool Disposed { get; private set; }

    public List<BridgeRequest> Requests { get; } = [];

    public int? ProcessId => 1234;

    public bool IsAlive => !Disposed;

    public Task SendLineAsync(string line, CancellationToken ct)
    {
        var request = JsonSerializer.Deserialize<BridgeRequest>(line, Json.Options)!;
        lock (Requests)
        {
            Requests.Add(request);
        }

        IEnumerable<string>? answers = script(request);
        if (answers == null)
        {
            _lines.Writer.TryComplete();
            return Task.CompletedTask;
        }

        _ = Task.Run(async () =>
        {
            foreach (string a in answers)
            {
                if (a.StartsWith("DELAY:", StringComparison.Ordinal))
                {
                    await Task.Delay(int.Parse(a[6..]));
                }
                else
                {
                    _lines.Writer.TryWrite(a);
                }
            }
        });
        return Task.CompletedTask;
    }

    public async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        try
        {
            return await _lines.Reader.ReadAsync(ct);
        }
        catch (ChannelClosedException)
        {
            return null;
        }
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }

    public static string Ok(long id, object result) => Json.Serialize(BridgeMessage.Success(id, Json.ToElement(result)));

    public static string Fail(long id, string code) => Json.Serialize(BridgeMessage.Failure(id, code, "failed: " + code));

    public static string Progress(long id, int done, int total) => Json.Serialize(BridgeMessage.ProgressOf(id, done, total, "p" + done));

    public static long CancelTarget(BridgeRequest r) => r.Params!.Value.GetProperty("id").GetInt64();
}

internal sealed class ScriptedFactory(Func<int, BridgeRequest, IEnumerable<string>?> script) : IBridgeConnectionFactory
{
    public List<ScriptedConnection> Connections { get; } = [];

    public Task<IBridgeConnection> ConnectAsync(CancellationToken ct)
    {
        int index = Connections.Count;
        var c = new ScriptedConnection(r => script(index, r));
        Connections.Add(c);
        return Task.FromResult<IBridgeConnection>(c);
    }
}

internal sealed class SyncProgress<T> : IProgress<T>
{
    public List<T> Values { get; } = [];

    public void Report(T value)
    {
        lock (Values)
        {
            Values.Add(value);
        }
    }
}

public class BridgeClientTests
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(10);

    private static BridgeClient Client(ScriptedFactory f, int graceMs = 300) =>
        new(f, NullLogger<BridgeClient>.Instance, TimeSpan.FromMilliseconds(graceMs));

    [Fact]
    public async Task Returns_the_result_and_forwards_progress()
    {
        var f = new ScriptedFactory((_, r) => [ScriptedConnection.Progress(r.Id, 0, 2), ScriptedConnection.Progress(r.Id, 1, 2), ScriptedConnection.Ok(r.Id, new { v = 42 })]);
        await using var client = Client(f);
        var progress = new SyncProgress<BridgeProgress>();
        JsonElement result = await client.CallAsync("x", new { a = 1 }, Long, progress, CancellationToken.None);
        Assert.Equal(42, result.GetProperty("v").GetInt32());
        Assert.Equal([0, 1], progress.Values.Select(p => p.Done));
        Assert.Equal(1234, client.BridgeProcessId);
        Assert.Null(client.CurrentOperation);
    }

    [Fact]
    public async Task Ignores_lines_for_other_requests_and_garbage()
    {
        var f = new ScriptedFactory((_, r) => ["Progress: 1.00%", ScriptedConnection.Ok(r.Id + 100, new { wrong = true }), ScriptedConnection.Ok(r.Id, new { right = true })]);
        await using var client = Client(f);
        JsonElement result = await client.CallAsync("x", null, Long, null, CancellationToken.None);
        Assert.True(result.GetProperty("right").GetBoolean());
    }

    [Fact]
    public async Task Maps_bridge_errors_and_keeps_the_connection()
    {
        var f = new ScriptedFactory((_, r) => [r.Method == "bad" ? ScriptedConnection.Fail(r.Id, ErrorCodes.NotFound) : ScriptedConnection.Ok(r.Id, new { })]);
        await using var client = Client(f);
        var ex = await Assert.ThrowsAsync<BridgeCallException>(() => client.CallAsync("bad", null, Long, null, CancellationToken.None));
        Assert.Equal(ErrorCodes.NotFound, ex.Code);
        await client.CallAsync("good", null, Long, null, CancellationToken.None);
        Assert.Single(f.Connections);
    }

    [Fact]
    public async Task Progress_restarts_the_idle_timeout()
    {
        var f = new ScriptedFactory((_, r) =>
        [
            ScriptedConnection.Progress(r.Id, 0, 3), "DELAY:250", ScriptedConnection.Progress(r.Id, 1, 3), "DELAY:250",
            ScriptedConnection.Progress(r.Id, 2, 3), "DELAY:250", ScriptedConnection.Ok(r.Id, new { done = 3 }),
        ]);
        await using var client = Client(f);
        JsonElement result = await client.CallAsync("batch", null, TimeSpan.FromMilliseconds(600), null, CancellationToken.None);
        Assert.Equal(3, result.GetProperty("done").GetInt32());
    }

    [Fact]
    public async Task Idle_timeout_asks_the_bridge_to_stop_and_returns_its_partial_result()
    {
        var f = new ScriptedFactory((_, r) => r.Method == BridgeMethods.Cancel
            ? [ScriptedConnection.Ok(r.Id, new { cancel_requested = true }), ScriptedConnection.Ok(ScriptedConnection.CancelTarget(r), new { done = 1, stopped = true })]
            : [ScriptedConnection.Progress(r.Id, 0, 5)]);
        await using var client = Client(f, graceMs: 2000);
        JsonElement result = await client.CallAsync("batch", null, TimeSpan.FromMilliseconds(200), null, CancellationToken.None);
        Assert.True(result.GetProperty("stopped").GetBoolean());
        Assert.Single(f.Connections);
        Assert.False(f.Connections[0].Disposed);
    }

    [Fact]
    public async Task Bridge_that_reports_cancelled_is_kept_and_reported_as_timeout()
    {
        var f = new ScriptedFactory((_, r) => r.Method == BridgeMethods.Cancel
            ? [ScriptedConnection.Fail(ScriptedConnection.CancelTarget(r), ErrorCodes.Cancelled)]
            : []);
        await using var client = Client(f, graceMs: 2000);
        var ex = await Assert.ThrowsAsync<BridgeCallException>(() => client.CallAsync("slow", null, TimeSpan.FromMilliseconds(200), null, CancellationToken.None));
        Assert.Equal(ErrorCodes.Timeout, ex.Code);
        Assert.Contains("stopped cleanly", ex.Message);
        Assert.False(f.Connections[0].Disposed);
    }

    [Fact]
    public async Task Unresponsive_bridge_is_killed_after_the_grace_period()
    {
        var f = new ScriptedFactory((i, r) => i == 0 ? [] : [ScriptedConnection.Ok(r.Id, new { })]);
        await using var client = Client(f);
        var ex = await Assert.ThrowsAsync<BridgeCallException>(() => client.CallAsync("slow", null, TimeSpan.FromMilliseconds(200), null, CancellationToken.None));
        Assert.Equal(ErrorCodes.Timeout, ex.Code);
        Assert.True(f.Connections[0].Disposed);
        Assert.Contains(f.Connections[0].Requests, r => r.Method == BridgeMethods.Cancel);
        await client.CallAsync("again", null, Long, null, CancellationToken.None);
        Assert.Equal(2, f.Connections.Count);
    }

    [Fact]
    public async Task Cancellation_is_reported_as_cancelled()
    {
        var f = new ScriptedFactory((_, _) => []);
        await using var client = Client(f);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var ex = await Assert.ThrowsAsync<BridgeCallException>(() => client.CallAsync("slow", null, Long, null, cts.Token));
        Assert.Equal(ErrorCodes.Cancelled, ex.Code);
        Assert.True(f.Connections[0].Disposed);
    }

    [Fact]
    public async Task Second_call_while_busy_fails_fast()
    {
        var f = new ScriptedFactory((_, _) => []);
        await using var client = Client(f);
        using var cts = new CancellationTokenSource();
        Task first = client.CallAsync("long_job", null, Long, null, cts.Token);
        await Task.Delay(100);
        Assert.Equal("long_job", client.CurrentOperation?.Method);
        var ex = await Assert.ThrowsAsync<BridgeCallException>(() => client.CallAsync("other", null, Long, null, CancellationToken.None));
        Assert.Equal(ErrorCodes.Busy, ex.Code);
        Assert.Contains("long_job", ex.Message);
        cts.Cancel();
        await Assert.ThrowsAsync<BridgeCallException>(() => first);
        Assert.Null(client.CurrentOperation);
    }

    [Fact]
    public async Task Closed_connection_is_bridge_failed()
    {
        var f = new ScriptedFactory((i, r) => i == 0 ? null : [ScriptedConnection.Ok(r.Id, new { })]);
        await using var client = Client(f);
        var ex = await Assert.ThrowsAsync<BridgeCallException>(() => client.CallAsync("x", null, Long, null, CancellationToken.None));
        Assert.Equal(ErrorCodes.BridgeFailed, ex.Code);
        await client.CallAsync("x", null, Long, null, CancellationToken.None);
        Assert.Equal(2, f.Connections.Count);
    }

    [Fact]
    public async Task Protocol_error_without_id_fails_the_call_immediately()
    {
        var f = new ScriptedFactory((_, _) => [Json.Serialize(BridgeMessage.Failure(0, ErrorCodes.ProtocolError, "Unreadable request line"))]);
        await using var client = Client(f);
        var ex = await Assert.ThrowsAsync<BridgeCallException>(() => client.CallAsync("x", null, Long, null, CancellationToken.None));
        Assert.Equal(ErrorCodes.ProtocolError, ex.Code);
        Assert.True(f.Connections[0].Disposed);
    }

    [Fact]
    public async Task Not_connected_is_retried_once_with_a_fresh_bridge()
    {
        var f = new ScriptedFactory((i, r) => [i == 0 ? ScriptedConnection.Fail(r.Id, ErrorCodes.TeklaNotConnected) : ScriptedConnection.Ok(r.Id, new { ok = 1 })]);
        await using var client = Client(f);
        JsonElement result = await client.CallAsync("x", null, Long, null, CancellationToken.None);
        Assert.Equal(1, result.GetProperty("ok").GetInt32());
        Assert.Equal(2, f.Connections.Count);
        Assert.True(f.Connections[0].Disposed);
    }

    [Fact]
    public async Task Not_connected_twice_is_returned()
    {
        var f = new ScriptedFactory((_, r) => [ScriptedConnection.Fail(r.Id, ErrorCodes.TeklaNotConnected)]);
        await using var client = Client(f);
        var ex = await Assert.ThrowsAsync<BridgeCallException>(() => client.CallAsync("x", null, Long, null, CancellationToken.None));
        Assert.Equal(ErrorCodes.TeklaNotConnected, ex.Code);
        Assert.Equal(2, f.Connections.Count);
    }
}
