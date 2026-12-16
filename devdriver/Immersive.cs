using System.Collections;
using System.IO;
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
        static System.Collections.Generic.HashSet<string> renderSeen;
        /// <summary>Once per camera (by name + matrix): which cameras render, their mask and lens shift at render time.</summary>
        static void AiRenderLog(string tag)
        {
            renderSeen = new System.Collections.Generic.HashSet<string>();
            Camera.CameraCallback cb = null;
            int frames = 0;
            cb = c =>
            {
                string k = c.name + " " + c.projectionMatrix.m02.ToString("F3") + " " + c.cullingMask.ToString("X");
                if (renderSeen.Add(k)) L("AI render " + tag + ": camera '" + c.name + "' depth " + c.depth + " mask 0x" + c.cullingMask.ToString("X") + " m02 " + c.projectionMatrix.m02.ToString("F3") + " nonJitP m02 " + c.nonJitteredProjectionMatrix.m02.ToString("F3") + " target " + (c.targetTexture ? c.targetTexture.name : "screen") + " pos " + c.transform.position.ToString("F1"));
                if (c.name == "UIMainCamera" && ++frames > 20) Camera.onPreRender -= cb;
            };
            Camera.onPreRender += cb;
        }

        /// <summary>Every lens flare / light flare in the loaded scenes (the water-tower glare).</summary>
        static void AiFlares(string tag)
        {
            foreach (var lf in Resources.FindObjectsOfTypeAll<LensFlare>())
                if (lf.gameObject.scene.IsValid()) L("AI flare " + tag + ": LensFlare '" + PathOf(lf.transform) + "' en " + lf.enabled + " active " + lf.gameObject.activeInHierarchy + " layer " + lf.gameObject.layer + " bright " + lf.brightness + " flare " + (lf.flare ? lf.flare.name : "null") + " scene " + lf.gameObject.scene.name + " pos " + lf.transform.position);
            foreach (var lt in Resources.FindObjectsOfTypeAll<Light>())
                if (lt.gameObject.scene.IsValid() && (lt.flare != null || lt.name.ToLower().Contains("tower"))) L("AI flare " + tag + ": Light '" + PathOf(lt.transform) + "' en " + lt.enabled + " active " + lt.gameObject.activeInHierarchy + " flare " + (lt.flare ? lt.flare.name : "null") + " int " + lt.intensity + " scene " + lt.gameObject.scene.name);
            foreach (var t in System.AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Scatterer.SunFlare", false)).Where(x => x != null))
                foreach (var o in Object.FindObjectsOfType(t))
                {
                    var mat = (Material)t.GetField("sunglareMaterial").GetValue(o);
                    var src = (Transform)t.GetField("sourceScaledTransform").GetValue(o);
                    var wp = mat != null && mat.HasProperty("sunWorldPosition") ? (Vector3)mat.GetVector("sunWorldPosition") : Vector3.zero;
                    string sc = string.Join(" ", Camera.allCameras.Where(c => c.name == "Camera 00" || c.name == "Camera ScaledSpace" || c.name == "Main Camera").Select(c => c.name + " vp " + c.WorldToViewportPoint(c.name == "Camera ScaledSpace" && src ? src.position : wp).ToString("F3") + " fov " + c.fieldOfView.ToString("F1") + " m02 " + c.projectionMatrix.m02.ToString("F3")).ToArray());
                    L("AI flare " + tag + ": Scatterer SunFlare '" + t.GetField("sourceName").GetValue(o) + "' rendering " + t.GetProperty("FlareRendering").GetValue(o, null) + " sunWorldPos " + wp + " | " + sc);
                    var go = ((Component)o).gameObject;
                    foreach (var r in Resources.FindObjectsOfTypeAll<Renderer>()) if (r.sharedMaterial == mat) L("AI flare " + tag + ": sunglare renderer '" + PathOf(r.transform) + "' layer " + r.gameObject.layer + " en " + r.enabled + " active " + r.gameObject.activeInHierarchy + " pos " + r.transform.position + " bounds " + r.bounds.center);
                }
            foreach (var r in Resources.FindObjectsOfTypeAll<Renderer>())
            {
                if (!r.gameObject.scene.IsValid() || !r.name.Contains("fx_flare")) continue;
                if (!r.transform.IsChildOf(r.transform.root) || !PathOf(r.transform).Contains("LaunchPad")) continue;
                var comps = string.Join(",", r.GetComponents<Component>().Select(x => x.GetType().Name).ToArray()) + " | parent " + string.Join(",", r.transform.parent.GetComponents<Component>().Select(x => x.GetType().Name).ToArray());
                var m = r.sharedMaterial;
                var tw = r.transform.parent.parent;
                L("AI flare " + tag + ": fx local to '" + tw.name + "' pos " + tw.InverseTransformPoint(r.bounds.center).ToString("F2") + " rot " + (Quaternion.Inverse(tw.rotation) * r.transform.rotation).eulerAngles.ToString("F0"));
                L("AI flare " + tag + ": fx '" + PathOf(r.transform) + "' en " + r.enabled + " active " + r.gameObject.activeInHierarchy + " vis " + r.isVisible + " rot " + r.transform.rotation.eulerAngles.ToString("F0") + " fwd " + r.transform.forward.ToString("F2") + " scale " + r.transform.lossyScale.ToString("F2") + " comps " + comps
                    + " mat " + (m ? m.name + " col " + (m.HasProperty("_Color") ? m.color.ToString() : "-") + " tint " + (m.HasProperty("_TintColor") ? m.GetColor("_TintColor").ToString() : "-") : "null"));
            }
            // Renderers drawn near the glare seen at the tower top in the editor view (screen ~ (606, 1372) of 2560x1600).
            var c00 = Camera.allCameras.FirstOrDefault(c => c.name == "Camera 00");
            if (c00 != null)
            {
                var g = new Vector2(606f / 2560f * Screen.width, 1372f / 1600f * Screen.height);
                foreach (var r in Object.FindObjectsOfType<Renderer>())
                {
                    if (!r.enabled || !r.isVisible) continue;
                    var sp = c00.WorldToScreenPoint(r.bounds.center);
                    if (sp.z <= 0 || ((Vector2)sp - g).magnitude > 150 || r.bounds.size.magnitude > 60) continue;
                    L("AI flare " + tag + ": near glare '" + PathOf(r.transform) + "' " + r.GetType().Name + " layer " + r.gameObject.layer + " scr " + ((Vector2)sp).ToString("F0") + " size " + r.bounds.size.magnitude.ToString("F1") + " shader " + (r.sharedMaterial ? r.sharedMaterial.shader.name : "null") + " scene " + r.gameObject.scene.name);
                }
                foreach (var lt in Object.FindObjectsOfType<Light>())
                {
                    if (!lt.enabled) continue;
                    var sp = c00.WorldToScreenPoint(lt.transform.position);
                    if (sp.z > 0 && ((Vector2)sp - g).magnitude < 300) L("AI flare " + tag + ": light near glare '" + PathOf(lt.transform) + "' " + lt.type + " int " + lt.intensity + " scr " + ((Vector2)sp).ToString("F0") + " flare " + (lt.flare ? lt.flare.name : "none") + " scene " + lt.gameObject.scene.name);
                }
            }
            foreach (var c in Camera.allCameras) L("AI flare " + tag + ": cam " + c.name + " flareLayer " + (c.GetComponent<FlareLayer>() != null ? c.GetComponent<FlareLayer>().enabled.ToString() : "none"));
        }

        /// <summary>Real click on the stock switch-editor button; the world must show the new editor's default site.</summary>
        IEnumerator AiSwitchEditor(string M, EditorFacility to, string round)
        {
            var btn = EditorLogic.fetch.switchEditorBtn;
            L(M + ": switch editor to " + to + ": button interactable " + btn.interactable + " ui hit [" + UiHitAt(ScreenCenter(btn.gameObject)) + "]");
            yield return OsClick(ScreenCenter(btn.gameObject), false);
            float t0 = Time.realtimeSinceStartup;
            int fr = 0;
            while (Time.realtimeSinceStartup - t0 < 30)
            {
                if (fr % 10 == 0) Shot("ai-switch" + round + "-" + to + "-" + fr.ToString("D3"));
                yield return null; fr++;
                if (EditorDriver.editorFacility == to && !ImmersiveEditor.HoldingLoadingScreen && Time.realtimeSinceStartup - t0 > 2 && EditorLogic.fetch.launchSiteName == ImmersiveEditor.SiteName) break;
            }
            string want = to == EditorFacility.SPH ? "Runway" : "LaunchPad";
            L(M + ": after switch to " + to + ": facility " + EditorDriver.editorFacility + " site " + EditorLogic.fetch.launchSiteName + " world site " + ImmersiveEditor.SiteName + " active " + ImmersiveEditor.Active + " hold " + ImmersiveEditor.HoldingLoadingScreen + " (" + (Time.realtimeSinceStartup - t0).ToString("F1") + " s)");
            Check(EditorDriver.editorFacility == to && ImmersiveEditor.Active && ImmersiveEditor.SiteName == want && !ImmersiveEditor.HoldingLoadingScreen, M + ": switch editor to " + to + " shows " + want);
            yield return Wait(4, "settle");
            AiCams("switch-" + to);
            yield return AiDiag("switch-" + to);
            AiFlares("switch-" + to);
            AiRenderLog("switch-" + to);
            Shot("ai-switch" + round + "-" + to + "-final");
            yield return Wait(1, "shot");
            yield return Wait(10, "later");
            Shot("ai-switch" + round + "-" + to + "-late");
            yield return Wait(1, "shot");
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

        /// <summary>Reference: a stock launch (immersive off) to each named site, screenshotted in flight.</summary>
        IEnumerator AiStockRefs(string craft, string[] sites)
        {
            ImmersiveEditor.Enabled = false;
            foreach (var site in sites)
            {
                if (PSystemSetup.Instance.GetLaunchSite(site) == null && PSystemSetup.Instance.GetSpaceCenterFacility(site) == null) { L("AI ref: no site " + site); continue; }
                L("AI ref: stock launch to " + site);
                FlightDriver.StartWithNewLaunch(craft, "Squad/Flags/default", site, new VesselCrewManifest());
                yield return AiWaitScene(GameScenes.FLIGHT, "ref-" + site);
                if (aiTimedOut) yield break;
                // Flight really ready: vessel loaded and unpacked, the loading screen gone, Scatterer/Parallax ready, then 30
                // calm frames. CHECK-FAILED + shot after 30 s.
                float tr = Time.realtimeSinceStartup; int calm = 0; string why = "";
                while (Time.realtimeSinceStartup - tr < 30)
                {
                    yield return null;
                    var av = FlightGlobals.ActiveVessel;
                    bool mods = ImmersiveVisualMods.ModsReady(out string ms);
                    bool cover = LoadingCoverShown();
                    bool ok = FlightGlobals.ready && av != null && av.loaded && !av.packed && !cover && mods;
                    why = "ready " + FlightGlobals.ready + " vessel " + (av != null) + " unpacked " + (av != null && !av.packed) + " cover " + cover + " " + ms;
                    calm = ok && Time.unscaledDeltaTime < 0.3f ? calm + 1 : 0;
                    if (calm >= 30) break;
                }
                Check(calm >= 30, "AI ref " + site + ": flight ready within 30 s (" + (Time.realtimeSinceStartup - tr).ToString("F1") + " s; " + why + ")");
                if (calm < 30) Shot("ai-ref-" + site + "-notready");
                var v = FlightGlobals.ActiveVessel;
                var spt = KSPShipyard.ImmersiveEditorWorld.SpawnTransform(site);
                if (v != null && spt != null)
                {
                    var rp = Quaternion.Inverse(spt.rotation) * (v.rootPart.transform.position - spt.position);
                    var rr = (Quaternion.Inverse(spt.rotation) * v.rootPart.transform.rotation).eulerAngles;
                    L("AI ref " + site + ": root part in spawn-transform coordinates pos " + rp.ToString("F2") + " rot " + rr.ToString("F1"));
                }
                L("AI ref " + site + ": vessel " + (v ? v.vesselName + " lat " + v.latitude.ToString("F4") + " lon " + v.longitude.ToString("F4") + " alt " + v.altitude.ToString("F1") + " landedAt " + v.landedAt : "none"));
                AiFlares("ref-" + site);
                Shot("ai-ref-" + site + "-flight");
                yield return Wait(1, "shot");
                if (editorViews.TryGetValue(site, out var ev) && v != null)
                {
                    // The same camera as the editor shot, relative to the spawn transform: the craft must be over the same spot.
                    var sp = SpawnOf(site); var fc = FlightCamera.fetch;
                    fc.enabled = false;
                    for (int k = 0; k < 10; k++)
                    {
                        fc.transform.position = sp.position + sp.rotation * ev.rel; fc.transform.rotation = sp.rotation * ev.rot;
                        foreach (var c in fc.cameras) { c.fieldOfView = ev.fov; c.ResetProjectionMatrix(); var pm = c.projectionMatrix; pm.m02 = ev.m02; pm.m12 = ev.m12; c.projectionMatrix = pm; }
                        yield return null;
                    }
                    var cam0 = fc.cameras[0];
                    L("AI ref " + site + ": editor-view camera rel spawn " + ev.rel.ToString("F2") + "; root part on screen " + cam0.WorldToScreenPoint(v.rootPart.transform.position).ToString("F0")
                        + ", editor shot had root on screen " + ev.rootScreen.ToString("F0") + " (root " + ev.rootUp.ToString("F2") + " m up the spawn axis there vs " + (Vector3.Dot(v.rootPart.transform.position - sp.position, sp.up)).ToString("F2") + " here)");
                    Shot("ai-ref-" + site + "-editorview");
                    yield return Wait(1, "shot");
                    // The editor craft floats; lower the camera by the height difference along the spawn axis so the craft is
                    // at the same height relative to the camera: same screen point iff same horizontal spot.
                    float dh = ev.rootUp - Vector3.Dot(v.rootPart.transform.position - sp.position, sp.up);
                    for (int k = 0; k < 10; k++) { fc.transform.position = sp.position + sp.rotation * ev.rel - sp.up * dh; fc.transform.rotation = sp.rotation * ev.rot; yield return null; }
                    L("AI ref " + site + ": height-matched editor view: root part on screen " + cam0.WorldToScreenPoint(v.rootPart.transform.position).ToString("F0") + ", editor shot " + ev.rootScreen.ToString("F0"));
                    Shot("ai-ref-" + site + "-editorview-heightmatched");
                    yield return Wait(1, "shot");
                    foreach (var c in fc.cameras) c.ResetProjectionMatrix();
                    fc.enabled = true;
                }
                AiSiteDump("ref-" + site, site);
                yield return AiDiag("ref-" + site);
                HighLogic.LoadScene(GameScenes.SPACECENTER);
                yield return AiWaitScene(GameScenes.SPACECENTER, "ref-back");
                if (aiTimedOut) yield break;
            }
            ImmersiveEditor.Enabled = true;
        }

        static bool LoadingCoverShown()
        {
            var inst = HarmonyLib.AccessTools.Field(typeof(LoadingBufferMask), "Instance")?.GetValue(null) as LoadingBufferMask;
            if (inst == null || !inst.gameObject.activeInHierarchy) return false;
            var cgs = inst.GetComponentsInChildren<CanvasGroup>(false);
            if (cgs.Length > 0) return cgs.Any(c => c.alpha > 0.01f);
            return inst.GetComponentsInChildren<UnityEngine.UI.Graphic>(false).Any(g => g.enabled && g.color.a > 0.01f);
        }

        /// <summary>Stock discovery for the launch sites that need a point-of-interest visit (LaunchSite.requiresPOIVisit,
        /// EditorDriver checks ProgressTracking.NodeComplete(poiName)): completes that progress node, as reaching it would.</summary>
        void AiUnlockSites()
        {
            foreach (var ls in PSystemSetup.Instance.LaunchSites)
            {
                string st = ls.requiresPOIVisit ? (ProgressTracking.Instance != null && ProgressTracking.Instance.NodeComplete(ls.poiName) ? "discovered" : "locked") : "open";
                L("AI sites: '" + ls.name + "' facility " + ls.editorFacility + " poi '" + ls.poiName + "' " + st);
                if (st != "locked") continue;
                var node = ProgressTracking.Instance.FindNode(ls.poiName);
                if (node == null) { L("AI sites: no progress node " + ls.poiName); continue; }
                node.Complete();
                L("AI sites: '" + ls.name + "' unlocked (" + ls.poiName + " complete " + ProgressTracking.Instance.NodeComplete(ls.poiName) + ")");
            }
            GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
        }

        /// <summary>Clean sandbox save "ManualTest" for hand testing: every facility at max level, other launch sites allowed,
        /// every POI site discovered the stock way; then the VAB and SPH pickers are opened and their sites logged.</summary>
        IEnumerator MakeManualTest()
        {
            const string M = "MT", name = "ManualTest";
            yield return new WaitForSeconds(5);
            Step(M + " create");
            HighLogic.SaveFolder = name;
            var gp = new GameParameters();
            gp.Difficulty.AllowOtherLaunchSites = true;
            var g = GamePersistence.CreateNewGame(name, Game.Modes.SANDBOX, gp, "Squad/Flags/default", GameScenes.SPACECENTER, EditorFacility.VAB);
            HighLogic.CurrentGame = g;
            GamePersistence.SaveGame(g, "persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            g.Start();
            yield return AiWaitScene(GameScenes.SPACECENTER, "mt-ksc");
            if (aiTimedOut) yield break;
            yield return Wait(5, "space center settles");
           
            foreach (var kv in ScenarioUpgradeableFacilities.protoUpgradeables)
            {
                foreach (var fr in kv.Value.facilityRefs)
                    if (fr.FacilityLevel != fr.MaxLevel) fr.SetLevel(fr.MaxLevel);
                float lv = ScenarioUpgradeableFacilities.GetFacilityLevel(kv.Key);
                L(M + ": facility " + kv.Key + " level " + lv.ToString("F2") + " (refs " + kv.Value.facilityRefs.Count + ")");
                Check(lv >= 0.999f, M + ": " + kv.Key + " at max level");
            }
            L(M + ": sandbox " + (HighLogic.CurrentGame.Mode == Game.Modes.SANDBOX) + ", AllowOtherLaunchSites " + HighLogic.CurrentGame.Parameters.Difficulty.AllowOtherLaunchSites);
            AiUnlockSites();   // completes the POI nodes, saves persistent
            Check(HighLogic.CurrentGame.Parameters.Difficulty.AllowOtherLaunchSites, M + ": other launch sites allowed");
            foreach (var f in new[] { EditorFacility.VAB, EditorFacility.SPH })
            {
                EditorDriver.StartEditor(f);
                yield return AiWaitScene(GameScenes.EDITOR, "mt-" + f);
                if (aiTimedOut) yield break;
                float t0 = Time.realtimeSinceStartup;
                while (ImmersiveEditor.HoldingLoadingScreen && Time.realtimeSinceStartup - t0 < 30) yield return null;
                yield return Wait(8, "editor settles");
                yield return AiCloseDialogs(M);
                var ctl = Resources.FindObjectsOfTypeAll<KSP.UI.UILaunchsiteController>().FirstOrDefault(x => x.gameObject.scene.IsValid() && x.gameObject.activeInHierarchy) ?? Resources.FindObjectsOfTypeAll<KSP.UI.UILaunchsiteController>().FirstOrDefault(x => x.gameObject.scene.IsValid());
                if (ctl != null)
                {
                    var sel0 = (Component)typeof(KSP.UI.UILaunchsiteController).GetField("launchSitesSelectable", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(ctl);
                    var hover0 = VisibleStrip(sel0.gameObject);
                    for (int k = 0; k <= 10; k++) { MoveCursor(hover0 + new Vector2(0, (10 - k) * -8f)); yield return null; }
                    yield return Wait(2, "picker open");
                }
                var sites = ctl != null ? PadItems(ctl, true).Select(i => PadSite(i)).ToList() : new System.Collections.Generic.List<string>();
                var expect = new[] { "LaunchPad", "Runway" }.Concat(PSystemSetup.Instance.LaunchSites.Select(x => x.name)).Where(s => EditorDriver.editorFacility == EditorFacility.SPH ? PSystemSetup.Instance.GetLaunchSite(s) == null ? s == "Runway" : PSystemSetup.Instance.GetLaunchSite(s).editorFacility == EditorFacility.SPH : PSystemSetup.Instance.GetLaunchSite(s) == null ? s == "LaunchPad" : PSystemSetup.Instance.GetLaunchSite(s).editorFacility == EditorFacility.VAB).Distinct().ToList();
                L(M + ": " + f + " controller " + (ctl != null) + " valid [" + string.Join(", ", EditorDriver.ValidLaunchSites.ToArray()) + "] picker sites [" + string.Join(", ", sites.ToArray()) + "] expected [" + string.Join(", ", expect.ToArray()) + "]");
                Check(expect.All(sites.Contains), M + ": every " + f + " site is in the picker");
                if (ctl != null)
                {
                    var sel = (Component)typeof(KSP.UI.UILaunchsiteController).GetField("launchSitesSelectable", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(ctl);
                    var hover = VisibleStrip(sel.gameObject);
                    for (int k = 0; k <= 10; k++) { MoveCursor(hover + new Vector2(0, (10 - k) * -8f)); yield return null; }
                    yield return Wait(1.5f, "picker open");
                }
                Shot("mt-" + f + "-picker");
                yield return Wait(1, "shot");
                MoveCursor(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f));
            }
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return AiWaitScene(GameScenes.SPACECENTER, "mt-back");
            yield return Wait(4, "back");
            GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            L(M + ": saved " + name);
        }

        /// <summary>Flag "shipyard-dev-immersive-kx": stock Kerbal X loaded in the VAB; logs every light and each launch clamp's
        /// tower, screenshots from two angles (part lighting vs the scenery, clamp towers).</summary>
        IEnumerator AiKerbalX(string M)
        {
            string path = Path.Combine(KSPUtil.ApplicationRootPath, "Ships/VAB/Kerbal X.craft");
            L(M + ": loading " + path + " exists " + File.Exists(path));
            EditorLogic.LoadShipFromFile(path);
            yield return Wait(4, "craft loads");
            foreach (var lt in Resources.FindObjectsOfTypeAll<Light>())
                if (lt.gameObject.scene.IsValid() && lt.enabled && lt.gameObject.activeInHierarchy)
                    L(M + " kx light '" + PathOf(lt.transform) + "' scene " + lt.gameObject.scene.name + " " + lt.type + " int " + lt.intensity + " col " + lt.color + " mask 0x" + lt.cullingMask.ToString("X") + " mode " + lt.renderMode + " dir " + lt.transform.forward + " pos " + lt.transform.position + " range " + lt.range);
            L(M + " kx render: sun " + (RenderSettings.sun ? RenderSettings.sun.name : "null") + " ambient " + RenderSettings.ambientMode + " " + RenderSettings.ambientLight + " sky " + RenderSettings.ambientSkyColor + " intensity " + RenderSettings.ambientIntensity + " refl " + RenderSettings.reflectionIntensity + " customRefl " + (RenderSettings.customReflection ? RenderSettings.customReflection.name : "null") + " defaultRefl " + RenderSettings.defaultReflectionMode);
            var ship = EditorLogic.fetch.ship;
            if (ship != null) foreach (var p in ship.parts)
            {
                var c = p.FindModuleImplementing<LaunchClamp>();
                if (c == null) continue;
                var ts = p.FindModelTransform(c.trf_towerStretch_name);
                L(M + " kx clamp " + p.persistentId + " pos " + p.transform.position + " layer " + p.gameObject.layer + " height " + c.height + " initialHeight " + c.initialHeight + " scale " + c.scaleFactor + " stretch " + (ts ? ts.position + " lscale " + ts.localScale + " lossy " + ts.lossyScale : "null"));
                foreach (var r in p.GetComponentsInChildren<Renderer>(true))
                    L(M + " kx clamp r '" + PathOf(r.transform) + "' en " + r.enabled + " active " + r.gameObject.activeInHierarchy + " layer " + r.gameObject.layer + " vis " + r.isVisible + " bounds " + r.bounds.center + " " + r.bounds.size + " shader " + (r.sharedMaterial ? r.sharedMaterial.shader.name : "null"));
            }
            var r0 = ship != null && ship.parts.Count > 0 ? ship.parts[0] : null;
            if (r0 != null) foreach (var r in r0.GetComponentsInChildren<Renderer>(true).Take(3)) L(M + " kx root r '" + r.name + "' layer " + r.gameObject.layer + " shader " + (r.sharedMaterial ? r.sharedMaterial.shader.name : "null"));
            AiCams("kx");
            Shot("ai-kx-1");
            yield return Wait(1, "shot");
            var ec = EditorCamera.Instance;
            if (ec != null) { var vc = ec.GetComponentInParent<VABCamera>() ?? Object.FindObjectOfType<VABCamera>(); if (vc != null) { vc.camPitch = 0.05f; vc.camHdg += 2.0f; } }
            yield return Wait(2, "camera turns");
            Shot("ai-kx-2");
            yield return Wait(1, "shot");
        }

        IEnumerator Immersive(string refCraft)
        {
            const string M = "AI";
            // Making History's Desert/Woomerang pads are offered only with the game's "Allow other launch sites" option
            // (EditorDriver.OtherLaunchSitesValid); the test save has it off.
            var dif = HighLogic.CurrentGame.Parameters.Difficulty;
            L(M + ": AllowOtherLaunchSites was " + dif.AllowOtherLaunchSites + "; set true for the test");
            dif.AllowOtherLaunchSites = true;
            AiUnlockSites();
            ImmersiveEditor.Enabled = true;
              // this route loads the stock editor scene (its building is hidden, not skipped)
            foreach (var f in new[] { EditorFacility.VAB, EditorFacility.SPH })
            {
                if (f == EditorFacility.SPH && Flag("shipyard-dev-immersive-ref")) yield return AiStockRefs(refCraft, new[] { "LaunchPad", "Runway" }.Concat(PSystemSetup.Instance.LaunchSites.Select(x => x.name)).Where(OnlySite).ToArray());
                if (f == EditorFacility.SPH && (Flag("shipyard-dev-immersive-kx") || SiteFilter() != null || Flag("shipyard-dev-immersive-switch"))) break;   // site-filtered runs check the VAB only
                editorViews.Clear();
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
                AiFlares("ksc-" + f);
                foreach (var d in Object.FindObjectsOfType<PopupDialog>().ToList())
                {
                    var btn = d.GetComponentsInChildren<UnityEngine.UI.Button>(false).FirstOrDefault();
                    if (btn == null) continue;
                    L(M + ": closing dialog '" + d.name + "' with a click on its button '" + btn.name + "'");
                    yield return OsClick(ScreenCenter(btn.gameObject), false);
                    yield return Wait(1, "dialog closes");
                }
                // Click Through Blocker's first-run focus window (IMGUI, shown on every new save) covers the buildings.
                foreach (var mb in Object.FindObjectsOfType<MonoBehaviour>().Where(x => x != null && x.GetType().Name == "OneTimePopup").ToList())
                {
                    L(M + ": removing Click Through Blocker's focus popup");
                    Object.Destroy(mb);
                    yield return null;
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
                L(M + ": " + f + " loading screen dropped, world active " + ImmersiveEditor.Active);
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
                if (Flag("shipyard-dev-immersive-kx")) yield return AiKerbalX(M);
                var pod = Flag("shipyard-dev-immersive-kx") ? null : PartLoader.getPartInfoByName(f == EditorFacility.VAB ? "mk1pod.v2" : "Mark1Cockpit");
                if (pod != null)
                {
                    // Real click on the part's icon in the part list picks it up (stock), then the cursor carries it.
                    KSP.UI.Screens.EditorPartIcon icon = null;
                    for (float ti = Time.realtimeSinceStartup; icon == null && Time.realtimeSinceStartup - ti < 20;)
                    {
                        icon = KSP.UI.Screens.EditorPartList.Instance != null ? KSP.UI.Screens.EditorPartList.Instance.GetComponentsInChildren<KSP.UI.Screens.EditorPartIcon>().FirstOrDefault(i => i.partInfo == pod && i.gameObject.activeInHierarchy) : null;
                        yield return null;
                    }
                    if (icon != null) { yield return OsClick(ScreenCenter(icon.gameObject), false); }
                    else { L(M + ": no icon for " + pod.name + ", SpawnPart"); EditorLogic.fetch.SpawnPart(pod); }
                    MoveCursor(new Vector2(Screen.width * 0.45f, Screen.height * 0.45f));
                    yield return Wait(1, "part held");
                    MoveCursor(new Vector2(Screen.width * 0.55f, Screen.height * 0.5f));
                    yield return Wait(1, "part held");
                    var held = EditorLogic.SelectedPart;
                    if (held == null && EditorLogic.RootPart != null && icon != null)
                    {
                        // The click's release dropped the first part as root; a second real click picks up a new part to carry.
                        L(M + ": first click placed the root; picking up a second " + pod.name);
                        yield return OsClick(ScreenCenter(icon.gameObject), false);
                        MoveCursor(new Vector2(Screen.width * 0.45f, Screen.height * 0.45f));
                        yield return Wait(1, "part held");
                        MoveCursor(new Vector2(Screen.width * 0.7f, Screen.height * 0.4f));
                        yield return Wait(1, "part held");
                        held = EditorLogic.SelectedPart;
                    }
                    L(M + ": held part " + (held ? held.name + " layer " + held.gameObject.layer : "none") + " (icon click " + (icon != null) + ")");
                    Check(held != null && icon != null, M + ": a real click on the part list icon holds the part");
                    Shot("ai-" + f + "-1b-held");
                    yield return Wait(1, "shot");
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
                    AiFlares("editor-" + f);
                    AiRenderLog("editor-" + f);
                    ImmersiveEditorWorld.DebugNoLensShift = true;
                    yield return Wait(1, "no shift");
                    Shot("ai-" + f + "-2c-noshift");
                    yield return Wait(1, "shot");
                    ImmersiveEditorWorld.DebugNoLensShift = false;
                    yield return Wait(1, "shift back");
                    if (Flag("shipyard-dev-immersive-switch") && f == EditorFacility.VAB)
                    {
                        // Stock "switch editor" button, real clicks, VAB -> SPH -> VAB, then exit; the SPH pass is skipped.
                        // Twice, so a second round trip must look like the first open too.
                        yield return AiSwitchEditor(M, EditorFacility.SPH, "");
                        yield return AiSwitchEditor(M, EditorFacility.VAB, "");
                        yield return AiSwitchEditor(M, EditorFacility.SPH, "2");
                        yield return AiSwitchEditor(M, EditorFacility.VAB, "2");
                    }
                    else yield return AiSwitchSites(M, f.ToString(), root);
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

        /// <summary>PLAN §15 site switching: real clicks on every other site in the stock launch-site picker, then back to the
        /// first. Each switch must cover itself with the loading screen, move the world to the site's spawn point and keep the
        /// placed root part where it was on the editor floor.</summary>
        static readonly System.Type itemType = typeof(KSP.UI.UILaunchsiteController).Assembly.GetType("KSP.UI.Screens.EditorLaunchPadItem");
        static System.Collections.Generic.IEnumerable<Component> PadItems(Component ctl, bool all) => ctl.GetComponentsInChildren(itemType, all);
        static string PadSite(Component i) => (string)itemType.GetField("siteName", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic).GetValue(i);

        static Vector2[] Corners(GameObject g)
        {
            var canvas = g.GetComponentInParent<Canvas>();
            var cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            var c = new Vector3[4]; ((RectTransform)g.transform).GetWorldCorners(c);
            return c.Select(x => RectTransformUtility.WorldToScreenPoint(cam, x)).ToArray();
        }
        static string Rect(GameObject g) { var c = Corners(g); return c[0] + "-" + c[2]; }
        static Vector2 VisibleStrip(GameObject g)
        {
            var c = Corners(g);
            float lo = Mathf.Min(c[0].y, c[2].y), hi = Mathf.Max(c[0].y, c[2].y);
            float y = Mathf.Min((lo + hi) / 2, Mathf.Min(hi, Screen.height) - 4);
            return new Vector2((c[0].x + c[2].x) / 2, y);
        }

        IEnumerator AiSwitchSites(string M, string f, Part root)
        {
            var ctl = Object.FindObjectOfType<KSP.UI.UILaunchsiteController>();
            Check(ctl != null, M + ": the stock launch-site picker exists in the " + f);
            if (ctl == null) yield break;
            string first = EditorLogic.fetch.launchSiteName;
            var sites = PadItems(ctl, true).Select(i => PadSite(i)).ToList();
            L(M + ": " + f + " picker sites [" + string.Join(", ", sites.ToArray()) + "], current " + first + ", valid [" + string.Join(", ", EditorDriver.ValidLaunchSites.ToArray()) + "]");
            var order = sites.Where(x => x != first && OnlySite(x)).ToList();
            if (!order.Any()) { L(M + ": only one site in the picker"); yield break; }
            order.Add(first);
            Vector3 rootPos = root != null ? root.transform.position : Vector3.zero;
            RecordEditorView(M, first, root);
            foreach (var site in order)
            {
                // Hover the picker so it slides open, then click the site's toggle.
                // The picker opens while the pointer is over the launch button area (its launchSitesSelectable).
                var sel = (Component)typeof(KSP.UI.UILaunchsiteController).GetField("launchSitesSelectable", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(ctl);
                // Hidden, the panel sits above the top edge; only its lowest strip shows under the top bar: hover there.
                var hover = VisibleStrip(sel.gameObject);
                L(M + ": picker rects: controller " + Rect(ctl.gameObject) + " selectable " + Rect(sel.gameObject));
                L(M + ": hovering the launch-site picker at " + hover + " ui hit [" + UiHitAt(hover) + "]");
                for (int k = 0; k <= 10; k++) { MoveCursor(hover + new Vector2(0, (10 - k) * -8f)); yield return null; }
                Component item = null;
                float tw = Time.realtimeSinceStartup;
                while (Time.realtimeSinceStartup - tw < 5)
                {
                    yield return null;
                    item = PadItems(ctl, false).FirstOrDefault(i => PadSite(i) == site);
                    if (item == null) continue;
                    var c = ScreenCenter(((Component)itemType.GetField("toggleSetDefault").GetValue(item)).gameObject);
                    if (c.y > 0 && c.y < Screen.height && UiHitAt(c).Length > 0) break;
                }
                yield return Wait(0.5f, "picker open");
                var bf = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
                L(M + ": picker state: panel " + ctl.panel.anchoredPosition + " normal " + ctl.positionNormal + " hovered " + ctl.positionHovered + " locked " + ctl.locked
                    + " pointOver " + typeof(KSP.UI.UIHoverSlidePanel).GetField("pointOver", bf).GetValue(ctl) + " ui hit [" + UiHitAt(hover) + "] item rect " + (item != null ? Rect(((Component)itemType.GetField("toggleSetDefault").GetValue(item)).gameObject) : "none")
                    + " locks [" + string.Join(", ", InputLockManager.lockStack.Keys.ToArray()) + "]");
                Shot("ai-" + f + "-site-" + site + "-picker");
                if (item == null) { Check(false, M + ": picker item " + site + " visible"); Shot("ai-" + f + "-site-" + site + "-noitem"); yield return Wait(1, "shot"); continue; }
                var at = ScreenCenter(((Component)itemType.GetField("toggleSetDefault").GetValue(item)).gameObject);
                L(M + ": clicking site " + site + " at " + at + " ui hit [" + UiHitAt(at) + "]");
                yield return OsClick(at, false);
                float t0 = Time.realtimeSinceStartup;
                int fr = 0;
                // Every 6th frame until the cover is gone and 3 s after: none may show black terrain or half-built geometry.
                bool sawHold = false;
                while (Time.realtimeSinceStartup - t0 < 30)
                {
                    sawHold |= ImmersiveEditor.HoldingLoadingScreen;
                    if (fr % 6 == 0) Shot("ai-" + f + "-site-" + site + "-" + fr.ToString("D3"));
                    yield return null; fr++;
                    if (ImmersiveEditor.SiteName == site && !ImmersiveEditor.HoldingLoadingScreen && Time.realtimeSinceStartup - t0 > 1) break;
                }
                Check(ImmersiveEditor.SiteName == site && !ImmersiveEditor.HoldingLoadingScreen, M + ": " + f + " world moved to " + site + " and the loading screen dropped within 30 s (" + (Time.realtimeSinceStartup - t0).ToString("F1") + " s, held " + sawHold + ")");
                float td = Time.realtimeSinceStartup;
                for (; Time.realtimeSinceStartup - td < 3; fr++) { if (fr % 6 == 0) Shot("ai-" + f + "-site-" + site + "-" + fr.ToString("D3")); yield return null; }
                MoveCursor(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f));
                yield return Wait(4, "settle");
                L(M + ": " + site + " editor root pos " + (root ? root.transform.position.ToString("F2") + " rot " + root.transform.rotation.eulerAngles.ToString("F1") : "none"));
                Check(root == null || (root.transform.position - rootPos).magnitude < 0.01f, M + ": the root part stays on the editor floor at " + site + " (" + (root ? root.transform.position.ToString() : "none") + ")");
                Shot("ai-" + f + "-site-" + site + "-final");
                RecordEditorView(M, site, root);
                yield return Wait(1, "shot");
                yield return AiDiag(f + "-" + site);
                AiSiteDump(f + "-" + site, site);
            }
        }

        /// <summary>Launch site model state: its PQSCity/PQSCity2, transform, and every renderer's material, shader, main texture and light state.</summary>
        struct EditorView { public Vector3 rel; public Quaternion rot; public float fov; public float m02, m12; public Vector3 rootScreen; public float rootUp; }
        static readonly System.Collections.Generic.Dictionary<string, EditorView> editorViews = new System.Collections.Generic.Dictionary<string, EditorView>();
        static Transform SpawnOf(string site)
        {
            var fac = PSystemSetup.Instance.GetSpaceCenterFacility(site); var fsp = fac?.GetSpawnPoint(site);
            if (fsp != null) return fsp.GetSpawnPointTransform();
            return PSystemSetup.Instance.GetLaunchSite(site)?.GetSpawnPoint(site)?.GetSpawnPointTransform();
        }
        /// <summary>The world camera pose relative to the spawn transform while the editor shows the site, and the root part's
        /// screen point and height in spawn axes; logs the root's horizontal offset from the spawn axis (must be 0).</summary>
        void RecordEditorView(string M, string site, Part root)
        {
            var sp = SpawnOf(site); var fc = FlightCamera.fetch;
            if (sp == null || fc == null || root == null) return;
            var ecam = EditorCamera.Instance != null ? EditorCamera.Instance.cam : Camera.main;
            var inv = Quaternion.Inverse(sp.rotation);
            // Where the root part appears in the world: the world camera is spawn * (editor camera rel floor), so the root's
            // world-equivalent point is the world camera's view of the editor camera's view of the root.
            var rootView = ecam.transform.InverseTransformPoint(root.transform.position);
            var rootWorld = fc.transform.TransformPoint(rootView);
            var rel = inv * (rootWorld - sp.position);
            editorViews[site] = new EditorView { rel = inv * (fc.transform.position - sp.position), rot = inv * fc.transform.rotation, fov = fc.cameras[0].fieldOfView, m02 = ecam.projectionMatrix.m02, m12 = ecam.projectionMatrix.m12, rootScreen = ecam.WorldToScreenPoint(root.transform.position), rootUp = rel.y };
            L(M + ": " + site + " editor root in spawn coords " + rel.ToString("F2") + " (horizontal offset " + new Vector2(rel.x, rel.z).magnitude.ToString("F2") + " m)");
        }

        /// <summary>Dev flag file "shipyard-dev-immersive-sites": comma-separated site names; refs and switches only to those.</summary>
        static string[] SiteFilter() { var f = Path.Combine(KSPUtil.ApplicationRootPath, "shipyard-dev-immersive-sites"); return File.Exists(f) ? File.ReadAllText(f).Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToArray() : null; }
        static bool OnlySite(string s) { var f = SiteFilter(); return f == null || f.Contains(s); }

        void AiSiteDump(string tag, string site)
        {
            var ls = PSystemSetup.Instance.GetLaunchSite(site);
            if (ls == null) { L("AI site " + tag + ": no LaunchSite (facility " + (PSystemSetup.Instance.GetSpaceCenterFacility(site) != null) + ")"); return; }
            Component city = (Component)ls.pqsCity ?? ls.pqsCity2;
            L("AI site " + tag + ": city " + (city ? city.GetType().Name + " '" + city.name + "' active " + city.gameObject.activeInHierarchy + " pos " + city.transform.position : "null")
                + " lsTransform " + (ls.launchSiteTransform ? PathOf(ls.launchSiteTransform) + " pos " + ls.launchSiteTransform.position + " active " + ls.launchSiteTransform.gameObject.activeInHierarchy : "null")
               );
            if (ls.pqsCity2 != null) L("AI site " + tag + ": pqsCity2 lat " + ls.pqsCity2.lat + " lon " + ls.pqsCity2.lon + " alt " + ls.pqsCity2.alt + " up " + ls.pqsCity2.up + " rot " + ls.pqsCity2.rotation);
            if (city == null) return;
            var spx = ls.GetSpawnPoint(site)?.GetSpawnPointTransform();
            if (spx != null)
            {
                L("AI site " + tag + ": spawn " + PathOf(spx) + " pos " + spx.position.ToString("F2") + " rot " + spx.rotation.eulerAngles.ToString("F1") + " city rot " + city.transform.rotation.eulerAngles.ToString("F1")
                    + " city in spawn coords " + (Quaternion.Inverse(spx.rotation) * (city.transform.position - spx.position)).ToString("F2"));
                foreach (var r in city.GetComponentsInChildren<Renderer>(false))
                    if (r.name == "grid") L("AI site " + tag + ": pad grid centre in spawn coords " + (Quaternion.Inverse(spx.rotation) * (r.bounds.center - spx.position)).ToString("F2"));
                var el = EditorLogic.fetch; var rp = el != null && el.ship != null && el.ship.parts.Count > 0 ? el.ship.parts[0] : null;
                if (rp != null && EditorBounds.Instance != null) L("AI site " + tag + ": editor root rel editor origin " + (rp.transform.position - new Vector3(0, EditorBounds.Instance.constructionBounds.min.y, 0)).ToString("F2"));
            }
            int n = 0;
            foreach (var r in city.GetComponentsInChildren<Renderer>(true))
            {
                if (n++ > 40) break;
                var m = r.sharedMaterial;
                L("AI site " + tag + ": r '" + PathOf(r.transform) + "' en " + r.enabled + " act " + r.gameObject.activeInHierarchy + " layer " + r.gameObject.layer + " vis " + r.isVisible
                    + " mat " + (m ? m.name + " shader " + m.shader.name + " tex " + (m.HasProperty("_MainTex") && m.mainTexture ? m.mainTexture.name + " " + m.mainTexture.width : "none") + " col " + (m.HasProperty("_Color") ? m.color.ToString() : "-") : "null")
                    + " bounds " + r.bounds.center + " " + r.bounds.size);
            }
        }
    }
}
