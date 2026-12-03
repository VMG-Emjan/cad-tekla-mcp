using System.Text.Json.Nodes;
using TeklaMcp.Server;

namespace TeklaMcp.Tests.Server;

/// <summary>--register-claude / --unregister-claude edit the user's Claude Code config: must preserve everything else.</summary>
[Collection(ProcessEnvironmentCollection.Name)]
public class MaintenanceCommandTests
{
    private static string TempFile() => Path.Combine(Path.GetTempPath(), "tekla-mcp-claude-" + Guid.NewGuid().ToString("N") + ".json");

    [Fact]
    public void Register_adds_entry_keeps_other_content_and_writes_backup()
    {
        string file = TempFile();
        const string original = """
            {
              "numStartups": 12345678901234,
              "ratio": 1.25e10,
              "name": "Çalışma İŞ",
              "mcpServers": { "stitch": { "command": "node", "args": ["a"] } },
              "projects": { "C:\\x": { "allowedTools": [] } }
            }
            """;
        try
        {
            File.WriteAllText(file, original);
            ClaudeConfig.Register(file, "tekla", @"C:\Tekla MCP\dist\TeklaMcp.Server.exe");
            JsonNode root = JsonNode.Parse(File.ReadAllText(file))!;
            Assert.Equal(12345678901234, root["numStartups"]!.GetValue<long>());
            Assert.Equal("Çalışma İŞ", root["name"]!.GetValue<string>());
            Assert.Equal("node", root["mcpServers"]!["stitch"]!["command"]!.GetValue<string>());
            Assert.Equal("stdio", root["mcpServers"]!["tekla"]!["type"]!.GetValue<string>());
            Assert.Equal(@"C:\Tekla MCP\dist\TeklaMcp.Server.exe", root["mcpServers"]!["tekla"]!["command"]!.GetValue<string>());
            Assert.NotNull(root["projects"]!["C:\\x"]);
            Assert.Equal(original, File.ReadAllText(file + ".bak-tekla-mcp"));
            Assert.False(File.Exists(file + ".tmp-tekla-mcp"));

            Assert.Contains("Removed", ClaudeConfig.Unregister(file, "tekla"));
            Assert.Null(JsonNode.Parse(File.ReadAllText(file))!["mcpServers"]!["tekla"]);
            Assert.Contains("was not registered", ClaudeConfig.Unregister(file, "tekla"));
        }
        finally
        {
            foreach (string f in new[] { file, file + ".bak-tekla-mcp" })
            {
                File.Delete(f);
            }
        }
    }

    [Fact]
    public void Register_creates_a_missing_config_and_validates_the_name()
    {
        string file = TempFile();
        try
        {
            ClaudeConfig.Register(file, "tekla-2", @"C:\s.exe");
            Assert.Equal(@"C:\s.exe", JsonNode.Parse(File.ReadAllText(file))!["mcpServers"]!["tekla-2"]!["command"]!.GetValue<string>());
            Assert.Throws<InvalidOperationException>(() => ClaudeConfig.Register(file, "bad name", @"C:\s.exe"));
            File.WriteAllText(file, "[1,2]");
            Assert.Throws<InvalidOperationException>(() => ClaudeConfig.Register(file, "tekla", @"C:\s.exe"));
        }
        finally
        {
            File.Delete(file);
            File.Delete(file + ".bak-tekla-mcp");
        }
    }

    [Fact]
    public void Config_command_detection()
    {
        Assert.True(ClaudeConfig.IsConfigCommand(["--register-claude"]));
        Assert.True(ClaudeConfig.IsConfigCommand(["--unregister-claude", "x"]));
        Assert.False(ClaudeConfig.IsConfigCommand([]));
        Assert.False(ClaudeConfig.IsConfigCommand(["--selftest"]));
    }

    [Fact]
    public async Task Selftest_pings_the_bridge()
    {
        string? old = Environment.GetEnvironmentVariable("TEKLA_MCP_BRIDGE");
        try
        {
            Environment.SetEnvironmentVariable("TEKLA_MCP_BRIDGE", Path.Combine(AppContext.BaseDirectory, "TeklaMcp.FakeBridge.exe"));
            var output = new StringWriter();
            int code = await SelfTest.RunAsync(output);
            string text = output.ToString();
            Assert.Contains("Bridge ping: OK", text);
            Assert.True(code == 0 || text.Contains("SELFTEST FAILED"), text);

            Environment.SetEnvironmentVariable("TEKLA_MCP_BRIDGE", @"C:\nope\TeklaMcp.Bridge.exe");
            output = new StringWriter();
            Assert.Equal(1, await SelfTest.RunAsync(output));
            Assert.Contains("MISSING", output.ToString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("TEKLA_MCP_BRIDGE", old);
        }
    }
}
