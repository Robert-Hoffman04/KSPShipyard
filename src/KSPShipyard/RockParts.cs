using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>
    /// Asteroids and comets in a refit (PLAN §14). A grabbed asteroid's part can have no prefab
    /// (<c>partInfo.partPrefab</c> null), and stock ShipConstruct.SaveShip reads <c>partPrefab.mass</c>; LoadShip skips a
    /// part whose prefab is missing. Both calls get a stand-in prefab for the call only: SaveShip the part itself (it only
    /// reads its mass), LoadShip the loaded part database's prefab, else a copy of a live part of that name. The rock's
    /// own state (seed, size class, resources) is in its PART node, which every path keeps.
    /// </summary>
    public static class RockParts
    {
        private static void Log(string s) => Debug.Log($"[{Geometry.ShipyardVersion.Name}] rock: {s}");

        public static bool IsRock(Part p) => p != null && (p.partInfo == null || p.partInfo.partPrefab == null
            || p.FindModuleImplementing<ModuleAsteroid>() != null || p.FindModuleImplementing<ModuleComet>() != null);

        /// <summary>A part name whose modules make it an asteroid or comet (by the database prefab when there is one).</summary>
        public static bool IsRockName(string name) => name == "PotatoRoid" || name == "PotatoComet";

        // ------------------------------------------------------------------ SaveShip

        [HarmonyPatch(typeof(ShipConstruct), nameof(ShipConstruct.SaveShip))]
        private static class SaveShipPatch
        {
            private static void Prefix(ShipConstruct __instance, out List<KeyValuePair<AvailablePart, Part>> __state)
            {
                __state = null;
                foreach (var p in __instance.parts)
                {
                    if (p == null || p.partInfo == null || p.partInfo.partPrefab != null) continue;
                    if (__state == null) __state = new List<KeyValuePair<AvailablePart, Part>>();
                    __state.Add(new KeyValuePair<AvailablePart, Part>(p.partInfo, null));
                    p.partInfo.partPrefab = p;
                }
            }

            private static System.Exception Finalizer(System.Exception __exception, List<KeyValuePair<AvailablePart, Part>> __state)
            {
                if (__state != null) foreach (var kv in __state) kv.Key.partPrefab = kv.Value;
                return __exception;
            }
        }

        // ------------------------------------------------------------------ LoadShip

        [HarmonyPatch]
        private static class LoadShipPatch
        {
            private static IEnumerable<MethodBase> TargetMethods() =>
                typeof(ShipConstruct).GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(m => m.Name == "LoadShip" && m.GetParameters().Length > 0 && m.GetParameters()[0].ParameterType == typeof(ConfigNode));

            private static void Prefix(ConfigNode __0, out List<KeyValuePair<AvailablePart, GameObject>> __state)
            {
                __state = null;
                if (__0 == null) return;
                foreach (var pn in __0.GetNodes("PART"))
                {
                    var k = pn.GetValue("part");
                    if (k == null) continue;
                    int us = k.LastIndexOf('_');
                    var name = us > 0 ? k.Substring(0, us) : k;
                    var ap = PartLoader.getPartInfoByName(name);
                    if (ap == null || ap.partPrefab != null || (__state != null && __state.Any(kv => kv.Key == ap))) continue;
                    var tmpl = Template(ap);
                    if (tmpl == null) { Log($"no prefab and no live part to copy for {name}: KSP's LoadShip will leave it out"); continue; }
                    if (__state == null) __state = new List<KeyValuePair<AvailablePart, GameObject>>();
                    __state.Add(new KeyValuePair<AvailablePart, GameObject>(ap, tmpl.gameObject));
                    ap.partPrefab = tmpl;
                    Log($"LoadShip: {name} has no prefab; a copy of a live one stands in");
                }
            }

            private static System.Exception Finalizer(System.Exception __exception, List<KeyValuePair<AvailablePart, GameObject>> __state)
            {
                if (__state != null)
                    foreach (var kv in __state) { kv.Key.partPrefab = null; if (kv.Value != null) Object.Destroy(kv.Value); }
                return __exception;
            }
        }

        /// <summary>An inactive copy of a live part of this kind, its generated rock mesh removed (the copy's ModuleAsteroid/
        /// ModuleComet makes it again from the seed in the PART node).</summary>
        private static Part Template(AvailablePart ap)
        {
            Part live = null;
            foreach (var v in FlightGlobals.VesselsLoaded)
            {
                live = v.parts.FirstOrDefault(p => p != null && p.partInfo != null && p.partInfo.name == ap.name && p.vessel != null && p.vessel.rootPart != p);
                if (live != null) break;
            }
            if (live == null) return null;
            bool was = live.gameObject.activeSelf;
            live.gameObject.SetActive(false);
            Part copy;
            try { copy = Object.Instantiate(live); }
            finally { live.gameObject.SetActive(was); }
            foreach (var pa in copy.GetComponentsInChildren<PAsteroid>(true)) Object.DestroyImmediate(pa.gameObject);
            foreach (var j in copy.GetComponentsInChildren<Joint>(true)) Object.DestroyImmediate(j);
            copy.partInfo = ap;
            return copy;
        }

        // ------------------------------------------------------------------ in the design view

        /// <summary>A rock in the hosted editor has no vessel: ModuleAsteroid/ModuleComet.OnStart make the mesh and collider,
        /// then fail on vessel-only steps (name, vessel size, CoM marker). Those failures are dropped for vessel-less parts.</summary>
        [HarmonyPatch]
        private static class RockStartPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(ModuleAsteroid), nameof(ModuleAsteroid.OnStart));
                yield return AccessTools.Method(typeof(ModuleComet), nameof(ModuleComet.OnStart));
            }

            private static System.Exception Finalizer(System.Exception __exception, PartModule __instance)
            {
                if (__instance.vessel != null) return __exception;
                if (__exception != null)
                    Log($"{__instance.GetType().Name}.OnStart without a vessel (design view): {__exception.GetType().Name} after the mesh was made; ignored");
                try { DugShape.Show(__instance.part); }
                catch (System.Exception e) { Log("dug shape not shown: " + e); }
                return null;
            }
        }

        /// <summary>Volumetric Asteroids (soft dependency): its module does nothing on a vessel-less part (the design view);
        /// VA shows the live rock on the design's rock through <see cref="DugShape"/>. Its saved fields (digs file name,
        /// recipe, centre) stay as loaded, and the rock's node at Begin is the original's anyway (frozen).</summary>
        public static void PatchVolumetric(Harmony h)
        {
            var t = AccessTools.TypeByName("VolumetricAsteroids.ModuleVolumetricAsteroid");
            if (t == null) return;
            var m = AccessTools.Method(t, "OnStart");
            if (m == null) return;
            h.Patch(m, prefix: new HarmonyMethod(typeof(RockParts), nameof(VolumetricStartPrefix)));
            Log("Volumetric Asteroids found: its module doesn't start on the design view's rock; VA shows the live rock there instead");
        }

        private static bool VolumetricStartPrefix(PartModule __instance) => __instance.vessel != null;

        // ------------------------------------------------------------------ angle snap on a rock

        private static readonly AccessTools.FieldRef<EditorLogic, RaycastHit> hitRef = AccessTools.FieldRefAccess<EditorLogic, RaycastHit>("hit");

        /// <summary>Angle snap for the surface attach being placed: off when the part under the cursor is a rock (stock's snap
        /// assumes a round part around its axis, which a rock isn't), as if snap were switched off.</summary>
        public static bool SnapHere(EditorLogic el)
        {
            if (!GameSettings.VAB_USE_ANGLE_SNAP) return false;
            try
            {
                var c = hitRef(el).collider;
                if (c != null && IsRock(FlightGlobals.GetPartUpwardsCached(c.gameObject))) return false;
            }
            catch { }
            return true;
        }

        [HarmonyPatch(typeof(EditorLogic), "checkAttach")]
        private static class NoSnapOnRockPatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
            {
                var flag = AccessTools.Field(typeof(GameSettings), nameof(GameSettings.VAB_USE_ANGLE_SNAP));
                int n = 0;
                foreach (var i in code)
                {
                    if (i.opcode == System.Reflection.Emit.OpCodes.Ldsfld && Equals(i.operand, flag))
                    {
                        n++;
                        yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Ldarg_0).MoveLabelsFrom(i);
                        yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Call, AccessTools.Method(typeof(RockParts), nameof(SnapHere)));
                        continue;
                    }
                    yield return i;
                }
                if (n != 1) Log($"angle snap patch: {n} snap reads in checkAttach (expected 1)");
            }
        }

        // ------------------------------------------------------------------ offset gizmo on a part on a rock

        /// <summary>The offset gizmo keeps a part touching its parent by snapping it back by the gap between their colliders'
        /// bounds (<c>EditorGeometryUtil.GetPartBoundsSeparation</c>, layer-0 colliders only). The design rock's stock
        /// colliders are off (Ignore Raycast) and VA's exist only in the build area, so that gap is measured to the wrong
        /// place and the part jumped into or far beyond the rock (out of view). On a rock the part moves freely.</summary>
        [HarmonyPatch(typeof(EditorGeometryUtil), nameof(EditorGeometryUtil.TestPartBoundsSeparate))]
        private static class NoBoundsSnapOnRockPatch
        {
            private static float loggedAt;
            private static bool Prefix(Part __0, Part p2, ref Vector3 gap, ref bool __result)
            {
                if (!EditorHost.Hosting || !IsRock(p2)) return true;
                if (Time.unscaledTime > loggedAt)
                {
                    loggedAt = Time.unscaledTime + 2f;
                    var sep = EditorGeometryUtil.GetPartBoundsSeparation(__0, p2);
                    Log($"offset gizmo on {__0?.partInfo?.name} on the rock: stock's bounds snap would move it {sep.magnitude:F2} m; skipped");
                }
                gap = Vector3.zero; __result = false;
                return false;
            }
        }

        // ------------------------------------------------------------------ undo/redo keep the rock shown

        /// <summary>Undo/redo rebuild every part of the design, the rock too, whose new mesh (stock) or VA surface takes a
        /// few frames: a copy of the old rock's look stays in its place until the new rock shows.</summary>
        [HarmonyPatch(typeof(EditorLogic), "RestoreState")]
        private static class UndoKeepsRockPatch
        {
            private static void Prefix(EditorLogic __instance)
            {
                if (!EditorHost.Hosting || __instance?.ship == null) return;
                foreach (var p in __instance.ship.parts)
                    if (p != null && IsRock(p)) RockGhost.Make(p);
            }
        }
    }

    /// <summary>A still copy of a design rock's meshes (see <see cref="RockParts"/> undo patch), removed once a rock of the
    /// rebuilt design is drawn again.</summary>
    public sealed class RockGhost : MonoBehaviour
    {
        private static void Log(string s) => Debug.Log($"[{Geometry.ShipyardVersion.Name}] rock: {s}");
        private readonly List<Mesh> meshes = new List<Mesh>();
        private Part old;
        private float t0, readySince = -1;

        public static void Make(Part rock)
        {
            var g = new GameObject("KSPShipyard rock ghost");
            var gh = g.AddComponent<RockGhost>();
            gh.old = rock; gh.t0 = Time.unscaledTime;
            int n = 0;
            foreach (var mr in rock.GetComponentsInChildren<MeshRenderer>(false))
            {
                if (!mr.enabled) continue;
                var mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                var c = new GameObject(mr.name) { layer = mr.gameObject.layer };
                c.transform.SetParent(g.transform, false);
                c.transform.SetPositionAndRotation(mr.transform.position, mr.transform.rotation);
                c.transform.localScale = mr.transform.lossyScale;
                var m = Instantiate(mf.sharedMesh);
                gh.meshes.Add(m);
                c.AddComponent<MeshFilter>().sharedMesh = m;
                var r = c.AddComponent<MeshRenderer>();
                r.sharedMaterials = mr.sharedMaterials;
                r.shadowCastingMode = mr.shadowCastingMode; r.receiveShadows = mr.receiveShadows;
                n++;
            }
            Log($"undo/redo: {rock.partInfo?.name} shown by a copy of {n} mesh(es) while the design is rebuilt");
            if (n == 0) Destroy(g);
        }

        private static bool Drawn(Part p)
        {
            var d = p.GetComponent<DesignRock>();
            if (d != null) return d.Surface != null;
            if (DugShapeExpected(p)) return false;
            return p.GetComponentsInChildren<PAsteroid>(false).Any(a => a.GetComponentsInChildren<MeshRenderer>(false).Any(r => r.enabled));
        }

        // a VA rock gets its DesignRock in OnStart; until then it isn't the drawn one yet
        private static bool DugShapeExpected(Part p) => p.Modules.Cast<PartModule>().Any(m => m.GetType().FullName == "VolumetricAsteroids.ModuleVolumetricAsteroid")
            && RefitState.Current != null && RefitState.Current.ById.TryGetValue(p.craftID, out var live) && live != null && live.Modules.Cast<PartModule>().Any(m => m.GetType().FullName == "VolumetricAsteroids.ModuleVolumetricAsteroid" && m.GetType().GetMethod("ShowOn") != null);

        private void Update()
        {
            var el = EditorLogic.fetch;
            bool gone = !EditorHost.Hosting || el == null || Time.unscaledTime - t0 > 15f;
            if (!gone && old == null && el.ship != null && el.ship.parts.Any(p => p != null && IsRockPart(p) && Drawn(p)))
            {
                if (readySince < 0) readySince = Time.unscaledTime;
                gone = Time.unscaledTime - readySince > 0.5f; // the new surface's first LOD pass
            }
            if (!gone && old != null && Time.unscaledTime - t0 > 0.5f && old.gameObject.activeInHierarchy) gone = true; // no rebuild (nothing to undo)
            if (gone) { Log($"undo/redo: rock copy removed after {Time.unscaledTime - t0:F2} s"); Destroy(gameObject); }
        }

        private static bool IsRockPart(Part p) => RockParts.IsRock(p);

        private void OnDestroy() { foreach (var m in meshes) if (m != null) Destroy(m); }
    }

    /// <summary>
    /// A rock reshaped by Volumetric Asteroids (PLAN §14): in the design view the rock rebuilt from its seed is stock's undug
    /// shape. VA itself shows the rock there (<c>ModuleVolumetricAsteroid.ShowOn</c>): its own surface and its own colliders
    /// on the design's rock, made from the live rock's density field (the same field, not a copy), the surface's detail
    /// following the editor camera. VA builds full-resolution colliders only where it is told (<c>AsteroidCollision.Ensure</c>);
    /// <see cref="DesignRock"/> tells it every chunk of the rock inside the build area, nearest the camera first.
    /// </summary>
    internal static class DugShape
    {
        private static void Log(string s) => Debug.Log($"[{Geometry.ShipyardVersion.Name}] rock: {s}");

        public static void Show(Part design)
        {
            if (design == null || design.vessel != null) return;
            var st = RefitState.Current;
            if (st == null || !st.ById.TryGetValue(design.craftID, out var live) || live == null) return;
            var va = live.Modules.Cast<PartModule>().FirstOrDefault(m => m.GetType().FullName == "VolumetricAsteroids.ModuleVolumetricAsteroid");
            if (va == null) return;
            if (va.GetType().GetMethod("ShowOn") == null) { Log("this Volumetric Asteroids has no ShowOn: the design keeps stock's shape"); return; }
            if (design.GetComponent<DesignRock>() != null) return; // OnStart can run twice
            var d = design.gameObject.AddComponent<DesignRock>();
            d.Live = va;
            Log($"{live.partInfo.name}: Volumetric Asteroids will show the live rock's shape on the design's rock");
        }
    }

    /// <summary>Drives VA's surface and colliders on the design's rock (see <see cref="DugShape"/>).</summary>
    public sealed class DesignRock : MonoBehaviour
    {
        public const string CollisionName = "VolumetricCollision";
        private static void Log(string s) => Debug.Log($"[{Geometry.ShipyardVersion.Name}] rock: {s}");

        public PartModule Live;
        public Component Surface, Collision;
        /// <summary>Chunks inside the build area (all of them handed to Ensure once the queue is empty), and those done.</summary>
        public int Wanted = -1, Done;
        public bool Finished => Wanted >= 0 && Done >= Wanted;
        private Part part;
        private int frames;
        private List<Vector3> queue;  // chunk centres, part space
        private MethodInfo ensure;
        private System.Func<double, double, double, object> d3;
        private double chunk;

        private void Start() => part = GetComponent<Part>();

        private static IEnumerable<Vector3> Eyes()
        {
            var cam = EditorLogic.fetch != null ? EditorLogic.fetch.editorCamera : null;
            if (cam == null) cam = Camera.main;
            if (cam != null) yield return cam.transform.position;
        }

        /// <summary>Stock's rock colliders (made a frame or more after OnStart) off and out of raycasts; VA's stay. Only the
        /// rock's own: in the editor the parts attached to it are its transform children, and theirs must stay.</summary>
        private int StockOff()
        {
            int n = 0;
            foreach (var c in GetComponentsInChildren<Collider>(true))
            {
                if (c.GetComponentInParent<Part>() != part) continue;
                if (c.isTrigger || c.transform.GetComponentsInParent<Transform>(true).Any(t => t.name == CollisionName)) continue;
                if (!c.enabled && c.gameObject.layer == 2) continue;
                c.enabled = false; c.gameObject.layer = 2; n++; // Ignore Raycast
            }
            return n;
        }

        private void Update()
        {
            if (part == null || Live == null) return;
            if (Surface == null)
            {
                // VA takes the stock collider as its template (layer, physics material): wait for stock to make it
                var pa = part.GetComponentInChildren<PAsteroid>();
                if (pa == null || !pa.GetComponentsInChildren<Collider>(true).Any(c => !c.isTrigger)) { if (++frames > 600) enabled = false; return; }
                var args = new object[] { part, (System.Func<IEnumerable<Vector3>>)Eyes, null };
                Surface = Live.GetType().GetMethod("ShowOn").Invoke(Live, args) as Component;
                Collision = args[2] as Component;
                if (Surface == null) { if (++frames > 600) { Log("VA didn't show the rock on the design"); enabled = false; } return; }
                int off = StockOff();
                Log($"{part.partInfo.name}: VA shows the live rock on the design's rock (collision {(Collision != null ? "on" : "none")}); {off} stock collider(s) off");
                return;
            }
            if (frames++ % 30 == 0) StockOff();
            if (Collision == null || Finished) return;
            if (queue == null && !Plan()) return;
            var w = System.Diagnostics.Stopwatch.StartNew();
            double reach = chunk * 0.8660254 + 0.01;
            while (queue.Count > 0 && w.Elapsed.TotalMilliseconds < 6)
            {
                var p = queue[queue.Count - 1];
                queue.RemoveAt(queue.Count - 1);
                ensure.Invoke(Collision, new[] { d3(p.x, p.y, p.z), (object)reach });
                Done++;
            }
            if (Finished) Physics.SyncTransforms(); // the shells are kinematic bodies; the editor doesn't step physics
            if (Finished) Log($"{part.partInfo.name}: VA's colliders built for the {Wanted} chunk(s) of the rock inside the build area");
        }

        /// <summary>The chunks of the rock (its extent, in part space) that touch the build area, farthest from the camera first
        /// (the queue is taken from the end).</summary>
        private bool Plan()
        {
            var ds = DesignSession.Instance;
            if (ds == null || ds.Volume == null || ds.Port == null) return false;
            var field = Collision.GetType().GetField("Field")?.GetValue(Collision);
            if (field == null) return false;
            chunk = (double)field.GetType().GetProperty("ChunkSize").GetValue(field, null);
            double extent = (double)Live.GetType().GetProperty("Extent").GetValue(Live, null);
            ensure = Collision.GetType().GetMethod("Ensure");
            var dt = ensure.GetParameters()[0].ParameterType;
            d3 = (x, y, z) => System.Activator.CreateInstance(dt, x, y, z);
            ds.Port.GetFrame(out var fp, out var fr);
            var toFrame = Matrix4x4.TRS(fp, fr, Vector3.one).inverse;
            var eye = Eyes().FirstOrDefault();
            int n = (int)System.Math.Ceiling(extent / chunk) + 1;
            queue = new List<Vector3>();
            double tol = chunk * 0.8660254;
            for (int z = -n; z < n; z++)
                for (int y = -n; y < n; y++)
                    for (int x = -n; x < n; x++)
                    {
                        var c = new Vector3((float)((x + 0.5) * chunk), (float)((y + 0.5) * chunk), (float)((z + 0.5) * chunk));
                        if (c.magnitude > extent + tol) continue;
                        var wpt = transform.TransformPoint(c);
                        if (ds.Volume.Contains(BuildAreaCollector.ToVec3(toFrame.MultiplyPoint3x4(wpt)), tol)) queue.Add(c);
                    }
            queue.Sort((a, b) => (transform.TransformPoint(b) - eye).sqrMagnitude.CompareTo((transform.TransformPoint(a) - eye).sqrMagnitude));
            Wanted = queue.Count;
            Log($"{part.partInfo.name}: {Wanted} chunk(s) of {chunk:F1} m of the rock are inside the build area");
            return true;
        }
    }
}
