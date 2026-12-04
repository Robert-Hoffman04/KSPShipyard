using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>A Flood marker build area: its volume or why there is none, and where it leaks (port frame).</summary>
    public sealed class FloodOutcome
    {
        public BuildVolumeResult Result;
        /// <summary>The filled space, also when the port doesn't open into it (drawn either way).</summary>
        public FloodVolume Volume;
        public readonly List<List<Vec3>> LeakPaths = new List<List<Vec3>>();
        public readonly List<Vec3> LeakPoints = new List<Vec3>();
        /// <summary>Changes when a marker's stored scan changes (visuals rebuild when it changes).</summary>
        public int Version;
        public double Milliseconds;
        public int Shapes;
        public bool Pending => Result != null && Result.Problem == BuildAreaProblem.Pending;

        public string Describe() =>
            Result == null ? "none" : Result.Ok ? $"filled {Volume?.Regions.Sum(r => r.Count) ?? 0} voxels ({Volume?.Volume ?? 0:F1} m3) in {Volume?.Regions.Count ?? 0} space(s)"
            : $"{Result.Problem}{(LeakPoints.Count > 0 ? " at " + LeakPoints[0] : "")}";
    }

    /// <summary>
    /// Flood marker areas (PLAN §7.4). Nothing is swept automatically: a marker's *Scan Volume* reads the craft's colliders on
    /// the main thread, runs the voxel fill once on a worker thread and stores the result on the marker, in the marker part's
    /// frame (saved with it). Every user of the area reads the stored scans until the next scan replaces them.
    /// </summary>
    public static class FloodArea
    {
        private static readonly List<Collider> colliders = new List<Collider>();
        private static readonly Dictionary<Mesh, KeyValuePair<Vector3[], int[]>> meshes = new Dictionary<Mesh, KeyValuePair<Vector3[], int[]>>();
        private static readonly HashSet<string> unreadable = new HashSet<string>();
        private static readonly Dictionary<AvailablePart, HashSet<string>> prefabTriggers = new Dictionary<AvailablePart, HashSet<string>>();

        /// <summary>
        /// Whether a collider is a trigger in the part's prefab (an airlock, a ladder). The editor turns parts' solid colliders
        /// into triggers (in the VAB a service bay's top bulkhead reads as a trigger), so isTrigger on the live part can't say
        /// whether a wall is solid there; the prefab keeps the flight state.
        /// </summary>
        private static bool PrefabTrigger(Part p, Collider c)
        {
            var ap = p.partInfo;
            if (ap == null || ap.partPrefab == null) return c.isTrigger;
            if (!prefabTriggers.TryGetValue(ap, out var set))
            {
                set = new HashSet<string>();
                foreach (var pc in ap.partPrefab.GetComponentsInChildren<Collider>(true))
                    if (pc.isTrigger) set.Add(PathIn(pc.transform, ap.partPrefab.transform) + "|" + pc.GetType().Name);
                prefabTriggers[ap] = set;
            }
            return set.Contains(PathIn(c.transform, p.transform) + "|" + c.GetType().Name);
        }

        private static string PathIn(Transform t, Transform root)
        {
            string path = t.name;
            for (var x = t.parent; x != null && x != root; x = x.parent) path = x.name + "/" + path;
            return path;
        }
        /// <summary>Scans started (for checks: nothing scans by itself).</summary>
        public static int Started { get; private set; }
        private static int running;
        private static int lastId;

        private static Vec3 V(Vector3 v) => new Vec3(v.x, v.y, v.z);
        private static Matrix4x4 Frame(Transform t) => Matrix4x4.TRS(t.position, t.rotation, Vector3.one);

        /// <summary>
        /// Where the fill starts: out along the marker's mounting axis (away from the surface it is mounted on) just beyond the
        /// marker's own colliders, so a marker on a wall seeds in the space in front of it, not in the wall.
        /// </summary>
        public static Vector3 SeedWorld(ModuleBuildMarker m, ShipyardSettings s)
        {
            var p = m.part;
            var pt = p.transform;
            var dir = pt.TransformDirection(p.srfAttachNode != null && p.srfAttachNode.orientation != Vector3.zero ? -p.srfAttachNode.orientation : Vector3.forward).normalized;
            float reach = 0;
            p.GetComponentsInChildren(false, colliders);
            foreach (var c in colliders)
            {
                if (c == null || c.GetComponentInParent<Part>() != p) continue;
                Bounds lb;
                if (c is BoxCollider bc) lb = new Bounds(bc.center, bc.size);
                else if (c is MeshCollider mc && mc.sharedMesh != null) lb = mc.sharedMesh.bounds;
                else if (c is SphereCollider sc) lb = new Bounds(sc.center, Vector3.one * sc.radius * 2);
                else { var wb = c.bounds; reach = Mathf.Max(reach, Vector3.Dot(wb.center - pt.position, dir) + Vector3.Dot(wb.extents, new Vector3(Mathf.Abs(dir.x), Mathf.Abs(dir.y), Mathf.Abs(dir.z)))); continue; }
                var l2w = c.transform.localToWorldMatrix;
                for (int k = 0; k < 8; k++)
                {
                    var corner = lb.center + Vector3.Scale(lb.extents, new Vector3((k & 1) * 2 - 1, (k >> 1 & 1) * 2 - 1, (k >> 2 & 1) * 2 - 1));
                    reach = Mathf.Max(reach, Vector3.Dot(l2w.MultiplyPoint3x4(corner) - pt.position, dir));
                }
            }
            colliders.Clear();
            return pt.position + dir * (reach + (float)(s.FloodVoxelSize * 1.5 + s.FloodGapClose));
        }

        /// <summary>Starts a scan of the marker's space among the parts; the marker picks the result up (see <see cref="ModuleBuildMarker"/>).
        /// A Volumetric Asteroids rock's colliders are built first, spread over frames (see <see cref="EnsureRockColliders"/>).</summary>
        public static void Scan(ModuleBuildMarker m, IList<Part> parts, ShipyardSettings s, Action<FloodResult> done)
        {
            Started++;
            Interlocked.Increment(ref running);
            m.StartCoroutine(ScanSteps(m, parts, s, done));
        }

        private static System.Collections.IEnumerator ScanSteps(ModuleBuildMarker m, IList<Part> parts, ShipyardSettings s, Action<FloodResult> done)
        {
            var e = EnsureRockColliders(parts, SeedWorld(m, s), s.FloodMaxSize / 2 * 1.7320508);
            while (e.MoveNext()) yield return null;
            var toLocal = Frame(m.part.transform).inverse;
            var seedWorld = SeedWorld(m, s);
            var shapes = new List<FloodShape>();
            var sh = Shapes(parts, toLocal, shapes);
            while (sh.MoveNext()) yield return null;
            var seed = V(toLocal.MultiplyPoint3x4(seedWorld));
            var fs = new FloodSettings { VoxelSize = s.FloodVoxelSize, MaxSize = s.FloodMaxSize, GapClose = s.FloodGapClose };
            ThreadPool.QueueUserWorkItem(_ =>
            {
                FloodResult r;
                try { r = FloodFill.Compute(shapes, seed, fs); }
                catch (Exception ex) { Debug.LogWarning($"[{ShipyardVersion.Name}] flood scan: {ex.Message}"); r = new FloodResult { Problem = FloodProblem.Blocked, LeakPoint = seed }; }
                done(r);
                Interlocked.Decrement(ref running);
            });
            Debug.Log($"[{ShipyardVersion.Name}] flood scan started at {m.part.partInfo.name} ({shapes.Count} collider shapes, seed {seed} in the marker's frame)");
        }

        /// <summary>Main-thread time per frame given to building a rock's colliders before a scan.</summary>
        private const double EnsureBudgetMs = 16;

        /// <summary>
        /// Volumetric Asteroids streams a rock's colliders: it builds the chunk colliders only within some 30 m of each loaded
        /// rigidbody, so a large rock's surface around the space has holes where no craft part is near, and the fill leaks
        /// through them into the rock. Before the colliders are read, VA builds every chunk within reach of the seed (its own
        /// <c>Ensure</c>; reach covers the max-size cube in any orientation). Done one chunk at a time, nearest the seed first,
        /// at most <see cref="EnsureBudgetMs"/> per frame (all at once froze the game for 20 s at 250 m): a chunk is started only
        /// if the slowest chunk so far still fits in what is left of the frame's budget, so one heavy chunk ends the frame
        /// instead of stacking on others (a single chunk cannot be split); a last whole-reach
        /// Ensure then builds anything VA's streaming dropped meanwhile (it skips chunks already built).
        /// </summary>
        private static IEnumerator<object> EnsureRockColliders(IList<Part> parts, Vector3 seedWorld, double reach)
        {
            foreach (var p in parts.ToList())
            {
                if (p == null) continue;
                foreach (var c in p.GetComponents<MonoBehaviour>())
                {
                    if (c == null || c.GetType().FullName != "VolumetricAsteroids.AsteroidCollision") continue;
                    System.Reflection.MethodInfo ensure;
                    Func<double, double, double, object> d3;
                    Vector3 l;
                    List<Vector3> queue = null;
                    double chunk = 0;
                    try
                    {
                        ensure = c.GetType().GetMethods().FirstOrDefault(mi => mi.Name == "Ensure" && mi.GetParameters().Length == 2);
                        if (ensure == null) { Debug.LogWarning($"[{ShipyardVersion.Name}] flood scan: Volumetric Asteroids has no Ensure; the rock's colliders may have holes"); continue; }
                        var dt = ensure.GetParameters()[0].ParameterType;
                        d3 = (x, y, z) => Activator.CreateInstance(dt, x, y, z);
                        l = p.transform.InverseTransformPoint(seedWorld);
                        var field = c.GetType().GetField("Field")?.GetValue(c);
                        var cs = field?.GetType().GetProperty("ChunkSize")?.GetValue(field, null);
                        var va = p.Modules.Cast<PartModule>().FirstOrDefault(x => x.GetType().FullName == "VolumetricAsteroids.ModuleVolumetricAsteroid");
                        var ext = va?.GetType().GetProperty("Extent")?.GetValue(va, null);
                        if (cs != null)
                        {
                            chunk = Convert.ToDouble(cs);
                            double extent = ext != null ? Convert.ToDouble(ext) : double.MaxValue;
                            double tol = chunk * 0.8660254;
                            queue = new List<Vector3>();
                            double ch = chunk;
                            int lo(double v) => (int)Math.Floor((v - reach) / ch);
                            int hi(double v) => (int)Math.Floor((v + reach) / ch);
                            for (int z = lo(l.z); z <= hi(l.z); z++)
                                for (int y = lo(l.y); y <= hi(l.y); y++)
                                    for (int x = lo(l.x); x <= hi(l.x); x++)
                                    {
                                        var ctr = new Vector3((float)((x + 0.5) * chunk), (float)((y + 0.5) * chunk), (float)((z + 0.5) * chunk));
                                        if ((ctr - l).magnitude > reach + tol || ctr.magnitude > extent + tol) continue;
                                        queue.Add(ctr);
                                    }
                            queue.Sort((a, b) => (b - l).sqrMagnitude.CompareTo((a - l).sqrMagnitude)); // taken from the end: nearest first
                        }
                    }
                    catch (Exception ex) { Debug.LogWarning($"[{ShipyardVersion.Name}] flood scan: building {p.partInfo.name}'s colliders failed: {(ex.InnerException ?? ex).Message}"); continue; }
                    var total = System.Diagnostics.Stopwatch.StartNew();
                    double worst = 0, spent = 0, slowest = 0;
                    int frames = 0, chunks = queue?.Count ?? 0;
                    bool failed = false;
                    while (queue != null && queue.Count > 0 && !failed)
                    {
                        var w = System.Diagnostics.Stopwatch.StartNew();
                        slowest *= 0.8; // one outlier chunk should not slow the rest of the build
                        try
                        {
                            int n = 0;
                            while (queue.Count > 0 && (n == 0 || w.Elapsed.TotalMilliseconds + slowest < EnsureBudgetMs))
                            {
                                var q = queue[queue.Count - 1];
                                queue.RemoveAt(queue.Count - 1);
                                double t0 = w.Elapsed.TotalMilliseconds;
                                ensure.Invoke(c, new[] { d3(q.x, q.y, q.z), (object)(chunk * 0.8660254 + 0.01) });
                                slowest = Math.Max(slowest, w.Elapsed.TotalMilliseconds - t0);
                                n++;
                            }
                        }
                        catch (Exception ex) { Debug.LogWarning($"[{ShipyardVersion.Name}] flood scan: building {p.partInfo.name}'s colliders failed: {(ex.InnerException ?? ex).Message}"); failed = true; }
                        worst = Math.Max(worst, w.Elapsed.TotalMilliseconds); spent += w.Elapsed.TotalMilliseconds; frames++;
                        yield return null;
                        if (c == null || p == null) yield break;
                    }
                    var fin = System.Diagnostics.Stopwatch.StartNew();
                    try { ensure.Invoke(c, new[] { d3(l.x, l.y, l.z), (object)reach }); }
                    catch (Exception ex) { Debug.LogWarning($"[{ShipyardVersion.Name}] flood scan: building {p.partInfo.name}'s colliders failed: {(ex.InnerException ?? ex).Message}"); }
                    double finMs = fin.Elapsed.TotalMilliseconds;
                    Debug.Log($"[{ShipyardVersion.Name}] flood scan: built {p.partInfo.name}'s colliders within {reach:F0} m of the seed: {chunks} chunk(s) over {frames} frame(s), {spent:F0} ms of work, worst frame {Math.Max(worst, finMs):F0} ms (final check {finMs:F0} ms), {total.Elapsed.TotalSeconds:F1} s in all");
                }
            }
        }

        /// <summary>A new id for a finished scan (visuals rebuild when the ids change).</summary>
        public static int NextId() => ++lastId;

        /// <summary>The build area of the markers' stored scans, in the frame toLocal maps the world into (a port frame).</summary>
        public static FloodOutcome Outcome(List<ModuleBuildMarker> markers, Matrix4x4 toLocal, ShipyardSettings s)
        {
            var o = new FloodOutcome();
            var regions = new List<FloodRegion>();
            bool blocked = false, leak = false, tooLarge = false, missing = false, pending = false;
            unchecked
            {
                foreach (var m in markers)
                {
                    if (m == null) continue;
                    var sc = m.Scan;
                    if (sc == null) { if (m.Scanning) pending = true; else missing = true; continue; }
                    o.Version = o.Version * 31 + m.ScanId;
                    var f = toLocal * Frame(m.part.transform);
                    Vec3 P(Vec3 v) => V(f.MultiplyPoint3x4(BuildAreaCollector.ToVector3(v)));
                    if (sc.Problem == FloodProblem.Blocked) { blocked = true; o.LeakPoints.Add(P(sc.LeakPoint)); }
                    else if (sc.Problem == FloodProblem.TooLarge) tooLarge = true;
                    else if (sc.Problem == FloodProblem.Leak) { leak = true; o.LeakPaths.Add(sc.LeakPath.Select(P).ToList()); o.LeakPoints.Add(P(sc.LeakPoint)); }
                    else if (sc.Region != null)
                        regions.Add(sc.Region.InFrame(P(new Vec3(0, 0, 0)), V(f.MultiplyVector(Vector3.right)), V(f.MultiplyVector(Vector3.up)), V(f.MultiplyVector(Vector3.forward))));
                }
            }
            double tol = s.FloodTolerance;
            if (regions.Count > 0) o.Volume = new FloodVolume(regions, tol);
            if (leak) o.Result = BuildVolumeResult.Failure(BuildAreaProblem.Leak, "leak");
            else if (tooLarge) o.Result = BuildVolumeResult.Failure(BuildAreaProblem.TooLarge, "too large");
            else if (blocked) o.Result = BuildVolumeResult.Failure(BuildAreaProblem.Blocked, "blocked");
            else if (pending) o.Result = BuildVolumeResult.Failure(BuildAreaProblem.Pending, "scanning");
            else if (missing) o.Result = BuildVolumeResult.Failure(BuildAreaProblem.NotScanned, "not scanned");
            else if (o.Volume == null) o.Result = BuildVolumeResult.Failure(BuildAreaProblem.TooFewPoints, "no flood marker");
            // The port's node is the frame origin, its outward axis +Y: the first design part sits just outside it.
            else if (!o.Volume.Contains(new Vec3(0, s.FloodVoxelSize, 0), tol)) o.Result = BuildVolumeResult.Failure(BuildAreaProblem.PortOutside, "port outside");
            else o.Result = BuildVolumeResult.Success(o.Volume);
            return o;
        }

        /// <summary>Every solid (non-trigger) collider of the parts in the port frame; the markers' own are left out. Spread over
        /// frames, <see cref="EnsureBudgetMs"/> each (a dug rock has some 760 000 triangles: about 270 ms in one go).</summary>
        private static IEnumerator<object> Shapes(IList<Part> parts, Matrix4x4 toLocal, List<FloodShape> list)
        {
            var budget = System.Diagnostics.Stopwatch.StartNew();
            var cols = new List<Collider>();
            foreach (var p in parts.ToList())
            {
                if (p == null || p.FindModuleImplementing<ModuleBuildMarker>() != null) continue;
                p.GetComponentsInChildren(false, cols);
                foreach (var c in cols.ToArray())
                {
                    if (budget.Elapsed.TotalMilliseconds > EnsureBudgetMs) { yield return null; budget = System.Diagnostics.Stopwatch.StartNew(); }
                    if (c == null || c.GetComponentInParent<Part>() != p || (c.isTrigger && (!HighLogic.LoadedSceneIsEditor || PrefabTrigger(p, c)))) continue;
                    var m = toLocal * c.transform.localToWorldMatrix;
                    var ls = c.transform.lossyScale;
                    switch (c)
                    {
                        case BoxCollider bc:
                            list.Add(FloodShape.Box(V(m.MultiplyPoint3x4(bc.center)), V(m.MultiplyVector(new Vector3(bc.size.x / 2, 0, 0))),
                                V(m.MultiplyVector(new Vector3(0, bc.size.y / 2, 0))), V(m.MultiplyVector(new Vector3(0, 0, bc.size.z / 2)))));
                            break;
                        case SphereCollider sc:
                            list.Add(FloodShape.Sphere(V(m.MultiplyPoint3x4(sc.center)), sc.radius * Mathf.Max(Mathf.Abs(ls.x), Mathf.Abs(ls.y), Mathf.Abs(ls.z))));
                            break;
                        case CapsuleCollider cc:
                        {
                            int d = Mathf.Clamp(cc.direction, 0, 2);
                            var ax = Vector3.zero; ax[d] = Mathf.Max(0, cc.height / 2 - cc.radius);
                            float rs = 0; for (int i = 0; i < 3; i++) if (i != d) rs = Mathf.Max(rs, Mathf.Abs(ls[i]));
                            list.Add(FloodShape.Capsule(V(m.MultiplyPoint3x4(cc.center - ax)), V(m.MultiplyPoint3x4(cc.center + ax)), cc.radius * rs));
                            break;
                        }
                        case MeshCollider mc when mc.sharedMesh != null:
                        {
                            var mesh = mc.sharedMesh;
                            if (!meshes.TryGetValue(mesh, out var data))
                            {
                                Vector3[] v = null; int[] t = null;
                                if (mesh.isReadable) { v = mesh.vertices; t = mesh.triangles; }
                                data = new KeyValuePair<Vector3[], int[]>(v, t);
                                meshes[mesh] = data;
                            }
                            if (data.Key == null || data.Key.Length == 0)
                            {
                                // Not readable: its bounds as a solid box (logged once per mesh).
                                if (unreadable.Add(mesh.name)) Debug.LogWarning($"[{ShipyardVersion.Name}] flood area: collider mesh '{mesh.name}' of {p.partInfo.name} is not readable; using its bounds");
                                var b = mesh.bounds;
                                list.Add(FloodShape.Box(V(m.MultiplyPoint3x4(b.center)), V(m.MultiplyVector(new Vector3(b.extents.x, 0, 0))),
                                    V(m.MultiplyVector(new Vector3(0, b.extents.y, 0))), V(m.MultiplyVector(new Vector3(0, 0, b.extents.z)))));
                                break;
                            }
                            var w = new Vec3[data.Key.Length];
                            for (int i = 0; i < w.Length; i++) w[i] = V(m.MultiplyPoint3x4(data.Key[i]));
                            var tri = data.Value;
                            for (int i = 0; i + 2 < tri.Length; i += 3) list.Add(FloodShape.Triangle(w[tri[i]], w[tri[i + 1]], w[tri[i + 2]]));
                            break;
                        }
                    }
                }
                cols.Clear();
            }
        }

        /// <summary>A scan is running (for checks).</summary>
        public static bool Busy => Volatile.Read(ref running) > 0;
    }
}
