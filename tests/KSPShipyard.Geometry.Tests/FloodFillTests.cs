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
        public void TooBigSpaceIsTooLargeNotALeak()
        {
            var r = FloodFill.Compute(HollowBox(6, 0.1), Vec3.Zero, new FloodSettings { MaxSize = 8 });
            Assert.Equal(FloodProblem.TooLarge, r.Problem);
            Assert.True(r.CubeSize >= 8);
        }

        /// <summary>A closed 120 m long tunnel (10 x 10 m section), the marker near one end, like the user's FLOOD FILL FAIL save.</summary>
        private static List<FloodShape> Tunnel()
        {
            double t = 1, hx = 60, hy = 5, hz = 5, cx = 55;
            return new List<FloodShape>
            {
                FloodShape.Box(new Vec3(cx, hy + t / 2, 0), new Vec3(hx + t, 0, 0), new Vec3(0, t / 2, 0), new Vec3(0, 0, hz + t)),
                FloodShape.Box(new Vec3(cx, -hy - t / 2, 0), new Vec3(hx + t, 0, 0), new Vec3(0, t / 2, 0), new Vec3(0, 0, hz + t)),
                FloodShape.Box(new Vec3(cx, 0, hz + t / 2), new Vec3(hx + t, 0, 0), new Vec3(0, hy + t, 0), new Vec3(0, 0, t / 2)),
                FloodShape.Box(new Vec3(cx, 0, -hz - t / 2), new Vec3(hx + t, 0, 0), new Vec3(0, hy + t, 0), new Vec3(0, 0, t / 2)),
                FloodShape.Box(new Vec3(cx + hx + t / 2, 0, 0), new Vec3(t / 2, 0, 0), new Vec3(0, hy + t, 0), new Vec3(0, 0, hz + t)),
                FloodShape.Box(new Vec3(cx - hx - t / 2, 0, 0), new Vec3(t / 2, 0, 0), new Vec3(0, hy + t, 0), new Vec3(0, 0, hz + t)),
            };
        }

        /// <summary>Err big: with 0.63 m voxels a point 0.2 m in front of a part on the wall (a port face) is in the space.</summary>
        [Fact]
        public void CoarseVoxelsKeepThePortFaceInTheSpace()
        {
            var shapes = HollowBox(5, 0.2);
            shapes.Add(FloodShape.Box(new Vec3(0, -4.6, 0), new Vec3(0.6, 0, 0), new Vec3(0, 0.4, 0), new Vec3(0, 0, 0.6))); // port on the floor, face at y=-4.2
            var r = FloodFill.Compute(shapes, Vec3.Zero, new FloodSettings { VoxelSize = 0.63, MaxSize = 20 });
            Assert.True(r.Ok, r.Problem.ToString());
            Assert.True(new FloodVolume(new[] { r.Region }, 0).Contains(new Vec3(0, -4.0, 0), 0));
        }

        [Fact]
        public void LongTunnelEnclosesAt250WithCoarserVoxel()
        {
            var r = FloodFill.Compute(Tunnel(), Vec3.Zero, new FloodSettings { MaxSize = 250, VoxelSize = 0.2 });
            Assert.True(r.Ok, r.Problem.ToString());
            Assert.InRange(r.Region.Volume, 10000, 14500); // walls' voxels next to the space count as space (err big)
            Assert.True(r.VoxelSize > 0.2 && r.VoxelSize < 0.7, r.VoxelSize.ToString());
            Assert.True(r.CubeSize >= 250, r.CubeSize.ToString());
        }

        [Fact]
        public void LongTunnelIsTooLargeAt40()
        {
            var r = FloodFill.Compute(Tunnel(), Vec3.Zero, new FloodSettings { MaxSize = 40, VoxelSize = 0.2 });
            Assert.Equal(FloodProblem.TooLarge, r.Problem);
            Assert.Equal(0.2, r.VoxelSize, 6);
            Assert.True(r.CubeSize >= 40);
        }

        [Fact]
        public void SmallSpaceKeepsTheFineVoxelAndRealLeakStopsAtOnce()
        {
            var ok = FloodFill.Compute(HollowBox(2, 0.1), Vec3.Zero, new FloodSettings { MaxSize = 250, VoxelSize = 0.2 });
            Assert.True(ok.Ok);
            Assert.Equal(0.2, ok.VoxelSize, 6);
            Assert.Equal(1, ok.Passes);
            var leak = FloodFill.Compute(HollowBox(2, 0.1, open: true), Vec3.Zero, new FloodSettings { MaxSize = 250, VoxelSize = 0.2 });
            Assert.Equal(FloodProblem.Leak, leak.Problem);
            Assert.Equal(1, leak.Passes);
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
