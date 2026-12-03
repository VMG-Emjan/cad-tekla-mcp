using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

// Smoke test against a real Tekla Structures session (read-only calls only).
// Usage: TeklaMcp.SmokeTest <path to TeklaMcp.Server.exe> [extra tool call as name=jsonArgs ...]
if (args.Length < 1 || !File.Exists(args[0]))
{
    Console.Error.WriteLine("Usage: TeklaMcp.SmokeTest <TeklaMcp.Server.exe> [tool={json args} ...]");
    return 2;
}

var transport = new StdioClientTransport(new StdioClientTransportOptions
{
    Name = "tekla",
    Command = args[0],
    Arguments = [],
});

int failures = 0;
await using McpClient client = await McpClient.CreateAsync(transport);
Console.WriteLine("Server: " + client.ServerInfo?.Name + " " + client.ServerInfo?.Version);

IList<McpClientTool> tools = await client.ListToolsAsync();
Console.WriteLine("Tools (" + tools.Count + "): " + string.Join(", ", tools.Select(t => t.Name)));
string[] expected = ["tekla_status", "list_drawings", "print_drawings_pdf", "export_drawings_dwg", "list_views", "get_view_properties", "query_parts", "run_macro"];
foreach (string name in expected.Where(e => tools.All(t => t.Name != e)))
{
    Console.WriteLine("MISSING TOOL: " + name);
    failures++;
}

var calls = new List<(string Tool, Dictionary<string, object?> Args)>
{
    ("tekla_status", new Dictionary<string, object?>()),
    ("list_drawings", new Dictionary<string, object?> { ["limit"] = 5 }),
};
foreach (string extra in args.Skip(1))
{
    int eq = extra.IndexOf('=');
    var extraArgs = JsonSerializer.Deserialize<Dictionary<string, object?>>(extra[(eq + 1)..]) ?? new Dictionary<string, object?>();
    calls.Add((extra[..eq], extraArgs));
}

foreach (var (tool, toolArgs) in calls)
{
    var watch = System.Diagnostics.Stopwatch.StartNew();
    CallToolResult result = await client.CallToolAsync(tool, toolArgs);
    string text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text));
    Console.WriteLine();
    Console.WriteLine("=== " + tool + " (" + watch.Elapsed.TotalSeconds.ToString("0.0") + " s)" + (result.IsError == true ? " ERROR" : ""));
    Console.WriteLine(text.Length > 4000 ? text[..4000] + "\n…(truncated)" : text);
    if (result.IsError == true)
    {
        failures++;
    }
}

Console.WriteLine();
Console.WriteLine(failures == 0 ? "SMOKE TEST PASSED" : "SMOKE TEST FAILED (" + failures + ")");
return failures == 0 ? 0 : 1;
