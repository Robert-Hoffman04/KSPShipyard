using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using KSPShipyard;
using UnityEngine;

// Flag "shipyard-dev-wasd": always-immersive editor with WasdEditorCameraContinued installed. A copy of saves/ManualTest
// (never the original). VAB at the LaunchPad, then the dock; the editor switch to the SPH (Runway), then the Minimus pad.
// At each place: WASD/QE held and right-mouse look with real OS input, the WASD <-> stock camera toggle (key 5).
// Alignment probe: at the editor camera's render, the flight camera (rendered just before it) must have the pose the
// editor camera has now (spawn frame * (editor pose - floor)) and the same fov and lens shift.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        const string WdSave = "shipyard-dev-wasd";
        Vector3 wdFlightPos; Quaternion wdFlightRot; float wdFlightFov, wdFlightShift; bool wdHaveFlight;
        int wdEditorRenders; float wdMaxPos, wdMaxAng, wdMaxFov, wdMaxShift; int wdSamples;
        ImmersiveEditorWorld wdWorld;
        static readonly FieldInfo WdSpawn = typeof(ImmersiveEditorWorld).GetField("spawn", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly FieldInfo WdFloor = typeof(ImmersiveEditorWorld).GetField("floor", BindingFlags.Instance | BindingFlags.NonPublic);

        void WdPreCull(Camera c)
        {
            if (HighLogic.LoadedScene != GameScenes.EDITOR || FlightCamera.fetch == null || EditorCamera.Instance == null) return;
            var ec = EditorCamera.Instance.cam;
            var fc = FlightCamera.fetch.cameras;
            if (System.Array.IndexOf(fc, c) >= 0)
            {
                wdFlightPos = FlightCamera.fetch.transform.position; wdFlightRot = FlightCamera.fetch.transform.rotation;
                wdFlightFov = c.fieldOfView; wdFlightShift = c.projectionMatrix.m02; wdHaveFlight = true;
            }
            else if (c == ec) wdEditorRenders++;
            if (c == ec && wdHaveFlight && !ImmersiveEditor.HoldingLoadingScreen)
            {
                wdHaveFlight = false;
                if (wdWorld == null) wdWorld = Object.FindObjectOfType<ImmersiveEditorWorld>();
                var sp = wdWorld != null ? WdSpawn.GetValue(wdWorld) as Transform : null;
                if (sp == null) return;
                var floor = (Vector3)WdFloor.GetValue(wdWorld);
                var p = sp.position + sp.rotation * (ec.transform.position - floor);
                var r = sp.rotation * ec.transform.rotation;
                wdMaxPos = Mathf.Max(wdMaxPos, (p - wdFlightPos).magnitude);
                wdMaxAng = Mathf.Max(wdMaxAng, Quaternion.Angle(r, wdFlightRot));
                wdMaxFov = Mathf.Max(wdMaxFov, Mathf.Abs(ec.fieldOfView - wdFlightFov));
                wdMaxShift = Mathf.Max(wdMaxShift, Mathf.Abs(ec.projectionMatrix.m02 - wdFlightShift));
                wdSamples++;
            }
        }

        static string WdFlightCams() => FlightCamera.fetch == null ? "none" : string.Join("/", FlightCamera.fetch.cameras.Select(x => x.name + (x.enabled ? "" : "(off)")).ToArray());
        void WdReset() { wdEditorRenders = 0; wdMaxPos = wdMaxAng = wdMaxFov = wdMaxShift = 0; wdSamples = 0; }

        void WdReport(string M, string what)
        {
            L($"{M}: {what}: {wdSamples} frames ({wdEditorRenders} editor renders, hold {ImmersiveEditor.HoldingLoadingScreen}, flight cams {WdFlightCams()}), world vs parts max {wdMaxPos:F3} m / {wdMaxAng:F3} deg, fov diff {wdMaxFov:F3}, lens shift diff {wdMaxShift:F4}");
            Check(wdSamples > 10 && wdMaxPos < 0.05f && wdMaxAng < 0.05f && wdMaxFov < 0.01f && wdMaxShift < 0.001f, M + ": world lined up with the parts during " + what);
        }

        static MonoBehaviour WdBehaviour() => Object.FindObjectsOfType<MonoBehaviour>().FirstOrDefault(b => b.GetType().FullName == "WasdEditorCamera.WasdEditorCameraBehaviour");
        static bool WdOn() { var b = WdBehaviour(); var f = b?.GetType().GetField("cameraEnabled", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Public); return f != null && (bool)f.GetValue(f.IsStatic ? null : b); }
        static string WdCamState()
        {
            var ec = EditorCamera.Instance;
            var vab = ec?.GetComponent<VABCamera>(); var sph = ec?.GetComponent<SPHCamera>();
            var c = ec?.cam; var eb = EditorBounds.Instance;
            return $"wasd {(WdBehaviour() != null ? (WdOn() ? "on" : "off") : "absent")}, VABCamera {(vab != null && vab.enabled)}, SPHCamera {(sph != null && sph.enabled)}, cam '{c?.name}' pos {c?.transform.position:F2} fwd {(c != null ? c.transform.forward : Vector3.zero):F2} fov {c?.fieldOfView:F1} clip {c?.nearClipPlane:G4}..{c?.farClipPlane:G4}"
                + (eb != null ? $", construction bounds {eb.constructionBounds.min:F1}..{eb.constructionBounds.max:F1}, cam offset bounds ext {eb.cameraOffsetBounds.extents:F1}, cam distance {eb.cameraMinDistance:F1}..{eb.cameraMaxDistance:F1}" : "");
        }

        IEnumerator WdHold(byte vk, float seconds)
        {
            keybd_event(vk, 0, 0, System.UIntPtr.Zero);
            for (float t = Time.realtimeSinceStartup; Time.realtimeSinceStartup - t < seconds;) yield return null;
            keybd_event(vk, 0, 2, System.UIntPtr.Zero);
            for (int i = 0; i < 4; i++) yield return null;
        }

        /// <summary>Real input: W, D, E, S, A, Q held in turn, then a right-button mouse drag (WASD's look). Shot mid-move.</summary>
        IEnumerator WdMove(string M, string tag)
        {
            MoveCursor(new Vector2(Screen.width * 0.6f, Screen.height * 0.5f));
            yield return Wait(1, "cursor");
            var p0 = EditorCamera.Instance.cam.transform.position; var r0 = EditorCamera.Instance.cam.transform.rotation;
            WdReset();
            keybd_event((byte)'W', 0, 0, System.UIntPtr.Zero);
            for (float t = Time.realtimeSinceStartup; Time.realtimeSinceStartup - t < 0.6f;) yield return null;
            Shot("wd-" + tag + "-moving");
            yield return null;
            for (float t = Time.realtimeSinceStartup; Time.realtimeSinceStartup - t < 0.5f;) yield return null;
            keybd_event((byte)'W', 0, 2, System.UIntPtr.Zero);
            foreach (var k in new[] { 'D', 'E', 'S', 'A', 'Q' }) yield return WdHold((byte)k, 0.5f);
            var p1 = EditorCamera.Instance.cam.transform.position;
            WdReport(M, tag + " WASD/QE");
            WdReset();
            Button(0x0008);   // right down
            for (int i = 0; i < 40; i++) { mouse_event(0x1, 6, (uint)(i < 20 ? 2 : -2), 0, System.UIntPtr.Zero); yield return null; }
            Shot("wd-" + tag + "-looking");
            for (int i = 0; i < 5; i++) yield return null;
            Button(0x0010);   // right up
            yield return Wait(1, "settle");
            var r1 = EditorCamera.Instance.cam.transform.rotation;
            WdReport(M, tag + " mouse look");
            L($"{M}: {tag}: camera moved {(p1 - p0).magnitude:F2} m by keys, turned {Quaternion.Angle(r0, r1):F1} deg by mouse; {WdCamState()}");
            Check((p1 - p0).magnitude > 0.5f, M + ": " + tag + ": WASD keys moved the camera");
            Check(Quaternion.Angle(r0, r1) > 2f, M + ": " + tag + ": right-drag turned the camera");
            Shot("wd-" + tag + "-after");
            yield return Wait(1, "shot");
        }

        /// <summary>Key 5 (WASD's switchMode): to the stock camera, the stock camera orbited with a right drag, back to WASD.</summary>
        IEnumerator WdToggle(string M, string tag)
        {
            bool before = WdOn();
            yield return OsKey(KeyCode.Alpha5);
            yield return Wait(1, "toggle");
            L($"{M}: {tag}: after key 5: {WdCamState()}");
            Check(before && !WdOn(), M + ": " + tag + ": key 5 switched to the stock camera");
            WdReset();
            MoveCursor(new Vector2(Screen.width * 0.6f, Screen.height * 0.5f));
            Button(0x0008);
            for (int i = 0; i < 30; i++) { mouse_event(0x1, 8, 0, 0, System.UIntPtr.Zero); yield return null; }
            Button(0x0010);
            yield return Wait(1, "orbit");
            WdReport(M, tag + " stock camera orbit");
            Shot("wd-" + tag + "-stock");
            yield return Wait(1, "shot");
            yield return OsKey(KeyCode.Alpha5);
            yield return Wait(1, "toggle back");
            L($"{M}: {tag}: after key 5 again: {WdCamState()}");
            Check(WdOn(), M + ": " + tag + ": key 5 switched back to the WASD camera");
            WdReset();
            yield return Wait(1, "steady");
            WdReport(M, tag + " back on WASD");
            Shot("wd-" + tag + "-wasd-again");
            yield return Wait(1, "shot");
        }

        IEnumerator WdSwitchEditor(string M, EditorFacility to)
        {
            var btn = EditorLogic.fetch.switchEditorBtn;
            yield return OsClick(ScreenCenter(btn.gameObject), false);
            bool held = false;
            float t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < 30)
            {
                yield return null;
                held |= ImmersiveEditor.HoldingLoadingScreen;
                if (EditorDriver.editorFacility == to && !ImmersiveEditor.HoldingLoadingScreen && Time.realtimeSinceStartup - t0 > 2 && EditorLogic.fetch.launchSiteName == ImmersiveEditor.SiteName) break;
            }
            Check(EditorDriver.editorFacility == to && ImmersiveEditor.Active, M + ": switch editor to " + to + " (world site '" + ImmersiveEditor.SiteName + "')");
            Check(held, M + ": loading screen held during the switch to " + to);
            yield return Wait(4, "terrain");
            L($"{M}: in {to}: {WdCamState()}");
        }

        IEnumerator Wasd()
        {
            const string M = "WD";
            yield return new WaitForSeconds(5);
            string root = KSPUtil.ApplicationRootPath, src = Path.Combine(root, "saves/ManualTest"), dst = Path.Combine(root, "saves/" + WdSave);
            if (Directory.Exists(dst)) Directory.Delete(dst, true);
            foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories)) { var d = Path.Combine(dst, f.Substring(src.Length + 1)); Directory.CreateDirectory(Path.GetDirectoryName(d)); File.Copy(f, d); }
            var g = GamePersistence.LoadGame("persistent", WdSave, true, false);
            HighLogic.SaveFolder = WdSave;
            HighLogic.CurrentGame = g;
            // ClickThroughBlocker's one-time focus-model popup (IMGUI, holds an input lock until answered) is a per-game
            // setting: answered "no popup" in this copy, as a player would once.
            var ctbType = System.AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("ClickThroughFix.CTB")).FirstOrDefault(t => t != null);
            if (ctbType != null)
            {
                var node = typeof(GameParameters).GetMethods().First(m => m.Name == "CustomParams" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0).MakeGenericMethod(ctbType).Invoke(g.Parameters, null);
                ctbType.GetField("showPopup").SetValue(node, false);
                L(M + ": ClickThroughBlocker popup off in the save copy");
            }
            g.Start();
            yield return StWaitScene(GameScenes.SPACECENTER, "start");
            if (aiTimedOut) yield break;
            ImmersiveEditor.Enabled = true;
            stockEditorVisit = true;
            Camera.onPreCull += WdPreCull;
            yield return Wait(3, "ksc");
            // ToolbarController's first-start intro (IMGUI, blocks clicks): its "Hide this window at startup" button, real click.
            Shot("wd-ksc-intro");
            yield return Wait(1, "shot");
            yield return OsClick(new Vector2(Screen.width * 1830f / 2560f, Screen.height * (1600f - 1383f) / 1600f), false);
            yield return Wait(2, "intro closed");
            Shot("wd-ksc-after-intro");
            yield return Wait(1, "shot");
            var sites = CraftSites.All();
            var dock = sites.FirstOrDefault(s => s.Display.StartsWith("Kerbin Ship Yard"));
            var pad = sites.FirstOrDefault(s => s.Display.StartsWith("Minimus Launch Pad"));

            Step(M + " VAB");
            yield return StOpen(Object.FindObjectOfType<VehicleAssemblyBuilding>(), M + " VAB");
            if (aiTimedOut) yield break;
            L($"{M}: VAB open: {WdCamState()}");
            Check(WdBehaviour() != null && WdOn(), M + ": WASD camera present and on in the immersive VAB");
            yield return StPlaceRoot(M, "mk1pod.v2");
            Shot("wd-vab-pad-start");
            yield return Wait(1, "shot");
            yield return WdMove(M, "vab-pad");
            yield return WdToggle(M, "vab-pad");
            if (dock != null)
            {
                yield return StPick(M, dock.Name, "wd-vab-dock-picked");
                yield return WdMove(M, "vab-dock");
            }
            else Check(false, M + ": dock site saved");

            Step(M + " switch to SPH");
            yield return WdSwitchEditor(M, EditorFacility.SPH);
            Check(WdOn(), M + ": WASD camera on after the switch to the SPH");
                        Shot("wd-sph-runway-start");
            yield return Wait(1, "shot");
            yield return WdMove(M, "sph-runway");
            yield return WdToggle(M, "sph-runway");
            Step(M + " switch back to VAB");
            yield return WdSwitchEditor(M, EditorFacility.VAB);
            Shot("wd-vab-back");
            yield return Wait(1, "shot");
            yield return WdMove(M, "vab-back");
            // The Minimus pad is a VAB site (not listed in the SPH).
            if (pad != null)
            {
                yield return StPick(M, pad.Name, "wd-vab-pad-site-picked");
                yield return WdMove(M, "vab-minimus-pad");
            }
            else Check(false, M + ": pad site saved");
            Camera.onPreCull -= WdPreCull;
        }
    }
}
