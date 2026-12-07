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


        IEnumerator AiDiag(string tag)
        {
            var fc = FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null;
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            {
                var sc = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                int n = 0, on = 0;
                foreach (var go in sc.GetRootGameObjects()) foreach (var r in go.GetComponentsInChildren<Renderer>(true)) { n++; if (r.enabled && r.gameObject.activeInHierarchy) on++; }
                L("AI diag " + tag + ": scene '" + sc.name + "' renderers " + on + "/" + n);
            }
            if (!Flag("shipyard-dev-immersive-lights")) { } else foreach (var lt in Object.FindObjectsOfType<Light>())
                if (lt.enabled) L("AI diag " + tag + ": light '" + lt.name + "' scene " + lt.gameObject.scene.name + " " + lt.type + " int " + lt.intensity + " col " + lt.color + " mask 0x" + lt.cullingMask.ToString("X") + " dir " + lt.transform.forward);
            var body = FlightGlobals.currentMainBody;
            var star = Planetarium.fetch != null ? Planetarium.fetch.Sun : null;
            if (star != null && body != null && fc != null)
                L("AI diag " + tag + ": sun elevation dot " + Vector3d.Dot((star.position - body.position).normalized, ((Vector3d)fc.transform.position - body.position).normalized).ToString("F2")
                    + (Sun.Instance != null && Sun.Instance.sunLight ? " sunLight '" + Sun.Instance.sunLight.name + "' en " + Sun.Instance.sunLight.enabled + " active " + Sun.Instance.sunLight.gameObject.activeInHierarchy + " int " + Sun.Instance.sunLight.intensity + " dir " + Sun.Instance.sunLight.transform.forward : " no Sun light"));
            foreach (var c in Camera.allCameras) L("AI diag " + tag + ": cam " + c.name + " path " + c.actualRenderingPath);
            if (fc != null)
                foreach (var f in new[] { new Vector2(0.42f, 0.42f), new Vector2(0.55f, 0.57f), new Vector2(0.75f, 0.45f), new Vector2(0.3f, 0.5f) })
                {
                    var sp = new Vector2(f.x * Screen.width, f.y * Screen.height);
                    var hits = Physics.RaycastAll(fc.ScreenPointToRay(sp), 5000f).OrderBy(h => h.distance).Take(4);
                    foreach (var h in hits)
                    {
                        var r = h.collider.GetComponent<Renderer>();
                        L("AI diag " + tag + ": ray " + f + " hit '" + h.collider.name + "' path " + PathOf(h.collider.transform) + " layer " + h.collider.gameObject.layer + " d " + h.distance.ToString("F1") + " scene " + h.collider.gameObject.scene.name
                            + (r ? " renderer en " + r.enabled + " vis " + r.isVisible + " shader " + (r.sharedMaterial ? r.sharedMaterial.shader.name : "null") : " no renderer"));
                    }
                }
            var pqs = body != null ? body.pqsController : null;
            if (pqs != null) L("AI diag " + tag + ": pqs " + pqs.name + " active " + pqs.isActive + " target " + (pqs.target ? pqs.target.name : "null") + " maxLevel " + pqs.maxLevel + " visRad " + pqs.visibleRadius + " relTarget " + pqs.relativeTargetPosition.magnitude + " radius " + pqs.radius + " quadAllowBuild " + pqs.quadAllowBuild);
            yield break;
        }
        static string PathOf(Transform t) { var s = t.name; for (int i = 0; i < 4 && t.parent != null; i++) { t = t.parent; s = t.name + "/" + s; } return s; }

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
                if (Flag("shipyard-dev-immersive-night") && f == EditorFacility.VAB)
                {
                    // Dev-only: night at the KSC (the test save starts near noon: sun elevation dot 0.96). Picks the lowest sun. Sun elevation = dot(sun dir, local up) at the KSC.
                    var star = Planetarium.fetch.Sun; var kb = FlightGlobals.GetHomeBody();
                    double ut0 = Planetarium.GetUniversalTime(), best = ut0, bestDot = 2;
                    for (int h = 0; h < 24; h++)
                    {
                        double ut = ut0 + h * kb.rotationPeriod / 24;
                        Planetarium.SetUniversalTime(ut);
                        yield return null; yield return null;
                        var site = SpaceCenter.Instance.SpaceCenterTransform.position;
                        double d = Vector3d.Dot((star.position - kb.position).normalized, ((Vector3d)site - kb.position).normalized);
                        if (d < bestDot) { bestDot = d; best = ut; }
                    }
                    Planetarium.SetUniversalTime(best);
                    L(M + ": night test: UT " + ut0 + " -> " + best + " (sun elevation dot " + bestDot.ToString("F2") + ")");
                    yield return Wait(4, "night");
                }
                AiCams("ksc-" + f);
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
                // KSP's loading screen stays up until the site view is finished; from the frame it drops, every 6th frame is
                // captured for 5 s: none may show the building, a black terrain/sky or a camera jump.
                Shot("ai-" + f + "-0a-loading");
                float t0 = Time.realtimeSinceStartup;
                while (ImmersiveEditor.HoldingLoadingScreen && Time.realtimeSinceStartup - t0 < 30) yield return null;
                Check(!ImmersiveEditor.HoldingLoadingScreen, M + ": the loading screen drops in the " + f + " within 30 s (" + (Time.realtimeSinceStartup - t0).ToString("F1") + " s)");
                L(M + ": " + f + " loading screen dropped, world active " + ImmersiveEditor.Active + ", mask visible " + LoadingCover.Visible);
                float td = Time.realtimeSinceStartup;
                for (int fr = 0; Time.realtimeSinceStartup - td < 5; fr++)
                {
                    if (fr % 6 == 0) Shot("ai-" + f + "-0f-" + fr.ToString("D3"));
                    yield return null;
                }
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
                    if (root != null && f == EditorFacility.VAB)
                    {
                        // Shared depth: sink the pod half into the pad (the editor floor maps onto the pad surface); the pad must
                        // hide its lower half. Also log what is under the pod with a ray from the flight camera.
                        var eb = EditorBounds.Instance;
                        var p0 = root.transform.position;
                        root.transform.position = new Vector3(p0.x, eb.constructionBounds.min.y + 0.2f, p0.z);
                        L(M + ": depth test: pod moved from " + p0 + " to " + root.transform.position + " (floor y " + eb.constructionBounds.min.y + ")");
                        yield return Wait(2, "pod sunk");
                        Shot("ai-" + f + "-2b-depth");
                        yield return Wait(1, "shot");
                        root.transform.position = p0;
                        yield return Wait(1, "pod back");
                    }
                    yield return AiDiag(f.ToString());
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
