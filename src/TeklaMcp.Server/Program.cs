using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TeklaMcp.Server;
using TeklaMcp.Server.Bridge;
using TeklaMcp.Server.Tekla;

// Maintenance commands (no MCP): --register-claude [name] / --unregister-claude [name] / --selftest
if (ClaudeConfig.IsConfigCommand(args))
{
    return ClaudeConfig.Run(args, Console.Out);
}

if (args.Length > 0 && args[0] == SelfTest.Flag)
{
    return await SelfTest.RunAsync(Console.Out).ConfigureAwait(false);
}

HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

// stdout belongs to the MCP protocol: every log goes to stderr and to a daily file.
builder.Logging.ClearProviders();
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
if (FileLoggerProvider.DefaultFolder() is { } logFolder)
{
    builder.Logging.AddProvider(new FileLoggerProvider(logFolder));
}
builder.Logging.SetMinimumLevel(LogLevel.Information);

builder.Services.AddSingleton(BridgeOptions.FromEnvironment());
builder.Services.AddSingleton<IBridgeConnectionFactory, ProcessBridgeConnectionFactory>();
builder.Services.AddSingleton<ITeklaProcessProbe, TeklaProcessProbe>();
ServerSetup.AddTeklaMcp(builder.Services).WithStdioServerTransport();

await builder.Build().RunAsync().ConfigureAwait(false);
return 0;
