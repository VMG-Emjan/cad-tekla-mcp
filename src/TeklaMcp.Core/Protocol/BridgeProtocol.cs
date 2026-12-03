using System.Text.Json;

namespace TeklaMcp.Core.Protocol
{
    /// <summary>Bridge method names (server → bridge). One request at a time, one JSON object per line.</summary>
    public static class BridgeMethods
    {
        public const string Ping = "ping";
        public const string Status = "status";
        public const string ListDrawings = "list_drawings";
        public const string PrintPdf = "print_pdf";
        public const string ExportDwg = "export_dwg";
        public const string ListViews = "list_views";
        public const string GetView = "get_view";
        public const string QueryParts = "query_parts";
        public const string RunMacro = "run_macro";
        public const string Cancel = "cancel";
        public const string Shutdown = "shutdown";
    }

    /// <summary>Stable error codes returned to MCP clients. Keep in sync with README.</summary>
    public static class ErrorCodes
    {
        public const string TeklaNotRunning = "TEKLA_NOT_RUNNING";
        public const string TeklaNotConnected = "TEKLA_NOT_CONNECTED";
        public const string InvalidArgument = "INVALID_ARGUMENT";
        public const string NotFound = "NOT_FOUND";
        public const string OutputConflict = "OUTPUT_CONFLICT";
        public const string UnsafeMacro = "UNSAFE_MACRO";
        public const string MacroNotApproved = "MACRO_NOT_APPROVED";
        public const string TeklaBusy = "TEKLA_BUSY";
        public const string Busy = "BUSY";
        public const string DrawingOpen = "DRAWING_OPEN";
        public const string Timeout = "TIMEOUT";
        public const string Cancelled = "CANCELLED";
        public const string BridgeFailed = "BRIDGE_FAILED";
        public const string TeklaApiFailed = "TEKLA_API_FAILED";
        public const string NotSupported = "NOT_SUPPORTED";
        public const string Internal = "INTERNAL";
        public const string UnknownMethod = "UNKNOWN_METHOD";
        public const string ProtocolError = "PROTOCOL_ERROR";
    }

    /// <summary>A request line written by the server to the bridge's stdin.</summary>
    public sealed class BridgeRequest
    {
        public long Id { get; set; }
        public string Method { get; set; } = "";
        public JsonElement? Params { get; set; }
    }

    /// <summary>Structured error carried in a <see cref="BridgeMessage"/>.</summary>
    public sealed class BridgeError
    {
        public string Code { get; set; } = ErrorCodes.Internal;
        public string Message { get; set; } = "";
        public JsonElement? Details { get; set; }
    }

    /// <summary>Progress of a long operation (print/export).</summary>
    public sealed class BridgeProgress
    {
        public int Done { get; set; }
        public int Total { get; set; }
        public string? Message { get; set; }
    }

    /// <summary>
    /// A line written by the bridge to stdout. Either a progress notification (<see cref="Progress"/> set,
    /// zero or more per request) or the final response (<see cref="Ok"/> with <see cref="Result"/> or
    /// <see cref="Error"/>). <see cref="Id"/> always echoes the request id (0 if the request was unreadable).
    /// </summary>
    public sealed class BridgeMessage
    {
        public long Id { get; set; }
        public bool Ok { get; set; }
        public JsonElement? Result { get; set; }
        public BridgeError? Error { get; set; }
        public BridgeProgress? Progress { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        public bool IsProgress => Progress != null;

        public static BridgeMessage Success(long id, JsonElement result) => new() { Id = id, Ok = true, Result = result };

        public static BridgeMessage Failure(long id, string code, string message, JsonElement? details = null) =>
            new() { Id = id, Ok = false, Error = new BridgeError { Code = code, Message = message, Details = details } };

        public static BridgeMessage ProgressOf(long id, int done, int total, string? message) =>
            new() { Id = id, Progress = new BridgeProgress { Done = done, Total = total, Message = message } };
    }

    /// <summary>Thrown by bridge handlers to return a structured error (never crashes the bridge loop).</summary>
    public sealed class BridgeException : System.Exception
    {
        public BridgeException(string code, string message, object? details = null) : base(message)
        {
            Code = code;
            DetailsObject = details;
        }

        public string Code { get; }
        public object? DetailsObject { get; }
    }
}
