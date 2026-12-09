using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using KSPShipyard;
using UnityEngine;

// Flag "shipyard-dev-siteapp" (PLAN §9.3/§20.1) on a fresh copy of saves/ManualTest: the Shipyard app at a craft site (cost,
// work, time, blockers), launch blocked with no engineer aboard the site, allowed once one is, and no app at the stock pad.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        const string SaSave = "shipyard-dev-siteapp";

        IEnumerator SaClickApp(string M)
        {
            var app = ShipyardApp.Instance;
            var b = app?.appLauncherButton;
            if (b == null) { Check(false, M + ": app button exists"); yield break; }
            yield return OsClick(ScreenCenter(b.gameObject), false);
            MoveCursor(new Vector2(Screen.width * 0.4f, Screen.height * 0.5f));
            yield return Wait(1.5f, "app opens");
        }

        IEnumerator SiteAppTest()
        {
            const string M = "SA";
            yield return new WaitForSeconds(5);
            string root = KSPUtil.ApplicationRootPath, src = Path.Combine(root, "saves/ManualTest"), dst = Path.Combine(root, "saves/" + SaSave);
            if (Directory.Exists(dst)) Directory.Delete(dst, true);
            foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories)) { var d = Path.Combine(dst, f.Substring(src.Length + 1)); Directory.CreateDirectory(Path.GetDirectoryName(d)); File.Copy(f, d); }
            var sfsPath = Path.Combine(dst, "persistent.sfs");
            var sfs = ConfigNode.Load(sfsPath);
            var fs = sfs.GetNode("GAME").GetNode("FLIGHTSTATE");
            foreach (var vn in fs.GetNodes("VESSEL"))
            {
                if (vn.GetValue("name") == "Kerbin Ship Yard - Alpha") SlFill(vn.GetNodes("PART")[0]);
                if (vn.GetValue("landedAt") == "LaunchPad") fs.RemoveNode(vn);
            }
            sfs.Save(sfsPath);
            var g = GamePersistence.LoadGame("persistent", SaSave, true, false);
            HighLogic.SaveFolder = SaSave; HighLogic.CurrentGame = g; g.Start();
            yield return StWaitScene(GameScenes.SPACECENTER, "start");
            if (aiTimedOut) yield break;
            ImmersiveEditor.Enabled = true; stockEditorVisit = true;
            yield return Wait(3, "ksc");

            // ---- stock pad: no app button, instant launch.
            Step(M + " stock");
            yield return StOpen(Object.FindObjectOfType<VehicleAssemblyBuilding>(), M + " VAB stock");
            if (aiTimedOut) yield break;
            if (CraftSites.IsSite(EditorLogic.fetch.launchSiteName)) { var ls = typeof(EditorLogic).GetMethod("setLaunchSite", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, new[] { typeof(string) }, null); ls?.Invoke(EditorLogic.fetch, new object[] { "LaunchPad" }); }
            yield return LtLoadDialog(M, "sa-stock-load");
            yield return Wait(2, "craft"); yield return AiCloseDialogs(M);
            L(M + ": stock site '" + EditorLogic.fetch.launchSiteName + "': app " + (ShipyardApp.Instance != null) + " button shown " + ShipyardApp.Instance?.ButtonShown);
            Check(ShipyardApp.Instance == null || !ShipyardApp.Instance.ButtonShown, M + ": stock pad shows no Shipyard app button");
            Shot("sa-stock-editor"); yield return Wait(1, "shot");
            float t0 = Time.realtimeSinceStartup;
            yield return SlLaunchClick(M);
            yield return StWaitScene(GameScenes.FLIGHT, "stock");
            yield return ScUntil(() => FlightGlobals.ActiveVessel != null && !FlightGlobals.ActiveVessel.packed, 30, "stock vessel");
            var sv = FlightGlobals.ActiveVessel;
            Check(sv != null && sv.landedAt.Contains("LaunchPad") && ScJob() == null, M + ": stock pad launch is instant (" + (Time.realtimeSinceStartup - t0).ToString("F1") + " s, no job)");
            sv?.Die(); yield return Wait(1, "die");
            yield return StToKsc();

            // ---- craft site, no engineers: app lists the blocker; launch refused.
            Step(M + " site blocked");
            yield return StOpen(Object.FindObjectOfType<VehicleAssemblyBuilding>(), M + " VAB dock");
            if (aiTimedOut) yield break;
            var dock = CraftSites.All().FirstOrDefault(x => x.Display.StartsWith("Kerbin Ship Yard") && x.Editor == "VAB");
            if (dock == null) { Check(false, M + ": dock site listed"); yield break; }
            yield return StPick(M, dock.Name, "sa-site");
            yield return LtLoadDialog(M, "sa-load", "Kerbal X");
            yield return Wait(3, "craft"); yield return AiCloseDialogs(M);
            var app = ShipyardApp.Instance;
            Check(app != null && app.ButtonShown, M + ": craft site shows the Shipyard app button");
            yield return SaClickApp(M);
            app?.Refresh();
            string txt = app?.Text ?? "";
            L(M + ": app (blocked) panel shown " + app?.PanelShown + ":\n" + txt);
            Check(app != null && app.PanelShown && txt.Contains("Work") && txt.Contains("Estimated time") && txt.Contains("Cost") && txt.Contains("Launch is blocked") && txt.Contains("no kerbal who can build"),
                M + ": app window lists cost, work, time and the no-engineer blocker");
            Shot("sa-app-blocked"); yield return Wait(1.5f, "shot");
            CraftSiteLaunch.Events.Clear();
            yield return OsClick(ScreenCenter(EditorLogic.fetch.launchBtn.gameObject), false);
            yield return Wait(1, "message");
            Shot("sa-block-msg"); yield return Wait(2, "shot");
            L(M + ": launch events " + string.Join(" | ", CraftSiteLaunch.Events.ToArray()));
            Check(HighLogic.LoadedScene == GameScenes.EDITOR && CraftSiteLaunch.Events.Any(e => e.StartsWith("refused") && e.Contains("no kerbal who can build")) && ScJob() == null,
                M + ": launch with no engineer aboard is refused with a message");

            // ---- add an engineer to the site (the copy only): app OK, launch starts a job.
            Step(M + " site ok");
            var k = HighLogic.CurrentGame.CrewRoster.GetNewKerbal(ProtoCrewMember.KerbalType.Crew);
            KerbalRoster.SetExperienceTrait(k, KerbalRoster.engineerTrait);
            k.rosterStatus = ProtoCrewMember.RosterStatus.Assigned;
            var site = CraftSites.Find(dock.Name);
            var pp = site.Vessel.protoPartSnapshots.FirstOrDefault(p => p.partInfo != null && p.partInfo.partPrefab.CrewCapacity > p.protoModuleCrew.Count) ?? site.Part;
            k.seatIdx = pp.protoModuleCrew.Count; pp.protoModuleCrew.Add(k); pp.protoCrewNames.Add(k.name);
            (typeof(ProtoVessel).GetField("crew", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(site.Vessel) as System.Collections.Generic.List<ProtoCrewMember>)?.Add(k);
            L(M + ": added engineer " + k.name + " (" + k.experienceTrait?.TypeName + ") to " + pp.partName + "; site crew " + string.Join(", ", site.Vessel.GetVesselCrew().Select(c => c.name).ToArray()));
            yield return Wait(1, "refresh");
            if (app != null && !app.PanelShown) yield return SaClickApp(M);
            app?.Refresh();
            txt = app?.Text ?? "";
            L(M + ": app (ok):\n" + txt);
            Check(txt.Contains("Ready: Launch"), M + ": app shows Ready once an engineer is aboard");
            Shot("sa-app-ok"); yield return Wait(1.5f, "shot");
            CraftSiteLaunch.Events.Clear();
            yield return SlLaunchClick(M);
            yield return StWaitScene(GameScenes.FLIGHT, "site launch");
            yield return ScUntil(() => ScJob() != null, 40, "job");
            L(M + ": launch events " + string.Join(" | ", CraftSiteLaunch.Events.ToArray()) + "; job " + ScJob()?.Describe());
            Check(ScJob() != null, M + ": with an engineer aboard, launch proceeds and the job starts");
            yield return Wait(3, "scaffold");
            Shot("sa-job"); yield return Wait(1, "shot");
            L("SA: end");
        }
    }
}
