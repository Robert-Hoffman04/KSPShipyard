using System.Collections;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>
    /// PLAN §15 spike (always-immersive VAB/SPH): clicking the VAB or SPH at the Space Center starts the flight scene at the
    /// facility's launch site instead of loading the building, and hosts the editor on top of the frozen world.
    ///
    /// The flight scene can't start without a vessel (FlightDriver.Start returns to the Space Center when the flight state has
    /// none, and the camera, PQS target and FloatingOrigin all follow the active vessel). So the entry launches a one-part
    /// hidden <b>anchor</b> vessel through the stock launch path (FlightDriver.StartWithNewLaunch: launch-site lookup, spawn
    /// point, PreLaunchState backup), hides its renderers, and opens the existing hosted editor on it. Exit removes the anchor
    /// and returns to the Space Center.
    ///
    /// Prototype only: the editor still runs in port mode on the anchor (the anchor is a docking port, so it has
    /// ModuleShipyardPort); the free-standing mode, launch providers and site switching are later milestones.
    /// Off unless <see cref="Enabled"/> is set (KSPSHIPYARD_SETTINGS alwaysImmersive = true), so the stock VAB keeps working.
    /// </summary>
    public static class ImmersiveEditor
    {
        public const string AnchorName = "KSPShipyard immersive anchor";
        /// <summary>The anchor's one part: a stock docking port (it gets ModuleShipyardPort from the mod's patch).</summary>
        public const string AnchorPart = "dockingPort2";

        private static bool? enabled;
        public static bool Enabled
        {
            get
            {
                if (enabled == null)
                {
                    bool on = false;
                    var nodes = GameDatabase.Instance?.GetConfigNodes(ShipyardConfig.NodeName);
                    if (nodes != null && nodes.Length > 0) bool.TryParse(nodes[0].GetValue("alwaysImmersive"), out on);
                    enabled = on;
                }
                return enabled.Value;
            }
            set { enabled = value; }
        }

        /// <summary>Set from the VAB/SPH click until the anchor flight scene has the editor open.</summary>
        public static EditorFacility? Pending { get; private set; }
        /// <summary>The editor is open on an anchor (Exit returns to the Space Center).</summary>
        public static bool Active { get; private set; }
        public static string SiteName { get; private set; }

        private static void Log(string s) => Debug.Log($"[{ShipyardVersion.Name}] immersive: {s}");

        /// <summary>Stock default site per facility (EditorDriver sets the same when the editor starts with no selection).</summary>
        public static string DefaultSite(EditorFacility f) => f == EditorFacility.SPH ? "Runway" : "LaunchPad";

        public static void Enter(EditorFacility facility)
        {
            string site = DefaultSite(facility);
            string path = WriteAnchorCraft(facility);
            Pending = facility;
            SiteName = site;
            Log($"{facility} clicked: starting flight at '{site}' with the anchor craft instead of loading the building");
            FlightDriver.StartWithNewLaunch(path, HighLogic.CurrentGame.flagURL, site, new VesselCrewManifest());
        }

        private static string WriteAnchorCraft(EditorFacility facility)
        {
            var path = Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, "KSPShipyard", "immersive-anchor.craft");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path,
                "ship = " + AnchorName + "\nversion = 1.12.5\ndescription = \ntype = " + (facility == EditorFacility.SPH ? "SPH" : "VAB") + "\n"
                + "size = 1,1,1\nsteamPublishedFileId = 0\npersistentId = 0\nrot = 0,0,0,1\nmissionFlag = Squad/Flags/default\nvesselType = Ship\n"
                + "PART\n{\n\tpart = " + AnchorPart + "_4294967295\n\tpartName = Part\n\tpersistentId = 0\n"
                + "\tpos = 0,0,0\n\tattPos = 0,0,0\n\tattPos0 = 0,0,0\n\trot = 0,0,0,1\n\tattRot = 0,0,0,1\n\tattRot0 = 0,0,0,1\n"
                + "\tmir = 1,1,1\n\tsymMethod = Radial\n\tautostrutMode = Off\n\trigidAttachment = False\n\tistg = 0\n\tresPri = 0\n\tdstg = 0\n\tsidx = -1\n\tsqor = -1\n\tsepI = 0\n\tattm = 0\n\tmodCost = 0\n\tmodMass = 0\n\tmodSize = 0,0,0\n"
                + "\tEVENTS\n\t{\n\t}\n\tACTIONS\n\t{\n\t}\n\tPARTDATA\n\t{\n\t}\n}\n");
            return path;
        }

        internal static bool IsAnchor(Vessel v) => v != null && v.vesselName == AnchorName;

        /// <summary>Hides the anchor's own model. Only renderers of the part's models go: visual mods hang their own renderers on the
        /// active vessel (Deferred's forward-compatibility quad, EVE's screen-space shadow caster), and turning those off broke the
        /// whole scene's rendering (Scatterer's scattering became a flat grey wash, the sky blew out).</summary>
        internal static void Hide(Vessel v)
        {
            int n = 0, kept = 0;
            foreach (var p in v.parts)
            {
                var model = new HashSet<Renderer>(p.FindModelComponents<Renderer>());
                foreach (var r in p.GetComponentsInChildren<Renderer>(true))
                {
                    if (!r.enabled) continue;
                    if (model.Contains(r) && !IsVisualModRenderer(r)) { r.enabled = false; n++; } else kept++;
                }
            }
            Log($"anchor '{v.vesselName}' hidden ({n} model renderer(s), {kept} visual-mod renderer(s) left on) at {v.mainBody.bodyName} lat {v.latitude:F4} lon {v.longitude:F4} alt {v.altitude:F1}, landedAt '{v.landedAt}'");
        }

        private static bool IsVisualModRenderer(Renderer r)
        {
            var sh = r.sharedMaterial != null && r.sharedMaterial.shader != null ? r.sharedMaterial.shader.name : "";
            return !sh.StartsWith("KSP/") && !sh.StartsWith("Standard") && !sh.StartsWith("Legacy");
        }

        internal static void Opened(Vessel v)
        {
            Pending = null; Active = true;
            // The anchor is a fresh uncommanded launch: its no-control lock and the launch's PhysicsEase lock hold
            // ALL_SHIP_CONTROLS, which includes every EDITOR_* bit, so the editor's Exit/Launch buttons were not interactable
            // (they never clear while the world is frozen). The anchor never flies, so both go.
            foreach (var id in new[] { "vessel_noControl_" + v.id, "PhysicsEase" })
                if (InputLockManager.lockStack.ContainsKey(id)) { InputLockManager.RemoveControlLock(id); Log($"input lock '{id}' cleared (it blocks the editor's buttons)"); }
            controlLockSet?.SetValue(v, false);
        }

        private static readonly System.Reflection.FieldInfo controlLockSet = AccessTools.Field(typeof(Vessel), "controlLockSet");

        /// <summary>The opening view: like the stock VAB/SPH looking out at the site, from the Space Center's side of the site,
        /// raised above the pad/runway structures, with the site, the KSC and the sky in view.</summary>
        internal static EditorHost.CameraPose? SitePose()
        {
            if (!Active && Pending == null) return null;
            float hdg = 0f;
            var ksc = SpaceCenter.Instance != null ? SpaceCenter.Instance.transform.position : Vector3.zero;
            var toKsc = EditorHost.ToEditor(ksc);
            var flat = new Vector2(toKsc.x, toKsc.z);
            // Camera on the KSC side looking away from it (heading is the view direction).
            if (flat.sqrMagnitude > 1f) hdg = Mathf.Atan2(-flat.x, -flat.y);
            bool sph = Pending == EditorFacility.SPH || EditorHost.Facility == EditorFacility.SPH;
            return new EditorHost.CameraPose { PivotHeight = sph ? 8f : 15f, Distance = sph ? 70f : 60f, Heading = hdg, Pitch = 12f * Mathf.Deg2Rad };
        }

        /// <summary>Exit: close the editor, remove the anchor, back to the Space Center.</summary>
        internal static void Exit()
        {
            Log("Exit: closing the editor, removing the anchor, back to the Space Center");
            EditorHost.Close("immersive Exit", () =>
            {
                Active = false;
                EditorHost.InitialCameraPose = null;
                var v = FlightGlobals.ActiveVessel;
                if (IsAnchor(v))
                {
                    var id = v.id;
                    v.Die();
                    // Unfrozen for the close, the uncommanded anchor set its no-control lock again; it outlived the vessel into
                    // the Space Center and its KSC_FACILITIES bit made the buildings ignore clicks (the SPH click after a VAB Exit).
                    foreach (var lockId in new[] { "vessel_noControl_" + id, "PhysicsEase" })
                        if (InputLockManager.lockStack.ContainsKey(lockId)) { InputLockManager.RemoveControlLock(lockId); Log($"input lock '{lockId}' cleared on Exit"); }
                }
                GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
                HighLogic.LoadScene(GameScenes.SPACECENTER);
            });
        }

        // ---------------------------------------------------------------- patches

        /// <summary>The VAB/SPH buildings call EditorDriver.StartEditor(facility); immersive mode goes to flight instead.</summary>
        [HarmonyPatch(typeof(EditorDriver), nameof(EditorDriver.StartEditor))]
        private static class StartEditorPatch
        {
            private static bool Prefix(EditorFacility facility)
            {
                if (!Enabled || HighLogic.LoadedScene != GameScenes.SPACECENTER) return true;
                Enter(facility);
                return false;
            }
        }

        /// <summary>A stock launch recovers the vessels on the site; entering the editor must not, so the anchor launch skips it.</summary>
        [HarmonyPatch(typeof(ShipConstruction), nameof(ShipConstruction.FindVesselsLandedAt), new[] { typeof(FlightState), typeof(string) })]
        private static class KeepSiteVesselsPatch
        {
            private static void Postfix(ref List<ProtoVessel> __result)
            {
                if (Pending != null && __result != null && __result.Count > 0)
                {
                    Log($"kept {__result.Count} vessel(s) on the site (no recovery for the anchor launch)");
                    __result = new List<ProtoVessel>();
                }
            }
        }

        [HarmonyPatch(typeof(DesignSession), nameof(DesignSession.Exit))]
        private static class ExitPatch
        {
            private static bool Prefix()
            {
                if (!Active) return true;
                Exit();
                return false;
            }
        }
    }

    /// <summary>In the anchor flight scene: hide the anchor at once, then open the hosted editor on it once it is loaded.</summary>
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class ImmersiveEditorFlight : MonoBehaviour
    {
        public static float SettleSeconds = 6f;
        private IEnumerator Start()
        {
            if (ImmersiveEditor.Pending == null) yield break;
            var facility = ImmersiveEditor.Pending.Value;
            float t0 = Time.realtimeSinceStartup;
            Vessel v = null;
            bool hidden = false;
            while (Time.realtimeSinceStartup - t0 < 60)
            {
                v = FlightGlobals.ActiveVessel;
                if (ImmersiveEditor.IsAnchor(v) && v.parts.Count > 0 && !hidden) { ImmersiveEditor.Hide(v); hidden = true; }
                if (hidden && FlightGlobals.ready && v.loaded && !v.packed) break;
                yield return null;
            }
            if (!hidden || v == null || v.packed)
            {
                Debug.LogError($"[{ShipyardVersion.Name}] immersive: the anchor vessel never became ready");
                yield break;
            }
            // Let the fresh flight scene's terrain and textures come in before freezing. (The grey wash once blamed on this was
            // Hide() switching off visual-mod renderers on the vessel: see ImmersiveEditor.Hide.)
            float settle = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - settle < SettleSeconds) yield return null;
            ImmersiveEditor.Hide(v);   // parts may have re-enabled renderers on start
            var port = v.FindPartModuleImplementing<ModuleShipyardPort>();
            if (port == null) { Debug.LogError($"[{ShipyardVersion.Name}] immersive: the anchor has no ModuleShipyardPort"); yield break; }
            port.designInSPH = facility == EditorFacility.SPH;
            Debug.Log($"[{ShipyardVersion.Name}] immersive: opening the hosted editor ({facility}) on the anchor after {Time.realtimeSinceStartup - t0:F1} s");
            EditorHost.InitialCameraPose = ImmersiveEditor.SitePose;
            if (EditorHost.Open(port)) ImmersiveEditor.Opened(v);
        }
    }
}
