using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace KSPShipyard.Geometry
{
    /// <summary>An 8-bit RGBA colour (Unity-free).</summary>
    public readonly struct Rgba
    {
        public readonly byte R, G, B, A;
        public Rgba(byte r, byte g, byte b, byte a = 255) { R = r; G = g; B = b; A = a; }
    }

    /// <summary>
    /// A small Wavefront OBJ reader (v / vn / f with v, v//vn or v/vt/vn; polygons fan-triangulated; o / g / usemtl tracked).
    /// Output is unwelded per (position, normal) pair, with a vertex colour per corner from the face's group (PLAN §20 pillar
    /// pieces: "plates" dark, "jacks" yellow, everything else grey). A face outside any named group/material is classified by
    /// the bounds of its closed shape (see <see cref="ClassifyByBounds"/>).
    /// </summary>
    public sealed class ObjMesh
    {
        public readonly List<Vec3> Positions = new List<Vec3>();
        public readonly List<Vec3> Normals = new List<Vec3>();
        public readonly List<Rgba> Colors = new List<Rgba>();
        public readonly List<int> Triangles = new List<int>();
        /// <summary>Polygon faces as written in the file (before triangulation).</summary>
        public int FaceCount;
        /// <summary>"v" lines in the file.</summary>
        public int SourceVertexCount;
        public readonly HashSet<string> Groups = new HashSet<string>();

        public static readonly Rgba Grey = new Rgba(128, 134, 142);
        public static readonly Rgba Yellow = new Rgba(212, 160, 23);
        public static readonly Rgba Dark = new Rgba(40, 42, 46);

        public static Rgba GroupColor(string group)
        {
            switch ((group ?? "").ToLowerInvariant())
            {
                case "plates": case "plate": case "feet": case "caps": return Dark;
                case "jacks": case "jack": case "collars": return Yellow;
                default: return Grey;
            }
        }

        public Vec3 Min, Max;

        public static ObjMesh Load(string path) => Parse(File.ReadAllText(path));

        public static ObjMesh Parse(string text)
        {
            var m = new ObjMesh();
            var vs = new List<Vec3>(); var ns = new List<Vec3>();
            var map = new Dictionary<(int, int, string), int>();
            var ungrouped = new List<int>();   // triangle-corner offsets of faces without a group
            string group = null;
            double P(string s) => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                var t = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                switch (t[0])
                {
                    case "v": vs.Add(new Vec3(P(t[1]), P(t[2]), P(t[3]))); break;
                    case "vn": ns.Add(new Vec3(P(t[1]), P(t[2]), P(t[3]))); break;
                    case "g": case "usemtl":
                        group = t.Length > 1 ? t[1] : null;
                        if (group != null) m.Groups.Add(group);
                        break;
                    case "f":
                    {
                        m.FaceCount++;
                        var idx = new int[t.Length - 1];
                        for (int i = 1; i < t.Length; i++)
                        {
                            var p = t[i].Split('/');
                            int vi = int.Parse(p[0], CultureInfo.InvariantCulture); vi = vi < 0 ? vs.Count + vi : vi - 1;
                            int ni = -1;
                            if (p.Length >= 3 && p[2].Length > 0) { ni = int.Parse(p[2], CultureInfo.InvariantCulture); ni = ni < 0 ? ns.Count + ni : ni - 1; }
                            var key = (vi, ni, group);
                            if (!map.TryGetValue(key, out int o))
                            {
                                o = m.Positions.Count; map[key] = o;
                                m.Positions.Add(vs[vi]);
                                m.Normals.Add(ni >= 0 ? ns[ni] : Vec3.Zero);
                                m.Colors.Add(GroupColor(group));
                            }
                            idx[i - 1] = o;
                        }
                        bool computeNormal = false;
                        for (int i = 1; i + 1 < idx.Length; i++)
                        {
                            if (group == null) ungrouped.Add(m.Triangles.Count);
                            m.Triangles.Add(idx[0]); m.Triangles.Add(idx[i]); m.Triangles.Add(idx[i + 1]);
                            foreach (var k in new[] { idx[0], idx[i], idx[i + 1] }) if (m.Normals[k].LengthSquared == 0) computeNormal = true;
                        }
                        if (computeNormal && idx.Length >= 3)
                        {
                            var fn = Vec3.Cross(m.Positions[idx[1]] - m.Positions[idx[0]], m.Positions[idx[2]] - m.Positions[idx[0]]);
                            if (fn.LengthSquared > 0) fn = fn.Normalized;
                            foreach (var k in idx) if (m.Normals[k].LengthSquared == 0) m.Normals[k] = fn;
                        }
                        break;
                    }
                }
            }
            m.SourceVertexCount = vs.Count;
            if (ungrouped.Count > 0) m.ClassifyByBounds(ungrouped);
            m.Min = new Vec3(double.MaxValue, double.MaxValue, double.MaxValue); m.Max = -m.Min;
            foreach (var p in m.Positions) { m.Min = ScaffoldGrid.Min(m.Min, p); m.Max = ScaffoldGrid.Max(m.Max, p); }
            return m;
        }

        /// <summary>Fallback colouring of ungrouped triangles: closed shapes (connected by shared positions) with thin, wide
        /// bounds are plates (dark), short shapes near the cell's corners are collars (yellow), the rest tubes (grey).</summary>
        private void ClassifyByBounds(List<int> triStarts)
        {
            var parent = new Dictionary<Vec3, Vec3>();
            Vec3 Find(Vec3 a) { while (parent.TryGetValue(a, out var p) && !p.Equals(a)) a = p; return a; }
            foreach (var s in triStarts)
            {
                var a = Find(Positions[Triangles[s]]);
                if (!parent.ContainsKey(a)) parent[a] = a;
                for (int j = 1; j < 3; j++)
                {
                    var b = Find(Positions[Triangles[s + j]]);
                    if (!parent.ContainsKey(b)) parent[b] = b;
                    if (!a.Equals(b)) parent[b] = a;
                }
            }
            var lo = new Dictionary<Vec3, Vec3>(); var hi = new Dictionary<Vec3, Vec3>();
            foreach (var s in triStarts)
                for (int j = 0; j < 3; j++)
                {
                    var p = Positions[Triangles[s + j]]; var r = Find(p);
                    lo[r] = lo.TryGetValue(r, out var l) ? ScaffoldGrid.Min(l, p) : p;
                    hi[r] = hi.TryGetValue(r, out var h) ? ScaffoldGrid.Max(h, p) : p;
                }
            foreach (var s in triStarts)
            {
                var r = Find(Positions[Triangles[s]]);
                var size = hi[r] - lo[r]; var c = (hi[r] + lo[r]) * 0.5;
                double wide = Math.Max(size.X, size.Z), thin = size.Y;
                Rgba col = thin < 0.05 && wide > 3 * thin ? Dark
                    : size.Y < 0.15 && Math.Abs(c.X) > 0.3 && Math.Abs(c.Z) > 0.3 && (c.Y < 0.2 || c.Y > 0.8) ? Yellow
                    : Grey;
                for (int j = 0; j < 3; j++) Colors[Triangles[s + j]] = col;
            }
        }
    }
}
