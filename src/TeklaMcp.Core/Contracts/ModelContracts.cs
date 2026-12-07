using System.Collections.Generic;

namespace TeklaMcp.Core.Contracts
{
    /// <summary>A 3D point / vector in millimetres (global coordinates unless stated otherwise).</summary>
    public sealed class Vec3
    {
        public Vec3()
        {
        }

        public Vec3(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }

        public override string ToString() => "(" + X.ToString("0.##") + ", " + Y.ToString("0.##") + ", " + Z.ToString("0.##") + ")";
    }

    public sealed class Box3
    {
        public Vec3 Min { get; set; } = new Vec3();
        public Vec3 Max { get; set; } = new Vec3();
    }

    public sealed class CoordinateSystemInfo
    {
        public Vec3 Origin { get; set; } = new Vec3();
        public Vec3 AxisX { get; set; } = new Vec3(1, 0, 0);
        public Vec3 AxisY { get; set; } = new Vec3(0, 1, 0);
    }

    // ---------------------------------------------------------------- views

    public sealed class ListViewsParams
    {
        /// <summary>all (saved + open), visible (open in Tekla now).</summary>
        public string Scope { get; set; } = "all";

        /// <summary>Optional wildcard on view name.</summary>
        public string? Name { get; set; }
    }

    public sealed class ViewSummary
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public bool Visible { get; set; }
        public bool Shared { get; set; }
        public double DepthUp { get; set; }
        public double DepthDown { get; set; }
        public Box3? WorkArea { get; set; }
        public string Projection { get; set; } = "";
    }

    public sealed class GetViewParams
    {
        public string? Name { get; set; }
        public int? Id { get; set; }
    }

    public sealed class ViewDetails
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public bool Visible { get; set; }
        public bool Shared { get; set; }
        public double DepthUp { get; set; }
        public double DepthDown { get; set; }
        public Box3? WorkArea { get; set; }
        public string Projection { get; set; } = "";
        public string DisplayType { get; set; } = "";
        public string Rendering { get; set; } = "";
        public string Filter { get; set; } = "";
        public string Representation { get; set; } = "";
        public CoordinateSystemInfo? ViewCoordinateSystem { get; set; }
        public CoordinateSystemInfo? DisplayCoordinateSystem { get; set; }
        public Dictionary<string, string> Visibility { get; set; } = new Dictionary<string, string>();
        public string Note { get; set; } = "Depth and work area are in view coordinates (mm), read-only.";
    }

    public sealed class ListViewsResult
    {
        public int Count { get; set; }
        public List<ViewSummary> Views { get; set; } = new List<ViewSummary>();
    }

    // ---------------------------------------------------------------- parts

    public sealed class QueryPartsParams
    {
        /// <summary>Global box in mm. Either this or <see cref="Grid"/> is required.</summary>
        public Box3? Box { get; set; }

        /// <summary>Grid spec such as "G/2-6" (line G between lines 2 and 6) or "2-6/A-C".</summary>
        public string? Grid { get; set; }

        /// <summary>Half thickness (mm) around a single grid line, e.g. "G" → G ± line_depth_mm.</summary>
        public double LineDepthMm { get; set; } = 1000;

        /// <summary>Extra margin (mm) added to both ends of a grid range.</summary>
        public double MarginMm { get; set; } = 100;

        public double? ZMinMm { get; set; }
        public double? ZMaxMm { get; set; }

        /// <summary>Index into the model's grids when a grid label exists in several grids.</summary>
        public int? GridIndex { get; set; }

        /// <summary>Wildcards (case-insensitive).</summary>
        public string? Name { get; set; }
        public string? Profile { get; set; }
        public string? Class { get; set; }
        public string? Material { get; set; }

        public int? Phase { get; set; }

        public bool IncludeGeometry { get; set; } = true;

        /// <summary>Keep only parts whose solid bounds really intersect the box (Tekla's box search is approximate).</summary>
        public bool Exact { get; set; } = true;

        public int Offset { get; set; }
        public int Limit { get; set; } = 200;
    }

    public sealed class PartRecord
    {
        public string Guid { get; set; } = "";
        public int Id { get; set; }
        public string Type { get; set; } = "";
        public string Name { get; set; } = "";
        public string Profile { get; set; } = "";
        public string Material { get; set; } = "";
        public string Class { get; set; } = "";
        public string Finish { get; set; } = "";
        public int? PhaseNumber { get; set; }
        public string? PhaseName { get; set; }
        public string? PartMark { get; set; }
        public string? AssemblyMark { get; set; }
        public Vec3? Start { get; set; }
        public Vec3? End { get; set; }
        public Box3? Bounds { get; set; }
        public double? LengthMm { get; set; }
    }

    public sealed class QueryPartsResult
    {
        public Box3 Box { get; set; } = new Box3();
        public string? GridResolution { get; set; }
        public int Matched { get; set; }
        public int Offset { get; set; }
        public int Returned { get; set; }
        public int? NextOffset { get; set; }
        public Dictionary<string, int> CountsByProfile { get; set; } = new Dictionary<string, int>();
        public List<PartRecord> Parts { get; set; } = new List<PartRecord>();
        public List<string> Warnings { get; set; } = new List<string>();
    }

    // ---------------------------------------------------------------- status & macros

    public sealed class BridgeStatus
    {
        public bool Connected { get; set; }
        public string? TeklaVersion { get; set; }
        public string? BuildNumber { get; set; }
        public string? ModelName { get; set; }
        public string? ModelPath { get; set; }
        public bool? SharedModel { get; set; }
        public bool? SingleUserModel { get; set; }
        public int? CurrentPhase { get; set; }
        public string? ProjectName { get; set; }
        public string? ProjectNumber { get; set; }
        public string? OpenDrawing { get; set; }

        /// <summary>unknown (may be the user's), left_by_interrupted_export, export_running; null when no drawing is open.</summary>
        public string? OpenDrawingOrigin { get; set; }

        /// <summary>What to do about the open drawing, when its origin is known.</summary>
        public string? OpenDrawingNote { get; set; }
        public string? MacroDirectory { get; set; }
        public string? PlotDirectory { get; set; }
        public int BridgeProcessId { get; set; }
    }

    public sealed class RunMacroParams
    {
        /// <summary>Macro file name, e.g. "MyMacro.cs" (no folders).</summary>
        public string Name { get; set; } = "";

        /// <summary>modeling or drawings sub folder of the macro directory.</summary>
        public string Scope { get; set; } = "modeling";

        public bool Wait { get; set; } = true;

        public int TimeoutSeconds { get; set; } = 300;
    }

    public sealed class RunMacroResult
    {
        public string MacroPath { get; set; } = "";
        public string Sha256 { get; set; } = "";
        public bool Started { get; set; }

        /// <summary>True only when the bridge saw the macro finish.</summary>
        public bool Completed { get; set; }

        /// <summary>True when the macro was still running when the call returned.</summary>
        public bool StillRunning { get; set; }
        public long ElapsedMs { get; set; }
        public List<string> Notes { get; set; } = new List<string>();
    }
}
