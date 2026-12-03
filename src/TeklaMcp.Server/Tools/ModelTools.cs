using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TeklaMcp.Core.Contracts;
using TeklaMcp.Core.Macros;
using TeklaMcp.Core.Protocol;

namespace TeklaMcp.Server.Tools;

[McpServerToolType]
public sealed class ModelTools(TeklaGate gate)
{
    public const int MaxPartLimit = 2000;

    [McpServerTool(Name = "list_views", Title = "List model views", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("List model views (saved and open) with view depth up/down and work area. Read-only: nothing is opened, changed or closed.")]
    public Task<CallToolResult> ListViews(
        [Description("all = saved and open views, visible = only views open in Tekla now.")] string scope = "all",
        [Description("Optional view name wildcard, e.g. \"GRID*\".")] string? name = null,
        CancellationToken ct = default)
    {
        string s = (scope ?? "all").Trim().ToLowerInvariant();
        if (s != "all" && s != "visible")
        {
            return Task.FromResult(ToolResults.Error(ErrorCodes.InvalidArgument, "scope must be \"all\" or \"visible\"."));
        }

        return gate.CallAsync(BridgeMethods.ListViews, new ListViewsParams { Scope = s, Name = ToolArgs.Blank(name) }, TimeSpan.FromMinutes(2), null, ct);
    }

    [McpServerTool(Name = "get_view_properties", Title = "Get view properties", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Properties of one model view: depth up/down, work area box, view/display coordinate systems, filter, representation, " +
                 "projection and visibility settings. Read-only.")]
    public Task<CallToolResult> GetViewProperties(
        [Description("Exact view name (case-insensitive).")] string? name = null,
        [Description("View id from list_views (use when names repeat).")] int? id = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name) && id == null)
        {
            return Task.FromResult(ToolResults.Error(ErrorCodes.InvalidArgument, "Give name or id."));
        }

        return gate.CallAsync(BridgeMethods.GetView, new GetViewParams { Name = ToolArgs.Blank(name), Id = id }, TimeSpan.FromMinutes(2), null, ct);
    }

    [McpServerTool(Name = "query_parts", Title = "Query parts in a region", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Parts inside a global box or a grid range, with profile, name, material, class, phase, part/assembly mark, length and " +
                 "bounds (global mm). grid examples: \"G/2-6\" = around line G (± line_depth_mm) between lines 2 and 6 (+ margin_mm); " +
                 "\"2-6/A-C\" = a plan rectangle. Labels are matched in the model grid; Z is unbounded unless z_min_mm/z_max_mm (global levels). " +
                 "At most 20000 parts per region. " +
                 "Read-only: the work plane and selection are not changed.")]
    public Task<CallToolResult> QueryParts(
        [Description("Grid spec, e.g. \"G/2-6\". Give this or box_min/box_max.")] string? grid = null,
        [Description("Global box minimum [x,y,z] in mm.")] double[]? box_min = null,
        [Description("Global box maximum [x,y,z] in mm.")] double[]? box_max = null,
        [Description("Half thickness (mm) around a single grid line.")] double line_depth_mm = 1000,
        [Description("Extra margin (mm) at both ends of a grid range.")] double margin_mm = 100,
        [Description("Lower Z limit (mm, global).")] double? z_min_mm = null,
        [Description("Upper Z limit (mm, global).")] double? z_max_mm = null,
        [Description("Grid index when a label exists in several grids.")] int? grid_index = null,
        [Description("Part name wildcard.")] string? name = null,
        [Description("Profile wildcard, e.g. \"HEA*\".")] string? profile = null,
        [Description("Class wildcard.")] string? @class = null,
        [Description("Material wildcard.")] string? material = null,
        [Description("Phase number.")] int? phase = null,
        [Description("Include start/end points and bounds (slower).")] bool include_geometry = true,
        [Description("Keep only parts whose solid really intersects the region (Tekla's box search is approximate).")] bool exact = true,
        [Description("Paging offset.")] int offset = 0,
        [Description("Maximum parts to return (1-2000).")] int limit = 200,
        CancellationToken ct = default)
    {
        try
        {
            Box3? box = null;
            if (box_min != null || box_max != null)
            {
                if (box_min is not { Length: 3 } || box_max is not { Length: 3 })
                {
                    throw new ToolArgumentException("box_min and box_max must both be [x, y, z] in mm.");
                }

                box = new Box3 { Min = new Vec3(box_min[0], box_min[1], box_min[2]), Max = new Vec3(box_max[0], box_max[1], box_max[2]) };
            }

            if ((box == null) == string.IsNullOrWhiteSpace(grid))
            {
                throw new ToolArgumentException("Give exactly one of grid (e.g. \"G/2-6\") or box_min + box_max.");
            }

            var p = new QueryPartsParams
            {
                Box = box,
                Grid = ToolArgs.Blank(grid),
                LineDepthMm = line_depth_mm,
                MarginMm = margin_mm,
                ZMinMm = z_min_mm,
                ZMaxMm = z_max_mm,
                GridIndex = grid_index,
                Name = ToolArgs.Blank(name),
                Profile = ToolArgs.Blank(profile),
                Class = ToolArgs.Blank(@class),
                Material = ToolArgs.Blank(material),
                Phase = phase,
                IncludeGeometry = include_geometry,
                Exact = exact,
                Offset = ToolArgs.Range(offset, 0, int.MaxValue, "offset"),
                Limit = ToolArgs.Range(limit, 1, MaxPartLimit, "limit"),
            };
            return gate.CallAsync(BridgeMethods.QueryParts, p, TimeSpan.FromMinutes(10), null, ct);
        }
        catch (ToolArgumentException ex)
        {
            return Task.FromResult(ToolResults.Error(ErrorCodes.InvalidArgument, ex.Message));
        }
    }

    [McpServerTool(Name = "run_macro", Title = "Run an approved Tekla macro", ReadOnly = false, Idempotent = false, Destructive = true, OpenWorld = false)]
    [Description("Run a C# macro (*.cs) from the model's macros folder or Tekla's macro folders (XS_MACRO_DIRECTORY; modeling or drawings). " +
                 "A macro can do anything in Tekla, so ONLY macros the user has approved run: their SHA-256 must be in the user's allow-list " +
                 "file. Otherwise the result is MACRO_NOT_APPROVED with the path, hash, advisory scan findings and the exact line the user can " +
                 "add. Never add it yourself - only the user decides. Exactly the approved bytes are run.")]
    public Task<CallToolResult> RunMacro(
        [Description("Macro file name, e.g. \"MyMacro.cs\" (no folders).")] string name,
        [Description("modeling or drawings.")] string scope = "modeling",
        [Description("Wait until the macro has finished.")] bool wait = true,
        [Description("Seconds to wait (1-3600).")] int timeout_seconds = 300,
        CancellationToken ct = default)
    {
        try
        {
            var p = new RunMacroParams
            {
                Name = MacroPolicy.ValidateName(name),
                Scope = MacroPolicy.ValidateScope(scope),
                Wait = wait,
                TimeoutSeconds = ToolArgs.Range(timeout_seconds, 1, 3600, "timeout_seconds"),
            };
            return gate.CallAsync(BridgeMethods.RunMacro, p, TimeSpan.FromSeconds(p.TimeoutSeconds + 60), null, ct);
        }
        catch (ToolArgumentException ex)
        {
            return Task.FromResult(ToolResults.Error(ErrorCodes.InvalidArgument, ex.Message));
        }
        catch (BridgeException ex)
        {
            return Task.FromResult(ToolResults.Error(ex.Code, ex.Message));
        }
    }
}
