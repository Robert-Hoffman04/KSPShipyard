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
    /// the part prefabs, posed by the design's part poses) are split into cells of a grid fitted to their bounds (about 0.75 m, at most 40 per axis), every cell overlapping a
    /// collider is scaffold,
    /// and each vertical run of kept cells is drawn as a pillar of the user's pieces (bottom / middle / top, top_bottom for one
    /// cell; see <see cref="ScaffoldPillars"/>) in one combined mesh without colliders. When the craft is placed the scaffold comes down from the top.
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
        /// <summary>Dev hook: overrides scaffoldFillPercent when set.</summary>
        public static double? DevFillPercent;
        /// <summary>Dev hook: set to rebuild every standing scaffold on the next update (cleared when done).</summary>
        public static bool DevRebuild;
        private static Material mat;

        private sealed class Shell
        {
            public string JobId;
            public uint PortPid;
            public GameObject Go;
            public Mesh Mesh;
            public float Cell;
            public List<PillarPlacement> Pillars;
            public Vec3 CellSize;
            public int Cells;
        }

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
            if (DevRebuild)
            {
                DevRebuild = false;
                foreach (var sh in shells.Values) Kill(sh);
                shells.Clear();
                Log("rebuild requested");
            }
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
        internal struct Box { public Vector3 C, X, Y, Z, H; public string Part; }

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

        private static bool IsClamp(string name)
        {
            var info = PartLoader.getPartInfoByName(name.Replace('_', '.')) ?? PartLoader.getPartInfoByName(name);
            return info?.partPrefab != null && info.partPrefab.FindModuleImplementing<LaunchClamp>() != null;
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
        private static List<Box> DesignBoxes(ConfigNode design, Matrix4x4 frame, bool landed = true)
        {
            var parts = design.GetNodes("PART");
            var res = new List<Box>();
            var proxy = frame;
            foreach (var pn in parts)
            {
                string id = pn.GetValue("part") ?? "";
                int u = id.LastIndexOf('_');
                string name = u > 0 ? id.Substring(0, u) : id;
                if (!landed && IsClamp(name)) continue;   // off the ground the launch clamps are left out of the craft (CraftSiteLaunch.ClampSubtrees)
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
                        Part = name,
                    });
                }
            }
            return res;
        }

        private static Vec3 D(Vector3 v) => new Vec3(v.x, v.y, v.z);
        private static Vector3 F(Vec3 v) => new Vector3((float)v.X, (float)v.Y, (float)v.Z);

        /// <summary>The scaffold shape (PLAN §20): a grid fitted to the colliders' bounds, full-SAT occupancy, outer faces
        /// clamped to the colliders in each cell (see <see cref="ScaffoldGrid"/>).</summary>
        internal static ScaffoldGrid Shape(List<Box> boxes, double fillPercent, out List<PillarPlacement> pillars)
        {
            var g = ScaffoldGrid.Build(boxes.Select(b => new ObbBox(D(b.C), D(b.X), D(b.Y), D(b.Z), D(b.H))).ToList(), fillPercent / 100.0);
            pillars = ScaffoldPillars.Place(g);
            return g;
        }

        private static List<ObjMesh> pieces;

        /// <summary>The user's pillar pieces (PLAN §20 look), loaded once from GameData/KSPShipyard/Scaffold.</summary>
        private static List<ObjMesh> Pieces()
        {
            if (pieces != null) return pieces;
            string dir = System.IO.Path.Combine(KSPUtil.ApplicationRootPath, "GameData/KSPShipyard/Scaffold");
            try { pieces = ScaffoldPillars.PieceFiles.Select(f => ObjMesh.Load(System.IO.Path.Combine(dir, f))).ToList(); }
            catch (System.Exception e) { Log($"pillar pieces failed to load from {dir}: {e.Message}"); return null; }
            Log($"pillar pieces loaded: {string.Join(", ", pieces.Select(p => p.Positions.Count + " v").ToArray())}");
            return pieces;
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

        private static readonly Vector3 LightDir = new Vector3(0.4f, 0.8f, 0.45f).normalized;

        /// <summary>The pillar pieces (those passing <paramref name="keep"/>) in one mesh. The material is unlit, so a simple
        /// fixed-light shade from the piece normals is baked into the vertex colours.</summary>
        private static List<int> Fill(Mesh mesh, List<PillarPlacement> pillars, Vec3 cell, System.Func<PillarPlacement, bool> keep)
        {
            var pm = ScaffoldPillars.Combine(pillars, cell, Pieces(), keep);
            var vs = pm.Vertices.Select(F).ToList();
            var cs = new List<Color32>(pm.Colors.Count);
            for (int i = 0; i < pm.Colors.Count; i++)
            {
                var c = pm.Colors[i];
                float k = 0.55f + 0.45f * Mathf.Max(0f, Vector3.Dot(F(pm.Normals[i]), LightDir));
                cs.Add(new Color32((byte)(c.R * k), (byte)(c.G * k), (byte)(c.B * k), 235));
            }
            mesh.Clear();
            mesh.indexFormat = vs.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(vs); mesh.SetNormals(pm.Normals.Select(F).ToList()); mesh.SetColors(cs); mesh.SetTriangles(pm.Triangles, 0);
            mesh.RecalculateBounds();
            return pm.Triangles;
        }

        /// <summary>Dev log: the kept cells' 6-connected clusters with the parts whose colliders touch each.</summary>
        private static void LogClusters(string jobId, ScaffoldGrid g, List<Box> boxes)
        {
            var obbs = boxes.Select(b => new ObbBox(D(b.C), D(b.X), D(b.Y), D(b.Z), D(b.H))).ToList();
            var seen = new HashSet<(int, int, int)>();
            var half = new Vec3(g.Cell.X * 0.5, g.Cell.Y * 0.5, g.Cell.Z * 0.5);
            int n = 0;
            foreach (var start in g.Cells.Keys)
            {
                if (!seen.Add(start)) continue;
                var comp = new List<(int, int, int)> { start };
                for (int i = 0; i < comp.Count; i++)
                {
                    var (x, y, z) = comp[i];
                    foreach (var nb in new[] { (x + 1, y, z), (x - 1, y, z), (x, y + 1, z), (x, y - 1, z), (x, y, z + 1), (x, y, z - 1) })
                        if (g.Cells.ContainsKey(nb) && seen.Add(nb)) comp.Add(nb);
                }
                var names = new Dictionary<string, int>();
                foreach (var (x, y, z) in comp)
                {
                    var c = g.Corner(x, y, z); var cc = new Vec3(c.X + half.X, c.Y + half.Y, c.Z + half.Z);
                    for (int b = 0; b < obbs.Count; b++) if (ScaffoldGrid.Overlaps(obbs[b], cc, half)) { names.TryGetValue(boxes[b].Part, out int k); names[boxes[b].Part] = k + 1; }
                }
                var lo = comp.Aggregate((a, b) => (System.Math.Min(a.Item1, b.Item1), System.Math.Min(a.Item2, b.Item2), System.Math.Min(a.Item3, b.Item3)));
                var hi = comp.Aggregate((a, b) => (System.Math.Max(a.Item1, b.Item1), System.Math.Max(a.Item2, b.Item2), System.Math.Max(a.Item3, b.Item3)));
                Log($"job {jobId}: cluster {n++}: {comp.Count} cell(s) {lo}..{hi}; parts {string.Join(", ", names.OrderByDescending(kv => kv.Value).Select(kv => kv.Key + " x" + kv.Value).ToArray())}");
            }
        }

        /// <summary>Dev check: the last scaffold's design root position in the site part's space.</summary>
        public static Vector3 LastRootLocal;

        private static Shell Build(ShipyardJob job, Part port)
        {
            var t0 = Time.realtimeSinceStartup;
            // The craft's editor pose on the site frame, as CraftSiteLaunch.Spawn places it: the editor floor (floorY) on the
            // frame, raised by the ground clearance on the ground.
            var sd = job.SiteData;
            float.TryParse(sd?.GetValue("floorY"), NumberStyles.Float, CultureInfo.InvariantCulture, out float floorY);
            bool.TryParse(sd?.GetValue("landed"), out bool landed);
            var boxes = DesignBoxes(job.Design, Matrix4x4.Translate(Vector3.up * CraftSiteLaunch.DesignLift(floorY, CraftSiteLaunch.LowestOf(sd), landed)), landed);   // the rest of CraftSiteLaunch.DesignToSitePart is the shell's transform below
            if (boxes.Count == 0) { Log($"job {job.Id}: no colliders in the design; no scaffold"); return null; }
            double fillPct = DevFillPercent ?? ShipyardConfig.Settings.ScaffoldFillPercent;
            if (Pieces() == null) return null;
            var grid = Shape(boxes, fillPct, out var pillars);
            var hg = grid.Histogram;
            Log($"job {job.Id}: cell fills % [{string.Join(" ", grid.Fill.Values.OrderBy(f => f).Select(f => (f * 100).ToString("F1", CultureInfo.InvariantCulture)).ToArray())}]");
            Log($"job {job.Id}: cell fill 0-10% {hg[0]}, 10-25% {hg[1]}, 25-50% {hg[2]}, 50-100% {hg[3]}; thin-part cells max fill {(grid.ThinMaxFill < 0 ? "none" : (grid.ThinMaxFill * 100).ToString("F1") + "%")}; threshold {fillPct:F0}% keeps {grid.Cells.Count} of {grid.Fill.Count}");
            LogClusters(job.Id, grid, boxes);
            var cellV = F(grid.Cell);
            float cell = cellV.y;   // teardown layers: one cell high along the site's up
            EnsureMaterial();
            var go = new GameObject("KSPShipyard scaffold " + job.ShipName);
            go.layer = 0;
            go.transform.SetParent(port.transform, false);
            ModuleBuildPad.AreaFrameOf(port, ModuleBuildPad.AreaOffsetOf(sd), out var fp, out var fr);
            go.transform.localPosition = fp;
            go.transform.localRotation = fr;
            {
                var rpn = job.Design.GetNodes("PART").FirstOrDefault();
                if (rpn != null)
                {
                    LastRootLocal = Matrix4x4.TRS(fp, fr, Vector3.one).MultiplyPoint3x4(Matrix4x4.Translate(Vector3.up * CraftSiteLaunch.DesignLift(floorY, CraftSiteLaunch.LowestOf(sd), landed)).MultiplyPoint3x4(V3(rpn.GetValue("pos"))));
                    Log($"job {job.Id}: design root in site-part frame {LastRootLocal:F2}");
                }
            }
            var mesh = new Mesh { name = "scaffold" };
            Fill(mesh, pillars, grid.Cell, null);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            Log($"job {job.Id}: scaffold frame at {go.transform.position} area offset {ModuleBuildPad.AreaOffsetOf(sd):F2}, scaffold world centre {go.transform.TransformPoint(mesh.bounds.center)}");
            Shown[job.Id] = grid.Cells.Count;
            Log($"job {job.Id} '{job.ShipName}': {boxes.Count} collider(s) -> {grid.Cells.Count} cell(s) of {cellV.x:F2}x{cellV.y:F2}x{cellV.z:F2} m ({grid.Nx}x{grid.Ny}x{grid.Nz}), {pillars.Count} pillar piece(s), {mesh.vertexCount} vertices, bounds {mesh.bounds.size} in {(Time.realtimeSinceStartup - t0) * 1000:F0} ms");
            return new Shell { JobId = job.Id, PortPid = port.persistentId, Go = go, Mesh = mesh, Cell = cell, Pillars = pillars, CellSize = grid.Cell, Cells = grid.Cells.Count };
        }

        /// <summary>Completion: the scaffold is taken down from the top (world up) in layers of one cell over a few seconds.</summary>
        private IEnumerator Teardown(Shell s)
        {
            // Layers along the site frame's up (the shell's local Y, the pillars' axis), not the body's radial up: at an
            // orbital site the two differ and a radial cut left stray pillar groups standing beside the craft.
            float H(PillarPlacement g) => (float)g.Base.Y + s.Cell * 0.5f;
            float top = s.Pillars.Max(H), bottom = s.Pillars.Min(H);
            int layers = Mathf.Max(1, Mathf.CeilToInt((top - bottom) / s.Cell));
            // One rebuild, pieces ordered bottom up: each layer is then a prefix of the triangle list (no per-layer mesh rebuild).
            var t0 = Time.realtimeSinceStartup;
            var order = s.Pillars.OrderBy(H).ToList();
            var tris = Fill(s.Mesh, order, s.CellSize, null);
            var prefix = new int[order.Count + 1];
            { var pcs = Pieces(); for (int k = 0; k < order.Count; k++) prefix[k + 1] = prefix[k] + pcs[(int)order[k].Piece].Triangles.Count; }
            var hs = order.Select(H).ToList();
            Log($"teardown: {layers} layer(s) over {TeardownSeconds:F1} s; ordered mesh in {(Time.realtimeSinceStartup - t0) * 1000:F0} ms");
            for (int i = 1; i <= layers && s.Go != null; i++)
            {
                float cut = top - i * (top - bottom) / layers + 0.001f;
                int keepN = 0; while (keepN < hs.Count && hs[keepN] < cut) keepN++;
                var t1 = Time.realtimeSinceStartup;
                s.Mesh.SetTriangles(tris.GetRange(0, prefix[keepN]), 0, false);
                if (i == 1) Log($"teardown: layer cut in {(Time.realtimeSinceStartup - t1) * 1000:F1} ms");
                yield return new WaitForSecondsRealtime(TeardownSeconds / layers);   // real time: unaffected by time warp
                if (DevFreezeHalf && i == (layers + 1) / 2) { Log("frozen"); while (DevFreezeHalf && s.Go != null) yield return null; }
            }
            Log("teardown done");
            Kill(s);
        }
    }
}
