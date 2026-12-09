using System;
using System.Collections.Generic;
using System.Linq;

namespace KSPShipyard.Geometry
{
    public enum PillarPiece { Bottom, Middle, Top, TopBottom }

    /// <summary>One pillar piece placed in a kept cell.</summary>
    public struct PillarPlacement
    {
        public int X, Y, Z;
        public PillarPiece Piece;
        /// <summary>The cell's bottom centre (grid frame).</summary>
        public Vec3 Base;
        /// <summary>Index of this cell in its vertical run (0 = lowest) and the run's length.</summary>
        public int R, N;
    }

    /// <summary>
    /// PLAN §20 completion: each pillar (vertical run of n cells) comes down in steps, all pillars together. At step k the top
    /// piece sits at run cell n-1-k (each middle it lands on disappears); when it reaches cell 0 that cell becomes a top_bottom
    /// (step n-1), and at step n the run is gone (the top_bottom evaporates).
    /// </summary>
    public static class ScaffoldTeardown
    {
        /// <summary>Steps until the whole scaffold is gone (the longest run).</summary>
        public static int Steps(IEnumerable<PillarPlacement> ps) => ps.Select(p => p.N).DefaultIfEmpty(0).Max();

        /// <summary>The step at which a non-top piece at run index r (r &lt; n-1) is replaced by the arriving top.</summary>
        public static int RemoveStep(int n, int r) => n - 1 - r;

        /// <summary>The run's top cell index at step k, or -1 when the run is gone.</summary>
        public static int TopIndex(int n, int k) => k >= n ? -1 : n - 1 - k;

        /// <summary>The pieces of a run of n cells at step k, by run index (null = empty cell).</summary>
        public static PillarPiece?[] Run(int n, int k)
        {
            var res = new PillarPiece?[n];
            int top = TopIndex(n, k);
            if (top < 0) return res;
            for (int r = 0; r < top; r++) res[r] = r == 0 ? PillarPiece.Bottom : PillarPiece.Middle;
            res[top] = top == 0 ? PillarPiece.TopBottom : PillarPiece.Top;
            return res;
        }
    }

    /// <summary>A combined pillar mesh: unwelded vertices with normals and colours; 32-bit indices may be needed.</summary>
    public sealed class PillarMesh
    {
        public readonly List<Vec3> Vertices = new List<Vec3>();
        public readonly List<Vec3> Normals = new List<Vec3>();
        public readonly List<Rgba> Colors = new List<Rgba>();
        public readonly List<int> Triangles = new List<int>();
    }

    /// <summary>
    /// PLAN §20 look: each (x, z) column of kept cells is split into vertical runs of consecutive cells along the grid's Y
    /// (the site frame's up). A one-cell run gets top_bottom; longer runs get bottom at the lowest cell, top at the highest and
    /// middle between. Each piece (a 1x1x1 cell, Y-up, centred on X/Z, Y 0..1) is scaled by the per-axis cell size and placed
    /// at the cell's bottom centre.
    /// </summary>
    public static class ScaffoldPillars
    {
        public static List<PillarPlacement> Place(ScaffoldGrid g)
        {
            var res = new List<PillarPlacement>();
            foreach (var col in g.Cells.Keys.GroupBy(k => (k.Item1, k.Item3)))
            {
                var ys = col.Select(k => k.Item2).OrderBy(y => y).ToList();
                int i = 0;
                while (i < ys.Count)
                {
                    int j = i;
                    while (j + 1 < ys.Count && ys[j + 1] == ys[j] + 1) j++;
                    for (int k = i; k <= j; k++)
                    {
                        var piece = i == j ? PillarPiece.TopBottom : k == i ? PillarPiece.Bottom : k == j ? PillarPiece.Top : PillarPiece.Middle;
                        var c = g.Corner(col.Key.Item1, ys[k], col.Key.Item2);
                        res.Add(new PillarPlacement
                        {
                            X = col.Key.Item1, Y = ys[k], Z = col.Key.Item2, Piece = piece,
                            Base = new Vec3(c.X + g.Cell.X * 0.5, c.Y, c.Z + g.Cell.Z * 0.5),
                            R = k - i, N = j - i + 1,
                        });
                    }
                    i = j + 1;
                }
            }
            return res;
        }

        /// <summary>Combines the placements (those passing <paramref name="keep"/>) into one mesh. <paramref name="pieces"/> is
        /// indexed by <see cref="PillarPiece"/>.</summary>
        public static PillarMesh Combine(IList<PillarPlacement> placements, Vec3 cell, IReadOnlyList<ObjMesh> pieces, Func<PillarPlacement, bool> keep = null)
        {
            var m = new PillarMesh();
            var inv = new Vec3(1 / cell.X, 1 / cell.Y, 1 / cell.Z);   // normals transform by the inverse scale
            foreach (var p in placements)
            {
                if (keep != null && !keep(p)) continue;
                var o = pieces[(int)p.Piece];
                int b = m.Vertices.Count;
                for (int i = 0; i < o.Positions.Count; i++)
                {
                    var v = o.Positions[i];
                    m.Vertices.Add(new Vec3(p.Base.X + v.X * cell.X, p.Base.Y + v.Y * cell.Y, p.Base.Z + v.Z * cell.Z));
                    var n = o.Normals[i]; n = new Vec3(n.X * inv.X, n.Y * inv.Y, n.Z * inv.Z);
                    m.Normals.Add(n.LengthSquared > 0 ? n.Normalized : n);
                    m.Colors.Add(o.Colors[i]);
                }
                foreach (var t in o.Triangles) m.Triangles.Add(b + t);
            }
            return m;
        }

        public static readonly string[] PieceFiles = { "scaffold_bottom.obj", "scaffold_middle.obj", "scaffold_top.obj", "scaffold_top_bottom.obj" };
    }
}
