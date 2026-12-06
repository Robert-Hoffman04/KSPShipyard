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
            var cols = root.GetComponentsInChildren<Collider>(true).Where(c => c.enabled && c.gameObject.activeInHierarchy && !c.name.ToLower().Contains("ground"))
                .OrderByDescending(c => c.bounds.size.sqrMagnitude).ToList();   // the building itself, not its apron (SPH ground collider took no click)
            // Only scene cameras that draw the buildings (UIVectorCamera matched the VAB by luck and missed the SPH: its
            // screen point landed on empty ground above the VAB roof).
            foreach (var cam in Camera.allCameras.Where(c => !c.name.StartsWith("UI") && (c.cullingMask & (1 << root.gameObject.layer)) != 0).OrderByDescending(c => c.depth))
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

        bool aiTimedOut;

        static string UiHitAt(Vector2 at)
        {
            var es = UnityEngine.EventSystems.EventSystem.current;
            var hits = new System.Collections.Generic.List<UnityEngine.EventSystems.RaycastResult>();
            if (es != null) es.RaycastAll(new UnityEngine.EventSystems.PointerEventData(es) { position = at }, hits);
            return string.Join(", ", hits.Take(3).Select(h => h.gameObject.name).ToArray());
        }

        /// <summary>Scene wait for this suite: CHECK-FAILED and a screenshot after 30 s, never a long blind wait.</summary>
        IEnumerator AiWaitScene(GameScenes s, string tag)
        {
            aiTimedOut = false;
            float t = Time.realtimeSinceStartup;
            while (HighLogic.LoadedScene != s && Time.realtimeSinceStartup - t < 30) yield return new WaitForSeconds(1);
            if (HighLogic.LoadedScene == s) yield break;
            aiTimedOut = true;
            Check(false, "AI: scene " + s + " within 30 s (still " + HighLogic.LoadedScene + ")");
            Shot("ai-timeout-" + tag);
            yield return Wait(1, "shot");
        }

        static void AiCams(string tag)
        {
            foreach (var c in Camera.allCameras.OrderBy(c => c.depth))
                L("AI cams " + tag + ": " + c.name + " depth " + c.depth + " pos " + c.transform.position + " fwd " + c.transform.forward + " near " + c.nearClipPlane + " far " + c.farClipPlane + " mask 0x" + c.cullingMask.ToString("X") + " clear " + c.clearFlags + " hdr " + c.allowHDR);
            L("AI render " + tag + ": fog " + RenderSettings.fog + " " + RenderSettings.fogColor + " ambient " + RenderSettings.ambientMode + " " + RenderSettings.ambientLight + " skybox " + (RenderSettings.skybox ? RenderSettings.skybox.name : "null") + " sun " + (RenderSettings.sun ? RenderSettings.sun.name : "null") + " UT " + Planetarium.GetUniversalTime());
        }

        IEnumerator Immersive()
        {
            const string M = "AI";
            ImmersiveEditor.Enabled = true;
            foreach (var f in new[] { EditorFacility.VAB, EditorFacility.SPH })
            {
                string site = ImmersiveEditor.DefaultSite(f);
                Step(M + " " + f);
                if (HighLogic.LoadedScene != GameScenes.SPACECENTER) { HighLogic.LoadScene(GameScenes.SPACECENTER); yield return AiWaitScene(GameScenes.SPACECENTER, "ksc"); }
                if (aiTimedOut) yield break;
                yield return Wait(6, "space center settles");
                // KSP's welcome/tutorial dialogs at the Space Center take the clicks: closed with a real click on their button.
                foreach (var d in Object.FindObjectsOfType<PopupDialog>().ToList())
                {
                    var btn = d.GetComponentsInChildren<UnityEngine.UI.Button>(false).FirstOrDefault();
                    if (btn == null) continue;
                    L(M + ": closing dialog '" + d.name + "' with a click on its button '" + btn.name + "'");
                    yield return OsClick(ScreenCenter(btn.gameObject), false);
                    yield return Wait(1, "dialog closes");
                }
                SpaceCenterBuilding b = f == EditorFacility.VAB ? (SpaceCenterBuilding)Object.FindObjectOfType<VehicleAssemblyBuilding>() : Object.FindObjectOfType<SpacePlaneHangarBuilding>();
                Check(b != null, M + ": the " + f + " building exists at the Space Center");
                if (b == null) yield break;
                bool ok = BuildingPoint(b, out var at, out var how);
                L(M + ": " + f + " building point " + at + " via " + how);
                Check(ok, M + ": a screen point on the " + f + " building is found");
                if (!ok) { Shot("ai-" + f + "-ksc-nopoint"); yield return Wait(1, "shot"); yield break; }
                L(M + ": before the " + f + " click: locks [" + string.Join(", ", InputLockManager.lockStack.Select(k => k.Key + "=0x" + k.Value.ToString("X")).ToArray()) + "] UI hit [" + UiHitAt(at) + "]");
                Shot("ai-" + f + "-0-ksc");
                yield return Wait(1, "shot");
                yield return OsClick(at, false);
                yield return Wait(1, "hover");
                if (HighLogic.LoadedScene == GameScenes.SPACECENTER) yield return OsClick(at, false);   // first click may only select
                yield return AiWaitScene(GameScenes.FLIGHT, f + "-noflight");
                if (aiTimedOut) yield break;
                float t0 = Time.realtimeSinceStartup;
                while (!(EditorHost.Hosting && EditorHost.Ready) && Time.realtimeSinceStartup - t0 < 30) yield return new WaitForSeconds(1);
                Check(EditorHost.Hosting && EditorHost.Ready, M + ": the hosted editor opens in flight after the " + f + " click");
                if (!(EditorHost.Hosting && EditorHost.Ready)) { Shot("ai-" + f + "-noeditor"); yield return Wait(1, "shot"); yield break; }
                yield return Wait(4, "editor settles");
                var v = FlightGlobals.ActiveVessel;
                Check(v != null && v.vesselName == ImmersiveEditor.AnchorName, M + ": the active vessel is the anchor");
                if (v != null)
                {
                    L(M + ": anchor situation " + v.situation + " landedAt '" + v.landedAt + "' alt " + v.altitude.ToString("F1") + " vessels " + FlightGlobals.Vessels.Count);
                    Check(v.landedAt == site || v.landedAt.Contains(site), M + ": the anchor is at " + site);
                    // Only the part's own model counts: visual mods' renderers on the vessel (Deferred's dummy quad, EVE's invisible
                    // shadow caster) must stay on, or the scene renders as a grey wash.
                    int shown = v.parts.Sum(p => p.FindModelComponents<Renderer>().Count(r => r.enabled && r.gameObject.activeInHierarchy && r.sharedMaterial != null && r.sharedMaterial.shader.name.StartsWith("KSP/")));
                    Check(shown == 0, M + ": the anchor's model has no visible renderers (" + shown + ")");
                }
                Check(EditorHost.WorldFrozen, M + ": the world is frozen");
                Check(EditorHost.Facility == f, M + ": the editor style is " + f + " (" + EditorHost.Facility + ")");
                AiCams("editor-" + f);
                Shot("ai-" + f + "-1-editor");
                yield return Wait(1, "shot");
                // Exit with a real click.
                var ex = EditorLogic.fetch.exitBtn;
                var exAt = ScreenCenter(ex.gameObject);
                var es = UnityEngine.EventSystems.EventSystem.current;
                var uiHits = new System.Collections.Generic.List<UnityEngine.EventSystems.RaycastResult>();
                if (es != null) es.RaycastAll(new UnityEngine.EventSystems.PointerEventData(es) { position = exAt }, uiHits);
                L(M + ": exit button at " + exAt + " screen " + Screen.width + "x" + Screen.height + " interactable " + ex.interactable + " active " + ex.gameObject.activeInHierarchy
                    + " listeners " + ex.onClick.GetPersistentEventCount() + " ui hits [" + string.Join(", ", uiHits.Take(4).Select(h => h.gameObject.name).ToArray())
                    + "] locks [" + string.Join(", ", InputLockManager.lockStack.Keys.ToArray()) + "] immersive active " + ImmersiveEditor.Active);
                yield return OsClick(exAt, false);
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
