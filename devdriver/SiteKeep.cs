using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KSPShipyard;
using UnityEngine;

// Flag "shipyard-dev-sitekeep" on a fresh copy of saves/ManualTest: the craft site vessel model's parts survive a stock
// craft load and New (same instance ids alive, no unexpected destroy). Progress also goes to sitekeep-status.txt.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        void SkMark(string s) { L("SK: " + s); try { File.AppendAllText(Path.Combine(KSPUtil.ApplicationRootPath, "sitekeep-status.txt"), s + "\n"); } catch { } }

        bool SkAlive(List<Part> ps, List<int> ids, string what)
        {
            int alive = ps.Count(p => p != null);
            bool same = ps.Count == ids.Count && ps.Select(p => p != null ? p.GetInstanceID() : 0).SequenceEqual(ids);
            bool inModel = CraftSites.ModelParts.Count() == ids.Count && ps.All(p => p != null && CraftSites.ModelParts.Contains(p));
            bool ok = alive == ids.Count && same && inModel && ids.Count > 0;
            SkMark(what + ": " + alive + "/" + ids.Count + " alive, same ids " + same + ", still the model " + inModel + " -> " + (ok ? "PASS" : "FAIL"));
            Check(ok, "SK " + what + ": all site parts alive with the same instance ids");
            return ok;
        }

        IEnumerator SiteKeepTest()
        {
            const string M = "SK", Save = "shipyard-dev-sitekeep";
            yield return new WaitForSeconds(5);
            string root = KSPUtil.ApplicationRootPath, src = Path.Combine(root, "saves/ManualTest"), dst = Path.Combine(root, "saves/" + Save);
            if (Directory.Exists(dst)) Directory.Delete(dst, true);
            foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories)) { var d = Path.Combine(dst, f.Substring(src.Length + 1)); Directory.CreateDirectory(Path.GetDirectoryName(d)); File.Copy(f, d); }
            var g = GamePersistence.LoadGame("persistent", Save, true, false);
            HighLogic.SaveFolder = Save; HighLogic.CurrentGame = g; g.Start();
            yield return StWaitScene(GameScenes.SPACECENTER, "start");
            if (aiTimedOut) yield break;
            ImmersiveEditor.Enabled = true; stockEditorVisit = true;
            yield return Wait(3, "ksc");
            SkMark("ksc");

            Step(M + " open");
            yield return StOpen(Object.FindObjectOfType<VehicleAssemblyBuilding>(), M + " VAB");
            if (aiTimedOut) yield break;
            var dock = CraftSites.All().FirstOrDefault(x => x.Display.StartsWith("Kerbin Ship Yard") && x.Editor == "VAB");
            if (dock == null) { Check(false, M + ": dock site listed"); yield break; }
            yield return StPick(M, dock.Name, "sk-site");
            yield return ScUntil(() => CraftSites.ModelParts.Any(), 30, "site model");
            yield return Wait(3, "settle");
            var ps = CraftSites.ModelParts.ToList();
            var ids = ps.Select(p => p.GetInstanceID()).ToList();
            SkMark("site model " + ids.Count + " parts, ids " + string.Join(",", ids.Select(i => i.ToString()).ToArray()));
            Shot("sk-before"); yield return Wait(1, "shot");

            Step(M + " load");
            yield return LtLoadDialog(M, "sk-load", "Kerbal X");
            yield return Wait(3, "craft"); yield return AiCloseDialogs(M);
            yield return Wait(2, "frames");
            SkMark("loaded craft root " + EditorLogic.RootPart?.partInfo?.title + ", ship parts " + EditorLogic.fetch.ship.parts.Count);
            SkAlive(ps, ids, "after load");
            Shot("sk-after-load"); yield return Wait(1.5f, "shot");
            var app = ShipyardApp.Instance;
            if (app != null && app.ButtonShown) { yield return SaClickApp(M); Shot("sk-app"); yield return Wait(1.5f, "shot"); SkMark("app panel shown " + app.PanelShown + ", text:\n" + app.Text); yield return SaClickApp(M); }
            else SkMark("no app button");

            Step(M + " new");
            yield return OsClick(ScreenCenter(EditorLogic.fetch.newBtn.gameObject), false);
            yield return Wait(1, "new");
            yield return AiCloseDialogs(M + " new");
            yield return Wait(2, "new");
            SkMark("after New root " + (EditorLogic.RootPart != null));
            SkAlive(ps, ids, "after New");
            Shot("sk-after-new"); yield return Wait(1.5f, "shot");
            SkMark("end");
        }
    }
}
