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

        /// <summary>Starts a scan of the marker's space among the parts; the marker picks the result up (see <see cref="ModuleBuildMarker"/>).</summary>
        public static void Scan(ModuleBuildMarker m, IList<Part> parts, ShipyardSettings s, Action<FloodResult> done)
        {
            var toLocal = Frame(m.part.transform).inverse;
            var shapes = Shapes(parts, toLocal);
            var seed = V(toLocal.MultiplyPoint3x4(SeedWorld(m, s)));
            var fs = new FloodSettings { VoxelSize = s.FloodVoxelSize, MaxSize = s.FloodMaxSize, GapClose = s.FloodGapClose };
            Started++;
            Interlocked.Increment(ref running);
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

        /// <summary>A new id for a finished scan (visuals rebuild when the ids change).</summary>
        public static int NextId() => ++lastId;

        /// <summary>The build area of the markers' stored scans, in the frame toLocal maps the world into (a port frame).</summary>
        public static FloodOutcome Outcome(List<ModuleBuildMarker> markers, Matrix4x4 toLocal, ShipyardSettings s)
        {
            var o = new FloodOutcome();
            var regions = new List<FloodRegion>();
            bool blocked = false, leak = false, missing = false, pending = false;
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
                    else if (sc.Problem == FloodProblem.Leak) { leak = true; o.LeakPaths.Add(sc.LeakPath.Select(P).ToList()); o.LeakPoints.Add(P(sc.LeakPoint)); }
                    else if (sc.Region != null)
                        regions.Add(sc.Region.InFrame(P(new Vec3(0, 0, 0)), V(f.MultiplyVector(Vector3.right)), V(f.MultiplyVector(Vector3.up)), V(f.MultiplyVector(Vector3.forward))));
                }
            }
            double tol = s.FloodTolerance;
            if (regions.Count > 0) o.Volume = new FloodVolume(regions, tol);
            if (leak) o.Result = BuildVolumeResult.Failure(BuildAreaProblem.Leak, "leak");
            else if (blocked) o.Result = BuildVolumeResult.Failure(BuildAreaProblem.Blocked, "blocked");
            else if (pending) o.Result = BuildVolumeResult.Failure(BuildAreaProblem.Pending, "scanning");
            else if (missing) o.Result = BuildVolumeResult.Failure(BuildAreaProblem.NotScanned, "not scanned");
            else if (o.Volume == null) o.Result = BuildVolumeResult.Failure(BuildAreaProblem.TooFewPoints, "no flood marker");
            // The port's node is the frame origin, its outward axis +Y: the first design part sits just outside it.
            else if (!o.Volume.Contains(new Vec3(0, s.FloodVoxelSize, 0), tol)) o.Result = BuildVolumeResult.Failure(BuildAreaProblem.PortOutside, "port outside");
            else o.Result = BuildVolumeResult.Success(o.Volume);
            return o;
        }

        /// <summary>Every solid (non-trigger) collider of the parts in the port frame; the markers' own are left out.</summary>
        private static List<FloodShape> Shapes(IList<Part> parts, Matrix4x4 toLocal)
        {
            var list = new List<FloodShape>();
            foreach (var p in parts)
            {
                if (p == null || p.FindModuleImplementing<ModuleBuildMarker>() != null) continue;
                p.GetComponentsInChildren(false, colliders);
                foreach (var c in colliders)
                {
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
                colliders.Clear();
            }
            return list;
        }

        /// <summary>A scan is running (for checks).</summary>
        public static bool Busy => Volatile.Read(ref running) > 0;
    }
}
