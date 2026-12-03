using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using TeklaMcp.Core.Contracts;

namespace TeklaMcp.Core.Drawings
{
    /// <summary>Maps Tekla drawing classes and user input to <see cref="DrawingKind"/>.</summary>
    public static class DrawingKinds
    {
        /// <summary>Maps a Tekla.Structures.Drawing class name (e.g. "GADrawing") to a kind.</summary>
        public static DrawingKind FromTeklaTypeName(string? typeName)
        {
            switch (typeName)
            {
                case "GADrawing": return DrawingKind.Ga;
                case "AssemblyDrawing": return DrawingKind.Assembly;
                case "SinglePartDrawing": return DrawingKind.Single;
                case "CastUnitDrawing": return DrawingKind.CastUnit;
                case "MultiDrawing": return DrawingKind.Multi;
                default: return DrawingKind.Unknown;
            }
        }

        /// <summary>Sort order used for batches: GA, assembly, single, cast unit, multi, unknown.</summary>
        public static int SortOrder(DrawingKind kind)
        {
            switch (kind)
            {
                case DrawingKind.Ga: return 0;
                case DrawingKind.Assembly: return 1;
                case DrawingKind.Single: return 2;
                case DrawingKind.CastUnit: return 3;
                case DrawingKind.Multi: return 4;
                default: return 5;
            }
        }

        /// <summary>snake_case key as used in JSON (ga, assembly, single, cast_unit, multi, unknown).</summary>
        public static string Key(DrawingKind kind)
        {
            switch (kind)
            {
                case DrawingKind.Ga: return "ga";
                case DrawingKind.Assembly: return "assembly";
                case DrawingKind.Single: return "single";
                case DrawingKind.CastUnit: return "cast_unit";
                case DrawingKind.Multi: return "multi";
                default: return "unknown";
            }
        }

        /// <summary>Default per-kind folder names (RA package layout).</summary>
        public static string DefaultFolder(DrawingKind kind)
        {
            switch (kind)
            {
                case DrawingKind.Ga: return "1-General Arrangement Drawings";
                case DrawingKind.Assembly: return "2-Assembly Drawings";
                case DrawingKind.Single: return "3-Single Drawings";
                case DrawingKind.CastUnit: return "4-Cast Unit Drawings";
                case DrawingKind.Multi: return "5-Multi Drawings";
                default: return "9-Other Drawings";
            }
        }

        /// <summary>Stable ordering for batching: kind, then mark (natural), then name, then id.</summary>
        public static List<DrawingRecord> Sort(IEnumerable<DrawingRecord> drawings) =>
            drawings
                .OrderBy(d => SortOrder(d.Kind))
                .ThenBy(d => NaturalKey(Wildcard.StripBrackets(d.Mark)), StringComparer.Ordinal)
                .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(d => d.Id, StringComparer.Ordinal)
                .ToList();

        /// <summary>"A10" → "A0000000010" so that A2 sorts before A10.</summary>
        internal static string NaturalKey(string value)
        {
            return Regex.Replace(value.ToUpperInvariant(), @"\d+", m => m.Value.PadLeft(10, '0'));
        }

        public static bool IsUpToDateStatus(string status) =>
            status == "DrawingIsUpToDate" || status == "DrawingIsUpToDateButMayNeedChecking";
    }

    /// <summary>
    /// Case-insensitive * / ? wildcard matching (culture-invariant). Linear-time greedy matcher (no regex, so no
    /// catastrophic backtracking on hostile patterns); patterns are capped at <see cref="MaxPatternLength"/>.
    /// </summary>
    public static class Wildcard
    {
        public const int MaxPatternLength = 200;

        public static bool IsMatch(string? value, string? pattern)
        {
            if (string.IsNullOrEmpty(pattern))
            {
                return true;
            }

            if (pattern!.Length > MaxPatternLength)
            {
                throw new Protocol.BridgeException(Protocol.ErrorCodes.InvalidArgument,
                    "Wildcard pattern is longer than " + MaxPatternLength + " characters.");
            }

            string s = (value ?? "").ToUpperInvariant();
            string p = pattern.ToUpperInvariant();
            int si = 0, pi = 0, star = -1, mark = 0;
            while (si < s.Length)
            {
                if (pi < p.Length && (p[pi] == '?' || p[pi] == s[si]))
                {
                    si++;
                    pi++;
                }
                else if (pi < p.Length && p[pi] == '*')
                {
                    star = pi++;
                    mark = si;
                }
                else if (star >= 0)
                {
                    pi = star + 1;
                    si = ++mark;
                }
                else
                {
                    return false;
                }
            }

            while (pi < p.Length && p[pi] == '*')
            {
                pi++;
            }

            return pi == p.Length;
        }

        /// <summary>Tekla shows marks as "[A1]"; filters and file names use "A1".</summary>
        public static string StripBrackets(string? mark)
        {
            string m = (mark ?? "").Trim();
            if (m.Length >= 2 && m[0] == '[' && m[m.Length - 1] == ']')
            {
                m = m.Substring(1, m.Length - 2).Trim();
            }

            return m;
        }
    }

    public static class DrawingFilterLogic
    {
        public static bool Matches(DrawingFilter? filter, DrawingRecord d)
        {
            if (filter == null)
            {
                return true;
            }

            if (filter.Kinds != null && filter.Kinds.Count > 0 && !filter.Kinds.Contains(d.Kind))
            {
                return false;
            }

            if (!string.IsNullOrEmpty(filter.Mark) &&
                !Wildcard.IsMatch(Wildcard.StripBrackets(d.Mark), Wildcard.StripBrackets(filter.Mark)))
            {
                return false;
            }

            if (!Wildcard.IsMatch(d.Name, filter.Name))
            {
                return false;
            }

            if (!string.IsNullOrEmpty(filter.Title) &&
                !(Wildcard.IsMatch(d.Title1, filter.Title) || Wildcard.IsMatch(d.Title2, filter.Title) || Wildcard.IsMatch(d.Title3, filter.Title)))
            {
                return false;
            }

            if (filter.UpToDate.HasValue && filter.UpToDate.Value != d.IsUpToDate)
            {
                return false;
            }

            if (filter.Issued.HasValue && filter.Issued.Value != d.IsIssued)
            {
                return false;
            }

            if (filter.Frozen.HasValue && filter.Frozen.Value != d.IsFrozen)
            {
                return false;
            }

            if (filter.ModifiedAfter.HasValue && !(d.Modified.HasValue && d.Modified.Value >= filter.ModifiedAfter.Value))
            {
                return false;
            }

            if (filter.ModifiedBefore.HasValue && !(d.Modified.HasValue && d.Modified.Value <= filter.ModifiedBefore.Value))
            {
                return false;
            }

            return true;
        }
    }

    /// <summary>Names ISO A-series sheet sizes from millimetre dimensions.</summary>
    public static class SheetSizes
    {
        private const double ToleranceMm = 3.0;

        private static readonly (string Name, double Long, double Short)[] Sizes =
        {
            ("A0", 1189, 841), ("A1", 841, 594), ("A2", 594, 420), ("A3", 420, 297), ("A4", 297, 210),
        };

        public static string? Describe(double? width, double? height)
        {
            if (!width.HasValue || !height.HasValue || width.Value <= 0 || height.Value <= 0)
            {
                return null;
            }

            double w = width.Value;
            double h = height.Value;
            double lng = Math.Max(w, h);
            double sht = Math.Min(w, h);
            string orientation = w >= h ? "landscape" : "portrait";
            foreach (var s in Sizes)
            {
                if (Math.Abs(lng - s.Long) <= ToleranceMm && Math.Abs(sht - s.Short) <= ToleranceMm)
                {
                    return s.Name + " " + orientation;
                }
            }

            return w.ToString("0", CultureInfo.InvariantCulture) + "x" + h.ToString("0", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Resolves a <see cref="DrawingSelection"/> against the full drawing list.</summary>
    public static class DrawingSelectionLogic
    {
        public static void Validate(DrawingSelection? selection)
        {
            int given = 0;
            if (selection?.Ids != null && selection.Ids.Count > 0)
            {
                given++;
            }

            if (selection?.UseTeklaSelection == true)
            {
                given++;
            }

            if (selection?.Filter != null)
            {
                given++;
            }

            if (given != 1)
            {
                throw new Protocol.BridgeException(Protocol.ErrorCodes.InvalidArgument,
                    "Specify exactly one of selection.ids, selection.use_tekla_selection or selection.filter " +
                    "(an empty filter {} selects all drawings).");
            }
        }

        /// <summary>Applies ids or filter (Tekla selection is resolved by the bridge). Reports unknown ids.</summary>
        public static List<DrawingRecord> Apply(DrawingSelection selection, IReadOnlyList<DrawingRecord> all, out List<string> unknownIds)
        {
            unknownIds = new List<string>();
            if (selection.Ids != null && selection.Ids.Count > 0)
            {
                var byId = new Dictionary<string, DrawingRecord>(StringComparer.OrdinalIgnoreCase);
                foreach (var d in all)
                {
                    byId[d.Id] = d;
                }

                var picked = new List<DrawingRecord>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string raw in selection.Ids)
                {
                    string id = (raw ?? "").Trim();
                    if (!seen.Add(id))
                    {
                        continue;
                    }

                    if (byId.TryGetValue(id, out var d))
                    {
                        picked.Add(d);
                    }
                    else
                    {
                        unknownIds.Add(id);
                    }
                }

                return DrawingKinds.Sort(picked);
            }

            return DrawingKinds.Sort(all.Where(d => DrawingFilterLogic.Matches(selection.Filter, d)));
        }

        public static string Describe(IEnumerable<string> ids, int max = 10)
        {
            var list = ids.ToList();
            var sb = new StringBuilder(string.Join(", ", list.Take(max)));
            if (list.Count > max)
            {
                sb.Append(" ... (+").Append(list.Count - max).Append(')');
            }

            return sb.ToString();
        }
    }
}
