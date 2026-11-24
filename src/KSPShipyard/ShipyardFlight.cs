using System.Collections.Generic;
using System.Linq;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>Flight-scene controller. M2: draws the build area of one port and lists its problems.</summary>
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class ShipyardFlight : MonoBehaviour
    {
        /// <summary>Height (m) the ground prism is drawn to; the real top is groundBuildHeight.</summary>
        public const double GroundDisplayHeight = 30;
        private const float RefreshInterval = 0.5f;

        public static readonly Color OrbitalColor = new Color(0.2f, 0.9f, 1f);
        public static readonly Color GroundColor = new Color(1f, 0.55f, 0.1f);

        public static ShipyardFlight Instance { get; private set; }

        public ModuleShipyardPort ShownPort { get; private set; }
        public BuildAreaReport Report { get; private set; }

        private float nextRefresh;
        private string lastLogged;
        private string lastGeometryKey;
        private GameObject root;
        private readonly List<Part> highlighted = new List<Part>();
        private Material faceMat, lineMat;

        private void Awake() { Instance = this; }

        private void OnDestroy()
        {
            Hide();
            if (Instance == this) Instance = null;
        }

        public void Show(ModuleShipyardPort port)
        {
            if (ShownPort != null && ShownPort != port) Hide();
            ShownPort = port;
            lastLogged = null;
            lastGeometryKey = null;
            nextRefresh = 0;
            Refresh();
        }

        public void Hide()
        {
            var old = ShownPort;
            ShownPort = null;
            Report = null;
            ClearVisuals();
            if (old != null)
            {
                old.UpdateEvents();
                Debug.Log($"[{ShipyardVersion.Name}] build area hidden");
            }
        }

        private void Update()
        {
            if (ShownPort == null) return;
            if (ShownPort.vessel == null || ShownPort.part == null || !ShownPort.vessel.loaded) { Hide(); return; }
            if (Time.unscaledTime >= nextRefresh) Refresh();
        }

        public void Refresh()
        {
            nextRefresh = Time.unscaledTime + RefreshInterval;
            Report = BuildAreaCollector.Collect(ShownPort, ShipyardConfig.Settings);
            var summary = Report.Summary();
            if (summary != lastLogged)
            {
                lastLogged = summary;
                Debug.Log($"[{ShipyardVersion.Name}] build area of {ShownPort.part.partInfo.name} on '{ShownPort.vessel.vesselName}': {summary}");
            }
            UpdateVisuals();
        }

        // ---- drawing ----

        private static Shader FindShader(params string[] names)
        {
            foreach (var n in names)
            {
                var s = Shader.Find(n);
                if (s != null) return s;
            }
            return null;
        }

        private void EnsureMaterials()
        {
            if (faceMat != null) return;
            var sh = FindShader("KSP/Particles/Alpha Blended", "Legacy Shaders/Particles/Alpha Blended", "Sprites/Default", "Unlit/Color");
            Debug.Log($"[{ShipyardVersion.Name}] build area shader: {(sh != null ? sh.name : "none")}");
            faceMat = new Material(sh) { renderQueue = 3100 };
            lineMat = new Material(sh) { renderQueue = 3101 };
            foreach (var m in new[] { faceMat, lineMat })
                if (m.HasProperty("_TintColor")) m.SetColor("_TintColor", new Color(0.5f, 0.5f, 0.5f, 0.5f));
        }

        private string GeometryKey()
        {
            var r = Report;
            if (!r.Ok) return "fail" + r.Markers.Count;
            return r.Mode + ":" + string.Join(";", r.Points.Select(p => $"{p.X:F2},{p.Y:F2},{p.Z:F2}"));
        }

        private void UpdateVisuals()
        {
            var port = ShownPort;
            UpdateHighlights();
            var key = GeometryKey();
            if (key != lastGeometryKey)
            {
                lastGeometryKey = key;
                RebuildMeshes();
            }
            if (root != null)
            {
                // Parented to the port part so it follows the vessel between refreshes.
                root.transform.SetPositionAndRotation(Report.FramePosition, Report.FrameRotation);
            }
        }

        private void RebuildMeshes()
        {
            ClearMeshes();
            var r = Report;
            Color c = r.Mode == BuildMode.Ground ? GroundColor : OrbitalColor;
            EnsureMaterials();
            root = new GameObject("KSPShipyard BuildArea");
            root.transform.SetParent(ShownPort.part.transform, false);
            root.transform.SetPositionAndRotation(r.FramePosition, r.FrameRotation);

            // Marker points: small spheres, also where no volume can be built.
            foreach (var p in r.Points)
            {
                var s = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                Destroy(s.GetComponent<Collider>());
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

            if (!r.Ok) return;
            var bm = r.Result.Volume.GetMesh(GroundDisplayHeight);
            var verts = bm.Vertices.Select(BuildAreaCollector.ToVector3).ToArray();
            var tris = bm.Triangles.ToArray();

            // Double-sided translucent faces.
            var allTris = new int[tris.Length * 2];
            for (int i = 0; i < tris.Length; i += 3)
            {
                allTris[i] = tris[i]; allTris[i + 1] = tris[i + 1]; allTris[i + 2] = tris[i + 2];
                allTris[tris.Length + i] = tris[i]; allTris[tris.Length + i + 1] = tris[i + 2]; allTris[tris.Length + i + 2] = tris[i + 1];
            }
            var mesh = new Mesh { name = "KSPShipyard build area" };
            mesh.vertices = verts;
            mesh.triangles = allTris;
            SetVertexColors(mesh, new Color(c.r, c.g, c.b, 0.16f));
            mesh.RecalculateBounds();
            var face = new GameObject("faces");
            face.transform.SetParent(root.transform, false);
            face.AddComponent<MeshFilter>().sharedMesh = mesh;
            var fr = face.AddComponent<MeshRenderer>();
            fr.sharedMaterial = faceMat;
            fr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            fr.receiveShadows = false;

            // Outline: edges between faces that are not coplanar (skips triangulation diagonals).
            float width = r.Mode == BuildMode.Ground ? 0.12f : 0.06f;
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

        private void UpdateHighlights()
        {
            var want = new HashSet<Part>(Report.Markers.Select(m => m.part));
            foreach (var p in highlighted.ToList())
                if (p == null || !want.Contains(p)) { Unhighlight(p); highlighted.Remove(p); }
            Color c = Report.Mode == BuildMode.Ground ? GroundColor : OrbitalColor;
            foreach (var p in want)
            {
                if (highlighted.Contains(p)) continue;
                p.SetHighlightColor(c);
                p.SetHighlightType(Part.HighlightType.AlwaysOn);
                p.SetHighlight(true, false);
                highlighted.Add(p);
            }
        }

        private static void Unhighlight(Part p)
        {
            if (p == null) return;
            p.SetHighlightType(Part.HighlightType.OnMouseOver);
            p.SetHighlight(false, false);
            p.SetHighlightDefault();
        }

        private void ClearMeshes()
        {
            if (root != null)
            {
                foreach (var mf in root.GetComponentsInChildren<MeshFilter>())
                    if (mf.sharedMesh != null && mf.sharedMesh.name == "KSPShipyard build area") Destroy(mf.sharedMesh);
                Destroy(root);
            }
            root = null;
        }

        private void ClearVisuals()
        {
            ClearMeshes();
            foreach (var p in highlighted) Unhighlight(p);
            highlighted.Clear();
            lastGeometryKey = null;
        }

        // ---- problem list ----

        private GUIStyle boxStyle, labelStyle, problemStyle, noteStyle;

        private void OnGUI()
        {
            var r = Report;
            if (ShownPort == null || r == null) return;
            if (boxStyle == null)
            {
                boxStyle = new GUIStyle(GUI.skin.box) { padding = new RectOffset(10, 10, 8, 8) };
                labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 14, wordWrap = true };
                labelStyle.normal.textColor = Color.white;
                problemStyle = new GUIStyle(labelStyle);
                problemStyle.normal.textColor = new Color(1f, 0.45f, 0.35f);
                noteStyle = new GUIStyle(labelStyle);
                noteStyle.normal.textColor = new Color(0.8f, 0.8f, 0.8f);
            }
            GUILayout.BeginArea(new Rect(20, 90, 460, 400));
            GUILayout.BeginVertical(boxStyle);
            string title = r.Mode == BuildMode.Orbital ? "Orbital build area" : r.Mode == BuildMode.Ground ? "Ground build area" : "Build area";
            GUILayout.Label($"<b>{title}</b>  ({ShownPort.part.partInfo.title})", labelStyle);
            if (r.Mode == BuildMode.Ground)
                GUILayout.Label($"Markers: {r.Markers.Count} ({r.CraftMarkers} on craft, {r.PlacedMarkers} placed)", labelStyle);
            else if (r.Mode == BuildMode.Orbital)
                GUILayout.Label($"Markers: {r.Markers.Count} on craft", labelStyle);
            if (r.Ok)
            {
                if (r.Result.Volume is OrbitalHull oh)
                    GUILayout.Label($"Hull: {oh.Hull.FaceCount} faces", labelStyle);
                else if (r.Result.Volume is GroundPrism gp)
                    GUILayout.Label($"Area: {Area(gp.Polygon):F0} m², up to {gp.TopHeight - gp.LowestMarkerHeight:F0} m (drawn to {GroundDisplayHeight:F0} m)", labelStyle);
            }
            foreach (var p in r.Problems) GUILayout.Label("• " + p, problemStyle);
            foreach (var n in r.Notes) GUILayout.Label(n, noteStyle);
            if (r.Ok && r.Problems.Count == 0) GUILayout.Label("No problems.", labelStyle);
            GUILayout.EndVertical();
            GUILayout.EndArea();
        }

        private static double Area(IReadOnlyList<Vec2> poly)
        {
            double a = 0;
            for (int i = 0; i < poly.Count; i++)
            {
                var p = poly[i]; var q = poly[(i + 1) % poly.Count];
                a += p.X * q.Y - q.X * p.Y;
            }
            return System.Math.Abs(a) / 2;
        }
    }
}
