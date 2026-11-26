using System;
using System.Collections;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using KSPShipyard;
using KSPShipyard.Geometry;
using UnityEngine;

// 0.1.10: the Flood marker's Scan Volume (scanned once, stored, used until the next scan) and its seed point clear of the
// lamp and the wall it is mounted on (a marker on a cargo bay's inside wall). Real mouse and keyboard input.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        IEnumerator Bugfix13(string wallCraft)
        {
            const string M = "BF13";
            var got = new List<string>();
            Step(M + " scan volume");
            yield return LaunchYard(wallCraft);
            yield return FocusKsp();
            var port = Port();
            var vessel = port.vessel;
            var mk = vessel.parts.Select(p => p.FindModuleImplementing<ModuleBuildMarker>()).FirstOrDefault(m => m != null && m.Type == MarkerType.Flood);
            if (mk == null) { Check(false, M + ": the craft has a Flood marker"); yield break; }
            yield return Wait(3, "settle");
            int started = FloodArea.Started;
            var r0 = BuildAreaCollector.Collect(port, ShipyardConfig.Settings);
            var pre = DesignSession.PreChecks(port, out _);
            Check(r0.Mode == BuildMode.Flood && !r0.Ok && r0.Result.Problem == BuildAreaProblem.NotScanned && pre.Any(p => p.Contains("not been scanned")) && FloodArea.Started == started,
                M + " unscanned: the area is not valid and blocks with its reason; nothing scanned by itself (" + r0.Summary() + "; [" + string.Join(" | ", pre.ToArray()) + "])");
            port.GetFrame(out var fp, out var fr0);
            var toLocal = Matrix4x4.TRS(fp, fr0, Vector3.one).inverse;
            var seed = toLocal.MultiplyPoint3x4(FloodArea.SeedWorld(mk, ShipyardConfig.Settings));
            float seedR = new Vector2(seed.x, seed.z).magnitude;
            L(M + " seed in the port frame " + seed.ToString("F2") + ", " + seedR.ToString("F2") + " m off the axis; marker base " + toLocal.MultiplyPoint3x4(mk.part.transform.position).ToString("F2"));
            Check(seedR < 1.0f && seed.y > 0 && seed.y < 1.1f, M + " seed: raised off the wall into the bay (" + seed.ToString("F2") + ", " + seedR.ToString("F2") + " m off the axis)");

            Cam(9, 0.15f, 2.2f);
            yield return Wait(1, "camera");
            yield return ClickScan(mk, vessel.parts, WorldToScreen, M + " scan closed", got);
            var r1 = BuildAreaCollector.Collect(port, ShipyardConfig.Settings);
            int id1 = mk.ScanId;
            double vol1 = r1.Flood?.Volume?.Volume ?? 0;
            Check(got.Count == 1 && r1.Ok && vol1 > 1 && FloodArea.Started == started + 1,
                M + " scan: a real click on Scan Volume on the marker on the bay's inside wall gives a valid area (" + r1.Summary() + ")");
            ShipyardFlight.Instance.Show(port);
            SeeInside(vessel.parts, true);
            yield return Wait(1.5f, "drawn");
            Shot("bf13-scanned-closed");
            yield return Wait(0.5f, "shot");
            SeeInside(vessel.parts, false);

            // 0.1.11: the stored scan survives a quicksave (F5) and quickload (F9) without a rescan (real keys).
            yield return OsVk(0x74, 0.2f);
            yield return Wait(3, "quicksaved");
            var qs = Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, "quicksave.sfs");
            bool qsHas = File.Exists(qs) && File.ReadAllText(qs).Contains("FLOOD_SCAN");
            yield return OsVk(0x78, 2.5f);
            float tq = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - tq < 60 && (FlightGlobals.ActiveVessel == vessel || FlightGlobals.ActiveVessel == null || !FlightGlobals.ready)) yield return new WaitForSecondsRealtime(0.5f);
            yield return Wait(6, "quickloaded");
            yield return FocusKsp();
            bool reloaded = FlightGlobals.ActiveVessel != null && FlightGlobals.ActiveVessel != vessel;
            port = Port();
            vessel = port.vessel;
            mk = vessel.parts.Select(p => p.FindModuleImplementing<ModuleBuildMarker>()).FirstOrDefault(m => m != null && m.Type == MarkerType.Flood);
            var rq = BuildAreaCollector.Collect(port, ShipyardConfig.Settings);
            double volq = rq.Flood?.Volume?.Volume ?? 0;
            Check(qsHas && reloaded && mk != null && mk.Scan != null && rq.Ok && System.Math.Abs(volq - vol1) < 1e-6 && FloodArea.Started == started + 1,
                M + " quickload: after a real F5 and F9 the stored scan is still there and valid with no rescan (quicksave has it " + qsHas + ", reloaded " + reloaded + ", " + rq.Summary() + ", " + volq.ToString("F2") + " vs " + vol1.ToString("F2") + " m3, scans " + (FloodArea.Started - started) + ")");
            Shot("bf13-after-quickload");
            yield return Wait(0.5f, "shot");
            id1 = mk.ScanId;
            ShipyardFlight.Instance.Show(port);

            var bay = FindPart(vessel.parts, BayName);
            var anim = bay != null ? bay.FindModuleImplementing<ModuleAnimateGeneric>() : null;
            yield return OsKey(KeyCode.Alpha1);
            yield return Wait(5, "doors open");
            var r2 = BuildAreaCollector.Collect(port, ShipyardConfig.Settings);
            var fr = ShipyardFlight.Instance.Report;
            Check(anim != null && anim.animTime > 0.9f && r2.Ok && mk.ScanId == id1 && System.Math.Abs((r2.Flood?.Volume?.Volume ?? 0) - vol1) < 1e-6 && FloodArea.Started == started + 1 && fr != null && fr.Ok,
                M + " doors open: the stored area is unchanged until a rescan (doors " + (anim != null ? anim.animTime.ToString("F2") : "-") + ", " + r2.Summary() + ")");
            Shot("bf13-doors-open-stored");
            yield return Wait(0.5f, "shot");

            yield return ClickScan(mk, vessel.parts, WorldToScreen, M + " rescan open", got);
            yield return Wait(1.5f, "redrawn");
            var r3 = BuildAreaCollector.Collect(port, ShipyardConfig.Settings);
            fr = ShipyardFlight.Instance.Report;
            var root = GameObject.Find("KSPShipyard BuildArea");
            var pre3 = DesignSession.PreChecks(port, out _);
            Check(got.Count == 1 && !r3.Ok && r3.Result.Problem == BuildAreaProblem.Leak && r3.Flood.LeakPoints.Count > 0 && pre3.Any(p => p.Contains("leaks"))
                && root != null && root.transform.Find("leak") != null && fr != null && !fr.Ok,
                M + " rescan: a real click on Scan Volume with the doors open shows the leak and blocks (" + r3.Summary() + ")");
            Shot("bf13-rescan-leak");
            yield return Wait(0.5f, "shot");
            ShipyardFlight.Instance.Hide();
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(3, "space center");

            yield return Bugfix13Editor(wallCraft);
        }

        /// <summary>A real key press by virtual-key code, held for the given time (F5 = 0x74, F9 = 0x78).</summary>
        IEnumerator OsVk(byte vk, float hold)
        {
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            float t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < hold) yield return null;
            keybd_event(vk, 0, 2, UIntPtr.Zero);
            for (int i = 0; i < 4; i++) yield return null;
        }

        IEnumerator WaitEditorFlood(float timeout = 20)
        {
            float t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < timeout && !ShipyardEditorArea.Instance.Reports.Any(r => r.Mode == BuildMode.Flood && r.Flood != null && !r.Flood.Pending)) yield return Wait(0.5f, "flood");
            yield return Wait(1, "drawn");
        }

        /// <summary>0.1.11: Scan Volume in the stock VAB with real clicks (valid, then the leak with the doors open), and the scan kept
        /// in a saved craft, loaded again and launched.</summary>
        IEnumerator Bugfix13Editor(string wallCraft)
        {
            const string M = "BF13";
            var got = new List<string>();
            Step(M + " stock VAB scan");
            stockEditorVisit = true;
            EditorDriver.StartEditor(EditorFacility.VAB);
            yield return WaitScene(GameScenes.EDITOR);
            yield return Wait(6, "editor");
            yield return FocusKsp();
            var gotIt = FindText(t => t.Contains("Got it"));
            if (gotIt != null) { var btn = gotIt.GetComponentInParent<UnityEngine.UI.Button>(); ClickUi(btn != null ? btn.gameObject : gotIt.gameObject); yield return Wait(2, "dialog"); }
            var el = EditorLogic.fetch;
            EditorLogic.LoadShipFromFile(wallCraft);
            yield return Wait(3, "craft loaded");
            var eport = el.ship.parts.Select(p => p.FindModuleImplementing<ModuleShipyardPort>()).FirstOrDefault(m => m != null);
            var mk = el.ship.parts.Select(p => p.FindModuleImplementing<ModuleBuildMarker>()).FirstOrDefault(m => m != null && m.Type == MarkerType.Flood);
            if (eport == null || mk == null) { Check(false, M + " stock VAB: the wall craft has a port and a Flood marker"); stockEditorVisit = false; yield break; }
            int started = FloodArea.Started;
            ShipyardEditorArea.Instance.Show(eport);
            yield return Wait(2, "preview");
            var er = ShipyardEditorArea.Instance.Reports.FirstOrDefault(r => r.Mode == BuildMode.Flood);
            Check(er != null && !er.Ok && er.Result.Problem == BuildAreaProblem.NotScanned && FloodArea.Started == started,
                M + " stock VAB unscanned: the preview says not scanned and nothing scans by itself (" + (er != null ? er.Summary() : "no report") + ")");
            var vab = EditorCamera.Instance != null ? EditorCamera.Instance.GetComponent<VABCamera>() : null;
            if (vab != null) { vab.camPitch = 0.15f; vab.camHdg = 2.2f; vab.scrollHeight = mk.part.transform.position.y; HarmonyLib.AccessTools.Field(typeof(VABCamera), "distance").SetValue(vab, Mathf.Max(vab.minDistance, 8f)); }
            yield return Wait(2, "camera");
            var cam = el.editorCamera;
            Func<Vector3, Vector2> eScreen = w => (Vector2)cam.WorldToScreenPoint(w);
            yield return ClickScan(mk, el.ship.parts, eScreen, M + " vab scan closed", got);
            yield return WaitEditorFlood();
            er = ShipyardEditorArea.Instance.Reports.FirstOrDefault(r => r.Mode == BuildMode.Flood);
            var vis = ShipyardEditorArea.Instance.Visuals.FirstOrDefault(v => v != null);
            double vol1 = er?.Flood?.Volume?.Volume ?? 0;
            Check(got.Count == 1 && mk.Scan != null && er != null && er.Ok && vol1 > 1 && vis != null && vis.transform.Find("outline") != null && FloodArea.Started == started + 1,
                M + " stock VAB scan: a real click on Scan Volume gives a valid area with its outline in the preview (" + (er != null ? er.Summary() : "no report") + ")");
            SeeInside(el.ship.parts, true);
            yield return Wait(0.5f, "see inside");
            Shot("bf13-vab-scanned");
            yield return Wait(0.5f, "shot");
            SeeInside(el.ship.parts, false);

            // Save the scanned craft with the stock Save button (real click).
            string craftName = "BF13 Scanned Wall";
            el.shipNameField.text = craftName;
            string path = Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, "Ships", "VAB", craftName + ".craft");
            if (File.Exists(path)) File.Delete(path);
            yield return OsClick(ScreenCenter(el.saveBtn.gameObject), false);
            yield return Wait(2, "saved");
            bool savedScan = File.Exists(path) && File.ReadAllText(path).Contains("FLOOD_SCAN");
            Check(savedScan, M + " craft save: a real click on Save writes the stored scan into the .craft (" + path + ", exists " + File.Exists(path) + ")");

            // Doors open with a real click, then a real rescan shows the leak.
            got.Clear();
            var ebay = FindPart(el.ship.parts, BayName);
            yield return PawButton(eScreen, ebay, t => t.Trim() == "Open", M + " vab open doors", got);
            yield return Wait(4, "doors open");
            var eanim = ebay.FindModuleImplementing<ModuleAnimateGeneric>();
            er = ShipyardEditorArea.Instance.Reports.FirstOrDefault(r => r.Mode == BuildMode.Flood);
            Check(got.Count == 1 && eanim.animTime > 0.9f && er != null && er.Ok && FloodArea.Started == started + 1,
                M + " stock VAB doors open: the stored area stays until a rescan (doors " + eanim.animTime.ToString("F2") + ", " + (er != null ? er.Summary() : "no report") + ")");
            got.Clear();
            yield return ClickScan(mk, el.ship.parts, eScreen, M + " vab rescan open", got);
            yield return WaitEditorFlood();
            er = ShipyardEditorArea.Instance.Reports.FirstOrDefault(r => r.Mode == BuildMode.Flood);
            vis = ShipyardEditorArea.Instance.Visuals.FirstOrDefault(v => v != null);
            Check(got.Count == 1 && er != null && !er.Ok && er.Result.Problem == BuildAreaProblem.Leak && er.Problems.Any(p => p.Contains("leaks")) && vis != null && vis.transform.Find("leak") != null && FloodArea.Started == started + 2,
                M + " stock VAB rescan: with the doors open, a real click on Scan Volume shows the leak in the preview (" + (er != null ? er.Summary() + " | " + string.Join(" | ", er.Problems.ToArray()) : "no report") + ")");
            Shot("bf13-vab-rescan-leak");
            yield return Wait(0.5f, "shot");
            ShipyardEditorArea.Instance.Hide();

            // Load the saved craft again: its scan is there and valid without a rescan.
            EditorLogic.LoadShipFromFile(path);
            yield return Wait(3, "craft loaded");
            eport = el.ship.parts.Select(p => p.FindModuleImplementing<ModuleShipyardPort>()).FirstOrDefault(m => m != null);
            mk = el.ship.parts.Select(p => p.FindModuleImplementing<ModuleBuildMarker>()).FirstOrDefault(m => m != null && m.Type == MarkerType.Flood);
            if (eport != null) ShipyardEditorArea.Instance.Show(eport);
            yield return WaitEditorFlood(5);
            er = ShipyardEditorArea.Instance.Reports.FirstOrDefault(r => r.Mode == BuildMode.Flood);
            Check(mk != null && mk.Scan != null && er != null && er.Ok && System.Math.Abs((er.Flood?.Volume?.Volume ?? 0) - vol1) < 1e-6 && FloodArea.Started == started + 2,
                M + " craft load: the loaded craft keeps its stored scan, valid with no rescan (" + (er != null ? er.Summary() : "no report") + ")");
            Shot("bf13-vab-loaded");
            yield return Wait(0.5f, "shot");
            ShipyardEditorArea.Instance.Hide();
            stockEditorVisit = false;

            // Launch the saved craft: still valid in flight without a rescan.
            Step(M + " launch saved");
            yield return LaunchYard(path);
            yield return FocusKsp();
            var port = Port();
            var fmk = port.vessel.parts.Select(p => p.FindModuleImplementing<ModuleBuildMarker>()).FirstOrDefault(m => m != null && m.Type == MarkerType.Flood);
            yield return Wait(2, "settle");
            var rl = BuildAreaCollector.Collect(port, ShipyardConfig.Settings);
            var pre = DesignSession.PreChecks(port, out _);
            Check(fmk != null && fmk.Scan != null && rl.Ok && System.Math.Abs((rl.Flood?.Volume?.Volume ?? 0) - vol1) < 1e-6 && FloodArea.Started == started + 2 && !pre.Any(p => p.Contains("scanned") || p.Contains("leaks")),
                M + " launch: the launched saved craft's area is valid from the stored scan with no rescan (" + rl.Summary() + "; [" + string.Join(" | ", pre.ToArray()) + "])");
            ShipyardFlight.Instance.Show(port);
            SeeInside(port.vessel.parts, true);
            yield return Wait(1.5f, "drawn");
            Shot("bf13-launched-saved");
            yield return Wait(0.5f, "shot");
            SeeInside(port.vessel.parts, false);
            ShipyardFlight.Instance.Hide();
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(3, "space center");
        }

        /// <summary>A real click on the marker's Scan Volume; the bay and its cap let the mouse through meanwhile (the marker is inside).</summary>
        IEnumerator ClickScan(ModuleBuildMarker mk, IList<Part> parts, Func<Vector3, Vector2> toScreen, string tag, List<string> got)
        {
            var off = new List<Collider>();
            foreach (var p in parts)
                if (p.partInfo.name == BayName || p.partInfo.name == "Rockomax8BW")
                    foreach (var c in p.GetComponentsInChildren<Collider>()) if (c.enabled && c.GetComponentInParent<Part>() == p) { c.enabled = false; off.Add(c); }
            yield return PawButton(toScreen, mk.part, t => t.Trim() == "Scan Volume", tag, got);
            foreach (var c in off) if (c != null) c.enabled = true;
            float t0 = Time.realtimeSinceStartup;
            while ((mk.Scanning || FloodArea.Busy) && Time.realtimeSinceStartup - t0 < 20) yield return new WaitForSecondsRealtime(0.25f);
            yield return Wait(0.5f, "picked up");
        }
    }
}
