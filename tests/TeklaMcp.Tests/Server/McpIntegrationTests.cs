using System.IO.Pipelines;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using TeklaMcp.Core.Protocol;
using TeklaMcp.Server;
using TeklaMcp.Server.Bridge;
using TeklaMcp.Server.Tekla;

namespace TeklaMcp.Tests.Server;

internal sealed class FakeProbe : ITeklaProcessProbe
{
    public List<TeklaProcess> Processes { get; } = [];

    public IReadOnlyList<TeklaProcess> Find() => Processes;

    public static TeklaProcess One(int pid = 100) =>
        new(pid, @"Tekla Structures - C:\Models\M1", true, @"C:\TeklaStructures\2026.0\bin\TeklaStructures.exe", "2026.0.65479.0", null);
}

internal sealed class FakeBridge : ITeklaBridge
{
    public List<(string Method, JsonElement Params)> Calls { get; } = [];

    public Func<string, JsonElement, object> Respond { get; set; } = (_, _) => new { ok = true };

    public int? BridgeProcessId => 42;

    public BridgeOperation? CurrentOperation { get; set; }

    public Task<JsonElement> CallAsync(string method, object? parameters, TimeSpan timeout, IProgress<BridgeProgress>? progress, CancellationToken ct,
        TimeSpan? cancelGrace = null)
    {
        JsonElement p = Json.ToElement(parameters ?? new { });
        Calls.Add((method, p));
        object response = Respond(method, p);
        if (response is BridgeCallException ex)
        {
            throw ex;
        }

        progress?.Report(new BridgeProgress { Done = 1, Total = 1, Message = "done" });
        return Task.FromResult(Json.ToElement(response));
    }
}

/// <summary>Full MCP round trips (official client ↔ our server) over in-memory pipes, with fake Tekla.</summary>
public sealed class McpIntegrationTests : IAsyncLifetime
{
    private readonly FakeProbe _probe = new();
    private readonly FakeBridge _bridge = new();
    private IHost? _host;
    private McpClient? _client;

    public async Task InitializeAsync()
    {
        var clientToServer = new Pipe();
        var serverToClient = new Pipe();
        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<ITeklaProcessProbe>(_probe);
        ServerSetup.AddTeklaMcp(builder.Services).WithStreamServerTransport(clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream());
        builder.Services.AddSingleton<ITeklaBridge>(_bridge);
        _host = builder.Build();
        await _host.StartAsync();
        _client = await McpClient.CreateAsync(new StreamClientTransport(clientToServer.Writer.AsStream(), serverToClient.Reader.AsStream()));
    }

    public async Task DisposeAsync()
    {
        if (_client != null)
        {
            await _client.DisposeAsync();
        }

        if (_host != null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }
    }

    private async Task<(bool IsError, JsonElement Json)> Call(string tool, Dictionary<string, object?>? args = null)
    {
        CallToolResult result = await _client!.CallToolAsync(tool, args ?? new Dictionary<string, object?>());
        string text = result.Content.OfType<TextContentBlock>().Single().Text;
        return (result.IsError == true, JsonDocument.Parse(text).RootElement.Clone());
    }

    private static string ErrorCode(JsonElement json) => json.GetProperty("error").GetProperty("code").GetString()!;

    [Fact]
    public async Task Lists_all_tools_with_safety_annotations()
    {
        IList<McpClientTool> tools = await _client!.ListToolsAsync();
        Assert.Equal(
            ["export_drawings_dwg", "get_view_properties", "list_drawings", "list_views", "print_drawings_pdf", "query_parts", "run_macro", "tekla_status"],
            tools.Select(t => t.Name).Order());
        foreach (string readOnly in new[] { "tekla_status", "list_drawings", "list_views", "get_view_properties", "query_parts" })
        {
            Assert.True(tools.Single(t => t.Name == readOnly).ProtocolTool.Annotations?.ReadOnlyHint);
        }

        Tool export = tools.Single(t => t.Name == "export_drawings_dwg").ProtocolTool;
        Assert.True(export.Annotations?.DestructiveHint);
        Assert.Contains("output_dir", export.InputSchema.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("tekla", _client!.ServerInfo!.Name);
    }

    [Fact]
    public async Task Status_without_tekla_is_not_an_error()
    {
        var (isError, json) = await Call("tekla_status");
        Assert.False(isError);
        Assert.False(json.GetProperty("running").GetBoolean());
        Assert.Empty(_bridge.Calls);
    }

    [Fact]
    public async Task Status_with_tekla_includes_bridge_status()
    {
        _probe.Processes.Add(FakeProbe.One());
        _bridge.Respond = (_, _) => new { connected = true, model_path = @"C:\Models\M1" };
        var (isError, json) = await Call("tekla_status");
        Assert.False(isError);
        Assert.Equal(@"C:\Models\M1", json.GetProperty("tekla").GetProperty("model_path").GetString());
        Assert.Equal(@"C:\Models\M1", json.GetProperty("processes")[0].GetProperty("model_from_title").GetString());
    }

    [Fact]
    public async Task Tools_refuse_without_tekla_and_with_two_teklas()
    {
        var (isError, json) = await Call("list_drawings");
        Assert.True(isError);
        Assert.Equal(ErrorCodes.TeklaNotRunning, ErrorCode(json));

        _probe.Processes.Add(FakeProbe.One(1));
        _probe.Processes.Add(FakeProbe.One(2));
        (isError, json) = await Call("list_views");
        Assert.True(isError);
        Assert.Contains("More than one", json.GetProperty("error").GetProperty("message").GetString());
        Assert.Empty(_bridge.Calls);
    }

    [Fact]
    public async Task List_drawings_passes_filters_to_the_bridge()
    {
        _probe.Processes.Add(FakeProbe.One());
        _bridge.Respond = (_, _) => new { matched = 3 };
        var (isError, json) = await Call("list_drawings", new() { ["kinds"] = new[] { "assembly" }, ["mark"] = "B.*", ["limit"] = 10 });
        Assert.False(isError);
        Assert.Equal(3, json.GetProperty("matched").GetInt32());
        var (method, p) = Assert.Single(_bridge.Calls);
        Assert.Equal(BridgeMethods.ListDrawings, method);
        Assert.Equal(10, p.GetProperty("limit").GetInt32());
        Assert.Equal("assembly", p.GetProperty("filter").GetProperty("kinds")[0].GetString());
    }

    [Theory]
    [InlineData("relative\\dir")]
    [InlineData(@"C:\TeklaStructures\2026.0\out")]
    [InlineData(@"C:\")]
    public async Task Export_rejects_unsafe_output_dirs_before_calling_tekla(string dir)
    {
        _probe.Processes.Add(FakeProbe.One());
        var (isError, json) = await Call("export_drawings_dwg", new() { ["output_dir"] = dir, ["all_drawings"] = true });
        Assert.True(isError);
        Assert.Equal(ErrorCodes.InvalidArgument, ErrorCode(json));
        Assert.Empty(_bridge.Calls);
    }

    [Fact]
    public async Task Export_requires_an_explicit_selection()
    {
        _probe.Processes.Add(FakeProbe.One());
        var (isError, json) = await Call("export_drawings_dwg", new() { ["output_dir"] = @"C:\Out\DWG" });
        Assert.True(isError);
        Assert.Contains("Choose the drawings", json.GetProperty("error").GetProperty("message").GetString());

        (isError, _) = await Call("export_drawings_dwg", new() { ["output_dir"] = @"C:\Out\DWG", ["all_drawings"] = true, ["kinds"] = new[] { "ga" } });
        Assert.True(isError);
        Assert.Empty(_bridge.Calls);
    }

    [Fact]
    public async Task Export_sends_normalised_options()
    {
        _probe.Processes.Add(FakeProbe.One());
        var (isError, _) = await Call("export_drawings_dwg", new()
        {
            ["output_dir"] = @"C:\Out\DWG\",
            ["kinds"] = new[] { "single" },
            ["group_by_kind"] = true,
            ["dwg_version"] = "2013",
            ["dry_run"] = true,
            ["limit"] = 5,
        });
        Assert.False(isError);
        var (method, p) = Assert.Single(_bridge.Calls);
        Assert.Equal(BridgeMethods.ExportDwg, method);
        Assert.Equal(@"C:\Out\DWG", p.GetProperty("output_dir").GetString());
        Assert.Equal("single", p.GetProperty("selection").GetProperty("filter").GetProperty("kinds")[0].GetString());
        Assert.True(p.GetProperty("dry_run").GetBoolean());
        Assert.False(p.GetProperty("overwrite").GetBoolean());
        Assert.Equal("2013", p.GetProperty("dwg_version").GetString());
    }

    [Theory]
    [InlineData("dwg_version", "2018")]
    [InlineData("name_template", "{oops}")]
    [InlineData("limit", 0)]
    public async Task Export_validates_arguments(string key, object value)
    {
        _probe.Processes.Add(FakeProbe.One());
        var (isError, json) = await Call("export_drawings_dwg", new() { ["output_dir"] = @"C:\Out", ["all_drawings"] = true, [key] = value });
        Assert.True(isError);
        Assert.Equal(ErrorCodes.InvalidArgument, ErrorCode(json));
        Assert.Empty(_bridge.Calls);
    }

    [Fact]
    public async Task Print_pdf_uses_ids_and_reports_bridge_errors_with_hint()
    {
        _probe.Processes.Add(FakeProbe.One());
        _bridge.Respond = (_, _) => new BridgeCallException(ErrorCodes.OutputConflict, "2 target file(s) already exist");
        var (isError, json) = await Call("print_drawings_pdf", new() { ["output_dir"] = @"C:\Out\PDF", ["drawing_ids"] = new[] { "a", "b" } });
        Assert.True(isError);
        Assert.Equal(ErrorCodes.OutputConflict, ErrorCode(json));
        Assert.Contains("overwrite=true", json.GetProperty("error").GetProperty("hint").GetString());
        Assert.Equal(2, _bridge.Calls[0].Params.GetProperty("selection").GetProperty("ids").GetArrayLength());
    }

    [Fact]
    public async Task Query_parts_needs_exactly_one_region()
    {
        _probe.Processes.Add(FakeProbe.One());
        var (isError, _) = await Call("query_parts");
        Assert.True(isError);
        (isError, _) = await Call("query_parts", new() { ["grid"] = "G/2-6", ["box_min"] = new[] { 0, 0, 0 }, ["box_max"] = new[] { 1, 1, 1 } });
        Assert.True(isError);
        (isError, _) = await Call("query_parts", new() { ["box_min"] = new[] { 0, 0 }, ["box_max"] = new[] { 1, 1, 1 } });
        Assert.True(isError);
        Assert.Empty(_bridge.Calls);

        (isError, _) = await Call("query_parts", new() { ["grid"] = "G/2-6", ["profile"] = "HEA*" });
        Assert.False(isError);
        Assert.Equal("G/2-6", _bridge.Calls[0].Params.GetProperty("grid").GetString());
        Assert.Equal("HEA*", _bridge.Calls[0].Params.GetProperty("profile").GetString());
    }

    [Theory]
    [InlineData(@"..\evil.cs", "modeling")]
    [InlineData("ok.cs", "everywhere")]
    [InlineData("script.ps1", "modeling")]
    public async Task Run_macro_validates_name_and_scope(string name, string scope)
    {
        _probe.Processes.Add(FakeProbe.One());
        var (isError, json) = await Call("run_macro", new() { ["name"] = name, ["scope"] = scope });
        Assert.True(isError);
        Assert.Equal(ErrorCodes.InvalidArgument, ErrorCode(json));
        Assert.Empty(_bridge.Calls);
    }

    [Fact]
    public async Task View_tools_validate_and_forward()
    {
        _probe.Processes.Add(FakeProbe.One());
        var (isError, _) = await Call("get_view_properties");
        Assert.True(isError);
        (isError, _) = await Call("list_views", new() { ["scope"] = "hidden" });
        Assert.True(isError);
        (isError, _) = await Call("get_view_properties", new() { ["name"] = "GRID 6" });
        Assert.False(isError);
        Assert.Equal(BridgeMethods.GetView, _bridge.Calls.Single().Method);
    }
}
