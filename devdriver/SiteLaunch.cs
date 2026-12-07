using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KSPShipyard;
using UnityEngine;

// Flag "shipyard-dev-site-launch" (PLAN §15/§16 launching from craft sites): a fresh copy of saves/ManualTest, with fuel and Ore
// put aboard the dock and the Minimus pad in the copy (they carry none). Stock: Kerbal X launched from the LaunchPad with a real
// click (stock crew, funds). A Construction Flag launched and given resources in flight. Then at each craft site (the dock, the
// Minimus pad, the flag) Kerbal X is loaded with the real Load dialog and launched with a real click on Launch; in flight the
// site's resources, the crew and the craft's pose against the site are checked for 12 s.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        static readonly string[] SlRes = { "Ore", "LiquidFuel", "Oxidizer", "MonoPropellant", "ElectricCharge", "Food", "Water", "Oxygen", "Nitrogen", "Hydrogen", "Ammonia", "Shielding", "SolidFuel" };

        const string SlCrew = "Valentina Kerman";

        void SlFill(ConfigNode partNode)
        {
            foreach (var r in SlRes)
            {
                if (PartResourceLibrary.Instance.GetDefinition(r) == null) continue;
                var n = partNode.AddNode("RESOURCE");
                n.AddValue("name", r); n.AddValue("amount", 50000); n.AddValue("maxAmount", 50000); n.AddValue("flowState", true);
                n.AddValue("isTweakable", true); n.AddValue("hideFlow", false); n.AddValue("isVisible", true); n.AddValue("flowMode", "Both");
            }
        }

        static Dictionary<string, double> SlHave(Vessel v)
        {
            var d = new Dictionary<string, double>();
            foreach (var p in v.parts) foreach (var r in p.Resources) { d.TryGetValue(r.resourceName, out double h); d[r.resourceName] = h + r.amount; }
            return d;
        }

        static string SlStr(Dictionary<string, double> d) => string.Join(", ", d.Where(kv => SlRes.Contains(kv.Key)).Select(kv => kv.Key + " " + kv.Value.ToString("F1")).ToArray());

        IEnumerator SlLaunchClick(string M)
        {
            yield return OsClick(ScreenCenter(EditorLogic.fetch.launchBtn.gameObject), false);
            for (float t = Time.realtimeSinceStartup; HighLogic.LoadedScene == GameScenes.EDITOR && Time.realtimeSinceStartup - t < 10;)
            {
                yield return Wait(1, "launch");
                yield return AiCloseDialogs(M + " launch");
            }
        }

        IEnumerator SiteLaunch()
        {
            const string M = "SL";
            yield return new WaitForSeconds(5);
            string root = KSPUtil.ApplicationRootPath, src = Path.Combine(root, "saves/ManualTest"), dst = Path.Combine(root, "saves/" + StSave);
            if (Directory.Exists(dst)) Directory.Delete(dst, true);
            foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories)) { var d = Path.Combine(dst, f.Substring(src.Length + 1)); Directory.CreateDirectory(Path.GetDirectoryName(d)); File.Copy(f, d); }
            // Test setup in the copy only: the sites carry no fuel or Ore.
            var sfsPath = Path.Combine(dst, "persistent.sfs");
            var sfs = ConfigNode.Load(sfsPath);
            var game = sfs.GetNode("GAME");
            foreach (var vn in game.GetNode("FLIGHTSTATE").GetNodes("VESSEL"))
            {
                string name = vn.GetValue("name");
                if (name != "Kerbin Ship Yard - Alpha" && name != "Minimus Launch Pad - Alpha") continue;
                SlFill(vn.GetNodes("PART")[0]);
                L(M + ": resources put aboard '" + name + "' in the copy");
                if (name != "Kerbin Ship Yard - Alpha") continue;
                // Crew transfer test: a Mk1 pod with Valentina aboard the dock (cloned from its last part, so it has a parent).
                var parts = vn.GetNodes("PART");
                var pod = parts[parts.Length - 1].CreateCopy();
                foreach (var sub in pod.GetNodes()) pod.RemoveNode(sub);
                pod.SetValue("name", "mk1pod.v2");
                pod.SetValue("uid", "1234567");
                pod.SetValue("persistentId", "77123123");
                pod.RemoveValues("crew");
                pod.AddValue("crew", SlCrew);
                vn.AddNode(pod);
                foreach (var k in game.GetNode("ROSTER").GetNodes("KERBAL"))
                    if (k.GetValue("name") == SlCrew) k.SetValue("state", "Assigned");
                L(M + ": pod with " + SlCrew + " added to '" + name + "' in the copy");
            }
            sfs.Save(sfsPath);
            var g = GamePersistence.LoadGame("persistent", StSave, true, false);
            HighLogic.SaveFolder = StSave;
            HighLogic.CurrentGame = g;
            g.Start();
            yield return StWaitScene(GameScenes.SPACECENTER, "start");
            if (aiTimedOut) yield break;
            ImmersiveEditor.Enabled = true;
            stockEditorVisit = true;
            yield return Wait(3, "ksc");

            CraftSiteLaunch.DevStripClamps = File.Exists(Path.Combine(root, "shipyard-dev-site-noclamps"));
            bool quick = File.Exists(Path.Combine(root, "shipyard-dev-site-quick"));
            if (!quick) {
            // ---- stock pad: stock funds and the stock crew assignment.
            Step(M + " stock");
            yield return StOpen(Object.FindObjectOfType<VehicleAssemblyBuilding>(), M + " VAB (stock)");
            if (aiTimedOut) yield break;
            Check(!CraftSites.IsSite(EditorLogic.fetch.launchSiteName), M + ": stock site '" + EditorLogic.fetch.launchSiteName + "' selected");
            yield return LtLoadDialog(M, "sl-stock-load");
            yield return Wait(2, "craft");
            yield return AiCloseDialogs(M);
            double funds0 = Funding.Instance != null ? Funding.Instance.Funds : double.NaN;
            var assigned = DesignCrewNames();
            L(M + ": stock editor crew " + string.Join(", ", assigned) + "; funds " + funds0 + " (mode " + HighLogic.CurrentGame.Mode + ")");
            yield return SlLaunchClick(M);
            yield return StWaitScene(GameScenes.FLIGHT, "stock launch");
            if (aiTimedOut) yield break;
            yield return Wait(6, "stock settles");
            var sv = FlightGlobals.ActiveVessel;
            var sc = sv.GetVesselCrew().Select(c => c.name).ToList();
            double funds1 = Funding.Instance != null ? Funding.Instance.Funds : double.NaN;
            L(M + ": stock launch '" + sv.vesselName + "' at '" + sv.landedAt + "', crew " + string.Join(", ", sc.ToArray()) + "; funds " + funds0 + " -> " + funds1);
            Check(sv.landedAt.Contains("LaunchPad") && sc.Count > 0 && assigned.All(sc.Contains), M + ": stock LaunchPad launch with the stock crew assignment");
            Check(HighLogic.CurrentGame.Mode != Game.Modes.CAREER || funds1 < funds0, M + ": stock funds charged (career) / sandbox has no funds");
            Check(CraftSiteLaunch.Events.Count == 0, M + ": the site provider was not used at the stock pad");
            Shot("sl-stock-flight");
            yield return Wait(1, "shot");
            sv.Die();
            yield return Wait(1, "removed");

            // ---- the flag site (launched from the pad, then given resources).
            Step(M + " flag");
            yield return StToKsc();
            yield return StOpen(Object.FindObjectOfType<VehicleAssemblyBuilding>(), M + " VAB (flag)");
            if (aiTimedOut) yield break;
            if (EditorLogic.RootPart != null)
            {
                // The editor reopened with the last craft: New, with a real click.
                yield return OsClick(ScreenCenter(EditorLogic.fetch.newBtn.gameObject), false);
                yield return Wait(1, "new");
                yield return AiCloseDialogs(M + " new");
                yield return Wait(1, "new");
                Check(EditorLogic.RootPart == null, M + ": New cleared the editor");
            }
            yield return StPlaceRoot(M, "KSPShipyard.ConstructionFlag");
            yield return SlLaunchClick(M);
            yield return StWaitScene(GameScenes.FLIGHT, "flag launch");
            if (aiTimedOut) yield break;
            yield return Wait(8, "flag settles");
            var flag = FlightGlobals.ActiveVessel?.FindPartModulesImplementing<ModuleConstructionSite>().FirstOrDefault();
            Check(flag != null, M + ": flag vessel in flight");
            if (flag != null)
            {
                FlightGlobals.ActiveVessel.vesselName = "Flag Site";
                var pn = new ConfigNode("PART"); SlFill(pn);
                foreach (var rn in pn.GetNodes("RESOURCE")) flag.part.AddResource(rn);
                flag.Check();
                L(M + ": flag resources " + SlStr(SlHave(flag.vessel)));
            }
            yield return StToKsc();
            }

            string[] want = { "Kerbin Ship Yard", "Minimus Launch Pad", "Flag Site" };
            string[] tags = { "sl-dock", "sl-pad", "sl-flag" };
            for (int i = 0; i < (quick ? 2 : want.Length); i++)
            {
                Step(M + " " + want[i]);
                yield return StOpen(Object.FindObjectOfType<VehicleAssemblyBuilding>(), M + " VAB " + want[i]);
                if (aiTimedOut) yield break;
                var s = CraftSites.All().FirstOrDefault(x => x.Display.StartsWith(want[i]) && x.Editor == "VAB");
                Check(s != null, M + ": site " + want[i] + " listed");
                if (s == null) { yield return StToKsc(); continue; }
                yield return StPick(M, s.Name, tags[i] + "-site");
                yield return LtLoadDialog(M, tags[i] + "-load");
                yield return Wait(3, "craft");
                yield return AiCloseDialogs(M);
                var before = CraftSiteLaunch.Have(s.Vessel);
                var siteCrew = s.Vessel.GetVesselCrew().Select(c => c.name).ToList();
                L(M + ": " + want[i] + " before: " + SlStr(before) + "; site crew [" + string.Join(", ", siteCrew.ToArray()) + "]; editor crew [" + string.Join(", ", DesignCrewNames()) + "]");
                Shot(tags[i] + "-editor");
                yield return Wait(1, "shot");
                CraftSiteLaunch.Events.Clear();
                CraftSiteLaunch.Spawned = null;
                yield return SlLaunchClick(M);
                yield return StWaitScene(GameScenes.FLIGHT, want[i] + " launch");
                if (aiTimedOut) { L(M + ": events " + string.Join(" | ", CraftSiteLaunch.Events.ToArray())); yield break; }
                // 30 s without a new step of the launch (the site vessel loading, the charge, the parts starting) is a stall.
                for (float t = Time.realtimeSinceStartup; CraftSiteLaunch.Spawned == null && Time.realtimeSinceStartup - t < 30 && !CraftSiteLaunch.Events.Any(e => e.StartsWith("failed"));)
                {
                    int n0 = CraftSiteLaunch.Events.Count;
                    yield return new WaitForSeconds(0.5f);
                    if (CraftSiteLaunch.Events.Count != n0) t = Time.realtimeSinceStartup;
                }
                var nv = CraftSiteLaunch.Spawned;
                Check(nv != null, M + ": " + want[i] + " craft spawned (" + string.Join(" | ", CraftSiteLaunch.Events.ToArray()) + ")");
                if (nv == null) { Shot(tags[i] + "-nospawn"); yield return Wait(1, "shot"); yield return StToKsc(); continue; }
                var site = FlightGlobals.Vessels.FirstOrDefault(v => v.persistentId == s.Vessel.persistentId);
                yield return Wait(1.5f, "settle");
                Shot(tags[i] + "-flight-0");
                Vector3 rel0 = site.transform.InverseTransformPoint(nv.transform.position);
                int parts0 = nv.parts.Count, siteParts0 = site.parts.Count;
                float maxRelV = 0, maxMove = 0;
                float maxDist = 0;
                for (int k = 0; k < 30; k++)
                {
                    yield return new WaitForSeconds(0.5f);
                    if (nv == null || site == null) break;
                    maxRelV = Mathf.Max(maxRelV, (float)(nv.obt_velocity - site.obt_velocity).magnitude);
                    maxMove = Mathf.Max(maxMove, (site.transform.InverseTransformPoint(nv.transform.position) - rel0).magnitude);
                    maxDist = Mathf.Max(maxDist, (nv.transform.position - site.transform.position).magnitude);
                    if (k % 6 == 5) L(M + ": " + want[i] + " t=" + (k + 1) / 2f + " s dist " + (nv.transform.position - site.transform.position).magnitude.ToString("F2") + " m, rel v " + (nv.obt_velocity - site.obt_velocity).magnitude.ToString("F3") + " sit " + nv.situation + "/" + site.situation);
                }
                bool alive = nv != null && site != null;
                Check(alive && FlightGlobals.ActiveVessel == nv, M + ": " + want[i] + " new craft is the active vessel and both survive");
                if (!alive) continue;
                var after = SlHave(site);
                var used = before.Keys.ToDictionary(k => k, k => before[k] - (after.TryGetValue(k, out double a) ? a : 0));
                L(M + ": " + want[i] + " after: " + SlStr(after) + "; taken " + SlStr(used));
                Check(used.TryGetValue("Ore", out double ore) && ore > 1 && used.TryGetValue("LiquidFuel", out double lf) && lf > 1, M + ": " + want[i] + " Ore and fuel taken from the site");
                var crew = nv.GetVesselCrew().Select(c => c.name).ToList();
                L(M + ": " + want[i] + " craft crew [" + string.Join(", ", crew.ToArray()) + "]");
                Check(crew.All(siteCrew.Contains), M + ": " + want[i] + " crew only from the site (" + crew.Count + " aboard, site had " + siteCrew.Count + ")");
                if (siteCrew.Contains(SlCrew))
                    Check(crew.Contains(SlCrew) && !site.GetVesselCrew().Any(c => c.name == SlCrew), M + ": " + want[i] + " " + SlCrew + " moved from the site to the new craft");
                if (want[i] == "Kerbin Ship Yard")
                    Check(nv.situation == Vessel.Situations.ORBITING && site.situation == Vessel.Situations.ORBITING, M + ": dock craft is ORBITING (" + nv.situation + ")");
                L(M + ": " + want[i] + " stability: parts " + parts0 + " -> " + nv.parts.Count + ", site parts " + siteParts0 + " -> " + site.parts.Count + ", max rel speed " + maxRelV.ToString("F3") + " m/s, max move " + maxMove.ToString("F3") + " m, max dist " + maxDist.ToString("F2") + " m, sit " + nv.situation + ", dist to site root " + (nv.transform.position - site.transform.position).magnitude.ToString("F1") + " m");
                Check(nv.parts.Count == parts0 && site.parts.Count == siteParts0 && maxRelV < 1f && maxMove < 1f, M + ": " + want[i] + " stable for 15 s at the site");
                Shot(tags[i] + "-flight-15");
                yield return Wait(1, "shot");
                yield return StToKsc();
            }
        }

        static string[] DesignCrewNames()
        {
            var m = ShipConstruction.ShipManifest;
            return m == null ? new string[0] : m.GetAllCrew(false).Where(c => c != null).Select(c => c.name).ToArray();
        }
    }
}
