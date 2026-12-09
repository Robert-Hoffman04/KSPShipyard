using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using KSPShipyard;
using UnityEngine;

// Flag "shipyard-dev-flowfix" on a fresh copy of saves/ManualTest: (a) a completed site job's craft can Revert to Launch,
// (b) Revert to VAB returns to the site editor with the job and charge undone, (c) Edit Here then Exit returns to the flight.
// Writes <root>/flowfix-step.txt after each step (marker for the runner).
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        const string FfSave = "shipyard-dev-flowfix";
        static void FfMark(string s) { File.AppendAllText(Path.Combine(KSPUtil.ApplicationRootPath, "flowfix-step.txt"), s + "\n"); L("FF mark: " + s); }
        static double FfRes(Vessel v) => v.parts.Sum(p => p.Resources.Cast<PartResource>().Sum(r => r.amount));
        static double FfRes(ProtoVessel v) => v.protoPartSnapshots.Sum(p => p.resources.Sum(r => r.amount));

        IEnumerator FlowFixTest()
        {
            const string M = "FF";
            yield return new WaitForSeconds(5);
            string root = KSPUtil.ApplicationRootPath, src = Path.Combine(root, "saves/ManualTest"), dst = Path.Combine(root, "saves/" + FfSave);
            if (Directory.Exists(dst)) Directory.Delete(dst, true);
            foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories)) { var d = Path.Combine(dst, f.Substring(src.Length + 1)); Directory.CreateDirectory(Path.GetDirectoryName(d)); File.Copy(f, d); }
            var sfsPath = Path.Combine(dst, "persistent.sfs");
            var sfs = ConfigNode.Load(sfsPath);
            foreach (var vn in sfs.GetNode("GAME").GetNode("FLIGHTSTATE").GetNodes("VESSEL"))
                if (vn.GetValue("name") == "Kerbin Ship Yard - Alpha") SlFill(vn.GetNodes("PART")[0]);
            sfs.Save(sfsPath);
            var g = GamePersistence.LoadGame("persistent", FfSave, true, false);
            HighLogic.SaveFolder = FfSave; HighLogic.CurrentGame = g; g.Start();
            yield return StWaitScene(GameScenes.SPACECENTER, "start");
            if (aiTimedOut) yield break;
            ImmersiveEditor.Enabled = true; stockEditorVisit = true;
            yield return Wait(3, "ksc");
            FfMark("ksc");

            var dock = CraftSites.All().FirstOrDefault(x => x.Display.StartsWith("Kerbin Ship Yard") && x.Editor == "VAB");
            if (dock == null) { Check(false, M + ": dock site listed"); FfMark("done"); yield break; }
            HighLogic.CurrentGame.defaultVABLaunchSite = dock.Name;   // the editor opens at the site (as Edit Here does)
            yield return StOpen(Object.FindObjectOfType<VehicleAssemblyBuilding>(), M + " VAB dock");
            if (aiTimedOut) yield break;
            yield return ScUntil(() => EditorLogic.fetch != null && EditorLogic.fetch.launchSiteName == dock.Name, 30, "site editor");
            yield return Wait(5, "site world");
            yield return LtLoadDialog(M, "ff-load", "Kerbal X");
            yield return Wait(3, "craft"); yield return AiCloseDialogs(M);
            var k = HighLogic.CurrentGame.CrewRoster.GetNewKerbal(ProtoCrewMember.KerbalType.Crew);
            KerbalRoster.SetExperienceTrait(k, KerbalRoster.engineerTrait);
            k.rosterStatus = ProtoCrewMember.RosterStatus.Assigned;
            var site = CraftSites.Find(dock.Name);
            var pp = site.Vessel.protoPartSnapshots.FirstOrDefault(p => p.partInfo != null && p.partInfo.partPrefab.CrewCapacity > p.protoModuleCrew.Count) ?? site.Part;
            k.seatIdx = pp.protoModuleCrew.Count; pp.protoModuleCrew.Add(k); pp.protoCrewNames.Add(k.name);
            (typeof(ProtoVessel).GetField("crew", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(site.Vessel) as System.Collections.Generic.List<ProtoCrewMember>)?.Add(k);
            uint sitePid = site.Vessel.persistentId;
            int edParts = EditorLogic.fetch.ship.parts.Count;   // the loaded craft (flight may drop parts, e.g. clamps)
            double resBefore = FfRes(site.Vessel);
            L(M + ": site resources before launch " + resBefore.ToString("F1"));
            yield return SlLaunchClick(M);
            yield return StWaitScene(GameScenes.FLIGHT, "site launch");
            yield return ScUntil(() => ScJob() != null, 40, "job");
            var job = ScJob();
            if (job == null) { Check(false, M + ": job started"); FfMark("done"); yield break; }
            yield return Wait(3, "scaffold");
            job.WorkDone = job.WorkRequired;
            yield return ScUntil(() => CraftSiteLaunch.Spawned != null && ScJob() == null, 50, "spawn");
            yield return Wait(5, "crew");
            var nv = FlightGlobals.ActiveVessel;
            var siteV = FlightGlobals.Vessels.FirstOrDefault(v => v.persistentId == sitePid);
            double resAfter = siteV != null ? FfRes(siteV) : -1;
            string craftName = nv?.vesselName;
            L($"{M}: spawned '{craftName}' {nv?.situation}; CanRevertToPostInit {FlightDriver.CanRevertToPostInit} CanRevertToPrelaunch {FlightDriver.CanRevertToPrelaunch} CanRevert {FlightDriver.CanRevert}; site res {resAfter:F1}");
            Shot("ff-spawned"); yield return Wait(1, "shot");
            FfMark("spawned");

            // (a) Revert to Launch (the pause menu's call).
            Check(FlightDriver.CanRevertToPostInit, M + ": (a) Revert to Launch offered after the site job's spawn");
            int pc = nv.parts.Count;
            FlightDriver.RevertToLaunch();
            yield return StWaitScene(GameScenes.FLIGHT, "revert launch");
            yield return ScUntil(() => FlightGlobals.ready && FlightGlobals.ActiveVessel != null && !FlightGlobals.ActiveVessel.packed, 40, "reverted vessel");
            yield return Wait(4, "settle");
            var rv = FlightGlobals.ActiveVessel;
            siteV = FlightGlobals.Vessels.FirstOrDefault(v => v.persistentId == sitePid);
            float dist = rv != null && siteV != null ? Vector3.Distance(rv.transform.position, siteV.transform.position) : -1;
            L($"{M}: after revert: '{rv?.vesselName}' {rv?.situation} parts {rv?.parts.Count} {dist:F1} m from site; job {ScJob() != null}; CanRevertToPrelaunch {FlightDriver.CanRevertToPrelaunch}");
            Check(rv != null && rv.vesselName == craftName && rv.parts.Count == pc && dist >= 0 && dist < 200 && ScJob() == null, M + ": (a) Revert to Launch gives the fresh craft at the site");
            Shot("ff-revert-launch"); yield return Wait(1, "shot");
            FfMark("reverted-launch");

            // (b) Revert to VAB.
            Check(FlightDriver.CanRevertToPrelaunch, M + ": (b) Revert to VAB offered");
            FlightDriver.RevertToPrelaunch(EditorFacility.VAB);
            yield return StWaitScene(GameScenes.EDITOR, "revert vab");
            yield return ScUntil(() => EditorLogic.fetch != null && EditorLogic.fetch.ship != null && EditorLogic.fetch.ship.parts.Count > 0, 40, "editor craft");
            yield return Wait(5, "editor");
            var pvSite = HighLogic.CurrentGame.flightState.protoVessels.FirstOrDefault(v => v.persistentId == sitePid);
            double resRev = pvSite != null ? FfRes(pvSite) : -1;
            L($"{M}: reverted editor at '{EditorLogic.fetch.launchSiteName}' craft '{EditorLogic.fetch.ship.shipName}' {EditorLogic.fetch.ship.parts.Count} parts; jobs {ShipyardScenario.Instance?.Jobs.Count}; site res {resRev:F1} (before {resBefore:F1}, after charge {resAfter:F1})");
            Check(EditorLogic.fetch.launchSiteName == dock.Name && EditorLogic.fetch.ship.parts.Count == edParts && ScJob() == null && System.Math.Abs(resRev - resBefore) < 1, M + ": (b) Revert to VAB: site editor, craft loaded, job and charge undone");
            Shot("ff-revert-vab"); yield return Wait(1, "shot");
            FfMark("reverted-vab");

            // (b2) Launch again from the reverted editor, then Revert to VAB directly after the spawn.
            yield return SlLaunchClick(M + " 2");
            yield return StWaitScene(GameScenes.FLIGHT, "site launch 2");
            yield return ScUntil(() => ScJob() != null, 40, "job 2");
            var job2 = ScJob();
            if (job2 == null) { Check(false, M + ": job 2 started"); FfMark("done"); yield break; }
            yield return Wait(3, "scaffold 2");
            job2.WorkDone = job2.WorkRequired;
            yield return ScUntil(() => CraftSiteLaunch.Spawned != null && ScJob() == null, 50, "spawn 2");
            yield return Wait(5, "crew 2");
            L($"{M}: spawn 2 '{FlightGlobals.ActiveVessel?.vesselName}'; CanRevertToPrelaunch {FlightDriver.CanRevertToPrelaunch} ShipConfig {ShipConstruction.ShipConfig != null}");
            Check(FlightDriver.CanRevertToPrelaunch, M + ": (b2) Revert to VAB offered right after spawn");
            FlightDriver.RevertToPrelaunch(EditorFacility.VAB);
            yield return StWaitScene(GameScenes.EDITOR, "revert vab 2");
            yield return ScUntil(() => EditorLogic.fetch != null && EditorLogic.fetch.ship != null && EditorLogic.fetch.ship.parts.Count > 0, 40, "editor craft 2");
            yield return Wait(5, "editor 2");
            pvSite = HighLogic.CurrentGame.flightState.protoVessels.FirstOrDefault(v => v.persistentId == sitePid);
            resRev = pvSite != null ? FfRes(pvSite) : -1;
            L($"{M}: reverted editor 2 at '{EditorLogic.fetch.launchSiteName}' craft '{EditorLogic.fetch.ship.shipName}' {EditorLogic.fetch.ship.parts.Count} parts; site res {resRev:F1} (before {resBefore:F1})");
            Check(EditorLogic.fetch.launchSiteName == dock.Name && EditorLogic.fetch.ship.parts.Count == edParts && ScJob() == null && System.Math.Abs(resRev - resBefore) < 1, M + ": (b2) direct Revert to VAB: site editor, craft loaded, charge undone");
            Shot("ff-revert-vab-direct"); yield return Wait(1, "shot");
            FfMark("reverted-vab-direct");

            // (c) Edit Here on the site part, then Exit.
            yield return StToKsc();
            int idx = HighLogic.CurrentGame.flightState.protoVessels.FindIndex(v => v.persistentId == sitePid);
            FlightDriver.StartAndFocusVessel("persistent", idx);
            yield return StWaitScene(GameScenes.FLIGHT, "site flight");
            yield return ScUntil(() => FlightGlobals.ready && FlightGlobals.ActiveVessel != null && !FlightGlobals.ActiveVessel.packed, 40, "site vessel");
            yield return Wait(4, "settle");
            siteV = FlightGlobals.ActiveVessel;
            var cam = FlightCamera.fetch; cam.camHdg += 0.7f; cam.camPitch = 0.4f; cam.SetDistanceImmediate(60);
            yield return Wait(2, "camera");
            var mod = siteV.parts.SelectMany(p => p.Modules.OfType<ModuleConstructionSite>()).FirstOrDefault();
            Vector3d pos0 = siteV.GetWorldPos3D(); float hdg0 = cam.camHdg, pitch0 = cam.camPitch, dist0 = cam.Distance;
            Shot("ff-before-edit"); yield return Wait(1, "shot");
            if (mod == null) { Check(false, M + ": site module"); FfMark("done"); yield break; }
            mod.EditHere();
            yield return StWaitScene(GameScenes.EDITOR, "edit here");
            yield return ScUntil(() => EditorLogic.fetch != null && EditorLogic.fetch.ship != null, 40, "editor");
            yield return Wait(5, "editor");
            yield return OsClick(ScreenCenter(EditorLogic.fetch.exitBtn.gameObject), false);
            for (float t = Time.realtimeSinceStartup; HighLogic.LoadedScene == GameScenes.EDITOR && Time.realtimeSinceStartup - t < 15;) { yield return Wait(1, "exit"); yield return AiCloseDialogs(M + " exit"); }
            yield return ScUntil(() => HighLogic.LoadedScene == GameScenes.FLIGHT && FlightGlobals.ready && FlightGlobals.ActiveVessel != null && !FlightGlobals.ActiveVessel.packed, 40, "back in flight");
            yield return Wait(4, "settle");
            var bv = FlightGlobals.ActiveVessel; cam = FlightCamera.fetch;
            double moved = bv != null ? (bv.GetWorldPos3D() - pos0).magnitude : -1;
            L($"{M}: after exit scene {HighLogic.LoadedScene} vessel '{bv?.vesselName}' pid {bv?.persistentId} (site {sitePid}) moved {moved:F2} m; cam hdg {cam?.camHdg:F2}/{hdg0:F2} pitch {cam?.camPitch:F2}/{pitch0:F2} dist {cam?.Distance:F1}/{dist0:F1}");
            Check(HighLogic.LoadedScene == GameScenes.FLIGHT && bv != null && bv.persistentId == sitePid && moved < 1 && Mathf.Abs(cam.camHdg - hdg0) < 0.05f && Mathf.Abs(cam.Distance - dist0) < 2, M + ": (c) Edit Here then Exit returns to the same vessel, place and camera");
            Shot("ff-after-exit"); yield return Wait(1, "shot");
            L("FF: end");
            FfMark("done");
        }
    }
}
