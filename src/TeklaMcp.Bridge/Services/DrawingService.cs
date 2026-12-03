using System;
using System.Collections.Generic;
using System.Linq;
using Tekla.Structures;
using Tekla.Structures.Drawing;
using Tekla.Structures.DrawingInternal;
using TeklaMcp.Core.Contracts;
using TeklaMcp.Core.Drawings;
using TeklaMcp.Core.Output;
using TeklaMcp.Core.Protocol;
using TeklaMcp.Core.Text;

namespace TeklaMcp.Bridge.Services
{
    /// <summary>Reads the drawing list (never modifies drawings).</summary>
    internal static class DrawingService
    {
        public const int MaxListLimit = 1000;

        /// <summary>Reading all drawings costs ~20 ms per drawing over the Open API, so the list is cached briefly.</summary>
        private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(120);

        private static List<(Drawing Drawing, DrawingRecord Record)>? _cache;
        private static string _cacheModel = "";
        private static DateTime _cacheAtUtc;

        public static ListDrawingsResult List(TeklaSession session, ListDrawingsParams p)
        {
            session.EnsureModelOpen();
            List<(Drawing Drawing, DrawingRecord Record)> all = ReadAll(session, p.Refresh);
            var drawingOf = all.ToDictionary(a => a.Record, a => a.Drawing);
            List<DrawingRecord> matched = DrawingKinds.Sort(all.Select(a => a.Record).Where(r => DrawingFilterLogic.Matches(p.Filter, r)));
            List<DrawingRecord> cachedWindow = Paging.Window(matched, p.Offset, p.Limit, MaxListLimit, out int? next);
            var window = new List<DrawingRecord>(cachedWindow.Count);
            foreach (DrawingRecord cached in cachedWindow)
            {
                // Enrich a copy: the cached records must not keep fields from an earlier call.
                DrawingRecord r = cached.Clone();
                r.PlotFileName = null;
                Enrich(drawingOf[cached], r, p.IncludePlotFileName, p.IncludeSheetSize);
                window.Add(r);
            }

            return new ListDrawingsResult
            {
                TotalInModel = all.Count,
                Matched = matched.Count,
                Offset = p.Offset,
                Returned = window.Count,
                NextOffset = next,
                CountsByKind = matched.GroupBy(d => DrawingKinds.Key(d.Kind)).ToDictionary(g => g.Key, g => g.Count()),
                Drawings = window,
                CacheAgeSeconds = (int)(DateTime.UtcNow - _cacheAtUtc).TotalSeconds,
            };
        }

        /// <summary>Enumerates every drawing with its cheap properties (no plot name / sheet size, see <see cref="Enrich"/>).</summary>
        public static List<(Drawing Drawing, DrawingRecord Record)> ReadAll(TeklaSession session, bool refresh = false)
        {
            string model = session.Model.GetInfo()?.ModelPath ?? "";
            if (!refresh && _cache != null && string.Equals(model, _cacheModel, StringComparison.OrdinalIgnoreCase) &&
                DateTime.UtcNow - _cacheAtUtc < CacheTtl)
            {
                return _cache;
            }

            var result = new List<(Drawing, DrawingRecord)>();
            DrawingEnumerator e = session.Drawings.GetDrawings();
            while (e.MoveNext())
            {
                Drawing d = e.Current;
                if (d != null)
                {
                    result.Add((d, ToRecord(d)));
                }
            }

            _cache = result;
            _cacheModel = model;
            _cacheAtUtc = DateTime.UtcNow;
            return result;
        }

        /// <summary>
        /// Resolves a selection (ids, Tekla selection or filter) to sorted drawings. Output jobs always re-read the
        /// drawing list (refresh) so status filters and newly created drawings are current.
        /// </summary>
        public static List<(Drawing Drawing, DrawingRecord Record)> Select(TeklaSession session, DrawingSelection? selection, List<string> warnings)
        {
            DrawingSelectionLogic.Validate(selection);
            var all = ReadAll(session, refresh: true).Select(a => (Drawing: a.Drawing, Record: a.Record.Clone())).ToList();
            var byId = all.ToDictionary(a => a.Record.Id, a => a, StringComparer.OrdinalIgnoreCase);

            List<DrawingRecord> picked;
            if (selection!.UseTeklaSelection)
            {
                var selectedIds = new List<string>();
                DrawingEnumerator sel = session.Drawings.GetDrawingSelector().GetSelected();
                while (sel.MoveNext())
                {
                    if (sel.Current != null)
                    {
                        selectedIds.Add(IdOf(sel.Current));
                    }
                }

                if (selectedIds.Count == 0)
                {
                    throw new BridgeException(ErrorCodes.InvalidArgument, "No drawings are selected in Tekla's Document manager / drawing list.");
                }

                var missing = selectedIds.Where(id => !byId.ContainsKey(id)).ToList();
                if (missing.Count > 0)
                {
                    throw new BridgeException(ErrorCodes.NotFound,
                        missing.Count + " selected drawing(s) were not found in the drawing list; try again.", new { missing_ids = missing });
                }

                picked = DrawingKinds.Sort(selectedIds.Distinct(StringComparer.OrdinalIgnoreCase).Select(id => byId[id].Record));
            }
            else
            {
                picked = DrawingSelectionLogic.Apply(selection, all.Select(a => a.Record).ToList(), out List<string> unknown);
                if (unknown.Count > 0)
                {
                    throw new BridgeException(ErrorCodes.NotFound, unknown.Count + " drawing id(s) not found: " + DrawingSelectionLogic.Describe(unknown),
                        new { unknown_ids = unknown });
                }
            }

            if (picked.Count == 0)
            {
                warnings.Add("The selection matched no drawings.");
            }

            return picked.Select(r => byId[r.Id]).ToList();
        }

        public static string IdOf(Drawing d)
        {
            Identifier id = d.GetIdentifier();
            return id.GUID != Guid.Empty ? id.GUID.ToString() : "id:" + id.ID;
        }

        private static DrawingRecord ToRecord(Drawing d)
        {
            string typeName = d.GetType().Name;
            string status = d.UpToDateStatus.ToString();
            var r = new DrawingRecord
            {
                Id = IdOf(d),
                Kind = DrawingKinds.FromTeklaTypeName(typeName),
                TypeName = typeName,
                Mark = d.Mark ?? "",
                Name = d.Name ?? "",
                Title1 = (d.Title1 ?? "").Trim(),
                Title2 = (d.Title2 ?? "").Trim(),
                Title3 = (d.Title3 ?? "").Trim(),
                Created = Convert.DateOrNull(d.CreationDate),
                Modified = Convert.DateOrNull(d.ModificationDate),
                Issued = Convert.DateOrNull(d.IssuingDate),
                LastOutput = Convert.DateOrNull(d.OutputDate),
                UpToDateStatus = status,
                IsUpToDate = DrawingKinds.IsUpToDateStatus(status),
                IsFrozen = d.IsFrozen,
                IsLocked = d.IsLocked,
                IsIssued = d.IsIssued,
                IsIssuedButModified = d.IsIssuedButModified,
                IsReadyForIssue = d.IsReadyForIssue,
                IsMasterDrawing = d.IsMasterDrawing,
            };
            return r;
        }

        /// <summary>Adds the slower properties (one Tekla round trip each) to a record.</summary>
        public static void Enrich(Drawing d, DrawingRecord r, bool includePlotFileName, bool includeSheetSize)
        {
            if (includeSheetSize)
            {
                try
                {
                    Size size = d.Layout.SheetSize;
                    r.SheetWidthMm = Convert.PositiveOrNull(size.Width);
                    r.SheetHeightMm = Convert.PositiveOrNull(size.Height);
                    r.SheetSize = SheetSizes.Describe(r.SheetWidthMm, r.SheetHeightMm);
                }
                catch (Exception ex)
                {
                    Log.Info("sheet size of " + r.Mark + ": " + ex.Message);
                }
            }

            if (includePlotFileName)
            {
                try
                {
                    r.PlotFileName = TextRepair.FixMisdecoded(d.GetPlotFileName(true), TextRepair.CodePageFromEnvironment());
                }
                catch (Exception ex)
                {
                    Log.Info("plot file name of " + r.Mark + ": " + ex.Message);
                }
            }
        }
    }
}
