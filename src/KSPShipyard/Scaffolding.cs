using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using KSPShipyard.Geometry;

namespace KSPShipyard
{
    /// <summary>
    /// PLAN §20: construction scaffolding. While a build job waits for its construction time, a visual-only voxel shell of the
    /// design stands where the craft will appear (in the port frame, the craft's final pose): the design's part colliders (from
    /// the part prefabs, posed by the design's part poses) are split into cubic cells of 1-2 m, every occupied cell is scaffold,
    /// and the outer faces of the occupied cells are drawn as a frame lattice (edge tubes and one diagonal brace per face, shared
    /// edges once) in one combined mesh without colliders. When the craft is placed the scaffold comes down from the top.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class Scaffolding : MonoBehaviour
    {
        public static Scaffolding Instance { get; private set; }
        /// <summary>The dev driver's view: job id -> cell count of the scaffold standing now.</summary>
        public static readonly Dictionary<string, int> Shown = new Dictionary<string, int>();
        public static readonly List<string> Events = new List<string>();

        public const float TeardownSeconds = 3f;

        /// <summary>Dev hook (set by the dev driver only): hold the teardown at half way until cleared, logging "scaffold: frozen".</summary>
        public static bool DevFreezeHalf;
        private const float EdgeRadius = 0.06f, BraceRadius = 0.04f;
        private static readonly Color EdgeColor = new Color(1f, 0.78f, 0.1f, 0.9f);
        private static readonly Color BraceColor = new Color(0.62f, 0.62f, 0.6f, 0.75f);
        private static Material mat;

        private sealed class Shell
        {
            public string JobId;
            public uint PortPid;
            public GameObject Go;
            public Mesh Mesh;
            public float Cell;
            public List<Seg> Segs;
            public int Cells;
        }
        internal struct Seg { public Vector3 A, B; public bool Brace; }

        private readonly Dictionary<string, Shell> shells = new Dictionary<string, Shell>();
        private readonly HashSet<string> spawned = new HashSet<string>();
        private float next;

        private static void Log(string s) { Debug.Log($"[{ShipyardVersion.Name}] scaffold: {s}"); Events.Add(s); }

        private void Awake() { Instance = this; Shown.Clear(); }
        private void OnDestroy() { if (Instance == this) Instance = null; foreach (var s in shells.Values) Kill(s); shells.Clear(); Shown.Clear(); }

        /// <summary>Called by the spawner when the job's craft has been placed: tear the scaffold down instead of removing it.</summary>
        public static void OnSpawned(ShipyardJob job)
        {
            if (Instance == null || job == null) return;
            Instance.spawned.Add(job.Id);
        }

        private void Update()
        {
            if (Time.unscaledTime < next) return;
            next = Time.unscaledTime + 0.5f;
            var sc = ShipyardScenario.Instance;
            if (sc == null || !HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready) return;
            var live = new HashSet<string>();
            foreach (var job in sc.Jobs)
            {
                if (!job.SiteJob || job.State == JobState.Pending || job.Design == null) continue;   // PLAN §20.1: craft-site jobs
                if (!ShipyardScenario.Locate(job, out var v, out var part, out _) || v == null || !v.loaded || part == null) continue;
                live.Add(job.Id);
                if (shells.TryGetValue(job.Id, out var have) && have.Go != null && have.PortPid == part.persistentId) continue;
                if (have != null) Kill(have);
                var s = Build(job, part);
                if (s != null) shells[job.Id] = s; else shells.Remove(job.Id);
            }
            foreach (var id in shells.Keys.Where(k => !live.Contains(k)).ToList())
            {
                var s = shells[id];
                shells.Remove(id);
                Shown.Remove(id);
                bool stillJob = sc.Jobs.Any(j => j.Id == id);
                if (spawned.Remove(id) && s.Go != null) { Log($"job {id}: craft placed; tearing down"); StartCoroutine(Teardown(s)); }
                else { Log($"job {id}: {(stillJob ? "site unloaded" : "job gone (cancelled)")}; removed"); Kill(s); }
            }
        }

        private static void Kill(Shell s)
        {
            if (s.Go != null) Destroy(s.Go);
            if (s.Mesh != null) Destroy(s.Mesh);
        }

        // ---------------- shape

        /// <summary>One collider of a design part as an oriented box in the design (port) frame.</summary>
        internal struct Box { public Vector3 C, X, Y, Z, H; }

        private static readonly Dictionary<string, List<KeyValuePair<Matrix4x4, Bounds>>> prefabBoxes = new Dictionary<string, List<KeyValuePair<Matrix4x4, Bounds>>>();

        /// <summary>The part's colliders as (part-root-local matrix, local bounds), from the prefab, cached.</summary>
        private static List<KeyValuePair<Matrix4x4, Bounds>> PrefabBoxes(string name)
        {
            if (prefabBoxes.TryGetValue(name, out var l)) return l;
            l = new List<KeyValuePair<Matrix4x4, Bounds>>();
            var info = PartLoader.getPartInfoByName(name.Replace('_', '.')) ?? PartLoader.getPartInfoByName(name);
            var pf = info?.partPrefab;
            if (pf != null)
            {
                var toRoot = pf.transform.worldToLocalMatrix;
                foreach (var c in pf.GetComponentsInChildren<Collider>(true))
                {
                    if (c.isTrigger || c.gameObject.layer == 21 || c.GetType().Name == "WheelCollider") continue;
                    Bounds b;
                    switch (c)
                    {
                        case BoxCollider bc: b = new Bounds(bc.center, bc.size); break;
                        case SphereCollider sc: b = new Bounds(sc.center, Vector3.one * sc.radius * 2); break;
                        case CapsuleCollider cc:
                        {
                            var sz = Vector3.one * cc.radius * 2; sz[cc.direction] = Mathf.Max(cc.height, cc.radius * 2);
                            b = new Bounds(cc.center, sz); break;
                        }
                        case MeshCollider mc when mc.sharedMesh != null: b = mc.sharedMesh.bounds; break;
                        default: continue;
                    }
                    l.Add(new KeyValuePair<Matrix4x4, Bounds>(toRoot * c.transform.localToWorldMatrix, b));
                }
            }
            prefabBoxes[name] = l;
            return l;
        }

        private static Vector3 V3(string s)
        {
            var p = (s ?? "").Split(',');
            float F(int i) => i < p.Length && float.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 0;
            return new Vector3(F(0), F(1), F(2));
        }
        private static Quaternion Q(string s)
        {
            var p = (s ?? "").Split(',');
            float F(int i, float d) => i < p.Length && float.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : d;
            var q = new Quaternion(F(0, 0), F(1, 0), F(2, 0), F(3, 1));
            return q.x == 0 && q.y == 0 && q.z == 0 && q.w == 0 ? Quaternion.identity : q;
        }

        /// <summary>The design's colliders in the port frame (the proxy root, the design's first part, sits on the port).</summary>
        private static List<Box> DesignBoxes(ConfigNode design, Matrix4x4 frame)
        {
            var parts = design.GetNodes("PART");
            var res = new List<Box>();
            var proxy = frame;
            foreach (var pn in parts)
            {
                string id = pn.GetValue("part") ?? "";
                int u = id.LastIndexOf('_');
                string name = u > 0 ? id.Substring(0, u) : id;
                var m = proxy * Matrix4x4.TRS(V3(pn.GetValue("pos")), Q(pn.GetValue("rot")), Vector3.one);
                foreach (var kv in PrefabBoxes(name))
                {
                    var w = m * kv.Key;
                    var b = kv.Value;
                    Vector3 ax = w.MultiplyVector(Vector3.right), ay = w.MultiplyVector(Vector3.up), az = w.MultiplyVector(Vector3.forward);
                    res.Add(new Box
                    {
                        C = w.MultiplyPoint3x4(b.center),
                        X = ax.normalized, Y = ay.normalized, Z = az.normalized,
                        H = new Vector3(b.extents.x * ax.magnitude, b.extents.y * ay.magnitude, b.extents.z * az.magnitude),
                    });
                }
            }
            return res;
        }

        /// <summary>
        /// Occupied cells: a cell counts when the separating-axis test on the box's three axes can't separate it from the
        /// collider box (the cell's own axes are left out, so where rounding decides the cell is inside: never undersized).
        /// </summary>
        internal static HashSet<Vector3Int> Voxelize(List<Box> boxes, float cell)
        {
            var occ = new HashSet<Vector3Int>();
            float h = cell / 2;
            foreach (var b in boxes)
            {
                var ext = new Vector3(
                    Mathf.Abs(b.X.x) * b.H.x + Mathf.Abs(b.Y.x) * b.H.y + Mathf.Abs(b.Z.x) * b.H.z,
                    Mathf.Abs(b.X.y) * b.H.x + Mathf.Abs(b.Y.y) * b.H.y + Mathf.Abs(b.Z.y) * b.H.z,
                    Mathf.Abs(b.X.z) * b.H.x + Mathf.Abs(b.Y.z) * b.H.y + Mathf.Abs(b.Z.z) * b.H.z);
                var lo = Vector3Int.FloorToInt((b.C - ext) / cell);
                var hi = Vector3Int.FloorToInt((b.C + ext) / cell);
                float rx = h * (Mathf.Abs(b.X.x) + Mathf.Abs(b.X.y) + Mathf.Abs(b.X.z));
                float ry = h * (Mathf.Abs(b.Y.x) + Mathf.Abs(b.Y.y) + Mathf.Abs(b.Y.z));
                float rz = h * (Mathf.Abs(b.Z.x) + Mathf.Abs(b.Z.y) + Mathf.Abs(b.Z.z));
                for (int x = lo.x; x <= hi.x; x++)
                    for (int y = lo.y; y <= hi.y; y++)
                        for (int z = lo.z; z <= hi.z; z++)
                        {
                            var d = (new Vector3(x + 0.5f, y + 0.5f, z + 0.5f) * cell) - b.C;
                            if (Mathf.Abs(Vector3.Dot(d, b.X)) > b.H.x + rx) continue;
                            if (Mathf.Abs(Vector3.Dot(d, b.Y)) > b.H.y + ry) continue;
                            if (Mathf.Abs(Vector3.Dot(d, b.Z)) > b.H.z + rz) continue;
                            occ.Add(new Vector3Int(x, y, z));
                        }
            }
            return occ;
        }

        /// <summary>Cell size by craft size: about 24 cells along the longest side, between 1 and 2 m.</summary>
        internal static float CellSize(List<Box> boxes)
        {
            if (boxes.Count == 0) return 1;
            var b = new Bounds(boxes[0].C, Vector3.zero);
            foreach (var x in boxes) b.Encapsulate(new Bounds(x.C, x.H * 2));   // rough: axis lengths as if aligned
            float m = Mathf.Max(b.size.x, b.size.y, b.size.z);
            return Mathf.Clamp(m / 24f, 1f, 2f);
        }

        private static readonly Vector3Int[] Dirs = { Vector3Int.right, Vector3Int.left, Vector3Int.up, Vector3Int.down, new Vector3Int(0, 0, 1), new Vector3Int(0, 0, -1) };

        /// <summary>The lattice: every outer face of the occupied cells, its four edges (each edge once) and one diagonal brace.</summary>
        internal static List<Seg> Lattice(HashSet<Vector3Int> occ, float cell)
        {
            var edges = new HashSet<long>();
            var segs = new List<Seg>();
            long Key(Vector3Int a, int axis) => ((((long)(a.x + 100000) * 200003L) + (a.y + 100000)) * 200003L + (a.z + 100000)) * 3 + axis;
            void Edge(Vector3Int a, int axis)
            {
                if (!edges.Add(Key(a, axis))) return;
                var b = a; b[axis] += 1;
                segs.Add(new Seg { A = (Vector3)a * cell, B = (Vector3)b * cell });
            }
            foreach (var c in occ)
                for (int d = 0; d < 6; d++)
                {
                    if (occ.Contains(c + Dirs[d])) continue;
                    int axis = d / 2;
                    var o = c; if (d % 2 == 0) o[axis] += 1;   // the face's corner on the plane
                    int u = (axis + 1) % 3, v = (axis + 2) % 3;
                    var ou = o; ou[u] += 1; var ov = o; ov[v] += 1; var ouv = ou; ouv[v] += 1;
                    Edge(o, u); Edge(o, v); Edge(ou, v); Edge(ov, u);
                    bool flip = ((c.x + c.y + c.z) & 1) == 0;
                    segs.Add(flip ? new Seg { A = (Vector3)o * cell, B = (Vector3)ouv * cell, Brace = true } : new Seg { A = (Vector3)ou * cell, B = (Vector3)ov * cell, Brace = true });
                }
            return segs;
        }

        // ---------------- mesh

        private static void EnsureMaterial()
        {
            if (mat != null) return;
            Shader sh = null;
            foreach (var n in new[] { "KSP/Particles/Alpha Blended", "Legacy Shaders/Particles/Alpha Blended", "Sprites/Default", "Unlit/Color" }) { sh = Shader.Find(n); if (sh != null) break; }
            mat = new Material(sh) { renderQueue = 3050 };
            if (mat.HasProperty("_TintColor")) mat.SetColor("_TintColor", new Color(0.5f, 0.5f, 0.5f, 0.5f));
        }

        /// <summary>The segments (those passing <paramref name="keep"/>) as square tubes in one mesh.</summary>
        private static void Fill(Mesh mesh, List<Seg> segs, System.Func<Seg, bool> keep)
        {
            var vs = new List<Vector3>(); var cs = new List<Color32>(); var ts = new List<int>();
            foreach (var s in segs)
            {
                if (keep != null && !keep(s)) continue;
                var dir = (s.B - s.A).normalized;
                var p = Vector3.Cross(dir, Mathf.Abs(dir.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
                var q = Vector3.Cross(dir, p);
                float r = s.Brace ? BraceRadius : EdgeRadius;
                Color32 col = s.Brace ? BraceColor : EdgeColor;
                int b0 = vs.Count;
                for (int i = 0; i < 4; i++)
                {
                    var off = (i == 0 ? p : i == 1 ? q : i == 2 ? -p : -q) * r;
                    vs.Add(s.A + off); vs.Add(s.B + off);
                    cs.Add(col); cs.Add(col);
                }
                for (int i = 0; i < 4; i++)
                {
                    int a = b0 + i * 2, n = b0 + ((i + 1) % 4) * 2;
                    ts.Add(a); ts.Add(a + 1); ts.Add(n + 1);
                    ts.Add(a); ts.Add(n + 1); ts.Add(n);
                }
            }
            mesh.Clear();
            mesh.indexFormat = vs.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(vs); mesh.SetColors(cs); mesh.SetTriangles(ts, 0);
            mesh.RecalculateBounds();
        }

        private static Shell Build(ShipyardJob job, Part port)
        {
            var t0 = Time.realtimeSinceStartup;
            // The craft's editor pose on the site frame, as CraftSiteLaunch.Spawn places it: the editor floor (floorY) on the
            // frame, raised by the ground clearance on the ground.
            var sd = job.SiteData;
            float.TryParse(sd?.GetValue("floorY"), NumberStyles.Float, CultureInfo.InvariantCulture, out float floorY);
            bool.TryParse(sd?.GetValue("landed"), out bool landed);
            float lift = landed ? CraftSiteLaunch.GroundClearance : 0;
            var boxes = DesignBoxes(job.Design, Matrix4x4.Translate(Vector3.up * (lift - floorY)));
            if (boxes.Count == 0) { Log($"job {job.Id}: no colliders in the design; no scaffold"); return null; }
            float cell = CellSize(boxes);
            var occ = Voxelize(boxes, cell);
            var segs = Lattice(occ, cell);
            EnsureMaterial();
            var go = new GameObject("KSPShipyard scaffold " + job.ShipName);
            go.layer = 0;
            go.transform.SetParent(port.transform, false);
            ModuleBuildPad.SiteFrameOf(port, out var fp, out var fr);
            go.transform.localPosition = fp;
            go.transform.localRotation = fr;
            var mesh = new Mesh { name = "scaffold" };
            Fill(mesh, segs, null);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            Shown[job.Id] = occ.Count;
            Log($"job {job.Id} '{job.ShipName}': {boxes.Count} collider(s) -> {occ.Count} cell(s) of {cell:F2} m, {segs.Count} tube(s), {mesh.vertexCount} vertices, bounds {mesh.bounds.size} in {(Time.realtimeSinceStartup - t0) * 1000:F0} ms");
            return new Shell { JobId = job.Id, PortPid = port.persistentId, Go = go, Mesh = mesh, Cell = cell, Segs = segs, Cells = occ.Count };
        }

        /// <summary>Completion: the scaffold is taken down from the top (world up) in layers of one cell over a few seconds.</summary>
        private IEnumerator Teardown(Shell s)
        {
            var tr = s.Go.transform;
            var up = (tr.position - FlightGlobals.getMainBody(tr.position).position).normalized;
            float H(Seg g) => Vector3.Dot(tr.TransformVector((g.A + g.B) * 0.5f), (Vector3)up);
            float top = s.Segs.Max(H), bottom = s.Segs.Min(H);
            int layers = Mathf.Max(1, Mathf.CeilToInt((top - bottom) / s.Cell));
            Log($"teardown: {layers} layer(s) over {TeardownSeconds:F1} s");
            for (int i = 1; i <= layers && s.Go != null; i++)
            {
                float cut = top - i * (top - bottom) / layers + 0.001f;
                Fill(s.Mesh, s.Segs, g => H(g) < cut);
                yield return new WaitForSecondsRealtime(TeardownSeconds / layers);   // real time: unaffected by time warp
                if (DevFreezeHalf && i == (layers + 1) / 2) { Log("frozen"); while (DevFreezeHalf && s.Go != null) yield return null; }
            }
            Log("teardown done");
            Kill(s);
        }
    }
}
