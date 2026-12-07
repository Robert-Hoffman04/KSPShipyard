using System.Collections;
using System.Linq;
using KSPShipyard;
using UnityEngine;

// PLAN §15 spike: always-immersive VAB/SPH (editor-scene route). Flag file "shipyard-dev-immersive" runs only this: real clicks
// on the VAB and the SPH buildings at the Space Center open the stock editor scene showing the real world at the LaunchPad /
// Runway instead of the building; a part is placed; a real click on Exit returns to the Space Center.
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

        IEnumerator AiCloseDialogs(string M)
        {
            foreach (var d in Object.FindObjectsOfType<PopupDialog>().ToList())
            {
                var btn = d.GetComponentsInChildren<UnityEngine.UI.Button>(false).FirstOrDefault();
                if (btn == null) continue;
                L(M + ": closing dialog '" + d.name + "' with a click on '" + btn.name + "'");
                yield return OsClick(ScreenCenter(btn.gameObject), false);
                yield return Wait(1, "dialog closes");
            }
        }

        IEnumerator Immersive()
        {
            const string M = "AI";
            ImmersiveEditor.Enabled = true;
            stockEditorVisit = true;   // this route loads the stock editor scene (its building is hidden, not skipped)
            foreach (var f in new[] { EditorFacility.VAB, EditorFacility.SPH })
            {
                Step(M + " " + f);
                if (HighLogic.LoadedScene != GameScenes.SPACECENTER) { HighLogic.LoadScene(GameScenes.SPACECENTER); yield return AiWaitScene(GameScenes.SPACECENTER, "ksc"); }
                if (aiTimedOut) yield break;
                yield return Wait(6, "space center settles");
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
                Shot("ai-" + f + "-0-ksc");
                yield return Wait(1, "shot");
                yield return OsClick(at, false);
                yield return Wait(1, "hover");
                if (HighLogic.LoadedScene == GameScenes.SPACECENTER) yield return OsClick(at, false);   // first click may only select
                yield return AiWaitScene(GameScenes.EDITOR, f + "-noeditor");
                if (aiTimedOut) yield break;
                float t0 = Time.realtimeSinceStartup;
                while (!ImmersiveEditor.Active && Time.realtimeSinceStartup - t0 < 30) yield return new WaitForSeconds(1);
                Check(ImmersiveEditor.Active, M + ": the world is shown in the " + f + " editor");
                if (!ImmersiveEditor.Active) { Shot("ai-" + f + "-noworld"); yield return Wait(1, "shot"); yield break; }
                Check(EditorDriver.editorFacility == f, M + ": stock editor scene is the " + f);
                yield return Wait(8, "terrain builds");
                yield return AiCloseDialogs(M);
                AiCams("editor-" + f);
                Shot("ai-" + f + "-1-editor");
                yield return Wait(1, "shot");
                // A part placed the stock way (spawned as root at the stock spawn point).
                var pod = PartLoader.getPartInfoByName(f == EditorFacility.VAB ? "mk1pod.v2" : "Mark1Cockpit");
                if (pod != null)
                {
                    EditorLogic.fetch.SpawnPart(pod);
                    yield return Wait(1, "part held");
                    var held = EditorLogic.SelectedPart;
                    L(M + ": held part " + (held ? held.name : "none"));
                    if (held != null)
                    {
                        // Drop it as root with a real click in the middle of the screen.
                        yield return OsClick(new Vector2(Screen.width * 0.55f, Screen.height * 0.5f), false);
                        yield return Wait(2, "part placed");
                    }
                    var root = EditorLogic.RootPart;
                    Check(root != null, M + ": a part is placed as root in the " + f + " (" + (root ? root.name + " at " + root.transform.position : "none") + ")");
                    Shot("ai-" + f + "-2-part");
                    yield return Wait(1, "shot");
                }
                var ex = EditorLogic.fetch.exitBtn;
                yield return OsClick(ScreenCenter(ex.gameObject), false);
                float te = Time.realtimeSinceStartup;
                while (HighLogic.LoadedScene != GameScenes.SPACECENTER && Time.realtimeSinceStartup - te < 30)
                {
                    yield return new WaitForSeconds(2);
                    if (HighLogic.LoadedScene != GameScenes.EDITOR) continue;
                    // Stock asks to save/discard a changed craft: take the "Don't save" style button by a real click.
                    var dlg = Object.FindObjectsOfType<PopupDialog>().FirstOrDefault();
                    if (dlg != null)
                    {
                        var btns = dlg.GetComponentsInChildren<UnityEngine.UI.Button>(false);
                        string Txt(UnityEngine.UI.Button x) { var t = x.GetComponentInChildren<TMPro.TMP_Text>(); return t != null ? t.text : ""; }
                        L(M + ": exit dialog buttons [" + string.Join(" | ", btns.Select(Txt).ToArray()) + "]");
                        var bt = btns.FirstOrDefault(x => { var t = Txt(x).ToLower(); return t.Contains("without") || t.Contains("don't") || t.Contains("discard"); })
                            ?? btns.FirstOrDefault(x => !Txt(x).ToLower().Contains("cancel"));
                        if (bt != null) { L(M + ": exit dialog button '" + Txt(bt) + "'"); yield return OsClick(ScreenCenter(bt.gameObject), false); }
                    }
                    else
                    {
                        L(M + ": exit again: interactable " + ex.interactable + " ui hit [" + UiHitAt(ScreenCenter(ex.gameObject)) + "] locks [" + string.Join(", ", InputLockManager.lockStack.Keys.ToArray()) + "]");
                        yield return OsClick(ScreenCenter(ex.gameObject), false);
                    }
                    yield return new WaitForSeconds(1);
                }
                Check(HighLogic.LoadedScene == GameScenes.SPACECENTER, M + ": a real click on Exit returns to the Space Center");
                if (HighLogic.LoadedScene != GameScenes.SPACECENTER) { Shot("ai-" + f + "-exit-stuck"); yield return Wait(1, "shot"); yield break; }
                yield return Wait(5, "back at KSC");
                Shot("ai-" + f + "-3-back");
                yield return Wait(1, "shot");
            }
        }
    }
}
