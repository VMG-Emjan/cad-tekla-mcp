using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using TeklaMcp.Core.Contracts;

namespace TeklaMcp.Server.Tools;

/// <summary>
/// Runs print_drawings_pdf / export_drawings_dwg: one batch, or (all_batches) every batch until next_offset is null, merged into
/// one result; then shortens the file lists so a large job does not flood the client (result_detail).
/// </summary>
public static class OutputRunner
{
    public const string DetailAuto = "auto";
    public const string DetailFull = "full";
    public const string DetailSummary = "summary";

    /// <summary>With "auto", file lists longer than this are summarized.</summary>
    public const int AutoSummaryThreshold = 25;
    public const int MaxFailuresListed = 200;
    public const int MaxNotAttemptedListed = 25;
    public const int SampleHead = 3;
    public const int SampleTail = 2;

    public const string DetailHelp =
        "auto (default: full file lists up to 25 files, otherwise counts per kind + sample paths), full, or summary. Failures are always listed.";

    public static string ParseDetail(string? value)
    {
        string v = string.IsNullOrWhiteSpace(value) ? DetailAuto : value.Trim().ToLowerInvariant();
        if (v != DetailAuto && v != DetailFull && v != DetailSummary)
        {
            throw new ToolArgumentException("result_detail must be auto, full or summary.");
        }

        return v;
    }

    public static async Task<CallToolResult> RunAsync(TeklaGate gate, string method, OutputOptions p, bool allBatches, string detail,
        TimeSpan idle, IProgress<ProgressNotificationValue>? progress, CancellationToken ct, TimeSpan? cancelGrace = null)
    {
        GateResult first = await gate.CallRawAsync(method, p, idle, progress, ct, cancelGrace).ConfigureAwait(false);
        if (first.Error != null)
        {
            return first.Error;
        }

        JsonObject total = ToObject(first.Value!.Value);
        int batches = 1;
        while (allBatches && NextOffset(total) is int next && !Bool(total, "stopped"))
        {
            if (ct.IsCancellationRequested)
            {
                total["stopped"] = true;
                total["stop_reason"] = "Cancelled between batches; continue with offset=next_offset.";
                break;
            }

            if (next <= p.Offset)
            {
                total["stopped"] = true;
                total["stop_reason"] = "The bridge did not advance (next_offset " + next + "); stopped to avoid repeating the same batch.";
                break;
            }

            p.Offset = next;
            progress?.Report(new ProgressNotificationValue
            {
                Progress = next,
                Total = Int(total, "selected"),
                Message = "batch " + (batches + 1) + " from offset " + next,
            });
            GateResult batch;
            try
            {
                batch = await gate.CallRawAsync(method, p, idle, progress, ct, cancelGrace).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The earlier batches' files are written: report them instead of losing the result.
                total["stopped"] = true;
                total["stop_reason"] = "Cancelled during the batch at offset " + next + "; the files listed in written are complete. " +
                                       "Continue with offset=next_offset and skip_existing=true.";
                total["next_offset"] = next;
                break;
            }
            if (batch.Error != null)
            {
                total["stopped"] = true;
                total["stop_reason"] = "The batch at offset " + next + " failed (" + batch.ErrorText + "); the files listed in written are " +
                                       "complete. Fix the cause and continue with offset=next_offset.";
                break;
            }

            Merge(total, ToObject(batch.Value!.Value));
            batches++;
        }

        if (allBatches)
        {
            total["batches"] = batches;
        }

        return ToolResults.Ok(Json(Shape(total, detail)));
    }

    /// <summary>Adds one batch result to the running total (lists appended, warnings de-duplicated, last batch's paging kept).</summary>
    public static void Merge(JsonObject total, JsonObject batch)
    {
        foreach (string list in new[] { "written", "skipped", "failed", "not_attempted" })
        {
            JsonArray target = Array(total, list);
            foreach (JsonNode? item in Array(batch, list))
            {
                target.Add(item?.DeepClone());
            }
        }

        JsonArray warnings = Array(total, "warnings");
        var seen = new HashSet<string>(warnings.Select(w => w?.GetValue<string>() ?? ""));
        foreach (JsonNode? w in Array(batch, "warnings"))
        {
            string text = w?.GetValue<string>() ?? "";
            if (seen.Add(text))
            {
                warnings.Add(text);
            }
        }

        total["processed"] = Int(total, "processed") + Int(batch, "processed");
        total["next_offset"] = batch["next_offset"]?.DeepClone();
        total["stopped"] = Bool(batch, "stopped");
        total["stop_reason"] = batch["stop_reason"]?.DeepClone();
    }

    /// <summary>Applies result_detail: summary replaces the written/skipped lists with counts and sample paths.</summary>
    public static JsonObject Shape(JsonObject result, string detail)
    {
        int listed = Array(result, "written").Count + Array(result, "skipped").Count;
        bool summarize = detail == DetailSummary || (detail == DetailAuto && listed > AutoSummaryThreshold);
        if (!summarize)
        {
            return result;
        }

        var shaped = (JsonObject)result.DeepClone();
        Summarize(shaped, "written");
        Summarize(shaped, "skipped");

        JsonArray failed = Array(shaped, "failed");
        if (failed.Count > MaxFailuresListed)
        {
            shaped["failed_more"] = failed.Count - MaxFailuresListed;
            shaped["failed"] = new JsonArray(failed.Take(MaxFailuresListed).Select(f => f?.DeepClone()).ToArray());
        }

        JsonArray notAttempted = Array(shaped, "not_attempted");
        if (notAttempted.Count > MaxNotAttemptedListed)
        {
            shaped["not_attempted_count"] = notAttempted.Count;
            shaped["not_attempted"] = new JsonArray(notAttempted.Take(MaxNotAttemptedListed).Select(n => n?.DeepClone()).ToArray());
        }

        shaped["result_detail"] = "summary: written/skipped lists shortened to counts and sample paths (call again with " +
                                  "result_detail=full, or dry_run=true, for every path). Failures are listed in full.";
        return shaped;
    }

    private static void Summarize(JsonObject result, string list)
    {
        JsonArray items = Array(result, list);
        var byKind = new JsonObject();
        foreach (var group in items.GroupBy(i => i?["kind"]?.GetValue<string>() ?? "unknown").OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            byKind[group.Key] = group.Count();
        }

        List<JsonNode?> sample = items.Count <= SampleHead + SampleTail
            ? items.ToList()
            : items.Take(SampleHead).Concat(items.Skip(items.Count - SampleTail)).ToList();
        result.Remove(list);
        result[list + "_count"] = items.Count;
        result[list + "_by_kind"] = byKind;
        result[list + "_sample"] = new JsonArray(sample.Select(i => (JsonNode?)JsonValue.Create(i?["path"]?.GetValue<string>())).ToArray());
    }

    private static JsonObject ToObject(JsonElement e) => JsonNode.Parse(e.GetRawText()) as JsonObject ?? new JsonObject();

    private static JsonElement Json(JsonObject o) => JsonDocument.Parse(o.ToJsonString()).RootElement.Clone();

    private static JsonArray Array(JsonObject o, string name)
    {
        if (o[name] is JsonArray a)
        {
            return a;
        }

        var created = new JsonArray();
        o[name] = created;
        return created;
    }

    private static int? NextOffset(JsonObject o) => o["next_offset"] is JsonValue v && v.TryGetValue(out int n) ? n : null;

    private static int Int(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue(out int n) ? n : 0;

    private static bool Bool(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue(out bool b) && b;
}
