using System.Collections;
using System.Reflection;
using KSPShipyard.Geometry;
using HarmonyLib;
using UnityEngine;
using Expansions.Missions.Scenery.Scripts;

namespace KSPShipyard
{
    /// <summary>The building's own construction floor (EditorBounds.constructionBounds.min.y as the scene sets it). Other mods
    /// overwrite constructionBounds while the editor runs: WasdEditorCameraContinued puts its own movement box there when its
    /// camera is switched off (VAB floor 0.8 m instead of 0) and a zero box while it carries a part. The editor floor that the
    /// world and site launches line up with is the stock one, kept here when EditorBounds wakes.</summary>
    [HarmonyPatch(typeof(EditorBounds), "Awake")]
    internal static class EditorStockFloor
    {
        private static EditorBounds of;
        private static float y;
        private static Bounds camOffset;
        private static float camMax, camMin;
        private static void Postfix(EditorBounds __instance) { if (EditorBounds.Instance == __instance) Take(__instance); }
        private static void Take(EditorBounds eb) { of = eb; y = eb.constructionBounds.min.y; camOffset = eb.cameraOffsetBounds; camMax = eb.cameraMaxDistance; camMin = eb.cameraMinDistance; }
        /// <summary>Re-applies a craft site's camera limits if another mod (e.g. WasdEditorCameraContinued) overwrote them.
        /// At stock sites (not overridden), leaves EditorBounds alone so camera-bounds mods such as Hangar Extender work.</summary>
        internal static bool RestoreCameraLimits()
        {
            if (!overridden) return false;
            var eb = EditorBounds.Instance;
            if (eb == null) return false;
            if (eb != of) Take(eb);
            if (eb.cameraOffsetBounds == camOffset && eb.cameraMaxDistance == camMax && eb.cameraMinDistance == camMin) return false;
            eb.cameraOffsetBounds = camOffset; eb.cameraMaxDistance = camMax; eb.cameraMinDistance = camMin;
            return true;
        }
        private static Bounds stockOffset, stockConstruction; private static float stockMax, stockMin; private static bool overridden;
        /// <summary>A craft site's own build area as the editor's limits (CraftSiteArea): part placement (constructionBounds) and
        /// camera travel; kept against other mods like the stock ones. The floor (Y) stays the building's.</summary>
        internal static void SetSiteLimits(Bounds construction, Bounds camOffsetBounds, float maxDistance)
        {
            var eb = EditorBounds.Instance;
            if (eb == null) return;
            if (eb != of) Take(eb);
            if (!overridden) { stockOffset = camOffset; stockMax = camMax; stockMin = camMin; stockConstruction = eb.constructionBounds; overridden = true; }
            eb.constructionBounds = construction;
            eb.cameraOffsetBounds = camOffset = camOffsetBounds;
            eb.cameraMaxDistance = camMax = maxDistance;
        }
        /// <summary>The building's own limits back (leaving a craft site).</summary>
        internal static void ClearSiteLimits()
        {
            var eb = EditorBounds.Instance;
            if (!overridden || eb == null || eb != of) { overridden = false; return; }
            overridden = false;
            eb.constructionBounds = stockConstruction;
            eb.cameraOffsetBounds = camOffset = stockOffset; eb.cameraMaxDistance = camMax = stockMax; eb.cameraMinDistance = camMin = stockMin;
        }
        /// <summary>The current building's stock floor height in editor space.</summary>
        internal static float Y
        {
            get
            {
                var eb = EditorBounds.Instance;
                if (eb == null) return 0f;
                if (eb != of) Take(eb);
                return y;
            }
        }
    }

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
    /// Always on: this is the mod's core editor behaviour. <see cref="Enabled"/> is settable only by the dev driver.
    /// </summary>
    public static class ImmersiveEditor
    {
        private static bool enabled = true;
        public static bool Enabled
        {
            get { return enabled; }
            set { enabled = value; }
        }

        /// <summary>Whether the VAB/SPH should render the immersive world scene (vs. the stock building scene) for
        /// <paramref name="site"/>, according to <see cref="ShipyardSettings.ImmersiveEditorMode"/>.</summary>
        public static bool ShouldShowWorld(string site)
        {
            if (!Enabled) return false;
            switch (ShipyardConfig.Settings.ImmersiveEditorMode)
            {
                case ImmersiveEditorMode.AlwaysOff: return false;
                case ImmersiveEditorMode.OrbitalOnly: return CraftSites.IsSite(site) && !CraftSites.Landed(site);
                default: return true;
            }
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
                HoldingLoadingScreen = s == GameScenes.EDITOR && ShouldShowWorld(EditorDriver.SelectedLaunchSiteName);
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

    /// <summary>The stock switch-editor button (VAB <-> SPH) swaps the building scenes inside the open editor scene
    /// (EditorDriver.initEditor) instead of reloading it: cover the swap with the loading screen like a site switch.</summary>
    [HarmonyLib.HarmonyPatch(typeof(EditorDriver), "SwitchEditor")]
    internal static class EditorDriverSwitchEditorHold
    {
        private static void Prefix(EditorFacility facility)
        {
            if (ImmersiveEditor.Active && EditorDriver.fetch != null && facility != EditorDriver.editorFacility)
                ImmersiveEditor.HoldLoadingScreenNow("switch editor " + EditorDriver.editorFacility + " -> " + facility);
        }
    }

    /// <summary>PSystemSetup switches the planet system off (SetEditor) on every scene load that maps to EDITOR, which includes
    /// the building scenes a VAB <-> SPH switch loads additively: while the world is shown it is switched on again.</summary>
    [HarmonyLib.HarmonyPatch(typeof(PSystemSetup), "OnLevelLoaded")]
    internal static class PSystemSetupLevelLoadedKeepWorld
    {
        private static void Postfix(GameScenes level)
        {
            ImmersiveEditor.Log($"PSystemSetup.OnLevelLoaded({level}) active {ImmersiveEditor.Active} world {(ImmersiveEditorWorld.Instance != null)}");
            // The building scenes load additively and map to their own build indices (logged 10, 11, 14, 17), which PSystemSetup
            // treats as "no planet" scenes; the game scene is still EDITOR.
            if (ImmersiveEditor.Active && HighLogic.LoadedScene == GameScenes.EDITOR) ImmersiveEditorWorld.Instance?.WorldOn("PSystemSetup.OnLevelLoaded(" + level + ") for an additive building scene");
        }
    }

    [KSPAddon(KSPAddon.Startup.EditorAny, false)]
    public class ImmersiveEditorWorld : MonoBehaviour
    {
        internal static ImmersiveEditorWorld Instance;
        private void Awake() { ImmersiveEditor.Log($"world addon {GetInstanceID()} awake (previous {(Instance != null ? Instance.GetInstanceID().ToString() : "none")})"); Instance = this; }

        /// <summary>The Space Center's set-up of the planet system (ScaledSpace, galaxy, FlightCamera stack, Sun, KSC PQS) and
        /// the KSC facility models, as on open; then the floating origin back on the current site.</summary>
        internal void WorldOn(string why)
        {
            typeof(PSystemSetup).GetMethod("SetSpaceCentre", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(PSystemSetup.Instance, null); HoldTime();
            foreach (var uo in Resources.FindObjectsOfTypeAll<Upgradeables.UpgradeableObject>())
                if (uo != null && uo.gameObject.scene.IsValid()) uo.setLevel(uo.FacilityLevel);
            Sun.Instance?.SunlightEnabled(true);
            HideFlightMarkerCams();
            if (spawn != null)
            {
                ShiftOrigin(spawn.position);
                UpdateKerbalKonstructs(FlightGlobals.currentMainBody, spawn.position);
            }
            Pose();
            ImmersiveEditor.Log("world switched on again (" + why + ")");
        }
        // Layers: 0 parts, 15 local scenery (terrain, KSC), 9 atmosphere, 10 scaled scenery, 18 skybox, 23 sun flare.
        private const int WorldLayers = (1 << 15) | (1 << 9) | (1 << 10) | (1 << 18) | (1 << 23);
        // Layer 0: placed parts; layer 1 (TransparentFX): the held part (EditorLogic sets selectedPart to layer 1 while it is
        // dragged). The flight cameras must draw neither, or the part shows a second time in world coordinates.
        private const int PartLayers = (1 << 0) | (1 << 1);

        private Camera editorCam;
        private CameraClearFlags editorClear;
        private int editorMask;
        private float editorNear, editorFar;
        private bool savedFog;
        private Material savedSkybox;
        private Light savedSun;
        private UnityEngine.Rendering.AmbientMode savedAmbientMode;
        private Color savedAmbientLight, savedAmbientSky;
        private static readonly int legacyAmbientColor = Shader.PropertyToID("legacyAmbientColor");
        private bool uiAmbientSaved;
        private UnityEngine.Rendering.AmbientMode worldAmbientMode;
        private Color worldAmbientLight, worldAmbientSky;
        private Camera[] flightCams;
        private int[] flightMasks;
        private Transform spawn;
        private Camera sceneryCam;
        private readonly System.Collections.Generic.List<Camera> hiddenMarkerCams = new System.Collections.Generic.List<Camera>();
        private float flightDepth;
        /// <summary>FlightCamera carries flight's own gizmo camera ('markerCam', for EVA construction), which SetSpaceCentre
        /// turns on with the rest of FlightCamera. Leaving it enabled draws the editor's offset/rotate gizmo layer a second
        /// time in world coordinates (doubled gizmos). Disable every markerCam outside the editor scene and restore on exit.</summary>
        private void HideFlightMarkerCams()
        {
            foreach (var c in Resources.FindObjectsOfTypeAll<Camera>())
                if (c != null && c.enabled && c.name == "markerCam" && c.gameObject.scene != gameObject.scene)
                {
                    c.enabled = false;
                    if (!hiddenMarkerCams.Contains(c)) hiddenMarkerCams.Add(c);
                }
        }
        private Vector3 floor;
        private bool on;
        private bool watchingSites;
        private float hideUntil;
        private readonly System.Collections.Generic.List<Renderer> hiddenRenderers = new System.Collections.Generic.List<Renderer>();
        private readonly System.Collections.Generic.List<Light> hiddenLights = new System.Collections.Generic.List<Light>();
        private readonly System.Collections.Generic.List<Collider> hiddenColliders = new System.Collections.Generic.List<Collider>();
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
                        if (r.enabled) { r.enabled = false; hiddenRenderers.Add(r); k++; }
                // The building's own lights (indoor spots, its "Shadow Light" sun stand-in) would light the world: off.
                foreach (var go in sc.GetRootGameObjects())
                    foreach (var l in go.GetComponentsInChildren<Light>(true))
                        if (l.enabled) { l.enabled = false; hiddenLights.Add(l); k++; }
                // Their colliders too (e.g. the SPH's ShadowPlane, the floor): invisible building geometry must not take editor raycasts.
                foreach (var go in sc.GetRootGameObjects())
                    foreach (var c in go.GetComponentsInChildren<Collider>(true))
                        if (c.enabled) { c.enabled = false; hiddenColliders.Add(c); k++; }
                if (k > 0) ImmersiveEditor.Log($"hid {k} renderer(s)/light(s)/collider(s) in scene '{sc.name}' (roots: {string.Join(", ", System.Array.ConvertAll(sc.GetRootGameObjects(), g => g.name))})");
                n += k;
            }
            return n;
        }

        private void RestoreScenery()
        {
            foreach (var r in hiddenRenderers) if (r != null) r.enabled = true;
            foreach (var l in hiddenLights) if (l != null) l.enabled = true;
            foreach (var c in hiddenColliders) if (c != null) c.enabled = true;
            hiddenRenderers.Clear();
            hiddenLights.Clear();
            hiddenColliders.Clear();
        }

        private IEnumerator Start()
        {
            if (!ImmersiveEditor.Enabled || PSystemSetup.Instance == null) { ImmersiveEditor.ReleaseLoadingScreen("not immersive"); yield break; }
            var mode = ShipyardConfig.Settings.ImmersiveEditorMode;
            if (mode == ImmersiveEditorMode.AlwaysOff)
            {
                ImmersiveEditor.Active = false;
                ImmersiveEditor.Log("immersiveEditorMode=AlwaysOff; keeping stock editor scene");
                ImmersiveEditor.ReleaseLoadingScreen("immersiveEditorMode AlwaysOff");
                yield break;
            }
            string root = EditorDriver.editorFacility == EditorFacility.SPH ? "SPHscenery" : "VABscenery";
            GameObject scenery = null;
            bool initialWant = ImmersiveEditor.ShouldShowWorld(EditorDriver.SelectedLaunchSiteName);
            for (int i = 0; i < 600 && (scenery == null || EditorBounds.Instance == null || EditorLogic.fetch == null); i++)
            {
                scenery = GameObject.Find(root);
                if (initialWant)
                {
                    // From the first editor frame on: no building (its scenes load additively over these frames) and no building
                    // camera, so the editor never shows the VAB/SPH before the world appears.
                    HideScenery();
                    foreach (var c in Camera.allCameras) if (c.name == "sceneryCam" && c.enabled) { sceneryCam = c; c.enabled = false; }
                }
                yield return null;
            }
            if (scenery == null) { ImmersiveEditor.Log("no " + root + "; world not shown"); ImmersiveEditor.ReleaseLoadingScreen("no scenery"); yield break; }
            string site = EditorLogic.fetch.launchSiteName;
            if (string.IsNullOrEmpty(site)) site = EditorDriver.SelectedLaunchSiteName;
            watchingSites = true;
            if (!ImmersiveEditor.ShouldShowWorld(site))
            {
                RestoreScenery();
                if (sceneryCam != null) sceneryCam.enabled = true;
                ImmersiveEditor.Active = false;
                ImmersiveEditor.SiteName = site;
                ImmersiveEditor.Log($"immersiveEditorMode={mode} at '{site}'; keeping stock editor scene");
                ImmersiveEditor.ReleaseLoadingScreen("stock editor scene");
                yield break;
            }
            Enable(scenery);
            if (!on) { ImmersiveEditor.ReleaseLoadingScreen("world not shown"); yield break; }
            yield return SetDownMobilePad(ImmersiveEditor.SiteName);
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
            RefreshReflectionProbes(after);
            ImmersiveEditor.ReleaseLoadingScreen($"{frames} frame(s) after {after}: {state}");
        }

        /// <summary>The editor scene's reflection probes (Textures Unlimited's TUEditorReflectionProbe and Deferred's
        /// "Deferred VAB/SPH Reflection Probe") render the building's bright VAB skybox once at editor load, before the
        /// site's world is in place — blowing out reflective terrain such as Minmus's Parallax flats to white. Once the
        /// world is ready, configure the editor and KSC probes like stock flight's probe (water, local and scaled scenery
        /// out to 110 km, black clear, non-HDR), place the scripted probes in world space above the site's spawn point
        /// (not editor coordinates), and render them again. Found by name: no reference to TU or Deferred.</summary>
        private void RefreshReflectionProbes(string why)
        {
            int mask = (1 << LayerMask.NameToLayer("Water")) | (1 << LayerMask.NameToLayer("Local Scenery")) | (1 << LayerMask.NameToLayer("Scaled Scenery"));
            Vector3 worldPos = spawn != null ? spawn.position + SiteFrame() * new Vector3(0f, 3f, 0f) : Vector3.zero;
            int n = 0;
            foreach (var p in Resources.FindObjectsOfTypeAll<ReflectionProbe>())
            {
                if (p == null || !p.gameObject.scene.IsValid() || !p.isActiveAndEnabled) continue;
                if (p.name != "TUEditorReflectionProbe" && !p.name.StartsWith("Deferred ")) continue;
                if (!probeSaved.ContainsKey(p))
                    probeSaved[p] = new ProbeState { mask = p.cullingMask, far = p.farClipPlane, clear = p.clearFlags, bg = p.backgroundColor, hdr = p.hdr, pos = p.transform.position };
                p.cullingMask = mask;
                p.farClipPlane = 110000f;
                p.clearFlags = UnityEngine.Rendering.ReflectionProbeClearFlags.SolidColor;
                p.backgroundColor = Color.black;
                p.hdr = false;
                if (p.refreshMode == UnityEngine.Rendering.ReflectionProbeRefreshMode.ViaScripting)
                {
                    if (spawn != null) p.transform.position = worldPos;
                    p.RenderProbe();
                }
                n++;
            }
            DynamicGI.UpdateEnvironment();
            ImmersiveEditor.Log($"{n} reflection probe(s) set to the world at {worldPos} and rendered after {why}");
        }
        private struct ProbeState { public int mask; public float far; public UnityEngine.Rendering.ReflectionProbeClearFlags clear; public Color bg; public bool hdr; public Vector3 pos; }
        private readonly System.Collections.Generic.Dictionary<ReflectionProbe, ProbeState> probeSaved = new System.Collections.Generic.Dictionary<ReflectionProbe, ProbeState>();
        private void RestoreReflectionProbes()
        {
            foreach (var kv in probeSaved)
            {
                var p = kv.Key; var s = kv.Value;
                if (p == null) continue;
                p.cullingMask = s.mask; p.farClipPlane = s.far; p.clearFlags = s.clear; p.backgroundColor = s.bg; p.hdr = s.hdr;
                if (p.refreshMode == UnityEngine.Rendering.ReflectionProbeRefreshMode.ViaScripting) { p.transform.position = s.pos; p.RenderProbe(); }
            }
            probeSaved.Clear();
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
            bool wantWorld = ImmersiveEditor.ShouldShowWorld(site);
            if (!wantWorld)
            {
                if (on)
                {
                    DisableWorld(true);
                    ImmersiveEditor.Log($"site switched '{from}' -> '{site}': restored stock editor scene ({ShipyardConfig.Settings.ImmersiveEditorMode})");
                }
                ImmersiveEditor.SiteName = site;
                switching = false;
                yield break;
            }
            if (!on)
            {
                string root = EditorDriver.editorFacility == EditorFacility.SPH ? "SPHscenery" : "VABscenery";
                var scenery = GameObject.Find(root);
                if (scenery == null) { ImmersiveEditor.SiteName = site; switching = false; yield break; }
                ImmersiveEditor.HoldLoadingScreenNow("launch site " + from + " -> " + site);
                yield return null;
                yield return null;
                Enable(scenery);
                if (on)
                {
                    yield return SetDownMobilePad(ImmersiveEditor.SiteName);
                    yield return WaitReadyThenRelease(2f, "the site switch");
                }
                else ImmersiveEditor.ReleaseLoadingScreen("world not shown");
                switching = false;
                yield break;
            }
            var sp = SpawnTransform(site);
            if (sp == null) { ImmersiveEditor.Log("no spawn point for '" + site + "'; world stays at '" + from + "'"); ImmersiveEditor.SiteName = site; switching = false; yield break; }
            ImmersiveEditor.HoldLoadingScreenNow("launch site " + from + " -> " + site);
            yield return null;   // the loading screen is drawn before anything moves
            yield return null;
            spawn = sp;
            UseBody(site);
            ShiftOrigin(spawn.position);
            UpdateKerbalKonstructs(FlightGlobals.currentMainBody, spawn.position);
            ImmersiveEditor.SiteName = site;
            Pose();
            yield return SetDownMobilePad(site);
            ImmersiveEditor.Log($"site switched '{from}' -> '{site}': spawn {spawn.position} fwd {spawn.forward}");
            yield return WaitReadyThenRelease(2f, "the site switch");
            switching = false;
        }

        /// <summary>After a stock VAB <-> SPH switch (onEditorRestart, fired from EditorLogic.StartEditor(isRestart) once the
        /// new building scene is loaded and EditorBounds re-centred): the new building, its lights, colliders and sceneryCam
        /// are hidden like on the first open, the editor floor is taken from the new bounds, and the world moves to the new
        /// editor's default site (EditorLogic.launchSiteName, set by initEditor) under the held loading screen.</summary>
        private void OnEditorRestart()
        {
            ImmersiveEditor.Log($"onEditorRestart: world addon {GetInstanceID()} on {on}");
            if (!on) return;
            // Stock also fires onEditorRestart (EditorLogic.StartEditor(isRestart)) for loading a craft and for New: the building
            // and the site stay, so nothing to redo and no loading screen (stock shows none). Only a VAB <-> SPH switch changed it.
            if (EditorDriver.editorFacility == facility) { ImmersiveEditor.Log("editor restart in the same building (craft load / new): world unchanged"); return; }
            facility = EditorDriver.editorFacility;
            StartCoroutine(Restart());
        }
        private EditorFacility facility;

        private IEnumerator Restart()
        {
            switching = true;
            if (!ImmersiveEditor.HoldingLoadingScreen) ImmersiveEditor.HoldLoadingScreenNow("editor restart");
            hideUntil = Time.realtimeSinceStartup + 20;
            HideScenery();
            foreach (var c in Camera.allCameras) if (c.name == "sceneryCam" && c.enabled) { sceneryCam = c; c.enabled = false; }
            var eb = EditorBounds.Instance;
            if (eb != null) floor = new Vector3(0, EditorStockFloor.Y, 0);
            editorCam.clearFlags = CameraClearFlags.Nothing;
            editorCam.cullingMask &= ~WorldLayers;
            // The visual mods keep running in the editor scene across the switch (AddonLoader's second start for the building
            // scenes is skipped, AddonLoaderSkipVisualModsWhilePresenting): restarting them set the sky, ocean and clouds up twice.
            yield return null;
            string site = EditorLogic.fetch.launchSiteName;
            if (string.IsNullOrEmpty(site)) site = EditorDriver.SelectedLaunchSiteName;
            var sp = SpawnTransform(site);
            if (sp != null) { spawn = sp; UseBody(site); ShiftOrigin(spawn.position); UpdateKerbalKonstructs(FlightGlobals.currentMainBody, spawn.position); ImmersiveEditor.SiteName = site; }
            else ImmersiveEditor.Log("no spawn point for '" + site + "' after the editor switch; world stays at '" + ImmersiveEditor.SiteName + "'");
            Pose();
            ImmersiveEditor.Log($"editor switched to {EditorDriver.editorFacility}: site '{ImmersiveEditor.SiteName}', editor floor {floor}");
            yield return WaitReadyThenRelease(2f, "the editor switch");
            switching = false;
        }

        private void Enable(GameObject scenery)
        {
            string site = EditorLogic.fetch.launchSiteName;
            if (string.IsNullOrEmpty(site)) site = EditorDriver.SelectedLaunchSiteName;
            // Capture the stock editor's lighting BEFORE SetSpaceCentre overwrites it, so UI cameras (part-list icons)
            // keep stock VAB/SPH icon brightness even on airless bodies or at night.
            savedFog = RenderSettings.fog; savedSkybox = RenderSettings.skybox; savedSun = RenderSettings.sun;
            savedAmbientMode = RenderSettings.ambientMode;
            savedAmbientLight = RenderSettings.ambientLight;
            savedAmbientSky = RenderSettings.ambientSkyColor;
            if (savedAmbientLight.maxColorComponent < 0.25f && RenderSettings.ambientEquatorColor.maxColorComponent > savedAmbientLight.maxColorComponent)
                savedAmbientLight = savedAmbientSky = RenderSettings.ambientEquatorColor;
            ImmersiveEditor.Log($"saved editor lighting: ambient {savedAmbientMode} light {savedAmbientLight} sky {savedAmbientSky} eq {RenderSettings.ambientEquatorColor} skybox {(savedSkybox ? savedSkybox.name : "null")}");
            // The Space Center's own set-up: ScaledSpace, galaxy, FlightCamera stack, Sun/flare, KSC PQS active and targeted.
            // First, so the KSC PQSCity (which holds the spawn point transforms) is active.
            typeof(PSystemSetup).GetMethod("SetSpaceCentre", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(PSystemSetup.Instance, null); HoldTime();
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

            UseBody(site);
            int hidden = HideScenery();
            // The world is lit by the Sun as at the Space Center (SetSpaceCentre switched it on; make sure nothing turned it off).
            var sun = Sun.Instance;
            if (sun != null)
            {
                sun.SunlightEnabled(true);
                ImmersiveEditor.Log($"sun light '{(sun.sunLight ? sun.sunLight.name : "null")}' enabled {(sun.sunLight ? sun.sunLight.enabled : false)} active {(sun.sunLight ? sun.sunLight.gameObject.activeInHierarchy : false)} intensity {(sun.sunLight ? sun.sunLight.intensity : 0)}");
            }

            ShiftOrigin(spawn.position);
            UpdateKerbalKonstructs(FlightGlobals.currentMainBody, spawn.position);

            var eb = EditorBounds.Instance;
            // Stock launch: craft parts keep their editor coordinates, the editor origin goes on the spawn point (PutShipToGround).
            floor = new Vector3(0, EditorStockFloor.Y, 0);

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
            HideFlightMarkerCams();
            flightCams = FlightCamera.fetch.cameras;
            flightMasks = new int[flightCams.Length];
            for (int i = 0; i < flightCams.Length; i++) { flightMasks[i] = flightCams[i].cullingMask; flightCams[i].cullingMask &= ~PartLayers; }
            flightDepth = flightCams.Length > 0 ? flightCams[0].depth : 0;
            for (int i = 0; i < flightCams.Length; i++) flightCams[i].depth = editorCam.depth - 1.5f + i * 0.1f;

            // Lighting as at the Space Center: the Sun's light, no editor fog or editor skybox (logged in the Space Center scene:
            // fog off, skybox none, RenderSettings.sun = SunLight). The editor keeps switching the Sun light off, so this is
            // enforced before every camera renders (OnCameraPreCull).
            Camera.onPreCull += OnCameraPreCull;
            Camera.onPostRender += OnCameraPostRender;

            // Parallax, Scatterer, EVE ... start as at the Space Center (they idle or destroy themselves in the editor scene).
            ImmersiveVisualMods.Start(gameObject.scene);
            AddSunlightHook();

            facility = EditorDriver.editorFacility;
            GameEvents.onEditorRestart.Add(OnEditorRestart);
            on = true;
            hideUntil = Time.realtimeSinceStartup + 20;
            ImmersiveEditor.Active = true;
            ImmersiveEditor.SiteName = site;
            Pose();
            ImmersiveEditor.Log($"world shown at '{site}': spawn {spawn.position} fwd {spawn.forward} up {spawn.up} local up {SiteFrame() * Vector3.up}, editor floor {floor}, {hidden} scenery renderer(s) hidden, "
                + $"editor cam '{editorCam.name}' depth {editorCam.depth}, flight cams {flightCams.Length}");
        }

        /// <summary>A Making History mobile pad sets itself down (PositionMobileLaunchPad.MoveModel/ExtendLegs) by raycasting the
        /// terrain colliders (layer 15) under its legs. Right after the site switch those quads are not built yet: legs "didn't
        /// hit the ground" and on a slope (Crater_Launch_Site) the pad ends up beside/below its deck height. Under the loading
        /// screen, wait for terrain under every leg, then let the pad set itself down again (its own ResetPositioning, the
        /// context-menu reset; MoveModel corrects from wherever the city is). The spawn point is the pad's child, so the editor
        /// floor follows; a flight launch uses the same settled pad (CheckForVessels/spawn point).</summary>
        private IEnumerator SetDownMobilePad(string site)
        {
            var ls = PSystemSetup.Instance.GetLaunchSite(site);
            var pad = ls != null && ls.isPQSCity2 ? ls.positionMobileLaunchPad : null;
            if (pad == null || pad.BottomPoints == null) yield break;
            float t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < 15f && !TerrainUnderLegs(pad)) yield return null;
            for (int i = 0; i < 10; i++) yield return null;
            bool ok = TerrainUnderLegs(pad);
            if (!ok)
            {
                // Without terrain under the legs MoveModel has nothing to measure against and throws the city far off; keep KSP's placement.
                ImmersiveEditor.Log($"mobile pad '{site}' not set down: no terrain under its legs after {Time.realtimeSinceStartup - t0:F1} s (complete {pad.PositioningComplete})");
                yield break;
            }
            var before = spawn.position;
            pad.ResetPositioning();
            ShiftOrigin(spawn.position);
            Pose();
            ImmersiveEditor.Log($"mobile pad '{site}' set down after {Time.realtimeSinceStartup - t0:F1} s (terrain under legs {ok}, complete {pad.PositioningComplete}): spawn moved {(spawn.position - before).magnitude:F2} m");
        }
        private static bool TerrainUnderLegs(PositionMobileLaunchPad pad)
        {
            foreach (var b in pad.BottomPoints)
            {
                if (b == null) continue;
                bool hit = false;
                foreach (var h in Physics.RaycastAll(b.position + b.up * 3000f, -b.up, 6000f, 1 << 15, QueryTriggerInteraction.Ignore))
                    if (h.collider != null && h.collider.GetComponent<PQ>() != null) { hit = true; break; }
                if (!hit) return false;
            }
            return true;
        }

        private static readonly FieldInfo city2Raycast = typeof(PQSCity2).GetField("raycastCompleted", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo city2Visible = typeof(PQSCity2).GetField("positionedWhenVisible", BindingFlags.Instance | BindingFlags.NonPublic);
        public static Transform SpawnTransform(string site)
        {
            if (CraftSites.IsSite(site)) return CraftSites.SpawnTransform(site);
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
                // KSP's own re-position (PQSCity2.OnUpdateFinished): city Reset, pad legs reset, Orientate (snap to the surface,
                // then the pad's CompleteOrientation). A city Reset + Orientate alone after an earlier set-down put the city back
                // at its raw surface altitude while the pad kept its 'positioned' flag, so its set-down was lost.
                typeof(PQSCity2).GetMethod("Reset", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, System.Type.EmptyTypes, null)?.Invoke(ls.pqsCity2, null);
                if (ls.positionMobileLaunchPad != null) ls.positionMobileLaunchPad.OnScenerySettingChanged();
                // No surface raycast now: the terrain at the site is not built yet (entering the editor at a mobile pad site),
                // and KSP's ray then hits a far collider and throws the city ~600 km up (camera in space, stars only). The city
                // snaps to the analytic surface; marked positioned-when-visible so PQSCity2.OnUpdateFinished does not redo it
                // with the raycast once the camera arrives. The pad's own set-down (SetDownMobilePad) settles it on the real
                // terrain once that is built.
                city2Raycast.SetValue(ls.pqsCity2, true);
                ls.pqsCity2.Orientate();
                city2Raycast.SetValue(ls.pqsCity2, true);
                city2Visible.SetValue(ls.pqsCity2, true);
            }
            var t = lsp.GetSpawnPointTransform();
            ImmersiveEditor.Log($"site '{site}': LaunchSite city {(ls.isPQSCity ? "PQSCity" : ls.isPQSCity2 ? "PQSCity2 positioned " + ls.pqsCity2.PositioningCompleted : "none")}, spawn {(t ? t.name : "null")}");
            return t;
        }

        /// <summary>SetSpaceCentre unpauses the planetarium (Space Center time runs); the stock editor holds universal time.</summary>
        private static void HoldTime()
        {
            if (Planetarium.fetch == null) return;
            bool was = Planetarium.fetch.pause;
            Planetarium.fetch.pause = true;
            ImmersiveEditor.Log($"universal time held at {Planetarium.GetUniversalTime():F2} (planetarium was {(was ? "paused" : "running")})");
        }
        private void LateUpdate()
        {
            var el = EditorLogic.fetch;
            if (!on)
            {
                if (watchingSites && !switching && el != null && !string.IsNullOrEmpty(el.launchSiteName) && el.launchSiteName != ImmersiveEditor.SiteName)
                    StartCoroutine(SwitchSite(el.launchSiteName));
                return;
            }
            if (Planetarium.fetch != null && !Planetarium.fetch.pause) { Planetarium.fetch.pause = true; ImmersiveEditor.Log($"planetarium unpaused by something; held again at UT {Planetarium.GetUniversalTime():F2}"); }
            if (EditorStockFloor.RestoreCameraLimits()) ImmersiveEditor.Log("site camera limits put back (changed by another mod)");
            if (Time.realtimeSinceStartup < hideUntil) { int n = HideScenery(); if (n > 0) ImmersiveEditor.Log(n + " more scenery renderer(s) hidden"); }
            // A craft site moves with its body and, in orbit, along its orbit: follow it; keep the floating origin near it.
            if (!switching && CraftSites.IsSite(ImmersiveEditor.SiteName))
            {
                var sp = CraftSites.SpawnTransform(ImmersiveEditor.SiteName, true);
                if (sp != null) { spawn = sp; if (spawn.position.sqrMagnitude > 2000f * 2000f) ShiftOrigin(spawn.position); }
            }
            Pose();
            FixClampGirders(el);
            if (!switching && el != null && !string.IsNullOrEmpty(el.launchSiteName) && el.launchSiteName != ImmersiveEditor.SiteName)
                StartCoroutine(SwitchSite(el.launchSiteName));
        }
        private void OnCameraPreCull(Camera c)
        {
            if (!on) return;
            // Before the frame's first render the flight cameras (and the scaled-space/galaxy cameras that follow them) take the
            // editor camera's final pose. Pose in LateUpdate alone runs before any editor-camera mod whose LateUpdate comes later
            // (WasdEditorCameraContinued moves and turns the camera in its LateUpdate): the world was then drawn one frame behind
            // the parts while flying (measured 0.6 m / 1 deg off).
            if (Time.frameCount != posedFrame) { posedFrame = Time.frameCount; Pose(); FollowScaled(); }
            // Part-list icons are 3D prefabs rendered by UIMainCamera/UIVectorCamera in Forward mode: give them the
            // stock editor's ambient and skybox instead of the site's (e.g. near-black space ambient on Minmus).
            if (c != null && (c.name == "UIMainCamera" || c.name == "UIVectorCamera"))
            {
                if (!uiAmbientSaved)
                {
                    worldAmbientMode = RenderSettings.ambientMode;
                    worldAmbientLight = RenderSettings.ambientLight;
                    worldAmbientSky = RenderSettings.ambientSkyColor;
                    uiAmbientSaved = true;
                }
                RenderSettings.ambientMode = savedAmbientMode;
                RenderSettings.ambientLight = savedAmbientLight;
                RenderSettings.ambientSkyColor = savedAmbientSky;
                RenderSettings.skybox = savedSkybox;
                Shader.SetGlobalColor(legacyAmbientColor, savedAmbientLight);
                return;
            }
            RenderSettings.fog = false;
            RenderSettings.skybox = null;
            var sl = Sun.Instance != null ? Sun.Instance.sunLight : null;
            if (sl != null) { if (!sl.enabled) sl.enabled = true; RenderSettings.sun = sl; }
            // Something resets a flight camera's projection between LateUpdate and its render now and then: shift again here.
            if (editorCam != null && System.Array.IndexOf(flightCams, c) >= 0 && !DebugNoLensShift && (c.projectionMatrix.m02 != editorCam.projectionMatrix.m02 || c.nonJitteredProjectionMatrix.m02 != editorCam.projectionMatrix.m02)) LensShift(c);
            // The parts live in editor axes, the world in site axes (world = spawn.rotation * editor): for the editor camera's
            // render the Sun shines in editor axes, or the craft is lit from the wrong side (seen as a one-sided washed-out
            // craft under a low sun; at noon the Sun came from the side too, since site up is not editor up).
            if (c == editorCam && sl != null && spawn != null && !sunTurned && !DebugWorldSun) { sunWorldRot = sl.transform.rotation; sl.transform.rotation = Quaternion.Inverse(SiteFrame()) * sunWorldRot; sunTurned = true; }
            // Deferred's Internal-DeferredReflections multiplies normals by internalSpaceToWorld before sampling the
            // world-space reflection probe (used by Deferred.IVALightingRotation for IVA). Without this, editor-space
            // normals sample the wrong cubemap faces (e.g. black space on Minmus where site up is rotated ~100 deg).
            if (c == editorCam && spawn != null && !reflTurned && !DebugWorldSun) { Shader.SetGlobalMatrix(internalSpaceToWorld, Matrix4x4.Rotate(SiteFrame())); reflTurned = true; }
            if (c == editorCam && flightCams.Length > 0) { c.nearClipPlane = flightCams[0].nearClipPlane; c.farClipPlane = flightCams[0].farClipPlane; }
        }

        private int posedFrame = -1;
        /// <summary>ScaledCamera.LateUpdate's follow of the FlightCamera (scaled position, same rotation), again after Pose; the
        /// galaxy camera turns with it.</summary>
        private static void FollowScaled()
        {
            var sc = ScaledCamera.Instance;
            if (sc == null || sc.tgtRef == null) return;
            sc.transform.position = ScaledSpace.LocalToScaledSpace(sc.tgtRef.position);
            sc.transform.localRotation = sc.tgtRef.rotation;
            var g = sc.galaxyCamera;
            if (g != null && !g.transform.IsChildOf(sc.transform)) g.transform.rotation = sc.tgtRef.rotation;
        }

        /// <summary>Dev driver only: the editor camera sees the Sun in world axes (before/after comparison).</summary>
        public static bool DebugWorldSun;
        private static readonly int internalSpaceToWorld = Shader.PropertyToID("internalSpaceToWorld");
        private bool sunTurned, reflTurned;
        private Quaternion sunWorldRot;
        private void OnCameraPostRender(Camera c)
        {
            if (uiAmbientSaved && c != null && (c.name == "UIMainCamera" || c.name == "UIVectorCamera"))
            {
                uiAmbientSaved = false;
                RenderSettings.ambientMode = worldAmbientMode;
                RenderSettings.ambientLight = worldAmbientLight;
                RenderSettings.ambientSkyColor = worldAmbientSky;
                RenderSettings.skybox = null;
                Shader.SetGlobalColor(legacyAmbientColor, worldAmbientLight);
                return;
            }
            if (c != editorCam) return;
            if (sunTurned)
            {
                sunTurned = false;
                var sl = Sun.Instance != null ? Sun.Instance.sunLight : null;
                if (sl != null) sl.transform.rotation = sunWorldRot;
            }
            if (reflTurned)
            {
                reflTurned = false;
                Shader.SetGlobalMatrix(internalSpaceToWorld, Matrix4x4.identity);
            }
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
            foreach (var c in flightCams) LensShift(c);
            if (flightCams.Length > 0) { editorCam.nearClipPlane = flightCams[0].nearClipPlane; editorCam.farClipPlane = flightCams[0].farClipPlane; }
            if (!loggedShift) { loggedShift = true; ImmersiveEditor.Log($"editor camera lens shift m02 {editorCam.projectionMatrix.m02:F4} m12 {editorCam.projectionMatrix.m12:F4}; flight cameras follow"); }
        }
        private bool loggedShift;

        /// <summary>The editor camera's field of view and lens shift on a flight camera. Both projection matrices: Unity draws
        /// transparent objects (e.g. the KSC night-light flare billboards) with the non-jittered one, which a plain
        /// projectionMatrix assignment leaves unshifted, so they were drawn 128 px beside their place.</summary>
        /// <summary>Dev driver only: flight cameras without the lens shift (diagnosis).</summary>
        public static bool DebugNoLensShift;
        private void LensShift(Camera c)
        {
            if (DebugNoLensShift) { c.fieldOfView = editorCam.fieldOfView; c.ResetProjectionMatrix(); return; }
            var ep = editorCam.projectionMatrix;
            c.fieldOfView = editorCam.fieldOfView;
            c.ResetProjectionMatrix();
            var pm = c.projectionMatrix; pm.m02 = ep.m02; pm.m12 = ep.m12;
            c.projectionMatrix = pm;
            c.nonJitteredProjectionMatrix = pm;
        }

        /// <summary>Editor axes to world exactly as a stock launch: ShipConstruction.PutShipToGround rotates the craft (built in
        /// editor axes, editor origin on the spawn point) by the spawn transform's rotation.</summary>
        private Quaternion SiteFrame() => spawn.rotation;

        private Component sunlightHook;
        /// <summary>Scatterer tints and dims the Sun light for the atmosphere between the Sun and the camera
        /// (SunlightModulatorCameraRenderingHook: modulated colour on OnPreCull, original back on OnPostRender). It puts the hook
        /// only on the flight cameras, which in flight also draw the parts; here the editor camera draws the parts after them
        /// and saw the raw white Sun (parts washed out on the sun side, worst with a low sun). The editor camera gets the same hook.</summary>
        private void AddSunlightHook()
        {
            var t = System.Type.GetType("Scatterer.SunlightModulatorCameraRenderingHook, Scatterer", false);
            if (t == null || editorCam == null) return;
            sunlightHook = editorCam.GetComponent(t) ?? editorCam.gameObject.AddComponent(t);
            ImmersiveEditor.Log("Scatterer sunlight modulation hooked on the editor camera");
        }

        private static readonly System.Type restockClamp = System.Type.GetType("Restock.ModuleRestockLaunchClamp, Restock", false);
        private static readonly FieldInfo restockInstancing = restockClamp?.GetField("instancingEnabled");
        private static readonly FieldInfo restockGirder = restockClamp?.GetField("towerGirder", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        /// <summary>ReStock's launch clamp draws its editor girder with Graphics.DrawMeshInstanced (its girder renderer off), which
        /// draws nothing here. Its own fallback for machines without instancing builds the girder as a real mesh (as in flight):
        /// switch each clamp to it.</summary>
        private static void FixClampGirders(EditorLogic el)
        {
            if (restockInstancing == null || el == null || el.ship == null) return;
            foreach (var p in el.ship.parts) FixClamp(p);
            if (EditorLogic.SelectedPart != null) foreach (var p in EditorLogic.SelectedPart.GetComponentsInChildren<Part>()) FixClamp(p);
        }
        private static void FixClamp(Part p)
        {
            if (p == null) return;
            foreach (var m in p.Modules)
            {
                if (m == null || !restockClamp.IsInstanceOfType(m) || !(bool)restockInstancing.GetValue(m)) continue;
                restockInstancing.SetValue(m, false);
                var g = restockGirder?.GetValue(m) as Transform;
                var r = g != null ? g.GetComponent<MeshRenderer>() : null;
                if (r != null) r.enabled = true;
                ImmersiveEditor.Log($"launch clamp {p.persistentId}: girder drawn as a mesh (instanced draw does not show)");
            }
        }

        private CelestialBody pqsBody;
        /// <summary>The planet the site is on gets its terrain as in flight: a craft site on another body (e.g. Minimus) makes
        /// that body the main body with its PQS forced on and targeted at the flight camera; the Space Center's forced Kerbin
        /// PQS is released. A craft site in orbit forces no PQS (the planet below shows as in flight from that altitude: its
        /// PQS by distance, else its scaled body). A stock site gets the Space Center set-up back.</summary>
        private void UseBody(string site)
        {
            bool craft = CraftSites.IsSite(site);
            var body = craft ? CraftSites.Body(site) : FlightGlobals.GetHomeBody();
            bool landed = !craft || CraftSites.Landed(site);
            if (!craft)
            {
                if (pqsBody != null) { WorldOn("back to stock site '" + site + "'"); pqsBody = null; }
                ImmersiveVisualMods.SiteBody = null;
                if (CraftSites.IsSite(prevSite)) CraftSites.ClearVesselModel();
                prevSite = site;
                return;
            }
            prevSite = site;
            if (body == null) return;
            foreach (var cb in FlightGlobals.Bodies)
            {
                if (cb.pqsController == null) continue;
                bool force = landed && cb == body;
                foreach (var m in cb.pqsController.GetComponentsInChildren<PQSMod_CelestialBodyTransform>(true)) m.forceActivate = force;
                cb.inverseRotation = cb == body && landed;
                if (cb.orbitDriver != null) cb.orbitDriver.reverse = cb.inverseRotation;
            }
            FlightGlobals.currentMainBody = body;
            if (body.pqsController != null)
            {
                body.pqsController.SetTarget(FlightCamera.fetch.transform);
                PSystemSetup.Instance.SetPQSActive(body.pqsController);
            }
            ScaledSpace.Instance.gameObject.SetActive(true);
            pqsBody = body;
            ImmersiveVisualMods.SiteBody = body;
            ImmersiveEditor.Log($"site body {body.bodyName}: PQS {(landed ? "forced on" : "by distance (orbit)")}, main body set, other PQS reset");
        }
        private string prevSite;

        /// <summary>Moves the floating origin to the spawn point and zeroes the terrain shader offset, as a scene load does in
        /// flight. SetOffset adds the whole shift (e.g. Kerbin -> a Minmus site) to FloatingOrigin.TerrainShaderOffset, which
        /// the terrain shaders (Parallax's _TerrainShaderOffset, stock PQS) add to world positions: a huge offset loses float
        /// precision and the terrain textures sample blocky.</summary>
        internal static void ShiftOrigin(Vector3 pos)
        {
            FloatingOrigin.SetOffset(pos);
            var off = FloatingOrigin.TerrainShaderOffset;
            if (off != Vector3d.zero)
            {
                FloatingOrigin.ResetTerrainShaderOffset();
                ImmersiveEditor.Log($"terrain shader offset {off.magnitude:F0} m reset after the origin shift");
            }
        }

        /// <summary>Soft dependency on Kerbal Konstructs: KK disables all statics on EDITOR scene load and never runs
        /// StaticDatabase.UpdateCache in the editor, so KK bases outside KSC (e.g. Dessert Airfield, HafCo) stay hidden
        /// even though their PQS map decals flatten the terrain. Notify StaticDatabase of the site's body and world
        /// position whenever the immersive editor opens or switches launch sites.</summary>
        private static void UpdateKerbalKonstructs(CelestialBody body, Vector3 pos)
        {
            var sd = AccessTools.TypeByName("KerbalKonstructs.Core.StaticDatabase");
            if (sd == null) return;
            try
            {
                if (body == null) body = FlightGlobals.GetHomeBody();
                if (body != null) AccessTools.Method(sd, "OnBodyChanged", new[] { typeof(CelestialBody) })?.Invoke(null, new object[] { body });
                // KK treats Vector3.zero as "no position supplied" and falls back to ActiveVessel/camera_position;
                // right after ShiftOrigin(spawn.position), spawn.position is Vector3.zero, so nudge it off exact zero.
                if (pos == Vector3.zero) pos = new Vector3(0f, 0.01f, 0f);
                AccessTools.Method(sd, "UpdateCache", new[] { typeof(Vector3) })?.Invoke(null, new object[] { pos });
                ImmersiveEditor.Log($"Kerbal Konstructs static cache updated for {(body != null ? body.bodyName : "null")} at {pos}");
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[{ShipyardVersion.Name}] immersive: Kerbal Konstructs cache update failed: {e.InnerException?.Message ?? e.Message}");
            }
        }

        private void DisableWorld(bool restoreStockEditor)
        {
            CraftSites.ClearVesselModel();
            RestoreReflectionProbes();
            if (sceneryCam != null) sceneryCam.enabled = true;
            foreach (var c in hiddenMarkerCams) if (c != null) c.enabled = true;
            hiddenMarkerCams.Clear();
            if (restoreStockEditor) RestoreScenery();
            if (!on) return;
            on = false;
            GameEvents.onEditorRestart.Remove(OnEditorRestart);
            Camera.onPreCull -= OnCameraPreCull;
            Camera.onPostRender -= OnCameraPostRender;
            OnCameraPostRender(editorCam);
            if (sunlightHook != null) { Destroy(sunlightHook); sunlightHook = null; }
            ImmersiveVisualMods.Stop();
            RenderSettings.fog = savedFog; RenderSettings.skybox = savedSkybox; RenderSettings.sun = savedSun;
            RenderSettings.ambientMode = savedAmbientMode; RenderSettings.ambientLight = savedAmbientLight; RenderSettings.ambientSkyColor = savedAmbientSky;
            ImmersiveEditor.Active = false;
            if (flightCams != null) for (int i = 0; i < flightCams.Length; i++) if (flightCams[i] != null) flightCams[i].cullingMask = flightMasks[i];
            if (flightCams != null) for (int i = 0; i < flightCams.Length; i++) if (flightCams[i] != null) { flightCams[i].depth = flightDepth + i; flightCams[i].ResetProjectionMatrix(); }
            if (sceneryCam != null) sceneryCam.enabled = true;
            if (editorCam != null) { editorCam.clearFlags = editorClear; editorCam.cullingMask = editorMask; editorCam.nearClipPlane = editorNear; editorCam.farClipPlane = editorFar; }
            FlightCamera.fetch?.SetDefaultFoV();
            if (restoreStockEditor && PSystemSetup.Instance != null)
                typeof(PSystemSetup).GetMethod("SetEditor", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(PSystemSetup.Instance, null);
        }

        private void OnDestroy()
        {
            ImmersiveEditor.Log($"world addon {GetInstanceID()} destroyed (on {on}), UT {Planetarium.GetUniversalTime():F2}");
            if (Instance == this) Instance = null;
            DisableWorld(false);
            // PSystemSetup.OnSceneChange -> SetDisabled switches the planet system off again for the next scene.
        }
    }
}
