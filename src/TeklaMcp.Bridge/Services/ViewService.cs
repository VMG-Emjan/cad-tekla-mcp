using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Tekla.Structures.Model.UI;
using TeklaMcp.Core.Contracts;
using TeklaMcp.Core.Drawings;
using TeklaMcp.Core.Protocol;

namespace TeklaMcp.Bridge.Services
{
    /// <summary>list_views / get_view_properties: model views, depth and work area. Read-only (Select only).</summary>
    internal static class ViewService
    {
        public static ListViewsResult List(TeklaSession session, ListViewsParams p)
        {
            session.EnsureModelOpen();
            var views = Enumerate(p.Scope)
                .Where(v => Wildcard.IsMatch(v.Name, p.Name))
                .Select(ToSummary)
                .OrderByDescending(v => v.Visible)
                .ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return new ListViewsResult { Count = views.Count, Views = views };
        }

        public static ViewDetails Get(TeklaSession session, GetViewParams p)
        {
            session.EnsureModelOpen();
            if (string.IsNullOrWhiteSpace(p.Name) && !p.Id.HasValue)
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "Give the view name or id (from list_views).");
            }

            List<View> all = Enumerate("all").ToList();
            List<View> hits = p.Id.HasValue
                ? all.Where(v => v.Identifier.ID == p.Id.Value).ToList()
                : all.Where(v => string.Equals(v.Name, p.Name!.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

            if (hits.Count == 0)
            {
                throw new BridgeException(ErrorCodes.NotFound, "View not found: " + (p.Name ?? "id " + p.Id),
                    new { available = all.Select(v => v.Name).Distinct().OrderBy(n => n).Take(200).ToList() });
            }

            if (hits.Count > 1)
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, hits.Count + " views are called '" + p.Name + "'; pass id instead.",
                    new { ids = hits.Select(v => v.Identifier.ID).ToList() });
            }

            return ToDetails(hits[0]);
        }

        private static IEnumerable<View> Enumerate(string? scope)
        {
            string s = (scope ?? "all").Trim().ToLowerInvariant();
            ModelViewEnumerator e;
            if (s == "all")
            {
                e = ViewHandler.GetAllViews();
            }
            else if (s == "visible")
            {
                e = ViewHandler.GetVisibleViews();
            }
            else
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "scope must be \"all\" or \"visible\".");
            }

            while (e.MoveNext())
            {
                View v = e.Current;
                if (v != null)
                {
                    v.Select();
                    yield return v;
                }
            }
        }

        private static ViewSummary ToSummary(View v) => new ViewSummary
        {
            Id = v.Identifier.ID,
            Name = v.Name,
            Visible = SafeVisible(v),
            Shared = v.SharedView,
            DepthUp = Math.Round(v.ViewDepthUp, 2),
            DepthDown = Math.Round(v.ViewDepthDown, 2),
            WorkArea = Convert.ToBox(v.WorkArea),
            Projection = v.ViewProjection.ToString(),
        };

        private static ViewDetails ToDetails(View v) => new ViewDetails
        {
            Id = v.Identifier.ID,
            Name = v.Name,
            Visible = SafeVisible(v),
            Shared = v.SharedView,
            DepthUp = Math.Round(v.ViewDepthUp, 2),
            DepthDown = Math.Round(v.ViewDepthDown, 2),
            WorkArea = Convert.ToBox(v.WorkArea),
            Projection = v.ViewProjection.ToString(),
            DisplayType = v.DisplayType.ToString(),
            Rendering = v.ViewRendering.ToString(),
            Filter = v.ViewFilter ?? "",
            Representation = v.CurrentRepresentation ?? "",
            ViewCoordinateSystem = Convert.ToInfo(v.ViewCoordinateSystem),
            DisplayCoordinateSystem = Convert.ToInfo(v.DisplayCoordinateSystem),
            Visibility = Flatten(v.VisibilitySettings),
        };

        private static bool SafeVisible(View v)
        {
            try
            {
                return v.IsVisible();
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Public scalar properties of the visibility settings as strings (read-only snapshot).</summary>
        private static Dictionary<string, string> Flatten(object? settings)
        {
            var result = new Dictionary<string, string>();
            if (settings == null)
            {
                return result;
            }

            foreach (PropertyInfo prop in settings.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!prop.CanRead || prop.GetIndexParameters().Length > 0)
                {
                    continue;
                }

                try
                {
                    object? value = prop.GetValue(settings);
                    if (value == null || value is string || value.GetType().IsPrimitive || value.GetType().IsEnum)
                    {
                        result[prop.Name] = System.Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
                    }
                }
                catch (Exception)
                {
                    // Some settings are not readable for every view type; skip them.
                }
            }

            return result;
        }
    }
}
