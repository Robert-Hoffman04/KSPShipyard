using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace KSPShipyard.Geometry.Tests
{
    public class Hull3DTests
    {
        internal static List<Vec3> Cube(double s = 1)
        {
            var l = new List<Vec3>();
            for (int i = 0; i < 8; i++)
                l.Add(new Vec3((i & 1) * s, ((i >> 1) & 1) * s, ((i >> 2) & 1) * s));
            return l;
        }

        private static BuildVolume Vol(IReadOnlyList<Vec3> pts)
        {
            var r = OrbitalHull.Build(pts);
            Assert.True(r.Ok, r.Message);
            return r.Volume;
        }

        [Fact]
        public void CubeContainsCentreRejectsOutside()
        {
            var v = Vol(Cube());
            Assert.True(v.Contains(new Vec3(0.5, 0.5, 0.5), 0));
            Assert.False(v.Contains(new Vec3(1.5, 0.5, 0.5), 0.05));
            Assert.False(v.Contains(new Vec3(-0.1, 0.5, 0.5), 0.05));
            Assert.Equal(12, ((OrbitalHull)v).Hull.FaceCount);
        }

        [Fact]
        public void CubeToleranceAtBoundary()
        {
            var v = Vol(Cube());
            Assert.True(v.Contains(new Vec3(1.0, 0.5, 0.5), 0));
            Assert.True(v.Contains(new Vec3(1.04, 0.5, 0.5), 0.05));
            Assert.False(v.Contains(new Vec3(1.06, 0.5, 0.5), 0.05));
            Assert.True(v.Contains(new Vec3(1.03, 1.03, 1.03), 0.05));
        }

        [Fact]
        public void Tetrahedron()
        {
            var pts = new[] { new Vec3(0, 0, 0), new Vec3(1, 0, 0), new Vec3(0, 1, 0), new Vec3(0, 0, 1) };
            var r = OrbitalHull.Build(pts);
            Assert.True(r.Ok);
            var h = ((OrbitalHull)r.Volume).Hull;
            Assert.Equal(4, h.FaceCount);
            Assert.Equal(4, h.Vertices.Count);
            Assert.True(r.Volume.Contains(new Vec3(0.1, 0.1, 0.1), 0));
            Assert.False(r.Volume.Contains(new Vec3(0.5, 0.5, 0.5), 0.01));
            Assert.True(r.Volume.Contains(new Vec3(1 / 3.0, 1 / 3.0, 1 / 3.0), 1e-9));
        }

        [Fact]
        public void CubeWithInteriorPointsHasOnlyCubeVertices()
        {
            var rng = new Random(1);
            var pts = new List<Vec3>();
            for (int i = 0; i < 100; i++)
                pts.Add(new Vec3(rng.NextDouble(), rng.NextDouble(), rng.NextDouble()) * 0.98 + new Vec3(0.01, 0.01, 0.01));
            pts.InsertRange(37, Cube());
            var v = (OrbitalHull)Vol(pts);
            Assert.Equal(8, v.Hull.Vertices.Count);
            foreach (var c in Cube()) Assert.Contains(c, v.Hull.Vertices);

            for (int i = 0; i < 2000; i++)
            {
                var q = new Vec3(rng.NextDouble() * 1.4 - 0.2, rng.NextDouble() * 1.4 - 0.2, rng.NextDouble() * 1.4 - 0.2);
                bool inCube = q.X >= 0 && q.X <= 1 && q.Y >= 0 && q.Y <= 1 && q.Z >= 0 && q.Z <= 1;
                Assert.Equal(inCube, v.Contains(q, 0));
            }
        }

        [Fact]
        public void ClosedOrientedMesh()
        {
            var rng = new Random(5);
            var pts = Enumerable.Range(0, 60).Select(_ => new Vec3(rng.NextDouble(), rng.NextDouble(), rng.NextDouble())).ToList();
            var h = ((OrbitalHull)Vol(pts)).Hull;
            var edges = new HashSet<(int, int)>();
            for (int t = 0; t < h.Triangles.Count; t += 3)
                for (int k = 0; k < 3; k++)
                    Assert.True(edges.Add((h.Triangles[t + k], h.Triangles[t + (k + 1) % 3])));
            foreach (var (a, b) in edges) Assert.Contains((b, a), edges);
            Assert.Equal(2 * h.Vertices.Count - 4, h.FaceCount); // Euler, triangulated
        }

        [Theory]
        [InlineData(1, 50, 1.0)]
        [InlineData(2, 200, 1.0)]
        [InlineData(3, 100, 1000.0)]
        [InlineData(4, 100, 0.01)]
        public void RandomCloudContainsAllInputs(int seed, int count, double scale)
        {
            var rng = new Random(seed);
            var pts = new List<Vec3>();
            for (int i = 0; i < count; i++)
            {
                // Mix of a sphere surface (many hull points) and a box.
                var d = new Vec3(rng.NextDouble() - 0.5, rng.NextDouble() - 0.5, rng.NextDouble() - 0.5);
                pts.Add((i % 2 == 0 ? d.Normalized : d) * scale + new Vec3(100, -50, 7));
            }
            var v = Vol(pts);
            double eps = 1e-6 * Math.Max(1, scale);
            foreach (var p in pts) Assert.True(v.Contains(p, eps));
            Assert.False(v.Contains(new Vec3(100, -50, 7) + new Vec3(2 * scale, 0, 0), eps));
            Assert.True(v.Contains(new Vec3(100, -50, 7), 0));
        }

        public static IEnumerable<object[]> Degenerate()
        {
            yield return new object[] { new Vec3[0], BuildAreaProblem.TooFewPoints };
            yield return new object[] { new[] { new Vec3(1, 2, 3) }, BuildAreaProblem.TooFewPoints };
            yield return new object[] { new[] { new Vec3(0, 0, 0), new Vec3(1, 0, 0) }, BuildAreaProblem.TooFewPoints };
            yield return new object[] { new[] { new Vec3(0, 0, 0), new Vec3(1, 0, 0), new Vec3(0, 1, 0) }, BuildAreaProblem.TooFewPoints };
            yield return new object[] { new[] { new Vec3(0, 0, 0), new Vec3(1, 0, 0), new Vec3(1, 1, 0), new Vec3(0, 1, 0) }, BuildAreaProblem.Degenerate };
            yield return new object[] { Enumerable.Range(0, 8).Select(i => new Vec3(Math.Cos(i), Math.Sin(i), 0) + new Vec3(0, 0, 5)).ToArray(), BuildAreaProblem.Degenerate };
            yield return new object[] { Enumerable.Range(0, 6).Select(i => new Vec3(i, 2 * i, -i)).ToArray(), BuildAreaProblem.Degenerate };
            yield return new object[] { Enumerable.Repeat(new Vec3(3, 3, 3), 5).ToArray(), BuildAreaProblem.Degenerate };
            // Coplanar but tilted, with duplicates.
            yield return new object[] { new[] { new Vec3(0, 0, 0), new Vec3(1, 1, 1), new Vec3(1, 1, 1), new Vec3(1, -1, 0), new Vec3(2, 0, 1) }, BuildAreaProblem.Degenerate };
        }

        [Theory]
        [MemberData(nameof(Degenerate))]
        public void DegenerateSetsReportProblem(Vec3[] pts, BuildAreaProblem expected)
        {
            var r = OrbitalHull.Build(pts);
            Assert.False(r.Ok);
            Assert.Null(r.Volume);
            Assert.Equal(expected, r.Problem);
            Assert.False(string.IsNullOrEmpty(r.Message));
        }

        [Fact]
        public void CoincidentDuplicatesOfValidSetStillWork()
        {
            var pts = Cube().Concat(Cube()).Concat(Cube()).ToList();
            var h = ((OrbitalHull)Vol(pts)).Hull;
            Assert.Equal(8, h.Vertices.Count);
        }

        [Fact]
        public void NearCoplanarThinSlab()
        {
            // 10 m × 10 m × 1 cm, with extra points on both faces.
            var pts = new List<Vec3>();
            var rng = new Random(9);
            for (int i = 0; i < 8; i++) pts.Add(new Vec3((i & 1) * 10, ((i >> 1) & 1) * 10, ((i >> 2) & 1) * 0.01));
            for (int i = 0; i < 30; i++) pts.Add(new Vec3(rng.NextDouble() * 10, rng.NextDouble() * 10, (i % 2) * 0.01));
            var v = Vol(pts);
            Assert.True(v.Contains(new Vec3(5, 5, 0.005), 0));
            Assert.True(v.Contains(new Vec3(0.001, 9.999, 0.009), 0));
            Assert.False(v.Contains(new Vec3(5, 5, 0.02), 0.001));
            Assert.False(v.Contains(new Vec3(5, 5, -0.01), 0.001));
            Assert.False(v.Contains(new Vec3(10.1, 5, 0.005), 0.001));
            foreach (var p in pts) Assert.True(v.Contains(p, 1e-6));
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void FlatRingsWithFloatNoise(int seed)
        {
            // A dock: two elliptical rings and a small one on top, rotated, coordinates rounded to floats far from the origin.
            var rnd = new System.Random(seed);
            double a = rnd.NextDouble() * 6, c = rnd.NextDouble() * 6;
            Vec3 R(double x, double y, double z)
            {
                double x1 = x * System.Math.Cos(a) - y * System.Math.Sin(a), y1 = x * System.Math.Sin(a) + y * System.Math.Cos(a);
                double y2 = y1 * System.Math.Cos(c) - z * System.Math.Sin(c), z2 = y1 * System.Math.Sin(c) + z * System.Math.Cos(c);
                return new Vec3((float)(x1 + 70) - 70, (float)(y2 + 70) - 70, (float)(z2 + 70) - 70);
            }
            var pts = new System.Collections.Generic.List<Vec3>();
            foreach (var (rx, rz, y) in new[] { (6.5, 4.5, -12.1), (6.5, 4.5, 4.15), (1.5, 1.5, 5.75) })
                for (int i = 0; i < 24; i++) pts.Add(R(rx * System.Math.Cos(i * System.Math.PI / 12), y, rz * System.Math.Sin(i * System.Math.PI / 12)));
            var h = ConvexHull3D.Build(pts, 1e-4);
            Assert.True(h.Ok);
            Assert.Equal(72, h.Vertices.Count);
            Assert.Equal(2 * 72 - 4, h.FaceCount);
            var v = OrbitalHull.Build(pts).Volume;
            foreach (var p in pts) Assert.True(v.Contains(p, 0.001));
            Assert.True(v.Contains(R(0, 5.1, 0), 0));
            Assert.True(v.Contains(R(0, -12, 0), 0));
            Assert.False(v.Contains(R(0, 6, 0), 0.1));
            Assert.False(v.Contains(R(6.5, 0, 4.5), 0.1));
        }

        [Fact]
        public void FindOutsideReturnsIndices()
        {
            var v = Vol(Cube());
            var test = new[] { new Vec3(0.5, 0.5, 0.5), new Vec3(2, 0, 0), new Vec3(1, 1, 1), new Vec3(0.5, -1, 0.5) };
            Assert.Equal(new[] { 1, 3 }, v.FindOutside(test, 0.01));
        }

        [Fact]
        public void OrbitalMeshMatchesHull()
        {
            var v = (OrbitalHull)Vol(Cube());
            var m = v.GetMesh();
            Assert.Equal(8, m.Vertices.Count);
            Assert.Equal(36, m.Triangles.Count);
        }
    }
}
