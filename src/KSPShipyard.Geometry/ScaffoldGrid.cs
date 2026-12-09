using System;
using System.Collections.Generic;
using System.Linq;

namespace KSPShipyard.Geometry
{
    /// <summary>An oriented collider box: centre, unit axes and half extents along them.</summary>
    public readonly struct ObbBox
    {
        public readonly Vec3 C, X, Y, Z, H;
        public ObbBox(Vec3 c, Vec3 x, Vec3 y, Vec3 z, Vec3 h) { C = c; X = x; Y = y; Z = z; H = h; }

        /// <summary>Half size of the box's axis-aligned bounds.</summary>
        public Vec3 AabbExtent => new Vec3(
            Math.Abs(X.X) * H.X + Math.Abs(Y.X) * H.Y + Math.Abs(Z.X) * H.Z,
            Math.Abs(X.Y) * H.X + Math.Abs(Y.Y) * H.Y + Math.Abs(Z.Y) * H.Z,
            Math.Abs(X.Z) * H.X + Math.Abs(Y.Z) * H.Y + Math.Abs(Z.Z) * H.Z);
    }

    /// <summary>One lattice tube.</summary>
    public struct ScaffoldSeg { public Vec3 A, B; public bool Brace; }

    /// <summary>
    /// PLAN §20 scaffold shape. The grid is fitted to the craft's collider bounds (per-axis cell sizes that divide the bounds
    /// exactly), a cell counts only when a full separating-axis test says it overlaps a collider box, and every outer face is
    /// clamped to the tight bounds of the colliders inside its cell, so no lattice vertex lies outside the colliders' bounds.
    /// </summary>
    public sealed class ScaffoldGrid
    {
        public const double TargetCell = 0.75;
        public const int MaxCellsPerAxis = 40;

        public Vec3 Origin;            // the craft's collider bounds minimum
        public Vec3 Cell;              // per-axis cell size
        public int Nx, Ny, Nz;
        /// <summary>Occupied cells -> the pieces of the cell inside each overlapping box's bounds (min, max); pieces held
        /// inside another are dropped. A union bounding box would cover corners outside every box where boxes meet in a cell.</summary>
        public readonly Dictionary<(int, int, int), List<(Vec3 Lo, Vec3 Hi)>> Cells = new Dictionary<(int, int, int), List<(Vec3, Vec3)>>();

        /// <summary>Fill (0..1) of every cell the SAT found overlapping, kept or dropped: the share of a 4x4x4 sample grid
        /// inside the union of the boxes (each point once).</summary>
        public readonly Dictionary<(int, int, int), double> Fill = new Dictionary<(int, int, int), double>();
        /// <summary>Fill histogram of the overlapping cells: 0-10, 10-25, 25-50, 50-100 %.</summary>
        public readonly int[] Histogram = new int[4];
        public const int FillSamples = 4;

        /// <param name="minFill">PLAN §20 fill threshold (0..1): a cell is kept only when at least this share of it is inside
        /// the boxes. 0 keeps every overlapping cell.</param>
        public static ScaffoldGrid Build(IList<ObbBox> boxes, double minFill = 0)
        {
            var g = new ScaffoldGrid();
            if (boxes.Count == 0) return g;
            Vec3 lo = new Vec3(double.MaxValue, double.MaxValue, double.MaxValue), hi = -lo;
            foreach (var b in boxes) { var e = b.AabbExtent; lo = Min(lo, b.C - e); hi = Max(hi, b.C + e); }
            var size = hi - lo;
            double maxSize = Math.Max(size.X, Math.Max(size.Y, size.Z));
            double target = Math.Max(TargetCell, maxSize / MaxCellsPerAxis);
            int N(double s) => Math.Max(1, (int)Math.Ceiling(s / target - 1e-9));
            g.Nx = N(size.X); g.Ny = N(size.Y); g.Nz = N(size.Z);
            double C(double s, int n) => Math.Max(s / n, 1e-4);
            g.Origin = lo;
            g.Cell = new Vec3(C(size.X, g.Nx), C(size.Y, g.Ny), C(size.Z, g.Nz));

            foreach (var b in boxes)
            {
                var e = b.AabbExtent;
                Vec3 bl = b.C - e, bh = b.C + e;
                int x0 = g.Idx(bl.X, 0), x1 = g.Idx(bh.X, 0), y0 = g.Idx(bl.Y, 1), y1 = g.Idx(bh.Y, 1), z0 = g.Idx(bl.Z, 2), z1 = g.Idx(bh.Z, 2);
                for (int x = x0; x <= x1; x++)
                    for (int y = y0; y <= y1; y++)
                        for (int z = z0; z <= z1; z++)
                        {
                            var cl = g.Corner(x, y, z);
                            var ch = cl + g.Cell;
                            if (!Overlaps(b, (cl + ch) * 0.5, g.Cell * 0.5)) continue;
                            Vec3 tl = Max(cl, bl), th = Min(ch, bh);
                            var k = (x, y, z);
                            if (!g.Cells.TryGetValue(k, out var l)) g.Cells[k] = l = new List<(Vec3, Vec3)>();
                            if (l.Any(t => Inside(tl, th, t.Lo, t.Hi))) continue;
                            l.RemoveAll(t => Inside(t.Lo, t.Hi, tl, th));
                            l.Add((tl, th));
                        }
            }
            foreach (var k in g.Cells.Keys.ToList())
            {
                double f = g.CellFill(k, boxes);
                g.Fill[k] = f;
                g.Histogram[f < 0.1 ? 0 : f < 0.25 ? 1 : f < 0.5 ? 2 : 3]++;
                if (minFill > 0 && f < minFill - 1e-9) g.Cells.Remove(k);
            }
            return g;
        }

        private double CellFill((int, int, int) k, IList<ObbBox> boxes)
        {
            var lo = Corner(k.Item1, k.Item2, k.Item3);
            int n = FillSamples, inside = 0;
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                    for (int l = 0; l < n; l++)
                    {
                        var p = new Vec3(lo.X + (i + 0.5) / n * Cell.X, lo.Y + (j + 0.5) / n * Cell.Y, lo.Z + (l + 0.5) / n * Cell.Z);
                        foreach (var b in boxes)
                        {
                            var d = p - b.C;
                            if (Math.Abs(Vec3.Dot(d, b.X)) <= b.H.X && Math.Abs(Vec3.Dot(d, b.Y)) <= b.H.Y && Math.Abs(Vec3.Dot(d, b.Z)) <= b.H.Z) { inside++; break; }
                        }
                    }
            return inside / (double)(n * n * n);
        }

        private int Idx(double v, int axis)
        {
            double o = axis == 0 ? Origin.X : axis == 1 ? Origin.Y : Origin.Z;
            double c = axis == 0 ? Cell.X : axis == 1 ? Cell.Y : Cell.Z;
            int n = axis == 0 ? Nx : axis == 1 ? Ny : Nz;
            return Math.Min(n - 1, Math.Max(0, (int)Math.Floor((v - o) / c)));
        }

        public Vec3 Corner(int x, int y, int z) => new Vec3(Origin.X + x * Cell.X, Origin.Y + y * Cell.Y, Origin.Z + z * Cell.Z);

        /// <summary>Full 15-axis separating-axis test between an oriented box and an axis-aligned cell (centre, half size).</summary>
        public static bool Overlaps(ObbBox b, Vec3 cc, Vec3 ch)
        {
            var d = b.C - cc;
            Vec3[] A = { Vec3.UnitX, Vec3.UnitY, Vec3.UnitZ };
            Vec3[] B = { b.X, b.Y, b.Z };
            double[] bh = { b.H.X, b.H.Y, b.H.Z };
            const double eps = 1e-9;
            bool Sep(Vec3 ax)
            {
                double l2 = ax.LengthSquared;
                if (l2 < 1e-12) return false;
                double rc = Math.Abs(ax.X) * ch.X + Math.Abs(ax.Y) * ch.Y + Math.Abs(ax.Z) * ch.Z;
                double rb = 0;
                for (int i = 0; i < 3; i++) rb += Math.Abs(Vec3.Dot(ax, B[i])) * bh[i];
                // touching (distance == sum of radii) counts as separated: a cell that only shares a face is not occupied
                return Math.Abs(Vec3.Dot(d, ax)) >= rc + rb - eps * Math.Sqrt(l2);
            }
            for (int i = 0; i < 3; i++) { if (Sep(A[i])) return false; if (Sep(B[i])) return false; }
            for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) if (Sep(Vec3.Cross(A[i], B[j]))) return false;
            return true;
        }

        /// <summary>The lattice: each outer face of an occupied cell, clamped to each collider piece in the cell: its four edges
        /// (shared edges once, where clamped faces coincide) and one diagonal brace.</summary>
        public List<ScaffoldSeg> Lattice()
        {
            var segs = new List<ScaffoldSeg>();
            var seen = new HashSet<(long, long, long, long, long, long)>();
            long Q(double v) => (long)Math.Round(v * 1e4);
            void Edge(Vec3 a, Vec3 b, bool brace = false)
            {
                var ka = (Q(a.X), Q(a.Y), Q(a.Z)); var kb = (Q(b.X), Q(b.Y), Q(b.Z));
                if (ka.CompareTo(kb) > 0) { var t = ka; ka = kb; kb = t; }
                if (!seen.Add((ka.Item1, ka.Item2, ka.Item3, kb.Item1, kb.Item2, kb.Item3))) return;
                segs.Add(new ScaffoldSeg { A = a, B = b, Brace = brace });
            }
            int[][] dirs = { new[] { 1, 0, 0 }, new[] { -1, 0, 0 }, new[] { 0, 1, 0 }, new[] { 0, -1, 0 }, new[] { 0, 0, 1 }, new[] { 0, 0, -1 } };
            foreach (var kv in Cells)
            {
                var (x, y, z) = kv.Key;
                foreach (var (lo, hi) in kv.Value)
                {
                double[] L = { lo.X, lo.Y, lo.Z }, H = { hi.X, hi.Y, hi.Z };
                for (int d = 0; d < 6; d++)
                {
                    if (Cells.ContainsKey((x + dirs[d][0], y + dirs[d][1], z + dirs[d][2]))) continue;
                    int axis = d / 2, u = (axis + 1) % 3, v = (axis + 2) % 3;
                    double plane = d % 2 == 0 ? H[axis] : L[axis];
                    Vec3 P(double pu, double pv)
                    {
                        var c = new double[3]; c[axis] = plane; c[u] = pu; c[v] = pv;
                        return new Vec3(c[0], c[1], c[2]);
                    }
                    Vec3 o = P(L[u], L[v]), ou = P(H[u], L[v]), ov = P(L[u], H[v]), ouv = P(H[u], H[v]);
                    Edge(o, ou); Edge(o, ov); Edge(ou, ouv); Edge(ov, ouv);
                    bool flip = ((x + y + z) & 1) == 0;
                    if (flip) Edge(o, ouv, true); else Edge(ou, ov, true);
                }
                }
            }
            return segs;
        }

        private static bool Inside(Vec3 lo, Vec3 hi, Vec3 olo, Vec3 ohi) =>
            lo.X >= olo.X - 1e-6 && lo.Y >= olo.Y - 1e-6 && lo.Z >= olo.Z - 1e-6 && hi.X <= ohi.X + 1e-6 && hi.Y <= ohi.Y + 1e-6 && hi.Z <= ohi.Z + 1e-6;

        public static Vec3 Min(Vec3 a, Vec3 b) => new Vec3(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));
        public static Vec3 Max(Vec3 a, Vec3 b) => new Vec3(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));
    }
}
