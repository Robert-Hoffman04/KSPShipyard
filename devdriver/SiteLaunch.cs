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
            // Flag run: the flag placed and launched, then the Minimus pad (a flight round-trip before the next building click),
            // then the flag site in the SPH (forward = the flag's arrow) and in the VAB.
            bool flagRun = File.Exists(Path.Combine(root, "shipyard-dev-site-flagrun"));
            if (!quick) {
            if (!flagRun) {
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
            }

            // ---- the flag site (launched from the pad, then given resources).
            Step(M + " flag");
            yield return StToKsc();
            // Flag run: the flag is placed from the SPH, so it stands on the runway (flat open ground, not the pad's hardware).
            if (flagRun) yield return StOpen(Object.FindObjectOfType<SpacePlaneHangarBuilding>(), M + " SPH (flag)");
            else yield return StOpen(Object.FindObjectOfType<VehicleAssemblyBuilding>(), M + " VAB (flag)");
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
            if (flagRun && EditorLogic.RootPart != null)
            {
                // The SPH places a root part pitched onto its side (part up along the hangar's +Z, as a plane's nose): stand
                // the flag up (VAB orientation) so it stands upright on the runway.
                L(M + ": flag root up in the SPH " + EditorLogic.RootPart.transform.up + "; set upright");
                EditorLogic.RootPart.transform.rotation = Quaternion.identity;
                yield return Wait(1, "upright");
            }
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
            if (flagRun)
            {
                yield return SlSite(M, "Minimus Launch Pad", "sl-pad", Object.FindObjectOfType<VehicleAssemblyBuilding>(), "VAB", "Kerbal X");
                if (aiTimedOut) yield break;
                // The flag starts as a VAB site; after the VAB launch, with the flag's real part menu, it becomes an SPH site.
                yield return SlSite(M, "Flag Site", "sl-flag-vab", Object.FindObjectOfType<VehicleAssemblyBuilding>(), "VAB", "Kerbal X", true, () => SlFlagPaw(M, "SPH"));
                if (aiTimedOut) yield break;
                yield return SlSite(M, "Flag Site", "sl-flag-sph", Object.FindObjectOfType<SpacePlaneHangarBuilding>(), "SPH", "E42", true);
                yield break;
            }
            for (int i = 0; i < (quick ? 2 : want.Length); i++)
                yield return SlSite(M, want[i], tags[i], Object.FindObjectOfType<VehicleAssemblyBuilding>(), "VAB", "Kerbal X");
        }

        /// <summary>At the craft site named want: open the editor with a real building click, pick the site, load the craft with
        /// the Load dialog, launch with a real click, then check the charge, the crew and 15 s of stability at the site.</summary>
        /// <summary>Test setup at the Space Center: the flag site's editor (its PAW option) set in the saved flag part.</summary>
        void SlFlagEditor(string ed)
        {
            foreach (var pv in HighLogic.CurrentGame.flightState.protoVessels)
                if (pv.vesselName == "Flag Site")
                    foreach (var pp in pv.protoPartSnapshots)
                        foreach (var m in pp.modules)
                            if (m.moduleName == nameof(ModuleConstructionSite)) { m.moduleValues.SetValue("siteEditor", ed, true); L("SL: flag site editor set to " + ed); }
            GamePersistence.SaveGame("persistent", StSave, SaveMode.OVERWRITE);
        }

        /// <summary>In flight: a real right-click on the flag, then real clicks on its Site editor arrow until it reads ed.</summary>
        IEnumerator SlFlagPaw(string M, string ed)
        {
            var site = FlightGlobals.Vessels.FirstOrDefault(v => v != null && v.loaded && v.vesselName == "Flag Site");
            var fp = site?.parts.FirstOrDefault(q => q.FindModuleImplementing<ModuleConstructionSite>() != null);
            Check(fp != null, M + ": flag loaded for its part menu");
            if (fp == null) yield break;
            // Test cleanup: the launched craft's leftovers (its launch clamps are separate vessels) block the view; the camera
            // goes to the flag.
            foreach (var v in FlightGlobals.Vessels.Where(v => v != null && v != site && v.loaded && (v.transform.position - site.transform.position).magnitude < 300).ToList()) v.Die();
            FlightGlobals.ForceSetActiveVessel(site);
            yield return Wait(2, "flag focus");
            FlightCamera.fetch.SetDistanceImmediate(8f);
            yield return Wait(1, "camera");
            var mod = fp.FindModuleImplementing<ModuleConstructionSite>();
            var cam = FlightCamera.fetch.mainCamera;
            var got = new List<string>();
            // In flight the editor is a part menu button ("Editor: VAB"), usable on the uncontrolled flag.
            if (mod.siteEditor != ed) yield return PawButton(w => (Vector2)cam.WorldToScreenPoint(w), fp, t => t.StartsWith("Editor"), "flag-paw", got, true);
            L(M + ": flag part menu button clicked: " + string.Join(",", got.ToArray()));
            var win = UIPartActionController.Instance.windows.Find(x => x != null && x.part == fp);
            yield return Wait(1, "menu");
            Shot("sl-flag-paw-" + ed.ToLowerInvariant());
            yield return Wait(1, "shot");
            Check(mod.siteEditor == ed, M + ": a real click in the flag's part menu set its editor to " + mod.siteEditor + " ('" + (win != null ? string.Join(" || ", win.ListItems.Where(i => i != null && i.gameObject.activeInHierarchy).Select(Texts).Where(t => t.Contains("Editor")).ToArray()) : "no menu") + "')");
            UIPartActionController.Instance.Deselect(true);
        }

        IEnumerator SlSite(string M, string want, string tag, SpaceCenterBuilding building, string ed, string craft, bool remove = false, System.Func<IEnumerator> afterRemove = null)
        {
            Step(M + " " + want);
            // After a flight round-trip KSP can leave its "Saving" input lock up at the Space Center, which blocks building
            // clicks; the earlier flow saved the game here (SlFlagEditor), which clears it. Wait briefly, then save as before.
            for (float t = Time.realtimeSinceStartup; InputLockManager.lockStack.ContainsKey("Saving") && Time.realtimeSinceStartup - t < 5;) yield return null;
            if (InputLockManager.lockStack.ContainsKey("Saving")) { L(M + ": 'Saving' input lock still up at the Space Center; saving the game"); GamePersistence.SaveGame("persistent", StSave, SaveMode.OVERWRITE); yield return Wait(1, "saved"); L(M + ": 'Saving' lock " + (InputLockManager.lockStack.ContainsKey("Saving") ? "still up" : "cleared")); }
            yield return StOpen(building, M + " " + ed + " " + want);
            if (aiTimedOut) yield break;
            var s = CraftSites.All().FirstOrDefault(x => x.Display.StartsWith(want) && x.Editor == ed);
            Check(s != null, M + ": site " + want + " listed");
            if (s == null) { yield return StToKsc(); yield break; }
            yield return StPick(M, s.Name, tag + "-site");
            yield return LtLoadDialog(M, tag + "-load", craft);
            yield return Wait(3, "craft");
            yield return AiCloseDialogs(M);
            var before = CraftSiteLaunch.Have(s.Vessel);
            var siteCrew = s.Vessel.GetVesselCrew().Select(c => c.name).ToList();
            L(M + ": " + want + " before: " + SlStr(before) + "; site crew [" + string.Join(", ", siteCrew.ToArray()) + "]; editor crew [" + string.Join(", ", DesignCrewNames()) + "]");
            Shot(tag + "-editor");
            yield return Wait(1, "shot");
            CraftSiteLaunch.Events.Clear();
            CraftSiteLaunch.Spawned = null;
            yield return SlLaunchClick(M);
            yield return StWaitScene(GameScenes.FLIGHT, want + " launch");
            if (aiTimedOut) { L(M + ": events " + string.Join(" | ", CraftSiteLaunch.Events.ToArray())); yield break; }
            // 30 s without a new step of the launch (the site vessel loading, the charge, the parts starting) is a stall.
            for (float t = Time.realtimeSinceStartup; CraftSiteLaunch.Spawned == null && Time.realtimeSinceStartup - t < 30 && !CraftSiteLaunch.Events.Any(e => e.StartsWith("failed"));)
            {
                int n0 = CraftSiteLaunch.Events.Count;
                yield return new WaitForSeconds(0.5f);
                if (CraftSiteLaunch.Events.Count != n0) t = Time.realtimeSinceStartup;
            }
            var nv = CraftSiteLaunch.Spawned;
            Check(nv != null, M + ": " + want + " craft spawned (" + string.Join(" | ", CraftSiteLaunch.Events.ToArray()) + ")");
            if (nv == null) { Shot(tag + "-nospawn"); yield return Wait(1, "shot"); yield return StToKsc(); yield break; }
            var site = FlightGlobals.Vessels.FirstOrDefault(v => v.persistentId == s.Vessel.persistentId);
            yield return Wait(1.5f, "settle");
            Shot(tag + "-flight-0");
            yield return Wait(0.5f, "shot");
            if (ed == "SPH")
            {
                // The flag's arrow is the site frame's +Z; an SPH craft's nose (root part up, as built in the SPH) must point along it.
                var sp = site.parts.FirstOrDefault(q => q.FindModuleImplementing<ModuleConstructionSite>() != null);
                if (sp != null)
                {
                    ModuleBuildPad.SiteFrameOf(sp, out _, out var fr);
                    Vector3 arrow = sp.transform.rotation * fr * Vector3.forward, nose = nv.rootPart.transform.up;
                    var am = sp.transform.Find("KSPShipyard site forward arrow");
                    Vector3 bodyUp = (nv.rootPart.transform.position - nv.mainBody.position).normalized;
                    Vector3 mesh = am != null ? am.TransformDirection(Vector3.forward) : Vector3.zero;   // the mesh's tail-to-tip axis (CreateUpArrow sideways)
                    L(M + ": " + want + " t=0 arrow mesh " + mesh + " (angle to body up " + Vector3.Angle(mesh, bodyUp).ToString("F1") + ", to the frame arrow " + Vector3.Angle(mesh, arrow).ToString("F1") + "), nose elevation " + (90 - Vector3.Angle(nose, bodyUp)).ToString("F1") + ", wings: root forward vs body up " + Vector3.Angle(nv.rootPart.transform.forward, bodyUp).ToString("F1"));
                    float ang = Vector3.Angle(arrow, nose);
                    L(M + ": " + want + " SPH arrow " + arrow + " craft nose " + nose + " root fwd " + nv.rootPart.transform.forward + " angle " + ang.ToString("F1"));
                    Check(ang < 5f && Mathf.Abs(90 - Vector3.Angle(nose, bodyUp)) < 5f, M + ": " + want + " SPH craft at t=0 level, nose along the flag's arrow (" + ang.ToString("F1") + " deg)");
                }
                else Check(false, M + ": " + want + " flag part found on the site");
            }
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
                if (k % 6 == 5) L(M + ": " + want + " t=" + (k + 1) / 2f + " s dist " + (nv.transform.position - site.transform.position).magnitude.ToString("F2") + " m, rel v " + (nv.obt_velocity - site.obt_velocity).magnitude.ToString("F3") + " sit " + nv.situation + "/" + site.situation);
            }
            bool alive = nv != null && site != null;
            Check(alive && FlightGlobals.ActiveVessel == nv, M + ": " + want + " new craft is the active vessel and both survive");
            if (!alive) yield break;
            var after = SlHave(site);
            var used = before.Keys.ToDictionary(k => k, k => before[k] - (after.TryGetValue(k, out double a) ? a : 0));
            L(M + ": " + want + " after: " + SlStr(after) + "; taken " + SlStr(used));
            Check(used.TryGetValue("Ore", out double ore) && ore > 1 && used.TryGetValue("LiquidFuel", out double lf) && lf > 1, M + ": " + want + " Ore and fuel taken from the site");
            var crew = nv.GetVesselCrew().Select(c => c.name).ToList();
            L(M + ": " + want + " craft crew [" + string.Join(", ", crew.ToArray()) + "]");
            Check(crew.All(siteCrew.Contains), M + ": " + want + " crew only from the site (" + crew.Count + " aboard, site had " + siteCrew.Count + ")");
            if (siteCrew.Contains(SlCrew))
                Check(crew.Contains(SlCrew) && !site.GetVesselCrew().Any(c => c.name == SlCrew), M + ": " + want + " " + SlCrew + " moved from the site to the new craft");
            if (want == "Kerbin Ship Yard")
                Check(nv.situation == Vessel.Situations.ORBITING && site.situation == Vessel.Situations.ORBITING, M + ": dock craft is ORBITING (" + nv.situation + ")");
            L(M + ": " + want + " stability: parts " + parts0 + " -> " + nv.parts.Count + ", site parts " + siteParts0 + " -> " + site.parts.Count + ", max rel speed " + maxRelV.ToString("F3") + " m/s, max move " + maxMove.ToString("F3") + " m, max dist " + maxDist.ToString("F2") + " m, sit " + nv.situation + ", dist to site root " + (nv.transform.position - site.transform.position).magnitude.ToString("F1") + " m");
            Check(nv.parts.Count == parts0 && site.parts.Count == siteParts0 && maxRelV < 1f && maxMove < 1f, M + ": " + want + " stable for 15 s at the site");
            Shot(tag + "-flight-15");
            yield return Wait(1, "shot");
            if (remove && nv != null) { nv.Die(); yield return Wait(2, "removed"); }
            if (afterRemove != null) yield return afterRemove();
            yield return StToKsc();
        }

        static string[] DesignCrewNames()
        {
            var m = ShipConstruction.ShipManifest;
            return m == null ? new string[0] : m.GetAllCrew(false).Where(c => c != null).Select(c => c.name).ToArray();
        }
    }
}
