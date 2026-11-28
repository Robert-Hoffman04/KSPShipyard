using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using KSPShipyard;
using UnityEngine;
using UnityEngine.SceneManagement;

// M4a: KSP's editor hosted in the frozen flight scene (PLAN §3, §13). Open, check the freeze and the scene, pick a part,
// close, check flight is exactly as before; five cycles.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        readonly List<string> hostLog = new List<string>();
        static readonly string[] dupMarks = { "Only one instance", "already exist", "Instance exists", "duplicate", "usurper", "Can only have one" };

        void HostLogHook(string msg, string st, LogType type)
        {
            if (msg == null || msg.StartsWith("[KSPShipyardDev]")) return;
            bool dup = dupMarks.Any(m => msg.IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0);
            if (dup || type == LogType.Exception || type == LogType.Error)
                if (hostLog.Count < 100) hostLog.Add(type + ": " + msg.Split('\n')[0] + (st != null && type == LogType.Exception ? " @ " + st.Split('\n')[0] : ""));
        }

        /// <summary>Everything the hosted editor must leave as it was (besides the render state compared separately).</summary>
        static string FlightGlobalState()
        {
            var sb = new StringBuilder();
            var fc = FlightCamera.fetch;
            sb.Append("flightcam en ").Append(fc.enabled).Append(" mode ").Append(fc.mode).Append(" parent ").Append(fc.transform.parent != null ? fc.transform.parent.name : "-")
              .Append(" lpos ").Append(fc.transform.localPosition.ToString("F3")).Append(" lrot ").Append(fc.transform.localRotation.ToString("F4"))
              .Append(" dist ").Append(fc.Distance.ToString("F2")).Append("; ");
            sb.Append("scene ").Append(HighLogic.LoadedScene).Append(" isFlight ").Append(HighLogic.LoadedSceneIsFlight).Append(" isEditor ").Append(HighLogic.LoadedSceneIsEditor)
              .Append(" unityScenes ").Append(SceneManager.sceneCount).Append(" active '").Append(SceneManager.GetActiveScene().name).Append("' roots ").Append(SceneManager.GetActiveScene().rootCount).Append("; ");
            sb.Append("EditorLogic ").Append(EditorLogic.fetch != null).Append(" EditorDriver ").Append(EditorDriver.fetch != null).Append(" EditorBounds ").Append(EditorBounds.Instance != null)
              .Append(" EditorCamera ").Append(EditorCamera.Instance != null).Append(" startup ").Append(EditorDriver.StartupBehaviour).Append(" facility ").Append(EditorDriver.editorFacility).Append("; ");
            sb.Append("locks [").Append(string.Join(", ", InputLockManager.lockStack.OrderBy(k => k.Key).Select(k => k.Key + "=0x" + k.Value.ToString("X")).ToArray())).Append("]; ");
            int listeners = FindObjectsOfType<AudioListener>().Count(l => l.enabled);
            sb.Append("listeners ").Append(listeners).Append(" cameras [").Append(string.Join(", ", Camera.allCameras.Select(c => c.name).OrderBy(n => n).ToArray())).Append("]; ");
            sb.Append("vessels ").Append(FlightGlobals.Vessels.Count).Append(" [").Append(string.Join(",", FlightGlobals.Vessels.Select(v => v == null ? "null" : v.vesselName + "/" + v.vesselType + "/" + v.persistentId).ToArray())).Append("]").Append(" vesselIds ").Append(FlightGlobals.PersistentVesselIds.Count).Append(" partIds ").Append(FlightGlobals.PersistentLoadedPartIds.Count).Append("; ");
            var v = FlightGlobals.ActiveVessel;
            sb.Append("active '").Append(v.vesselName).Append("' parts ").Append(v.parts.Count).Append(" stage ").Append(v.currentStage)
              .Append(" stages ").Append(KSP.UI.Screens.StageManager.StageCount).Append(" situation ").Append(v.situation).Append("; ");
            var ui = KSP.UI.UIMasterController.Instance;
            var canvases = ui.mainCanvas.GetComponentsInChildren<Canvas>(true).Where(c => c.transform.parent == ui.mainCanvas.transform).Select(c => c.name + (c.enabled ? "" : "(off)")).OrderBy(n => n);
            sb.Append("ui canvases [").Append(string.Join(", ", canvases.ToArray())).Append("]");
            return sb.ToString();
        }

        struct Pose { public double lat, lon, alt, srf, obt; public Vector3d rel; }

        static Pose VesselPose()
        {
            var v = FlightGlobals.ActiveVessel;
            return new Pose { lat = v.latitude, lon = v.longitude, alt = v.altitude, srf = v.srfSpeed, obt = v.obt_velocity.magnitude, rel = v.GetWorldPos3D() - v.mainBody.position };
        }

        static string Fmt(Pose p) => $"lat {p.lat:F8} lon {p.lon:F8} alt {p.alt:F3} srfSpeed {p.srf:F4} obtSpeed {p.obt:F4}";
        static bool Same(Pose a, Pose b, double tol) => Math.Abs(a.lat - b.lat) < 1e-7 && Math.Abs(a.lon - b.lon) < 1e-7 && Math.Abs(a.alt - b.alt) < tol && (a.rel - b.rel).magnitude < tol;

        IEnumerator M4a(string yardCraft, string groundCraft)
        {
            Step("M4a uncrewed launch");
            FlightDriver.StartWithNewLaunch(groundCraft, "Squad/Flags/default", "LaunchPad", new VesselCrewManifest());
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
            yield return Wait(8, "settle");
            yield return PortMenuCheck(false);

            Step("M4a construction craft");
            yield return LaunchYard(yardCraft);
            yield return PortMenuCheck(true);
            yield return WarpToDay(FlightGlobals.ActiveVessel);
            Cam(25, 0.3f, 0.9f);
            yield return Wait(6, "settle");
            HideUI(true);
            yield return null; yield return null;
            Shot("m4a-flight-before");
            yield return Wait(1, "screenshot");
            HideUI(false);

            for (int cycle = 1; cycle <= 5; cycle++)
                yield return HostCycle(cycle);

            L("M4a results:\n  " + string.Join("\n  ", m4Results.ToArray()));
        }

        /// <summary>Errors a mod logs when any editor opens, the stock VAB too (Near Future Launch Vehicles names part-category
        /// icons it doesn't ship): not the hosted editor's.</summary>
        static bool StockEditorNoise(string l) => l.Contains("Couldn't find loaded texture at path: NearFutureLaunchVehicles/Patches/CBP/icons/");

        IEnumerator HostCycle(int n)
        {
            string tag = "cycle " + n;
            Step("M4a " + tag + ": open");
            var port = Port();
            yield return Wait(1.5f, "port event refresh");
            if (!port.Events["DesignCraftHere"].active) { Check(false, tag + ": Design craft here offered"); throw new Exception("Design craft here is not offered"); }
            var game = HighLogic.CurrentGame;
            string renderBefore = FlightRenderState(), globalBefore = FlightGlobalState();
            var poseBefore = VesselPose();
            float tsBefore = Time.timeScale; bool pauseBefore = FlightDriver.Pause;
            L(tag + ": before: timeScale " + tsBefore + " pause " + pauseBefore + "; vessel " + Fmt(poseBefore));
            L(tag + ": global state before: " + globalBefore);
            hostLog.Clear();
            Application.logMessageReceived += HostLogHook;
            LogMemory(tag + " before open");

            RecordUi();
            port.DesignCraftHere();
            float t = Time.realtimeSinceStartup;
            while (!EditorHost.Ready)
            {
                if (Time.realtimeSinceStartup - t > 90) throw new TimeoutException("the hosted editor never became ready");
                yield return new WaitForSecondsRealtime(0.5f);
            }
            L(tag + ": hosted editor ready after " + (Time.realtimeSinceStartup - t).ToString("F1") + " s");
            var poseOpen = VesselPose();
            yield return Wait(3, "editor settle");
            LogMemory(tag + " open");

            // ---- freeze and scene checks ----
            Check(EditorHost.WorldFrozen, tag + ": frozen while open (timeScale " + Time.timeScale + ", pause " + FlightDriver.Pause + ")");
            Check(HighLogic.LoadedScene == GameScenes.FLIGHT && HighLogic.LoadedSceneIsFlight && !HighLogic.LoadedSceneIsEditor, tag + ": still the flight scene for everyone (LoadedScene " + HighLogic.LoadedScene + ")");
            Check(ReferenceEquals(game, HighLogic.CurrentGame), tag + ": no save reload (same Game object)");
            bool scenery = false;
            var scenes = new List<string>();
            for (int i = 0; i < SceneManager.sceneCount; i++) { var sc = SceneManager.GetSceneAt(i); scenes.Add(sc.name); if (sc.name.Contains("scenery") || sc.name.Contains("VAB") || sc.name.Contains("SPH")) scenery = true; }
            Check(!scenery && scenes.Contains("editor"), tag + ": editor scene loaded, no building scenery (scenes [" + string.Join(", ", scenes.ToArray()) + "])");
            var el = EditorLogic.fetch;
            Check(el != null && el.ship != null, tag + ": EditorLogic running (mode " + (el != null ? el.EditorConstructionMode.ToString() : "-") + ")");
            var pl = KSP.UI.Screens.EditorPartList.Instance;
            Check(pl != null && pl.gameObject.activeInHierarchy, tag + ": KSP's part list is up");
            Check(el != null && el.exitBtn != null && el.exitBtn.gameObject.activeInHierarchy, tag + ": editor toolbar is up");
            var cams = Camera.allCameras.Select(c => c.name).ToList();
            // The editor's gizmo camera (markerCam, gizmo layer only) is the one editor camera that renders, on purpose: the
            // offset/rotate gizmos need it. Exactly one of it; every other editor camera stays off.
            var editorCams = Camera.allCameras.Where(c => c.gameObject.scene.name == "editor" || (EditorCamera.Instance != null && c.transform.IsChildOf(EditorCamera.Instance.transform))).ToList();
            Check(editorCams.Count(c => c.name != "markerCam") == 0 && editorCams.Count(c => c.name == "markerCam") == 1,
                tag + ": no editor camera renders except the editor's gizmo camera markerCam (rendering [" + string.Join(", ", cams.ToArray()) + "])");
            int listeners = FindObjectsOfType<AudioListener>().Count(l => l.enabled);
            Check(listeners == 1, tag + ": one audio listener (" + listeners + ")");
            Check(FlightRenderState() == renderBefore, tag + ": flight cameras and render settings unchanged while open (visual mods see the same flight scene)");
            UiCheck(tag);
            var poseNow = VesselPose();
            L(tag + ": vessel at open " + Fmt(poseOpen) + "; 3 s later " + Fmt(poseNow));
            Check(Same(poseOpen, poseNow, 1e-4) && poseNow.srf == poseOpen.srf, tag + ": vessel did not move while open");
            Check(Same(poseBefore, poseNow, 0.02), tag + ": vessel where it was before opening");
            var ec = el != null ? el.editorCamera : null;
            if (ec != null)
            {
                port.GetFrame(out var fp, out var fr);
                L(tag + ": frame " + (EditorHost.Frame != null ? EditorHost.Frame.position.ToString() : "-") + " port " + fp + " editor cam parent " + (ec.transform.parent != null ? ec.transform.parent.name + " at " + ec.transform.parent.position : "-") + " local " + ec.transform.localPosition);
                L(tag + ": editor camera " + ec.transform.position + " -> distance to port " + (ec.transform.position - fp).magnitude.ToString("F1")
                    + " m; flight camera " + FlightCamera.fetch.transform.position + " main " + FlightCamera.fetch.mainCamera.transform.position);
                Check((FlightCamera.fetch.mainCamera.transform.position - ec.transform.position).magnitude < 0.01f, tag + ": flight view follows the editor camera");
                Check((ec.transform.position - fp).magnitude < 80f, tag + ": editor camera is around the build port");
            }
            if (n == 1 || n == 5)
            {
                Shot("m4a-" + n + "-editor");
                yield return Wait(1.5f, "screenshot");
            }
            if (n == 1)
            {
                // The editor camera orbits the port (KSP's own VABCamera, steered here as a player would with the mouse).
                var vab = EditorCamera.Instance.GetComponent<VABCamera>();
                if (vab != null && vab.enabled)
                {
                    vab.camHdg += 1.4f;
                    vab.camPitch = 0.45f;
                    yield return Wait(3, "camera orbit");
                    Shot("m4a-1-editor-orbit");
                    yield return Wait(1.5f, "screenshot");
                }
                // Pick a part from the part list, as a click on its icon does.
                var ap = PartLoader.getPartInfoByName("probeCoreOcto") ?? PartLoader.getPartInfoByName("fuelTankSmallFlat");
                el.OnPartListIconTap(ap);
                yield return Wait(2, "part picked");
                var sel = EditorLogic.SelectedPart;
                L(tag + ": picked " + ap.name + "; selected " + (sel != null ? sel.name + " at " + sel.transform.position + " active " + sel.gameObject.activeInHierarchy : "none")
                    + " mode " + el.EditorConstructionMode + " ship parts " + el.ship.parts.Count);
                Check(sel != null || el.ship.parts.Count > 0, tag + ": a part picked from the part list is taken by the editor (held " + (sel != null) + ", ship parts " + el.ship.parts.Count + ")");
                Shot("m4a-1-part-picked");
                yield return Wait(1.5f, "screenshot");
                Check(EditorHost.WorldFrozen, tag + ": still frozen after picking a part");
            }
            var hostProblems = EditorHost.Problems.Where(p => !StockEditorNoise(p)).ToList();
            Check(hostProblems.Count == 0, tag + ": no duplicate-instance, scene or exception lines while open (" + hostProblems.Count + ")");
            foreach (var p in EditorHost.Problems) L("  host problem" + (StockEditorNoise(p) ? " (the stock VAB logs it too)" : "") + ": " + p);

            // ---- close ----
            Step("M4a " + tag + ": close");
            el.exitBtn.onClick.Invoke();
            t = Time.realtimeSinceStartup;
            while (EditorHost.Hosting || LoadingCover.Up)   // 0.1.14: the loading screen goes once frames settle after closing
            {
                if (Time.realtimeSinceStartup - t > 60) throw new TimeoutException("the hosted editor did not close");
                yield return null;
            }
            var poseClosed = VesselPose();
            yield return null; yield return null;
            Application.logMessageReceived -= HostLogHook;
            string renderAfter = FlightRenderState(), globalAfter = FlightGlobalState();
            L(tag + ": after: timeScale " + Time.timeScale + " pause " + FlightDriver.Pause + "; vessel " + Fmt(poseClosed));
            L(tag + ": global state after: " + globalAfter);
            Check(Time.timeScale == tsBefore && FlightDriver.Pause == pauseBefore, tag + ": time and pause as before (timeScale " + Time.timeScale + ", pause " + FlightDriver.Pause + ")");
            Check(renderAfter == renderBefore, tag + ": flight cameras and render settings identical after closing");
            if (renderAfter != renderBefore) L(tag + ": render before: " + renderBefore + "\n   after: " + renderAfter);
            Check(globalAfter == globalBefore, tag + ": flight globals identical after closing (camera, scenes, locks, listeners, ids, staging, UI)");
            if (globalAfter != globalBefore) L(tag + ": DIFF\n   before: " + globalBefore + "\n   after:  " + globalAfter);
            Check(Same(poseBefore, poseClosed, 0.02), tag + ": vessel where it was");
            int hostLogBad = hostLog.Count(l => !StockEditorNoise(l));
            Check(hostLogBad == 0, tag + ": log clean during the cycle (" + hostLogBad + " error/duplicate line(s))");
            foreach (var l in hostLog) L("  log: " + l);
            yield return Wait(4, "flight after close");
            var poseLater = VesselPose();
            L(tag + ": 4 s after closing " + Fmt(poseLater));
            Check(Same(poseClosed, poseLater, 0.05) && poseLater.srf < 0.1, tag + ": flight carries on normally after closing (vessel at rest)");
            if (n == 1 || n == 5)
            {
                HideUI(true);
                yield return null; yield return null;
                Shot("m4a-" + n + "-after-close");
                yield return Wait(1, "screenshot");
                HideUI(false);
            }
            LogMemory(tag + " closed");
        }
    }
}
