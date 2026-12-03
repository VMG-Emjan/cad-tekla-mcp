using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Tekla.Structures.Geometry3d;
using Tekla.Structures.Model;
using TeklaMcp.Core.Contracts;
using TeklaMcp.Core.Drawings;
using TeklaMcp.Core.Geometry;
using TeklaMcp.Core.Output;
using TeklaMcp.Core.Protocol;
using TeklaModel = Tekla.Structures.Model.Model;

namespace TeklaMcp.Bridge.Services
{
    /// <summary>query_parts: parts in a global box or grid range. Read-only (no work plane changes).</summary>
    internal static class PartService
    {
        public const int MaxLimit = 2000;
        public const int MaxCandidates = 20000;

        public static QueryPartsResult Query(TeklaSession session, QueryPartsParams p, CancellationToken cancellation)
        {
            session.EnsureModelOpen();
            TeklaModel model = session.Model;
            TransformationPlane plane = model.GetWorkPlaneHandler().GetCurrentTransformationPlane();
            Matrix toGlobal = plane.TransformationMatrixToGlobal;
            Matrix toLocal = plane.TransformationMatrixToLocal;
            bool globalPlane = Convert.IsIdentity(toGlobal);

            var result = new QueryPartsResult();
            result.Box = ResolveBox(model, p, toGlobal, result);
            if (!globalPlane)
            {
                result.Warnings.Add("The current work plane is not global; the box was converted and results are reported in global coordinates.");
            }

            Box3 localBox = globalPlane ? result.Box : Transforms.Aabb(Transforms.Corners(result.Box).Select(c => Convert.ToVec(toLocal.Transform(Convert.ToPoint(c)))));
            var candidates = new List<Part>();
            var bounds = new Dictionary<int, Box3>();
            ModelObjectEnumerator e = model.GetModelObjectSelector().GetObjectsByBoundingBox(Convert.ToPoint(localBox.Min), Convert.ToPoint(localBox.Max));
            while (e.MoveNext())
            {
                cancellation.ThrowIfCancellationRequested();
                if (!(e.Current is Part part) || !Matches(part, p))
                {
                    continue;
                }

                if (candidates.Count >= MaxCandidates)
                {
                    throw new BridgeException(ErrorCodes.InvalidArgument,
                        "More than " + MaxCandidates + " parts are in this region; use a smaller box/grid range or filters (profile, name, class).");
                }

                // Tekla's box search is approximate (it can return nearby objects): keep only real intersections.
                if (p.Exact)
                {
                    Box3? b = GlobalBounds(part, toGlobal);
                    if (b != null)
                    {
                        if (!Transforms.Intersects(b, result.Box))
                        {
                            continue;
                        }

                        bounds[part.Identifier.ID] = b;
                    }
                }

                candidates.Add(part);
            }

            List<Part> sorted = candidates
                .OrderBy(x => x.Profile?.ProfileString ?? "", StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Name ?? "", StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Identifier.ID)
                .ToList();

            result.Matched = sorted.Count;
            result.CountsByProfile = sorted.GroupBy(x => x.Profile?.ProfileString ?? "").OrderByDescending(g => g.Count())
                .ToDictionary(g => g.Key, g => g.Count());
            List<Part> window = Paging.Window(sorted, p.Offset, p.Limit, MaxLimit, out int? next);
            result.Offset = p.Offset;
            result.Returned = window.Count;
            result.NextOffset = next;
            result.Parts = window.Select(x => ToRecord(x, p.IncludeGeometry, toGlobal, bounds)).ToList();
            if (!p.Exact)
            {
                result.Warnings.Add("exact=false: Tekla's approximate box search was used; some parts may lie just outside the box.");
            }
            return result;
        }

        private static Box3 ResolveBox(TeklaModel model, QueryPartsParams p, Matrix toGlobal, QueryPartsResult result)
        {
            bool hasBox = p.Box != null;
            bool hasGrid = !string.IsNullOrWhiteSpace(p.Grid);
            if (hasBox == hasGrid)
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "Give exactly one of box or grid (e.g. grid \"G/2-6\").");
            }

            if (hasBox)
            {
                return Transforms.Normalize(p.Box);
            }

            List<GridDefinition> grids = ReadGrids(model, toGlobal);
            GridBox gb = GridSpecResolver.Resolve(p.Grid!, grids, p.LineDepthMm, p.MarginMm, p.ZMinMm, p.ZMaxMm, p.GridIndex);
            result.GridResolution = gb.Description;
            if (gb.Rotated)
            {
                result.Warnings.Add("The grid is rotated; the global search box is the bounding box of the rotated grid box and may include extra parts.");
            }

            return gb.GlobalBox;
        }

        internal static List<GridDefinition> ReadGrids(TeklaModel model, Matrix toGlobal)
        {
            var grids = new List<GridDefinition>();
            ModelObjectEnumerator e = model.GetModelObjectSelector().GetAllObjectsWithType(ModelObject.ModelObjectEnum.GRID);
            int index = 0;
            while (e.MoveNext())
            {
                if (!(e.Current is Grid g))
                {
                    continue;
                }

                CoordinateSystem cs = g.GetCoordinateSystem();
                var frame = new CoordinateSystemInfo
                {
                    Origin = Convert.ToVec(toGlobal.Transform(cs.Origin)),
                    AxisX = Convert.ToVec(new Vector(toGlobal.Transform(cs.Origin + cs.AxisX) - toGlobal.Transform(cs.Origin))),
                    AxisY = Convert.ToVec(new Vector(toGlobal.Transform(cs.Origin + cs.AxisY) - toGlobal.Transform(cs.Origin))),
                };
                grids.Add(GridDefinition.FromTeklaStrings(index++, g.CoordinateX, g.LabelX, g.CoordinateY, g.LabelY, g.CoordinateZ, g.LabelZ, frame));
            }

            return grids;
        }

        private static bool Matches(Part part, QueryPartsParams p)
        {
            if (!Wildcard.IsMatch(part.Name, p.Name) || !Wildcard.IsMatch(part.Profile?.ProfileString, p.Profile) ||
                !Wildcard.IsMatch(part.Class, p.Class) || !Wildcard.IsMatch(part.Material?.MaterialString, p.Material))
            {
                return false;
            }

            if (p.Phase.HasValue)
            {
                return part.GetPhase(out Phase phase) && phase.PhaseNumber == p.Phase.Value;
            }

            return true;
        }

        private static Box3? GlobalBounds(Part part, Matrix toGlobal)
        {
            try
            {
                Solid solid = part.GetSolid();
                var local = new Box3 { Min = Convert.ToVec(solid.MinimumPoint), Max = Convert.ToVec(solid.MaximumPoint) };
                return Transforms.Aabb(Transforms.Corners(local).Select(c => Convert.ToVec(toGlobal.Transform(Convert.ToPoint(c)))));
            }
            catch (Exception ex)
            {
                Log.Info("solid of part " + part.Identifier.ID + ": " + ex.Message);
                return null;
            }
        }

        private static PartRecord ToRecord(Part part, bool geometry, Matrix toGlobal, Dictionary<int, Box3> knownBounds)
        {
            var r = new PartRecord
            {
                Guid = part.Identifier.GUID.ToString(),
                Id = part.Identifier.ID,
                Type = part.GetType().Name,
                Name = part.Name ?? "",
                Profile = part.Profile?.ProfileString ?? "",
                Material = part.Material?.MaterialString ?? "",
                Class = part.Class ?? "",
                Finish = part.Finish ?? "",
                PartMark = ReportString(part, "PART_POS"),
                AssemblyMark = ReportString(part, "ASSEMBLY_POS"),
            };

            if (part.GetPhase(out Phase phase))
            {
                r.PhaseNumber = phase.PhaseNumber;
                r.PhaseName = phase.PhaseName;
            }

            double length = 0;
            if (part.GetReportProperty("LENGTH", ref length) && length > 0)
            {
                r.LengthMm = Math.Round(length, 1);
            }

            if (!geometry)
            {
                return r;
            }

            if (part is Beam beam)
            {
                r.Start = Convert.ToVec(toGlobal.Transform(beam.StartPoint));
                r.End = Convert.ToVec(toGlobal.Transform(beam.EndPoint));
            }

            r.Bounds = knownBounds.TryGetValue(part.Identifier.ID, out Box3? b) ? b : GlobalBounds(part, toGlobal);
            return r;
        }

        private static string? ReportString(Part part, string property)
        {
            string value = "";
            return part.GetReportProperty(property, ref value) && value.Length > 0 ? value : null;
        }
    }
}
