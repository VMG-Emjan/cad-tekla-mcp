using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TeklaMcp.Core.Contracts;
using TeklaMcp.Core.Output;
using TeklaMcp.Core.Protocol;

namespace TeklaMcp.Server.Tools;

[McpServerToolType]
public sealed class DrawingTools(TeklaGate gate)
{
    public const int MaxListLimit = 1000;
    public const int MaxPdfBatch = 300;
    public const int MaxDwgBatch = 200;

    /// <summary>Longest silence allowed per drawing (progress restarts the clock).</summary>
    internal static readonly TimeSpan PdfIdle = TimeSpan.FromMinutes(5);
    internal static readonly TimeSpan DwgIdle = TimeSpan.FromMinutes(60);

    /// <summary>
    /// Killing the bridge does not stop Tekla: the engine's drawing would stay open in the background. So a DWG run that
    /// overruns gets a long cooperative stop window before the bridge is ever killed.
    /// </summary>
    internal static readonly TimeSpan DwgCancelGrace = TimeSpan.FromMinutes(30);

    private const string KindsHelp = "Drawing kinds: ga, assembly, single, cast_unit, multi.";
    private const string SelectionHelp =
        "Choose drawings with exactly one of: drawing_ids (from list_drawings), use_tekla_selection=true (drawings selected in Tekla's " +
        "Document manager), filter fields (kinds/mark/name/title/up_to_date), or all_drawings=true.";

    private const string OutputHelp =
        "Files are written only inside output_dir (absolute local path, created if missing). If a target file exists the call writes " +
        "nothing and lists the conflicts, unless skip_existing=true (keep them, report as skipped - use this to resume) or overwrite=true " +
        "(replace them). name_template tokens: {plot_file_name} {mark} {name} {title1} {title2} {title3} " +
        "{kind} {id}. group_by_kind=true puts files into '1-General Arrangement Drawings', '2-Assembly Drawings', '3-Single Drawings', … " +
        "Work in batches: offset/limit, call again with offset=next_offset until next_offset is null - or set all_batches=true to let the " +
        "tool run every batch in one call (it stops at the first batch that stops or fails). For multi-batch jobs prefer " +
        "drawing_ids (from list_drawings) so the selection cannot shift between batches. Use dry_run=true first to see the planned paths. " +
        "If the result has stopped=true, the batch stopped early; files in written are complete. Large results are summarized " +
        "(result_detail=auto); failures are always listed.";

    [McpServerTool(Name = "list_drawings", Title = "List drawings", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("List the model's drawings: id, kind (ga/assembly/single/cast_unit/multi), mark, name, titles, sheet size, dates, " +
                 "up-to-date status, issue/freeze flags, Tekla plot file name. Filters are AND-ed; mark/name/title accept * and ? wildcards. " +
                 "The full list is cached by the bridge for 2 minutes (refresh=true re-reads; reading ~1000 drawings takes ~20-30 s). " +
                 "Use limit/offset paging; at most 1000 per call. Read-only.")]
    public Task<CallToolResult> ListDrawings(
        [Description(KindsHelp)] string[]? kinds = null,
        [Description("Mark wildcard, e.g. \"P.1*\" (brackets are ignored).")] string? mark = null,
        [Description("Drawing name wildcard.")] string? name = null,
        [Description("Wildcard matched against title1/title2/title3.")] string? title = null,
        [Description("true = only up-to-date drawings, false = only out-of-date ones.")] bool? up_to_date = null,
        [Description("true = only issued, false = only not issued.")] bool? issued = null,
        [Description("Only drawings modified on/after this date (e.g. 2026-11-19).")] string? modified_after = null,
        [Description("Only drawings modified on/before this date.")] string? modified_before = null,
        [Description("Skip this many matches (paging).")] int offset = 0,
        [Description("Maximum drawings to return (1-1000).")] int limit = 200,
        [Description("Include Tekla's plot file name (one extra Tekla call per returned drawing).")] bool include_plot_file_name = true,
        [Description("Include sheet size (one extra Tekla call per returned drawing).")] bool include_sheet_size = true,
        [Description("Ignore the 2-minute cache and re-read all drawings from Tekla.")] bool refresh = false,
        CancellationToken ct = default)
    {
        try
        {
            var p = new ListDrawingsParams
            {
                Filter = ToolArgs.Filter(kinds, mark, name, title, up_to_date, issued, modified_after, modified_before),
                Offset = ToolArgs.Range(offset, 0, int.MaxValue, "offset"),
                Limit = ToolArgs.Range(limit, 1, MaxListLimit, "limit"),
                IncludePlotFileName = include_plot_file_name,
                IncludeSheetSize = include_sheet_size,
                Refresh = refresh,
            };
            return gate.CallAsync(BridgeMethods.ListDrawings, p, TimeSpan.FromMinutes(5), null, ct);
        }
        catch (ToolArgumentException ex)
        {
            return Task.FromResult(ToolResults.Error(ErrorCodes.InvalidArgument, ex.Message));
        }
    }

    [McpServerTool(Name = "print_drawings_pdf", Title = "Print drawings to PDF", ReadOnly = false, Idempotent = false, Destructive = true, OpenWorld = false)]
    [Description("Print drawings to PDF files with Tekla's own printing (DrawingHandler.PrintDrawing). " + SelectionHelp + " " + OutputHelp +
                 " Never saves or modifies the model.")]
    public Task<CallToolResult> PrintDrawingsPdf(
        [Description("Absolute target folder, e.g. C:\\Out\\PDF.")] string output_dir,
        [Description("Drawing ids from list_drawings.")] string[]? drawing_ids = null,
        [Description("Use the drawings selected in Tekla's Document manager.")] bool use_tekla_selection = false,
        [Description("Select every drawing in the model (explicit opt-in).")] bool all_drawings = false,
        [Description(KindsHelp)] string[]? kinds = null,
        [Description("Mark wildcard.")] string? mark = null,
        [Description("Name wildcard.")] string? name = null,
        [Description("Title wildcard.")] string? title = null,
        [Description("Filter on up-to-date status.")] bool? up_to_date = null,
        [Description("Replace existing files. Default false = refuse if any target exists.")] bool overwrite = false,
        [Description("Keep existing files and skip those drawings (resume).")] bool skip_existing = false,
        [Description("File name template without extension.")] string name_template = OutputNaming.DefaultTemplate,
        [Description("Write into per-kind sub folders.")] bool group_by_kind = false,
        [Description("Optional folder names per kind, e.g. {\"single\":\"3-Single Drawings\"}.")] Dictionary<string, string>? kind_folders = null,
        [Description("Auto, A0, A1, A2, A3, A4, A5.")] string paper_size = "Auto",
        [Description("Color, BlackAndWhite, GreyScale.")] string color = "Color",
        [Description("Auto, Landscape, Portrait.")] string orientation = "Auto",
        [Description("Only report planned file paths; write nothing.")] bool dry_run = false,
        [Description("Batch start within the selection (sorted by kind, then mark).")] int offset = 0,
        [Description("Batch size (1-300).")] int limit = 50,
        [Description("Run every batch until next_offset is null, in this one call.")] bool all_batches = false,
        [Description(OutputRunner.DetailHelp)] string result_detail = OutputRunner.DetailAuto,
        IProgress<ProgressNotificationValue>? progress = null,
        CancellationToken ct = default)
    {
        try
        {
            var p = new PrintPdfParams
            {
                PaperSize = paper_size,
                Color = color,
                Orientation = orientation,
            };
            FillOutput(p, output_dir, drawing_ids, use_tekla_selection, all_drawings, kinds, mark, name, title, up_to_date, overwrite,
                skip_existing, name_template, group_by_kind, kind_folders, dry_run, offset, limit, MaxPdfBatch);
            return OutputRunner.RunAsync(gate, BridgeMethods.PrintPdf, p, all_batches, OutputRunner.ParseDetail(result_detail), PdfIdle, progress, ct);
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

    [McpServerTool(Name = "export_drawings_dwg", Title = "Export drawings to DWG", ReadOnly = false, Idempotent = false, Destructive = true, OpenWorld = false)]
    [Description("Export drawings to 2D DWG with Tekla's own drawing DWG engine (the one behind File > Export > Drawings), one drawing at a " +
                 "time, using layer rules from a Tekla *.dwgsetting file (default \"standard\"). No drawing may be open in Tekla: like the " +
                 "Export dialog, the engine opens and closes each drawing in the background. Drawings Tekla refuses to open (e.g. numbering " +
                 "not up to date) are reported as failed; the tool never updates drawings or runs numbering. " + SelectionHelp + " " + OutputHelp)]
    public Task<CallToolResult> ExportDrawingsDwg(
        [Description("Absolute target folder, e.g. C:\\Out\\DWG.")] string output_dir,
        [Description("Drawing ids from list_drawings.")] string[]? drawing_ids = null,
        [Description("Use the drawings selected in Tekla's Document manager.")] bool use_tekla_selection = false,
        [Description("Select every drawing in the model (explicit opt-in).")] bool all_drawings = false,
        [Description(KindsHelp)] string[]? kinds = null,
        [Description("Mark wildcard.")] string? mark = null,
        [Description("Name wildcard.")] string? name = null,
        [Description("Title wildcard.")] string? title = null,
        [Description("Filter on up-to-date status.")] bool? up_to_date = null,
        [Description("Replace existing files. Default false = refuse if any target exists.")] bool overwrite = false,
        [Description("Keep existing files and skip those drawings (resume).")] bool skip_existing = false,
        [Description("File name template without extension.")] string name_template = OutputNaming.DefaultTemplate,
        [Description("Write into per-kind sub folders (RA package layout).")] bool group_by_kind = false,
        [Description("Optional folder names per kind, e.g. {\"single\":\"3-Single Drawings\"}.")] Dictionary<string, string>? kind_folders = null,
        [Description("AutoCAD format: 2000, 2004, 2007, 2010, 2013. Empty = from the settings file.")] string? dwg_version = null,
        [Description("Tekla DWG export settings name (e.g. \"standard\") or absolute *.dwgsetting path.")] string settings = "standard",
        [Description("Only report planned file paths; write nothing.")] bool dry_run = false,
        [Description("Batch start within the selection (sorted by kind, then mark).")] int offset = 0,
        [Description("Batch size (1-200). Large GA drawings can take a minute each.")] int limit = 20,
        [Description("Run every batch until next_offset is null, in this one call.")] bool all_batches = false,
        [Description(OutputRunner.DetailHelp)] string result_detail = OutputRunner.DetailAuto,
        IProgress<ProgressNotificationValue>? progress = null,
        CancellationToken ct = default)
    {
        try
        {
            var p = new ExportDwgParams
            {
                DwgVersion = ToolArgs.Blank(dwg_version),
                Settings = string.IsNullOrWhiteSpace(settings) ? "standard" : settings.Trim(),
            };
            if (p.DwgVersion != null)
            {
                DwgVersions.ToKey(p.DwgVersion);
            }

            FillOutput(p, output_dir, drawing_ids, use_tekla_selection, all_drawings, kinds, mark, name, title, up_to_date, overwrite,
                skip_existing, name_template, group_by_kind, kind_folders, dry_run, offset, limit, MaxDwgBatch);
            return OutputRunner.RunAsync(gate, BridgeMethods.ExportDwg, p, all_batches, OutputRunner.ParseDetail(result_detail), DwgIdle, progress, ct,
                DwgCancelGrace);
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

    /// <summary>Validates and fills the shared output options (also re-validated by the bridge).</summary>
    private static void FillOutput(OutputOptions p, string outputDir, string[]? ids, bool useTeklaSelection, bool allDrawings, string[]? kinds,
        string? mark, string? name, string? title, bool? upToDate, bool overwrite, bool skipExisting, string nameTemplate, bool groupByKind,
        Dictionary<string, string>? kindFolders, bool dryRun, int offset, int limit, int maxBatch)
    {
        p.OutputDir = OutputDirectoryPolicy.Normalize(outputDir, OutputPathRules.FromEnvironment());
        p.Selection = ToolArgs.Selection(ids, useTeklaSelection, allDrawings, ToolArgs.Filter(kinds, mark, name, title, upToDate));
        if (overwrite && skipExisting)
        {
            throw new ToolArgumentException("overwrite and skip_existing cannot both be true.");
        }

        p.Overwrite = overwrite;
        p.SkipExisting = skipExisting;
        p.NameTemplate = string.IsNullOrWhiteSpace(nameTemplate) ? OutputNaming.DefaultTemplate : nameTemplate.Trim();
        OutputNaming.Validate(p.NameTemplate);
        p.GroupByKind = groupByKind;
        p.KindFolders = kindFolders;
        if (kindFolders != null)
        {
            OutputPlanner.KindFolders(kindFolders);
        }

        p.DryRun = dryRun;
        p.Offset = ToolArgs.Range(offset, 0, int.MaxValue, "offset");
        p.Limit = ToolArgs.Range(limit, 1, maxBatch, "limit");
    }
}
