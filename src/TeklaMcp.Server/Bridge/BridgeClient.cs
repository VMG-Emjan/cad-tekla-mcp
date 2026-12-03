using System.Text.Json;
using Microsoft.Extensions.Logging;
using TeklaMcp.Core.Protocol;

namespace TeklaMcp.Server.Bridge;

/// <summary>Error from the bridge (or from talking to it), with a stable code for MCP clients.</summary>
public sealed class BridgeCallException(string code, string message, JsonElement? details = null) : Exception(message)
{
    public string Code { get; } = code;

    public JsonElement? Details { get; } = details;
}

/// <summary>The bridge operation in progress (for BUSY answers and tekla_status).</summary>
public sealed record BridgeOperation(string Method, DateTime StartedUtc);

/// <summary>Calls bridge methods. Implemented by <see cref="BridgeClient"/>; faked in tests.</summary>
public interface ITeklaBridge
{
    /// <summary>
    /// Runs one bridge method. <paramref name="idleTimeout"/> is the longest time without any message from the bridge
    /// (each progress message restarts it), so long batches are fine as long as each item finishes in time.
    /// </summary>
    /// <param name="cancelGrace">How long to wait for a cooperative stop before killing the bridge (default 3 min).</param>
    Task<JsonElement> CallAsync(string method, object? parameters, TimeSpan idleTimeout, IProgress<BridgeProgress>? progress, CancellationToken ct,
        TimeSpan? cancelGrace = null);

    int? BridgeProcessId { get; }

    BridgeOperation? CurrentOperation { get; }
}

/// <summary>
/// One request at a time to a lazily started bridge; a second concurrent call gets BUSY immediately instead of queueing.
/// On idle timeout or client cancellation the bridge is first asked to cancel (it stops between drawings and returns
/// what it finished); only if it does not answer within the grace period is it killed and restarted. TEKLA_NOT_CONNECTED
/// is retried once with a fresh bridge (the bridge checks the connection before doing any work, so nothing repeats).
/// </summary>
public sealed class BridgeClient : ITeklaBridge, IAsyncDisposable
{
    public static readonly TimeSpan DefaultCancelGrace = TimeSpan.FromMinutes(3);

    private readonly IBridgeConnectionFactory _factory;
    private readonly ILogger<BridgeClient> _log;
    private readonly TimeSpan _cancelGrace;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile IBridgeConnection? _connection;
    private volatile BridgeOperation? _current;
    private long _nextId;

    public BridgeClient(IBridgeConnectionFactory factory, ILogger<BridgeClient> log)
        : this(factory, log, DefaultCancelGrace)
    {
    }

    internal BridgeClient(IBridgeConnectionFactory factory, ILogger<BridgeClient> log, TimeSpan cancelGrace)
    {
        _factory = factory;
        _log = log;
        _cancelGrace = cancelGrace;
    }

    public int? BridgeProcessId => _connection?.ProcessId;

    public BridgeOperation? CurrentOperation => _current;

    public async Task<JsonElement> CallAsync(string method, object? parameters, TimeSpan idleTimeout, IProgress<BridgeProgress>? progress, CancellationToken ct,
        TimeSpan? cancelGrace = null)
    {
        if (!await _gate.WaitAsync(0, ct).ConfigureAwait(false))
        {
            BridgeOperation? busy = _current;
            throw new BridgeCallException(ErrorCodes.Busy,
                "Another Tekla operation is running" + (busy == null ? "" : " ('" + busy.Method + "' since " + busy.StartedUtc.ToLocalTime().ToString("HH:mm:ss") + ")") +
                ". Wait for it to finish; operations run one at a time.");
        }

        try
        {
            _current = new BridgeOperation(method, DateTime.UtcNow);
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    return await CallOnceAsync(method, parameters, idleTimeout, progress, ct, cancelGrace ?? _cancelGrace).ConfigureAwait(false);
                }
                catch (BridgeCallException ex) when (ex.Code == ErrorCodes.TeklaNotConnected && attempt == 0)
                {
                    _log.LogInformation("Bridge reports no Tekla connection; restarting the bridge once.");
                    await ResetAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _current = null;
            _gate.Release();
        }
    }

    private async Task<JsonElement> CallOnceAsync(string method, object? parameters, TimeSpan idleTimeout, IProgress<BridgeProgress>? progress, CancellationToken ct,
        TimeSpan cancelGrace)
    {
        IBridgeConnection connection = await ConnectAsync(idleTimeout, ct).ConfigureAwait(false);
        long id = Interlocked.Increment(ref _nextId);
        string requestLine = JsonSerializer.Serialize(
            new BridgeRequest { Id = id, Method = method, Params = parameters == null ? null : Json.ToElement(parameters) }, Json.Options);
        bool sent = false;
        try
        {
            await connection.SendLineAsync(requestLine, ct).ConfigureAwait(false);
            sent = true;
            using var idle = new CancellationTokenSource(idleTimeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, idle.Token);
            return await ReadResponseAsync(connection, id, method, progress, () => idle.CancelAfter(idleTimeout), linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (sent)
        {
            return await StopAsync(connection, id, method, idleTimeout, progress, ct, cancelGrace).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The send was interrupted: part of the request may already be in the pipe, so the connection is not reusable.
            await ResetAsync().ConfigureAwait(false);
            throw new BridgeCallException(ErrorCodes.Cancelled, "'" + method + "' was cancelled before it started.");
        }
        catch (BridgeCallException)
        {
            throw;
        }
        catch (Exception ex)
        {
            await ResetAsync().ConfigureAwait(false);
            throw new BridgeCallException(ErrorCodes.BridgeFailed, "Lost the connection to the bridge: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>Idle timeout or client cancel: ask the bridge to stop, accept its (partial) answer, kill only if it is stuck.</summary>
    private async Task<JsonElement> StopAsync(IBridgeConnection connection, long id, string method, TimeSpan idleTimeout,
        IProgress<BridgeProgress>? progress, CancellationToken ct, TimeSpan cancelGrace)
    {
        string why = ct.IsCancellationRequested ? "was cancelled" : "sent no progress for " + (int)idleTimeout.TotalSeconds + " s";
        _log.LogWarning("'{Method}' {Why}; asking the bridge to stop.", method, why);
        try
        {
            long cancelId = Interlocked.Increment(ref _nextId);
            var cancel = new BridgeRequest { Id = cancelId, Method = BridgeMethods.Cancel, Params = Json.ToElement(new { id }) };
            using var sendTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await connection.SendLineAsync(JsonSerializer.Serialize(cancel, Json.Options), sendTimeout.Token).ConfigureAwait(false);
            using var grace = new CancellationTokenSource(cancelGrace);
            JsonElement partial = await ReadResponseAsync(connection, id, method, progress, () => { }, grace.Token).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
            {
                string text = partial.GetRawText();
                _log.LogInformation("'{Method}' cancelled by the client; partial result: {Result}", method, text.Length <= 4000 ? text : text[..4000]);
                throw new BridgeCallException(ErrorCodes.Cancelled, "'" + method + "' was cancelled; the bridge stopped cleanly.", partial);
            }

            return partial; // batch operations report stopped=true and what was finished
        }
        catch (BridgeCallException ex) when (ex.Code is ErrorCodes.Cancelled or ErrorCodes.TeklaApiFailed or ErrorCodes.Internal)
        {
            throw new BridgeCallException(ct.IsCancellationRequested ? ErrorCodes.Cancelled : ErrorCodes.Timeout,
                "'" + method + "' " + why + " and was stopped cleanly (" + ex.Message + ").");
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            await ResetAsync().ConfigureAwait(false);
            throw new BridgeCallException(ct.IsCancellationRequested ? ErrorCodes.Cancelled : ErrorCodes.Timeout,
                "'" + method + "' " + why + " and the bridge did not stop within " + (int)cancelGrace.TotalSeconds + " s, so it was restarted. " +
                "Tekla itself was not touched and may still be finishing. Use a smaller limit and continue with next_offset.");
        }
    }

    private async Task<JsonElement> ReadResponseAsync(IBridgeConnection connection, long id, string method, IProgress<BridgeProgress>? progress,
        Action onActivity, CancellationToken token)
    {
        while (true)
        {
            string? line = await connection.ReadLineAsync(token).ConfigureAwait(false);
            if (line == null)
            {
                await ResetAsync().ConfigureAwait(false);
                throw new BridgeCallException(ErrorCodes.BridgeFailed, "The bridge closed the connection during '" + method + "'.");
            }

            BridgeMessage? message = Parse(line);
            if (message == null)
            {
                continue;
            }

            if (message.Id == 0 && !message.Ok && message.Error?.Code == ErrorCodes.ProtocolError)
            {
                await ResetAsync().ConfigureAwait(false);
                throw new BridgeCallException(ErrorCodes.ProtocolError, "The bridge could not read the request: " + message.Error.Message);
            }

            if (message.Id != id)
            {
                continue; // e.g. the acknowledgement of a cancel request
            }

            if (message.IsProgress)
            {
                onActivity();
                progress?.Report(message.Progress!);
                continue;
            }

            if (message.Ok)
            {
                return message.Result ?? Json.ToElement(new { });
            }

            BridgeError error = message.Error ?? new BridgeError { Code = ErrorCodes.Internal, Message = "Bridge returned no error details." };
            throw new BridgeCallException(error.Code, error.Message, error.Details);
        }
    }

    private async Task<IBridgeConnection> ConnectAsync(TimeSpan timeout, CancellationToken ct)
    {
        IBridgeConnection? existing = _connection;
        if (existing is { IsAlive: true })
        {
            return existing;
        }

        await ResetAsync().ConfigureAwait(false);
        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connectCts.CancelAfter(timeout);
        try
        {
            IBridgeConnection created = await _factory.ConnectAsync(connectCts.Token).ConfigureAwait(false);
            _connection = created;
            return created;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new BridgeCallException(ErrorCodes.BridgeFailed, "The bridge did not start in time.");
        }
    }

    private async Task ResetAsync()
    {
        IBridgeConnection? old = _connection;
        _connection = null;
        if (old != null)
        {
            await old.DisposeAsync().ConfigureAwait(false);
        }
    }

    private BridgeMessage? Parse(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<BridgeMessage>(line, Json.Options);
        }
        catch (JsonException ex)
        {
            _log.LogWarning("Unreadable bridge line ({Error}): {Line}", ex.Message, line.Length <= 200 ? line : line[..200]);
            return null;
        }
    }

    public async ValueTask DisposeAsync() => await ResetAsync().ConfigureAwait(false);
}
