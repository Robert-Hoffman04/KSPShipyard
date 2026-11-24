using System.Collections.Generic;
using System.Linq;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>Draws a build area (marker spheres, translucent faces, feature-edge outline) in port-frame coordinates.</summary>
    public static class BuildAreaVisual
    {
        /// <summary>Height (m) the ground prism is drawn to; the real top is groundBuildHeight.</summary>
        public const double GroundDisplayHeight = 30;
        /// <summary>Display height in the design view, where the camera works close to the port.</summary>
        public const double EditorGroundDisplayHeight = 12;
        public const string MeshName = "KSPShipyard build area";

        public static readonly Color OrbitalColor = new Color(0.2f, 0.9f, 1f);
        public static readonly Color GroundColor = new Color(1f, 0.55f, 0.1f);

        private static Material faceMat, lineMat;

        public static Color ColorFor(BuildMode m) => m == BuildMode.Ground ? GroundColor : OrbitalColor;

        private static Shader FindShader(params string[] names)
        {
            foreach (var n in names)
            {
                var s = Shader.Find(n);
                if (s != null) return s;
            }
            return null;
        }

        private static void EnsureMaterials()
        {
            if (faceMat != null && lineMat != null) return;
            var sh = FindShader("KSP/Particles/Alpha Blended", "Legacy Shaders/Particles/Alpha Blended", "Sprites/Default", "Unlit/Color");
            Debug.Log($"[{ShipyardVersion.Name}] build area shader: {(sh != null ? sh.name : "none")}");
            faceMat = new Material(sh) { renderQueue = 3100 };
            lineMat = new Material(sh) { renderQueue = 3101 };
            foreach (var m in new[] { faceMat, lineMat })
                if (m.HasProperty("_TintColor")) m.SetColor("_TintColor", new Color(0.5f, 0.5f, 0.5f, 0.5f));
        }

        /// <summary>
        /// A new GameObject whose local space is the port frame. <paramref name="volume"/> may be null (markers only).
        /// The caller positions it and destroys it with <see cref="Destroy"/>.
        /// </summary>
        public static GameObject Create(string name, BuildMode mode, IReadOnlyList<Vec3> points, BuildVolume volume,
            double displayHeight = GroundDisplayHeight, float faceAlpha = 0.16f)
        {
            Color c = ColorFor(mode);
            EnsureMaterials();
            var root = new GameObject(name);

            foreach (var p in points)
            {
                var s = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                Object.Destroy(s.GetComponent<Collider>());
                s.name = "marker";
                s.transform.SetParent(root.transform, false);
                s.transform.localPosition = BuildAreaCollector.ToVector3(p);
                s.transform.localScale = Vector3.one * 0.35f;
                var mr = s.GetComponent<MeshRenderer>();
                mr.sharedMaterial = lineMat;
                SetVertexColors(s.GetComponent<MeshFilter>().mesh, new Color(c.r, c.g, c.b, 0.9f));
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }

            if (volume == null) return root;
            var bm = volume.GetMesh(displayHeight);
            var verts = bm.Vertices.Select(BuildAreaCollector.ToVector3).ToArray();
            var tris = bm.Triangles.ToArray();

            // Double-sided translucent faces.
            var allTris = new int[tris.Length * 2];
            for (int i = 0; i < tris.Length; i += 3)
            {
                allTris[i] = tris[i]; allTris[i + 1] = tris[i + 1]; allTris[i + 2] = tris[i + 2];
                allTris[tris.Length + i] = tris[i]; allTris[tris.Length + i + 1] = tris[i + 2]; allTris[tris.Length + i + 2] = tris[i + 1];
            }
            var mesh = new Mesh { name = MeshName };
            mesh.vertices = verts;
            mesh.triangles = allTris;
            SetVertexColors(mesh, new Color(c.r, c.g, c.b, faceAlpha));
            mesh.RecalculateBounds();
            var face = new GameObject("faces");
            face.transform.SetParent(root.transform, false);
            face.AddComponent<MeshFilter>().sharedMesh = mesh;
            var fr = face.AddComponent<MeshRenderer>();
            fr.sharedMaterial = faceMat;
            fr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            fr.receiveShadows = false;

            // Outline: edges between faces that are not coplanar (skips triangulation diagonals).
            float width = mode == BuildMode.Ground ? 0.12f : 0.06f;
            foreach (var e in FeatureEdges(verts, tris))
            {
                var go = new GameObject("edge");
                go.transform.SetParent(root.transform, false);
                var lr = go.AddComponent<LineRenderer>();
                lr.useWorldSpace = false;
                lr.positionCount = 2;
                lr.SetPosition(0, verts[e.Key]);
                lr.SetPosition(1, verts[e.Value]);
                lr.startWidth = lr.endWidth = width;
                lr.sharedMaterial = lineMat;
                lr.startColor = lr.endColor = new Color(c.r, c.g, c.b, 0.95f);
                lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                lr.receiveShadows = false;
            }
            return root;
        }

        public static void Destroy(GameObject root)
        {
            if (root == null) return;
            foreach (var mf in root.GetComponentsInChildren<MeshFilter>())
                if (mf.sharedMesh != null && mf.sharedMesh.name == MeshName) Object.Destroy(mf.sharedMesh);
            Object.Destroy(root);
        }

        private static void SetVertexColors(Mesh m, Color c)
        {
            var cols = new Color[m.vertexCount];
            for (int i = 0; i < cols.Length; i++) cols[i] = c;
            m.colors = cols;
        }

        internal static List<KeyValuePair<int, int>> FeatureEdges(Vector3[] v, int[] t)
        {
            var normals = new Dictionary<long, List<Vector3>>();
            for (int i = 0; i < t.Length; i += 3)
            {
                var n = Vector3.Cross(v[t[i + 1]] - v[t[i]], v[t[i + 2]] - v[t[i]]).normalized;
                for (int k = 0; k < 3; k++)
                {
                    int a = t[i + k], b = t[i + (k + 1) % 3];
                    long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                    if (!normals.TryGetValue(key, out var list)) normals[key] = list = new List<Vector3>();
                    list.Add(n);
                }
            }
            var edges = new List<KeyValuePair<int, int>>();
            foreach (var kv in normals)
            {
                var l = kv.Value;
                bool feature = l.Count != 2 || Mathf.Abs(Vector3.Dot(l[0], l[1])) < 0.999f;
                if (feature) edges.Add(new KeyValuePair<int, int>((int)(kv.Key >> 32), (int)(kv.Key & 0xffffffff)));
            }
            return edges;
        }
    }
}
