using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using KSPShipyard;
using UnityEngine;

// Flag "shipyard-dev-scaffold" (PLAN §20/§20.1) on a fresh copy of saves/ManualTest: stock pad launch is instant; at the dock
// a site launch becomes a job with a scaffold; cancel removes it and refunds; a second launch is completed and its teardown
// frozen at 50 % for a shot; then the new craft is refitted at the dock through the altimeter's nearest-site route (a leaf
// part removed, so a refund), and that refit is cancelled: the refund is taken back and the original stays.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        static ShipyardJob ScJob() => ShipyardScenario.Instance?.Jobs.FirstOrDefault(j => j.SiteJob);

        IEnumerator ScUntil(System.Func<bool> c, float max, string what)
        {
            for (float t = Time.realtimeSinceStartup; !c() && Time.realtimeSinceStartup - t < max;) yield return new WaitForSeconds(0.25f);
            if (!c()) L("SC: timed out waiting for " + what);
        }

        IEnumerator ScDockLaunch(string M, string tag)
        {
            var dock = CraftSites.All().FirstOrDefault(x => x.Display.StartsWith("Kerbin Ship Yard") && x.Editor == "VAB");
            yield return StOpen(Object.FindObjectOfType<VehicleAssemblyBuilding>(), M + " VAB dock");
            if (aiTimedOut) yield break;
            dock = CraftSites.All().FirstOrDefault(x => x.Display.StartsWith("Kerbin Ship Yard") && x.Editor == "VAB");
            yield return StPick(M, dock.Name, tag + "-site");
            yield return LtLoadDialog(M, tag + "-load", "Kerbal X");
            yield return Wait(3, "craft");
            yield return AiCloseDialogs(M);
            yield return SlLaunchClick(M);
            yield return StWaitScene(GameScenes.FLIGHT, tag + " launch");
            yield return ScUntil(() => ScJob() != null && Scaffolding.Events.Any(e => e.Contains("collider(s) ->")), 40, "job + scaffold");
        }

        IEnumerator ScaffoldTest()
        {
            const string M = "SC";
            yield return new WaitForSeconds(5);
            string root = KSPUtil.ApplicationRootPath, src = Path.Combine(root, "saves/ManualTest"), dst = Path.Combine(root, "saves/" + StSave);
            if (Directory.Exists(dst)) Directory.Delete(dst, true);
            foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories)) { var d = Path.Combine(dst, f.Substring(src.Length + 1)); Directory.CreateDirectory(Path.GetDirectoryName(d)); File.Copy(f, d); }
            var sfsPath = Path.Combine(dst, "persistent.sfs");
            var sfs = ConfigNode.Load(sfsPath);
            var game = sfs.GetNode("GAME");
            var fs = game.GetNode("FLIGHTSTATE");
            foreach (var vn in fs.GetNodes("VESSEL"))
            {
                if (vn.GetValue("name") == "Kerbin Ship Yard - Alpha") SlFill(vn.GetNodes("PART")[0]);
                if (vn.GetValue("landedAt") == "LaunchPad") { fs.RemoveNode(vn); L(M + ": removed '" + vn.GetValue("name") + "' from the LaunchPad in the copy"); }
            }
            sfs.Save(sfsPath);
            var g = GamePersistence.LoadGame("persistent", StSave, true, false);
            HighLogic.SaveFolder = StSave; HighLogic.CurrentGame = g; g.Start();
            yield return StWaitScene(GameScenes.SPACECENTER, "start");
            if (aiTimedOut) yield break;
            ImmersiveEditor.Enabled = true; stockEditorVisit = true;
            yield return Wait(3, "ksc");

            // ---- 4. stock pad: instant, no job.
            Step(M + " stock");
            yield return StOpen(Object.FindObjectOfType<VehicleAssemblyBuilding>(), M + " VAB stock");
            if (aiTimedOut) yield break;
            if (CraftSites.IsSite(EditorLogic.fetch.launchSiteName)) { var ls = typeof(EditorLogic).GetMethod("setLaunchSite", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, new[] { typeof(string) }, null); ls?.Invoke(EditorLogic.fetch, new object[] { "LaunchPad" }); }
            yield return LtLoadDialog(M, "sc-stock-load");
            yield return Wait(2, "craft"); yield return AiCloseDialogs(M);
            float t0 = Time.realtimeSinceStartup;
            yield return SlLaunchClick(M);
            yield return StWaitScene(GameScenes.FLIGHT, "stock");
            yield return ScUntil(() => FlightGlobals.ActiveVessel != null && !FlightGlobals.ActiveVessel.packed, 30, "stock vessel");
            var sv = FlightGlobals.ActiveVessel;
            L(M + ": stock launch '" + sv?.vesselName + "' at '" + sv?.landedAt + "' in " + (Time.realtimeSinceStartup - t0).ToString("F1") + " s; site jobs " + (ScJob() != null));
            Check(sv != null && sv.landedAt.Contains("LaunchPad") && ScJob() == null && CraftSiteLaunch.Events.Count == 0, M + ": 4 stock pad launch is instant (no job)");
            Shot("sc-stock"); yield return Wait(1, "shot");
            sv.Die(); yield return Wait(1, "die");
            yield return StToKsc();

            // ---- 2. dock launch -> job + scaffold; cancel.
            Step(M + " cancel");
            yield return ScDockLaunch(M, "sc-c1");
            var job = ScJob();
            Check(job != null, M + ": dock launch made a site job (" + job?.Describe() + ")");
            if (job == null) yield break;
            Locate(job, out var site);
            yield return Wait(3, "scaffold shows");
            var before = SlHave(site);
            Shot("sc-cancel-before"); yield return Wait(1, "shot");
            ShipyardScenario.Instance.DoCancel(job);
            yield return ScUntil(() => Scaffolding.Events.Any(e => e.Contains("cancelled")), 10, "scaffold removed");
            var after = SlHave(site);
            L(M + ": cancel: site before " + SlStr(before) + " after " + SlStr(after) + "; scaffold events " + string.Join(" | ", Scaffolding.Events.ToArray()));
            Check(ScJob() == null && Scaffolding.Events.Any(e => e.Contains("cancelled")) && after.TryGetValue("Ore", out double oa) && oa > before["Ore"] + 1, M + ": 2 cancel removed the scaffold and refunded Ore");
            Shot("sc-cancel-after"); yield return Wait(1, "shot");
            yield return StToKsc();

            // ---- 1. launch again, complete; teardown frozen at 50 %.
            Step(M + " teardown");
            Scaffolding.Events.Clear(); CraftSiteLaunch.Events.Clear(); CraftSiteLaunch.Spawned = null;
            yield return ScDockLaunch(M, "sc-t1");
            job = ScJob();
            if (job == null) { Check(false, M + ": second job"); yield break; }
            yield return Wait(3, "scaffold");
            Scaffolding.DevFreezeHalf = true;
            job.WorkDone = job.WorkRequired;
            yield return ScUntil(() => Scaffolding.Events.Contains("frozen"), 40, "frozen");
            Check(Scaffolding.Events.Contains("frozen"), M + ": 1 teardown frozen at 50 %");
            Shot("sc-teardown-50"); yield return Wait(1.5f, "shot");
            Scaffolding.DevFreezeHalf = false;
            yield return ScUntil(() => Scaffolding.Events.Contains("teardown done") && CraftSiteLaunch.Spawned != null, 30, "teardown done");
            var nv = CraftSiteLaunch.Spawned;
            Check(nv != null && Scaffolding.Events.Contains("teardown done"), M + ": 1 craft spawned, teardown done");
            if (nv == null) yield break;
            yield return Wait(3, "settle");

            // ---- 3. refit at the dock through the nearest-site route.
            Step(M + " refit");
            FlightGlobals.SetActiveVessel(nv); yield return Wait(2, "active");
            var crew0 = nv.GetVesselCrew().Select(c => c.name).ToList(); uint pid0 = nv.persistentId;
            var nr = typeof(ShipyardScenario).Assembly.GetType("KSPShipyard.NearestRefit");
            var target = nr.GetMethod("Find", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { nv });
            Check(target != null, M + ": nearest site found for the refit");
            if (target == null) yield break;
            nr.GetMethod("Go", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new[] { target });
            yield return StWaitScene(GameScenes.EDITOR, "refit editor");
            yield return Wait(6, "refit loads");
            var el = EditorLogic.fetch;
            var leaf = el.ship.parts.Where(p => p.children.Count == 0 && p.parent != null && p.CrewCapacity == 0).OrderBy(p => p.mass).FirstOrDefault();
            L(M + ": refit in editor: " + el.ship.parts.Count + " parts; removing " + leaf?.partInfo.name);
            if (leaf != null) { leaf.parent.removeChild(leaf); el.ship.Remove(leaf); Object.Destroy(leaf.gameObject); GameEvents.onEditorShipModified.Fire(el.ship); }
            yield return Wait(2, "modified");
            Shot("sc-refit-editor"); yield return Wait(1, "shot");
            CraftSiteLaunch.Events.Clear(); CraftSiteLaunch.Spawned = null; Scaffolding.Events.Clear();
            yield return SlLaunchClick(M);
            yield return StWaitScene(GameScenes.FLIGHT, "refit launch");
            yield return ScUntil(() => CraftSiteLaunch.Events.Any(e => e.StartsWith("construction job")) || CraftSiteLaunch.Spawned != null, 30, "refit job");
            L(M + ": refit events " + string.Join(" | ", CraftSiteLaunch.Events.ToArray()));
            job = ScJob();
            var orig = FlightGlobals.Vessels.FirstOrDefault(v => v.persistentId == pid0);
            Check(CraftSiteLaunch.Events.Any(e => e.Contains("(0 of ")), M + ": 3 refit work counts only changed parts (a removal: 0 to build)");
            if (job != null)
            {
                Check(orig != null, M + ": 3 original stays while the refit job runs");
                Locate(job, out site);
                var b2 = SlHave(site);
                L(M + ": refit job refunded [" + SlStr(job.Refunded) + "]");
                ShipyardScenario.Instance.DoCancel(job);
                yield return Wait(2, "cancel");
                var a2 = SlHave(site);
                L(M + ": refit cancel: site before " + SlStr(b2) + " after " + SlStr(a2));
                Check(ScJob() == null && FlightGlobals.Vessels.Any(v => v.persistentId == pid0), M + ": 3 refit cancel: job gone, original stays");
                Shot("sc-refit-cancel"); yield return Wait(1, "shot");
            }
            else
            {
                yield return ScUntil(() => CraftSiteLaunch.Spawned != null, 20, "refit spawn");
                var rv = CraftSiteLaunch.Spawned;
                var crew1 = rv != null ? rv.GetVesselCrew().Select(c => c.name).ToList() : new List<string>();
                L(M + ": refit completed at once (no work); crew " + string.Join(", ", crew0.ToArray()) + " -> " + string.Join(", ", crew1.ToArray()) + "; original present " + FlightGlobals.Vessels.Any(v => v.persistentId == pid0));
                Check(rv != null && crew0.All(crew1.Contains) && !FlightGlobals.Vessels.Any(v => v.persistentId == pid0), M + ": 3 refit replaced the original, crew in the new craft");
                Shot("sc-refit-done"); yield return Wait(1, "shot");
            }
            L("SC: end");
        }

        static void Locate(ShipyardJob job, out Vessel v) => ShipyardScenario.Locate(job, out v, out _, out _);
    }
}
