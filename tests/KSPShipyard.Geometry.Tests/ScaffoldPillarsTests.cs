using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KSPShipyard.Geometry;
using Xunit;

public class ScaffoldPillarsTests
{
    static string Dir()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "GameData/KSPShipyard"))) d = d.Parent;
        return Path.Combine(d.FullName, "GameData/KSPShipyard/Scaffold");
    }

    static List<ObjMesh> Pieces() => ScaffoldPillars.PieceFiles.Select(f => ObjMesh.Load(Path.Combine(Dir(), f))).ToList();

    static ScaffoldGrid Grid(Vec3 cell, params (int, int, int)[] cells)
    {
        var g = new ScaffoldGrid { Origin = new Vec3(-1.3, 0.2, 4.1), Cell = cell, Nx = 10, Ny = 10, Nz = 10 };
        foreach (var c in cells) g.Cells[c] = new List<(Vec3, Vec3)>();
        return g;
    }

    [Theory]
    [InlineData("scaffold_bottom.obj", 432, 752)]
    [InlineData("scaffold_middle.obj", 256, 448)]
    [InlineData("scaffold_top.obj", 504, 880)]
    [InlineData("scaffold_top_bottom.obj", 680, 1184)]
    public void ParsesRealPieces(string file, int verts, int faces)
    {
        var m = ObjMesh.Load(Path.Combine(Dir(), file));
        Assert.Equal(verts, m.SourceVertexCount);
        Assert.Equal(faces, m.FaceCount);
        Assert.Equal(faces * 3, m.Triangles.Count);   // all triangles
        Assert.All(m.Normals, n => Assert.InRange(n.Length, 0.99, 1.01));
        Assert.InRange(m.Min.X, -0.5, 0); Assert.InRange(m.Max.X, 0, 0.5);
        Assert.InRange(m.Max.Y, 0.99, 1.0);
        Assert.Contains(ObjMesh.Grey, m.Colors);
        bool ends = file != "scaffold_middle.obj";
        Assert.Equal(ends, m.Colors.Contains(ObjMesh.Dark));
        Assert.Equal(ends, m.Colors.Contains(ObjMesh.Yellow));
    }

    [Fact]
    public void ParserTriangulatesQuadsAndFallsBackToBounds()
    {
        // ungrouped: a thin wide plate (dark) and a tall tube-like box (grey)
        var m = ObjMesh.Parse("v -0.4 0 -0.4\nv 0.4 0 -0.4\nv 0.4 0.02 0.4\nv -0.4 0.02 0.4\nvn 0 1 0\nf 1//1 2//1 3//1 4//1\n" +
                              "v 0 0 0\nv 0.05 0 0\nv 0.05 1 0\nf 5/1/1 6/1/1 7/1/1\n");
        Assert.Equal(2, m.FaceCount);
        Assert.Equal(9, m.Triangles.Count);
        Assert.Equal(ObjMesh.Dark, m.Colors[m.Triangles[0]]);
        Assert.Equal(ObjMesh.Grey, m.Colors[m.Triangles[6]]);
    }

    static PillarPiece[] Column(List<PillarPlacement> ps, int x, int z) =>
        ps.Where(p => p.X == x && p.Z == z).OrderBy(p => p.Y).Select(p => p.Piece).ToArray();

    [Fact]
    public void ThreeTall_BottomMiddleTop()
    {
        var ps = ScaffoldPillars.Place(Grid(new Vec3(1, 1, 1), (2, 0, 3), (2, 1, 3), (2, 2, 3)));
        Assert.Equal(new[] { PillarPiece.Bottom, PillarPiece.Middle, PillarPiece.Top }, Column(ps, 2, 3));
    }

    [Fact]
    public void SingleCell_TopBottom()
    {
        var ps = ScaffoldPillars.Place(Grid(new Vec3(1, 1, 1), (0, 5, 0)));
        Assert.Equal(new[] { PillarPiece.TopBottom }, Column(ps, 0, 0));
    }

    [Fact]
    public void TwoRunsInOneColumn_EachGetEnds()
    {
        var ps = ScaffoldPillars.Place(Grid(new Vec3(1, 1, 1), (1, 0, 1), (1, 1, 1), (1, 3, 1), (1, 5, 1), (1, 6, 1), (1, 7, 1), (1, 8, 1)));
        Assert.Equal(new[] { PillarPiece.Bottom, PillarPiece.Top, PillarPiece.TopBottom, PillarPiece.Bottom, PillarPiece.Middle, PillarPiece.Middle, PillarPiece.Top },
            Column(ps, 1, 1));
    }

    [Fact]
    public void MeshStaysInsideKeptCells()
    {
        var cell = new Vec3(0.8, 1.3, 0.6);
        var g = Grid(cell, (0, 0, 0), (0, 1, 0), (0, 2, 0), (1, 0, 0), (3, 4, 2), (3, 6, 2), (3, 7, 2));
        var ps = ScaffoldPillars.Place(g);
        var pieces = Pieces();
        var m = ScaffoldPillars.Combine(ps, cell, pieces);
        Assert.Equal(ps.Sum(p => pieces[(int)p.Piece].Positions.Count), m.Vertices.Count);
        Assert.True(m.Triangles.Max() < m.Vertices.Count);
        // every vertex lies in its own run's cells (pieces dipping below a cell only do so into the run cell beneath)
        int vi = 0;
        foreach (var p in ps)
        {
            int n = pieces[(int)p.Piece].Positions.Count;
            var lo = g.Corner(p.X, p.Y, p.Z); var hi = lo + cell;
            if (p.Piece == PillarPiece.Middle || p.Piece == PillarPiece.Top) { Assert.True(g.Cells.ContainsKey((p.X, p.Y - 1, p.Z))); lo = lo - new Vec3(0, cell.Y, 0); }
            for (int i = vi; i < vi + n; i++)
            {
                var v = m.Vertices[i];
                Assert.True(v.X >= lo.X - 1e-9 && v.X <= hi.X + 1e-9 && v.Y >= lo.Y - 1e-9 && v.Y <= hi.Y + 1e-9 && v.Z >= lo.Z - 1e-9 && v.Z <= hi.Z + 1e-9, $"{v} outside {lo}..{hi}");
            }
            vi += n;
        }
        Assert.All(m.Normals, n => Assert.InRange(n.Length, 0.99, 1.01));
    }
}

public class ScaffoldTeardownTests
{
    static string S(PillarPiece?[] r) => string.Join(",", r.Select(p => p?.ToString() ?? "-"));

    [Fact]
    public void RunOfFourStepsDown()
    {
        Assert.Equal("Bottom,Middle,Middle,Top", S(ScaffoldTeardown.Run(4, 0)));
        Assert.Equal("Bottom,Middle,Top,-", S(ScaffoldTeardown.Run(4, 1)));
        Assert.Equal(2, ScaffoldTeardown.TopIndex(4, 1));
        Assert.Equal("Bottom,Top,-,-", S(ScaffoldTeardown.Run(4, 2)));
        Assert.Equal("TopBottom,-,-,-", S(ScaffoldTeardown.Run(4, 3)));
        Assert.Equal("-,-,-,-", S(ScaffoldTeardown.Run(4, 4)));
        Assert.Equal(new[] { 4, 3, 2, 1, 0 }, Enumerable.Range(0, 5).Select(k => ScaffoldTeardown.Run(4, k).Count(p => p != null)));
    }

    [Fact]
    public void RunOfOneEvaporates()
    {
        Assert.Equal("TopBottom", S(ScaffoldTeardown.Run(1, 0)));
        Assert.Equal("-", S(ScaffoldTeardown.Run(1, 1)));
    }

    [Fact]
    public void StaticPiecesLeaveWhenTopArrives()
    {
        for (int n = 2; n < 7; n++)
            for (int r = 0; r < n - 1; r++)
                for (int k = 0; k <= n; k++)
                {
                    var p = ScaffoldTeardown.Run(n, k)[r];
                    bool standing = p == PillarPiece.Bottom || p == PillarPiece.Middle;
                    Assert.Equal(k < ScaffoldTeardown.RemoveStep(n, r), standing);
                }
    }

    [Fact]
    public void PlaceRecordsRuns()
    {
        var g = new ScaffoldGrid { Origin = new Vec3(0, 0, 0), Cell = new Vec3(1, 1, 1), Nx = 3, Ny = 9, Nz = 3 };
        foreach (var y in new[] { 0, 1, 2, 3, 6 }) g.Cells[(1, y, 1)] = new List<(Vec3, Vec3)>();
        var ps = ScaffoldPillars.Place(g).OrderBy(p => p.Y).ToList();
        Assert.Equal(new[] { 0, 1, 2, 3, 0 }, ps.Select(p => p.R));
        Assert.Equal(new[] { 4, 4, 4, 4, 1 }, ps.Select(p => p.N));
        Assert.Equal(4, ScaffoldTeardown.Steps(ps));
    }
}
