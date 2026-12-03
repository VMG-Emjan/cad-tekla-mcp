using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace TeklaMcp.Core.Protocol
{
    /// <summary>Receives progress of a long-running bridge operation.</summary>
    public interface IProgressSink
    {
        void Report(int done, int total, string? message);
    }

    /// <summary>
    /// Executes one bridge method. Throw <see cref="BridgeException"/> for expected failures. Long operations should
    /// check <paramref name="cancellation"/> between items and return what they finished (cooperative cancel).
    /// </summary>
    public interface IBridgeHandler
    {
        object? Handle(string method, JsonElement? parameters, IProgressSink progress, CancellationToken cancellation);
    }

    /// <summary>
    /// Bridge request loop. A background reader parses one JSON request per line; requests run one at a time on the
    /// thread that called <see cref="Run"/> (the bridge's STA thread). "cancel" {id} is handled immediately by the reader
    /// and signals the running request; "shutdown" stops after the current request; end of input stops after the
    /// queued requests. Never throws for a bad request.
    /// The input/output streams must allow a concurrent read and write (pipes must be opened asynchronous).
    /// Tekla-free so it is unit-tested; the net48 bridge supplies the Tekla handler.
    /// </summary>
    public sealed class BridgeHost
    {
        public const string ShutdownMethod = "shutdown";
        public const string CancelMethod = "cancel";

        private readonly TextReader _input;
        private readonly TextWriter _output;
        private readonly IBridgeHandler _handler;
        private readonly Action<string> _log;
        private readonly object _writeLock = new object();
        private readonly object _currentLock = new object();
        private long _currentId;
        private CancellationTokenSource? _currentCts;
        private readonly System.Collections.Generic.HashSet<long> _queuedIds = new System.Collections.Generic.HashSet<long>();
        private readonly System.Collections.Generic.HashSet<long> _cancelledBeforeStart = new System.Collections.Generic.HashSet<long>();

        public BridgeHost(TextReader input, TextWriter output, IBridgeHandler handler, Action<string>? log = null)
        {
            _input = input ?? throw new ArgumentNullException(nameof(input));
            _output = output ?? throw new ArgumentNullException(nameof(output));
            _handler = handler ?? throw new ArgumentNullException(nameof(handler));
            _log = log ?? (_ => { });
        }

        public void Run()
        {
            using (var queue = new BlockingCollection<BridgeRequest>())
            {
                var reader = new Thread(() => ReadLoop(queue)) { IsBackground = true, Name = "bridge-reader" };
                reader.Start();
                foreach (BridgeRequest request in queue.GetConsumingEnumerable())
                {
                    if (string.Equals(request.Method, ShutdownMethod, StringComparison.Ordinal))
                    {
                        Write(BridgeMessage.Success(request.Id, Json.ToElement(new { shutdown = true })));
                        return;
                    }

                    using (var cts = new CancellationTokenSource())
                    {
                        lock (_currentLock)
                        {
                            _currentId = request.Id;
                            _currentCts = cts;
                            _queuedIds.Remove(request.Id);
                            if (_cancelledBeforeStart.Remove(request.Id))
                            {
                                cts.Cancel();
                            }
                        }

                        try
                        {
                            Write(Execute(request, cts.Token));
                        }
                        finally
                        {
                            lock (_currentLock)
                            {
                                _currentId = 0;
                                _currentCts = null;
                            }
                        }
                    }
                }
            }
        }

        private void ReadLoop(BlockingCollection<BridgeRequest> queue)
        {
            try
            {
                string? line;
                while ((line = _input.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    BridgeRequest? request = Parse(line);
                    if (request == null)
                    {
                        continue;
                    }

                    if (string.Equals(request.Method, CancelMethod, StringComparison.Ordinal))
                    {
                        Write(BridgeMessage.Success(request.Id, Json.ToElement(new { cancel_requested = CancelCurrent(request.Params) })));
                        continue;
                    }

                    lock (_currentLock)
                    {
                        _queuedIds.Add(request.Id);
                    }

                    queue.Add(request);
                    if (string.Equals(request.Method, ShutdownMethod, StringComparison.Ordinal))
                    {
                        break;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
            {
                _log("Input closed: " + ex.Message);
            }
            finally
            {
                // Input closed: finish what is queued, then Run() returns. (If the server died, the job object it put
                // the bridge in kills the bridge anyway.)
                queue.CompleteAdding();
            }
        }

        /// <summary>Cancels the running request (any when <paramref name="parameters"/> has no id). Returns whether one was signalled.</summary>
        private bool CancelCurrent(JsonElement? parameters)
        {
            long? target = null;
            if (parameters is JsonElement p && p.ValueKind == JsonValueKind.Object && p.TryGetProperty("id", out JsonElement idElement) &&
                idElement.TryGetInt64(out long id))
            {
                target = id;
            }

            lock (_currentLock)
            {
                if (_currentCts != null && (!target.HasValue || target.Value == _currentId))
                {
                    _currentCts.Cancel();
                    return true;
                }

                if (target.HasValue && _queuedIds.Contains(target.Value))
                {
                    // Not started yet (still queued): cancel it as soon as it starts.
                    _cancelledBeforeStart.Add(target.Value);
                    return true;
                }

                return false;
            }
        }

        private BridgeRequest? Parse(string line)
        {
            BridgeRequest? request;
            try
            {
                request = JsonSerializer.Deserialize<BridgeRequest>(line, Json.Options);
            }
            catch (JsonException ex)
            {
                Write(BridgeMessage.Failure(0, ErrorCodes.ProtocolError, "Unreadable request line: " + ex.Message));
                return null;
            }

            if (request == null || string.IsNullOrWhiteSpace(request.Method))
            {
                Write(BridgeMessage.Failure(request?.Id ?? 0, ErrorCodes.ProtocolError, "Request has no method."));
                return null;
            }

            return request;
        }

        private BridgeMessage Execute(BridgeRequest request, CancellationToken cancellation)
        {
            try
            {
                var sink = new Sink(this, request.Id);
                object? result = _handler.Handle(request.Method, request.Params, sink, cancellation);
                return BridgeMessage.Success(request.Id, Json.ToElement(result ?? new object()));
            }
            catch (BridgeException ex)
            {
                JsonElement? details = ex.DetailsObject == null ? (JsonElement?)null : Json.ToElement(ex.DetailsObject);
                return BridgeMessage.Failure(request.Id, ex.Code, ex.Message, details);
            }
            catch (OperationCanceledException)
            {
                return BridgeMessage.Failure(request.Id, ErrorCodes.Cancelled, "'" + request.Method + "' was cancelled.");
            }
            catch (Exception ex)
            {
                _log("Unhandled error in '" + request.Method + "': " + ex);
                return BridgeMessage.Failure(request.Id, ErrorCodes.Internal, ex.GetType().Name + ": " + ex.Message);
            }
        }

        private void Write(BridgeMessage message)
        {
            string text = JsonSerializer.Serialize(message, Json.Options);
            lock (_writeLock)
            {
                try
                {
                    _output.WriteLine(text);
                    _output.Flush();
                }
                catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                {
                    _log("Output closed: " + ex.Message);
                }
            }
        }

        private sealed class Sink : IProgressSink
        {
            private readonly BridgeHost _host;
            private readonly long _id;

            public Sink(BridgeHost host, long id)
            {
                _host = host;
                _id = id;
            }

            public void Report(int done, int total, string? message) =>
                _host.Write(BridgeMessage.ProgressOf(_id, done, total, message));
        }
    }
}
