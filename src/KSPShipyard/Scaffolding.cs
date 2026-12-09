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

        /// <summary>Dev hook (set by the dev driver only): teardown fractions (e.g. 0.25, 0.5, 0.75) to hold at; at each the
        /// teardown logs "frozen &lt;fraction&gt;", sets <see cref="DevHeld"/> and waits until the driver clears it.</summary>
        public static float[] DevFreezeAt;
        public static bool DevHeld;
        /// <summary>Dev hook: overrides scaffoldFillPercent when set.</summary>
        public static double? DevFillPercent;
        /// <summary>Dev hook: set to rebuild every standing scaffold on the next update (cleared when done).</summary>
        public static bool DevRebuild;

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

        private static Material[] mats;
        /// <summary>The pieces' colour groups, one submesh / material each (OBJ groups: posts/braces/rings grey, jacks yellow, plates dark).</summary>
        private static readonly Rgba[] GroupColors = { ObjMesh.Grey, ObjMesh.Yellow, ObjMesh.Dark };

        private static int GroupOf(Rgba c)
        {
            for (int i = 1; i < GroupColors.Length; i++) if (GroupColors[i].R == c.R && GroupColors[i].G == c.G && GroupColors[i].B == c.B) return i;
            return 0;
        }

        /// <summary>Opaque, lit materials (KSP's own diffuse shader: scene lights and shadows, normal geometry queue with depth write).</summary>
        private static void EnsureMaterial()
        {
            if (mats != null && mats.All(m => m != null)) return;
            Shader sh = null;
            foreach (var n in new[] { "KSP/Specular", "KSP/Diffuse", "Legacy Shaders/Diffuse", "Standard" }) { sh = Shader.Find(n); if (sh != null) break; }
            mats = GroupColors.Select(c =>
            {
                var m = new Material(sh) { renderQueue = (int)RenderQueue.Geometry };
                m.SetColor("_Color", new Color(c.R / 255f, c.G / 255f, c.B / 255f, 1f));
                if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", Texture2D.whiteTexture);   // no texture: KSP shaders would sample black
                if (m.HasProperty("_BumpMap")) m.SetTexture("_BumpMap", null);
                if (m.HasProperty("_Shininess")) m.SetFloat("_Shininess", 0.25f);
                if (m.HasProperty("_SpecColor")) m.SetColor("_SpecColor", new Color(0.25f, 0.25f, 0.25f, 1f));
                return m;
            }).ToArray();
            Log($"materials: shader {sh?.name}; " + string.Join("; ", mats.Select(m => $"_Color {m.color} props " + string.Join(",", new[] { "_MainTex", "_BumpMap", "_SpecColor", "_Shininess", "_Opacity", "_RimFalloff", "_RimColor", "_TemperatureColor", "_BurnColor" }.Where(m.HasProperty).ToArray())).ToArray()));
        }

        /// <summary>Per piece type, its triangle-index count in each colour group.</summary>
        private static int[][] PieceGroupTris()
        {
            return Pieces().Select(o =>
            {
                var c = new int[GroupColors.Length];
                for (int t = 0; t < o.Triangles.Count; t += 3) c[GroupOf(o.Colors[o.Triangles[t]])] += 3;
                return c;
            }).ToArray();
        }

        /// <summary>The pillar pieces in one mesh, one submesh per colour group, each submesh in placement order (so any prefix
        /// of the placements is a prefix of every submesh). Returns the submeshes' index lists.</summary>
        private static List<int>[] Fill(Mesh mesh, List<PillarPlacement> pillars, Vec3 cell)
        {
            var pm = ScaffoldPillars.Combine(pillars, cell, Pieces());
            var subs = GroupColors.Select(_ => new List<int>()).ToArray();
            for (int t = 0; t < pm.Triangles.Count; t += 3)
            {
                var l = subs[GroupOf(pm.Colors[pm.Triangles[t]])];
                // OBJ faces wind counter-clockwise seen from outside; Unity's front faces are clockwise, so flip the winding
                // (unflipped, the outer faces were culled and the inner, unlit backs showed: a black scaffold).
                l.Add(pm.Triangles[t]); l.Add(pm.Triangles[t + 2]); l.Add(pm.Triangles[t + 1]);
            }
            mesh.Clear();
            mesh.indexFormat = pm.Vertices.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(pm.Vertices.Select(F).ToList()); mesh.SetNormals(pm.Normals.Select(F).ToList());
            mesh.subMeshCount = subs.Length;
            for (int i = 0; i < subs.Length; i++) mesh.SetTriangles(subs[i], i, false);
            mesh.RecalculateBounds();
            return subs;
        }

        private static MeshRenderer AddRenderer(GameObject go, Mesh mesh)
        {
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = mats;
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;
            return mr;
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
            Fill(mesh, pillars, grid.Cell);
            AddRenderer(go, mesh);
            Log($"job {job.Id}: scaffold frame at {go.transform.position} area offset {ModuleBuildPad.AreaOffsetOf(sd):F2}, scaffold world centre {go.transform.TransformPoint(mesh.bounds.center)}");
            Shown[job.Id] = grid.Cells.Count;
            Log($"job {job.Id} '{job.ShipName}': {boxes.Count} collider(s) -> {grid.Cells.Count} cell(s) of {cellV.x:F2}x{cellV.y:F2}x{cellV.z:F2} m ({grid.Nx}x{grid.Ny}x{grid.Nz}), {pillars.Count} pillar piece(s), {mesh.vertexCount} vertices, bounds {mesh.bounds.size} in {(Time.realtimeSinceStartup - t0) * 1000:F0} ms");
            return new Shell { JobId = job.Id, PortPid = port.persistentId, Go = go, Mesh = mesh, Cell = cell, Pillars = pillars, CellSize = grid.Cell, Cells = grid.Cells.Count };
        }

        /// <summary>Completion (PLAN §20): each pillar comes down in steps, all pillars together (see <see cref="ScaffoldTeardown"/>):
        /// the top slides down one cell per step replacing the middle below it, becomes a top_bottom on the bottom cell, then
        /// evaporates. The standing middles/bottoms are one static mesh ordered by removal step (each step a submesh prefix cut);
        /// the tops are a small mesh rebuilt once per step and slid down during it.</summary>
        private IEnumerator Teardown(Shell s)
        {
            var t0 = Time.realtimeSinceStartup;
            int steps = Mathf.Max(1, ScaffoldTeardown.Steps(s.Pillars));
            float dt = TeardownSeconds / steps;
            var standing = s.Pillars.Where(p => p.R < p.N - 1).OrderByDescending(p => ScaffoldTeardown.RemoveStep(p.N, p.R)).ToList();
            var subs = Fill(s.Mesh, standing, s.CellSize);
            var gt = PieceGroupTris();
            // prefix[g][i]: indices of the first i standing pieces in submesh g.
            var prefix = gt[0].Select((_, g) => { var a = new int[standing.Count + 1]; for (int i = 0; i < standing.Count; i++) a[i + 1] = a[i] + gt[(int)standing[i].Piece][g]; return a; }).ToArray();
            // One cell per run: its top cell and the run's base, to place the top piece at each step.
            var runs = s.Pillars.Where(p => p.R == p.N - 1).ToList();
            var tops = new GameObject("tops"); tops.layer = s.Go.layer; tops.transform.SetParent(s.Go.transform, false);
            var rest = new GameObject("rest"); rest.layer = s.Go.layer; rest.transform.SetParent(s.Go.transform, false);
            var topMesh = new Mesh { name = "scaffold tops" }; var restMesh = new Mesh { name = "scaffold top_bottoms" };
            AddRenderer(tops, topMesh); AddRenderer(rest, restMesh);
            Log($"teardown: {steps} step(s) of {dt:F2} s, {standing.Count} standing + {runs.Count} top piece(s); setup {(Time.realtimeSinceStartup - t0) * 1000:F0} ms");
            float cy = (float)s.CellSize.Y;
            for (int k = 0; k <= steps && s.Go != null; k++)
            {
                var t1 = Time.realtimeSinceStartup;
                int keep = 0; while (keep < standing.Count && ScaffoldTeardown.RemoveStep(standing[keep].N, standing[keep].R) > k) keep++;
                for (int g = 0; g < subs.Length; g++) s.Mesh.SetTriangles(subs[g].GetRange(0, prefix[g][keep]), g, false);
                var moving = new List<PillarPlacement>(); var resting = new List<PillarPlacement>();
                foreach (var p in runs)
                {
                    int ti = ScaffoldTeardown.TopIndex(p.N, k);
                    if (ti < 0) continue;
                    var q = p; q.R = ti; q.Y = p.Y - (p.N - 1 - ti);
                    q.Base = new Vec3(p.Base.X, p.Base.Y - (p.N - 1 - ti) * s.CellSize.Y, p.Base.Z);
                    q.Piece = ti == 0 ? PillarPiece.TopBottom : PillarPiece.Top;
                    (ti == 0 ? resting : moving).Add(q);
                }
                Fill(topMesh, moving, s.CellSize); Fill(restMesh, resting, s.CellSize);
                tops.transform.localPosition = Vector3.zero;
                if (k == 0 || k == steps / 2) Log($"teardown: step {k}/{steps}: {keep} standing, {moving.Count} moving top(s), {resting.Count} top_bottom(s); cut+tops in {(Time.realtimeSinceStartup - t1) * 1000:F1} ms");
                if (k == steps) break;
                if (DevFreezeAt != null)
                    foreach (var f in DevFreezeAt)
                        if (k == Mathf.RoundToInt(f * steps))
                        {
                            DevHeld = true; Log("frozen " + f.ToString("F2", CultureInfo.InvariantCulture) + $" (step {k}/{steps})");
                            while (DevHeld && s.Go != null) yield return null;
                        }
                // Slide the moving tops one cell down over the step (real time: unaffected by time warp).
                for (float e = 0; e < dt && s.Go != null; e += Time.unscaledDeltaTime)
                {
                    tops.transform.localPosition = Vector3.down * (cy * Mathf.SmoothStep(0, 1, e / dt));
                    yield return null;
                }
            }
            Log("teardown done");
            Destroy(topMesh); Destroy(restMesh);
            Kill(s);
        }
    }
}
