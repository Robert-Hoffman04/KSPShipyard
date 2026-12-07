using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KSP.UI.Screens;
using KSPShipyard;
using UnityEngine;

// Flag "shipyard-dev-immersive-light": part lighting at the ManualTest save's time of day (low sun) and craft loading.
// A copy of saves/ManualTest (the user's save is never written) is loaded; real click on the VAB; Kerbal X loaded through the
// real Load dialog with real clicks (no loading screen may show); lighting measured per camera; stock flight reference of the
// same craft from the same camera pose; then the editor again for the per-cause experiments.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        const string LtSave = "shipyard-dev-light";
        static Color ltFlightSun, ltFlightAmb;
        static bool ltHaveFlight;
        static Dictionary<string, string> ltCamLog;

        static string Col(Color c) => "(" + c.r.ToString("F3") + "," + c.g.ToString("F3") + "," + c.b.ToString("F3") + "," + c.a.ToString("F2") + ")";

        static void LtPreRender(Camera c)
        {
            if (ltCamLog == null || ltCamLog.ContainsKey(c.name)) return;
            var sl = Sun.Instance != null ? Sun.Instance.sunLight : null;
            ltCamLog[c.name] = "depth " + c.depth + " path " + c.actualRenderingPath + " hdr " + c.allowHDR + " mask 0x" + c.cullingMask.ToString("X")
                + " sun " + (sl ? "en " + sl.enabled + " col " + Col(sl.color) + " int " + sl.intensity + " shadows " + sl.shadows : "null")
                + " ambient " + RenderSettings.ambientMode + " " + Col(RenderSettings.ambientLight) + " ambInt " + RenderSettings.ambientIntensity
                + " legacyAmbient " + Col(Shader.GetGlobalColor("legacyAmbientColor")) + " reflInt " + RenderSettings.reflectionIntensity
                + " defRefl " + RenderSettings.defaultReflectionMode + " customRefl " + (RenderSettings.customReflection ? RenderSettings.customReflection.name : "null")
                + " sunRS " + (RenderSettings.sun ? RenderSettings.sun.name : "null")
                + " comps [" + string.Join(",", c.GetComponents<Component>().Select(x => x.GetType().Name).ToArray()) + "]";
            if (ltHaveFlight == false && c.name == "Camera 00" && HighLogic.LoadedScene == GameScenes.FLIGHT && sl) { ltFlightSun = sl.color; ltFlightAmb = RenderSettings.ambientLight; }
        }

        IEnumerator LtDiag(string tag, Part p)
        {
            ltCamLog = new Dictionary<string, string>();
            Camera.onPreRender += LtPreRender;
            for (int i = 0; i < 3; i++) yield return null;
            Camera.onPreRender -= LtPreRender;
            foreach (var kv in ltCamLog) L("LT " + tag + " cam '" + kv.Key + "' " + kv.Value);
            ltCamLog = null;
            foreach (var rp in Resources.FindObjectsOfTypeAll<ReflectionProbe>())
                if (rp.gameObject.scene.IsValid())
                    L("LT " + tag + " probe '" + PathOf(rp.transform) + "' scene " + rp.gameObject.scene.name + " en " + rp.enabled + " act " + rp.gameObject.activeInHierarchy + " mode " + rp.mode + " size " + rp.size + " pos " + rp.transform.position
                        + " int " + rp.intensity + " imp " + rp.importance + " mask 0x" + rp.cullingMask.ToString("X") + " clear " + rp.clearFlags + " tex " + (rp.texture ? rp.texture.name : "null") + " baked " + (rp.bakedTexture ? rp.bakedTexture.name : "null"));
            foreach (var lt in Object.FindObjectsOfType<Light>())
                if (lt.enabled) L("LT " + tag + " light '" + PathOf(lt.transform) + "' scene " + lt.gameObject.scene.name + " " + lt.type + " int " + lt.intensity + " col " + Col(lt.color) + " mask 0x" + lt.cullingMask.ToString("X") + " dir " + lt.transform.forward);
            var star = Planetarium.fetch != null ? Planetarium.fetch.Sun : null; var body = FlightGlobals.currentMainBody;
            if (star != null && body != null && p != null)
                L("LT " + tag + " UT " + Planetarium.GetUniversalTime().ToString("F1") + " sun elevation dot " + Vector3d.Dot((star.position - body.position).normalized, ((Vector3d)FlightCamera.fetch.transform.position - body.position).normalized).ToString("F3"));
            if (p != null)
            {
                var r = p.GetComponentsInChildren<MeshRenderer>(false).Where(x => x.enabled).OrderByDescending(x => x.bounds.size.sqrMagnitude).FirstOrDefault();
                if (r != null)
                {
                    var m = r.sharedMaterial;
                    var probes = new List<UnityEngine.Rendering.ReflectionProbeBlendInfo>();
                    r.GetClosestReflectionProbes(probes);
                    string props = "";
                    foreach (var n in new[] { "_Color", "_SpecColor", "_RimColor", "_TemperatureColor", "_BurnColor", "_EmissiveColor" }) if (m.HasProperty(n)) props += " " + n + Col(m.GetColor(n));
                    foreach (var n in new[] { "_Shininess", "_RimFalloff", "_Opacity", "_Smoothness", "_Metallic" }) if (m.HasProperty(n)) props += " " + n + " " + m.GetFloat(n).ToString("F3");
                    L("LT " + tag + " part '" + p.partInfo.name + "' r '" + PathOf(r.transform) + "' layer " + r.gameObject.layer + " shader " + m.shader.name + " kw [" + string.Join(",", m.shaderKeywords) + "] probeUsage " + r.reflectionProbeUsage
                        + " lightProbeUsage " + r.lightProbeUsage + " probes [" + string.Join(",", probes.Select(b => b.probe.name + ":" + b.weight.ToString("F2")).ToArray()) + "] probeAnchor " + (r.probeAnchor ? r.probeAnchor.name : "null") + props);
                    var mpb = new MaterialPropertyBlock(); r.GetPropertyBlock(mpb);
                    L("LT " + tag + " part mpb rim " + Col(mpb.GetColor("_RimColor")) + " temp " + Col(mpb.GetColor("_TemperatureColor")) + " burn " + Col(mpb.GetColor("_BurnColor")) + " opacity " + mpb.GetFloat("_Opacity"));
                }
            }
            L("LT " + tag + " global kw [" + string.Join(",", new[] { "SHADOWS_SCREEN", "LIGHTMAP_ON", "DIRLIGHTMAP_COMBINED", "UNITY_HDR_ON", "SOFTPARTICLES_ON", "LIGHTPROBE_SH", "VERTEXLIGHT_ON", "DIRECTIONAL", "SCATTERER_MERGED_DEPTH", "SCATTERER_EVE_SHADOWS" }.Where(Shader.IsKeywordEnabled).ToArray()) + "]");
        }

        static Part LtTank() => EditorLogic.fetch != null && EditorLogic.fetch.ship != null ? EditorLogic.fetch.ship.parts.Where(x => x.partInfo.name.Contains("Tank") || x.partInfo.name.Contains("fuel")).OrderByDescending(x => x.mass).FirstOrDefault() ?? EditorLogic.fetch.ship.parts.FirstOrDefault() : null;

        IEnumerator LtOpenVab(string M)
        {
            if (HighLogic.LoadedScene != GameScenes.SPACECENTER) { HighLogic.LoadScene(GameScenes.SPACECENTER); yield return AiWaitScene(GameScenes.SPACECENTER, "lt-ksc"); }
            if (aiTimedOut) yield break;
            yield return Wait(5, "space center settles");
            yield return AiCloseDialogs(M);
            var b = (SpaceCenterBuilding)Object.FindObjectOfType<VehicleAssemblyBuilding>();
            bool ok = b != null && BuildingPoint(b, out var at, out var how);
            Check(ok, M + ": a screen point on the VAB");
            if (!ok) { aiTimedOut = true; yield break; }
            BuildingPoint(b, out at, out how);
            yield return OsClick(at, false);
            yield return Wait(1, "hover");
            if (HighLogic.LoadedScene == GameScenes.SPACECENTER) yield return OsClick(at, false);
            yield return AiWaitScene(GameScenes.EDITOR, "lt-noeditor");
            if (aiTimedOut) yield break;
            float t0 = Time.realtimeSinceStartup;
            while (ImmersiveEditor.HoldingLoadingScreen && Time.realtimeSinceStartup - t0 < 30) yield return null;
            Check(ImmersiveEditor.Active && !ImmersiveEditor.HoldingLoadingScreen, M + ": immersive VAB open, first-open loading screen released (" + (Time.realtimeSinceStartup - t0).ToString("F1") + " s)");
            yield return Wait(6, "terrain builds");
            yield return AiCloseDialogs(M);
        }

        /// <summary>Kerbal X through the stock Load dialog: real clicks on Load, the craft's entry and the dialog's Load button.
        /// Every frame for 6 s after the last click the loading screen must stay down.</summary>
        IEnumerator LtLoadDialog(string M, string shotTag, string craft = "Kerbal X")
        {
            var el = EditorLogic.fetch;
            yield return OsClick(ScreenCenter(el.loadBtn.gameObject), false);
            CraftBrowserDialog dlg = null;
            for (float t = Time.realtimeSinceStartup; dlg == null && Time.realtimeSinceStartup - t < 10;) { yield return null; dlg = Object.FindObjectOfType<CraftBrowserDialog>(); }
            Check(dlg != null, M + ": the Load dialog opens");
            if (dlg == null) { Shot(shotTag + "-nodialog"); yield break; }
            yield return Wait(1, "dialog fills");
            var entry = Object.FindObjectsOfType<CraftEntry>().FirstOrDefault(e => e.craftName == craft && !e.isStock) ?? Object.FindObjectsOfType<CraftEntry>().FirstOrDefault(e => e.craftName == craft);
            L(M + ": entries [" + string.Join(", ", Object.FindObjectsOfType<CraftEntry>().Select(e => e.craftName + (e.isStock ? "(stock)" : "")).ToArray()) + "]");
            Check(entry != null, M + ": " + craft + " listed");
            if (entry == null) { Shot(shotTag + "-noentry"); yield break; }
            yield return OsClick(ScreenCenter(entry.Toggle.gameObject), false);
            yield return Wait(1, "selected");
            var btn = (UnityEngine.UI.Button)typeof(CraftBrowserDialog).GetField("btnLoad", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(dlg);
            Shot(shotTag + "-dialog");
            yield return null;
            yield return OsClick(ScreenCenter(btn.gameObject), false);
            int shown = 0, frames = 0; bool held = false;
            for (float t = Time.realtimeSinceStartup; Time.realtimeSinceStartup - t < 6; frames++)
            {
                if (LoadingCoverShown()) { if (shown == 0) Shot(shotTag + "-loadingscreen"); shown++; }
                held |= ImmersiveEditor.HoldingLoadingScreen;
                if (frames % 15 == 0) Shot(shotTag + "-f" + frames.ToString("D3"));
                yield return null;
            }
            Check(shown == 0 && !held, M + ": no loading screen while the craft loads (" + shown + "/" + frames + " frames shown, held " + held + ")");
            Check(el.ship != null && el.ship.parts.Count > 10, M + ": " + craft + " loaded (" + (el.ship != null ? el.ship.parts.Count : 0) + " parts)");
        }

        IEnumerator ImmersiveLight()
        {
            const string M = "LT";
            yield return new WaitForSeconds(5);
            string root = KSPUtil.ApplicationRootPath, src = Path.Combine(root, "saves/ManualTest"), dst = Path.Combine(root, "saves/" + LtSave);
            if (Directory.Exists(dst)) Directory.Delete(dst, true);
            foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories)) { var d = Path.Combine(dst, f.Substring(src.Length + 1)); Directory.CreateDirectory(Path.GetDirectoryName(d)); File.Copy(f, d); }
            var h = new HarmonyLib.Harmony("KSPShipyardDev.lt");
            h.Patch(HarmonyLib.AccessTools.Method(typeof(LoadingBufferMask), "Show"), postfix: new HarmonyLib.HarmonyMethod(typeof(Runner), nameof(LtShowProbe)));
            var g = GamePersistence.LoadGame("persistent", LtSave, true, false);
            HighLogic.SaveFolder = LtSave;
            HighLogic.CurrentGame = g;
            g.Start();
            yield return AiWaitScene(GameScenes.SPACECENTER, "lt-start");
            if (aiTimedOut) yield break;
            ImmersiveEditor.Enabled = true;
            stockEditorVisit = true;
            yield return Wait(3, "ksc");
            {
                // The user's shots: low golden morning sun. Pick the UT in the next day with sun elevation dot nearest 0.15, rising.
                var star = Planetarium.fetch.Sun; var kb = FlightGlobals.GetHomeBody();
                double ut0 = Planetarium.GetUniversalTime(), best = ut0, bestErr = 9; double prev = 0;
                for (int k = 0; k <= 96; k++)
                {
                    double ut = ut0 + k * kb.rotationPeriod / 96;
                    Planetarium.SetUniversalTime(ut);
                    yield return null; yield return null;
                    double d = Vector3d.Dot((star.position - kb.position).normalized, ((Vector3d)SpaceCenter.Instance.SpaceCenterTransform.position - kb.position).normalized);
                    if (k > 0 && d > prev && System.Math.Abs(d - 0.15) < bestErr) { bestErr = System.Math.Abs(d - 0.15); best = ut; }
                    prev = d;
                }
                Planetarium.SetUniversalTime(best);
                L(M + ": low sun: UT " + ut0.ToString("F0") + " -> " + best.ToString("F0"));
                GamePersistence.SaveGame("persistent", LtSave, SaveMode.OVERWRITE);
                yield return Wait(3, "low sun");
            }

            Step(M + " editor A");
            yield return LtOpenVab(M);
            if (aiTimedOut) yield break;
            yield return LtLoadDialog(M, "lt-A-load");
            yield return Wait(4, "craft settles");
            var vc = Object.FindObjectOfType<VABCamera>();
            if (vc != null) L(M + ": VAB camera hdg " + vc.camHdg + " pitch " + vc.camPitch);
            yield return LtDiag("editorA", LtTank());
            RecordEditorView(M, "LaunchPad", EditorLogic.fetch.ship.parts[0]);
            Shot("lt-A-editor");
            yield return Wait(1, "shot");

            Step(M + " flight reference");
            ImmersiveEditor.Enabled = false;
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return AiWaitScene(GameScenes.SPACECENTER, "lt-ref-ksc");
            if (aiTimedOut) yield break;
            yield return Wait(2, "ksc");
            FlightDriver.StartWithNewLaunch(Path.Combine(root, "saves/" + LtSave + "/Ships/VAB/Kerbal X.craft"), "Squad/Flags/default", "LaunchPad", new VesselCrewManifest());
            yield return AiWaitScene(GameScenes.FLIGHT, "lt-ref");
            if (aiTimedOut) yield break;
            float tr = Time.realtimeSinceStartup; int calm = 0;
            while (Time.realtimeSinceStartup - tr < 30 && calm < 30)
            {
                yield return null;
                var av = FlightGlobals.ActiveVessel;
                bool okf = FlightGlobals.ready && av != null && !av.packed && !LoadingCoverShown() && ImmersiveVisualMods.ModsReady(out _);
                calm = okf && Time.unscaledDeltaTime < 0.3f ? calm + 1 : 0;
            }
            Check(calm >= 30, M + ": flight ready");
            var v = FlightGlobals.ActiveVessel;
            if (editorViews.TryGetValue("LaunchPad", out var ev) && v != null)
            {
                var sp = SpawnOf("LaunchPad"); var fc = FlightCamera.fetch;
                fc.enabled = false;
                float dh = ev.rootUp - Vector3.Dot(v.rootPart.transform.position - sp.position, sp.up);
                for (int k = 0; k < 10; k++)
                {
                    fc.transform.position = sp.position + sp.rotation * ev.rel - sp.up * dh; fc.transform.rotation = sp.rotation * ev.rot;
                    foreach (var c in fc.cameras) { c.fieldOfView = ev.fov; c.ResetProjectionMatrix(); var pm = c.projectionMatrix; pm.m02 = ev.m02; pm.m12 = ev.m12; c.projectionMatrix = pm; }
                    yield return null;
                }
                var tank = v.parts.Where(x => x.partInfo.name.Contains("Tank") || x.partInfo.name.Contains("fuel")).OrderByDescending(x => x.mass).FirstOrDefault();
                yield return LtDiag("flight", tank);
                ltHaveFlight = true;
                L(M + ": flight sun at Camera 00 " + Col(ltFlightSun) + " ambient " + Col(ltFlightAmb));
                Shot("lt-ref-flight");
                yield return Wait(1, "shot");
                foreach (var c in fc.cameras) c.ResetProjectionMatrix();
                fc.enabled = true;
            }

            Step(M + " editor B (before the fix: Sun not turned into editor axes)");
            ImmersiveEditor.Enabled = true;
            ImmersiveEditorWorld.DebugWorldSun = true;
            yield return LtOpenVab(M);
            if (aiTimedOut) yield break;
            yield return LtLoadDialog(M, "lt-B-load");
            yield return Wait(4, "craft settles");
            if (vc == null) vc = Object.FindObjectOfType<VABCamera>();
            yield return LtDiag("editorB", LtTank());
            Shot("lt-B-editor-worldsun");
            yield return Wait(1, "shot");
            ImmersiveEditorWorld.DebugWorldSun = false;
            Step(M + " exit");
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return AiWaitScene(GameScenes.SPACECENTER, "lt-end");
        }

        static int ltX; static Color ltSavedSun, ltSavedAmb;
        static void LtXPre(Camera c)
        {
            if (EditorCamera.Instance == null || c != EditorCamera.Instance.cam) return;
            var sl = Sun.Instance.sunLight; ltSavedSun = sl.color; ltSavedAmb = RenderSettings.ambientLight;
            if (ltX == 1) sl.color = ltFlightSun;
            if (ltX == 2) RenderSettings.ambientLight = ltFlightAmb;
        }
        static void LtXPost(Camera c)
        {
            if (EditorCamera.Instance == null || c != EditorCamera.Instance.cam) return;
            Sun.Instance.sunLight.color = ltSavedSun; RenderSettings.ambientLight = ltSavedAmb;
        }

        static void LtShowProbe() => L("LT LoadingBufferMask.Show in " + HighLogic.LoadedScene + " from " + System.Environment.StackTrace.Replace("\n", " | "));
    }
}
