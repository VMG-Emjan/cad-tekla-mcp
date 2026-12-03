using System;
using System.Collections.Generic;
using System.Linq;
using TeklaMcp.Core.Contracts;
using TeklaMcp.Core.Protocol;

namespace TeklaMcp.Core.Geometry
{
    /// <summary>Small vector/box helpers (no Tekla dependency).</summary>
    public static class Transforms
    {
        private const double Epsilon = 1e-9;

        /// <summary>Validates a user box and orders min/max per axis.</summary>
        public static Box3 Normalize(Box3? box)
        {
            if (box?.Min == null || box.Max == null)
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "box needs min and max points ({x,y,z} in mm).");
            }

            double[] values = { box.Min.X, box.Min.Y, box.Min.Z, box.Max.X, box.Max.Y, box.Max.Z };
            if (values.Any(v => double.IsNaN(v) || double.IsInfinity(v)))
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "box coordinates must be finite numbers.");
            }

            return new Box3
            {
                Min = new Vec3(Math.Min(box.Min.X, box.Max.X), Math.Min(box.Min.Y, box.Max.Y), Math.Min(box.Min.Z, box.Max.Z)),
                Max = new Vec3(Math.Max(box.Min.X, box.Max.X), Math.Max(box.Min.Y, box.Max.Y), Math.Max(box.Min.Z, box.Max.Z)),
            };
        }

        public static bool Intersects(Box3 a, Box3 b) =>
            a.Min.X <= b.Max.X && a.Max.X >= b.Min.X &&
            a.Min.Y <= b.Max.Y && a.Max.Y >= b.Min.Y &&
            a.Min.Z <= b.Max.Z && a.Max.Z >= b.Min.Z;

        public static IEnumerable<Vec3> Corners(Box3 b)
        {
            foreach (double x in new[] { b.Min.X, b.Max.X })
            {
                foreach (double y in new[] { b.Min.Y, b.Max.Y })
                {
                    foreach (double z in new[] { b.Min.Z, b.Max.Z })
                    {
                        yield return new Vec3(x, y, z);
                    }
                }
            }
        }

        public static Box3 Aabb(IEnumerable<Vec3> points)
        {
            var list = points.ToList();
            if (list.Count == 0)
            {
                throw new ArgumentException("No points.", nameof(points));
            }

            return new Box3
            {
                Min = new Vec3(list.Min(p => p.X), list.Min(p => p.Y), list.Min(p => p.Z)),
                Max = new Vec3(list.Max(p => p.X), list.Max(p => p.Y), list.Max(p => p.Z)),
            };
        }

        /// <summary>Converts a box given in <paramref name="frame"/> coordinates into a global axis-aligned box.</summary>
        public static Box3 ToGlobalAabb(Box3 local, CoordinateSystemInfo frame, out bool rotated)
        {
            Vec3 ex = Unit(frame.AxisX);
            Vec3 ey = Unit(Sub(frame.AxisY, Scale(ex, Dot(frame.AxisY, ex))));
            Vec3 ez = Cross(ex, ey);
            rotated = !(Near(ex, new Vec3(1, 0, 0)) && Near(ey, new Vec3(0, 1, 0)));
            Vec3 o = frame.Origin ?? new Vec3();
            return Aabb(Corners(local).Select(c => Add(o, Add(Scale(ex, c.X), Add(Scale(ey, c.Y), Scale(ez, c.Z))))));
        }

        public static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        public static Vec3 Cross(Vec3 a, Vec3 b) => new Vec3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        public static Vec3 Add(Vec3 a, Vec3 b) => new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

        public static Vec3 Sub(Vec3 a, Vec3 b) => new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

        public static Vec3 Scale(Vec3 a, double s) => new Vec3(a.X * s, a.Y * s, a.Z * s);

        public static double Length(Vec3 a) => Math.Sqrt(Dot(a, a));

        public static Vec3 Unit(Vec3? a)
        {
            if (a == null)
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "Coordinate system axis is missing.");
            }

            double len = Length(a);
            if (len < Epsilon)
            {
                throw new BridgeException(ErrorCodes.InvalidArgument, "Coordinate system axis has zero length.");
            }

            return Scale(a, 1.0 / len);
        }

        private static bool Near(Vec3 a, Vec3 b) => Math.Abs(a.X - b.X) < 1e-6 && Math.Abs(a.Y - b.Y) < 1e-6 && Math.Abs(a.Z - b.Z) < 1e-6;
    }
}
