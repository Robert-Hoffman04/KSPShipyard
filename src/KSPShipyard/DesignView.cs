using KSPShipyard.Geometry;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>Entering and leaving the design view (PLAN §5, §8).</summary>
    public static class DesignView
    {
        public const string BackupSave = "shipyard-before-design";

        /// <summary>Reasons the design view can't be opened for this port now; empty when it can.</summary>
        public static List<string> PreChecks(ModuleShipyardPort port, out BuildAreaReport report)
        {
            var problems = new List<string>();
            report = null;
            if (!HighLogic.LoadedSceneIsFlight) { problems.Add("Only available in flight."); return problems; }
            var v = port.vessel;
            if (v == null || v != FlightGlobals.ActiveVessel) problems.Add("The construction craft must be the active vessel.");
            if (!port.IsPortFree(out var why)) problems.Add("The build port is not free: " + why + ".");
            var job = ShipyardScenario.Instance?.JobForPort(port.part.persistentId);
            if (job != null) problems.Add($"This port already has a {job.State.ToString().ToLowerInvariant()} construction job.");
            if (v != null)
            {
                report = BuildAreaCollector.Collect(port, ShipyardConfig.Settings);
                if (!report.Ok)
                    problems.Add("The build area is not valid" + (report.Problems.Count > 0 ? ": " + report.Problems[0] : "."));
                if (v == FlightGlobals.ActiveVessel)
                {
                    var save = FlightGlobals.ClearToSave();
                    if (save != ClearToSaveStatus.CLEAR) problems.Add("The game can't be saved right now (" + save + ").");
                }
            }
            if (TimeWarp.CurrentRate > 1f) problems.Add("Stop time warp first.");
            if (Capturing) problems.Add("The surroundings are being captured.");
            if (EditorHost.Hosting) problems.Add("The design view is already open.");
            return problems;
        }

        /// <summary>Capture the context, save, write the proxy craft and open the editor. Returns false (with messages shown) if a check fails.</summary>
        public static bool Enter(ModuleShipyardPort port)
        {
            var problems = PreChecks(port, out var report);
            if (problems.Count > 0)
            {
                foreach (var p in problems)
                    ScreenMessages.PostScreenMessage("<color=orange>Can't design here: " + p + "</color>", 6f, ScreenMessageStyle.UPPER_CENTER);
                Debug.Log($"[{ShipyardVersion.Name}] Design craft here refused: {string.Join(" | ", problems)}");
                return false;
            }
            // PLAN §8: a backup save before the design view opens. Then KSP's editor is hosted in place in flight (§3, M4a).
            GamePersistence.SaveGame(BackupSave, HighLogic.SaveFolder, SaveMode.OVERWRITE);
            Debug.Log($"[{ShipyardVersion.Name}] saved {BackupSave}; opening the hosted editor");
            return EditorHost.Open(port);
        }

        /// <summary>The M3 editor-scene round trip with a scene snapshot. No longer the entry point (M4b removes it).</summary>
        public static bool EnterEditorSceneRoundTrip(ModuleShipyardPort port)
        {
            var problems = PreChecks(port, out var report);
            if (problems.Count > 0) return false;
            var facility = port.DesignInSPH ? EditorFacility.SPH : EditorFacility.VAB;
            var ctx = ConstructionContext.Capture(port, report, ShipyardConfig.Settings, facility);
            var go = new GameObject("KSPShipyard capture");
            go.AddComponent<CaptureRunner>().StartCoroutine(CaptureThenOpen(go, port, ctx, facility));
            return true;
        }

        /// <summary>True while a snapshot is being taken (a few frames); Design craft here is refused meanwhile.</summary>
        public static bool Capturing { get; private set; }

        private class CaptureRunner : MonoBehaviour { }

        private const string CaptureLock = "KSPShipyard capture";

        private static System.Collections.IEnumerator CaptureThenOpen(GameObject runner, ModuleShipyardPort port, ConstructionContext ctx, EditorFacility facility)
        {
            Capturing = true;
            // The game is paused and input locked while the frames are rendered, so the scene stays as it was captured.
            InputLockManager.SetControlLock(ControlTypes.ALL_SHIP_CONTROLS | ControlTypes.CAMERACONTROLS | ControlTypes.UI, CaptureLock);
            bool paused = !FlightDriver.Pause;
            if (paused) FlightDriver.SetPause(true, false);
            try
            {
                var e = SceneSnapshot.Capture(port, ctx, ShipyardConfig.Settings, snap => ctx.Snapshot = snap);
                while (true)
                {
                    bool more;
                    try { more = e.MoveNext(); }
                    catch (System.Exception ex)
                    {
                        Debug.LogError($"[{ShipyardVersion.Name}] scene snapshot failed; the design view will have an empty background: {ex}");
                        break;
                    }
                    if (!more) break;
                    yield return e.Current;
                }
            }
            finally
            {
                if (paused) FlightDriver.SetPause(false, false);
                InputLockManager.RemoveControlLock(CaptureLock);
                Capturing = false;
                Object.Destroy(runner);
            }
            Open(ctx, facility);
        }

        private static void Open(ConstructionContext ctx, EditorFacility facility)
        {
            ConstructionContext.Set(ctx);

            // EditorDriver.Start reloads "persistent", so it must hold the current state; the backup is for the player.
            GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            GamePersistence.SaveGame(BackupSave, HighLogic.SaveFolder, SaveMode.OVERWRITE);
            Debug.Log($"[{ShipyardVersion.Name}] saved persistent and {BackupSave}");

            var path = WriteProxyCraft(ctx);
            Debug.Log($"[{ShipyardVersion.Name}] opening the design view ({facility}) with proxy root craft {path}");
            EditorDriver.StartAndLoadVessel(path, facility);
        }

        public static string ProxyCraftPath =>
            Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, "KSPShipyard", "proxy-root.craft");

        private static string V(Vector3 v) => string.Format(CultureInfo.InvariantCulture, "{0:R},{1:R},{2:R}", v.x, v.y, v.z);
        private static string Q(Quaternion q) => string.Format(CultureInfo.InvariantCulture, "{0:R},{1:R},{2:R},{3:R}", q.x, q.y, q.z, q.w);

        /// <summary>A one-part craft: a copy of the build port's part (same variant), already placed per PLAN §6.3.</summary>
        public static string WriteProxyCraft(ConstructionContext ctx)
        {
            var layout = ctx.ComputeLayout();
            var sb = new StringBuilder();
            sb.Append("ship = ").Append(ctx.VesselName).Append(" addition\n")
              .Append("version = ").Append(Versioning.version_major).Append('.').Append(Versioning.version_minor).Append('.').Append(Versioning.Revision).Append('\n')
              .Append("description = KSPShipyard design for ").Append(ctx.VesselName).Append('\n')
              .Append("type = ").Append(ctx.Facility == EditorFacility.SPH ? "SPH" : "VAB").Append('\n')
              .Append("size = 1,1,1\nsteamPublishedFileId = 0\npersistentId = 0\nrot = 0,0,0,1\nmissionFlag = Squad/Flags/default\nvesselType = Ship\n");
            sb.Append("PART\n{\n\tpart = ").Append(ctx.PortPartName).Append("_4294967295\n\tpartName = Part\n\tpersistentId = 0\n")
              .Append("\tpos = ").Append(V(layout.RootPosition)).Append("\n\tattPos = 0,0,0\n\tattPos0 = ").Append(V(layout.RootPosition))
              .Append("\n\trot = ").Append(Q(layout.RootRotation)).Append("\n\tattRot = 0,0,0,1\n\tattRot0 = ").Append(Q(layout.RootRotation))
              .Append("\n\tmir = 1,1,1\n\tsymMethod = Radial\n\tautostrutMode = Off\n\trigidAttachment = False\n\tistg = 0\n\tresPri = 0\n\tdstg = 0\n\tsidx = -1\n\tsqor = -1\n\tsepI = 0\n\tattm = 0\n\tmodCost = 0\n\tmodMass = 0\n\tmodSize = 0,0,0\n")
              .Append("\tEVENTS\n\t{\n\t}\n\tACTIONS\n\t{\n\t}\n\tPARTDATA\n\t{\n\t}\n");
            if (!string.IsNullOrEmpty(ctx.PortVariant))
                sb.Append("\tMODULE\n\t{\n\t\tname = ModulePartVariants\n\t\tisEnabled = True\n\t\tselectedVariant = ").Append(ctx.PortVariant).Append("\n\t}\n");
            sb.Append("}\n");
            var path = ProxyCraftPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, sb.ToString());
            return path;
        }

        /// <summary>Index of the construction vessel in the current game's flight state, or -1.</summary>
        public static int VesselIndex(uint persistentId)
        {
            var pvs = HighLogic.CurrentGame?.flightState?.protoVessels;
            if (pvs == null) return -1;
            for (int i = 0; i < pvs.Count; i++)
                if (pvs[i].persistentId == persistentId) return i;
            return -1;
        }

        /// <summary>Back to flight on the construction craft (Exit, and the last step of Begin).</summary>
        public static void ReturnToFlight(ConstructionContext ctx, string why)
        {
            int idx = VesselIndex(ctx.VesselPersistentId);
            Debug.Log($"[{ShipyardVersion.Name}] returning to flight ({why}) on vessel {ctx.VesselPersistentId} '{ctx.VesselName}', flightState index {idx}");
            ConstructionContext.Clear(why);
            if (idx < 0)
            {
                ScreenMessages.PostScreenMessage("<color=orange>The construction craft is gone from the save; returning to the Space Center.</color>", 8f, ScreenMessageStyle.UPPER_CENTER);
                HighLogic.LoadScene(GameScenes.SPACECENTER);
                return;
            }
            FlightDriver.StartAndFocusVessel("persistent", idx);
        }
    }
}
