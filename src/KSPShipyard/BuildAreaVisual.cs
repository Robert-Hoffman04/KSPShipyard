using System.Collections.Generic;
using System.Linq;
using KSPShipyard.Geometry;
using UnityEngine;
using Plane = UnityEngine.Plane;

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
        public static readonly Color FloodColor = new Color(0.35f, 1f, 0.35f);
        public static readonly Color LeakColor = new Color(1f, 0.1f, 0.05f);

        private static Material faceMat, lineMat;

        public static Color ColorFor(BuildMode m) => m == BuildMode.Ground ? GroundColor : m == BuildMode.Flood ? FloodColor : OrbitalColor;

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
            double displayHeight = GroundDisplayHeight, float faceAlpha = 0.16f, FloodOutcome flood = null)
        {
            Color c = ColorFor(mode);
            EnsureMaterials();
            var root = new GameObject(name);
            if (mode == BuildMode.Flood) { CreateFlood(root, c, points, volume as FloodVolume, flood); return root; }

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

            // Translucent faces: InsideHider draws the ones facing the camera (one layer, none from inside).
            var mesh = new Mesh { name = MeshName };
            mesh.vertices = verts;
            mesh.triangles = tris;
            SetVertexColors(mesh, new Color(c.r, c.g, c.b, faceAlpha));
            mesh.RecalculateBounds();
            var face = new GameObject("faces");
            face.transform.SetParent(root.transform, false);
            face.AddComponent<MeshFilter>().sharedMesh = mesh;
            var fr = face.AddComponent<MeshRenderer>();
            fr.sharedMaterial = faceMat;
            fr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            fr.receiveShadows = false;
            face.AddComponent<InsideHider>().Init(verts, tris);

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

        /// <summary>Flood area: the outline of the filled space (its voxel surface's turning edges) as one mesh of thin crossed
        /// strips; a leak as a red line from the marker out through the opening, with a red ball at the opening.</summary>
        private static void CreateFlood(GameObject root, Color c, IReadOnlyList<Vec3> points, FloodVolume volume, FloodOutcome flood)
        {
            foreach (var p in points) Ball(root, BuildAreaCollector.ToVector3(p), 0.35f, c);
            var segs = new List<KeyValuePair<Vector3, Vector3>>();
            if (volume != null)
                foreach (var r in volume.Regions)
                    foreach (var e in r.FeatureEdges()) segs.Add(new KeyValuePair<Vector3, Vector3>(BuildAreaCollector.ToVector3(e.Key), BuildAreaCollector.ToVector3(e.Value)));
            if (segs.Count > 0) Strips(root, "outline", segs, 0.05f, new Color(c.r, c.g, c.b, 0.95f));
            if (flood == null) return;
            var leak = new List<KeyValuePair<Vector3, Vector3>>();
            foreach (var path in flood.LeakPaths)
                for (int i = 0; i + 1 < path.Count; i++) leak.Add(new KeyValuePair<Vector3, Vector3>(BuildAreaCollector.ToVector3(path[i]), BuildAreaCollector.ToVector3(path[i + 1])));
            if (leak.Count > 0) Strips(root, "leak path", leak, 0.08f, new Color(LeakColor.r, LeakColor.g, LeakColor.b, 0.95f));
            foreach (var p in flood.LeakPoints) Ball(root, BuildAreaCollector.ToVector3(p), 0.7f, LeakColor).name = "leak";
        }

        private static GameObject Ball(GameObject root, Vector3 at, float size, Color c)
        {
            var s = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Object.Destroy(s.GetComponent<Collider>());
            s.name = "marker";
            s.transform.SetParent(root.transform, false);
            s.transform.localPosition = at;
            s.transform.localScale = Vector3.one * size;
            var mr = s.GetComponent<MeshRenderer>();
            mr.sharedMaterial = lineMat;
            SetVertexColors(s.GetComponent<MeshFilter>().mesh, new Color(c.r, c.g, c.b, 0.9f));
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            return s;
        }

        public static readonly Color UpArrowColor = new Color(1f, 1f, 1f);

        /// <summary>
        /// An arrow in the port frame (origin at the port's node, +Y out along its axis) from the port pointing the design view's
        /// up for the port's Build direction: along the port, up is out along the port's axis; sideways, it is the port frame's +Z
        /// (the arrow starts just out from the port and runs across its axis).
        /// </summary>
        public static GameObject CreateUpArrow(bool sideways)
        {
            EnsureMaterials();
            var root = new GameObject("KSPShipyard design up arrow");
            const float len = 2.5f, head = 0.6f;
            Vector3 tail, side;
            Vector3 dir = sideways ? Vector3.forward : Vector3.up;
            if (sideways) { tail = new Vector3(0, 0.6f, 0); side = Vector3.up; }
            else { tail = new Vector3(0, 0.3f, 0); side = Vector3.forward; }
            var tip = tail + dir * len;
            var other = Vector3.Cross(dir, side).normalized;
            var segs = new List<KeyValuePair<Vector3, Vector3>> { new KeyValuePair<Vector3, Vector3>(tail, tip) };
            foreach (var w in new[] { side, -side, other, -other })
                segs.Add(new KeyValuePair<Vector3, Vector3>(tip, tip - dir * head + w * head * 0.6f));
            Strips(root, "up arrow", segs, 0.12f, new Color(UpArrowColor.r, UpArrowColor.g, UpArrowColor.b, 0.95f));
            return root;
        }

        /// <summary>Line segments as one mesh: two crossed thin quads per segment (visible from any side).</summary>
        private static void Strips(GameObject root, string name, List<KeyValuePair<Vector3, Vector3>> segs, float width, Color c)
        {
            var v = new List<Vector3>(segs.Count * 8);
            var t = new List<int>(segs.Count * 12);
            foreach (var s in segs)
            {
                var d = s.Value - s.Key;
                if (d.sqrMagnitude < 1e-8f) continue;
                var p1 = Vector3.Cross(d, Mathf.Abs(d.normalized.y) < 0.9f ? Vector3.up : Vector3.right).normalized * (width / 2);
                var p2 = Vector3.Cross(d, p1).normalized * (width / 2);
                foreach (var p in new[] { p1, p2 })
                {
                    int b = v.Count;
                    v.Add(s.Key - p); v.Add(s.Key + p); v.Add(s.Value + p); v.Add(s.Value - p);
                    t.Add(b); t.Add(b + 1); t.Add(b + 2); t.Add(b); t.Add(b + 2); t.Add(b + 3);
                }
            }
            var mesh = new Mesh { name = MeshName };
            if (v.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(v);
            mesh.SetTriangles(t, 0);
            SetVertexColors(mesh, c);
            mesh.RecalculateBounds();
            var go = new GameObject(name);
            go.transform.SetParent(root.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = lineMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
        }

        public static void Destroy(GameObject root)
        {
            if (root == null) return;
            foreach (var mf in root.GetComponentsInChildren<MeshFilter>())
                if (mf.sharedMesh != null && mf.sharedMesh.name == MeshName) Object.Destroy(mf.sharedMesh);
            Object.Destroy(root);
        }

        /// <summary>
        /// The translucent fill is one layer: only the faces turned towards the camera from outside are drawn (the volume is
        /// convex, so that is its near side). From inside the volume (where the design camera often is) no face is, so the fill
        /// never lies over the view and tints the world; the edges and markers always show.
        /// </summary>
        public sealed class InsideHider : MonoBehaviour
        {
            private Vector3[] v;
            private int[] outward;   // triangles wound with outward normals
            private Vector3[] normals;
            private Mesh mesh;
            private Renderer r;
            private readonly List<int> shown = new List<int>();

            /// <summary>True when the camera was inside the volume (no face drawn) at the last update.</summary>
            public bool CameraInside { get; private set; }

            public void Init(Vector3[] verts, int[] t)
            {
                v = verts;
                r = GetComponent<Renderer>();
                mesh = GetComponent<MeshFilter>().sharedMesh;
                var c = Vector3.zero;
                foreach (var p in v) c += p;
                if (v.Length > 0) c /= v.Length;
                var o = new List<int>(); var n = new List<Vector3>();
                for (int i = 0; i < t.Length; i += 3)
                {
                    int a = t[i], b = t[i + 1], d = t[i + 2];
                    var nn = Vector3.Cross(v[b] - v[a], v[d] - v[a]);
                    if (nn.sqrMagnitude < 1e-12f) continue;
                    if (Vector3.Dot(nn, c - v[a]) > 0) { var x = b; b = d; d = x; nn = -nn; }
                    o.Add(a); o.Add(b); o.Add(d); n.Add(nn.normalized);
                }
                outward = o.ToArray();
                normals = n.ToArray();
            }

            private void LateUpdate()
            {
                var cam = FlightCamera.fetch != null && FlightCamera.fetch.mainCamera != null ? FlightCamera.fetch.mainCamera : Camera.main;
                if (cam == null || mesh == null || outward == null) return;
                var p = transform.InverseTransformPoint(cam.transform.position);
                // A near-plane margin: a face the camera is about to clip through doesn't count as facing it.
                float margin = cam.nearClipPlane * 2f / Mathf.Max(1e-4f, transform.lossyScale.x);
                shown.Clear();
                for (int f = 0; f < normals.Length; f++)
                    if (Vector3.Dot(normals[f], p - v[outward[f * 3]]) > margin)
                    {
                        shown.Add(outward[f * 3]); shown.Add(outward[f * 3 + 1]); shown.Add(outward[f * 3 + 2]);
                    }
                CameraInside = shown.Count == 0;
                r.enabled = !CameraInside;
                // The facing set is compared in full: a hash of the face indices (hash * 31 + f) collided once a volume had
                // 31 or more triangles, and the mesh then kept a stale set (faces facing the camera left unfilled).
                if (shown.Count > 0 && !SameAs(last, shown))
                {
                    mesh.SetTriangles(shown, 0);
                    last.Clear(); last.AddRange(shown);
                }
            }

            private readonly List<int> last = new List<int>();

            /// <summary>The triangles the fill mesh draws now (for checks).</summary>
            public IList<int> Drawn => last;
            /// <summary>Triangles (outward wound) facing a camera at <paramref name="localCam"/>, by the same rule (for checks).</summary>
            public List<int> FacingFrom(Vector3 localCam, float margin)
            {
                var l = new List<int>();
                for (int f = 0; f < normals.Length; f++)
                    if (Vector3.Dot(normals[f], localCam - v[outward[f * 3]]) > margin) { l.Add(outward[f * 3]); l.Add(outward[f * 3 + 1]); l.Add(outward[f * 3 + 2]); }
                return l;
            }
            public int FaceCount => normals != null ? normals.Length : 0;

            private static bool SameAs(List<int> a, List<int> b)
            {
                if (a.Count != b.Count) return false;
                for (int i = 0; i < a.Count; i++) if (a[i] != b[i]) return false;
                return true;
            }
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
