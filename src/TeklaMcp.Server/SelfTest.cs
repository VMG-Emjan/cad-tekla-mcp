using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using TeklaMcp.Core.Protocol;
using TeklaMcp.Server.Bridge;
using TeklaMcp.Server.Tekla;

namespace TeklaMcp.Server;

/// <summary>
/// "TeklaMcp.Server.exe --selftest": diagnostics without an MCP client. Starts the real bridge over the named pipe,
/// sends ping and status (read-only), and prints what it found. Works with or without Tekla running.
/// </summary>
public static class SelfTest
{
    public const string Flag = "--selftest";

    public static async Task<int> RunAsync(TextWriter output)
    {
        var options = BridgeOptions.FromEnvironment();
        output.WriteLine("Bridge: " + options.BridgePath + (File.Exists(options.BridgePath) ? "" : "  (MISSING)"));
        IReadOnlyList<TeklaProcess> processes = new TeklaProcessProbe().Find();
        output.WriteLine("Tekla processes: " + (processes.Count == 0 ? "none" : string.Join(", ", processes.Select(p => p.Pid + (p.Responding ? "" : " (not responding)") + " " + p.ModelFromTitle))));

        await using var client = new BridgeClient(new ProcessBridgeConnectionFactory(options, NullLoggerFactory.Instance), NullLogger<BridgeClient>.Instance);
        try
        {
            JsonElement ping = await client.CallAsync(BridgeMethods.Ping, null, TimeSpan.FromSeconds(30), null, CancellationToken.None).ConfigureAwait(false);
            output.WriteLine("Bridge ping: OK (pid " + ping.GetProperty("pid").GetInt32() + ")");
            if (processes.Count == 1 && processes[0].Responding)
            {
                JsonElement status = await client.CallAsync(BridgeMethods.Status, new { }, TimeSpan.FromSeconds(60), null, CancellationToken.None).ConfigureAwait(false);
                output.WriteLine("Tekla status: " + status.GetRawText());
            }
            else
            {
                output.WriteLine("Tekla status: skipped (" + (processes.Count == 0 ? "Tekla not running" : processes.Count > 1 ? "several Tekla" : "Tekla busy") + ")");
            }

            output.WriteLine("SELFTEST OK");
            return 0;
        }
        catch (BridgeCallException ex)
        {
            output.WriteLine("SELFTEST FAILED: " + ex.Code + ": " + ex.Message);
            return 1;
        }
    }
}
