using System;
using Tekla.Structures.Geometry3d;
using TeklaMcp.Core.Contracts;

namespace TeklaMcp.Bridge.Services
{
    /// <summary>Tekla geometry ⇄ contract DTOs, and transformations between the API work plane and global.</summary>
    internal static class Convert
    {
        public static Vec3 ToVec(Point p) => new Vec3(Round(p.X), Round(p.Y), Round(p.Z));

        public static Vec3 ToVec(Vector v) => new Vec3(Math.Round(v.X, 6), Math.Round(v.Y, 6), Math.Round(v.Z, 6));

        public static Point ToPoint(Vec3 v) => new Point(v.X, v.Y, v.Z);

        public static Box3? ToBox(AABB? box) =>
            box == null ? null : new Box3 { Min = ToVec(box.MinPoint), Max = ToVec(box.MaxPoint) };

        public static CoordinateSystemInfo? ToInfo(CoordinateSystem? cs) =>
            cs == null ? null : new CoordinateSystemInfo { Origin = ToVec(cs.Origin), AxisX = ToVec(cs.AxisX), AxisY = ToVec(cs.AxisY) };

        public static double? PositiveOrNull(double value) => value > 0 && !double.IsNaN(value) ? Math.Round(value, 1) : (double?)null;

        public static DateTime? DateOrNull(DateTime value) =>
            value.Year < 1980 || value == DateTime.MaxValue ? (DateTime?)null : value;

        public static bool IsIdentity(Matrix m)
        {
            for (int r = 0; r < 4; r++)
            {
                for (int c = 0; c < 3; c++)
                {
                    double expected = r == c ? 1.0 : 0.0;
                    if (Math.Abs(m[r, c] - expected) > 1e-9)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static double Round(double v) => Math.Round(v, 2);
    }
}
