using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TeklaMcp.Core.Protocol;
using TeklaMcp.Server.Bridge;
using TeklaMcp.Server.Tekla;

namespace TeklaMcp.Server.Tools;

[McpServerToolType]
public sealed class StatusTools(TeklaGate gate)
{
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    [McpServerTool(Name = "tekla_status", Title = "Tekla status", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Is Tekla Structures running, which model is open, Tekla version, open drawing, macro/plot folders. " +
                 "Call this first. Read-only; never starts Tekla.")]
    public async Task<CallToolResult> TeklaStatus(CancellationToken ct)
    {
        IReadOnlyList<TeklaProcess> processes = gate.Processes();
        var warnings = new List<string>();
        JsonElement? tekla = null;
        object? error = null;

        BridgeOperation? running = gate.Bridge.CurrentOperation;
        if (running != null)
        {
            warnings.Add("Busy with '" + running.Method + "' since " + running.StartedUtc.ToLocalTime().ToString("HH:mm:ss") +
                         "; Tekla details are not read until it has finished.");
        }

        if (processes.Count == 1 && running == null && processes[0].Responding)
        {
            try
            {
                JsonElement status = await gate.Bridge.CallAsync(BridgeMethods.Status, new { }, Timeout, null, ct).ConfigureAwait(false);
                tekla = status;
                if (status.TryGetProperty("connected", out JsonElement c) && c.ValueKind == JsonValueKind.False)
                {
                    warnings.Add("Tekla is running but the Open API is not reachable yet (still starting or busy).");
                }
                else if (!status.TryGetProperty("model_path", out JsonElement m) || string.IsNullOrEmpty(m.GetString()))
                {
                    warnings.Add("No model is open in Tekla.");
                }

                string? openWarning = OpenDrawingWarning(status);
                if (openWarning != null)
                {
                    warnings.Add(openWarning);
                }
            }
            catch (BridgeCallException ex)
            {
                error = new { code = ex.Code, message = ex.Message };
                if (ex.Code == ErrorCodes.TeklaNotConnected)
                {
                    warnings.Add("Tekla is running but the Open API is not reachable yet (still starting, a start-up dialog is open, or no model).");
                }
            }
        }
        else if (processes.Count > 1)
        {
            warnings.Add("More than one Tekla Structures is running; the tools refuse to work until only one is left.");
        }

        if (processes.Any(p => !p.Responding))
        {
            warnings.Add("Tekla is not responding right now (busy or a dialog is open). Wait; do not kill it - unsaved work would be lost.");
        }

        return Result(processes, tekla, running, error, warnings);
    }

    /// <summary>
    /// An open drawing blocks DWG/PDF jobs. When the bridge knows it was left open by an interrupted export of this tool it says
    /// so (then it holds no user edits); otherwise it may be the user's.
    /// </summary>
    internal static string? OpenDrawingWarning(JsonElement status)
    {
        if (!status.TryGetProperty("open_drawing", out JsonElement open) || open.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        if (status.TryGetProperty("open_drawing_note", out JsonElement note) && note.ValueKind == JsonValueKind.String)
        {
            return note.GetString();
        }

        return "A drawing is open in Tekla (" + open.GetString() + "). DWG/PDF jobs stop while a drawing is open; if no one is editing " +
               "it, close it in Tekla.";
    }

    private static CallToolResult Result(IReadOnlyList<TeklaProcess> processes, JsonElement? tekla, BridgeOperation? running, object? error,
        List<string> warnings)
    {
        return ToolResults.Ok(new
        {
            running = processes.Count > 0,
            process_count = processes.Count,
            processes = processes.Select(p => new
            {
                pid = p.Pid,
                responding = p.Responding,
                window_title = p.WindowTitle,
                model_from_title = p.ModelFromTitle,
                exe = p.ExePath,
                file_version = p.FileVersion,
                started = p.StartTime,
            }),
            tekla,
            busy_with = running == null ? null : new { method = running.Method, since = running.StartedUtc.ToLocalTime() },
            bridge_error = error,
            warnings,
        });
    }
}
