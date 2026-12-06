using System.Collections;
using System.Linq;
using KSPShipyard;
using UnityEngine;

// PLAN §15 spike: always-immersive VAB/SPH. Flag file "shipyard-dev-immersive" runs only this: real clicks on the VAB and the
// SPH buildings at the Space Center must open the frozen flight scene at the LaunchPad / Runway with the hosted editor on top,
// no visible vessel and no VAB/SPH scene load; a real click on Exit returns to the Space Center with the anchor gone.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        /// <summary>A screen point on the facility building that a ray from some scene camera really hits.</summary>
        static bool BuildingPoint(SpaceCenterBuilding b, out Vector2 at, out string how)
        {
            at = Vector2.zero; how = "no collider hit";
            var root = b.BuildingTransform != null ? b.BuildingTransform : b.transform;
            var cols = root.GetComponentsInChildren<Collider>(true).Where(c => c.enabled && c.gameObject.activeInHierarchy).ToList();
            foreach (var cam in Camera.allCameras.OrderByDescending(c => c.depth))
                foreach (var c in cols)
                {
                    var sp = cam.WorldToScreenPoint(c.bounds.center);
                    if (sp.z <= 0 || sp.x < 0 || sp.y < 0 || sp.x > Screen.width || sp.y > Screen.height) continue;
                    if (Physics.Raycast(cam.ScreenPointToRay(sp), out var hit, 1e5f) && hit.collider.transform.IsChildOf(root))
                    {
                        at = sp; how = "camera " + cam.name + " collider " + c.name; return true;
                    }
                }
            how += " (" + cols.Count + " collider(s))";
            return false;
        }

        IEnumerator Immersive()
        {
            const string M = "AI";
            ImmersiveEditor.Enabled = true;
            foreach (var f in new[] { EditorFacility.VAB, EditorFacility.SPH })
            {
                string site = ImmersiveEditor.DefaultSite(f);
                Step(M + " " + f);
                if (HighLogic.LoadedScene != GameScenes.SPACECENTER) { HighLogic.LoadScene(GameScenes.SPACECENTER); yield return WaitScene(GameScenes.SPACECENTER); }
                yield return Wait(6, "space center settles");
                SpaceCenterBuilding b = f == EditorFacility.VAB ? (SpaceCenterBuilding)Object.FindObjectOfType<VehicleAssemblyBuilding>() : Object.FindObjectOfType<SpacePlaneHangarBuilding>();
                Check(b != null, M + ": the " + f + " building exists at the Space Center");
                if (b == null) yield break;
                bool ok = BuildingPoint(b, out var at, out var how);
                L(M + ": " + f + " building point " + at + " via " + how);
                Check(ok, M + ": a screen point on the " + f + " building is found");
                if (!ok) { Shot("ai-" + f + "-ksc-nopoint"); yield return Wait(1, "shot"); yield break; }
                Shot("ai-" + f + "-0-ksc");
                yield return Wait(1, "shot");
                yield return OsClick(at, false);
                yield return Wait(1, "hover");
                if (HighLogic.LoadedScene == GameScenes.SPACECENTER) yield return OsClick(at, false);   // first click may only select
                yield return WaitScene(GameScenes.FLIGHT);
                float t0 = Time.realtimeSinceStartup;
                while (!(EditorHost.Hosting && EditorHost.Ready) && Time.realtimeSinceStartup - t0 < 90) yield return new WaitForSeconds(1);
                Check(EditorHost.Hosting && EditorHost.Ready, M + ": the hosted editor opens in flight after the " + f + " click");
                yield return Wait(4, "editor settles");
                var v = FlightGlobals.ActiveVessel;
                Check(v != null && v.vesselName == ImmersiveEditor.AnchorName, M + ": the active vessel is the anchor");
                if (v != null)
                {
                    L(M + ": anchor situation " + v.situation + " landedAt '" + v.landedAt + "' alt " + v.altitude.ToString("F1") + " vessels " + FlightGlobals.Vessels.Count);
                    Check(v.landedAt == site || v.landedAt.Contains(site), M + ": the anchor is at " + site);
                    int shown = v.parts.Sum(p => p.GetComponentsInChildren<Renderer>(true).Count(r => r.enabled && r.gameObject.activeInHierarchy));
                    Check(shown == 0, M + ": the anchor has no visible renderers (" + shown + ")");
                }
                Check(EditorHost.WorldFrozen, M + ": the world is frozen");
                Check(EditorHost.Facility == f, M + ": the editor style is " + f + " (" + EditorHost.Facility + ")");
                Shot("ai-" + f + "-1-editor");
                yield return Wait(1, "shot");
                // Exit with a real click.
                yield return OsClick(ScreenCenter(EditorLogic.fetch.exitBtn.gameObject), false);
                float te = Time.realtimeSinceStartup;
                while (HighLogic.LoadedScene != GameScenes.SPACECENTER && Time.realtimeSinceStartup - te < 20) yield return new WaitForSeconds(1);
                Check(HighLogic.LoadedScene == GameScenes.SPACECENTER, M + ": a real click on Exit returns to the Space Center within 20 s");
                if (HighLogic.LoadedScene != GameScenes.SPACECENTER) { Shot("ai-" + f + "-exit-stuck"); yield return Wait(1, "shot"); yield break; }
                yield return Wait(5, "back at KSC");
                var pvs = HighLogic.CurrentGame.flightState.protoVessels;
                Check(!pvs.Any(p => p.vesselName == ImmersiveEditor.AnchorName), M + ": no anchor left in the save after Exit (" + pvs.Count + " vessel(s))");
                Shot("ai-" + f + "-2-back");
                yield return Wait(1, "shot");
            }
        }
    }
}
