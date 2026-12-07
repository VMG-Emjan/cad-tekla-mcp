using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using TeklaMcp.Core.Contracts;
using TeklaMcp.Core.Protocol;
using TeklaMcp.Server.Bridge;
using TeklaMcp.Server.Tools;

namespace TeklaMcp.Tests.Server;

public class OutputRunnerTests
{
    private static object File(int i, string kind = "assembly") =>
        new { drawing_id = "id" + i, kind, mark = "B." + i, path = @"C:\Out\B." + i + ".dwg", existed = false };

    /// <summary>A bridge batch result over drawings [offset, offset+n) of a selection of `selected`.</summary>
    private static object Batch(int offset, int n, int selected, bool stopped = false, string? warning = null, int failedEvery = 0)
    {
        var written = Enumerable.Range(offset, n).Where(i => failedEvery == 0 || i % failedEvery != 0).Select(i => File(i)).ToList();
        var failed = Enumerable.Range(offset, n).Where(i => failedEvery != 0 && i % failedEvery == 0)
            .Select(i => new { drawing_id = "id" + i, mark = "B." + i, error = "numbering" }).ToList();
        int? next = offset + n < selected && !stopped ? offset + n : null;
        return new
        {
            dry_run = false, output_dir = @"C:\Out", selected, offset, processed = n, next_offset = next, written,
            skipped = Array.Empty<object>(), failed, warnings = warning == null ? new[] { "DWG settings: standard" } : new[] { "DWG settings: standard", warning },
            stopped, stop_reason = stopped ? "A drawing is open" : null, not_attempted = Array.Empty<string>(),
        };
    }

    private static (TeklaGate Gate, FakeBridge Bridge) Gate()
    {
        var probe = new FakeProbe();
        probe.Processes.Add(FakeProbe.One());
        var bridge = new FakeBridge();
        return (new TeklaGate(probe, bridge), bridge);
    }

    private static JsonElement Body(CallToolResult r) =>
        JsonDocument.Parse(r.Content.OfType<TextContentBlock>().Single().Text).RootElement.Clone();

    private static ExportDwgParams Params(int limit) => new() { Selection = new DrawingSelection { Filter = new DrawingFilter() }, Limit = limit };

    [Theory]
    [InlineData(null, "auto")]
    [InlineData(" Summary ", "summary")]
    [InlineData("FULL", "full")]
    public void Parse_detail(string? value, string expected) => Assert.Equal(expected, OutputRunner.ParseDetail(value));

    [Fact]
    public void Parse_detail_rejects_unknown() => Assert.Throws<ToolArgumentException>(() => OutputRunner.ParseDetail("all"));

    [Fact]
    public async Task Single_batch_is_passed_through_in_full_when_small()
    {
        var (gate, bridge) = Gate();
        bridge.Respond = (_, p) => Batch(p.GetProperty("offset").GetInt32(), 3, 10);
        JsonElement body = Body(await OutputRunner.RunAsync(gate, BridgeMethods.ExportDwg, Params(3), false, "auto", TimeSpan.FromMinutes(1), null, default));
        Assert.Single(bridge.Calls);
        Assert.Equal(3, body.GetProperty("written").GetArrayLength());
        Assert.Equal(3, body.GetProperty("next_offset").GetInt32());
        Assert.False(body.TryGetProperty("batches", out _));
    }

    [Fact]
    public async Task All_batches_runs_until_next_offset_is_null_and_merges()
    {
        var (gate, bridge) = Gate();
        bridge.Respond = (_, p) =>
        {
            int offset = p.GetProperty("offset").GetInt32();
            return Batch(offset, Math.Min(40, 100 - offset), 100, warning: offset == 40 ? "Drawing B.41 is not up to date" : null, failedEvery: 10);
        };
        JsonElement body = Body(await OutputRunner.RunAsync(gate, BridgeMethods.ExportDwg, Params(40), true, "full", TimeSpan.FromMinutes(1), null, default));
        Assert.Equal(new[] { 0, 40, 80 }, bridge.Calls.Select(c => c.Params.GetProperty("offset").GetInt32()));
        Assert.Equal(3, body.GetProperty("batches").GetInt32());
        Assert.Equal(100, body.GetProperty("processed").GetInt32());
        Assert.Equal(90, body.GetProperty("written").GetArrayLength());
        Assert.Equal(10, body.GetProperty("failed").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("next_offset").ValueKind);
        Assert.Equal(2, body.GetProperty("warnings").GetArrayLength()); // de-duplicated
        Assert.Equal(0, body.GetProperty("offset").GetInt32());
    }

    [Fact]
    public async Task All_batches_stops_at_a_stopped_batch()
    {
        var (gate, bridge) = Gate();
        bridge.Respond = (_, p) => Batch(p.GetProperty("offset").GetInt32(), 10, 100, stopped: p.GetProperty("offset").GetInt32() == 10);
        JsonElement body = Body(await OutputRunner.RunAsync(gate, BridgeMethods.ExportDwg, Params(10), true, "full", TimeSpan.FromMinutes(1), null, default));
        Assert.Equal(2, bridge.Calls.Count);
        Assert.True(body.GetProperty("stopped").GetBoolean());
        Assert.Equal("A drawing is open", body.GetProperty("stop_reason").GetString());
    }

    [Fact]
    public async Task A_failing_batch_keeps_earlier_results_and_says_where_to_continue()
    {
        var (gate, bridge) = Gate();
        bridge.Respond = (_, p) => p.GetProperty("offset").GetInt32() == 0
            ? Batch(0, 10, 30)
            : new BridgeCallException(ErrorCodes.TeklaBusy, "dialog open");
        JsonElement body = Body(await OutputRunner.RunAsync(gate, BridgeMethods.ExportDwg, Params(10), true, "full", TimeSpan.FromMinutes(1), null, default));
        Assert.Equal(10, body.GetProperty("written").GetArrayLength());
        Assert.True(body.GetProperty("stopped").GetBoolean());
        Assert.Contains("offset 10", body.GetProperty("stop_reason").GetString());
        Assert.Contains(ErrorCodes.TeklaBusy, body.GetProperty("stop_reason").GetString());
        Assert.Equal(10, body.GetProperty("next_offset").GetInt32());
    }

    [Fact]
    public async Task A_bridge_that_does_not_advance_is_not_looped()
    {
        var (gate, bridge) = Gate();
        bridge.Respond = (_, _) => new
        {
            selected = 100, processed = 10, next_offset = 0, stopped = false, written = Array.Empty<object>(), skipped = Array.Empty<object>(),
            failed = Array.Empty<object>(), warnings = Array.Empty<string>(), not_attempted = Array.Empty<string>(),
        };
        JsonElement body = Body(await OutputRunner.RunAsync(gate, BridgeMethods.ExportDwg, Params(10), true, "full", TimeSpan.FromMinutes(1), null, default));
        Assert.Single(bridge.Calls);
        Assert.True(body.GetProperty("stopped").GetBoolean());
        Assert.Contains("did not advance", body.GetProperty("stop_reason").GetString());
    }

    [Fact]
    public async Task First_batch_error_is_returned_as_the_tool_error()
    {
        var (gate, bridge) = Gate();
        bridge.Respond = (_, _) => new BridgeCallException(ErrorCodes.DrawingOpen, "open");
        CallToolResult r = await OutputRunner.RunAsync(gate, BridgeMethods.ExportDwg, Params(10), true, "auto", TimeSpan.FromMinutes(1), null, default);
        Assert.True(r.IsError);
        Assert.Equal(ErrorCodes.DrawingOpen, Body(r).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Cancellation_between_batches_stops_cleanly()
    {
        var (gate, bridge) = Gate();
        using var cts = new CancellationTokenSource();
        bridge.Respond = (_, p) =>
        {
            cts.Cancel();
            return Batch(p.GetProperty("offset").GetInt32(), 10, 30);
        };
        JsonElement body = Body(await OutputRunner.RunAsync(gate, BridgeMethods.ExportDwg, Params(10), true, "full", TimeSpan.FromMinutes(1), null, cts.Token));
        Assert.Single(bridge.Calls);
        Assert.True(body.GetProperty("stopped").GetBoolean());
        Assert.Equal(10, body.GetProperty("next_offset").GetInt32());
    }

    [Fact]
    public void Auto_summarizes_large_results_and_keeps_failures()
    {
        JsonObject result = (JsonObject)JsonNode.Parse(Json.Serialize(Batch(0, 40, 40, failedEvery: 8)))!;
        JsonObject shaped = OutputRunner.Shape(result, "auto");
        Assert.False(shaped.ContainsKey("written"));
        Assert.Equal(35, shaped["written_count"]!.GetValue<int>());
        Assert.Equal(35, shaped["written_by_kind"]!["assembly"]!.GetValue<int>());
        Assert.Equal(5, shaped["written_sample"]!.AsArray().Count);
        Assert.Equal(@"C:\Out\B.1.dwg", shaped["written_sample"]![0]!.GetValue<string>());
        Assert.Equal(5, shaped["failed"]!.AsArray().Count);
        Assert.Equal(0, shaped["skipped_count"]!.GetValue<int>());
        Assert.NotNull(shaped["result_detail"]);
        Assert.True(result.ContainsKey("written")); // the input is not changed
    }

    [Fact]
    public void Auto_keeps_small_results_full_and_summary_forces_shortening()
    {
        JsonObject small = (JsonObject)JsonNode.Parse(Json.Serialize(Batch(0, 5, 5)))!;
        Assert.Same(small, OutputRunner.Shape(small, "auto"));
        Assert.Same(small, OutputRunner.Shape(small, "full"));
        JsonObject forced = OutputRunner.Shape(small, "summary");
        Assert.Equal(5, forced["written_count"]!.GetValue<int>());
        Assert.Equal(5, forced["written_sample"]!.AsArray().Count);
    }

    [Fact]
    public void Very_long_failure_and_not_attempted_lists_are_capped()
    {
        var result = new JsonObject
        {
            ["written"] = new JsonArray(),
            ["failed"] = new JsonArray(Enumerable.Range(0, 250).Select(i => (JsonNode?)new JsonObject { ["mark"] = "P." + i }).ToArray()),
            ["not_attempted"] = new JsonArray(Enumerable.Range(0, 30).Select(i => (JsonNode?)JsonValue.Create("P." + i)).ToArray()),
        };
        JsonObject shaped = OutputRunner.Shape(result, "summary");
        Assert.Equal(OutputRunner.MaxFailuresListed, shaped["failed"]!.AsArray().Count);
        Assert.Equal(50, shaped["failed_more"]!.GetValue<int>());
        Assert.Equal(30, shaped["not_attempted_count"]!.GetValue<int>());
        Assert.Equal(OutputRunner.MaxNotAttemptedListed, shaped["not_attempted"]!.AsArray().Count);
    }
}

public class StatusWarningTests
{
    private static JsonElement Status(object o) => Json.ToElement(o);

    [Fact]
    public void No_warning_without_open_drawing() => Assert.Null(StatusTools.OpenDrawingWarning(Status(new { connected = true })));

    [Fact]
    public void Generic_warning_for_unknown_open_drawing()
    {
        string? w = StatusTools.OpenDrawingWarning(Status(new { open_drawing = "AssemblyDrawing [B.1]" }));
        Assert.Contains("AssemblyDrawing [B.1]", w);
        Assert.Contains("if no one is editing it", w);
    }

    [Fact]
    public void Note_from_the_bridge_wins()
    {
        string? w = StatusTools.OpenDrawingWarning(Status(new { open_drawing = "AssemblyDrawing [A.7]", open_drawing_note = "left by an interrupted export" }));
        Assert.Equal("left by an interrupted export", w);
    }
}
