using System.Collections;
using System.Reflection;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>
    /// PLAN §15 spike (always-immersive VAB/SPH, editor-scene route): the stock editor scene stays, but instead of the VAB/SPH
    /// building it renders the real world at the selected launch site.
    ///
    /// KSP's planet system (PSystemSetup, PQS, ScaledSpace, the FlightCamera stack, galaxy cube, Sun) is DontDestroyOnLoad and
    /// already loaded in the editor; PSystemSetup.SetEditor only switches it off. This turns it on exactly as the Space Center
    /// scene does (PSystemSetup.SetSpaceCentre), centres the floating origin on the launch site's spawn point, hides the
    /// building's renderers, and every frame poses the FlightCamera (which ScaledCamera and the galaxy camera follow) so that it
    /// sees the site the way the editor camera sees the editor floor: world = spawn.position + spawn.rotation * (p - floor),
    /// the same mapping ShipConstruction.PutShipToGround uses for a launch. The editor camera then draws the craft on top.
    /// Off unless <see cref="Enabled"/> (KSPSHIPYARD_SETTINGS alwaysImmersive = true).
    /// </summary>
    public static class ImmersiveEditor
    {
        private static bool? enabled;
        public static bool Enabled
        {
            get
            {
                if (enabled == null)
                {
                    bool on = false;
                    var nodes = GameDatabase.Instance?.GetConfigNodes(ShipyardConfig.NodeName);
                    if (nodes != null && nodes.Length > 0) bool.TryParse(nodes[0].GetValue("alwaysImmersive"), out on);
                    enabled = on;
                }
                return enabled.Value;
            }
            set { enabled = value; }
        }

        /// <summary>The world is rendered around the open editor.</summary>
        public static bool Active { get; internal set; }
        public static string SiteName { get; internal set; }

        internal static void Log(string s) => Debug.Log($"[{ShipyardVersion.Name}] immersive: {s}");

        /// <summary>KSP's loading screen (LoadingBufferMask, shown by stock on the scene change) is kept up over the editor
        /// scene's load until the world is in place and the visual mods are ready (<see cref="ImmersiveEditorWorld"/>), so the
        /// first frame the player sees is the finished site view. Armed on the scene request, released by
        /// <see cref="ReleaseLoadingScreen"/>; never longer than <see cref="MaxHold"/> seconds.</summary>
        public static bool HoldingLoadingScreen { get; private set; }
        internal const float MaxHold = 30f;
        private static float holdSince;
        private static bool hooked;

        internal static void Hook()
        {
            if (hooked) return;
            hooked = true;
            GameEvents.onGameSceneLoadRequested.Add(s =>
            {
                HoldingLoadingScreen = s == GameScenes.EDITOR && Enabled;
                holdSince = Time.realtimeSinceStartup;
                if (HoldingLoadingScreen) Log("loading screen held over the editor scene load");
            });
        }

        /// <summary>The hold still applies (false once released or after MaxHold).</summary>
        internal static bool HoldActive()
        {
            if (HoldingLoadingScreen && Time.realtimeSinceStartup - holdSince > MaxHold) { HoldingLoadingScreen = false; Log("loading screen hold timed out"); }
            return HoldingLoadingScreen;
        }

        /// <summary>Shows KSP's loading screen in the open editor (a launch-site switch) and holds it like the scene load.</summary>
        internal static void HoldLoadingScreenNow(string why)
        {
            var inst = HarmonyLib.AccessTools.Field(typeof(LoadingBufferMask), "Instance")?.GetValue(null) as LoadingBufferMask;
            if (inst == null) { Log("no LoadingBufferMask; switch not covered (" + why + ")"); return; }
            HoldingLoadingScreen = true;
            holdSince = Time.realtimeSinceStartup;
            HarmonyLib.AccessTools.Method(typeof(LoadingBufferMask), "Show")?.Invoke(inst, null);
            Log("loading screen shown and held (" + why + ")");
        }

        internal static void ReleaseLoadingScreen(string why)
        {
            if (!HoldingLoadingScreen) return;
            HoldingLoadingScreen = false;
            var inst = HarmonyLib.AccessTools.Field(typeof(LoadingBufferMask), "Instance")?.GetValue(null) as LoadingBufferMask;
            if (inst != null) HarmonyLib.AccessTools.Method(typeof(LoadingBufferMask), "Hide")?.Invoke(inst, null);
            Log($"loading screen released after {Time.realtimeSinceStartup - holdSince:F1} s ({why})");
        }
    }

    /// <summary>Stock hides the loading screen once the editor scene has loaded (or after its 75-frame buffer): not while held.</summary>
    [HarmonyLib.HarmonyPatch(typeof(LoadingBufferMask), "Hide")]
    internal static class LoadingBufferMaskHideHold
    {
        private static bool Prefix() => !ImmersiveEditor.HoldActive();
    }

    [KSPAddon(KSPAddon.Startup.EditorAny, false)]
    public class ImmersiveEditorWorld : MonoBehaviour
    {
        // Layers: 0 parts, 15 local scenery (terrain, KSC), 9 atmosphere, 10 scaled scenery, 18 skybox, 23 sun flare.
        private const int WorldLayers = (1 << 15) | (1 << 9) | (1 << 10) | (1 << 18) | (1 << 23);
        private const int PartLayers = 1 << 0;

        private Camera editorCam;
        private CameraClearFlags editorClear;
        private int editorMask;
        private float editorNear, editorFar;
        private bool savedFog;
        private Material savedSkybox;
        private Light savedSun;
        private Camera[] flightCams;
        private int[] flightMasks;
        private Transform spawn;
        private Camera sceneryCam;
        private float flightDepth;
        private Vector3 floor;
        private bool on;
        private float hideUntil;
        /// <summary>Renderers off in the building's additive scenes: VABscenery/SPHscenery and the upgrade-level interior
        /// (VABmodern, SPHmodern ..., loaded later by UpgradeableInteriorScene, so this repeats for a while). Every loaded scene
        /// except the editor scene itself and DontDestroyOnLoad (planet, KSC, UI). Their lights and colliders are switched off too.</summary>
        private int HideScenery()
        {
            int n = 0;
            var main = gameObject.scene;
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            {
                var sc = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                if (!sc.isLoaded || sc == main || sc.name == "DontDestroyOnLoad") continue;
                int k = 0;
                foreach (var go in sc.GetRootGameObjects())
                    foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                        if (r.enabled) { r.enabled = false; k++; }
                // The building's own lights (indoor spots, its "Shadow Light" sun stand-in) would light the world: off.
                foreach (var go in sc.GetRootGameObjects())
                    foreach (var l in go.GetComponentsInChildren<Light>(true))
                        if (l.enabled) { l.enabled = false; k++; }
                // Their colliders too (e.g. the SPH's ShadowPlane, the floor): invisible building geometry must not take editor raycasts.
                foreach (var go in sc.GetRootGameObjects())
                    foreach (var c in go.GetComponentsInChildren<Collider>(true))
                        if (c.enabled) { c.enabled = false; k++; }
                if (k > 0) ImmersiveEditor.Log($"hid {k} renderer(s)/light(s)/collider(s) in scene '{sc.name}' (roots: {string.Join(", ", System.Array.ConvertAll(sc.GetRootGameObjects(), g => g.name))})");
                n += k;
            }
            return n;
        }

        private IEnumerator Start()
        {
            if (!ImmersiveEditor.Enabled || PSystemSetup.Instance == null) { ImmersiveEditor.ReleaseLoadingScreen("not immersive"); yield break; }
            string root = EditorDriver.editorFacility == EditorFacility.SPH ? "SPHscenery" : "VABscenery";
            GameObject scenery = null;
            for (int i = 0; i < 600 && (scenery == null || EditorBounds.Instance == null || EditorLogic.fetch == null); i++)
            {
                scenery = GameObject.Find(root);
                // From the first editor frame on: no building (its scenes load additively over these frames) and no building
                // camera, so the editor never shows the VAB/SPH before the world appears.
                HideScenery();
                foreach (var c in Camera.allCameras) if (c.name == "sceneryCam" && c.enabled) { sceneryCam = c; c.enabled = false; }
                yield return null;
            }
            if (scenery == null) { ImmersiveEditor.Log("no " + root + "; world not shown"); ImmersiveEditor.ReleaseLoadingScreen("no scenery"); yield break; }
            Enable(scenery);
            if (!on) { ImmersiveEditor.ReleaseLoadingScreen("world not shown"); yield break; }
            ImmersiveEditor.Log("world shown; waiting for the visual mods under the loading screen");
            yield return WaitReadyThenRelease(0, "the world was shown");
        }

        /// <summary>The loading screen stays up until Scatterer and Parallax say they are ready and frames have settled (terrain
        /// quads built, no load hitches), so the first frame seen is the finished view.</summary>
        private IEnumerator WaitReadyThenRelease(float minSeconds, string after)
        {
            float t0 = Time.realtimeSinceStartup;
            int calm = 0, frames = 0;
            string state = "";
            while (ImmersiveEditor.HoldActive())
            {
                yield return null;
                frames++;
                bool ready = ImmersiveVisualMods.ModsReady(out state);
                // Settled: ready for 15 frames in a row with no load hitch (frame over 0.3 s) among them. The editor here runs
                // slower than the Space Center under the loading screen, so no absolute frame-rate target.
                calm = ready && Time.unscaledDeltaTime < 0.3f ? calm + 1 : 0;
                if (calm >= 15 && Time.realtimeSinceStartup - t0 >= minSeconds) break;
                if (Time.realtimeSinceStartup - t0 > 20f) { state += " (gave up waiting)"; break; }
            }
            ImmersiveEditor.ReleaseLoadingScreen($"{frames} frame(s) after {after}: {state}");
        }

        private bool switching;

        /// <summary>PLAN §15 site switching: the stock launch-site picker (EditorDriver.setLaunchSite) changed
        /// EditorLogic.launchSiteName. Under the loading screen, the floating origin moves to the new site's spawn point (the
        /// PQS, KSC/launch-site PQSCities, Scatterer and Parallax follow the FlightCamera, which Pose puts there); the editor
        /// floor and the craft stay where they are, so the craft now stands on the new site.</summary>
        private IEnumerator SwitchSite(string site)
        {
            switching = true;
            string from = ImmersiveEditor.SiteName;
            var sp = SpawnTransform(site);
            if (sp == null) { ImmersiveEditor.Log("no spawn point for '" + site + "'; world stays at '" + from + "'"); ImmersiveEditor.SiteName = site; switching = false; yield break; }
            ImmersiveEditor.HoldLoadingScreenNow("launch site " + from + " -> " + site);
            yield return null;   // the loading screen is drawn before anything moves
            yield return null;
            spawn = sp;
            FloatingOrigin.SetOffset(spawn.position);
            ImmersiveEditor.SiteName = site;
            Pose();
            ImmersiveEditor.Log($"site switched '{from}' -> '{site}': spawn {spawn.position} fwd {spawn.forward}");
            yield return WaitReadyThenRelease(2f, "the site switch");
            switching = false;
        }

        private void Enable(GameObject scenery)
        {
            string site = EditorLogic.fetch.launchSiteName;
            if (string.IsNullOrEmpty(site)) site = EditorDriver.SelectedLaunchSiteName;
            // The Space Center's own set-up: ScaledSpace, galaxy, FlightCamera stack, Sun/flare, KSC PQS active and targeted.
            // First, so the KSC PQSCity (which holds the spawn point transforms) is active.
            typeof(PSystemSetup).GetMethod("SetSpaceCentre", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(PSystemSetup.Instance, null);
            // Leaving the Space Center for the editor despawns every KSC facility model (UpgradeableObject.OnGameSceneSwitchRequested);
            // spawn the current levels again the stock way. Leaving the editor despawns them again, and the Space Center respawns.
            int spawned = 0;
            foreach (var uo in Resources.FindObjectsOfTypeAll<Upgradeables.UpgradeableObject>())
            {
                if (uo == null || !uo.gameObject.scene.IsValid()) continue;
                uo.setLevel(uo.FacilityLevel);
                spawned++;
            }
            ImmersiveEditor.Log(spawned + " KSC facilit(ies) spawned at their current level");
            spawn = SpawnTransform(site);
            if (spawn == null) { ImmersiveEditor.Log("no spawn point for '" + site + "'; world not shown"); return; }

            int hidden = HideScenery();
            // The world is lit by the Sun as at the Space Center (SetSpaceCentre switched it on; make sure nothing turned it off).
            var sun = Sun.Instance;
            if (sun != null)
            {
                sun.SunlightEnabled(true);
                ImmersiveEditor.Log($"sun light '{(sun.sunLight ? sun.sunLight.name : "null")}' enabled {(sun.sunLight ? sun.sunLight.enabled : false)} active {(sun.sunLight ? sun.sunLight.gameObject.activeInHierarchy : false)} intensity {(sun.sunLight ? sun.sunLight.intensity : 0)}");
            }

            FloatingOrigin.SetOffset(spawn.position);

            var eb = EditorBounds.Instance;
            // Stock launch: craft parts keep their editor coordinates, the editor origin goes on the spawn point (PutShipToGround).
            floor = new Vector3(0, eb.constructionBounds.min.y, 0);

            editorCam = EditorCamera.Instance != null ? EditorCamera.Instance.cam : Camera.main;
            editorClear = editorCam.clearFlags;
            editorMask = editorCam.cullingMask;
            editorNear = editorCam.nearClipPlane;
            editorFar = editorCam.farClipPlane;
            // Shared depth: the flight camera has the editor camera's pose (in site coordinates) and field of view; with the same
            // near/far its depth buffer means the same thing to the editor camera, which then keeps it (no clear) so terrain and
            // buildings occlude parts and parts occlude them.
            editorCam.clearFlags = CameraClearFlags.Nothing;
            editorCam.cullingMask &= ~WorldLayers;

            // The editor's sceneryCam draws the building's layer 15 with its skybox: off. Order: galaxy, scaled, flight cams, then
            // the editor camera (clears depth only) draws the craft on top.
            foreach (var c in Camera.allCameras) if (c.name == "sceneryCam") { sceneryCam = c; c.enabled = false; }
            flightCams = FlightCamera.fetch.cameras;
            flightMasks = new int[flightCams.Length];
            for (int i = 0; i < flightCams.Length; i++) { flightMasks[i] = flightCams[i].cullingMask; flightCams[i].cullingMask &= ~PartLayers; }
            flightDepth = flightCams.Length > 0 ? flightCams[0].depth : 0;
            for (int i = 0; i < flightCams.Length; i++) flightCams[i].depth = editorCam.depth - 1.5f + i * 0.1f;

            // Lighting as at the Space Center: the Sun's light, no editor fog or editor skybox (logged in the Space Center scene:
            // fog off, skybox none, RenderSettings.sun = SunLight). The editor keeps switching the Sun light off, so this is
            // enforced before every camera renders (OnCameraPreCull).
            savedFog = RenderSettings.fog; savedSkybox = RenderSettings.skybox; savedSun = RenderSettings.sun;
            Camera.onPreCull += OnCameraPreCull;

            // Parallax, Scatterer, EVE ... start as at the Space Center (they idle or destroy themselves in the editor scene).
            ImmersiveVisualMods.Start(gameObject.scene);

            on = true;
            hideUntil = Time.realtimeSinceStartup + 20;
            ImmersiveEditor.Active = true;
            ImmersiveEditor.SiteName = site;
            Pose();
            ImmersiveEditor.Log($"world shown at '{site}': spawn {spawn.position} fwd {spawn.forward} up {spawn.up} local up {SiteFrame() * Vector3.up}, editor floor {floor}, {hidden} scenery renderer(s) hidden, "
                + $"editor cam '{editorCam.name}' depth {editorCam.depth}, flight cams {flightCams.Length}");
        }

        public static Transform SpawnTransform(string site)
        {
            var fac = PSystemSetup.Instance.GetSpaceCenterFacility(site);
            var sp = fac?.GetSpawnPoint(site);
            ImmersiveEditor.Log($"site '{site}': facility {(fac != null ? fac.name + " transform " + (fac.facilityTransform ? fac.facilityTransform.name : "null") : "null")}, spawn point {(sp != null ? sp.name + " url " + sp.spawnTransformURL : "null")}");
            if (sp != null) return sp.GetSpawnPointTransform();
            var ls = PSystemSetup.Instance.GetLaunchSite(site);
            var lsp = ls?.GetSpawnPoint(site);
            if (lsp == null) return null;
            // As FlightDriver.Start does before a launch: the site's city is oriented on the body, and a Making History mobile pad
            // (PQSCity2 with PositionMobileLaunchPad) is first set down on the terrain. Without this the spawn transform is where
            // the prefab left it, beside the pad.
            if (ls.isPQSCity) { ls.pqsCity.celestialBody.CBUpdate(); ls.pqsCity.Orientate(); }
            if (ls.isPQSCity2)
            {
                ls.pqsCity2.celestialBody.CBUpdate();
                if (!ls.pqsCity2.PositioningCompleted && ls.positionMobileLaunchPad != null) ls.positionMobileLaunchPad.OnScenerySettingChanged();
                typeof(PQSCity2).GetMethod("Reset", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, System.Type.EmptyTypes, null)?.Invoke(ls.pqsCity2, null);
                ls.pqsCity2.Orientate();
            }
            var t = lsp.GetSpawnPointTransform();
            ImmersiveEditor.Log($"site '{site}': LaunchSite city {(ls.isPQSCity ? "PQSCity" : ls.isPQSCity2 ? "PQSCity2 positioned " + ls.pqsCity2.PositioningCompleted : "none")}, spawn {(t ? t.name : "null")}");
            return t;
        }

        private void LateUpdate()
        {
            if (!on) return;
            if (Time.realtimeSinceStartup < hideUntil) { int n = HideScenery(); if (n > 0) ImmersiveEditor.Log(n + " more scenery renderer(s) hidden"); }
            Pose();
            var el = EditorLogic.fetch;
            if (!switching && el != null && !string.IsNullOrEmpty(el.launchSiteName) && el.launchSiteName != ImmersiveEditor.SiteName)
                StartCoroutine(SwitchSite(el.launchSiteName));
        }
        private void OnCameraPreCull(Camera c)
        {
            if (!on) return;
            RenderSettings.fog = false;
            RenderSettings.skybox = null;
            var sl = Sun.Instance != null ? Sun.Instance.sunLight : null;
            if (sl != null) { if (!sl.enabled) sl.enabled = true; RenderSettings.sun = sl; }
            if (c == editorCam && flightCams.Length > 0) { c.nearClipPlane = flightCams[0].nearClipPlane; c.farClipPlane = flightCams[0].farClipPlane; }
        }

        /// <summary>FlightCamera = spawn frame * (editor camera relative to the editor floor). Same projection as the editor camera.</summary>
        private void Pose()
        {
            if (spawn == null || editorCam == null) return;
            var t = FlightCamera.fetch.transform;
            var rel = editorCam.transform.position - floor;
            var frame = SiteFrame();
            t.position = spawn.position + frame * rel;
            t.rotation = frame * editorCam.transform.rotation;
            // The editor camera's projection is off-centre (the view centre sits right of the screen centre, clear of the parts
            // panel): the flight cameras take the same lens shift, or the world is drawn shifted sideways under the craft.
            var ep = editorCam.projectionMatrix;
            foreach (var c in flightCams)
            {
                c.fieldOfView = editorCam.fieldOfView;
                c.ResetProjectionMatrix();
                var pm = c.projectionMatrix; pm.m02 = ep.m02; pm.m12 = ep.m12; c.projectionMatrix = pm;
            }
            if (flightCams.Length > 0) { editorCam.nearClipPlane = flightCams[0].nearClipPlane; editorCam.farClipPlane = flightCams[0].farClipPlane; }
            if (!loggedShift) { loggedShift = true; ImmersiveEditor.Log($"editor camera lens shift m02 {ep.m02:F4} m12 {ep.m12:F4}; flight cameras follow"); }
        }
        private bool loggedShift;

        /// <summary>Editor axes to world exactly as a stock launch: ShipConstruction.PutShipToGround rotates the craft (built in
        /// editor axes, editor origin on the spawn point) by the spawn transform's rotation.</summary>
        private Quaternion SiteFrame() => spawn.rotation;

        private void OnDestroy()
        {
            if (sceneryCam != null) sceneryCam.enabled = true;
            if (!on) return;
            on = false;
            Camera.onPreCull -= OnCameraPreCull;
            ImmersiveVisualMods.Stop();
            RenderSettings.fog = savedFog; RenderSettings.skybox = savedSkybox; RenderSettings.sun = savedSun;
            ImmersiveEditor.Active = false;
            if (flightCams != null) for (int i = 0; i < flightCams.Length; i++) if (flightCams[i] != null) flightCams[i].cullingMask = flightMasks[i];
            if (flightCams != null) for (int i = 0; i < flightCams.Length; i++) if (flightCams[i] != null) { flightCams[i].depth = flightDepth + i; flightCams[i].ResetProjectionMatrix(); }
            if (sceneryCam != null) sceneryCam.enabled = true;
            if (editorCam != null) { editorCam.clearFlags = editorClear; editorCam.cullingMask = editorMask; editorCam.nearClipPlane = editorNear; editorCam.farClipPlane = editorFar; }
            FlightCamera.fetch?.SetDefaultFoV();
            // PSystemSetup.OnSceneChange -> SetDisabled switches the planet system off again for the next scene.
        }
    }
}
