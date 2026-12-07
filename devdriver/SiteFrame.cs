using System.Collections;
using System.IO;
using System.Linq;
using KSP.UI.Screens;
using KSPShipyard;
using UnityEngine;

// Flag "shipyard-dev-site-frame" (PLAN §16, site frame fix): a fresh copy of saves/ManualTest. A Construction Flag is placed
// with real clicks in the VAB and launched; back in the VAB each craft site (the space dock, the Minimus pad, the flag) is
// chosen in the stock launch-site list with a real click and Kerbal X loaded through the real Load dialog; screenshots from
// two camera angles each.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        IEnumerator SfAngles(string tag)
        {
            var vab = EditorCamera.Instance != null ? EditorCamera.Instance.GetComponent<VABCamera>() : null;
            float[] hdg = { 0.6f, 2.6f }, pitch = { 0.15f, 0.55f };
            for (int i = 0; i < 2; i++)
            {
                if (vab != null) { vab.camPitch = pitch[i]; vab.camHdg = hdg[i]; HarmonyLib.AccessTools.Field(typeof(VABCamera), "distance").SetValue(vab, Mathf.Max(vab.minDistance, 45f)); }
                MoveCursor(new Vector2(Screen.width * 0.9f, Screen.height * 0.2f));
                yield return Wait(3, "camera");
                Shot(tag + "-a" + i);
                yield return Wait(1, "shot");
            }
        }

        IEnumerator SiteFrame()
        {
            const string M = "SFR";
            yield return new WaitForSeconds(5);
            string root = KSPUtil.ApplicationRootPath, src = Path.Combine(root, "saves/ManualTest"), dst = Path.Combine(root, "saves/" + StSave);
            if (Directory.Exists(dst)) Directory.Delete(dst, true);
            foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories)) { var d = Path.Combine(dst, f.Substring(src.Length + 1)); Directory.CreateDirectory(Path.GetDirectoryName(d)); File.Copy(f, d); }
            var g = GamePersistence.LoadGame("persistent", StSave, true, false);
            HighLogic.SaveFolder = StSave;
            HighLogic.CurrentGame = g;
            g.Start();
            yield return StWaitScene(GameScenes.SPACECENTER, "start");
            if (aiTimedOut) yield break;
            ImmersiveEditor.Enabled = true;
            stockEditorVisit = true;
            yield return Wait(3, "ksc");

            Step(M + " place flag");
            yield return StOpen(Object.FindObjectOfType<VehicleAssemblyBuilding>(), M + " VAB (flag)");
            if (aiTimedOut) yield break;
            yield return StPlaceRoot(M, "KSPShipyard.ConstructionFlag");
            yield return OsClick(ScreenCenter(EditorLogic.fetch.launchBtn.gameObject), false);
            for (float t = Time.realtimeSinceStartup; HighLogic.LoadedScene == GameScenes.EDITOR && Time.realtimeSinceStartup - t < 10;)
            {
                yield return Wait(1, "launch");
                yield return AiCloseDialogs(M + " launch");
            }
            yield return StWaitScene(GameScenes.FLIGHT, "flag launch");
            if (aiTimedOut) yield break;
            yield return Wait(8, "flag settles");
            var flag = FlightGlobals.ActiveVessel?.FindPartModulesImplementing<ModuleConstructionSite>().FirstOrDefault();
            Check(flag != null, M + ": flag vessel in flight");
            if (flag != null) { FlightGlobals.ActiveVessel.vesselName = "Flag Site"; flag.Check(); }
            yield return StToKsc();

            Step(M + " VAB");
            yield return StOpen(Object.FindObjectOfType<VehicleAssemblyBuilding>(), M + " VAB");
            if (aiTimedOut) yield break;
            var sites = CraftSites.All();
            foreach (var s in sites) L(M + ": site '" + s.Name + "' '" + s.Display + "' " + s.Editor);
            string[] want = { "Kerbin Ship Yard", "Minimus Launch Pad", "Flag Site" };
            string[] tags = { "sfr-dock", "sfr-pad", "sfr-flag" };
            for (int i = 0; i < want.Length; i++)
            {
                var s = sites.FirstOrDefault(x => x.Display.StartsWith(want[i]) && x.Editor == "VAB");
                Check(s != null, M + ": site " + want[i] + " listed for the VAB");
                if (s == null) continue;
                Step(M + " " + want[i]);
                yield return StPick(M, s.Name, tags[i] + "-site");
                yield return LtLoadDialog(M, tags[i] + "-load");
                yield return Wait(3, "craft");
                yield return AiCloseDialogs(M);
                var sp = CraftSites.SpawnTransform(s.Name, true);
                if (sp != null) L(M + ": " + want[i] + " frame pos " + sp.position + " up " + sp.up + " fwd " + sp.forward);
                yield return SfAngles(tags[i]);
            }
            yield return SfAllPads(M);
        }

        /// <summary>Every part with a built-in build area in the loaded part database: a renderers-only copy of its model (its
        /// unfold animation sampled fully open) placed so its site frame lies on the editor floor origin, around the loaded
        /// Kerbal X, as at a site made from that part; two shots each.</summary>
        IEnumerator SfAllPads(string M)
        {
            var pads = PartLoader.LoadedPartsList.Where(a => a.partPrefab != null && a.partPrefab.FindModuleImplementing<ModuleBuildPad>() != null).ToList();
            L(M + ": " + pads.Count + " part(s) with a build area: " + string.Join(", ", pads.Select(a => a.name + " [" + a.partUrl + "]").ToArray()));
            float floorY = EditorBounds.Instance != null ? EditorBounds.Instance.constructionBounds.min.y : 0;
            foreach (var info in pads)
            {
                var pf = info.partPrefab;
                var pad = pf.FindModuleImplementing<ModuleBuildPad>();
                ModuleBuildPad.SiteFrameOf(pf, out var fp, out var fr);
                var model = pf.transform.Find("model");
                if (model == null) { L(M + ": " + info.name + " has no model"); continue; }
                var holder = new GameObject("sfr pad " + info.name);
                var c = Object.Instantiate(model.gameObject, holder.transform, false);
                c.SetActive(true);
                foreach (var comp in c.GetComponentsInChildren<Component>(true))
                    if (!(comp is Transform || comp is MeshFilter || comp is Renderer || comp is Animation)) Object.DestroyImmediate(comp);
                c.transform.localPosition = model.localPosition; c.transform.localRotation = model.localRotation; c.transform.localScale = model.localScale;
                if (pad.deployAnimation != "")
                    foreach (var an in c.GetComponentsInChildren<Animation>(true))
                        if (an[pad.deployAnimation] != null) { var st = an[pad.deployAnimation]; an.Play(pad.deployAnimation); st.normalizedTime = 1; st.speed = 0; an.Sample(); }
                var R = Quaternion.Inverse(fr);
                holder.transform.rotation = R;
                holder.transform.position = new Vector3(0, floorY, 0) - R * fp;
                var b = new Bounds(holder.transform.position, Vector3.zero);
                foreach (var r in c.GetComponentsInChildren<Renderer>()) b.Encapsulate(r.bounds);
                L(M + ": pad " + info.name + " frame local pos " + fp + " rot " + fr.eulerAngles + " up(model) " + (Quaternion.Inverse(model.localRotation) * (fr * Vector3.up)) + "; pad bounds in editor " + b.min + " .. " + b.max + ", floor y " + floorY);
                yield return SfAngles("sfr-all-" + info.name);
                Object.Destroy(holder);
                yield return null;
            }
        }
    }
}
