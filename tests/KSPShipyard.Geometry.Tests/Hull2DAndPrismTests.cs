using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace KSPShipyard.Geometry.Tests
{
    public class Hull2DTests
    {
        [Fact]
        public void InteriorAndCollinearPointsDropped()
        {
            var pts = new List<Vec2>
            {
                new Vec2(0, 0), new Vec2(2, 0), new Vec2(2, 2), new Vec2(0, 2),
                new Vec2(1, 0), new Vec2(2, 1), new Vec2(1, 2), new Vec2(0, 1), new Vec2(0.5, 0), // collinear on edges
                new Vec2(1, 1), new Vec2(0.3, 1.7), new Vec2(0, 0), // interior + duplicate
            };
            var r = ConvexHull2D.Build(pts, 1e-9);
            Assert.True(r.Ok);
            Assert.Equal(4, r.Vertices.Count);
            double area = 0;
            for (int i = 0; i < 4; i++) area += Vec2.Cross(r.Vertices[i], r.Vertices[(i + 1) % 4]);
            Assert.Equal(8, area, 9); // 2·area, positive = CCW
        }

        [Fact]
        public void Triangle()
        {
            var r = ConvexHull2D.Build(new[] { new Vec2(0, 0), new Vec2(1, 0), new Vec2(0, 1) }, 1e-9);
            Assert.True(r.Ok);
            Assert.Equal(3, r.Vertices.Count);
        }

        [Fact]
        public void CollinearIsProblem()
        {
            var r = ConvexHull2D.Build(Enumerable.Range(0, 5).Select(i => new Vec2(i, 3 * i)).ToList(), 1e-9);
            Assert.False(r.Ok);
            Assert.Equal(BuildAreaProblem.Degenerate, r.Problem);
        }

        [Fact]
        public void TooFewAndCoincident()
        {
            Assert.Equal(BuildAreaProblem.TooFewPoints, ConvexHull2D.Build(new[] { new Vec2(0, 0), new Vec2(1, 1) }, 1e-9).Problem);
            Assert.Equal(BuildAreaProblem.Degenerate, ConvexHull2D.Build(new[] { new Vec2(1, 1), new Vec2(1, 1), new Vec2(1, 1) }, 1e-9).Problem);
        }

        [Fact]
        public void OutsideDistance()
        {
            var poly = ConvexHull2D.Build(new[] { new Vec2(0, 0), new Vec2(1, 0), new Vec2(1, 1), new Vec2(0, 1) }, 1e-9).Vertices;
            Assert.Equal(0, ConvexHull2D.OutsideDistance(poly, new Vec2(0.5, 0.5)));
            Assert.Equal(0.5, ConvexHull2D.OutsideDistance(poly, new Vec2(1.5, 0.5)), 12);
            Assert.Equal(Math.Sqrt(2), ConvexHull2D.OutsideDistance(poly, new Vec2(2, 2)), 12);
        }
    }

    public class GroundPrismTests
    {
        // Square 20 m markers on a slope, tilted up vector.
        private static (GroundPrism prism, Vec3 up, Vec3 a, Vec3 b) Make(double tol = 0.5, double height = 100)
        {
            var up = new Vec3(0.3, 1, -0.2).Normalized;
            var a = Vec3.Cross(up, Vec3.UnitZ).Normalized;
            var b = Vec3.Cross(a, up);
            var origin = new Vec3(5, -3, 2);
            var markers = new[]
            {
                origin, origin + a * 20 + up * 1.0, origin + a * 20 + b * 20 + up * 2.0, origin + b * 20 + up * 0.5,
                origin + a * 10 + b * 10 + up * 3.0, // interior marker, higher
            };
            var r = GroundPrism.Build(markers, up * 9.81, tol, height);
            Assert.True(r.Ok, r.Message);
            return ((GroundPrism)r.Volume, up, a, b);
        }

        [Fact]
        public void HeightLimits()
        {
            var (p, up, a, b) = Make();
            var c = new Vec3(5, -3, 2) + a * 10 + b * 10;
            double h0 = Vec3.Dot(new Vec3(5, -3, 2), up);
            Assert.Equal(h0, p.LowestMarkerHeight, 9);
            Assert.Equal(h0 - 0.5, p.BaseHeight, 9);
            Assert.Equal(h0 + 100, p.TopHeight, 9);
            Assert.True(p.Contains(c, 0));
            Assert.True(p.Contains(c - up * 0.49, 0));
            Assert.False(p.Contains(c - up * 0.51, 0));
            Assert.True(p.Contains(c + up * 99.9, 0));
            Assert.False(p.Contains(c + up * 100.1, 0));
        }

        [Fact]
        public void HorizontalToleranceAndPolygon()
        {
            var (p, up, a, b) = Make();
            var o = new Vec3(5, -3, 2) + up * 5;
            Assert.True(p.Contains(o + a * 20.4 + b * 10, 0.5));
            Assert.False(p.Contains(o + a * 20.6 + b * 10, 0.5));
            Assert.False(p.Contains(o + a * 20.4 + b * 10, 0));
            Assert.True(p.Contains(o - b * 0.3, 0.5));
            Assert.Equal(4, p.Polygon.Count);
            Assert.Equal(new[] { 1 }, p.FindOutside(new[] { o + a, o - a * 2 }, 0.5));
        }

        [Fact]
        public void Degenerate()
        {
            var up = Vec3.UnitY;
            Assert.Equal(BuildAreaProblem.TooFewPoints, GroundPrism.Build(new[] { Vec3.Zero, Vec3.UnitX }, up, 0.5, 10).Problem);
            // Markers stacked along up are collinear once projected.
            var stacked = new[] { Vec3.Zero, up * 3, up * 7, new Vec3(1e-12, 9, 0) };
            Assert.Equal(BuildAreaProblem.Degenerate, GroundPrism.Build(stacked, up, 0.5, 10).Problem);
            var line = new[] { Vec3.Zero, new Vec3(1, 5, 0), new Vec3(2, -1, 0) };
            Assert.Equal(BuildAreaProblem.Degenerate, GroundPrism.Build(line, up, 0.5, 10).Problem);
            Assert.Equal(BuildAreaProblem.InvalidInput, GroundPrism.Build(new[] { Vec3.Zero, Vec3.UnitX, Vec3.UnitZ }, Vec3.Zero, 0.5, 10).Problem);
        }

        [Fact]
        public void MeshCappedAtDisplayHeight()
        {
            var (p, up, _, _) = Make();
            var m = p.GetMesh(20);
            Assert.Equal(8, m.Vertices.Count);
            Assert.Equal(4 * 6 + 2 * 2 * 3, m.Triangles.Count);
            double maxH = m.Vertices.Max(v => Vec3.Dot(v, up));
            Assert.Equal(p.BaseHeight + 20, maxH, 9);
            Assert.Equal(p.TopHeight, p.GetMesh().Vertices.Max(v => Vec3.Dot(v, up)), 9);
            // Walls face outward: centroid of the prism is behind every triangle.
            var centre = m.Vertices.Aggregate(Vec3.Zero, (s, v) => s + v) / m.Vertices.Count;
            for (int t = 0; t < m.Triangles.Count; t += 3)
            {
                var v0 = m.Vertices[m.Triangles[t]]; var v1 = m.Vertices[m.Triangles[t + 1]]; var v2 = m.Vertices[m.Triangles[t + 2]];
                Assert.True(Vec3.Dot(Vec3.Cross(v1 - v0, v2 - v0), centre - v0) < 0);
            }
        }
    }
}
