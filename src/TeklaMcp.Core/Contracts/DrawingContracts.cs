using System;
using System.Collections.Generic;

namespace TeklaMcp.Core.Contracts
{
    /// <summary>Drawing category as used by the tools (independent of Tekla's internal enum).</summary>
    public enum DrawingKind
    {
        Unknown,
        Ga,
        Assembly,
        Single,
        CastUnit,
        Multi,
    }

    /// <summary>One drawing as reported by list_drawings (and used for output planning).</summary>
    public sealed class DrawingRecord
    {
        public string Id { get; set; } = "";
        public DrawingKind Kind { get; set; }
        public string TypeName { get; set; } = "";
        public string Mark { get; set; } = "";
        public string Name { get; set; } = "";
        public string Title1 { get; set; } = "";
        public string Title2 { get; set; } = "";
        public string Title3 { get; set; } = "";
        public double? SheetWidthMm { get; set; }
        public double? SheetHeightMm { get; set; }
        public string? SheetSize { get; set; }
        public DateTime? Created { get; set; }
        public DateTime? Modified { get; set; }
        public DateTime? Issued { get; set; }
        public DateTime? LastOutput { get; set; }
        public string UpToDateStatus { get; set; } = "";
        public bool IsUpToDate { get; set; }
        public bool IsFrozen { get; set; }
        public bool IsLocked { get; set; }
        public bool IsIssued { get; set; }
        public bool IsIssuedButModified { get; set; }
        public bool IsReadyForIssue { get; set; }
        public bool IsMasterDrawing { get; set; }
        public string? PlotFileName { get; set; }

        /// <summary>Shallow copy (records are cached by the bridge; callers enrich copies).</summary>
        public DrawingRecord Clone() => (DrawingRecord)MemberwiseClone();
    }

    /// <summary>Filter for list_drawings and for selecting drawings to print/export. All conditions AND-ed.</summary>
    public sealed class DrawingFilter
    {
        /// <summary>Drawing kinds to include; empty = all.</summary>
        public List<DrawingKind>? Kinds { get; set; }

        /// <summary>Wildcard (* ?) on mark, case-insensitive. Brackets in marks are ignored ("[A1]" matches "A1").</summary>
        public string? Mark { get; set; }

        /// <summary>Wildcard on drawing name.</summary>
        public string? Name { get; set; }

        /// <summary>Wildcard matched against title1, title2 and title3 (any).</summary>
        public string? Title { get; set; }

        /// <summary>true = only up to date, false = only out of date, null = both.</summary>
        public bool? UpToDate { get; set; }

        public bool? Issued { get; set; }

        public bool? Frozen { get; set; }

        public DateTime? ModifiedAfter { get; set; }

        public DateTime? ModifiedBefore { get; set; }
    }

    /// <summary>Which drawings an output operation acts on. Exactly one of the three must be given.</summary>
    public sealed class DrawingSelection
    {
        /// <summary>Drawing ids (GUIDs) from list_drawings.</summary>
        public List<string>? Ids { get; set; }

        /// <summary>Use the drawings currently selected in Tekla's Document manager / drawing list.</summary>
        public bool UseTeklaSelection { get; set; }

        /// <summary>Filter; an empty filter object means "all drawings".</summary>
        public DrawingFilter? Filter { get; set; }
    }

    public sealed class ListDrawingsParams
    {
        public DrawingFilter? Filter { get; set; }
        public int Offset { get; set; }
        public int Limit { get; set; } = 500;
        public bool IncludePlotFileName { get; set; } = true;
        public bool IncludeSheetSize { get; set; } = true;

        /// <summary>Re-read the drawing list from Tekla instead of using the bridge cache (2 min).</summary>
        public bool Refresh { get; set; }
    }

    public sealed class ListDrawingsResult
    {
        public int TotalInModel { get; set; }
        public int Matched { get; set; }
        public int Offset { get; set; }
        public int Returned { get; set; }
        public int? NextOffset { get; set; }
        public Dictionary<string, int> CountsByKind { get; set; } = new Dictionary<string, int>();
        public List<DrawingRecord> Drawings { get; set; } = new List<DrawingRecord>();

        /// <summary>Age of the cached drawing list in seconds (use refresh=true for a fresh read).</summary>
        public int CacheAgeSeconds { get; set; }
    }

    /// <summary>Options shared by print_drawings_pdf and export_drawings_dwg.</summary>
    public class OutputOptions
    {
        public DrawingSelection? Selection { get; set; }

        /// <summary>Absolute target folder. Created if missing. Nothing is written outside it.</summary>
        public string OutputDir { get; set; } = "";

        /// <summary>Replace files that already exist. When false (and skip_existing false), any existing target aborts the call.</summary>
        public bool Overwrite { get; set; }

        /// <summary>Leave existing target files untouched and report them as skipped (resume a partly done job).</summary>
        public bool SkipExisting { get; set; }

        /// <summary>File name template, see <see cref="Output.OutputNaming"/>. Extension is added automatically.</summary>
        public string NameTemplate { get; set; } = Output.OutputNaming.DefaultTemplate;

        /// <summary>Put files in per-kind sub folders (default names follow the RA package layout).</summary>
        public bool GroupByKind { get; set; }

        /// <summary>Optional overrides for the per-kind folder names, keyed by kind (ga, assembly, single, cast_unit, multi).</summary>
        public Dictionary<string, string>? KindFolders { get; set; }

        /// <summary>Only plan and report target paths; write nothing.</summary>
        public bool DryRun { get; set; }

        /// <summary>Batch window over the selected drawings (sorted by kind, then mark).</summary>
        public int Offset { get; set; }

        public int Limit { get; set; } = 100;
    }

    public sealed class PrintPdfParams : OutputOptions
    {
        /// <summary>Auto, A0..A5.</summary>
        public string PaperSize { get; set; } = "Auto";

        /// <summary>Color, BlackAndWhite, GreyScale.</summary>
        public string Color { get; set; } = "Color";

        /// <summary>Auto, Landscape, Portrait.</summary>
        public string Orientation { get; set; } = "Auto";
    }

    public sealed class ExportDwgParams : OutputOptions
    {
        /// <summary>2000, 2004, 2007, 2010, 2013 (AutoCAD file format year). Empty = take it from the settings file.</summary>
        public string? DwgVersion { get; set; }

        /// <summary>
        /// Tekla DWG export settings (*.dwgsetting, as saved in File → Export → Drawings): a name such as "standard"
        /// searched in the model and environment folders, or an absolute path. Supplies layer rules and options.
        /// </summary>
        public string Settings { get; set; } = "standard";
    }

    public sealed class OutputFile
    {
        public string DrawingId { get; set; } = "";
        public DrawingKind Kind { get; set; }
        public string Mark { get; set; } = "";
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
        public bool Existed { get; set; }
    }

    public sealed class OutputFailure
    {
        public string DrawingId { get; set; } = "";
        public string Mark { get; set; } = "";
        public string Error { get; set; } = "";
    }

    public sealed class OutputResult
    {
        public bool DryRun { get; set; }
        public string OutputDir { get; set; } = "";
        public int Selected { get; set; }
        public int Offset { get; set; }
        public int Processed { get; set; }
        public int? NextOffset { get; set; }
        public List<OutputFile> Written { get; set; } = new List<OutputFile>();
        public List<OutputFile> Skipped { get; set; } = new List<OutputFile>();
        public List<OutputFailure> Failed { get; set; } = new List<OutputFailure>();
        public List<string> Warnings { get; set; } = new List<string>();

        /// <summary>True when the run stopped early (cancel, timeout, or a drawing was opened in Tekla).</summary>
        public bool Stopped { get; set; }
        public string? StopReason { get; set; }

        /// <summary>Drawings of this batch that were not attempted because the run stopped.</summary>
        public List<string> NotAttempted { get; set; } = new List<string>();
    }
}
