using KSPShipyard.Geometry;
using HarmonyLib;
using KSP.UI.Screens;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace KSPShipyard
{
    /// <summary>Harmony patches for the design view (PLAN §6.1, §8). Each one does nothing unless a construction context is active.</summary>
    internal static class EditorPatches
    {
        internal static bool Active => ConstructionContext.Current != null;
        internal static bool ActiveInEditor => Active && HighLogic.LoadedSceneIsEditor;

        /// <summary>EditorDriver.Awake loads "VABscenery"/"SPHscenery" additively: skip it and build the empty stand-in instead.</summary>
        [HarmonyPatch(typeof(SceneManager), nameof(SceneManager.LoadScene), new[] { typeof(string), typeof(LoadSceneMode) })]
        private static class SkipScenery
        {
            private static bool Prefix(string sceneName, LoadSceneMode mode)
            {
                if (EditorHost.Hosting && mode == LoadSceneMode.Additive && (sceneName == "VABscenery" || sceneName == "SPHscenery"))
                {
                    Debug.Log($"[{ShipyardVersion.Name}] hosted editor: SKIPPED scenery scene '{sceneName}' (no building in flight)");
                    return false;
                }
                if (!Active || mode != LoadSceneMode.Additive || (sceneName != "VABscenery" && sceneName != "SPHscenery"))
                    return true;
                Debug.Log($"[{ShipyardVersion.Name}] design view: SKIPPED scenery scene '{sceneName}' (no building is loaded); creating the stand-in");
                SceneryStandIn.Create(sceneName, ConstructionContext.Current);
                return false;
            }
        }

        /// <summary>The proxy root can't be picked up (and so can't be moved, deleted or used to grab the whole craft).</summary>
        [HarmonyPatch(typeof(EditorLogic), "pickPart")]
        private static class LockRootPick
        {
            private static void Postfix(ref Part __result)
            {
                if (ActiveInEditor && __result != null && __result == EditorLogic.RootPart)
                    __result = null;
            }
        }

        [HarmonyPatch(typeof(EditorLogic), "deletePart")]
        private static class LockRootDelete
        {
            private static bool Prefix(Part part) => Allow(part);

            internal static bool Allow(Part part)
            {
                if (ActiveInEditor && part != null && part == EditorLogic.RootPart)
                {
                    Debug.Log($"[{ShipyardVersion.Name}] blocked deleting the proxy root");
                    return false;
                }
                return true;
            }
        }

        [HarmonyPatch(typeof(EditorLogic), "deletePartAndSymmetryParts")]
        private static class LockRootDeleteSym
        {
            private static bool Prefix(Part part) => LockRootDelete.Allow(part);
        }

        [HarmonyPatch(typeof(EditorReRootUtil), nameof(EditorReRootUtil.MakeRoot))]
        private static class LockReRoot
        {
            private static bool Prefix(ref bool __result)
            {
                if (!ActiveInEditor) return true;
                ScreenMessages.PostScreenMessage("The build port stays the root part in the design view.", 4f, ScreenMessageStyle.UPPER_CENTER);
                __result = false;
                return false;
            }
        }

        /// <summary>Switching VAB/SPH would load the scenery: the style is chosen per port in flight instead.</summary>
        [HarmonyPatch(typeof(EditorLogic), nameof(EditorLogic.SwitchEditor))]
        private static class BlockSwitchEditor
        {
            private static bool Prefix()
            {
                if (EditorHost.Hosting) return false;
                if (!ActiveInEditor) return true;
                ScreenMessages.PostScreenMessage("The design view style (VAB/SPH) is set on the build port in flight.", 4f, ScreenMessageStyle.UPPER_CENTER);
                return false;
            }
        }

        [HarmonyPatch(typeof(EditorLogic), "NewShip")]
        private static class BlockNew
        {
            private static bool Prefix() => !ActiveInEditor;
        }

        /// <summary>Load would replace the proxy root; merging stays allowed.</summary>
        [HarmonyPatch(typeof(EditorLogic), "ShipToLoadSelected", new[] { typeof(string), typeof(CraftBrowserDialog.LoadType) })]
        private static class BlockLoadPath
        {
            private static bool Prefix(CraftBrowserDialog.LoadType loadType) => AllowLoad(loadType);
        }

        [HarmonyPatch(typeof(EditorLogic), "ShipToLoadSelected", new[] { typeof(ConfigNode), typeof(CraftBrowserDialog.LoadType) })]
        private static class BlockLoadNode
        {
            private static bool Prefix(CraftBrowserDialog.LoadType loadType) => AllowLoad(loadType);
        }

        private static bool AllowLoad(CraftBrowserDialog.LoadType loadType)
        {
            if (!ActiveInEditor || loadType != CraftBrowserDialog.LoadType.Normal) return true;
            InputLockManager.RemoveControlLock("EditorLogic_dialog_softLock");
            EditorLogic.fetch.Unlock("EditorLogic_loadDialog");
            ScreenMessages.PostScreenMessage("Load is disabled in the design view; use Merge.", 5f, ScreenMessageStyle.UPPER_CENTER);
            return false;
        }

        /// <summary>UpdateUI re-applies button states from input locks; keep ours on top.</summary>
        [HarmonyPatch(typeof(EditorLogic), nameof(EditorLogic.UpdateUI))]
        private static class KeepButtons
        {
            private static void Postfix()
            {
                if (ActiveInEditor && ShipyardEditor.Instance != null) ShipyardEditor.Instance.ApplyButtons();
            }
        }
    }

    /// <summary>
    /// Empty objects with the names EditorDriver.Start waits for (PLAN §6.1): the crew object, the scenery root with an inactive
    /// UpgradeableInteriorScene (level 0, so the level-2 props lookup is skipped), and EditorBounds set from the build area.
    /// </summary>
    internal static class SceneryStandIn
    {
        internal const string BackgroundCameraName = "KSPShipyard background clear";

        internal static void Create(string sceneName, ConstructionContext ctx)
        {
            bool vab = sceneName == "VABscenery";
            var root = new GameObject(sceneName);
            // Into the editor scene (as the real scenery would be), so it goes away with the editor.
            if (EditorDriver.fetch != null && EditorDriver.fetch.gameObject.scene.IsValid())
                SceneManager.MoveGameObjectToScene(root, EditorDriver.fetch.gameObject.scene);
            new GameObject(vab ? "VABCrew" : "SPHCrew").transform.SetParent(root.transform, false);

            // Inactive, so OnEnable (facility lookup and interior-scene load) never runs; GetComponentInChildren(includeInactive) still finds it.
            var interior = new GameObject("KSPShipyard interior stand-in");
            interior.SetActive(false);
            interior.transform.SetParent(root.transform, false);
            var scene = interior.AddComponent<Upgradeables.UpgradeableInteriorScene>();
            scene.FacilityLevel = 0;

            var center = new GameObject("KSPShipyard scenery center");
            center.transform.SetParent(root.transform, false);
            var bounds = EditorBounds.Instance;
            bool created = bounds == null;
            if (created) bounds = root.AddComponent<EditorBounds>();
            bounds.sceneryCenter = center.transform;
            ApplyBounds(bounds, ctx);

            // Without the building nothing covers the background, and the editor's main camera doesn't clear colour: a camera
            // behind everything clears every frame from the start, so nothing leaves trails before (or after) the static scene.
            var clearGo = new GameObject(BackgroundCameraName);
            clearGo.transform.SetParent(root.transform, false);
            var clearCam = clearGo.AddComponent<Camera>();
            clearCam.clearFlags = CameraClearFlags.SolidColor;
            clearCam.backgroundColor = new Color(0.09f, 0.11f, 0.15f);
            clearCam.cullingMask = 0;
            clearCam.depth = -100;
            clearCam.useOcclusionCulling = false;

            // Light so the craft is visible without a snapshot (the static scene replaces it with the real sun).
            var lightGo = new GameObject("KSPShipyard design light");
            lightGo.transform.SetParent(root.transform, false);
            lightGo.transform.rotation = Quaternion.Euler(50f, -35f, 0f);
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.1f;
            light.color = new Color(1f, 0.97f, 0.92f);
            light.shadows = LightShadows.Soft;
            light.cullingMask = ~0;
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.32f, 0.33f, 0.36f);

            Debug.Log($"[{ShipyardVersion.Name}] stand-in scenery '{sceneName}' created (EditorBounds {(created ? "added" : "reused")}): "
                + $"constructionBounds {bounds.constructionBounds} cameraOffsetBounds {bounds.cameraOffsetBounds} "
                + $"cameraMaxDistance {bounds.cameraMaxDistance:F1} rootPartSpawnPoint {bounds.rootPartSpawnPoint}");
        }

        /// <summary>Camera and placement limits from the build area (PLAN §6.3), capped at the snapshot radius.</summary>
        internal static void ApplyBounds(EditorBounds b, ConstructionContext ctx)
        {
            var s = ShipyardConfig.Settings;
            float cap = (float)System.Math.Max(50, s.SnapshotVesselRadius);
            var l = ctx.ComputeLayout();
            var area = l.AreaBounds;
            // Symmetric about the vertical axis: EditorBounds clamps camera x/z to ±extents.
            float half = Mathf.Min(cap, Mathf.Max(Mathf.Max(Mathf.Abs(area.min.x), Mathf.Abs(area.max.x)),
                Mathf.Max(Mathf.Abs(area.min.z), Mathf.Abs(area.max.z))) + 10f);
            float top = Mathf.Min(cap, area.max.y + 10f);
            float bottom = Mathf.Max(-cap, area.min.y - 10f);
            b.constructionBounds = new Bounds(new Vector3(0, (top + bottom) / 2, 0), new Vector3(2 * half, top - bottom, 2 * half));
            b.cameraOffsetBounds = new Bounds(new Vector3(0, (area.max.y + area.min.y) / 2, 0),
                new Vector3(2 * Mathf.Min(cap, half), Mathf.Max(2f, area.size.y), 2 * Mathf.Min(cap, half)));
            float size = Mathf.Max(area.size.magnitude, 5f);
            float near = Mathf.Max(new Vector2(area.size.x, area.size.z).magnitude, Mathf.Min(area.size.y, 8f), 4f);
            b.cameraMaxDistance = Mathf.Clamp(size * 2.5f, 25f, cap);
            b.cameraMinDistance = 2f;
            b.cameraStartDistance = Mathf.Clamp(near * 1.5f, 6f, b.cameraMaxDistance);
            b.rootPartSpawnPoint = l.FramePosition;
        }
    }
}
