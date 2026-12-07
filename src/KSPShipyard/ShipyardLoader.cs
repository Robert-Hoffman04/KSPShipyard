using HarmonyLib;
using UnityEngine;

namespace KSPShipyard
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class ShipyardLoader : MonoBehaviour
    {
        public const string HarmonyId = "KSPShipyard";
        private static bool loaded;

        private void Awake()
        {
            if (loaded)
                return;
            loaded = true;
            var version = typeof(ShipyardLoader).Assembly.GetName().Version;
            Debug.Log($"[{Geometry.ShipyardVersion.Name}] loaded v{version}");
            LogGeometrySelfTest();
            var harmony = new Harmony(HarmonyId);
            // Class by class, so one patch that doesn't apply can't stop the rest (PatchAll stops at the first failure).
            foreach (var t in AccessTools.GetTypesFromAssembly(typeof(ShipyardLoader).Assembly))
            {
                try { harmony.CreateClassProcessor(t).Patch(); }
                catch (System.Exception e) { Debug.LogError($"[{Geometry.ShipyardVersion.Name}] Harmony patch class {t.FullName} failed: {e.Message}"); }
            }
            FlightGui.Harmony = harmony;
            HostedMods.Harmony = harmony;
            ImmersiveVisualMods.Harmony = harmony;
            ImmersiveEditor.Hook();
            HostedMods.PatchScenarios();
            EditorHostPatches.EditorScope.Patch(harmony);
            EditorHostPatches.PatchAsteroidSpawner(harmony);
            try { RockParts.PatchVolumetric(harmony); } catch (System.Exception e) { Debug.LogError($"[{Geometry.ShipyardVersion.Name}] Volumetric Asteroids patch failed: {e.Message}"); }
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += EditorHost.SceneLoaded;
            // Every scene load is logged, so a run's log shows whether the VAB/SPH scenery was ever loaded.
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += (scene, mode) =>
                Debug.Log($"[{Geometry.ShipyardVersion.Name}] scene loaded: '{scene.name}' ({mode})");
        }

        // Proves the geometry library runs in KSP's Mono.
        private static void LogGeometrySelfTest()
        {
            var cube = new System.Collections.Generic.List<Geometry.Vec3>();
            for (int i = 0; i < 8; i++)
                cube.Add(new Geometry.Vec3(i & 1, (i >> 1) & 1, (i >> 2) & 1));
            var r = Geometry.OrbitalHull.Build(cube);
            if (r.Ok)
                Debug.Log($"[{Geometry.ShipyardVersion.Name}] geometry self-test: unit cube hull has "
                    + $"{((Geometry.OrbitalHull)r.Volume).Hull.FaceCount} faces, contains centre = "
                    + r.Volume.Contains(new Geometry.Vec3(0.5, 0.5, 0.5), 0));
            else
                Debug.LogError($"[{Geometry.ShipyardVersion.Name}] geometry self-test failed: {r.Message}");
        }
    }
}
