using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using TeklaMcp.Server.Bridge;
using TeklaMcp.Server.Tools;

namespace TeklaMcp.Server;

/// <summary>Service registration shared by Program and the tests (which swap in fake bridge/process probe).</summary>
public static class ServerSetup
{
    public const string ServerName = "tekla";

    public const string Instructions =
        "Tekla Structures 2026 tools (exactly one running Tekla with an open model). Safety: no tool saves the model, modifies model " +
        "objects or deletes user files; output is written only inside the given output_dir, existing files are replaced only with " +
        "overwrite=true; run_macro runs only macros the user approved by SHA-256 (never approve one yourself). " +
        "Typical flow: tekla_status -> list_drawings (filters, paging; 2-minute cache, refresh=true to re-read) -> export_drawings_dwg / " +
        "print_drawings_pdf with dry_run=true -> the same call without dry_run, in batches: repeat with offset=next_offset until next_offset " +
        "is null; prefer drawing_ids for multi-batch jobs; skip_existing=true resumes an interrupted job. DWG export needs no open drawing " +
        "and never updates drawings or runs numbering (drawings Tekla refuses to open are listed as failed). query_parts with grid=\"G/2-6\" " +
        "tells what steel is in a grid range; list_views/get_view_properties show view depth and work area. Operations run one at a time " +
        "(BUSY otherwise). If Tekla is busy, not responding or not running, tell the user; never start or kill Tekla. Errors come back as " +
        "{error:{code,message,details,hint}}.";

    public static IMcpServerBuilder AddTeklaMcp(IServiceCollection services)
    {
        services.AddSingleton<BridgeClient>();
        services.AddSingleton<ITeklaBridge>(sp => sp.GetRequiredService<BridgeClient>());
        services.AddSingleton<TeklaGate>();
        string version = typeof(ServerSetup).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0.0";
        return services
            .AddMcpServer(o =>
            {
                o.ServerInfo = new Implementation { Name = ServerName, Title = "Tekla Structures MCP", Version = version.Split('+')[0] };
                o.ServerInstructions = Instructions;
            })
            .WithTools<StatusTools>()
            .WithTools<DrawingTools>()
            .WithTools<ModelTools>();
    }
}
