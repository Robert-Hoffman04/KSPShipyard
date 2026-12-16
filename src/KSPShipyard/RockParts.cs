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
                return null;
            }
        }

        /// <summary>Volumetric Asteroids (soft dependency): its module does nothing on a vessel-less part (the design view);
        ///  Its saved fields (digs file name,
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

    }
}
