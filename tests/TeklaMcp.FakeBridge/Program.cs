using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using TeklaMcp.Core.Protocol;

// Fake bridge for tests: connects to the pipe like the real bridge and answers scripted methods.
//   ping                → {pong:true,pid}
//   echo                → returns params
//   sleep {ms}          → waits (stops early when cancelled → CANCELLED error)
//   stubborn {ms}       → waits and ignores cancellation (forces the server to kill the bridge)
//   batch {n, ms}       → n items with progress, stops between items when cancelled → {done, stopped}
//   progress {n}        → n progress lines, then {done:n}
//   fail / not_connected / crash / noise (stdout garbage, like Tekla's DWG engine)
int i = Array.IndexOf(args, "--pipe");
if (i < 0 || i + 1 >= args.Length)
{
    Console.Error.WriteLine("usage: --pipe NAME");
    return 2;
}

var utf8 = new UTF8Encoding(false);
using var pipe = new NamedPipeClientStream(".", args[i + 1], PipeDirection.InOut, PipeOptions.Asynchronous);
pipe.Connect(10000);
var host = new BridgeHost(new StreamReader(pipe, utf8), new StreamWriter(pipe, utf8), new FakeHandler(), Console.Error.WriteLine);
host.Run();
return 0;

internal sealed class FakeHandler : IBridgeHandler
{
    public object? Handle(string method, JsonElement? parameters, IProgressSink progress, CancellationToken cancellation)
    {
        switch (method)
        {
            case "ping":
                return new { pong = true, pid = Environment.ProcessId };
            case "echo":
                return parameters;
            case "sleep":
                int ms = Int(parameters, "ms");
                if (cancellation.WaitHandle.WaitOne(ms))
                {
                    throw new OperationCanceledException(cancellation);
                }

                return new { slept = ms };
            case "stubborn":
                Thread.Sleep(Int(parameters, "ms"));
                return new { slept = true };
            case "batch":
                int n = Int(parameters, "n");
                for (int k = 0; k < n; k++)
                {
                    if (cancellation.IsCancellationRequested)
                    {
                        return new { done = k, stopped = true };
                    }

                    progress.Report(k, n, "item " + k);
                    Thread.Sleep(Int(parameters, "ms"));
                }

                return new { done = n, stopped = false };
            case "progress":
                int count = Int(parameters, "n");
                for (int k = 0; k < count; k++)
                {
                    progress.Report(k, count, "step " + k);
                }

                return new { done = count };
            case "fail":
                throw new BridgeException(ErrorCodes.TeklaApiFailed, "scripted failure", new { reason = "test" });
            case "not_connected":
                throw new BridgeException(ErrorCodes.TeklaNotConnected, "no tekla");
            case "crash":
                Environment.Exit(3);
                return null;
            case "noise":
                Console.Out.WriteLine("Progress: 12.00%");
                Console.Out.Flush();
                return new { ok = true };
            default:
                throw new BridgeException(ErrorCodes.UnknownMethod, method);
        }
    }

    private static int Int(JsonElement? p, string name) => p?.GetProperty(name).GetInt32() ?? 0;
}
