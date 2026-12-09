using System.Collections;
using System.IO;
using System.Linq;
using KSP.UI.Screens;
using KSPShipyard;
using UnityEngine;

// Flag "shipyard-dev-sitestaging" on a fresh copy of saves/ManualTest. The orbital Kerbin Ship Yard gets two LV-T45 engines
// and a decoupler (the copy only) so its model has stageable parts. VAB at the Kerbin dock with Kerbal X, then the Minimus
// pad: the staging stack holds only the editor ship's parts, and the delta-V app's situation is the site's body/vacuum/alt.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        const string SsSave = "shipyard-dev-sitestaging";

        static void SsAddStageable(ConfigNode vn)
        {
            var parts = vn.GetNodes("PART");
            var tmpl = parts.FirstOrDefault(p => p.GetValue("name") == "rtg");
            if (tmpl == null) return;
            int i = 0;
            foreach (var name in new[] { "liquidEngine2", "liquidEngine2", "Decoupler.1" })
            {
                var n = tmpl.CreateCopy();
                n.SetValue("name", name);
                n.SetValue("uid", (4000000000u + (uint)i).ToString());
                n.SetValue("mid", (4000000100u + (uint)i).ToString());
                n.SetValue("persistentId", (4000000200u + (uint)i).ToString());
                n.RemoveNodes("MODULE"); n.RemoveNodes("RESOURCE");
                n.RemoveValues("attN"); n.RemoveValues("srfN"); n.RemoveValues("sym");
                n.SetValue("istg", "0"); n.SetValue("sqor", "0");
                var pos = KSPUtil.ParseVector3(n.GetValue("position"));
                n.SetValue("position", KSPUtil.WriteVector(pos + new Vector3(2f * i - 2f, 0, 2f)));
                vn.AddNode(n);
                i++;
            }
        }

        string SsStack()
        {
            var sm = StageManager.Instance;
            if (sm == null) return "no StageManager";
            return string.Join(" | ", sm.Stages.Select((g, si) => "stage " + si + ": " + string.Join(", ", g.Icons.Select(ic => ic.Part == null ? "(no part)" : ic.Part.partInfo.name + (CraftSites.ModelParts.Contains(ic.Part) ? "[SITE]" : EditorLogic.fetch.ship.parts.Contains(ic.Part) ? "" : "[NOT-IN-SHIP]")).ToArray())).ToArray());
        }

        void SsCheckStack(string M, string tag)
        {
            var sm = StageManager.Instance;
            var icons = sm == null ? new StageIcon[0] : sm.Stages.SelectMany(g => g.Icons).ToArray();
            var site = CraftSites.ModelParts.Where(p => p != null).ToList();
            int siteStageable = site.Count(p => p.Modules.OfType<ModuleEngines>().Any() || p.Modules.OfType<ModuleDecouple>().Any());
            int siteIcons = site.Count(p => p.stackIcon != null && p.stackIcon.StageIcon != null);
            L($"{M}: {tag}: site model {site.Count} part(s), {siteStageable} stageable, {siteIcons} with a stage icon; ship {EditorLogic.fetch.ship.parts.Count} part(s); {icons.Length} icon(s): {SsStack()}");
            Check(icons.Length > 0 && icons.All(ic => ic.Part != null && EditorLogic.fetch.ship.parts.Contains(ic.Part)), M + ": " + tag + ": every staging icon is an editor ship part");
            Check(siteIcons == 0 && icons.All(ic => !site.Contains(ic.Part)), M + ": " + tag + ": no site model part in staging");
            Check(!EditorLogic.fetch.ship.parts.Any(p => site.Contains(p)), M + ": " + tag + ": no site model part in the ship (count/mass/cost/dV)");
        }

        IEnumerator SsDeltaV(string M, string tag, string body, bool vacuum)
        {
            var app = DeltaVApp.Instance;
            if (app != null && !app.IsShowing && app.appLauncherButton != null)
            {
                yield return OsClick(ScreenCenter(app.appLauncherButton.gameObject), false);
                MoveCursor(new Vector2(Screen.width * 0.4f, Screen.height * 0.5f));
            }
            yield return Wait(2, "dV app");
            var v = DeltaVGlobals.DeltaVAppValues;
            var sit = Resources.FindObjectsOfTypeAll<DeltaVAppSituation>().FirstOrDefault(x => x.gameObject.scene.IsValid());
            string ui = "none";
            if (sit != null)
            {
                var dd = HarmonyLib.Traverse.Create(sit).Field("bodySelector").GetValue<TMPro.TMP_Dropdown>();
                var tv = HarmonyLib.Traverse.Create(sit).Field("atmosphereVacuum").GetValue<UnityEngine.UI.Toggle>();
                ui = "dropdown '" + (dd != null ? dd.options[dd.value].text : "?") + "' vacuum toggle " + (tv != null && tv.isOn);
            }
            L($"{M}: {tag}: site '{EditorLogic.fetch.launchSiteName}' dV values {v?.body?.bodyName} {v?.situation} {v?.altitude:F0} m; panel {ui}; app showing {app?.IsShowing}");
            Check(v != null && v.body != null && v.body.bodyName == body && (v.situation == DeltaVSituationOptions.Vaccum) == vacuum, M + ": " + tag + ": dV situation is " + body + (vacuum ? " vacuum" : " atmosphere"));
            Check(sit != null && ui.Contains(body) && (!vacuum || ui.Contains("vacuum toggle True")), M + ": " + tag + ": dV app panel shows the site");
            Shot("ss-" + tag + "-dv"); yield return Wait(1, "shot");
        }

        IEnumerator SiteStagingTest()
        {
            const string M = "SS";
            yield return new WaitForSeconds(5);
            string root = KSPUtil.ApplicationRootPath, src = Path.Combine(root, "saves/ManualTest"), dst = Path.Combine(root, "saves/" + SsSave);
            if (Directory.Exists(dst)) Directory.Delete(dst, true);
            foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories)) { var d = Path.Combine(dst, f.Substring(src.Length + 1)); Directory.CreateDirectory(Path.GetDirectoryName(d)); File.Copy(f, d); }
            var sfsPath = Path.Combine(dst, "persistent.sfs");
            var sfs = ConfigNode.Load(sfsPath);
            var fs = sfs.GetNode("GAME").GetNode("FLIGHTSTATE");
            foreach (var vn in fs.GetNodes("VESSEL"))
            {
                if (vn.GetValue("name") == "Kerbin Ship Yard - Alpha") SsAddStageable(vn);
                if (vn.GetValue("landedAt") == "LaunchPad") fs.RemoveNode(vn);
            }
            sfs.Save(sfsPath);
            var g = GamePersistence.LoadGame("persistent", SsSave, true, false);
            HighLogic.SaveFolder = SsSave; HighLogic.CurrentGame = g; g.Start();
            yield return StWaitScene(GameScenes.SPACECENTER, "start");
            if (aiTimedOut) yield break;
            ImmersiveEditor.Enabled = true; stockEditorVisit = true;
            yield return Wait(3, "ksc");

            Step(M + " orbital");
            yield return StOpen(Object.FindObjectOfType<VehicleAssemblyBuilding>(), M + " VAB");
            if (aiTimedOut) yield break;
            var dock = CraftSites.All().FirstOrDefault(x => x.Display.StartsWith("Kerbin Ship Yard") && x.Editor == "VAB");
            var pad = CraftSites.All().FirstOrDefault(x => x.Display.StartsWith("Minimus Launch Pad") && x.Editor == "VAB");
            L(M + ": sites " + string.Join(", ", CraftSites.All().Select(x => x.Name + "/" + x.Editor).ToArray()));
            if (dock == null) { Check(false, M + ": dock site listed"); yield break; }
            yield return StPick(M, dock.Name, "ss-orbital");
            yield return LtLoadDialog(M, "ss-load", "Kerbal X");
            yield return Wait(3, "craft"); yield return AiCloseDialogs(M);
            SsCheckStack(M, "orbital");
            yield return SsDeltaV(M, "orbital", "Kerbin", true);
            Shot("ss-orbital-staging"); yield return Wait(1, "shot");

            if (pad != null)
            {
                Step(M + " ground");
                yield return StPick(M, pad.Name, "ss-ground");
                yield return Wait(2, "settle"); yield return AiCloseDialogs(M);
                SsCheckStack(M, "ground");
                yield return SsDeltaV(M, "ground", "Minmus", true);
                Shot("ss-ground-staging"); yield return Wait(1, "shot");
            }
            else Check(false, M + ": Minimus pad site listed");
            L("SS: end");
        }
    }
}
