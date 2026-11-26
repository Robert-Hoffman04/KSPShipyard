using System.Collections.Generic;
using Xunit;

namespace KSPShipyard.Geometry.Tests
{
    public class FloodFillTests
    {
        /// <summary>A hollow box (inner half size h, walls t thick) from six box shapes; open drops the +X wall.</summary>
        private static List<FloodShape> HollowBox(double h, double t, bool open = false)
        {
            var l = new List<FloodShape>();
            double o = h + t / 2, e = h + t;
            for (int axis = 0; axis < 3; axis++)
                foreach (var sgn in new[] { 1, -1 })
                {
                    if (open && axis == 0 && sgn == 1) continue;
                    var c = axis == 0 ? new Vec3(sgn * o, 0, 0) : axis == 1 ? new Vec3(0, sgn * o, 0) : new Vec3(0, 0, sgn * o);
                    var hx = new Vec3(axis == 0 ? t / 2 : e, 0, 0);
                    var hy = new Vec3(0, axis == 1 ? t / 2 : e, 0);
                    var hz = new Vec3(0, 0, axis == 2 ? t / 2 : e);
                    l.Add(FloodShape.Box(c, hx, hy, hz));
                }
            return l;
        }

        [Fact]
        public void ClosedBoxFillsInside()
        {
            var r = FloodFill.Compute(HollowBox(2, 0.1), new Vec3(0.3, -0.2, 0.1), new FloodSettings());
            Assert.True(r.Ok, r.Problem.ToString());
            var v = new FloodVolume(new[] { r.Region }, 0.3);
            Assert.True(v.Contains(new Vec3(1.9, 1.9, -1.9), 0));
            Assert.True(v.Contains(Vec3.Zero, 0));
            Assert.False(v.Contains(new Vec3(3, 0, 0), 0));
            Assert.InRange(r.Region.Volume, 30, 64);
            Assert.Equal(12, r.Region.FeatureEdges().Count);
        }

        [Fact]
        public void OpenBoxLeaksThroughTheOpening()
        {
            var r = FloodFill.Compute(HollowBox(2, 0.1, open: true), Vec3.Zero, new FloodSettings { MaxSize = 20 });
            Assert.Equal(FloodProblem.Leak, r.Problem);
            Assert.InRange(r.LeakPoint.X, 1.5, 3.0);
            Assert.True(r.LeakPath.Count >= 2);
        }

        [Fact]
        public void TooBigSpaceLeaks()
        {
            var r = FloodFill.Compute(HollowBox(6, 0.1), Vec3.Zero, new FloodSettings { MaxSize = 8 });
            Assert.Equal(FloodProblem.Leak, r.Problem);
        }

        [Fact]
        public void MeshWallsBlock()
        {
            // A closed triangulated cube (surface only, like a mesh collider).
            var s = new List<FloodShape>();
            double h = 1.5;
            Vec3 P(int i) => new Vec3((i & 1) == 0 ? -h : h, (i & 2) == 0 ? -h : h, (i & 4) == 0 ? -h : h);
            int[][] faces = { new[] { 0, 1, 3, 2 }, new[] { 4, 5, 7, 6 }, new[] { 0, 1, 5, 4 }, new[] { 2, 3, 7, 6 }, new[] { 0, 2, 6, 4 }, new[] { 1, 3, 7, 5 } };
            foreach (var f in faces) { s.Add(FloodShape.Triangle(P(f[0]), P(f[1]), P(f[2]))); s.Add(FloodShape.Triangle(P(f[0]), P(f[2]), P(f[3]))); }
            var r = FloodFill.Compute(s, Vec3.Zero, new FloodSettings());
            Assert.True(r.Ok);
            Assert.True(new FloodVolume(new[] { r.Region }, 0.3).Contains(new Vec3(1.4, 0, 0), 0));
        }

        [Fact]
        public void MarkerInsideSolidIsBlocked()
        {
            var r = FloodFill.Compute(new[] { FloodShape.Sphere(Vec3.Zero, 2) }, Vec3.Zero, new FloodSettings());
            Assert.Equal(FloodProblem.Blocked, r.Problem);
        }
    }
}
