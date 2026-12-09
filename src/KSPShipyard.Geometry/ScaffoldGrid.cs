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

        /// <summary>Fill (0..1) of every cell the SAT found overlapping, kept or dropped: the share of the cell
        /// inside the union of the boxes, exact (see CellFill).</summary>
        public readonly Dictionary<(int, int, int), double> Fill = new Dictionary<(int, int, int), double>();
        /// <summary>Fill histogram of the overlapping cells: 0-10, 10-25, 25-50, 50-100 %.</summary>
        public readonly int[] Histogram = new int[4];
        /// <summary>Max fill among cells whose boxes are all thin parts (thinner than <see cref="ThinPart"/>); -1 if none.
        /// Fins vanish at thresholds above it.</summary>
        public double ThinMaxFill = -1;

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
                double f = g.CellFill(k, boxes, out bool thin);
                if (thin) g.ThinMaxFill = Math.Max(g.ThinMaxFill, f);
                g.Fill[k] = f;
                g.Histogram[f < 0.1 ? 0 : f < 0.25 ? 1 : f < 0.5 ? 2 : 3]++;
                if (minFill > 0 && f < minFill - 1e-9) g.Cells.Remove(k);
            }
            return g;
        }

        /// <summary>Exact share of the cell inside the union of the boxes: each box is clipped to the cell as a convex
        /// polyhedron; overlaps are removed by pairwise inclusion-exclusion (box ∩ box ∩ cell), clamped to [0, 1]. Triple
        /// overlaps are rare between parts (and then only make the fill a little low).</summary>
        private double CellFill((int, int, int) k, IList<ObbBox> boxes, out bool thinOnly)
        {
            var lo = Corner(k.Item1, k.Item2, k.Item3);
            var hi = lo + Cell;
            var cellPlanes = AabbPlanes(lo, hi);
            double cellVol = Cell.X * Cell.Y * Cell.Z;
            var clipped = new List<(int I, List<List<Vec3>> Poly)>();
            thinOnly = true;
            for (int i = 0; i < boxes.Count; i++)
            {
                var b = boxes[i]; var e = b.AabbExtent;
                if (b.C.X + e.X <= lo.X || b.C.X - e.X >= hi.X || b.C.Y + e.Y <= lo.Y || b.C.Y - e.Y >= hi.Y || b.C.Z + e.Z <= lo.Z || b.C.Z - e.Z >= hi.Z) continue;
                var poly = Clip(BoxFaces(b), cellPlanes);
                if (Volume(poly) <= 1e-12) continue;
                clipped.Add((i, poly));
                if (Math.Min(b.H.X, Math.Min(b.H.Y, b.H.Z)) * 2 >= ThinPart) thinOnly = false;
            }
            if (clipped.Count == 0) { thinOnly = false; return 0; }
            double v = 0;
            foreach (var c in clipped) v += Volume(c.Poly);
            for (int i = 0; i < clipped.Count; i++)
                for (int j = i + 1; j < clipped.Count; j++)
                    v -= Volume(Clip(clipped[i].Poly, BoxPlanes(boxes[clipped[j].I])));
            return Math.Max(0, Math.Min(1, v / cellVol));
        }

        /// <summary>Boxes thinner than this (m) on some axis are thin parts (radiator fins, panels).</summary>
        public const double ThinPart = 0.2;

        // ---- convex polyhedra as face lists; a plane (n, d) keeps n·x <= d

        private static List<(Vec3 N, double D)> AabbPlanes(Vec3 lo, Vec3 hi) => new List<(Vec3, double)>
        {
            (Vec3.UnitX, hi.X), (-Vec3.UnitX, -lo.X), (Vec3.UnitY, hi.Y), (-Vec3.UnitY, -lo.Y), (Vec3.UnitZ, hi.Z), (-Vec3.UnitZ, -lo.Z),
        };

        private static List<(Vec3 N, double D)> BoxPlanes(ObbBox b)
        {
            var l = new List<(Vec3, double)>();
            foreach (var (ax, h) in new[] { (b.X, b.H.X), (b.Y, b.H.Y), (b.Z, b.H.Z) })
            {
                double c = Vec3.Dot(ax, b.C);
                l.Add((ax, c + h)); l.Add((-ax, -c + h));
            }
            return l;
        }

        private static List<List<Vec3>> BoxFaces(ObbBox b)
        {
            Vec3 P(int sx, int sy, int sz) => b.C + b.X * (sx * b.H.X) + b.Y * (sy * b.H.Y) + b.Z * (sz * b.H.Z);
            return new List<List<Vec3>>
            {
                new List<Vec3> { P(1,-1,-1), P(1,1,-1), P(1,1,1), P(1,-1,1) },
                new List<Vec3> { P(-1,-1,-1), P(-1,-1,1), P(-1,1,1), P(-1,1,-1) },
                new List<Vec3> { P(-1,1,-1), P(-1,1,1), P(1,1,1), P(1,1,-1) },
                new List<Vec3> { P(-1,-1,-1), P(1,-1,-1), P(1,-1,1), P(-1,-1,1) },
                new List<Vec3> { P(-1,-1,1), P(1,-1,1), P(1,1,1), P(-1,1,1) },
                new List<Vec3> { P(-1,-1,-1), P(-1,1,-1), P(1,1,-1), P(1,-1,-1) },
            };
        }

        /// <summary>Clips a convex polyhedron by planes: Sutherland-Hodgman on each face, the cut closed by a cap polygon.</summary>
        public static List<List<Vec3>> Clip(List<List<Vec3>> faces, List<(Vec3 N, double D)> planes)
        {
            foreach (var (n, d) in planes)
            {
                var res = new List<List<Vec3>>();
                var cut = new List<Vec3>();
                bool onPlane = false;   // a face already lies on the plane: it closes the cut, no cap
                const double eps = 1e-9;
                foreach (var f in faces)
                {
                    if (f.All(q => Math.Abs(Vec3.Dot(n, q) - d) <= eps)) { if (Area(f) > 1e-12) onPlane = true; res.Add(f); continue; }
                    var o = new List<Vec3>();
                    for (int i = 0; i < f.Count; i++)
                    {
                        Vec3 a = f[i], b = f[(i + 1) % f.Count];
                        double da = Vec3.Dot(n, a) - d, db = Vec3.Dot(n, b) - d;
                        if (Math.Abs(da) <= eps) da = 0;
                        if (Math.Abs(db) <= eps) db = 0;
                        if (da <= 0) o.Add(a);
                        if ((da < 0 && db > 0) || (da > 0 && db < 0))
                        {
                            var p = a + (b - a) * (da / (da - db));
                            o.Add(p); cut.Add(p);
                        }
                        else if (da == 0) cut.Add(a);
                    }
                    if (o.Count >= 3 && Area(o) > 1e-12) res.Add(o);   // slivers clipped to an edge carry no volume
                }
                if (!onPlane && cut.Count >= 3)
                {
                    var c = Vec3.Zero; foreach (var p in cut) c += p; c /= cut.Count;
                    var u = Vec3.Zero; foreach (var p in cut) if ((p - c).LengthSquared > u.LengthSquared) u = p - c;
                    u = u.Normalized; var w = Vec3.Cross(n, u);
                    var cap = cut.OrderBy(p => Math.Atan2(Vec3.Dot(p - c, w), Vec3.Dot(p - c, u))).ToList();
                    res.Add(cap);
                }
                faces = res;
                if (faces.Count < 4) return new List<List<Vec3>>();
            }
            return faces;
        }

        private static double Area(List<Vec3> f)
        {
            var a = Vec3.Zero;
            for (int i = 1; i + 1 < f.Count; i++) a += Vec3.Cross(f[i] - f[0], f[i + 1] - f[0]);
            return a.Length / 2;
        }

        /// <summary>Volume of a convex polyhedron: fan tetrahedra from its vertex centroid (face orientation does not matter).</summary>
        public static double Volume(List<List<Vec3>> faces)
        {
            if (faces.Count < 4) return 0;
            var c = Vec3.Zero; int n = 0;
            foreach (var f in faces) foreach (var p in f) { c += p; n++; }
            c /= n;
            double v = 0;
            foreach (var f in faces)
                for (int i = 1; i + 1 < f.Count; i++)
                    v += Math.Abs(Vec3.Dot(f[0] - c, Vec3.Cross(f[i] - c, f[i + 1] - c))) / 6;
            return v;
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
