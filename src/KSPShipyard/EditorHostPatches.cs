using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using KSPShipyard.Geometry;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace KSPShipyard
{
    /// <summary>
    /// Patches that keep everything in the additively loaded editor scene that isn't the build tool from starting or from
    /// mattering (PLAN §3, M4a). Each does nothing unless <see cref="EditorHost.Hosting"/>.
    /// </summary>
    internal static class EditorHostPatches
    {
        private static bool Hosting => EditorHost.Hosting;
        private static void Log(string s) => Debug.Log($"[{ShipyardVersion.Name}] hosted editor: {s}");

        private static void Suppress(Component c, string what)
        {
            EditorHost.Suppressed.Add(what);
            Log("suppressed " + what + " (flight already has one)");
            UnityEngine.Object.Destroy(c);
        }

        /// <summary>KSP's AddonLoader starts the addons for the scene's startup on every scene load, additive ones included:
        /// for the editor scene that would start a second Scatterer, Kopernicus, EVE, Parallax and the editor addons in flight.</summary>
        [HarmonyPatch(typeof(AddonLoader), "OnSceneLoaded")]
        private static class NoAddonsForEditorScene
        {
            private static bool Prefix(Scene scene, LoadSceneMode mode)
            {
                if (!Hosting || mode != LoadSceneMode.Additive) return true;
                Log($"AddonLoader skipped for additive scene '{scene.name}'");
                return false;
            }
        }

        /// <summary>
        /// Every SceneManager.sceneLoaded subscriber would react to the editor scene as if the game had changed scene: KSP's
        /// AddonLoader (starts a second Scatterer, Kopernicus, EVE...), FlightCamera (turns the flight cameras off), Parallax
        /// (disables its terrain on every body), PlanetariumCamera, UIMasterController and others. While hosting, an additive
        /// load notifies only the host.
        /// </summary>
        [HarmonyPatch(typeof(SceneManager), "Internal_SceneLoaded")]
        private static class MuteSceneLoaded
        {
            private static bool Prefix(Scene scene, LoadSceneMode mode)
            {
                if (!Hosting || mode != LoadSceneMode.Additive) return true;
                Log($"scene '{scene.name}' loaded additively: other sceneLoaded listeners not notified");
                EditorHost.SceneLoaded(scene, mode);
                return false;
            }
        }

        /// <summary>EditorDriver.Awake switches RenderSettings to the building's custom reflection mode: flight's stays.</summary>
        [HarmonyPatch(typeof(EditorDriver), "Awake")]
        private static class DriverAwake
        {
            private static void Prefix(out UnityEngine.Rendering.DefaultReflectionMode __state) => __state = RenderSettings.defaultReflectionMode;

            private static void Postfix(UnityEngine.Rendering.DefaultReflectionMode __state)
            {
                if (!Hosting) return;
                RenderSettings.defaultReflectionMode = __state;
                Log("EditorDriver.Awake ran (scenery load skipped, reflection mode kept at " + __state + ")");
            }
        }

        /// <summary>EditorDriver.Start reloads "persistent", sets up launch sites, waits for the building and sets its reflection.
        /// None of that is the build tool: only the facility's symmetry and part orientation are applied.</summary>
        [HarmonyPatch(typeof(EditorDriver), "Start")]
        private static class DriverStart
        {
            private static bool Prefix(ref IEnumerator __result)
            {
                if (!Hosting) return true;
                var el = EditorLogic.fetch;
                if (el != null)
                {
                    bool sph = EditorDriver.editorFacility == EditorFacility.SPH;
                    el.symmetryMethod = sph ? SymmetryMethod.Mirror : SymmetryMethod.Radial;
                    el.vesselRotation = sph ? Quaternion.Euler(90f, 0f, 0f) : Quaternion.identity;
                }
                Log("EditorDriver.Start skipped (no save reload, no launch-site setup, no scenery wait)");
                __result = Empty();
                return false;
            }

            private static IEnumerator Empty() { yield break; }
        }

        /// <summary>Calls to Time.timeScale's setter in EditorLogic.Start go through the freeze guard.</summary>
        [HarmonyPatch]
        private static class LogicStartTimeScale
        {
            private static MethodBase TargetMethod() => AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(EditorLogic), "Start"));

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
            {
                var setter = AccessTools.PropertySetter(typeof(Time), nameof(Time.timeScale));
                var guard = AccessTools.PropertySetter(typeof(EditorHost), nameof(EditorHost.SetTimeScaleGuard));
                foreach (var ci in code)
                {
                    if (ci.Calls(setter)) ci.operand = guard;
                    yield return ci;
                }
            }
        }

        /// <summary>The editor animates with Time.deltaTime, which is 0 while frozen: these methods use unscaled time while hosted.</summary>
        internal static void PatchDeltaTime(Harmony harmony)
        {
            var getter = AccessTools.PropertyGetter(typeof(Time), nameof(Time.deltaTime));
            var tr = new HarmonyMethod(typeof(EditorHostPatches), nameof(DeltaTimeTranspiler));
            var names = new List<string>();
            foreach (var t in new[] { typeof(EditorLogic), typeof(VABCamera), typeof(SPHCamera) })
                foreach (var m in AccessTools.GetDeclaredMethods(t))
                {
                    if (m.IsAbstract || m.ContainsGenericParameters || m.GetMethodBody() == null) continue;
                    List<CodeInstruction> body;
                    try { body = PatchProcessor.GetOriginalInstructions(m); }
                    catch { continue; }
                    if (!body.Any(ci => ci.Calls(getter))) continue;
                    harmony.Patch(m, transpiler: tr);
                    names.Add(t.Name + "." + m.Name);
                }
            Debug.Log($"[{ShipyardVersion.Name}] hosted editor: unscaled time while hosted in {string.Join(", ", names.ToArray())}");
        }

        private static IEnumerable<CodeInstruction> DeltaTimeTranspiler(IEnumerable<CodeInstruction> code)
        {
            var getter = AccessTools.PropertyGetter(typeof(Time), nameof(Time.deltaTime));
            var ours = AccessTools.PropertyGetter(typeof(EditorHost), nameof(EditorHost.DeltaTime));
            foreach (var ci in code)
            {
                if (ci.Calls(getter)) ci.operand = ours;
                yield return ci;
            }
        }

        /// <summary>
        /// VABCamera/SPHCamera work in "editor space" (up = +Y, around the origin). While hosted their pivot is kept in editor
        /// space for the duration of UpdateCamera and placed in the world through the port frame afterwards.
        /// </summary>
        private static class CameraFrame
        {
            internal static readonly AccessTools.FieldRef<VABCamera, GameObject> vabPivot = AccessTools.FieldRefAccess<VABCamera, GameObject>("pivot");
            internal static readonly AccessTools.FieldRef<SPHCamera, GameObject> sphPivot = AccessTools.FieldRefAccess<SPHCamera, GameObject>("pivot");

            internal static void Before(GameObject pivot)
            {
                if (!Hosting || pivot == null || EditorHost.Frame == null) return;
                var t = pivot.transform;
                t.SetPositionAndRotation(EditorHost.ToEditor(t.position), EditorHost.ToEditor(t.rotation));
            }

            internal static void After(GameObject pivot)
            {
                if (!Hosting || pivot == null || EditorHost.Frame == null) return;
                var t = pivot.transform;
                t.SetPositionAndRotation(EditorHost.ToWorld(t.position), EditorHost.ToWorld(t.rotation));
            }
        }

        [HarmonyPatch(typeof(VABCamera), "UpdateCamera")]
        private static class VabFrame
        {
            private static void Prefix(VABCamera __instance) => CameraFrame.Before(CameraFrame.vabPivot(__instance));
            private static void Postfix(VABCamera __instance) => CameraFrame.After(CameraFrame.vabPivot(__instance));
        }

        [HarmonyPatch(typeof(SPHCamera), "Update")]  // SPHCamera updates its pivot inline in Update
        private static class SphFrame
        {
            private static void Prefix(SPHCamera __instance) => CameraFrame.Before(CameraFrame.sphPivot(__instance));
            private static void Postfix(SPHCamera __instance) => CameraFrame.After(CameraFrame.sphPivot(__instance));
        }

        // ---- duplicate singletons from the editor scene: flight already has them ----

        [HarmonyPatch(typeof(KSP.UI.Screens.StageManager), "Awake")]
        private static class DupStageManager
        {
            private static bool Prefix(KSP.UI.Screens.StageManager __instance)
            {
                if (!Hosting || KSP.UI.Screens.StageManager.Instance == null || KSP.UI.Screens.StageManager.Instance == __instance) return true;
                Suppress(__instance, "StageManager");
                return false;
            }
        }

        [HarmonyPatch(typeof(Expansions.Serenity.RoboticControllerManager), "Awake")]
        private static class DupRoboticControllerManager
        {
            private static bool Prefix(Expansions.Serenity.RoboticControllerManager __instance)
            {
                if (!Hosting || Expansions.Serenity.RoboticControllerManager.Instance == null || Expansions.Serenity.RoboticControllerManager.Instance == __instance) return true;
                Suppress(__instance, "RoboticControllerManager");
                return false;
            }
        }

        [HarmonyPatch(typeof(UIPartActionControllerInventory), "Awake")]
        private static class DupPawInventory
        {
            private static bool Prefix(UIPartActionControllerInventory __instance)
            {
                if (!Hosting || UIPartActionControllerInventory.Instance == null || UIPartActionControllerInventory.Instance == __instance) return true;
                Suppress(__instance, "UIPartActionControllerInventory");
                return false;
            }
        }

        [HarmonyPatch(typeof(UIPartActionControllerSpawner), "Start")]
        private static class DupPawController
        {
            private static bool Prefix(UIPartActionControllerSpawner __instance)
            {
                if (!Hosting || UIPartActionController.Instance == null) return true;
                Suppress(__instance, "UIPartActionController (spawner)");
                return false;
            }
        }

        /// <summary>The flight StageManager listens to editor events too: while hosted they must not touch flight staging.</summary>
        [HarmonyPatch]
        private static class FlightStagingIgnoresEditor
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                foreach (var n in new[] { "OnEditorStarted", "OnEditorPodSelected", "OnEditorPartPicked", "OnEditorPartPlaced", "OnEditorPodDeleted",
                    "OnEditorPartDeleted", "OnEditorRestoreState", "OnEditorLoad" })
                {
                    var m = AccessTools.Method(typeof(KSP.UI.Screens.StageManager), n);
                    if (m != null) yield return m;
                }
            }

            private static bool Prefix() => !Hosting;
        }

        /// <summary>Nothing but closing may unpause while hosted (the pause menu, a mod, ...).</summary>
        [HarmonyPatch(typeof(FlightDriver), nameof(FlightDriver.SetPause))]
        private static class KeepPaused
        {
            private static bool Prefix(bool pauseState)
            {
                if (!Hosting || EditorHost.Restoring || pauseState) return true;
                Debug.LogWarning($"[{ShipyardVersion.Name}] hosted editor: blocked FlightDriver.SetPause(false) while the editor is open");
                return false;
            }
        }

        /// <summary>A save reload while hosted would replace the game under flight (the spike's failure).</summary>
        [HarmonyPatch(typeof(GamePersistence), nameof(GamePersistence.LoadGame), new[] { typeof(string), typeof(string), typeof(bool), typeof(bool) })]
        private static class NoLoadGame
        {
            private static bool Prefix(string filename, ref Game __result)
            {
                if (!Hosting) return true;
                Debug.LogWarning($"[{ShipyardVersion.Name}] hosted editor: blocked GamePersistence.LoadGame('{filename}') while the editor is open");
                __result = null;
                return false;
            }
        }
    }
}
