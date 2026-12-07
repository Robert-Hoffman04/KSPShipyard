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
        /// except the editor scene itself and DontDestroyOnLoad (planet, KSC, UI). Colliders stay.</summary>
        private int HideScenery()
        {
            int n = 0;
            var main = gameObject.scene;
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            {
                var sc = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                if (!sc.isLoaded || sc == main || sc.name == "DontDestroyOnLoad") continue;
                foreach (var go in sc.GetRootGameObjects())
                    foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                        if (r.enabled) { r.enabled = false; n++; }
            }
            return n;
        }

        private IEnumerator Start()
        {
            if (!ImmersiveEditor.Enabled || PSystemSetup.Instance == null) yield break;
            string root = EditorDriver.editorFacility == EditorFacility.SPH ? "SPHscenery" : "VABscenery";
            GameObject scenery = null;
            for (int i = 0; i < 600 && (scenery == null || EditorBounds.Instance == null || EditorLogic.fetch == null); i++)
            {
                scenery = GameObject.Find(root);
                yield return null;
            }
            if (scenery == null) { ImmersiveEditor.Log("no " + root + "; world not shown"); yield break; }
            yield return null;
            Enable(scenery);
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

            FloatingOrigin.SetOffset(spawn.position);

            var eb = EditorBounds.Instance;
            floor = new Vector3(eb.rootPartSpawnPoint.x, eb.constructionBounds.min.y, eb.rootPartSpawnPoint.z);

            editorCam = EditorCamera.Instance != null ? EditorCamera.Instance.cam : Camera.main;
            editorClear = editorCam.clearFlags;
            editorMask = editorCam.cullingMask;
            editorCam.clearFlags = CameraClearFlags.Depth;
            editorCam.cullingMask &= ~WorldLayers;

            // The editor's sceneryCam draws the building's layer 15 with its skybox: off. Order: galaxy, scaled, flight cams, then
            // the editor camera (clears depth only) draws the craft on top.
            foreach (var c in Camera.allCameras) if (c.name == "sceneryCam") { sceneryCam = c; c.enabled = false; }
            flightCams = FlightCamera.fetch.cameras;
            flightMasks = new int[flightCams.Length];
            for (int i = 0; i < flightCams.Length; i++) { flightMasks[i] = flightCams[i].cullingMask; flightCams[i].cullingMask &= ~PartLayers; }
            flightDepth = flightCams.Length > 0 ? flightCams[0].depth : 0;
            for (int i = 0; i < flightCams.Length; i++) flightCams[i].depth = editorCam.depth - 1.5f + i * 0.1f;

            on = true;
            hideUntil = Time.realtimeSinceStartup + 20;
            ImmersiveEditor.Active = true;
            ImmersiveEditor.SiteName = site;
            Pose();
            ImmersiveEditor.Log($"world shown at '{site}': spawn {spawn.position} fwd {spawn.forward} up {spawn.up} local up {SiteFrame() * Vector3.up}, editor floor {floor}, {hidden} scenery renderer(s) hidden, "
                + $"editor cam '{editorCam.name}' depth {editorCam.depth}, flight cams {flightCams.Length}");
        }

        internal static Transform SpawnTransform(string site)
        {
            var fac = PSystemSetup.Instance.GetSpaceCenterFacility(site);
            var sp = fac?.GetSpawnPoint(site);
            ImmersiveEditor.Log($"site '{site}': facility {(fac != null ? fac.name + " transform " + (fac.facilityTransform ? fac.facilityTransform.name : "null") : "null")}, spawn point {(sp != null ? sp.name + " url " + sp.spawnTransformURL : "null")}");
            if (sp != null) return sp.GetSpawnPointTransform();
            var ls = PSystemSetup.Instance.GetLaunchSite(site);
            return ls?.GetSpawnPoint(site)?.GetSpawnPointTransform();
        }

        private void LateUpdate()
        {
            if (!on) return;
            if (Time.realtimeSinceStartup < hideUntil) { int n = HideScenery(); if (n > 0) ImmersiveEditor.Log(n + " more scenery renderer(s) hidden"); }
            Pose();
        }
        private void OnPreCull() { }

        /// <summary>FlightCamera = spawn frame * (editor camera relative to the editor floor). Same projection as the editor camera.</summary>
        private void Pose()
        {
            if (spawn == null || editorCam == null) return;
            var t = FlightCamera.fetch.transform;
            var rel = editorCam.transform.position - floor;
            var frame = SiteFrame();
            t.position = spawn.position + frame * rel;
            t.rotation = frame * editorCam.transform.rotation;
            foreach (var c in flightCams) c.fieldOfView = editorCam.fieldOfView;
        }

        /// <summary>Editor axes to world: editor up = the body's local up at the site; editor forward = the spawn transform's
        /// heading in the local horizontal plane.</summary>
        private Quaternion SiteFrame()
        {
            var body = FlightGlobals.currentMainBody;
            Vector3 up = body != null ? (spawn.position - body.position).normalized : spawn.up;
            Vector3 fwd = Vector3.ProjectOnPlane(spawn.forward, up);
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.ProjectOnPlane(spawn.up, up);
            return Quaternion.LookRotation(fwd.normalized, up);
        }

        private void OnDestroy()
        {
            if (!on) return;
            on = false;
            ImmersiveEditor.Active = false;
            if (flightCams != null) for (int i = 0; i < flightCams.Length; i++) if (flightCams[i] != null) flightCams[i].cullingMask = flightMasks[i];
            if (flightCams != null) for (int i = 0; i < flightCams.Length; i++) if (flightCams[i] != null) flightCams[i].depth = flightDepth + i;
            if (sceneryCam != null) sceneryCam.enabled = true;
            if (editorCam != null) { editorCam.clearFlags = editorClear; editorCam.cullingMask = editorMask; }
            FlightCamera.fetch?.SetDefaultFoV();
            // PSystemSetup.OnSceneChange -> SetDisabled switches the planet system off again for the next scene.
        }
    }
}
