using System;
using System.Collections.Generic;
using System.Linq;
using KSPShipyard.Geometry;
using Xunit;

public class ScaffoldGridTests
{
    private const double TubeRadius = 0.06;

    private static ObbBox Aligned(double cx, double cy, double cz, double hx, double hy, double hz) =>
        new ObbBox(new Vec3(cx, cy, cz), Vec3.UnitX, Vec3.UnitY, Vec3.UnitZ, new Vec3(hx, hy, hz));

    private static ScaffoldGrid Check(List<ObbBox> boxes, int maxCells)
    {
        var g = ScaffoldGrid.Build(boxes);
        var segs = g.Lattice();
        Assert.NotEmpty(g.Cells);
        Assert.NotEmpty(segs);
        Assert.True(g.Cells.Count <= maxCells, $"{g.Cells.Count} cells");
        Assert.True(g.Nx <= ScaffoldGrid.MaxCellsPerAxis && g.Ny <= ScaffoldGrid.MaxCellsPerAxis && g.Nz <= ScaffoldGrid.MaxCellsPerAxis);
        foreach (var s in segs)
            foreach (var p in new[] { s.A, s.B })
                Assert.True(boxes.Any(b =>
                {
                    var e = b.AabbExtent;
                    return Math.Abs(p.X - b.C.X) <= e.X + TubeRadius && Math.Abs(p.Y - b.C.Y) <= e.Y + TubeRadius && Math.Abs(p.Z - b.C.Z) <= e.Z + TubeRadius;
                }), $"vertex {p} outside the colliders");
        return g;
    }

    [Fact]
    public void CylinderStack_StaysInside()
    {
        // tanks of shrinking radius stacked along Y, offset off the global grid
        var boxes = new List<ObbBox>
        {
            Aligned(0.13, 1.6, -0.21, 1.25, 1.6, 1.25),
            Aligned(0.13, 4.7, -0.21, 0.94, 1.5, 0.94),
            Aligned(0.13, 7.0, -0.21, 0.625, 0.8, 0.625),
        };
        var g = Check(boxes, 2000);
        Assert.InRange(g.Cells.Count, 20, 2000);
    }

    [Fact]
    public void RotatedBox45_StaysInside()
    {
        double r = Math.Sqrt(0.5);
        var x = new Vec3(r, 0, r); var z = new Vec3(-r, 0, r);
        var boxes = new List<ObbBox> { new ObbBox(new Vec3(0.4, 2, 0.3), x, Vec3.UnitY, z, new Vec3(2, 2, 0.5)) };
        var g = Check(boxes, 2000);
        // the full SAT drops the corner cells of the bounds that the rotated box doesn't reach
        Assert.True(g.Cells.Count < g.Nx * g.Ny * g.Nz, "corner cells should be empty");
    }

    [Fact]
    public void KerbalXLayout_StaysInside()
    {
        var boxes = new List<ObbBox> { Aligned(0, 8, 0, 1.25, 8, 1.25), Aligned(0, 17.5, 0, 0.625, 1.5, 0.625) };
        foreach (var (dx, dz) in new[] { (2.6, 0.0), (-2.6, 0.0), (0.0, 2.6), (0.0, -2.6) })
            boxes.Add(Aligned(dx, 5, dz, 0.625, 5, 0.625));
        var g = Check(boxes, 8000);
        // the gaps between core and boosters' corners must not be filled: fewer cells than the full bounds
        Assert.True(g.Cells.Count < g.Nx * g.Ny * g.Nz);
    }

    [Fact]
    public void HugeCraft_CellCountBounded()
    {
        var boxes = new List<ObbBox> { Aligned(0, 50, 0, 3, 50, 3), Aligned(0, 50, 0, 40, 0.5, 40) };
        var g = Check(boxes, 40 * 40 * 40);
        Assert.True(g.Cell.Y >= 100.0 / 40 - 1e-9);
    }
}

public class ScaffoldFillTests
{
    private static ObbBox Aligned(double cx, double cy, double cz, double hx, double hy, double hz) =>
        new ObbBox(new Vec3(cx, cy, cz), Vec3.UnitX, Vec3.UnitY, Vec3.UnitZ, new Vec3(hx, hy, hz));

    private static List<ObbBox> TankWithFin() => new List<ObbBox>
    {
        Aligned(0, 2, 0, 1.25, 2, 1.25),            // tank
        Aligned(4.5, 2, 0.3, 3, 1.5, 0.025),         // 0.05 m radiator fin, 6 m wide, off to the side
    };

    private static bool AnyCellIn(ScaffoldGrid g, double xMin) =>
        g.Cells.Keys.Any(k => g.Corner(k.Item1, k.Item2, k.Item3).X >= xMin - 1e-6);

    [Theory]
    [InlineData(0.10)]
    [InlineData(0.25)]
    public void ThinFin_Dropped(double minFill)
    {
        var g = ScaffoldGrid.Build(TankWithFin(), minFill);
        Assert.False(AnyCellIn(g, 1.25 + 0.01), "fin cells should be dropped");
        Assert.True(g.Histogram[0] > 0);
        // tank kept
        Assert.Contains(g.Cells.Keys, k => g.Corner(k.Item1, k.Item2, k.Item3).X < 0);
    }

    [Fact]
    public void SolidTank_Kept()
    {
        var boxes = new List<ObbBox> { Aligned(0.1, 2, -0.2, 1.25, 2, 1.25) };
        var g0 = ScaffoldGrid.Build(boxes, 0);
        var g = ScaffoldGrid.Build(boxes, 0.25);
        Assert.Equal(g0.Cells.Count, g.Cells.Count);
        Assert.All(g.Fill.Values, f => Assert.Equal(1.0, f, 6));
    }

    [Fact]
    public void ThresholdZero_SameAsBefore()
    {
        var boxes = TankWithFin();
        var g = ScaffoldGrid.Build(boxes, 0);
        var gd = ScaffoldGrid.Build(boxes);
        Assert.Equal(gd.Cells.Count, g.Cells.Count);
        Assert.Equal(g.Fill.Count, g.Cells.Count);
        Assert.True(AnyCellIn(g, 1.26), "fin cells kept at 0");
    }

    [Fact]
    public void FinCrossingCell_ExactFill()
    {
        // bounds 3.75 x 3 x 1.5 m -> 5 x 4 x 2 cells of exactly 0.75 m; the fin crosses cell (2, 0, 1) fully at z = 0.3
        var boxes = new List<ObbBox> { Aligned(0, 0, 0, 0.75, 1.5, 0.75), Aligned(1.875, -0.75, 0.3, 1.125, 0.75, 0.025) };
        var g = ScaffoldGrid.Build(boxes, 0);
        Assert.Equal(0.75, g.Cell.X, 9); Assert.Equal(0.75, g.Cell.Y, 9); Assert.Equal(0.75, g.Cell.Z, 9);
        Assert.InRange(g.Fill[(2, 0, 1)], 0.05 / 0.75 - 0.001, 0.05 / 0.75 + 0.001);
        Assert.InRange(g.ThinMaxFill, 0.05 / 0.75 - 0.001, 0.05 / 0.75 + 0.001);
        Assert.False(ScaffoldGrid.Build(boxes, 0.10).Cells.ContainsKey((2, 0, 1)));
    }

    [Fact]
    public void OverlappingBoxes_CountedOnce()
    {
        // two identical boxes filling the same cells: fill 1, not 2 -> 1 after clamp; half-overlap gives exact union
        var boxes = new List<ObbBox> { Aligned(0.375, 0.375, 0.375, 0.375, 0.375, 0.375), Aligned(0.375, 0.5625, 0.375, 0.375, 0.1875, 0.375) };
        var g = ScaffoldGrid.Build(boxes, 0);
        Assert.All(g.Fill.Values, f => Assert.Equal(1.0, f, 6));
    }

    [Fact]
    public void RotatedBox_ExactVolume()
    {
        double r = Math.Sqrt(0.5);
        var b = new ObbBox(new Vec3(0.4, 2, 0.3), new Vec3(r, 0, r), Vec3.UnitY, new Vec3(-r, 0, r), new Vec3(2, 2, 0.5));
        var g = ScaffoldGrid.Build(new List<ObbBox> { b }, 0);
        double sum = g.Fill.Values.Sum() * g.Cell.X * g.Cell.Y * g.Cell.Z;
        Assert.Equal(4 * 4 * 1.0, sum, 6);
    }
}
