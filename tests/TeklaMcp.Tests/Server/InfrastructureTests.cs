using Microsoft.Extensions.Logging;
using TeklaMcp.Server;
using TeklaMcp.Server.Bridge;
using TeklaMcp.Server.Tekla;

namespace TeklaMcp.Tests.Server;

[Collection(ProcessEnvironmentCollection.Name)]
public class InfrastructureTests
{
    [Fact]
    public void File_logger_writes_daily_file_and_respects_level()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tekla-mcp-log-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var provider = new FileLoggerProvider(dir);
            ILogger log = provider.CreateLogger("cat");
            log.LogInformation("hello {Name}", "Çalışma");
            log.LogInformation("forged\r\nINFO cat: fake line");
            log.LogDebug("hidden");
            log.LogError(new InvalidOperationException("boom"), "failed");
            string file = Assert.Single(Directory.GetFiles(dir, "tekla-mcp-*.log"));
            string text = File.ReadAllText(file);
            Assert.Contains("INFO cat: hello Çalışma", text);
            Assert.DoesNotContain("hidden", text);
            Assert.Contains("ERRO cat: failed", text);
            Assert.Contains("boom", text);
            Assert.Contains("forged\\r\\nINFO cat: fake line", text);
            Assert.Null(log.BeginScope("x"));
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public void File_logger_default_folder_honours_environment()
    {
        string? old = Environment.GetEnvironmentVariable("TEKLA_MCP_LOG_DIR");
        try
        {
            Environment.SetEnvironmentVariable("TEKLA_MCP_LOG_DIR", @"C:\Logs\T");
            Assert.Equal(@"C:\Logs\T", FileLoggerProvider.DefaultFolder());
            Environment.SetEnvironmentVariable("TEKLA_MCP_LOG_DIR", "off");
            Assert.Null(FileLoggerProvider.DefaultFolder());
            Environment.SetEnvironmentVariable("TEKLA_MCP_LOG_DIR", null);
            Assert.EndsWith(@"TeklaMcp\logs", FileLoggerProvider.DefaultFolder());
        }
        finally
        {
            Environment.SetEnvironmentVariable("TEKLA_MCP_LOG_DIR", old);
        }
    }

    [Fact]
    public void Bridge_options_read_environment()
    {
        string? old = Environment.GetEnvironmentVariable("TEKLA_MCP_BRIDGE");
        try
        {
            Environment.SetEnvironmentVariable("TEKLA_MCP_BRIDGE", "\"C:\\B\\TeklaMcp.Bridge.exe\"");
            Assert.Equal(@"C:\B\TeklaMcp.Bridge.exe", BridgeOptions.FromEnvironment().BridgePath);
            Environment.SetEnvironmentVariable("TEKLA_MCP_BRIDGE", null);
            Assert.EndsWith(@"bridge\TeklaMcp.Bridge.exe", BridgeOptions.FromEnvironment().BridgePath);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TEKLA_MCP_BRIDGE", old);
        }
    }

    [Fact]
    public void Process_probe_lists_only_tekla_processes()
    {
        IReadOnlyList<TeklaProcess> found = new TeklaProcessProbe().Find();
        Assert.All(found, p => Assert.True(p.Pid > 0));
        Assert.All(found, p => Assert.True(p.ExePath == null || p.ExePath.EndsWith("TeklaStructures.exe", StringComparison.OrdinalIgnoreCase)));
    }
}
