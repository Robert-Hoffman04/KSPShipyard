using System;
using System.Collections.Generic;

namespace KSPShipyard.Geometry
{
    /// <summary>One collider of the construction craft, in the port frame, for the Flood marker's voxel fill.</summary>
    public readonly struct FloodShape
    {
        public enum Kinds : byte { Box, Sphere, Capsule, Triangle }
        public readonly Kinds Kind;
        /// <summary>Box: centre. Sphere: centre. Capsule: segment start. Triangle: first vertex.</summary>
        public readonly Vec3 P0;
        /// <summary>Box: half axes P1, P2, P3. Capsule: segment end P1. Triangle: vertices P1, P2.</summary>
        public readonly Vec3 P1, P2, P3;
        public readonly double R;

        private FloodShape(Kinds k, Vec3 p0, Vec3 p1, Vec3 p2, Vec3 p3, double r) { Kind = k; P0 = p0; P1 = p1; P2 = p2; P3 = p3; R = r; }

        public static FloodShape Box(Vec3 centre, Vec3 halfX, Vec3 halfY, Vec3 halfZ) => new FloodShape(Kinds.Box, centre, halfX, halfY, halfZ, 0);
        public static FloodShape Sphere(Vec3 centre, double r) => new FloodShape(Kinds.Sphere, centre, Vec3.Zero, Vec3.Zero, Vec3.Zero, r);
        public static FloodShape Capsule(Vec3 a, Vec3 b, double r) => new FloodShape(Kinds.Capsule, a, b, Vec3.Zero, Vec3.Zero, r);
        public static FloodShape Triangle(Vec3 a, Vec3 b, Vec3 c) => new FloodShape(Kinds.Triangle, a, b, c, Vec3.Zero, 0);

        public void Bounds(out Vec3 min, out Vec3 max)
        {
            switch (Kind)
            {
                case Kinds.Box:
                    var e = new Vec3(Math.Abs(P1.X) + Math.Abs(P2.X) + Math.Abs(P3.X), Math.Abs(P1.Y) + Math.Abs(P2.Y) + Math.Abs(P3.Y), Math.Abs(P1.Z) + Math.Abs(P2.Z) + Math.Abs(P3.Z));
                    min = P0 - e; max = P0 + e; return;
                case Kinds.Sphere:
                    var r = new Vec3(R, R, R); min = P0 - r; max = P0 + r; return;
                case Kinds.Capsule:
                    min = new Vec3(Math.Min(P0.X, P1.X) - R, Math.Min(P0.Y, P1.Y) - R, Math.Min(P0.Z, P1.Z) - R);
                    max = new Vec3(Math.Max(P0.X, P1.X) + R, Math.Max(P0.Y, P1.Y) + R, Math.Max(P0.Z, P1.Z) + R);
                    return;
                default:
                    min = new Vec3(Math.Min(P0.X, Math.Min(P1.X, P2.X)), Math.Min(P0.Y, Math.Min(P1.Y, P2.Y)), Math.Min(P0.Z, Math.Min(P1.Z, P2.Z)));
                    max = new Vec3(Math.Max(P0.X, Math.Max(P1.X, P2.X)), Math.Max(P0.Y, Math.Max(P1.Y, P2.Y)), Math.Max(P0.Z, Math.Max(P1.Z, P2.Z)));
                    return;
            }
        }

        /// <summary>Distance from p to the shape (0 inside a solid shape).</summary>
        public double Distance(Vec3 p)
        {
            switch (Kind)
            {
                case Kinds.Box:
                {
                    var d = p - P0;
                    double sq = Excess(d, P1) + Excess(d, P2) + Excess(d, P3);
                    return Math.Sqrt(sq);
                }
                case Kinds.Sphere:
                    return Math.Max(0, (p - P0).Length - R);
                case Kinds.Capsule:
                {
                    var ab = P1 - P0;
                    double l2 = ab.LengthSquared;
                    double t = l2 < 1e-18 ? 0 : Math.Max(0, Math.Min(1, Vec3.Dot(p - P0, ab) / l2));
                    return Math.Max(0, (p - (P0 + ab * t)).Length - R);
                }
                default:
                    return (p - ClosestOnTriangle(p, P0, P1, P2)).Length;
            }
        }

        private static double Excess(Vec3 d, Vec3 a)
        {
            double l2 = a.LengthSquared;
            if (l2 < 1e-18) return 0;
            double l = Math.Sqrt(l2);
            double t = Math.Abs(Vec3.Dot(d, a) / l) - l;
            return t > 0 ? t * t : 0;
        }

        /// <summary>Closest point of triangle abc to p (Ericson, Real-Time Collision Detection 5.1.5).</summary>
        public static Vec3 ClosestOnTriangle(Vec3 p, Vec3 a, Vec3 b, Vec3 c)
        {
            var ab = b - a; var ac = c - a; var ap = p - a;
            double d1 = Vec3.Dot(ab, ap), d2 = Vec3.Dot(ac, ap);
            if (d1 <= 0 && d2 <= 0) return a;
            var bp = p - b;
            double d3 = Vec3.Dot(ab, bp), d4 = Vec3.Dot(ac, bp);
            if (d3 >= 0 && d4 <= d3) return b;
            double vc = d1 * d4 - d3 * d2;
            if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
            var cp = p - c;
            double d5 = Vec3.Dot(ab, cp), d6 = Vec3.Dot(ac, cp);
            if (d6 >= 0 && d5 <= d6) return c;
            double vb = d5 * d2 - d1 * d6;
            if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
            double va = d3 * d6 - d5 * d4;
            if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
            double den = va + vb + vc;
            if (Math.Abs(den) < 1e-30) return a;
            double v = vb / den, w = vc / den;
            return a + ab * v + ac * w;
        }
    }

    public sealed class FloodSettings
    {
        /// <summary>Voxel edge (m).</summary>
        public double VoxelSize = 0.2;
        /// <summary>Edge (m) of the cube around the marker the space must fit in; reaching its side is a leak.</summary>
        public double MaxSize = 40;
        /// <summary>Colliders count this much (m) larger, closing hairline seams between parts.</summary>
        public double GapClose = 0.05;
    }

    /// <summary>The filled voxels of one Flood marker's space: a box of voxels, centres at Origin + index * VoxelSize.</summary>
    public sealed class FloodRegion
    {
        public Vec3 Origin { get; }
        public double VoxelSize { get; }
        public int NX { get; }
        public int NY { get; }
        public int NZ { get; }
        private readonly bool[] filled;
        public int Count { get; }

        // The grid's frame in the caller's frame: a grid point g is at T + AX*g.X + AY*g.Y + AZ*g.Z (identity by default).
        private readonly Vec3 T, AX = new Vec3(1, 0, 0), AY = new Vec3(0, 1, 0), AZ = new Vec3(0, 0, 1);

        public FloodRegion(Vec3 origin, double s, int nx, int ny, int nz, bool[] cells, int count)
        { Origin = origin; VoxelSize = s; NX = nx; NY = ny; NZ = nz; filled = cells; Count = count; }

        private FloodRegion(FloodRegion g, Vec3 t, Vec3 ax, Vec3 ay, Vec3 az)
        { Origin = g.Origin; VoxelSize = g.VoxelSize; NX = g.NX; NY = g.NY; NZ = g.NZ; filled = g.filled; Count = g.Count; T = t; AX = ax; AY = ay; AZ = az; }

        /// <summary>
        /// The same voxels seen from another frame: in it the grid's frame origin is at t and its axes are the orthonormal
        /// ax, ay, az (a scan stored in a part's frame, used in a build port's frame).
        /// </summary>
        public FloodRegion InFrame(Vec3 t, Vec3 ax, Vec3 ay, Vec3 az)
        {
            Vec3 Map(Vec3 v) => ax * v.X + ay * v.Y + az * v.Z;
            return new FloodRegion(this, t + Map(T), Map(AX), Map(AY), Map(AZ));
        }

        private Vec3 ToGrid(Vec3 p) { var d = p - T; return new Vec3(Vec3.Dot(d, AX), Vec3.Dot(d, AY), Vec3.Dot(d, AZ)); }
        private Vec3 FromGrid(Vec3 g) => T + AX * g.X + AY * g.Y + AZ * g.Z;

        /// <summary>The voxels as text (for saving): origin, size, dimensions and the cells run-length coded.</summary>
        public string Serialize()
        {
            var sb = new System.Text.StringBuilder();
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            sb.Append(Origin.X.ToString("R", ci)).Append(',').Append(Origin.Y.ToString("R", ci)).Append(',').Append(Origin.Z.ToString("R", ci)).Append(',')
              .Append(VoxelSize.ToString("R", ci)).Append(',').Append(NX).Append(',').Append(NY).Append(',').Append(NZ);
            int i = 0;
            bool cur = false;
            while (i < filled.Length)
            {
                int run = 0;
                while (i < filled.Length && filled[i] == cur) { run++; i++; }
                sb.Append(',').Append(run);
                cur = !cur;
            }
            return sb.ToString();
        }

        public static FloodRegion Deserialize(string s)
        {
            try
            {
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                var a = s.Split(',');
                int nx = int.Parse(a[4], ci), ny = int.Parse(a[5], ci), nz = int.Parse(a[6], ci);
                var cells = new bool[nx * ny * nz];
                int i = 0, count = 0;
                bool cur = false;
                for (int k = 7; k < a.Length; k++, cur = !cur)
                {
                    int run = int.Parse(a[k], ci);
                    for (int j = 0; j < run && i < cells.Length; j++) { cells[i++] = cur; if (cur) count++; }
                }
                return new FloodRegion(new Vec3(double.Parse(a[0], ci), double.Parse(a[1], ci), double.Parse(a[2], ci)), double.Parse(a[3], ci), nx, ny, nz, cells, count);
            }
            catch (Exception) { return null; }
        }

        public bool Filled(int x, int y, int z) =>
            x >= 0 && y >= 0 && z >= 0 && x < NX && y < NY && z < NZ && filled[(z * NY + y) * NX + x];

        public double Volume => Count * VoxelSize * VoxelSize * VoxelSize;

        /// <summary>True when a filled voxel (a cube) is within tolerance of p (max-norm).</summary>
        public bool Contains(Vec3 p, double tolerance)
        {
            p = ToGrid(p);
            double t = VoxelSize / 2 + Math.Max(0, tolerance);
            int x0 = (int)Math.Ceiling((p.X - t - Origin.X) / VoxelSize), x1 = (int)Math.Floor((p.X + t - Origin.X) / VoxelSize);
            int y0 = (int)Math.Ceiling((p.Y - t - Origin.Y) / VoxelSize), y1 = (int)Math.Floor((p.Y + t - Origin.Y) / VoxelSize);
            int z0 = (int)Math.Ceiling((p.Z - t - Origin.Z) / VoxelSize), z1 = (int)Math.Floor((p.Z + t - Origin.Z) / VoxelSize);
            x0 = Math.Max(x0, 0); y0 = Math.Max(y0, 0); z0 = Math.Max(z0, 0);
            x1 = Math.Min(x1, NX - 1); y1 = Math.Min(y1, NY - 1); z1 = Math.Min(z1, NZ - 1);
            for (int z = z0; z <= z1; z++)
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                        if (filled[(z * NY + y) * NX + x]) return true;
            return false;
        }

        /// <summary>
        /// The outline: voxel edges where the surface of the filled space turns (1 or 3 of the 4 voxels around the edge filled,
        /// or 2 diagonal ones), runs along an axis merged into one segment.
        /// </summary>
        public List<KeyValuePair<Vec3, Vec3>> FeatureEdges()
        {
            var edges = new List<KeyValuePair<Vec3, Vec3>>();
            int[] n = { NX, NY, NZ };
            for (int axis = 0; axis < 3; axis++)
            {
                int u = (axis + 1) % 3, v = (axis + 2) % 3;
                for (int j = 0; j <= n[u]; j++)
                    for (int k = 0; k <= n[v]; k++)
                    {
                        int start = -1;
                        for (int i = 0; i <= n[axis]; i++)
                        {
                            bool feature = false;
                            if (i < n[axis])
                            {
                                bool a = F(axis, i, u, j - 1, v, k - 1), b = F(axis, i, u, j, v, k - 1), c = F(axis, i, u, j - 1, v, k), d = F(axis, i, u, j, v, k);
                                int cnt = (a ? 1 : 0) + (b ? 1 : 0) + (c ? 1 : 0) + (d ? 1 : 0);
                                feature = cnt == 1 || cnt == 3 || (cnt == 2 && a == d);
                            }
                            if (feature && start < 0) start = i;
                            else if (!feature && start >= 0)
                            {
                                edges.Add(new KeyValuePair<Vec3, Vec3>(Corner(axis, start - 0.5, u, j - 0.5, v, k - 0.5), Corner(axis, i - 0.5, u, j - 0.5, v, k - 0.5)));
                                start = -1;
                            }
                        }
                    }
            }
            return edges;
        }

        private bool F(int axis, int i, int u, int j, int v, int k)
        {
            var c = new int[3]; c[axis] = i; c[u] = j; c[v] = k;
            return Filled(c[0], c[1], c[2]);
        }

        private Vec3 Corner(int axis, double i, int u, double j, int v, double k)
        {
            var c = new double[3]; c[axis] = i; c[u] = j; c[v] = k;
            return FromGrid(new Vec3(Origin.X + c[0] * VoxelSize, Origin.Y + c[1] * VoxelSize, Origin.Z + c[2] * VoxelSize));
        }
    }

    /// <summary>Leak: the space is open (the way out leaves the walls). TooLarge: the space is still walled where it reaches
    /// the side of the max-size cube, i.e. it may be closed but is larger than the limit.</summary>
    public enum FloodProblem { None, Leak, Blocked, TooLarge }

    public sealed class FloodResult
    {
        public FloodProblem Problem;
        public FloodRegion Region;
        /// <summary>For a leak: the way out, from the marker to the side of the max-size cube (corners only).</summary>
        public List<Vec3> LeakPath = new List<Vec3>();
        /// <summary>For a leak: where the way out leaves the craft's walls (the opening), else the marker.</summary>
        public Vec3 LeakPoint;
        public int Visited;
        public double Milliseconds;
        /// <summary>Voxel edge (m) and cube edge (m) of the last pass (the voxel grows with the cube, see FloodFill).</summary>
        public double VoxelSize, CubeSize;
        public int Passes;
        public bool Ok => Problem == FloodProblem.None && Region != null;
    }

    /// <summary>
    /// The Flood marker's space: the craft's colliders are marked on a voxel grid (every voxel a collider comes within half a
    /// voxel diagonal plus GapClose of), then the free voxels connected (6-neighbour) to the marker are filled. Reaching the side
    /// of the MaxSize cube around the marker is a leak: the space is open (or larger than allowed).
    /// </summary>
    public static class FloodFill
    {
        private static readonly object bufferLock = new object();
        private static byte[] buffer;

        private const byte Free = 0, Solid = 1, Seed = 8, Edge = 9; // 2..7: visited, reached by step direction (value - 2)

        /// <summary>Largest grid half side (voxels): (2*199+1)^3 = 63.5 M voxels, under the 64 M byte buffer cap.</summary>
        public const int MaxHalf = 199;

        /// <summary>
        /// Fills in passes: the first pass uses the configured voxel and the largest cube that fits the grid cap (or MaxSize if
        /// smaller); when the fill reaches the cube side still walled in (see <see cref="FloodProblem.TooLarge"/>), the cube is
        /// doubled (up to MaxSize) and the voxel coarsened only as far as the grid cap needs. A way out into the open stops at
        /// once (Leak). The cube never shrinks below MaxSize.
        /// </summary>
        public static FloodResult Compute(IReadOnlyList<FloodShape> shapes, Vec3 seed, FloodSettings s)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            double fine = s.VoxelSize > 1e-3 ? s.VoxelSize : 0.2;
            double max = Math.Max(s.MaxSize, 4 * fine);
            double cube = Math.Min(max, 2 * MaxHalf * fine);
            FloodResult r;
            int passes = 0;
            while (true)
            {
                double vs = Math.Max(fine, cube / (2 * MaxHalf));
                lock (bufferLock) r = ComputeLocked(shapes, seed, vs, cube, s.GapClose);
                passes++;
                if (r.Problem != FloodProblem.TooLarge || cube >= max - 1e-9) break;
                cube = Math.Min(max, cube * 2);
            }
            r.Passes = passes;
            r.Milliseconds = sw.Elapsed.TotalMilliseconds;
            return r;
        }

        private static FloodResult ComputeLocked(IReadOnlyList<FloodShape> shapes, Vec3 seed, double vs, double cubeSize, double gapClose)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int h = Math.Max(2, (int)Math.Ceiling(cubeSize / 2 / vs - 1e-9));
            if (h > MaxHalf) throw new InvalidOperationException("flood grid over the cap");
            int n = 2 * h + 1;
            long total = (long)n * n * n;
            if (buffer == null || buffer.Length < total) buffer = new byte[total];
            var g = buffer;
            Array.Clear(g, 0, (int)total);
            // Voxel centres on the port-frame lattice (multiples of the voxel size), the marker's voxel in the middle.
            var o = new Vec3((Math.Round(seed.X / vs) - h) * vs, (Math.Round(seed.Y / vs) - h) * vs, (Math.Round(seed.Z / vs) - h) * vs);
            double pad = vs * 0.8660254 + Math.Max(0, gapClose);
            int nn = n * n;

            foreach (var sh in shapes)
            {
                sh.Bounds(out var mn, out var mx);
                int x0 = Math.Max(0, (int)Math.Ceiling((mn.X - pad - o.X) / vs)), x1 = Math.Min(n - 1, (int)Math.Floor((mx.X + pad - o.X) / vs));
                int y0 = Math.Max(0, (int)Math.Ceiling((mn.Y - pad - o.Y) / vs)), y1 = Math.Min(n - 1, (int)Math.Floor((mx.Y + pad - o.Y) / vs));
                int z0 = Math.Max(0, (int)Math.Ceiling((mn.Z - pad - o.Z) / vs)), z1 = Math.Min(n - 1, (int)Math.Floor((mx.Z + pad - o.Z) / vs));
                if (x0 > x1 || y0 > y1 || z0 > z1) continue;
                for (int z = z0; z <= z1; z++)
                    for (int y = y0; y <= y1; y++)
                    {
                        int row = z * nn + y * n;
                        for (int x = x0; x <= x1; x++)
                        {
                            if (g[row + x] == Solid) continue;
                            if (sh.Distance(new Vec3(o.X + x * vs, o.Y + y * vs, o.Z + z * vs)) <= pad) g[row + x] = Solid;
                        }
                    }
            }

            var res = new FloodResult { LeakPoint = seed, VoxelSize = vs, CubeSize = 2 * h * vs };
            // The marker's own voxel may touch a wall: start from the nearest free voxel within 3 voxels.
            int start = -1; double best = double.MaxValue;
            for (int dz = -3; dz <= 3; dz++)
                for (int dy = -3; dy <= 3; dy++)
                    for (int dx = -3; dx <= 3; dx++)
                    {
                        int idx = (h + dz) * nn + (h + dy) * n + (h + dx);
                        if (g[idx] != Free) continue;
                        double d = dx * dx + dy * dy + dz * dz;
                        if (d < best) { best = d; start = idx; }
                    }
            if (start < 0) { res.Problem = FloodProblem.Blocked; res.Milliseconds = sw.Elapsed.TotalMilliseconds; return res; }

            int[] step = { 1, -1, n, -n, nn, -nn };
            var queue = new int[1 << 16];
            int head = 0, tail = 0, count = 0;
            void Push(int v)
            {
                if (count == queue.Length)
                {
                    var q2 = new int[queue.Length * 2];
                    for (int i = 0; i < count; i++) q2[i] = queue[(head + i) % queue.Length];
                    queue = q2; head = 0; tail = count;
                }
                queue[tail] = v; tail = (tail + 1) % queue.Length; count++;
            }
            g[start] = Seed;
            Push(start);
            int visited = 1, leak = -1;
            while (count > 0)
            {
                int c = queue[head]; head = (head + 1) % queue.Length; count--;
                int cz = c / nn, cy = (c / n) % n, cx = c % n;
                if (cx == 0 || cy == 0 || cz == 0 || cx == n - 1 || cy == n - 1 || cz == n - 1) { leak = c; break; }
                for (int d = 0; d < 6; d++)
                {
                    int nb = c + step[d];
                    if (g[nb] != Free) continue;
                    g[nb] = (byte)(2 + d);
                    visited++;
                    Push(nb);
                }
            }
            res.Visited = visited;
            Vec3 Centre(int i) => new Vec3(o.X + (i % n) * vs, o.Y + ((i / n) % n) * vs, o.Z + (i / nn) * vs);

            if (leak >= 0)
            {
                res.Problem = FloodProblem.Leak;
                var path = new List<int>();
                for (int c = leak; ; )
                {
                    path.Add(c);
                    byte v = g[c];
                    if (v == Seed || v < 2 || v > 7) break;
                    c -= step[v - 2];
                }
                path.Reverse();
                // The opening: the last voxel of the way out still enclosed on at least 4 of its 6 sides (a straight line of
                // voxels from it along that axis meets a wall before the side of the grid).
                int open = path[0];
                bool walled = false;
                foreach (var c in path)
                {
                    int cz = c / nn, cy = (c / n) % n, cx = c % n;
                    int[] pos = { cx, cy, cz };
                    int enclosed = 0;
                    for (int d = 0; d < 6; d++)
                    {
                        int ax = d / 2, dir = (d % 2) == 0 ? 1 : -1, st = d / 2 == 0 ? 1 : d / 2 == 1 ? n : nn;
                        int idx = c;
                        for (int k = pos[ax] + dir; k >= 0 && k < n; k += dir)
                        {
                            idx += dir * st;
                            if (g[idx] == Solid) { enclosed++; break; }
                        }
                    }
                    if (enclosed >= 4) { open = c; walled = true; }
                }
                // A leak goes out through an opening: walled in, then out into the open. Still walled in where it reaches the
                // cube side, or never walled in at all (walls only beyond the cube), the space is larger than the cube.
                if (!walled || open == path[path.Count - 1]) res.Problem = FloodProblem.TooLarge;
                res.LeakPoint = Centre(open);
                res.LeakPath.Add(Centre(path[0]));
                for (int i = 1; i + 1 < path.Count; i++)
                    if (path[i] - path[i - 1] != path[i + 1] - path[i]) res.LeakPath.Add(Centre(path[i]));
                if (path.Count > 1) res.LeakPath.Add(Centre(path[path.Count - 1]));
                res.Milliseconds = sw.Elapsed.TotalMilliseconds;
                return res;
            }

            // Err towards a space too big, never too small (user's rule): the walls are marked with a half-diagonal pad, so a
            // coarse voxel next to the space is often mostly air (a port face, a thin passage). Every wall voxel touching the
            // filled space (26-neighbour) counts as space too. Done after the leak test, so it never opens a way out.
            for (int c = 0; c < total; c++)
            {
                byte v = g[c];
                if (v < 2 || v > Seed) continue;
                for (int dz = -nn; dz <= nn; dz += nn)
                    for (int dy = -n; dy <= n; dy += n)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nb = c + dz + dy + dx;
                            if (g[nb] == Solid) { g[nb] = Edge; visited++; }
                        }
            }

            int bx0 = n, by0 = n, bz0 = n, bx1 = -1, by1 = -1, bz1 = -1;
            for (int z = 0; z < n; z++)
                for (int y = 0; y < n; y++)
                {
                    int row = z * nn + y * n;
                    for (int x = 0; x < n; x++)
                        if (g[row + x] >= 2)
                        {
                            if (x < bx0) bx0 = x; if (x > bx1) bx1 = x;
                            if (y < by0) by0 = y; if (y > by1) by1 = y;
                            if (z < bz0) bz0 = z; if (z > bz1) bz1 = z;
                        }
                }
            int rx = bx1 - bx0 + 1, ry = by1 - by0 + 1, rz = bz1 - bz0 + 1;
            var cells = new bool[rx * ry * rz];
            for (int z = 0; z < rz; z++)
                for (int y = 0; y < ry; y++)
                    for (int x = 0; x < rx; x++)
                        cells[(z * ry + y) * rx + x] = g[(z + bz0) * nn + (y + by0) * n + (x + bx0)] >= 2;
            res.Region = new FloodRegion(new Vec3(o.X + bx0 * vs, o.Y + by0 * vs, o.Z + bz0 * vs), vs, rx, ry, rz, cells, visited);
            res.Milliseconds = sw.Elapsed.TotalMilliseconds;
            return res;
        }
    }

    /// <summary>The Flood build area: the union of the filled spaces of the craft's Flood markers.</summary>
    public sealed class FloodVolume : BuildVolume
    {
        public IReadOnlyList<FloodRegion> Regions { get; }
        /// <summary>Extra tolerance (m) for parts against the voxel walls (the walls are marked conservatively).</summary>
        public double WallTolerance { get; }

        public FloodVolume(IReadOnlyList<FloodRegion> regions, double wallTolerance) { Regions = regions; WallTolerance = wallTolerance; }

        public override bool Contains(Vec3 p, double tolerance)
        {
            double t = Math.Max(tolerance, WallTolerance);
            foreach (var r in Regions) if (r.Contains(p, t)) return true;
            return false;
        }

        public double Volume { get { double v = 0; foreach (var r in Regions) v += r.Volume; return v; } }

        /// <summary>Drawn as its outline (<see cref="FloodRegion.FeatureEdges"/>), not as a mesh.</summary>
        public override BuildMesh GetMesh(double displayHeight = double.PositiveInfinity) => new BuildMesh(new Vec3[0], new int[0]);
    }
}
