using System;
using System.Collections.Generic;

namespace KSPShipyard.Geometry
{
    /// <summary>Triangle mesh for drawing a build area. Triangles are CCW seen from outside.</summary>
    public sealed class BuildMesh
    {
        public IReadOnlyList<Vec3> Vertices { get; }
        public IReadOnlyList<int> Triangles { get; }
        public BuildMesh(IReadOnlyList<Vec3> vertices, IReadOnlyList<int> triangles) { Vertices = vertices; Triangles = triangles; }
    }

    /// <summary>A build area (PLAN §7): the volume the assembled craft must fit in, in the port frame.</summary>
    public abstract class BuildVolume
    {
        /// <summary>True when p is inside, or within tolerance of the boundary.</summary>
        public abstract bool Contains(Vec3 p, double tolerance);

        /// <summary>Mesh for drawing. displayHeight caps tall volumes (ground prism); ignored by the orbital hull.</summary>
        public abstract BuildMesh GetMesh(double displayHeight = double.PositiveInfinity);

        /// <summary>Indices of the points that are not contained (e.g. part bound corners).</summary>
        public List<int> FindOutside(IReadOnlyList<Vec3> points, double tolerance)
        {
            var outside = new List<int>();
            for (int i = 0; i < points.Count; i++)
                if (!Contains(points[i], tolerance)) outside.Add(i);
            return outside;
        }
    }

    /// <summary>Either a build volume or a human-readable reason why there is none.</summary>
    public sealed class BuildVolumeResult
    {
        public BuildVolume Volume { get; }
        public BuildAreaProblem Problem { get; }
        public string Message { get; }
        public bool Ok => Volume != null;

        private BuildVolumeResult(BuildVolume v, BuildAreaProblem p, string m) { Volume = v; Problem = p; Message = m; }
        public static BuildVolumeResult Success(BuildVolume v) => new BuildVolumeResult(v, BuildAreaProblem.None, null);
        public static BuildVolumeResult Failure(BuildAreaProblem p, string m) => new BuildVolumeResult(null, p, m);
    }

    /// <summary>Orbital build area: the 3D convex hull of the markers.</summary>
    public sealed class OrbitalHull : BuildVolume
    {
        public Hull3DResult Hull { get; }
        /// <summary>The tolerance for points read from the game (single-precision positions).</summary>
        public const double GameEps = 1e-4;
        private OrbitalHull(Hull3DResult hull) { Hull = hull; }

        public static BuildVolumeResult Build(IReadOnlyList<Vec3> markers, double eps = 1e-6)
        {
            var h = ConvexHull3D.Build(markers, eps);
            return h.Ok ? BuildVolumeResult.Success(new OrbitalHull(h)) : BuildVolumeResult.Failure(h.Problem, h.Message);
        }

        public override bool Contains(Vec3 p, double tolerance)
        {
            foreach (var pl in Hull.Planes)
                if (pl.SignedDistance(p) > tolerance) return false;
            return true;
        }

        public override BuildMesh GetMesh(double displayHeight = double.PositiveInfinity) =>
            new BuildMesh(Hull.Vertices, Hull.Triangles);
    }

    /// <summary>
    /// Ground build area: the 2D hull of the markers projected onto the plane perpendicular to gravity up,
    /// extruded from (lowest marker − groundTolerance) to (lowest marker + groundBuildHeight).
    /// </summary>
    public sealed class GroundPrism : BuildVolume
    {
        public Vec3 Up { get; }
        /// <summary>Orthonormal basis of the ground plane; (U, V, Up) is right-handed.</summary>
        public Vec3 U { get; }
        public Vec3 V { get; }
        /// <summary>CCW polygon in (U, V) coordinates.</summary>
        public IReadOnlyList<Vec2> Polygon { get; }
        public double LowestMarkerHeight { get; }
        public double BaseHeight { get; }
        public double TopHeight { get; }

        private GroundPrism(Vec3 up, Vec3 u, Vec3 v, IReadOnlyList<Vec2> poly, double lowest, double bottom, double top)
        { Up = up; U = u; V = v; Polygon = poly; LowestMarkerHeight = lowest; BaseHeight = bottom; TopHeight = top; }

        public static BuildVolumeResult Build(IReadOnlyList<Vec3> markers, Vec3 up, double groundTolerance,
            double groundBuildHeight, double eps = 1e-6)
        {
            int n = markers?.Count ?? 0;
            if (n < 3)
                return BuildVolumeResult.Failure(BuildAreaProblem.TooFewPoints, $"Need at least 3 markers, found {n}.");
            if (!(up.Length > 1e-12) || double.IsNaN(up.Length) || double.IsInfinity(up.Length))
                return BuildVolumeResult.Failure(BuildAreaProblem.InvalidInput, "Gravity up direction is undefined.");
            up = up.Normalized;
            // Any axis not near-parallel to up seeds the basis.
            var seed = Math.Abs(up.X) < 0.9 ? Vec3.UnitX : Vec3.UnitY;
            var u = Vec3.Cross(seed, up).Normalized;
            var v = Vec3.Cross(up, u);

            var pts = new Vec2[n];
            double lowest = double.MaxValue;
            for (int i = 0; i < n; i++)
            {
                pts[i] = new Vec2(Vec3.Dot(markers[i], u), Vec3.Dot(markers[i], v));
                lowest = Math.Min(lowest, Vec3.Dot(markers[i], up));
            }
            var hull = ConvexHull2D.Build(pts, eps);
            if (!hull.Ok)
                return BuildVolumeResult.Failure(hull.Problem, hull.Message);
            return BuildVolumeResult.Success(new GroundPrism(up, u, v, hull.Vertices, lowest,
                lowest - groundTolerance, lowest + groundBuildHeight));
        }

        public Vec2 Project(Vec3 p) => new Vec2(Vec3.Dot(p, U), Vec3.Dot(p, V));
        public double Height(Vec3 p) => Vec3.Dot(p, Up);

        /// <summary>Tolerance applies to the horizontal polygon; heights are checked against [BaseHeight, TopHeight].</summary>
        public override bool Contains(Vec3 p, double tolerance)
        {
            double h = Height(p);
            if (h < BaseHeight || h > TopHeight) return false;
            return ConvexHull2D.OutsideDistance(Polygon, Project(p)) <= tolerance;
        }

        /// <summary>Side walls and both caps, from BaseHeight to min(TopHeight, BaseHeight + displayHeight).</summary>
        public override BuildMesh GetMesh(double displayHeight = double.PositiveInfinity)
        {
            double top = Math.Min(TopHeight, BaseHeight + Math.Max(0, displayHeight));
            int m = Polygon.Count;
            var verts = new List<Vec3>(2 * m);
            foreach (var q in Polygon) verts.Add(U * q.X + V * q.Y + Up * BaseHeight);
            foreach (var q in Polygon) verts.Add(U * q.X + V * q.Y + Up * top);
            var tris = new List<int>();
            for (int i = 0; i < m; i++)
            {
                int j = (i + 1) % m;
                // Polygon is CCW seen from above, so outward walls are (i, j, j+m) and (i, j+m, i+m).
                tris.Add(i); tris.Add(j); tris.Add(j + m);
                tris.Add(i); tris.Add(j + m); tris.Add(i + m);
            }
            for (int i = 1; i + 1 < m; i++)
            {
                tris.Add(m); tris.Add(m + i); tris.Add(m + i + 1); // top, CCW from above
                tris.Add(0); tris.Add(i + 1); tris.Add(i);         // bottom, CCW from below
            }
            return new BuildMesh(verts, tris);
        }
    }
}
