using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KSP.UI.Screens;
using HarmonyLib;
using KSPShipyard;
using KSPShipyard.Geometry;
using TMPro;
using UnityEngine;

// M5: jobs (progress from engineers and time, persistence, completion, Cancel with refund and the storage dialog, edge
// cases), plus the Shipyard launcher app in the design view.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        // ---------------------------------------------------------------- Shipyard app (design view)

        /// <summary>The Shipyard launcher app: button, panel values, the outline toggle, no stray windows, style next to Engineer's Report.</summary>
        IEnumerator ShipyardAppCheck(string M)
        {
            Step(M + " shipyard app");
            var app = ShipyardApp.Instance;
            Buttons(out var vis);
            Check(app != null && app.appLauncherButton != null && vis.Contains(app.appLauncherButton) && app.gameObject.scene == EditorHost.Scene,
                M + " app: the Shipyard button is in KSP's launcher, its app in the editor scene");
            if (app == null || app.appLauncherButton == null) yield break;
            ClickLauncher(app.appLauncherButton);
            yield return Wait(1.5f, "shipyard app");
            var s = DesignSession.Instance;
            s.Check();
            app.Refresh();
            string t = app.Text;
            L(M + " app text:\n" + t);
            Check(app.IsShowing && app.PanelShown, M + " app: the panel opens");
            var c = s.Cost;
            bool values = t.Contains("Parts: = " + c.PartCount) && t.Contains(c.DryMass.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " t")
                && t.Contains(c.WorkHours.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " engineer-h")
                && c.Total.Keys.All(k => t.Contains(ShipyardApp.ResName(k))) && t.Contains("Build area:")
                && (s.CanBegin ? t.Contains("Ready") : s.BlockReasons.All(r => t.Contains(r)));
            Check(values, M + " app: the panel shows the design's parts, dry mass, work, resources, area and Begin status");
            // Same frame as Engineer's Report: built from its prefab, under the launcher's app space.
            var frame = FindObjectsOfType<KSP.UI.GenericAppFrame>().FirstOrDefault(f => f.name.Contains("KSPShipyard"));
            Check(frame != null && frame.transform.IsChildOf(ApplicationLauncher.Instance.appSpace.root), M + " app: the panel is a stock GenericAppFrame in the launcher's UI");
            UiCheck(M + " app open");
            // The toggle hides and shows the build-area outline, and is remembered.
            var area = GameObject.Find("KSPShipyard design build area");
            if (app.OutlineToggle == null) { Check(false, M + " app: no outline toggle"); yield break; }
            Check(app.OutlineToggle is UnityEngine.UI.Toggle && app.OutlineToggle.gameObject.activeInHierarchy && app.OutlineToggle.isOn
                && app.OutlineToggle.GetComponentsInChildren<TMPro.TextMeshProUGUI>(true).Any(x => x.text.Contains("Show build area")),
                M + " app: the build-volume switch is a stock Toggle (checkbox) labelled Show build area, on");
            bool before = area != null && area.activeSelf;
            ClickUi(app.OutlineToggle.gameObject);
            yield return null;
            bool off = area != null && !area.activeSelf && !ShipyardScenario.Instance.ShowAreaInEditor && !app.OutlineToggle.isOn;
            Shot(M.ToLowerInvariant().Replace(' ', '-') + "-app-outline-off");
            yield return Wait(1.5f, "screenshot");
            ClickUi(app.OutlineToggle.gameObject);
            yield return null;
            bool on = app.OutlineToggle.isOn && area != null && area.activeSelf && ShipyardScenario.Instance.ShowAreaInEditor;
            Check(before && off && on, M + " app: real clicks on the toggle hide and show the build volume (" + before + "/" + off + "/" + on + ")");
            // Stock rule: only one launcher app panel is open at a time (the launcher's mutually exclusive toggles).
            // Driven by real pointer clicks on the buttons, so stock's own click path decides.
            string m = M.ToLowerInvariant().Replace(' ', '-');
            Shot(m + "-app-panel");
            yield return Wait(1.5f, "screenshot");
            var er = EngineersReport.Instance;
            var dv = FindObjectsOfType<DeltaVApp>().FirstOrDefault(d => d.gameObject.scene == EditorHost.Scene) ?? FindObjectOfType<DeltaVApp>();
            if (er == null || er.appLauncherButton == null) { Check(false, M + " app: Engineer's Report not found"); yield break; }
            ClickLauncher(er.appLauncherButton);
            yield return Wait(1.5f, "engineer's report");
            Check(er.IsShowing && !app.IsShowing && !app.PanelShown, M + " app: opening Engineer's Report closes the Shipyard panel (stock exclusive toggles)");
            Shot(m + "-engineers-report-alone");
            yield return Wait(1.5f, "screenshot");
            if (dv != null && dv.appLauncherButton != null)
            {
                ClickLauncher(dv.appLauncherButton);
                yield return Wait(1.5f, "delta-v");
                Check(dv.IsShowing && !er.IsShowing, M + " app: stock reference: opening Delta-V closes Engineer's Report");
                ClickLauncher(app.appLauncherButton);
                yield return Wait(1.5f, "shipyard app");
                Check(app.IsShowing && app.PanelShown && !dv.IsShowing, M + " app: opening Shipyard closes Delta-V (shipyard " + app.IsShowing + "/" + app.PanelShown + ", delta-V " + dv.IsShowing + ")");
            }
            else
            {
                Check(false, M + " app: Delta-V app not found");
                ClickLauncher(app.appLauncherButton);
                yield return Wait(1.5f, "shipyard app");
            }
            Check(app.IsShowing && app.PanelShown && !er.IsShowing, M + " app: opening Shipyard closes Engineer's Report");
            var rt = frame != null ? frame.transform as RectTransform : null;
            var erFrame = Resources.FindObjectsOfTypeAll<KSP.UI.GenericAppFrame>().FirstOrDefault(f => f != frame && f.gameObject.scene.IsValid() && f.name.Contains("Engineer"));
            L(M + " app frame size " + rt?.sizeDelta + ", Engineer's Report " + (erFrame?.transform as RectTransform)?.sizeDelta);
            Check(rt != null && rt.sizeDelta.x >= 260, M + " app: panel width fits its content like stock's wider apps (" + rt?.sizeDelta + ")");
            Shot(m + "-app-alone");
            yield return Wait(1.5f, "screenshot");
            ClickLauncher(app.appLauncherButton);
            yield return Wait(1, "closed");
            Check(!app.PanelShown, M + " app: the panel closes");
            Check(FindObjectsOfType<Canvas>().Count(cv => cv.isRootCanvas && cv.enabled && cv.name.Contains("Shipyard")) == 0
                && !FindObjectsOfType<MonoBehaviour>().Any(b => b.GetType().Name == "DesignSession" && b.GetType().GetMethod("OnGUI", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic) != null),
                M + " app: no separate Shipyard window (no IMGUI panel, no own canvas)");
        }

        /// <summary>A real left click on a launcher button (the stock click path, including its exclusive toggles).</summary>
        static void ClickLauncher(ApplicationLauncherButton b)
        {
            var es = UnityEngine.EventSystems.EventSystem.current;
            var ev = new UnityEngine.EventSystems.PointerEventData(es) { button = UnityEngine.EventSystems.PointerEventData.InputButton.Left };
            UnityEngine.EventSystems.ExecuteEvents.Execute(b.toggleButton.gameObject, ev, UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
        }

        /// <summary>After the design view closed: no Shipyard app, frame or button left.</summary>
        void ShipyardAppGoneCheck(string M)
        {
            bool gone = ShipyardApp.Instance == null && !FindObjectsOfType<KSP.UI.GenericAppFrame>().Any(f => f.name.Contains("KSPShipyard"))
                && !HostedLauncher.VisibleButtons().Any(b => HostedLauncher.Owner(b) != null && HostedLauncher.Owner(b).GetComponent<ShipyardApp>() != null);
            Check(gone, M + " app: the Shipyard app, its panel and button are gone after closing");
        }

        // ---------------------------------------------------------------- jobs

        ShipyardJob MakeJob(ModuleShipyardPort port, Dictionary<string, double> cost, double work, string name)
        {
            var sc = ShipyardScenario.Instance;
            var j = new ShipyardJob
            {
                State = JobState.Pending, VesselPersistentId = port.vessel.persistentId, PortPartPersistentId = port.part.persistentId,
                PortNodeId = port.DockingNode.referenceNode?.id ?? "", ShipName = name, Cost = cost, WorkRequired = work,
                PartCount = 1, DryMass = 0.5, CreatedUT = Planetarium.GetUniversalTime(), Design = new ConfigNode("DESIGN"),
            };
            sc.AddJob(j);
            bool ok = sc.Charge(j);
            L("made " + j.Describe() + " charged " + ok);
            return j;
        }

        static void SetRes(Vessel v, string res, Func<PartResource, double> amount)
        {
            foreach (var p in v.parts) { var r = p.Resources.Get(res); if (r != null) r.amount = amount(r); }
        }

        IEnumerator Warp(int index, float seconds)
        {
            TimeWarp.SetRate(index, true);
            yield return new WaitForSecondsRealtime(seconds);
            TimeWarp.SetRate(0, true);
            yield return new WaitForSecondsRealtime(1.5f);
        }

        static ShipyardJob JobById(string id) => ShipyardScenario.Instance?.Jobs.FirstOrDefault(j => j.Id == id);

        IEnumerator WaitWorld()
        {
            float t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < 6) yield return null;
        }

        IEnumerator ClickDialog(string label)
        {
            var d = ShipyardScenario.RefundDialog;
            var b = d != null ? d.GetComponentsInChildren<UnityEngine.UI.Button>(true).FirstOrDefault(x => x.GetComponentInChildren<TextMeshProUGUI>()?.text == label) : null;
            L("dialog button '" + label + "' " + (b != null ? "found" : "NOT found"));
            if (b != null) b.onClick.Invoke();
            yield return Wait(1.5f, "dialog click");
        }

        IEnumerator PawShot(Part p, string name)
        {
            var e = new List<string>();
            yield return OpenPaw(p, e);
            yield return Wait(1.5f, "paw");
            Shot(name);
            yield return Wait(1.5f, "screenshot");
            UIPartActionController.Instance.Deselect(true);
        }

        IEnumerator M5(string yardCraft)
        {
            const string M = "M5";
            var sc = ShipyardScenario.Instance;
            var settings = ShipyardConfig.Settings;
            Step(M + " construction craft");
            string yardName = Path.GetFileNameWithoutExtension(yardCraft);
            if (FlightGlobals.ActiveVessel == null || FlightGlobals.ActiveVessel.vesselName != yardName)
                yield return LaunchYard(yardCraft, "Runway");
            var port = Port();
            var vessel = port.vessel;
            uint vesselId = vessel.persistentId;
            yield return Wait(3, "port refresh");
            Cam(14, 0.25f, 0.9f);

            // ---------------- Cancel refunds exactly the ledger (the job M4c began through the editor, if any)
            Step(M + " cancel exact");
            var job = sc.JobForPort(port.part.persistentId);
            if (job == null) job = MakeJob(port, new Dictionary<string, double> { ["Ore"] = 40, ["LiquidFuel"] = 30 }, 100, "M5 refund");
            L(M + ": refund test on " + job.Describe());
            Check(port.DockingBlocked && port.DockingNode.nodeTypes.Count == 1 && port.DockingNode.nodeTypes.Contains("KSPShipyardBusy"),
                M + " edge: the build port can't dock during a job (node types " + string.Join(",", port.DockingNode.nodeTypes.ToArray()) + ")");
            Check(port.Events["CancelConstruction"].active && !port.Events["DesignCraftHere"].active && port.Fields["jobStatus"].guiActive,
                M + " part menu: Cancel construction and the job status are offered, Design craft here is not");
            var ledger = new Dictionary<string, double>(job.Ledger);
            var r0 = VesselResources(vessel);
            port.CancelConstruction();
            yield return Wait(1.5f, "cancel");
            var r1 = VesselResources(vessel);
            L(M + " cancel: ledger " + Fmt(ledger) + "; before " + Fmt(r0) + "; after " + Fmt(r1));
            Check(ShipyardScenario.RefundDialog == null && !sc.Jobs.Contains(job), M + " cancel: everything fits, so the job is cancelled without the dialog");
            Check(ledger.All(kv => Math.Abs(r1[kv.Key] - r0[kv.Key] - kv.Value) < 1e-6) && r1.Keys.Where(k => !ledger.ContainsKey(k)).All(k => Math.Abs(r1[k] - r0[k]) < 1e-6),
                M + " cancel: the refund is exactly the ledger (" + Fmt(ledger) + ")");
            yield return Wait(2, "port refresh");
            Check(!port.DockingBlocked && port.Events["DesignCraftHere"].active && !port.Events["CancelConstruction"].active,
                M + " cancel: the port docks again and Design craft here is back");

            // ---------------- progress from engineers and time
            Step(M + " progress");
            var jb = MakeJob(port, new Dictionary<string, double> { ["Ore"] = 20 }, 1000, "M5 progress");
            Check(jb.State == JobState.Running && Math.Abs(jb.Ledger["Ore"] - 20) < 1e-9, M + " job: charged and Running with its ledger");
            yield return Wait(3, "steps");
            var crew = vessel.GetVesselCrew();
            var levels = ShipyardScenario.EngineerLevels(vessel, null);
            double rate = JobRules.Rate(settings, levels);
            Check(levels.Count == 1 && jb.Engineers == 1 && Math.Abs(jb.Rate - rate) < 1e-9 && rate > 0,
                M + " progress: rate from the engineers aboard (" + jb.Engineers + " engineer(s), " + jb.Rate + " work-h/h)");
            sc.StepAll();
            double d0 = jb.WorkDone, u0 = Planetarium.GetUniversalTime();
            yield return Warp(3, 6);
            sc.StepAll();
            double d1 = jb.WorkDone, u1 = Planetarium.GetUniversalTime();
            double want = rate * (u1 - u0) / 3600;
            L(M + " progress: UT +" + (u1 - u0).ToString("F0") + " s, work +" + (d1 - d0).ToString("F4") + " h (expected " + want.ToString("F4") + ")");
            Check(u1 - u0 > 100 && Math.Abs((d1 - d0) - want) < 1e-6, M + " progress: work advances by rate x time under time warp (+" + (d1 - d0).ToString("F3") + " h over " + (u1 - u0).ToString("F0") + " s)");
            // A more experienced engineer works faster.
            var eng = crew.First(ConstructionContext.IsEngineer);
            int lvl0 = eng.experienceLevel;
            eng.experienceLevel = 2;
            sc.StepAll();
            Check(Math.Abs(jb.Rate - settings.EngineerRate * 3) < 1e-9, M + " progress: a level-2 engineer gives engineerRate x 3 (" + jb.Rate + ")");
            eng.experienceLevel = lvl0;
            sc.StepAll();
            // Engineers leave: the job pauses.
            var pod = eng.seat != null ? eng.seat.part : vessel.parts.First(p => p.protoModuleCrew.Contains(eng));
            pod.RemoveCrewmember(eng);
            eng.rosterStatus = ProtoCrewMember.RosterStatus.Available;
            vessel.CrewListSetDirty();
            yield return Wait(1, "crew");
            sc.StepAll();
            double d2 = jb.WorkDone;
            yield return Warp(3, 4);
            sc.StepAll();
            Check(jb.Rate == 0 && jb.Engineers == 0 && Math.Abs(jb.WorkDone - d2) < 1e-12 && ShipyardScenario.StatusText(jb).Contains("paused"),
                M + " edge: with no engineers aboard the job pauses (" + ShipyardScenario.StatusText(jb) + ")");
            yield return Wait(1.5f, "status");
            yield return PawShot(port.part, "m5-1-paused-no-engineers");
            pod.AddCrewmember(eng);
            eng.rosterStatus = ProtoCrewMember.RosterStatus.Assigned;
            vessel.CrewListSetDirty();
            yield return Wait(1, "crew");
            sc.StepAll();
            double d3 = jb.WorkDone;
            yield return Warp(3, 3);
            sc.StepAll();
            Check(jb.Rate == rate && jb.WorkDone > d3, M + " progress: the engineer back aboard resumes the job (" + ShipyardScenario.StatusText(jb) + ")");
            yield return Wait(1.5f, "status");
            yield return PawShot(port.part, "m5-2-running-part-menu");
            // The job's status is stock part-menu lines on the port (no job window): progress, time left, charged, and Cancel.
            var pm = new List<string>();
            yield return OpenPaw(port.part, pm);
            L(M + " port part menu during the job: " + string.Join(" | ", pm.Where(x => x != null).ToArray()));
            Check(pm.Any(x => x != null && x.StartsWith("Construction")) && pm.Any(x => x != null && x.Contains("Time left")) && pm.Any(x => x != null && x.Contains("Charged") && x.Contains("Ore"))
                && pm.Any(x => x != null && x.Contains("Cancel construction")) && !pm.Any(x => x != null && x.Contains("Construction status")),
                M + " job status: the port's part menu shows progress, time left and charged lines plus Cancel construction, and no window entry");
            Check(!FindObjectsOfType<KSP.UI.GenericAppFrame>().Any(f => f.name.Contains("KSPShipyard")) && NoShipyardButton()
                && AccessTools.TypeByName("KSPShipyard.ShipyardJobApp") == null,
                M + " job status: no Shipyard panel and no launcher button in flight");
            Shot("m5-3-job-part-menu");
            yield return Wait(1.5f, "screenshot");
            UIPartActionController.Instance.Deselect(true);

            // ---------------- save and load
            Step(M + " save/load");
            sc.StepAll();
            const string m5Save = "shipyard-m5";
            GamePersistence.SaveGame(HighLogic.CurrentGame.Updated(), m5Save, HighLogic.SaveFolder, SaveMode.OVERWRITE);
            var sv = ConfigNode.Load(Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, m5Save + ".sfs"));
            var jn = sv.GetNode("GAME").GetNodes("SCENARIO").First(n => n.GetValue("name") == "ShipyardScenario").GetNodes("JOB").FirstOrDefault(n => n.GetValue("id") == jb.Id);
            double savedDone = double.Parse(jn.GetValue("workDone"), System.Globalization.CultureInfo.InvariantCulture);
            Check(jn != null && jn.GetValue("state") == "Running" && jn.GetNode("LEDGER").GetValue("Ore") != null, M + " save: the running job, its progress and ledger are in the save (work " + savedDone.ToString("F3") + ")");
            yield return Warp(3, 3);   // progress made after saving is not in the save
            var g = GamePersistence.LoadGame(m5Save, HighLogic.SaveFolder, true, false);
            FlightDriver.StartAndFocusVessel(g, g.flightState.protoVessels.FindIndex(pv => pv.persistentId == vesselId));
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
            yield return Wait(6, "after load");
            sc = ShipyardScenario.Instance;
            jb = JobById(jb.Id);
            port = Port(); vessel = port.vessel;
            Check(jb != null && jb.State == JobState.Running && Math.Abs(jb.Ledger["Ore"] - 20) < 1e-9 && jb.WorkDone >= savedDone - 1e-9 && jb.WorkDone < savedDone + 0.05,
                M + " load: the job is back with its saved progress and ledger (work " + (jb != null ? jb.WorkDone.ToString("F3") : "-") + " vs saved " + savedDone.ToString("F3") + ")");
            sc.StepAll(); double d4 = jb.WorkDone;
            yield return Warp(3, 3);
            sc.StepAll();
            Check(jb.WorkDone > d4 && port.DockingBlocked && port.Fields["jobStatus"].guiActive, M + " load: the job keeps running, the port stays blocked, the part menu shows it");

            // ---------------- vessel switch: the yard unloaded in flight keeps working (crew read from the ProtoVessel)
            var other = FlightGlobals.Vessels.FirstOrDefault(v => v != null && v.vesselName == "ShipyardTestOrbitalYard");
            if (other != null)
            {
                Step(M + " vessel switch");
                GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
                FlightDriver.StartAndFocusVessel("persistent", FlightGlobals.Vessels.IndexOf(other));
                yield return WaitScene(GameScenes.FLIGHT);
                yield return WaitVessel();
                yield return Wait(6, "switched");
                sc = ShipyardScenario.Instance; jb = JobById(jb.Id);
                var yv = FlightGlobals.Vessels.FirstOrDefault(v => v.persistentId == vesselId);
                sc.StepAll(); double d5 = jb.WorkDone;
                yield return Warp(3, 4);
                sc.StepAll();
                Check(yv != null && !yv.loaded && jb.Engineers == 1 && jb.WorkDone > d5, M + " switch: with another vessel active the unloaded yard keeps building (" + ShipyardScenario.StatusText(jb) + ")");
                Check(!sc.CanCancel(jb, out string why), M + " edge: Cancel needs the construction craft loaded (" + why + ")");
                GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
                FlightDriver.StartAndFocusVessel("persistent", FlightGlobals.Vessels.IndexOf(yv));
                yield return WaitScene(GameScenes.FLIGHT);
                yield return WaitVessel();
                yield return Wait(6, "switched back");
                sc = ShipyardScenario.Instance; jb = JobById(jb.Id); port = Port(); vessel = port.vessel;
            }
            else L(M + ": no orbital yard (M4b skipped); vessel switch in flight not tested");

            // ---------------- scene switch: progress at the Space Center, completion while unloaded
            Step(M + " space center");
            sc.StepAll(); double d6 = jb.WorkDone;
            GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(6, "space center");
            sc = ShipyardScenario.Instance; jb = JobById(jb.Id);
            Check(jb != null && jb.WorkDone >= d6 - 1e-9, M + " scene: the job survives the switch to the Space Center");
            sc.StepAll(); double d7 = jb.WorkDone, u7 = Planetarium.GetUniversalTime();
            yield return Warp(4, 4);
            sc.StepAll(); double u8 = Planetarium.GetUniversalTime();
            Check(jb.Engineers == 1 && Math.Abs(jb.WorkDone - d7 - rate * (u8 - u7) / 3600) < 1e-6 && u8 - u7 > 100,
                M + " scene: at the Space Center the job progresses with the ProtoVessel's engineers (+" + (jb.WorkDone - d7).ToString("F3") + " h)");
            Check(!sc.CanCancel(jb, out _), M + " edge: no Cancel while the yard isn't loaded");
            jb.WorkDone = jb.WorkRequired - 0.02;   // about 72 s of work left
            yield return Warp(4, 4);
            sc.StepAll();
            Check(jb.State == JobState.Ready && jb.WorkDone == jb.WorkRequired, M + " complete: finished while unloaded, the job becomes Ready");
            GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            var gp = GamePersistence.LoadGame("persistent", HighLogic.SaveFolder, true, false);
            FlightDriver.StartAndFocusVessel(gp, gp.flightState.protoVessels.FindIndex(pv => pv.persistentId == vesselId));
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
            yield return Wait(6, "back in flight");
            sc = ShipyardScenario.Instance; jb = JobById(jb.Id); port = Port(); vessel = port.vessel;
            Check(jb != null && jb.State == JobState.Ready && !port.Events["CancelConstruction"].active && ShipyardScenario.StatusText(jb) == "Complete",
                M + " complete: back in flight the job is Ready, shown as Complete, no Cancel");
            yield return PawShot(port.part, "m5-4-complete-part-menu");
            sc.Jobs.Remove(jb);   // the craft appearing on the port is M6/M7
            yield return Wait(2, "port refresh");

            // ---------------- completion while loaded stops time warp
            Step(M + " complete loaded");
            var jc = MakeJob(port, new Dictionary<string, double> { ["Ore"] = 5 }, 0.2, "M5 quick");
            TimeWarp.SetRate(3, true);
            float t0 = Time.realtimeSinceStartup;
            while (jc.State != JobState.Ready && Time.realtimeSinceStartup - t0 < 40) yield return null;
            yield return Wait(1, "warp stop");
            Check(jc.State == JobState.Ready && TimeWarp.CurrentRateIndex == 0, M + " complete: finished while loaded, Ready and time warp cancelled (rate index " + TimeWarp.CurrentRateIndex + ")");
            TimeWarp.SetRate(0, true);
            Shot("m5-5-complete-message");
            yield return Wait(1.5f, "screenshot");
            sc.Jobs.Remove(jc);
            yield return Wait(2, "port refresh");

            // ---------------- storage too full: the dialog and both choices
            Step(M + " refund dialog");
            var jd = MakeJob(port, new Dictionary<string, double> { ["Ore"] = 50, ["LiquidFuel"] = 20 }, 100, "M5 full");
            SetRes(vessel, "Ore", r => r.maxAmount);
            double lfMax = vessel.parts.Sum(p => p.Resources.Get("LiquidFuel")?.maxAmount ?? 0);
            double lfNow = vessel.parts.Sum(p => p.Resources.Get("LiquidFuel")?.amount ?? 0);
            // Leave 5 units of LiquidFuel space: 15 of the 20 can't go back.
            double toAdd = lfMax - lfNow - 5;
            foreach (var p in vessel.parts) { var r = p.Resources.Get("LiquidFuel"); if (r == null || toAdd <= 0) continue; double a = Math.Min(r.maxAmount - r.amount, toAdd); r.amount += a; toAdd -= a; }
            var rf = VesselResources(vessel);
            port.CancelConstruction();
            yield return Wait(1.5f, "dialog");
            var plan = ShipyardScenario.LastRefundPlan;
            var dlgText = ShipyardScenario.RefundDialog != null ? string.Join(" | ", ShipyardScenario.RefundDialog.GetComponentsInChildren<TextMeshProUGUI>(true).Select(x => x.text).ToArray()) : "";
            L(M + " dialog: " + dlgText);
            Check(ShipyardScenario.RefundDialog != null && dlgText.Contains("Not enough storage for the full refund") && dlgText.Contains("Keep building") && dlgText.Contains("Cancel and lose the excess"),
                M + " refund: the storage dialog appears with both choices");
            Check(plan != null && plan.Lost.Count == 2 && Math.Abs(plan.Lost["Ore"] - 50) < 1e-6 && Math.Abs(plan.Lost["LiquidFuel"] - 15) < 1e-6
                && dlgText.Contains("Ore 50 units") && dlgText.Contains(ShipyardApp.ResName("LiquidFuel") + " 15 units"),
                M + " refund: the dialog lists exactly the excess (Ore 50, LiquidFuel 15)");
            Shot("m5-6-refund-dialog");
            yield return Wait(1.5f, "screenshot");
            yield return ClickDialog("Keep building");
            var rk = VesselResources(vessel);
            Check(ShipyardScenario.RefundDialog == null && sc.Jobs.Contains(jd) && jd.State == JobState.Running && rk.All(kv => Math.Abs(kv.Value - rf[kv.Key]) < 1e-6),
                M + " refund: Keep building closes the dialog; the job continues, nothing refunded or lost");
            port.CancelConstruction();
            yield return Wait(1.5f, "dialog");
            Check(ShipyardScenario.RefundDialog != null, M + " refund: Cancel again shows the dialog again");
            yield return ClickDialog("Cancel and lose the excess");
            var rl = VesselResources(vessel);
            Check(ShipyardScenario.RefundDialog == null && !sc.Jobs.Contains(jd)
                && Math.Abs(rl["Ore"] - rf["Ore"]) < 1e-6 && Math.Abs(rl["LiquidFuel"] - (rf["LiquidFuel"] + 5)) < 1e-6 && Math.Abs(rl["LiquidFuel"] - lfMax) < 1e-6
                && ShipyardScenario.Events.Any(e => e.Contains("Lost (no storage)") && e.Contains(ShipyardApp.ResName("LiquidFuel") + " 15")),
                M + " refund: Cancel and lose the excess refunds what fits (LiquidFuel +5, tanks full), cancels, and logs the loss");
            Shot("m5-7-after-lossy-cancel");
            yield return Wait(1.5f, "screenshot");

            // ---------------- the construction craft recovered: the job is lost with a message
            Step(M + " recovered");
            var je = MakeJob(port, new Dictionary<string, double> { ["Ore"] = 10 }, 100, "M5 lost");
            GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            GameEvents.OnVesselRecoveryRequested.Fire(vessel);
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(8, "space center");
            sc = ShipyardScenario.Instance;
            Check(JobById(je.Id) == null && ShipyardScenario.Events.Any(e => e.Contains("'M5 lost' lost")), M + " edge: recovering the construction craft loses the job, with a message");
            L(M + " results:\n  " + string.Join("\n  ", m4Results.ToArray()));
        }
    }
}
