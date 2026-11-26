using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using KSP.UI;
using KSP.UI.Screens.Flight;
using KSPShipyard;
using UnityEngine;
using UnityEngine.EventSystems;

// Bug-fix pass 9 (0.1.5): the flight UI takes clicks after the design view closes (Exit and Begin), intake resources are no
// construction materials, the hosted editor's frame times with many parts against the stock VAB, and a job completed during
// high time warp is placed without a kick (an engine plate rooted on its variant-moved bottom node, landed and in orbit).
// Real mouse input for every UI interaction.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        const string PlateName = "restock-engineplate-125-2", PlateVariant = "Boattail-Dark";

        /// <summary>What a pointer at this screen point hits, top first (the EventSystem's own raycast).</summary>
        static string UiHits(Vector2 at)
        {
            var es = EventSystem.current;
            if (es == null) return "no EventSystem";
            var hits = new List<RaycastResult>();
            es.RaycastAll(new PointerEventData(es) { position = at }, hits);
            return "[" + string.Join(", ", hits.Take(3).Select(h => h.gameObject.name + "@" + (h.module != null ? h.module.name : "-")).ToArray()) + "] es " + es.name;
        }

        static string UiPath(Transform t) { var p = t.name; for (var c = t.parent; c != null; c = c.parent) p = c.name + "/" + p; return p; }

        static string GroupChain(GameObject g)
        {
            var parts = new List<string>();
            foreach (var cg in g.GetComponentsInParent<CanvasGroup>(true))
                if (!cg.interactable || !cg.blocksRaycasts || cg.alpha < 1) parts.Add(cg.name + "(a" + cg.alpha.ToString("F1") + (cg.blocksRaycasts ? "" : " noRay") + (cg.interactable ? "" : " off") + ")");
            return "[" + string.Join(", ", parts.ToArray()) + "]";
        }

        /// <summary>
        /// Real clicks on the flight UI: the action group toggles (RCS, SAS, lights, gear, brakes) and the time warp buttons.
        /// Returns the controls that reacted; <paramref name="expect"/> (a previous pass) names the ones that must react.
        /// </summary>
        IEnumerator FlightUiClicks(string tag, List<string> reacted, List<string> expect)
        {
            reacted.Clear();
            yield return FocusKsp();
            MoveCursor(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f));
            yield return Wait(1, "cursor");
            var v = FlightGlobals.ActiveVessel;
            L(tag + ": locks [" + string.Join(", ", InputLockManager.lockStack.Select(kv => kv.Key + "=0x" + kv.Value.ToString("X")).ToArray()) + "]");
            foreach (var g in new[] { KSPActionGroup.RCS, KSPActionGroup.SAS, KSPActionGroup.Light, KSPActionGroup.Gear, KSPActionGroup.Brakes })
            {
                var b = FindObjectsOfType<ActionGroupToggleButton>().FirstOrDefault(x => x.group == g && x.isActiveAndEnabled);
                if (b == null) { L(tag + " " + g + ": no button"); continue; }
                bool before = v.ActionGroups[g];
                var at = ScreenCenter(b.gameObject);
                var sel = b.GetComponent<UnityEngine.UI.Selectable>();
                L(tag + " " + g + ": at " + at + " hits " + UiHits(at) + "; interactable " + (sel != null ? sel.IsInteractable().ToString() : "-") + "; groups " + GroupChain(b.gameObject));
                yield return OsClick(at, false);
                yield return Wait(1, g + " toggle");
                bool after = v.ActionGroups[g];
                L(tag + " " + g + ": " + before + " -> " + after);
                if (after != before) reacted.Add(g.ToString());
                v.ActionGroups.SetGroup(g, before);
                yield return Wait(0.5f, "restore");
            }
            // The time warp rate arrows (stock UITimeWarpController.buttons; index 1 = the first arrow, 5x).
            var twcs = Resources.FindObjectsOfTypeAll<KSP.UI.UITimeWarpController>().Where(x => x != null && x.gameObject.scene.IsValid()).ToList();
            L(tag + " warp controllers: [" + string.Join(", ", twcs.Select(x => UiPath(x.transform) + (x.isActiveAndEnabled ? "" : " (inactive)") + " buttons " + (x.buttons == null ? "null" : string.Join("/", x.buttons.Select(b => b == null ? "null" : b.name + (b.isActiveAndEnabled ? "" : "-off")).ToArray()))).ToArray()) + "]");
            var arrow = twcs.Where(x => x.buttons != null && x.buttons.Length > 1 && x.buttons[1] != null && x.buttons[1].isActiveAndEnabled).Select(x => x.buttons[1]).FirstOrDefault();
            if (arrow == null)
            {
                foreach (var x in twcs) { var t = x.transform; while (t.parent != null && !t.parent.gameObject.activeInHierarchy) t = t.parent; L(tag + " warp controller " + UiPath(x.transform) + ": activeSelf " + x.gameObject.activeSelf + ", topmost inactive " + UiPath(t) + " (activeSelf " + t.gameObject.activeSelf + ")"); }
                var tf = FindObjectsOfType<UnityEngine.UI.Selectable>().Where(x => x.isActiveAndEnabled && UiPath(x.transform).Contains("/TimeFrame/")).ToList();
                L(tag + " active controls in the time frame: [" + string.Join(", ", tf.Select(x => UiPath(x.transform) + "@" + ScreenCenter(x.gameObject) + " hits " + UiHits(ScreenCenter(x.gameObject))).ToArray()) + "]");
                L(tag + " warp arrows: not found");
            }
            else
            {
                MoveCursor(ScreenCenter(arrow.gameObject));
                yield return Wait(1, "warp hover");
                var at = ScreenCenter(arrow.gameObject);
                string hits = UiHits(at);
                L(tag + " warp arrow " + UiPath(arrow.transform) + ": at " + at + " hits " + hits + "; interactable " + arrow.IsInteractable() + "; groups " + GroupChain(arrow.gameObject));
                yield return OsClick(at, false);
                yield return Wait(1.5f, "warp");
                int idx = TimeWarp.CurrentRateIndex;
                L(tag + " warp arrow: rate index " + idx + " (" + TimeWarp.CurrentRate + "x)");
                if (idx > 0 && !hits.StartsWith("[]")) reacted.Add("Warp");
                TimeWarp.SetRate(0, true);
                yield return Wait(1.5f, "1x");
            }
            var morning = FindObjectsOfType<UIWarpToNextMorning>().FirstOrDefault(x => x.isActiveAndEnabled);
            var mb = morning != null ? morning.GetComponentInChildren<UnityEngine.UI.Button>() : null;
            if (mb != null && mb.isActiveAndEnabled && mb.IsInteractable() && UiHits(ScreenCenter(mb.gameObject)) != "[] es " + EventSystem.current.name)
            {
                var at = ScreenCenter(mb.gameObject);
                double ut0 = Planetarium.GetUniversalTime();
                L(tag + " warp to morning: at " + at + " hits " + UiHits(at));
                yield return OsClick(at, false);
                yield return Wait(1.5f, "warp to morning");
                L(tag + " warp to morning: rate " + TimeWarp.CurrentRate + "x, UT +" + (Planetarium.GetUniversalTime() - ut0).ToString("F0"));
                if (TimeWarp.CurrentRate > 1 || Planetarium.GetUniversalTime() - ut0 > 60) reacted.Add("WarpToMorning");
                if (TimeWarp.fetch != null) TimeWarp.fetch.CancelAutoWarp();
                TimeWarp.SetRate(0, true);
                yield return Wait(2, "warp stopped");
            }
            else L(tag + " warp to morning: " + (morning == null ? "not shown" : "not clickable now"));
            L(tag + ": reacted to real clicks [" + string.Join(", ", reacted.ToArray()) + "]");
            if (expect != null)
                Check(expect.Count > 0 && expect.All(reacted.Contains), tag + ": the flight UI takes real clicks (reacted [" + string.Join(", ", reacted.ToArray()) + "], as before the design view [" + string.Join(", ", expect.ToArray()) + "])");
        }

        /// <summary>A real click on the editor's Exit button; a second real click if the first was lost (logged).</summary>
        IEnumerator ClickExit(string tag)
        {
            for (int attempt = 1; attempt <= 2 && EditorHost.Hosting; attempt++)
            {
                yield return FocusKsp();
                var at = ScreenCenter(EditorLogic.fetch.exitBtn.gameObject);
                L(tag + ": real click " + attempt + " on Exit at " + at + " hits " + UiHits(at) + "; interactable " + EditorLogic.fetch.exitBtn.IsInteractable()
                    + "; locks [" + string.Join(", ", InputLockManager.lockStack.Keys.ToArray()) + "]");
                yield return OsClick(at, false);
                float t = Time.realtimeSinceStartup;
                while (EditorHost.Hosting && Time.realtimeSinceStartup - t < 8) yield return new WaitForSecondsRealtime(0.25f);
                if (EditorHost.Hosting) L(tag + ": Exit click " + attempt + " did not close the design view");
            }
            yield return WaitClosed(tag);
        }

        static float bf9CheckMs; static FrameStats bf9Busy;

        sealed class FrameStats { public float mean, p95, max; public int frames, over50, gc; public override string ToString() => $"{frames} frames, mean {mean:F1} ms, p95 {p95:F1} ms, max {max:F1} ms, {over50} over 50 ms, {gc} GC"; }

        IEnumerator MeasureFrames(float seconds, FrameStats s)
        {
            var dts = new List<float>();
            int gc0 = GC.CollectionCount(0);
            float end = Time.realtimeSinceStartup + seconds;
            yield return null;
            while (Time.realtimeSinceStartup < end) { yield return null; dts.Add(Time.unscaledDeltaTime * 1000f); }
            dts.Sort();
            s.frames = dts.Count; s.mean = dts.Average(); s.p95 = dts[(int)(dts.Count * 0.95f)]; s.max = dts[dts.Count - 1];
            s.over50 = dts.Count(x => x > 50f); s.gc = GC.CollectionCount(0) - gc0;
        }

        /// <summary>Completes the job while the game is at high time warp (the job's last work done at warp) and waits for the spawn.</summary>
        IEnumerator CompleteAtWarp(ShipyardJob job, int rate)
        {
            yield return FocusKsp();
            L("  locks before the warp [" + string.Join(", ", InputLockManager.lockStack.Keys.ToArray()) + "]");
            job.WorkDone = Math.Max(0, job.WorkRequired - Math.Max(job.Rate, 1) * 3);   // three game hours of work left
            TimeWarp.SetRate(rate, true);
            float t0 = Time.realtimeSinceStartup;
            float beat = 0;
            while (job.State != JobState.Ready && Time.realtimeSinceStartup - t0 < 60)
            {
                yield return null;
                if (Time.realtimeSinceStartup > beat)
                {
                    beat = Time.realtimeSinceStartup + 1;
                    L("  job " + job.ShipName + " " + (job.Fraction * 100).ToString("F1") + "% at " + TimeWarp.CurrentRate + "x");
                    // Something else (a mod's warp stop) dropped the warp before the job completed: warp again, so the job's
                    // last work is still done at high warp.
                    if (job.State != JobState.Ready && TimeWarp.CurrentRateIndex < rate) { L("  warp dropped to " + TimeWarp.CurrentRate + "x before the job completed; warping again"); TimeWarp.SetRate(rate, true); }
                }
            }
            L("job " + job.ShipName + ": " + job.State + " at warp " + TimeWarp.CurrentRate + "x");
            t0 = Time.realtimeSinceStartup;
            while ((ShipyardSpawner.Busy || ShipyardScenario.Instance.Jobs.Contains(job)) && Time.realtimeSinceStartup - t0 < 90)
            {
                yield return null;
                if (Time.realtimeSinceStartup > beat) { beat = Time.realtimeSinceStartup + 1; L("  waiting for the spawn (busy " + ShipyardSpawner.Busy + ", packed " + FlightGlobals.ActiveVessel?.packed + ", warp " + TimeWarp.CurrentRate + "x)"); }
            }
            L("spawn result: " + (ShipyardSpawner.Last != null ? ShipyardSpawner.Last.Message : "none"));
        }

        IEnumerator Bugfix9(string yardCraft, string orbitalYardCraft)
        {
            const string M = "BF9";
            var baseline = new List<string>();
            var after = new List<string>();

            Step(M + " flight");
            yield return LaunchYard(yardCraft);
            yield return FocusKsp();
            var port = Port();
            var vessel = port.vessel;
            Cam(14, 0.3f, 2.2f);
            yield return Wait(3, "flight");
            var flightFrames = new FrameStats();
            yield return MeasureFrames(8, flightFrames);
            L(M + " frames in flight: " + flightFrames);
            yield return FlightUiClicks(M + " flight UI before the design view", baseline, null);
            // The time warp arrows are not shown for this yard (UITimeWarpController inactive), so they are logged, not required.
            Check(baseline.Count >= 5, M + " flight UI: real clicks work before the design view ([" + string.Join(", ", baseline.ToArray()) + "])");

            // ---------------- item 3: intake resources are no construction materials; item 5: Exit
            Step(M + " intake");
            yield return OpenByMenu(M + " open 1");
            var el = EditorLogic.fetch;
            var root = EditorLogic.RootPart;
            string nodeId = port.DockingNode.referenceNode.id;
            var made = new List<Part>();
            yield return PickAndAttach("CircularIntake", h => StackNodes(h, "bottom01", root, nodeId), 0, made);
            var intake = made.Count > 0 ? made[0] : null;
            var ds = DesignSession.Instance;
            ds.Check();
            yield return Wait(1, "check");
            L(M + " intake: " + (intake != null ? ResText(intake) : "none") + "; contained [" + Fmt(ds.Cost.Contained) + "] total [" + Fmt(ds.Cost.Total) + "] reasons [" + string.Join(" | ", ds.BlockReasons.ToArray()) + "]");
            Check(intake != null && intake.Resources.Count > 0 && !ds.Cost.Total.Keys.Any(k => k.StartsWith("Intake")) && !ds.Cost.Contained.Keys.Any(k => k.StartsWith("Intake"))
                && !ds.BlockReasons.Any(r => r.Contains("Intake")),
                M + " intake: the intake's " + (intake != null ? string.Join("/", intake.Resources.Cast<PartResource>().Select(r => r.resourceName).ToArray()) : "-") + " is not in the cost or the missing-material checks (total [" + Fmt(ds.Cost.Total) + "])");
            Shot("bf9-intake-cost");
            yield return Wait(0.5f, "shot");
            yield return ClickExit(M + " exit");
            yield return Wait(3, "flight back");
            yield return FlightUiClicks(M + " flight UI after Exit", after, baseline);

            // ---------------- item 2: frame times with 200 parts
            Step(M + " perf");
            port = Port();
            var tower = TowerDesign(port, "BF9 tower", 8, 24);
            var towerPath = Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, "Ships", "VAB", "ShipyardBf9Tower.craft");
            Directory.CreateDirectory(Path.GetDirectoryName(towerPath));
            tower.Save(towerPath);
            DesignSession.Enter(port, tower);
            yield return WaitReady(M + " tower");
            yield return Wait(4, "tower settles");
            var hostedFrames = new FrameStats();
            yield return MeasureFrames(10, hostedFrames);
            L(M + " frames hosted, " + (EditorLogic.fetch.ship.parts.Count - 1) + " design parts: " + hostedFrames);
            // The design check (area, overlap, cost) itself, and frames while the design changes every frame (as while
            // building: every attach, move or menu edit marks the design changed).
            var dsT = DesignSession.Instance;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            long mem0 = GC.GetTotalMemory(false);
            for (int i = 0; i < 20; i++) dsT.Check();
            sw.Stop();
            float checkMs = (float)sw.Elapsed.TotalMilliseconds / 20f;
            L(M + " design check with 200 parts: " + checkMs.ToString("F2") + " ms per check, ~" + ((GC.GetTotalMemory(false) - mem0) / 20 / 1024) + " KB allocated per check (if no GC ran)");
            var busyFrames = new FrameStats();
            bool busy = true;
            IEnumerator Dirty() { while (busy) { GameEvents.onEditorShipModified.Fire(EditorLogic.fetch.ship); yield return null; } }
            StartCoroutine(Dirty());
            yield return MeasureFrames(8, busyFrames);
            busy = false;
            L(M + " frames hosted, 200 design parts, design changing every frame: " + busyFrames);
            bf9CheckMs = checkMs; bf9Busy = busyFrames;
            Shot("bf9-hosted-tower");
            yield return Wait(0.5f, "shot");
            yield return ClickExit(M + " tower exit");
            yield return Wait(3, "flight back");

            // ---------------- item 1 (and item 5 after Begin): an engine plate on its bottom node, completed at high warp, landed
            Step(M + " plate design");
            port = Port();
            yield return OpenByMenu(M + " open 2");
            el = EditorLogic.fetch; root = EditorLogic.RootPart;
            yield return PickAndAttach(PlateName, h => { h.FindModuleImplementing<ModulePartVariants>()?.SetVariant(PlateVariant); return StackNodes(h, "bottom", root, nodeId); }, 0, made);
            var plate = made.Count > 0 ? made[0] : null;
            Part tank = null, engine = null;
            if (plate != null)
            {
                L(M + " plate variant " + plate.variants?.SelectedVariant?.Name + "; bottom node at " + plate.FindAttachNode("bottom")?.position + "; nodes [" + string.Join(", ", plate.attachNodes.Select(a => a.id).ToArray()) + "]");
                yield return PickAndAttach(TankName, h => StackNodes(h, "bottom", plate, "top"), 0, made);
                tank = made.Count > 0 ? made[0] : null;
                var n1 = plate.attachNodes.FirstOrDefault(a => a.id.StartsWith("N1_"));
                if (n1 != null) { yield return PickAndAttach(EngineName, h => StackNodes(h, "top", plate, n1.id), 0, made); engine = made.Count > 0 ? made[0] : null; }
            }
            foreach (var p in el.ship.parts) if (p != root) foreach (PartResource r in p.Resources) r.amount = 0;
            ds = DesignSession.Instance;
            ds.Check();
            yield return Wait(1, "check");
            L(M + " plate design: " + (el.ship.parts.Count - 1) + " parts; cost [" + Fmt(ds.Cost.Total) + "] reasons [" + string.Join(" | ", ds.BlockReasons.ToArray()) + "]");
            Shot("bf9-plate-design");
            yield return Wait(0.5f, "shot");
            yield return OsClick(ScreenCenter(el.launchBtn.gameObject), false);
            yield return WaitClosed(M + " begin");
            yield return Wait(3, "charged");
            var job = DesignSession.LastBegun;
            Check(job != null && job.State == JobState.Running, M + " begin: a real click on Begin started the job (" + (job != null ? job.Describe() : "none") + ")");
            yield return FlightUiClicks(M + " flight UI after Begin", after, baseline);
            if (job == null) yield break;
            var plateDesign = job.Design.CreateCopy();

            Step(M + " spawn at warp landed");
            port = Port(); vessel = port.vessel;
            int before = vessel.parts.Count;
            var ob = new Orbit(vessel.orbit);
            yield return CompleteAtWarp(job, 6);
            yield return Wait(1, "spawned");
            yield return SpawnChecks(M + " warp landed", Port(), plateDesign, before, ob, true);
            Cam(20, 0.2f, 2.2f);
            Shot("bf9-spawned-landed");
            yield return Wait(0.5f, "shot");

            // item 5 again on the bigger vessel (vessel switching: back and forth through the tracking of another vessel)
            yield return FlightUiClicks(M + " flight UI after the spawn", after, baseline);

            // ---------------- item 1 in orbit
            Step(M + " spawn at warp orbit");
            yield return LaunchYard(orbitalYardCraft, "LaunchPad");
            var home = FlightGlobals.GetHomeBody();
            for (int attempt = 0; attempt < 3; attempt++)
            {
                FlightGlobals.fetch.SetShipOrbit(FlightGlobals.Bodies.IndexOf(home), 0, home.Radius + 100000, 0, 0, 0, 0, 0);
                yield return Wait(12, "orbit settle");
                var av = FlightGlobals.ActiveVessel;
                if (av != null && av.situation == Vessel.Situations.ORBITING && av.orbit.PeA > home.atmosphereDepth) break;
            }
            yield return Wait(4, "orbit");
            port = Port(); vessel = port.vessel;
            var ojob = MakeJob(port, new Dictionary<string, double> { ["Ore"] = 1 }, 10, "BF9 plate orbit");
            ojob.Design = plateDesign.CreateCopy();
            ojob.PartCount = plateDesign.GetNodes("PART").Length - 1;
            before = vessel.parts.Count; ob = new Orbit(vessel.orbit);
            yield return Wait(2, "job");
            yield return CompleteAtWarp(ojob, 5);
            yield return Wait(1, "spawned");
            yield return SpawnChecks(M + " warp orbit", Port(), plateDesign, before, ob, false);
            Cam(20, 0.2f, 2.2f);
            Shot("bf9-spawned-orbit");
            yield return Wait(0.5f, "shot");

            // ---------------- item 2: the same 200-part craft in the stock VAB
            Step(M + " stock VAB perf");
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(3, "space center");
            stockEditorVisit = true;
            EditorDriver.StartAndLoadVessel(towerPath, EditorFacility.VAB);
            yield return WaitScene(GameScenes.EDITOR);
            yield return Wait(10, "editor");
            var stockFrames = new FrameStats();
            yield return MeasureFrames(10, stockFrames);
            L(M + " frames stock VAB, " + (EditorLogic.fetch != null && EditorLogic.fetch.ship != null ? EditorLogic.fetch.ship.parts.Count : 0) + " parts: " + stockFrames);
            Shot("bf9-stock-tower");
            yield return Wait(0.5f, "shot");
            stockEditorVisit = false;
            L(M + " frame times: flight " + flightFrames + " | hosted 200 parts " + hostedFrames + " | stock VAB 200 parts " + stockFrames);
            L(M + " design check " + bf9CheckMs.ToString("F2") + " ms; hosted with the design changing every frame " + bf9Busy);
            Check(hostedFrames.over50 <= flightFrames.over50 + 2 && hostedFrames.p95 <= flightFrames.p95 * 1.25f + 3 && bf9Busy.over50 <= 2 && bf9Busy.p95 <= flightFrames.p95 * 1.25f + 3,
                M + " perf: the hosted editor with 200 parts runs as smoothly as flight (flight " + flightFrames + "; hosted " + hostedFrames + "; hosted while the design changes " + bf9Busy + "; stock VAB " + stockFrames + ")");
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(3, "space center");
        }
    }
}
