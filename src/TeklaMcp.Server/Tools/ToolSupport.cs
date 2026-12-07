using System.Globalization;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using TeklaMcp.Core.Contracts;
using TeklaMcp.Core.Protocol;
using TeklaMcp.Server.Bridge;
using TeklaMcp.Server.Tekla;

namespace TeklaMcp.Server.Tools;

/// <summary>Uniform JSON results: success = the bridge result, failure = {error:{code,message,details,hint}} with isError.</summary>
public static class ToolResults
{
    private static readonly JsonSerializerOptions Pretty = Json.Create(indented: true);

    public static CallToolResult Ok(object value) => new()
    {
        Content = [new TextContentBlock { Text = value is JsonElement e ? JsonSerializer.Serialize(e, Pretty) : JsonSerializer.Serialize(value, Pretty) }],
    };

    public static CallToolResult Error(string code, string message, JsonElement? details = null, string? hint = null) => new()
    {
        IsError = true,
        Content = [new TextContentBlock { Text = JsonSerializer.Serialize(new { error = new { code, message, details, hint } }, Pretty) }],
    };

    public static string? HintFor(string code) => code switch
    {
        ErrorCodes.TeklaNotRunning => "Start Tekla Structures yourself and open the model. Do not start a second Tekla instance.",
        ErrorCodes.TeklaNotConnected => "Wait until Tekla has fully started and a model is open, then call tekla_status.",
        ErrorCodes.OutputConflict => "Nothing was written. Re-run with overwrite=true only if replacing these files is intended.",
        ErrorCodes.UnsafeMacro => "The macro was not run. If it really should run, the user must start it manually in Tekla.",
        ErrorCodes.MacroNotApproved => "Show the user the macro path, sha256 and add_line. Only the user may approve it by adding that line to the allow-list file.",
        ErrorCodes.Timeout => "Use a smaller limit and continue with next_offset.",
        ErrorCodes.TeklaBusy => "Tekla is busy (a dialog or a long command). Ask the user to finish it, then retry. Never kill Tekla.",
        ErrorCodes.Busy => "Wait until the running operation has finished, then retry.",
        ErrorCodes.DrawingOpen => "Ask the user to close the open drawing in Tekla (saving it if needed), then retry.",
        _ => null,
    };
}

/// <summary>Pre-checks (exactly one Tekla running) and the bridge call, mapped to a tool result.</summary>
public sealed class TeklaGate(ITeklaProcessProbe probe, ITeklaBridge bridge)
{
    public ITeklaBridge Bridge => bridge;

    public IReadOnlyList<TeklaProcess> Processes() => probe.Find();

    public async Task<CallToolResult> CallAsync(string method, object parameters, TimeSpan timeout,
        IProgress<ProgressNotificationValue>? progress, CancellationToken ct, TimeSpan? cancelGrace = null)
    {
        GateResult r = await CallRawAsync(method, parameters, timeout, progress, ct, cancelGrace).ConfigureAwait(false);
        return r.Error ?? ToolResults.Ok(r.Value!.Value);
    }

    /// <summary>Like <see cref="CallAsync"/>, but keeps the bridge result as JSON (for tools that combine several calls).</summary>
    public async Task<GateResult> CallRawAsync(string method, object parameters, TimeSpan timeout,
        IProgress<ProgressNotificationValue>? progress, CancellationToken ct, TimeSpan? cancelGrace = null)
    {
        CallToolResult? blocked = CheckSingleTekla(Processes());
        if (blocked != null)
        {
            return new GateResult(null, blocked, ErrorText(blocked));
        }

        try
        {
            IProgress<BridgeProgress>? forward = progress == null
                ? null
                : new Progress<BridgeProgress>(p => progress.Report(new ProgressNotificationValue { Progress = p.Done, Total = p.Total, Message = p.Message }));
            JsonElement result = await bridge.CallAsync(method, parameters, timeout, forward, ct, cancelGrace).ConfigureAwait(false);
            return new GateResult(result, null, null);
        }
        catch (BridgeCallException ex)
        {
            return new GateResult(null, ToolResults.Error(ex.Code, ex.Message, ex.Details, ToolResults.HintFor(ex.Code)), ex.Code + ": " + ex.Message);
        }
    }

    private static string ErrorText(CallToolResult error) =>
        string.Concat(error.Content.OfType<TextContentBlock>().Select(c => c.Text));

    public static CallToolResult? CheckSingleTekla(IReadOnlyList<TeklaProcess> processes)
    {
        if (processes.Count == 0)
        {
            return ToolResults.Error(ErrorCodes.TeklaNotRunning, "Tekla Structures is not running.", hint: ToolResults.HintFor(ErrorCodes.TeklaNotRunning));
        }

        if (processes.Count > 1)
        {
            return ToolResults.Error(ErrorCodes.InvalidArgument,
                "More than one Tekla Structures is running (pids " + string.Join(", ", processes.Select(p => p.Pid)) + "). " +
                "The Open API cannot be pointed at a specific instance.",
                hint: "Close the extra Tekla instance yourself (save your work first).");
        }

        if (!processes[0].Responding)
        {
            return ToolResults.Error(ErrorCodes.TeklaBusy, "Tekla Structures is not responding right now (busy or showing a dialog).",
                hint: ToolResults.HintFor(ErrorCodes.TeklaBusy));
        }

        return null;
    }
}

/// <summary>Argument parsing shared by the tools; throws <see cref="ToolArgumentException"/> with a user-facing message.</summary>
public static class ToolArgs
{
    private static readonly Dictionary<string, DrawingKind> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ga"] = DrawingKind.Ga,
        ["general_arrangement"] = DrawingKind.Ga,
        ["assembly"] = DrawingKind.Assembly,
        ["single"] = DrawingKind.Single,
        ["single_part"] = DrawingKind.Single,
        ["cast_unit"] = DrawingKind.CastUnit,
        ["multi"] = DrawingKind.Multi,
    };

    public static List<DrawingKind>? ParseKinds(string[]? kinds)
    {
        if (kinds == null || kinds.Length == 0)
        {
            return null;
        }

        var result = new List<DrawingKind>();
        foreach (string k in kinds)
        {
            if (!Kinds.TryGetValue((k ?? "").Trim(), out DrawingKind kind))
            {
                throw new ToolArgumentException("Unknown drawing kind '" + k + "'. Use: ga, assembly, single, cast_unit, multi.");
            }

            result.Add(kind);
        }

        return result.Distinct().ToList();
    }

    public static DateTime? ParseDate(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out DateTime d))
        {
            return d;
        }

        throw new ToolArgumentException(name + " must be a date like 2026-11-19 or 2026-11-19T08:00, got '" + value + "'.");
    }

    public static DrawingFilter? Filter(string[]? kinds, string? mark, string? name, string? title, bool? upToDate,
        bool? issued = null, string? modifiedAfter = null, string? modifiedBefore = null)
    {
        var f = new DrawingFilter
        {
            Kinds = ParseKinds(kinds),
            Mark = Blank(mark),
            Name = Blank(name),
            Title = Blank(title),
            UpToDate = upToDate,
            Issued = issued,
            ModifiedAfter = ParseDate(modifiedAfter, "modified_after"),
            ModifiedBefore = ParseDate(modifiedBefore, "modified_before"),
        };
        bool any = f.Kinds != null || f.Mark != null || f.Name != null || f.Title != null || f.UpToDate.HasValue || f.Issued.HasValue ||
                   f.ModifiedAfter.HasValue || f.ModifiedBefore.HasValue;
        return any ? f : null;
    }

    /// <summary>Exactly one way of choosing drawings, so "everything" is never selected by accident.</summary>
    public static DrawingSelection Selection(string[]? drawingIds, bool useTeklaSelection, bool allDrawings, DrawingFilter? filter)
    {
        if (drawingIds is { Length: > 0 } && drawingIds.All(string.IsNullOrWhiteSpace))
        {
            throw new ToolArgumentException("drawing_ids contains only empty values.");
        }

        bool hasIds = drawingIds is { Length: > 0 };
        int ways = (hasIds ? 1 : 0) + (useTeklaSelection ? 1 : 0) + (filter != null || allDrawings ? 1 : 0);
        if (ways == 0)
        {
            throw new ToolArgumentException("Choose the drawings: drawing_ids, use_tekla_selection=true, a filter (kinds/mark/name/title/up_to_date) " +
                                            "or all_drawings=true.");
        }

        if (ways > 1)
        {
            throw new ToolArgumentException("Use only one of drawing_ids, use_tekla_selection, or filter/all_drawings.");
        }

        if (allDrawings && filter != null)
        {
            throw new ToolArgumentException("all_drawings=true cannot be combined with filter fields.");
        }

        return new DrawingSelection
        {
            Ids = hasIds ? drawingIds!.Select(i => i.Trim()).Where(i => i.Length > 0).ToList() : null,
            UseTeklaSelection = useTeklaSelection,
            Filter = hasIds || useTeklaSelection ? null : filter ?? new DrawingFilter(),
        };
    }

    public static int Range(int value, int min, int max, string name)
    {
        if (value < min || value > max)
        {
            throw new ToolArgumentException(name + " must be between " + min + " and " + max + ".");
        }

        return value;
    }

    public static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

public sealed class ToolArgumentException(string message) : Exception(message);

/// <summary>A bridge call through the gate: either a JSON value or an error tool result (with a one-line text).</summary>
public sealed record GateResult(JsonElement? Value, CallToolResult? Error, string? ErrorText);
