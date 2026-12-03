using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace TeklaMcp.Server.Bridge;

/// <summary>A live line-based connection to one bridge process.</summary>
public interface IBridgeConnection : IAsyncDisposable
{
    int? ProcessId { get; }

    bool IsAlive { get; }

    Task SendLineAsync(string line, CancellationToken ct);

    /// <summary>Next line, or null when the bridge closed the connection. Cancelling never loses data.</summary>
    Task<string?> ReadLineAsync(CancellationToken ct);
}

public interface IBridgeConnectionFactory
{
    Task<IBridgeConnection> ConnectAsync(CancellationToken ct);
}

public sealed class BridgeOptions
{
    /// <summary>Path of TeklaMcp.Bridge.exe (env TEKLA_MCP_BRIDGE, default: bridge\ next to the server).</summary>
    public string BridgePath { get; set; } = Path.Combine(AppContext.BaseDirectory, "bridge", "TeklaMcp.Bridge.exe");

    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(20);

    public static BridgeOptions FromEnvironment()
    {
        var o = new BridgeOptions();
        string? path = Environment.GetEnvironmentVariable("TEKLA_MCP_BRIDGE");
        if (!string.IsNullOrWhiteSpace(path))
        {
            o.BridgePath = path.Trim().Trim('"');
        }

        return o;
    }
}

/// <summary>
/// Starts TeklaMcp.Bridge.exe and talks to it over a per-process named pipe that only the current Windows user can
/// open (CurrentUserOnly, one instance, client pid verified). The pipe (not stdout) carries the protocol because
/// Tekla's DWG engine writes to stdout; the bridge's stdout/stderr go to the log. The bridge is put in a job object so
/// it dies with the server even if the server is killed.
/// </summary>
public sealed class ProcessBridgeConnectionFactory(BridgeOptions options, ILoggerFactory loggerFactory) : IBridgeConnectionFactory
{
    private readonly ILogger _log = loggerFactory.CreateLogger("bridge");

    public async Task<IBridgeConnection> ConnectAsync(CancellationToken ct)
    {
        if (!File.Exists(options.BridgePath))
        {
            throw new BridgeCallException(Core.Protocol.ErrorCodes.BridgeFailed,
                "Bridge executable not found: " + options.BridgePath + " (set TEKLA_MCP_BRIDGE or re-run scripts\\publish.ps1).");
        }

        string pipeName = "tekla-mcp-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var psi = new ProcessStartInfo(options.BridgePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(options.BridgePath)!,
        };
        psi.ArgumentList.Add("--pipe");
        psi.ArgumentList.Add(pipeName);

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => { if (e.Data != null) { _log.LogDebug("[bridge out] {Line}", e.Data); } };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) { _log.LogInformation("[bridge] {Line}", e.Data); } };
        try
        {
            process.Start();
            KillOnServerExit.Assign(process, _log);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(options.ConnectTimeout);
            Task connect = pipe.WaitForConnectionAsync(timeout.Token);
            Task exited = process.WaitForExitAsync(timeout.Token);
            Task first = await Task.WhenAny(connect, exited).ConfigureAwait(false);
            _ = connect.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            if (first != connect || !pipe.IsConnected)
            {
                throw new BridgeCallException(Core.Protocol.ErrorCodes.BridgeFailed,
                    process.HasExited ? "The bridge exited during start-up (code " + process.ExitCode + "); see the server log." : "The bridge did not connect in time.");
            }

            await connect.ConfigureAwait(false);
            VerifyClient(pipe, process.Id);
            _log.LogInformation("Bridge started, pid {Pid}", process.Id);
            return new ProcessBridgeConnection(process, pipe, _log);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or System.ComponentModel.Win32Exception)
        {
            Cleanup(process, pipe);
            if (ex is OperationCanceledException && ct.IsCancellationRequested)
            {
                throw;
            }

            throw new BridgeCallException(Core.Protocol.ErrorCodes.BridgeFailed, "Could not start the bridge: " + ex.Message);
        }
        catch
        {
            Cleanup(process, pipe);
            throw;
        }
    }

    /// <summary>Only the bridge process we started may be on the other end of the pipe (fails closed).</summary>
    private static void VerifyClient(NamedPipeServerStream pipe, int expectedPid)
    {
        if (!NativeMethods.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid) || pid != (uint)expectedPid)
        {
            throw new BridgeCallException(Core.Protocol.ErrorCodes.BridgeFailed, "Could not verify the process connected to the bridge pipe.");
        }
    }

    private static void Cleanup(Process process, NamedPipeServerStream pipe)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // never started
        }

        pipe.Dispose();
        process.Dispose();
    }
}

internal sealed class ProcessBridgeConnection : IBridgeConnection
{
    private readonly Process _process;
    private readonly NamedPipeServerStream _pipe;
    private readonly StreamWriter _writer;
    private readonly ILogger _log;
    private readonly Channel<string?> _lines = Channel.CreateUnbounded<string?>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public ProcessBridgeConnection(Process process, NamedPipeServerStream pipe, ILogger log)
    {
        _process = process;
        _pipe = pipe;
        _log = log;
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        _writer = new StreamWriter(pipe, utf8) { AutoFlush = true, NewLine = "\n" };
        var reader = new StreamReader(pipe, utf8);
        _ = Task.Run(() => ReadLoopAsync(reader));
    }

    public int? ProcessId => _process.Id;

    public bool IsAlive => !_process.HasExited && _pipe.IsConnected;

    public async Task SendLineAsync(string line, CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _writer.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        try
        {
            return await _lines.Reader.ReadAsync(ct).ConfigureAwait(false);
        }
        catch (ChannelClosedException)
        {
            return null;
        }
    }

    /// <summary>One uninterrupted reader per connection; callers read from the channel, so cancellation loses no data.</summary>
    private async Task ReadLoopAsync(StreamReader reader)
    {
        try
        {
            string? line;
            while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
            {
                await _lines.Writer.WriteAsync(line).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _log.LogDebug("Bridge pipe closed: {Message}", ex.Message);
        }
        finally
        {
            _lines.Writer.TryComplete();
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_process.HasExited)
            {
                // Polite first (lets the bridge release Tekla API objects), then forceful.
                try
                {
                    using var polite = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await SendLineAsync("{\"id\":0,\"method\":\"shutdown\"}", polite.Token).ConfigureAwait(false);
                    await _process.WaitForExitAsync(polite.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
                {
                    // fall through to Kill
                }

                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                    await _process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                }

                _log.LogInformation("Bridge pid {Pid} stopped.", _process.Id);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            _log.LogWarning("Could not stop bridge cleanly: {Message}", ex.Message);
        }

        await _pipe.DisposeAsync().ConfigureAwait(false);
        _process.Dispose();
    }
}
