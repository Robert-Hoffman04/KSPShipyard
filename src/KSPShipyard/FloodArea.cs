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
        /// <summary>Counts completed computations of this owner (visuals rebuild when it changes).</summary>
        public int Version;
        public double Milliseconds;
        public int Shapes;
        public bool Pending => Result != null && Result.Problem == BuildAreaProblem.Pending;

        public string Describe() =>
            Result == null ? "none" : Result.Ok ? $"filled {Volume?.Regions.Sum(r => r.Count) ?? 0} voxels ({Volume?.Volume ?? 0:F1} m3) in {Volume?.Regions.Count ?? 0} space(s)"
            : $"{Result.Problem}{(LeakPoints.Count > 0 ? " at " + LeakPoints[0] : "")}";
    }

    /// <summary>
    /// Flood marker areas (PLAN §7.4), one per build port: the craft's colliders are read on the main thread only when the craft
    /// changes (a key of every part's pose, animation and variant, quantised), and the voxel fill runs on a worker thread, so
    /// nothing stutters. Until the first result the area is Pending; after a change the previous result stands until the next one.
    /// </summary>
    public static class FloodArea
    {
        private sealed class Entry
        {
            public long Key = long.MinValue, RunningKey = long.MinValue;
            public FloodOutcome Done;
            public volatile FloodOutcome Finished;
            public volatile bool Running;
            public int Version;
        }

        private static readonly Dictionary<int, Entry> entries = new Dictionary<int, Entry>();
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
        /// <summary>Computations started (for checks: no recompute while nothing changes).</summary>
        public static int Started { get; private set; }

        public static FloodOutcome Get(int owner, IList<Part> parts, List<ModuleBuildMarker> markers, Matrix4x4 toLocal, ShipyardSettings s)
        {
            if (!entries.TryGetValue(owner, out var e)) entries[owner] = e = new Entry();
            var fin = e.Finished;
            if (fin != null)
            {
                e.Finished = null;
                fin.Version = ++e.Version;
                e.Done = fin;
                e.Key = e.RunningKey;
                Debug.Log($"[{ShipyardVersion.Name}] flood area ({markers.Count} marker(s), {fin.Shapes} collider shapes): {fin.Describe()}; {fin.Milliseconds:F0} ms on a worker thread");
            }
            long key = Key(parts, markers, toLocal, s);
            if (key != e.Key && !e.Running) Start(e, key, parts, markers, toLocal, s);
            if (e.Done != null) return e.Done;
            return new FloodOutcome { Result = BuildVolumeResult.Failure(BuildAreaProblem.Pending, "computing") };
        }

        private static long Key(IList<Part> parts, List<ModuleBuildMarker> markers, Matrix4x4 toLocal, ShipyardSettings s)
        {
            unchecked
            {
                long h = 1469598103934665603L;
                void Mix(long v) { h = (h ^ v) * 1099511628211L; }
                Mix(BitConverter.DoubleToInt64Bits(s.FloodVoxelSize + 7 * s.FloodMaxSize + 13 * s.FloodGapClose));
                foreach (var p in parts)
                {
                    if (p == null) continue;
                    Mix(p.persistentId);
                    var t = p.transform;
                    var lp = toLocal.MultiplyPoint3x4(t.position);
                    var lf = toLocal.MultiplyVector(t.forward);
                    var lu = toLocal.MultiplyVector(t.up);
                    Mix(Mathf.RoundToInt(lp.x * 10)); Mix(Mathf.RoundToInt(lp.y * 10)); Mix(Mathf.RoundToInt(lp.z * 10));
                    Mix(Mathf.RoundToInt(lf.x * 20)); Mix(Mathf.RoundToInt(lf.y * 20)); Mix(Mathf.RoundToInt(lf.z * 20));
                    Mix(Mathf.RoundToInt(lu.x * 20)); Mix(Mathf.RoundToInt(lu.y * 20)); Mix(Mathf.RoundToInt(lu.z * 20));
                    if (p.variants != null && p.variants.SelectedVariant != null) Mix(p.variants.SelectedVariant.Name.GetHashCode());
                    foreach (var m in p.Modules)
                        if (m is ModuleAnimateGeneric ag) Mix(Mathf.RoundToInt(ag.animTime * 50));
                }
                Mix(markers.Count);
                return h;
            }
        }

        private static Vec3 V(Vector3 v) => new Vec3(v.x, v.y, v.z);

        private static void Start(Entry e, long key, IList<Part> parts, List<ModuleBuildMarker> markers, Matrix4x4 toLocal, ShipyardSettings s)
        {
            var shapes = Shapes(parts, toLocal);
            var seeds = markers.Where(m => m != null).Select(m => V(toLocal.MultiplyPoint3x4(m.WorldPoint))).ToList();
            var fs = new FloodSettings { VoxelSize = s.FloodVoxelSize, MaxSize = s.FloodMaxSize, GapClose = s.FloodGapClose };
            double tol = s.FloodTolerance;
            e.Running = true;
            e.RunningKey = key;
            Started++;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var o = new FloodOutcome { Shapes = shapes.Count };
                try { Compute(o, shapes, seeds, fs, tol); }
                catch (Exception ex) { o.Result = BuildVolumeResult.Failure(BuildAreaProblem.InvalidInput, ex.Message); }
                e.Finished = o;
                e.Running = false;
            });
        }

        private static void Compute(FloodOutcome o, List<FloodShape> shapes, List<Vec3> seeds, FloodSettings fs, double tol)
        {
            var regions = new List<FloodRegion>();
            bool blocked = false, leak = false;
            foreach (var seed in seeds)
            {
                if (regions.Any(r => r.Contains(seed, 0))) continue;   // a second marker in the same space
                var r = FloodFill.Compute(shapes, seed, fs);
                o.Milliseconds += r.Milliseconds;
                if (r.Problem == FloodProblem.Blocked) { blocked = true; o.LeakPoints.Add(seed); }
                else if (r.Problem == FloodProblem.Leak) { leak = true; o.LeakPaths.Add(r.LeakPath); o.LeakPoints.Add(r.LeakPoint); }
                else if (r.Region != null) regions.Add(r.Region);
            }
            if (regions.Count > 0) o.Volume = new FloodVolume(regions, tol);
            if (leak) o.Result = BuildVolumeResult.Failure(BuildAreaProblem.Leak, "leak");
            else if (blocked) o.Result = BuildVolumeResult.Failure(BuildAreaProblem.Blocked, "blocked");
            else if (o.Volume == null) o.Result = BuildVolumeResult.Failure(BuildAreaProblem.TooFewPoints, "no flood marker");
            // The port's node is the frame origin, its outward axis +Y: the first design part sits just outside it.
            else if (!o.Volume.Contains(new Vec3(0, fs.VoxelSize, 0), tol)) o.Result = BuildVolumeResult.Failure(BuildAreaProblem.PortOutside, "port outside");
            else o.Result = BuildVolumeResult.Success(o.Volume);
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

        /// <summary>A computation of this owner is running or its result not yet picked up (for checks).</summary>
        public static bool Busy(int owner) => entries.TryGetValue(owner, out var e) && (e.Running || e.Finished != null);
    }
}
