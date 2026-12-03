using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using TeklaMcp.Core.Protocol;
using TeklaMcp.Server.Bridge;

namespace TeklaMcp.Tests.Server;

/// <summary>Real child process + named pipe, using the fake bridge exe instead of the Tekla bridge.</summary>
public class ProcessBridgeTests
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    private static string FakeBridgePath => Path.Combine(AppContext.BaseDirectory, "TeklaMcp.FakeBridge.exe");

    private static BridgeClient Client(string? path = null, int graceMs = 2000) =>
        new(new ProcessBridgeConnectionFactory(new BridgeOptions { BridgePath = path ?? FakeBridgePath }, NullLoggerFactory.Instance),
            NullLogger<BridgeClient>.Instance, TimeSpan.FromMilliseconds(graceMs));

    [Fact]
    public async Task Ping_over_named_pipe()
    {
        Assert.True(File.Exists(FakeBridgePath), "fake bridge not built: " + FakeBridgePath);
        await using BridgeClient client = Client();
        JsonElement result = await client.CallAsync("ping", null, Long, null, CancellationToken.None);
        Assert.True(result.GetProperty("pong").GetBoolean());
        Assert.Equal(client.BridgeProcessId, result.GetProperty("pid").GetInt32());
    }

    [Fact]
    public async Task Stdout_noise_does_not_corrupt_the_protocol()
    {
        await using BridgeClient client = Client();
        JsonElement result = await client.CallAsync("noise", null, Long, null, CancellationToken.None);
        Assert.True(result.GetProperty("ok").GetBoolean());
        JsonElement echo = await client.CallAsync("echo", new { text = "Çalışma İŞ" }, Long, null, CancellationToken.None);
        Assert.Equal("Çalışma İŞ", echo.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Progress_and_errors_cross_the_pipe()
    {
        await using BridgeClient client = Client();
        var progress = new SyncProgress<BridgeProgress>();
        JsonElement result = await client.CallAsync("progress", new { n = 3 }, Long, progress, CancellationToken.None);
        Assert.Equal(3, result.GetProperty("done").GetInt32());
        Assert.Equal(3, progress.Values.Count);
        var ex = await Assert.ThrowsAsync<BridgeCallException>(() => client.CallAsync("fail", null, Long, null, CancellationToken.None));
        Assert.Equal(ErrorCodes.TeklaApiFailed, ex.Code);
        Assert.Equal("test", ex.Details!.Value.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Timeout_stops_a_cooperative_bridge_without_killing_it()
    {
        await using BridgeClient client = Client();
        await client.CallAsync("ping", null, Long, null, CancellationToken.None);
        int pid = client.BridgeProcessId!.Value;
        var ex = await Assert.ThrowsAsync<BridgeCallException>(() => client.CallAsync("sleep", new { ms = 20000 }, TimeSpan.FromSeconds(1), null, CancellationToken.None));
        Assert.Equal(ErrorCodes.Timeout, ex.Code);
        Assert.Contains("stopped cleanly", ex.Message);
        JsonElement again = await client.CallAsync("ping", null, Long, null, CancellationToken.None);
        Assert.Equal(pid, again.GetProperty("pid").GetInt32());
    }

    [Fact]
    public async Task Batch_timeout_returns_the_partial_result()
    {
        await using BridgeClient client = Client();
        // Connect first with a generous limit: under parallel test load starting the process can take over 1 s.
        await client.CallAsync("ping", null, Long, null, CancellationToken.None);
        // Each item takes 1.5 s but the idle limit is 1 s: the bridge is asked to stop and reports what it did.
        JsonElement result = await client.CallAsync("batch", new { n = 10, ms = 1500 }, TimeSpan.FromSeconds(1), null, CancellationToken.None);
        Assert.True(result.GetProperty("stopped").GetBoolean());
        Assert.InRange(result.GetProperty("done").GetInt32(), 1, 2);
    }

    [Fact]
    public async Task Stubborn_bridge_is_killed_after_the_grace_period()
    {
        await using BridgeClient client = Client(graceMs: 500);
        await client.CallAsync("ping", null, Long, null, CancellationToken.None);
        int pid = client.BridgeProcessId!.Value;
        var ex = await Assert.ThrowsAsync<BridgeCallException>(() => client.CallAsync("stubborn", new { ms = 20000 }, TimeSpan.FromSeconds(1), null, CancellationToken.None));
        Assert.Equal(ErrorCodes.Timeout, ex.Code);
        Assert.Contains("restarted", ex.Message);
        Assert.True(HasExited(pid));
        JsonElement again = await client.CallAsync("ping", null, Long, null, CancellationToken.None);
        Assert.NotEqual(pid, again.GetProperty("pid").GetInt32());
    }

    [Fact]
    public async Task Crash_is_reported_and_recovered()
    {
        await using BridgeClient client = Client();
        var ex = await Assert.ThrowsAsync<BridgeCallException>(() => client.CallAsync("crash", null, Long, null, CancellationToken.None));
        Assert.Equal(ErrorCodes.BridgeFailed, ex.Code);
        JsonElement result = await client.CallAsync("ping", null, Long, null, CancellationToken.None);
        Assert.True(result.GetProperty("pong").GetBoolean());
    }

    [Fact]
    public async Task Missing_bridge_executable_is_reported()
    {
        await using BridgeClient client = Client(@"C:\does\not\exist\TeklaMcp.Bridge.exe");
        var ex = await Assert.ThrowsAsync<BridgeCallException>(() => client.CallAsync("ping", null, Long, null, CancellationToken.None));
        Assert.Equal(ErrorCodes.BridgeFailed, ex.Code);
        Assert.Contains("not found", ex.Message);
    }

    [Fact]
    public async Task Dispose_stops_the_bridge()
    {
        int pid;
        await using (BridgeClient client = Client())
        {
            await client.CallAsync("ping", null, Long, null, CancellationToken.None);
            pid = client.BridgeProcessId!.Value;
        }

        Assert.True(HasExited(pid));
    }

    private static bool HasExited(int pid)
    {
        try
        {
            using Process p = Process.GetProcessById(pid);
            return p.WaitForExit(5000);
        }
        catch (ArgumentException)
        {
            return true;
        }
    }
}
