using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KSPShipyard;
using UnityEngine;

// Flag "shipyard-dev-sitearea": on a copy of saves/ManualTest, the Kerbin Ship Yard's construction marker shows and hides its
// build area through real clicks on its part action window buttons.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        IEnumerator SiteAreaTest()
        {
            const string M = "SA", save = "shipyard-dev-sitearea";
            yield return new WaitForSeconds(5);
            string root = KSPUtil.ApplicationRootPath, src = Path.Combine(root, "saves/ManualTest"), dst = Path.Combine(root, "saves/" + save);
            if (Directory.Exists(dst)) Directory.Delete(dst, true);
            foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories)) { var d = Path.Combine(dst, f.Substring(src.Length + 1)); Directory.CreateDirectory(Path.GetDirectoryName(d)); File.Copy(f, d); }
            var g = GamePersistence.LoadGame("persistent", save, true, false);
            HighLogic.SaveFolder = save; HighLogic.CurrentGame = g; g.Start();
            yield return StWaitScene(GameScenes.SPACECENTER, "start");
            if (aiTimedOut) yield break;
            yield return Wait(3, "ksc");
            int idx = HighLogic.CurrentGame.flightState.protoVessels.FindIndex(v => v.vesselName == "Kerbin Ship Yard - Alpha");
            if (idx < 0) { Check(false, M + ": site vessel in save"); yield break; }
            FlightDriver.StartAndFocusVessel("persistent", idx);
            yield return StWaitScene(GameScenes.FLIGHT, "site flight");
            yield return ScUntil(() => FlightGlobals.ready && FlightGlobals.ActiveVessel != null && !FlightGlobals.ActiveVessel.packed, 40, "site vessel");
            yield return Wait(4, "settle");
            var v = FlightGlobals.ActiveVessel;
            var mod = v.parts.SelectMany(p => p.Modules.OfType<ModuleConstructionSite>()).FirstOrDefault();
            if (mod == null) { Check(false, M + ": site module"); yield break; }
            var cam = FlightCamera.fetch; cam.SetTargetPart(mod.part); cam.camPitch = 0.5f; cam.SetDistanceImmediate(40);
            yield return Wait(2, "camera");
            System.Func<Vector3, Vector2> ts = w => (Vector2)FlightCamera.fetch.mainCamera.WorldToScreenPoint(w);
            var res = new List<string>();
            yield return PawButton(ts, mod.part, t => t.Contains("Show build area"), M + " show", res);
            yield return Wait(2, "area");
            var vis = Object.FindObjectsOfType<Transform>().Where(t => t.name.StartsWith("KSPShipyard site build area") && t.gameObject.activeInHierarchy).ToList();
            L($"{M}: PAW [{string.Join(", ", res)}]; shown {mod.AreaShown}; visuals {vis.Count}");
            Check(mod.AreaShown && vis.Count > 0, M + ": Show build area (real click) draws the site's build area");
            cam.SetDistanceImmediate(120); yield return Wait(1, "zoom");
            Shot("sa-shown"); yield return Wait(1, "shot");
            cam.SetDistanceImmediate(40); yield return Wait(1, "zoom");
            yield return PawButton(ts, mod.part, t => t.Contains("Hide build area"), M + " hide", res);
            yield return Wait(1, "hide");
            vis = Object.FindObjectsOfType<Transform>().Where(t => t.name.StartsWith("KSPShipyard site build area")).ToList();
            Check(!mod.AreaShown && vis.Count == 0, M + ": Hide build area (real click) removes it");
            Shot("sa-hidden"); yield return Wait(1, "shot");
        }
    }
}
