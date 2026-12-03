using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using TeklaMcp.Core.Contracts;
using TeklaMcp.Core.Protocol;

namespace TeklaMcp.Core.Geometry
{
    public enum GridAxis
    {
        X,
        Y,
        Z,
    }

    public sealed class GridLine
    {
        public GridLine(string label, double coordinate)
        {
            Label = label;
            Coordinate = coordinate;
        }

        public string Label { get; }
        public double Coordinate { get; }
    }

    /// <summary>A Tekla grid reduced to plain data: lines per axis plus the grid's coordinate system.</summary>
    public sealed class GridDefinition
    {
        public int Index { get; set; }
        public Dictionary<GridAxis, List<GridLine>> Lines { get; } = new Dictionary<GridAxis, List<GridLine>>
        {
            [GridAxis.X] = new List<GridLine>(),
            [GridAxis.Y] = new List<GridLine>(),
            [GridAxis.Z] = new List<GridLine>(),
        };

        public CoordinateSystemInfo Frame { get; set; } = new CoordinateSystemInfo();

        /// <summary>Builds a definition from Tekla Grid strings. X/Y coordinates are relative (spacings), Z absolute.</summary>
        public static GridDefinition FromTeklaStrings(int index, string coordX, string labelX, string coordY, string labelY,
            string coordZ, string labelZ, CoordinateSystemInfo? frame = null)
        {
            var g = new GridDefinition { Index = index, Frame = frame ?? new CoordinateSystemInfo() };
            g.Lines[GridAxis.X].AddRange(GridCoordinates.Combine(GridCoordinates.Parse(coordX, relative: true), GridCoordinates.ParseLabels(labelX)));
            g.Lines[GridAxis.Y].AddRange(GridCoordinates.Combine(GridCoordinates.Parse(coordY, relative: true), GridCoordinates.ParseLabels(labelY)));
            g.Lines[GridAxis.Z].AddRange(GridCoordinates.Combine(GridCoordinates.Parse(coordZ, relative: false), GridCoordinates.ParseLabels(labelZ)));
            return g;
        }

        public string LabelsSummary() =>
            "X: " + string.Join(" ", Lines[GridAxis.X].Select(l => l.Label)) +
            " | Y: " + string.Join(" ", Lines[GridAxis.Y].Select(l => l.Label)) +
            " | Z: " + string.Join(" ", Lines[GridAxis.Z].Select(l => l.Label));
    }

    /// <summary>Parses Tekla grid coordinate strings like "0.00 4*6000.00 7500".</summary>
    public static class GridCoordinates
    {
        private static readonly Regex Repeat = new Regex(@"^(\d+)\*(.+)$", RegexOptions.CultureInvariant);

        /// <summary>
        /// relative=true (X/Y): first value is the start, following values are spacings; "n*d" adds n spacings of d.
        /// relative=false (Z): plain values are absolute; "n*d" adds n steps of d from the previous value.
        /// </summary>
        public static List<double> Parse(string? text, bool relative)
        {
            var result = new List<double>();
            foreach (string token in (text ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                Match m = Repeat.Match(token);
                if (m.Success)
                {
                    int count = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    double step = Number(m.Groups[2].Value, text);
                    if (result.Count == 0)
                    {
                        result.Add(0);
                    }

                    for (int i = 0; i < count; i++)
                    {
                        result.Add(result[result.Count - 1] + step);
                    }

                    continue;
                }

                double v = Number(token, text);
                result.Add(relative && result.Count > 0 ? result[result.Count - 1] + v : v);
            }

            return result;
        }

        public static List<string> ParseLabels(string? text) =>
            (text ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).ToList();

        /// <summary>Pairs coordinates with labels; unlabeled lines get an empty label, extra labels are ignored.</summary>
        public static List<GridLine> Combine(IReadOnlyList<double> coordinates, IReadOnlyList<string> labels) =>
            coordinates.Select((c, i) => new GridLine(i < labels.Count ? labels[i] : "", c)).ToList();

        private static double Number(string token, string? whole)
        {
            if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ||
                double.TryParse(token.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v))
            {
                return v;
            }

            throw new BridgeException(ErrorCodes.TeklaApiFailed, "Cannot read grid coordinate '" + token + "' in \"" + whole + "\".");
        }
    }

    /// <summary>Result of resolving a grid spec such as "G/2-6" into boxes.</summary>
    public sealed class GridBox
    {
        public int GridIndex { get; set; }
        public Box3 LocalBox { get; set; } = new Box3();
        public Box3 GlobalBox { get; set; } = new Box3();
        public bool Rotated { get; set; }
        public string Description { get; set; } = "";
    }

    /// <summary>Resolves "G/2-6"-style specs against the model grids.</summary>
    public static class GridSpecResolver
    {
        public const double Unbounded = 1.0e7;

        public static GridBox Resolve(string spec, IReadOnlyList<GridDefinition> grids, double lineDepthMm, double marginMm,
            double? zMinMm, double? zMaxMm, int? gridIndex)
        {
            if (string.IsNullOrWhiteSpace(spec))
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "grid spec is empty.");
            }

            if (lineDepthMm < 0 || marginMm < 0)
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "line_depth_mm and margin_mm must be >= 0.");
            }

            if (grids.Count == 0)
            {
                throw new BridgeException(ErrorCodes.NotFound, "The model has no grids.");
            }

            IEnumerable<GridDefinition> candidates = grids;
            if (gridIndex.HasValue)
            {
                candidates = grids.Where(g => g.Index == gridIndex.Value).ToList();
                if (!candidates.Any())
                {
                    throw new BridgeException(ErrorCodes.InvalidArgument, "grid_index " + gridIndex + " does not exist (0.." + (grids.Count - 1) + ").");
                }
            }

            var errors = new List<string>();
            var hits = new List<GridBox>();
            foreach (GridDefinition g in candidates)
            {
                try
                {
                    hits.Add(ResolveIn(spec, g, lineDepthMm, marginMm, zMinMm, zMaxMm));
                }
                catch (BridgeException ex)
                {
                    errors.Add("grid #" + g.Index + ": " + ex.Message + " [" + g.LabelsSummary() + "]");
                }
            }

            if (hits.Count == 0)
            {
                throw new BridgeException(ErrorCodes.NotFound, "Grid spec '" + spec + "' could not be resolved.", new { errors });
            }

            GridBox first = hits[0];
            if (hits.Skip(1).Any(h => !SameBox(h.GlobalBox, first.GlobalBox)))
            {
                throw new BridgeException(ErrorCodes.InvalidArgument,
                    "Grid spec '" + spec + "' matches several grids with different positions; pass grid_index.",
                    new { grid_indexes = hits.Select(h => h.GridIndex).ToList() });
            }

            return first;
        }

        private static GridBox ResolveIn(string spec, GridDefinition g, double depth, double margin, double? zMin, double? zMax)
        {
            var ranges = new Dictionary<GridAxis, (double Lo, double Hi, string Text)>();
            foreach (string raw in spec.Split('/'))
            {
                string token = raw.Trim();
                if (token.Length == 0)
                {
                    throw new BridgeException(ErrorCodes.InvalidArgument, "empty part in grid spec '" + spec + "'.");
                }

                var (axis, lo, hi, text) = ResolveToken(token, g, depth, margin);
                if (ranges.ContainsKey(axis))
                {
                    throw new BridgeException(ErrorCodes.InvalidArgument, "axis " + axis + " is given twice in '" + spec + "'.");
                }

                ranges[axis] = (lo, hi, text);
            }

            if (zMin.HasValue && zMax.HasValue && zMin.Value > zMax.Value)
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "z_min_mm must be <= z_max_mm.");
            }

            var local = new Box3
            {
                Min = new Vec3(Lo(ranges, GridAxis.X), Lo(ranges, GridAxis.Y), Lo(ranges, GridAxis.Z)),
                Max = new Vec3(Hi(ranges, GridAxis.X), Hi(ranges, GridAxis.Y), Hi(ranges, GridAxis.Z)),
            };

            Box3 global = Transforms.ToGlobalAabb(local, g.Frame, out bool rotated);

            // z_min_mm / z_max_mm are GLOBAL levels: clamp after transforming the grid region.
            var notes = ranges.Values.Select(r => r.Text).ToList();
            if (zMin.HasValue)
            {
                global.Min.Z = Math.Max(global.Min.Z, zMin.Value);
            }

            if (zMax.HasValue)
            {
                global.Max.Z = Math.Min(global.Max.Z, zMax.Value);
            }

            if (zMin.HasValue || zMax.HasValue)
            {
                if (global.Min.Z > global.Max.Z)
                {
                    throw new BridgeException(ErrorCodes.InvalidArgument, "The z limits do not overlap the grid range.");
                }

                notes.Add("global z " + Fmt(global.Min.Z) + ".." + Fmt(global.Max.Z));
            }

            return new GridBox
            {
                GridIndex = g.Index,
                LocalBox = local,
                GlobalBox = global,
                Rotated = rotated,
                Description = "grid #" + g.Index + ": " + string.Join("; ", notes),
            };
        }

        private static (GridAxis Axis, double Lo, double Hi, string Text) ResolveToken(string token, GridDefinition g, double depth, double margin)
        {
            var single = FindLabel(g, token);
            if (single.Count == 1)
            {
                var (axis, c) = single[0];
                return (axis, c - depth, c + depth, token + " (" + Lower(axis) + "=" + Fmt(c) + " +/-" + Fmt(depth) + ")");
            }

            if (single.Count > 1)
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "label '" + token + "' exists on several axes.");
            }

            var ranges = new List<(GridAxis Axis, double A, double B, string Left, string Right)>();
            foreach (var (left, right) in Splits(token))
            {
                foreach (var (axisL, cl) in FindLabel(g, left))
                {
                    foreach (var (axisR, cr) in FindLabel(g, right))
                    {
                        if (axisL == axisR)
                        {
                            ranges.Add((axisL, cl, cr, left, right));
                        }
                    }
                }
            }

            if (ranges.Count == 0)
            {
                throw new BridgeException(ErrorCodes.NotFound, "label or range '" + token + "' not found.");
            }

            if (ranges.Select(r => (r.Axis, r.A, r.B)).Distinct().Count() > 1)
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "range '" + token + "' is ambiguous.");
            }

            var hit = ranges[0];
            double lo = Math.Min(hit.A, hit.B) - margin;
            double hi = Math.Max(hit.A, hit.B) + margin;
            return (hit.Axis, lo, hi, hit.Left + "-" + hit.Right + " (" + Lower(hit.Axis) + "=" + Fmt(Math.Min(hit.A, hit.B)) + ".." +
                                      Fmt(Math.Max(hit.A, hit.B)) + " +" + Fmt(margin) + " margin)");
        }

        private static IEnumerable<(string Left, string Right)> Splits(string token)
        {
            int dots = token.IndexOf("..", StringComparison.Ordinal);
            if (dots > 0 && dots < token.Length - 2)
            {
                yield return (token.Substring(0, dots), token.Substring(dots + 2));
            }

            for (int i = 1; i < token.Length - 1; i++)
            {
                if (token[i] == '-' || token[i] == '~')
                {
                    yield return (token.Substring(0, i), token.Substring(i + 1));
                }
            }
        }

        private static List<(GridAxis Axis, double Coordinate)> FindLabel(GridDefinition g, string label)
        {
            var exact = new List<(GridAxis, double)>();
            var ignoreCase = new List<(GridAxis, double)>();
            foreach (var kv in g.Lines)
            {
                foreach (GridLine line in kv.Value)
                {
                    if (line.Label.Length == 0)
                    {
                        continue;
                    }

                    if (string.Equals(line.Label, label, StringComparison.Ordinal))
                    {
                        exact.Add((kv.Key, line.Coordinate));
                    }
                    else if (string.Equals(line.Label, label, StringComparison.OrdinalIgnoreCase))
                    {
                        ignoreCase.Add((kv.Key, line.Coordinate));
                    }
                }
            }

            var found = exact.Count > 0 ? exact : ignoreCase;
            // Prefer plan axes (X/Y) when a label also exists as a level (Z).
            var plan = found.Where(f => f.Item1 != GridAxis.Z).ToList();
            return (plan.Count > 0 ? plan : found).Distinct().ToList();
        }

        private static double Lo(Dictionary<GridAxis, (double Lo, double Hi, string Text)> r, GridAxis a) =>
            r.TryGetValue(a, out var v) ? v.Lo : -Unbounded;

        private static double Hi(Dictionary<GridAxis, (double Lo, double Hi, string Text)> r, GridAxis a) =>
            r.TryGetValue(a, out var v) ? v.Hi : Unbounded;

        private static bool SameBox(Box3 a, Box3 b) =>
            Math.Abs(a.Min.X - b.Min.X) < 1 && Math.Abs(a.Min.Y - b.Min.Y) < 1 && Math.Abs(a.Min.Z - b.Min.Z) < 1 &&
            Math.Abs(a.Max.X - b.Max.X) < 1 && Math.Abs(a.Max.Y - b.Max.Y) < 1 && Math.Abs(a.Max.Z - b.Max.Z) < 1;

        private static string Lower(GridAxis a) => a.ToString().ToLowerInvariant();

        internal static string Fmt(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
    }
}
