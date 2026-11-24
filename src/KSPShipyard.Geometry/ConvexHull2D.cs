using System;
using System.Collections.Generic;
using System.Linq;

namespace KSPShipyard.Geometry
{
    public sealed class Hull2DResult
    {
        /// <summary>Hull vertices, counter-clockwise, collinear points dropped. Null on failure.</summary>
        public IReadOnlyList<Vec2> Vertices { get; }
        public BuildAreaProblem Problem { get; }
        public string Message { get; }
        public bool Ok => Problem == BuildAreaProblem.None;

        internal Hull2DResult(IReadOnlyList<Vec2> v, BuildAreaProblem p, string m) { Vertices = v; Problem = p; Message = m; }
    }

    /// <summary>Andrew's monotone chain.</summary>
    public static class ConvexHull2D
    {
        public static Hull2DResult Build(IReadOnlyList<Vec2> points, double eps)
        {
            int n = points?.Count ?? 0;
            if (n < 3)
                return new Hull2DResult(null, BuildAreaProblem.TooFewPoints, $"Need at least 3 markers, found {n}.");

            var pts = points.OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
            double extent = (pts[pts.Count - 1] - pts[0]).Length;
            double minY = pts.Min(p => p.Y), maxY = pts.Max(p => p.Y);
            extent = Math.Max(extent, maxY - minY);
            double e = Tol.Effective(eps, extent);

            var hull = new List<Vec2>(2 * pts.Count);
            // Lower then upper chain. A middle point is dropped unless it is more than e left of the chord.
            for (int pass = 0; pass < 2; pass++)
            {
                int start = hull.Count;
                for (int k = 0; k < pts.Count; k++)
                {
                    var p = pass == 0 ? pts[k] : pts[pts.Count - 1 - k];
                    while (hull.Count >= start + 2 && !KeepMiddle(hull[hull.Count - 2], hull[hull.Count - 1], p, e))
                        hull.RemoveAt(hull.Count - 1);
                    hull.Add(p);
                }
                hull.RemoveAt(hull.Count - 1); // last point starts the other chain
            }

            if (hull.Count < 3)
                return new Hull2DResult(null, BuildAreaProblem.Degenerate,
                    extent <= e ? "All markers are at the same spot." : "All markers are in a line.");
            return new Hull2DResult(hull, BuildAreaProblem.None, null);
        }

        // Keep a (between o and p) only if o -> a -> p turns CCW with a more than e off the chord o-p.
        private static bool KeepMiddle(Vec2 o, Vec2 a, Vec2 p, double e)
        {
            var op = p - o;
            double len = op.Length;
            if (len <= e) return false;
            return Vec2.Cross(a - o, op) / len > e;
        }

        /// <summary>Distance from p to a CCW convex polygon; 0 when inside.</summary>
        public static double OutsideDistance(IReadOnlyList<Vec2> poly, Vec2 p)
        {
            bool inside = true;
            for (int i = 0; i < poly.Count; i++)
            {
                var a = poly[i]; var b = poly[(i + 1) % poly.Count];
                if (Vec2.Cross(b - a, p - a) < 0) { inside = false; break; }
            }
            if (inside) return 0;
            double best = double.MaxValue;
            for (int i = 0; i < poly.Count; i++)
            {
                var a = poly[i]; var ab = poly[(i + 1) % poly.Count] - a;
                double t = ab.LengthSquared > 0 ? Math.Max(0, Math.Min(1, Vec2.Dot(p - a, ab) / ab.LengthSquared)) : 0;
                best = Math.Min(best, (p - (a + ab * t)).Length);
            }
            return best;
        }
    }
}
