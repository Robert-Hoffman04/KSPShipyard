using System;
using System.Collections.Generic;

namespace KSPShipyard.Geometry
{
    /// <summary>Why a build area could not be made.</summary>
    public enum BuildAreaProblem
    {
        None,
        /// <summary>Fewer markers than the area type needs.</summary>
        TooFewPoints,
        /// <summary>All markers coincide, or lie (nearly) on a line, or (3D) on a plane.</summary>
        Degenerate,
        /// <summary>An input such as the up vector is unusable.</summary>
        InvalidInput,
        /// <summary>Flood marker: the space around it is open.</summary>
        Leak,
        /// <summary>Flood marker: the space is still walled in at the side of the max-size cube (larger than floodMaxSize).</summary>
        TooLarge,
        /// <summary>Flood marker: no free space at the marker (it sits inside a part).</summary>
        Blocked,
        /// <summary>Flood marker: the space is still being computed.</summary>
        Pending,
        /// <summary>Flood marker: the build port does not open into the space.</summary>
        PortOutside,
        /// <summary>Flood marker: its volume has never been scanned (Scan Volume).</summary>
        NotScanned,
    }

    /// <summary>Outward plane: n·p - Offset is the signed distance (positive outside).</summary>
    public readonly struct Plane
    {
        public readonly Vec3 Normal;
        public readonly double Offset;
        public Plane(Vec3 normal, double offset) { Normal = normal; Offset = offset; }
        public double SignedDistance(Vec3 p) => Vec3.Dot(Normal, p) - Offset;
    }

    public sealed class Hull3DResult
    {
        /// <summary>Hull vertices (only points on the hull).</summary>
        public IReadOnlyList<Vec3> Vertices { get; }
        /// <summary>Triangles as index triples into Vertices, counter-clockwise seen from outside.</summary>
        public IReadOnlyList<int> Triangles { get; }
        /// <summary>One outward plane per triangle.</summary>
        public IReadOnlyList<Plane> Planes { get; }
        public BuildAreaProblem Problem { get; }
        public string Message { get; }
        public bool Ok => Problem == BuildAreaProblem.None;
        public int FaceCount => Planes?.Count ?? 0;

        internal Hull3DResult(IReadOnlyList<Vec3> v, IReadOnlyList<int> t, IReadOnlyList<Plane> p,
            BuildAreaProblem problem, string message)
        { Vertices = v; Triangles = t; Planes = p; Problem = problem; Message = message; }

        internal static Hull3DResult Fail(BuildAreaProblem p, string m) => new Hull3DResult(null, null, null, p, m);
    }

    /// <summary>Incremental 3D convex hull. Marker counts are small; robustness over speed.</summary>
    public static class ConvexHull3D
    {
        private sealed class Face
        {
            public int A, B, C;
            public Vec3 N;
            public double D;
            public bool Alive = true;
            public double Dist(Vec3 p) => Vec3.Dot(N, p) - D;
        }

        /// <param name="eps">Absolute tolerance in metres; raised to at least 1e-9 of the cloud extent.</param>
        public static Hull3DResult Build(IReadOnlyList<Vec3> points, double eps)
        {
            int n = points?.Count ?? 0;
            if (n < 4)
                return Hull3DResult.Fail(BuildAreaProblem.TooFewPoints, $"Need at least 4 markers, found {n}.");

            // Extreme points along the axes; the farthest pair seeds the tetrahedron.
            var ext = new int[6];
            for (int i = 0; i < n; i++)
            {
                var p = points[i];
                if (p.X < points[ext[0]].X) ext[0] = i; if (p.X > points[ext[1]].X) ext[1] = i;
                if (p.Y < points[ext[2]].Y) ext[2] = i; if (p.Y > points[ext[3]].Y) ext[3] = i;
                if (p.Z < points[ext[4]].Z) ext[4] = i; if (p.Z > points[ext[5]].Z) ext[5] = i;
            }
            int i0 = 0, i1 = 0; double best = -1;
            for (int a = 0; a < 6; a++)
                for (int b = a + 1; b < 6; b++)
                {
                    double d = (points[ext[a]] - points[ext[b]]).LengthSquared;
                    if (d > best) { best = d; i0 = ext[a]; i1 = ext[b]; }
                }
            double extent = Math.Sqrt(best);
            double e = Tol.Effective(eps, extent);
            if (extent <= e)
                return Hull3DResult.Fail(BuildAreaProblem.Degenerate, "All markers are at the same spot.");

            // Farthest from the line i0-i1.
            var dir = (points[i1] - points[i0]) / extent;
            int i2 = -1; best = -1;
            for (int i = 0; i < n; i++)
            {
                double d = Vec3.Cross(points[i] - points[i0], dir).Length;
                if (d > best) { best = d; i2 = i; }
            }
            if (best <= e)
                return Hull3DResult.Fail(BuildAreaProblem.Degenerate, "All markers are in a line.");

            // Farthest from the plane i0-i1-i2.
            var pn = Vec3.Cross(points[i1] - points[i0], points[i2] - points[i0]).Normalized;
            int i3 = -1; best = -1;
            for (int i = 0; i < n; i++)
            {
                double d = Math.Abs(Vec3.Dot(points[i] - points[i0], pn));
                if (d > best) { best = d; i3 = i; }
            }
            if (best <= e)
                return Hull3DResult.Fail(BuildAreaProblem.Degenerate, "All markers are in one plane.");

            var faces = new List<Face>();
            Face Make(int a, int b, int c)
            {
                var nn = Vec3.Cross(points[b] - points[a], points[c] - points[a]).Normalized;
                var f = new Face { A = a, B = b, C = c, N = nn, D = Vec3.Dot(nn, points[a]) };
                faces.Add(f);
                return f;
            }
            void MakeOriented(int a, int b, int c, int opposite)
            {
                var f = Make(a, b, c);
                if (f.Dist(points[opposite]) > 0)
                {
                    f.B = c; f.C = b; f.N = -f.N; f.D = -f.D;
                }
            }
            MakeOriented(i0, i1, i2, i3);
            MakeOriented(i0, i1, i3, i2);
            MakeOriented(i0, i2, i3, i1);
            MakeOriented(i1, i2, i3, i0);

            // Add remaining points, farthest from the seed centroid first (fewer rebuilt faces).
            var centroid = (points[i0] + points[i1] + points[i2] + points[i3]) / 4;
            var order = new List<int>(n);
            for (int i = 0; i < n; i++)
                if (i != i0 && i != i1 && i != i2 && i != i3) order.Add(i);
            order.Sort((a, b) => (points[b] - centroid).LengthSquared.CompareTo((points[a] - centroid).LengthSquared));

            var visibleEdges = new HashSet<long>();
            var visible = new List<Face>();
            var edgeFace = new Dictionary<long, Face>();
            foreach (int pi in order)
            {
                var p = points[pi];
                visible.Clear();
                Face seed = null;
                double far = e;
                foreach (var f in faces)
                {
                    double d = f.Dist(p);
                    if (d > far) { far = d; seed = f; }
                }
                if (seed == null) continue; // inside or within e of the hull

                // The faces to replace: from the one seen best, across edges to every face that sees the point or is coplanar
                // with it. Kept connected, and without coplanar faces on the rim (those would give slivers), so that many
                // points in one plane stay sound despite rounding.
                edgeFace.Clear();
                foreach (var f in faces) { edgeFace[Key(f.A, f.B)] = f; edgeFace[Key(f.B, f.C)] = f; edgeFace[Key(f.C, f.A)] = f; }
                seed.Alive = false;
                visible.Add(seed);
                for (int vi = 0; vi < visible.Count; vi++)
                {
                    var f = visible[vi];
                    Grow(f.B, f.A); Grow(f.C, f.B); Grow(f.A, f.C);
                }
                void Grow(int a, int b)
                {
                    if (edgeFace.TryGetValue(Key(a, b), out var g) && g.Alive && g.Dist(p) > -e) { g.Alive = false; visible.Add(g); }
                }

                visibleEdges.Clear();
                foreach (var f in visible)
                {
                    visibleEdges.Add(Key(f.A, f.B)); visibleEdges.Add(Key(f.B, f.C)); visibleEdges.Add(Key(f.C, f.A));
                }
                foreach (var f in visible)
                {
                    AddIfHorizon(f.A, f.B); AddIfHorizon(f.B, f.C); AddIfHorizon(f.C, f.A);
                }
                void AddIfHorizon(int a, int b)
                {
                    if (!visibleEdges.Contains(Key(b, a))) Make(a, b, pi);
                }
                faces.RemoveAll(f => !f.Alive);
            }

            // Compact to hull vertices only.
            var map = new Dictionary<int, int>();
            var verts = new List<Vec3>();
            var tris = new List<int>();
            var planes = new List<Plane>();
            int Map(int i)
            {
                if (!map.TryGetValue(i, out int m)) { m = verts.Count; map[i] = m; verts.Add(points[i]); }
                return m;
            }
            foreach (var f in faces)
            {
                if (!f.Alive) continue;
                tris.Add(Map(f.A)); tris.Add(Map(f.B)); tris.Add(Map(f.C));
                planes.Add(new Plane(f.N, f.D));
            }
            return new Hull3DResult(verts, tris, planes, BuildAreaProblem.None, null);
        }

        private static long Key(int a, int b) => ((long)a << 32) | (uint)b;
    }
}
