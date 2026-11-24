using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using KSPShipyard.Geometry;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace KSPShipyard
{
    /// <summary>
    /// Hosts KSP's own editor inside the frozen flight scene (PLAN §3, milestone M4a).
    ///
    /// The editor Unity scene is loaded additively into flight. Everything in it that isn't the build tool is kept from
    /// starting (see <see cref="EditorHostPatches"/>): EditorDriver's startup (save reload, scenery, launch sites), the
    /// addons KSP would start for the scene, duplicate singletons, the editor's own cameras, audio listener and lights.
    /// The game stays paused (FlightDriver.Pause, Time.timeScale 0) throughout. The flight cameras keep rendering the
    /// live world (so every visual mod sees an unchanged flight scene); they are posed from the editor camera, which
    /// orbits the build port in a frame at the port. Closing unloads the scene and restores every global captured here.
    /// </summary>
    public static class EditorHost
    {
        public const string LockId = "KSPShipyard_hostedEditor";
        public const string EditorSceneName = "editor";

        /// <summary>Flight controls locked while the editor is open; the editor's own controls (EDITOR_*, camera, UI) stay free.</summary>
        public const ControlTypes FlightLock = ControlTypes.ALL_SHIP_CONTROLS | ControlTypes.ACTIONS_ALL | ControlTypes.STAGING
            | ControlTypes.TIMEWARP | ControlTypes.QUICKSAVE | ControlTypes.QUICKLOAD | ControlTypes.PAUSE | ControlTypes.VESSEL_SWITCHING
            | ControlTypes.CAMERAMODES | ControlTypes.MAP | ControlTypes.TARGETING | ControlTypes.EVA_INPUT | ControlTypes.FLIGHTUIMODE
            | ControlTypes.WARPTO_LOCK | ControlTypes.MANNODE_ADDEDIT | ControlTypes.MANNODE_DELETE;

        /// <summary>From the moment the editor scene is requested until it is fully unloaded.</summary>
        public static bool Hosting { get; private set; }
        /// <summary>The editor is up and usable.</summary>
        public static bool Ready { get; private set; }
        /// <summary>Closing: our own restore calls (unpause etc.) are let through the guards.</summary>
        internal static bool Restoring { get; private set; }

        public static ModuleShipyardPort Port { get; private set; }
        public static Scene Scene { get; private set; }
        public static EditorFacility Facility { get; private set; }
        /// <summary>The editor's world frame: origin at the build port, up along the port's outward axis.</summary>
        public static Transform Frame { get; private set; }

        /// <summary>Lines logged while hosting that look like duplicate-instance or scene trouble (for the dev driver's check).</summary>
        public static readonly List<string> Problems = new List<string>();
        public static readonly List<string> Suppressed = new List<string>();

        private static FlightState saved;
        private static Runner runner;

        private static void Log(string s) => Debug.Log($"[{ShipyardVersion.Name}] hosted editor: {s}");

        public static bool Open(ModuleShipyardPort port)
        {
            if (Hosting) { Log("already open"); return false; }
            var go = new GameObject("KSPShipyard hosted editor");
            runner = go.AddComponent<Runner>();
            Port = port;
            Facility = port.DesignInSPH ? EditorFacility.SPH : EditorFacility.VAB;
            runner.StartCoroutine(runner.OpenRoutine());
            return true;
        }

        public static void Close(string why)
        {
            if (!Hosting || runner == null) return;
            if (runner.closing) return;
            runner.closing = true;
            runner.StartCoroutine(runner.CloseRoutine(why));
        }

        // ---------------------------------------------------------------- captured flight state

        private sealed class FlightState
        {
            public float timeScale;
            public bool pause;
            public bool weePaused;
            public ulong gamePauseMask;
            public bool hadGamePauseLock;
            public Dictionary<string, ulong> locks;
            public bool flightCamEnabled;
            public Transform flightCamParent;
            public Vector3 flightCamLocalPos;
            public Quaternion flightCamLocalRot;
            public Vector3 flightCamWorldPos;
            public UnityEngine.Rendering.AmbientMode ambientMode;
            public Color ambientLight, ambientSky, ambientEquator, ambientGround;
            public float ambientIntensity, reflectionIntensity;
            public UnityEngine.Rendering.DefaultReflectionMode reflMode;
            public Cubemap customReflection;
            public Material skybox;
            public bool fog;
            public Color fogColor;
            public Light sun;
            public float shadowDistance; public int shadowCascades;
            public EditorDriver.StartupBehaviours editorStartup;
            public EditorFacility editorFacility;
            public string editorFile;
            public Scene activeScene;
            public HashSet<int> flightRoots;
            public HashSet<string> canvases;
            public List<Canvas> hiddenCanvases = new List<Canvas>();
            public List<Behaviour> hiddenRaycasters = new List<Behaviour>();
            public HashSet<uint> vesselIds, partIds;
            public Game game;
        }

        private static FieldInfo canvasesField = AccessTools.Field(typeof(KSP.UI.UIMasterController), "canvases");

        private static IEnumerable<KSP.UI.UIMasterController.CanvasWrapper> Canvases()
        {
            var ui = KSP.UI.UIMasterController.Instance;
            if (ui == null || canvasesField == null) yield break;
            if (canvasesField.GetValue(ui) is List<KSP.UI.UIMasterController.CanvasWrapper> l)
                foreach (var w in l.ToArray()) yield return w;
        }

        private static FlightState Capture()
        {
            var s = new FlightState
            {
                timeScale = Time.timeScale,
                pause = FlightDriver.Pause,
                locks = new Dictionary<string, ulong>(InputLockManager.lockStack),
                ambientMode = RenderSettings.ambientMode,
                ambientLight = RenderSettings.ambientLight,
                ambientSky = RenderSettings.ambientSkyColor,
                ambientEquator = RenderSettings.ambientEquatorColor,
                ambientGround = RenderSettings.ambientGroundColor,
                ambientIntensity = RenderSettings.ambientIntensity,
                reflectionIntensity = RenderSettings.reflectionIntensity,
                reflMode = RenderSettings.defaultReflectionMode,
                customReflection = RenderSettings.customReflection,
                skybox = RenderSettings.skybox,
                fog = RenderSettings.fog,
                fogColor = RenderSettings.fogColor,
                sun = RenderSettings.sun,
                shadowDistance = QualitySettings.shadowDistance,
                shadowCascades = QualitySettings.shadowCascades,
                editorStartup = EditorDriver.StartupBehaviour,
                editorFacility = EditorDriver.editorFacility,
                editorFile = EditorDriver.filePathToLoad,
                activeScene = SceneManager.GetActiveScene(),
                flightRoots = new HashSet<int>(),
                canvases = new HashSet<string>(),
                vesselIds = new HashSet<uint>(FlightGlobals.PersistentVesselIds.Keys),
                partIds = new HashSet<uint>(FlightGlobals.PersistentLoadedPartIds.Keys),
                game = HighLogic.CurrentGame,
            };
            var fc = FlightCamera.fetch;
            if (fc != null)
            {
                s.flightCamEnabled = fc.enabled;
                s.flightCamParent = fc.transform.parent;
                s.flightCamLocalPos = fc.transform.localPosition;
                s.flightCamLocalRot = fc.transform.localRotation;
                s.flightCamWorldPos = fc.transform.position;
            }
            foreach (var g in s.activeScene.GetRootGameObjects()) s.flightRoots.Add(g.GetInstanceID());
            foreach (var w in Canvases()) s.canvases.Add(w.name);
            return s;
        }

        // ---------------------------------------------------------------- runner

        [DefaultExecutionOrder(30000)]
        private class Runner : MonoBehaviour
        {
            public bool closing;
            private Camera editorCam;
            private float nextFreezeLog;

            public IEnumerator OpenRoutine()
            {
                saved = Capture();
                Problems.Clear();
                Suppressed.Clear();
                Hosting = true;
                Ready = false;
                Application.logMessageReceived += OnLog;
                Log($"opening ({Facility}) on port {Port.part.partInfo.name} of '{Port.vessel.vesselName}'; timeScale {saved.timeScale} pause {saved.pause}; "
                    + $"{saved.locks.Count} input lock(s), {saved.flightRoots.Count} flight scene root(s), {saved.canvases.Count} UI canvas(es)");

                // Freeze: the game is paused for the whole time (PLAN §3). The pause lock blocks every control, editor ones
                // included, so it's swapped for one that locks only flight controls; FlightDriver.Pause and timeScale 0 stay.
                if (!FlightDriver.Pause) { FlightDriver.SetPause(true, false); saved.weePaused = true; }
                saved.hadGamePauseLock = InputLockManager.lockStack.TryGetValue("gamePause", out saved.gamePauseMask);
                InputLockManager.RemoveControlLock("gamePause");
                InputLockManager.SetControlLock(FlightLock, LockId);
                Log($"frozen: FlightDriver.Pause {FlightDriver.Pause} timeScale {Time.timeScale}; 'gamePause' lock swapped for '{LockId}'");

                // The frame the editor works in.
                var frameGo = new GameObject("KSPShipyard editor frame");
                Frame = frameGo.transform;
                Port.GetFrame(out var fp, out var fr);
                Frame.SetPositionAndRotation(fp, fr);

                // EditorDriver's statics: a clean start (no craft from the cache or a file), in this port's facility.
                EditorDriver.StartupBehaviour = EditorDriver.StartupBehaviours.START_CLEAN;
                EditorDriver.filePathToLoad = "";
                EditorDriver.editorFacility = Facility;

                // Flight UI canvases are hidden (not destroyed) so the editor UI isn't drawn over the navball and staging.
                foreach (var w in Canvases())
                    if (w.canvas != null && w.canvas.enabled)
                    {
                        w.canvas.enabled = false;
                        saved.hiddenCanvases.Add(w.canvas);
                        foreach (var r in w.canvas.GetComponentsInChildren<UnityEngine.UI.GraphicRaycaster>())
                            if (r.enabled) { r.enabled = false; saved.hiddenRaycasters.Add(r); }
                    }

                var op = SceneManager.LoadSceneAsync((int)GameScenes.EDITOR, LoadSceneMode.Additive);
                float t0 = Time.realtimeSinceStartup;
                while (!op.isDone)
                {
                    if (Time.realtimeSinceStartup - t0 > 60) { Debug.LogError($"[{ShipyardVersion.Name}] hosted editor: the editor scene did not load in 60 s"); break; }
                    yield return null;
                }
                Log($"editor scene loaded in {Time.realtimeSinceStartup - t0:F1} s; scenes now {SceneManager.sceneCount}, active scene '{SceneManager.GetActiveScene().name}'");
                if (SceneManager.GetActiveScene() != saved.activeScene) SceneManager.SetActiveScene(saved.activeScene);

                // Let Start run (EditorLogic.Start, VABCamera.Start) before the camera is taken over.
                yield return null;
                yield return null;
                SetUpCamera();
                ReplaceButtons();
                // VABCamera/SPHCamera.Start yields one frame before placing the camera.
                yield return null;
                yield return null;
                Ready = EditorLogic.fetch != null;
                Log($"ready {Ready}: EditorLogic {(EditorLogic.fetch != null)} fsm {(EditorLogic.fetch != null ? EditorLogic.fetch.EditorConstructionMode.ToString() : "-")} "
                    + $"part list {(KSP.UI.Screens.EditorPartList.Instance != null)}; LoadedScene {HighLogic.LoadedScene} timeScale {Time.timeScale} pause {FlightDriver.Pause}; "
                    + $"suppressed: {string.Join(", ", Suppressed.ToArray())}");
                LogCameras("open");
            }

            /// <summary>Editor cameras don't render (the flight cameras do); the editor camera script only steers.</summary>
            private void SetUpCamera()
            {
                var ec = EditorCamera.Instance;
                editorCam = EditorLogic.fetch != null ? EditorLogic.fetch.editorCamera : (ec != null ? ec.cam : null);
                if (Scene.IsValid()) foreach (var root in Scene.GetRootGameObjects()) Neutralise(root);
                if (ec != null) Neutralise(ec.gameObject);
                if (editorCam != null)
                {
                    var off = editorCam.GetComponent<CameraOffCenter>();
                    if (off != null) off.enabled = false;
                    editorCam.rect = new Rect(0, 0, 1, 1);
                    editorCam.ResetProjectionMatrix();
                }
                var vab = ec != null ? ec.GetComponent<VABCamera>() : null;
                var sph = ec != null ? ec.GetComponent<SPHCamera>() : null;
                if (vab != null) { vab.minHeight = -40f; vab.maxHeight = 60f; }
                if (sph != null) { sph.minHeight = -40f; sph.maxHeight = 60f; }
                if (FlightCamera.fetch != null) FlightCamera.fetch.enabled = false;
            }

            internal static void Neutralise(GameObject root)
            {
                foreach (var c in root.GetComponentsInChildren<Camera>(true))
                    if (c.enabled) { c.enabled = false; Suppressed.Add("camera " + c.name); }
                foreach (var l in root.GetComponentsInChildren<AudioListener>(true))
                    if (l.enabled) { l.enabled = false; Suppressed.Add("audio listener " + l.name); }
                foreach (var l in root.GetComponentsInChildren<Light>(true))
                    if (l.enabled) { l.enabled = false; Suppressed.Add("light " + l.name); }
            }

            /// <summary>Launch and the facility switch aren't M4a's: Exit closes the hosted editor in place.</summary>
            private void ReplaceButtons()
            {
                var el = EditorLogic.fetch;
                if (el == null) return;
                el.exitBtn.onClick.RemoveAllListeners();
                el.exitBtn.onClick.AddListener(() => Close("Exit"));
                el.launchBtn.onClick.RemoveAllListeners();
                el.launchBtn.onClick.AddListener(() => ScreenMessages.PostScreenMessage("Begin construction comes with the next milestone (M4b).", 4f, ScreenMessageStyle.UPPER_CENTER));
                el.switchEditorBtn.onClick.RemoveAllListeners();
            }

            private void Update()
            {
                if (!Hosting) return;
                // Freeze guard: nothing may unfreeze the game while the editor is hosted.
                if (!Restoring && (Time.timeScale != 0f || !FlightDriver.Pause))
                {
                    if (Time.realtimeSinceStartup > nextFreezeLog)
                    {
                        nextFreezeLog = Time.realtimeSinceStartup + 5;
                        Debug.LogError($"[{ShipyardVersion.Name}] hosted editor: freeze broken (timeScale {Time.timeScale}, pause {FlightDriver.Pause}); re-freezing");
                    }
                    Time.timeScale = 0f;
                    if (!FlightDriver.Pause) AccessTools.Field(typeof(FlightDriver), "pause")?.SetValue(null, true);
                }
                // The flight cameras render; they take the editor camera's pose (after VABCamera/SPHCamera.Update).
                if (Ready && editorCam != null && FlightCamera.fetch != null)
                {
                    var fc = FlightCamera.fetch;
                    fc.transform.SetPositionAndRotation(editorCam.transform.position, editorCam.transform.rotation);
                    editorCam.fieldOfView = fc.mainCamera.fieldOfView;
                    editorCam.nearClipPlane = fc.mainCamera.nearClipPlane;
                    editorCam.farClipPlane = fc.mainCamera.farClipPlane;
                }
            }

            public IEnumerator CloseRoutine(string why)
            {
                Log($"closing ({why})");
                Ready = false;
                var report = new StringBuilder();

                // Parts the editor made are roots in the flight scene; they go with the other new roots below.
                var el = EditorLogic.fetch;
                int parts = el != null && el.ship != null ? el.ship.parts.Count : 0;

                // Editor UI canvases.
                var removed = new List<string>();
                var ui = KSP.UI.UIMasterController.Instance;
                foreach (var w in Canvases())
                    if (!saved.canvases.Contains(w.name)) { ui.RemoveCanvas(w.name); removed.Add(w.name); }
                report.Append("removed UI canvases [").Append(string.Join(", ", removed.ToArray())).Append("]; ");
                foreach (var c in saved.hiddenCanvases) if (c != null) c.enabled = true;
                foreach (var r in saved.hiddenRaycasters) if (r != null) r.enabled = true;
                report.Append("re-shown ").Append(saved.hiddenCanvases.Count).Append(" flight canvas(es); ");

                if (Scene.IsValid() && Scene.isLoaded)
                {
                    var op = SceneManager.UnloadSceneAsync(Scene);
                    float t0 = Time.realtimeSinceStartup;
                    while (op != null && !op.isDone && Time.realtimeSinceStartup - t0 < 60) yield return null;
                    report.Append("editor scene unloaded in ").Append((Time.realtimeSinceStartup - t0).ToString("F1")).Append(" s; ");
                }
                yield return null;

                // Objects the editor created in the flight scene (camera pivot, parts, ...).
                var gone = new List<string>();
                foreach (var g in saved.activeScene.GetRootGameObjects())
                    if (!saved.flightRoots.Contains(g.GetInstanceID()) && g != gameObject)
                    {
                        gone.Add(g.name);
                        Destroy(g);
                    }
                report.Append("destroyed ").Append(gone.Count).Append(" new flight-scene root(s) [").Append(string.Join(", ", gone.ToArray())).Append("] (editor ship had ").Append(parts).Append(" part(s)); ");
                yield return null;

                Restoring = true;
                try { Restore(report); }
                finally { Restoring = false; }
                Application.logMessageReceived -= OnLog;
                Hosting = false;
                Port = null;
                Log("closed; restored: " + report);
                if (Problems.Count > 0) Log(Problems.Count + " problem line(s) while hosted: " + string.Join(" | ", Problems.ToArray()));
                Destroy(gameObject);
            }

            private void Restore(StringBuilder report)
            {
                var s = saved;
                if (Frame != null) { Destroy(Frame.gameObject); Frame = null; }

                var fc = FlightCamera.fetch;
                if (fc != null)
                {
                    if (fc.transform.parent != s.flightCamParent) fc.transform.SetParent(s.flightCamParent, false);
                    fc.transform.localPosition = s.flightCamLocalPos;
                    fc.transform.localRotation = s.flightCamLocalRot;
                    fc.enabled = s.flightCamEnabled;
                    report.Append("flight camera pose and enabled=").Append(s.flightCamEnabled).Append("; ");
                }

                RenderSettings.ambientMode = s.ambientMode;
                RenderSettings.ambientLight = s.ambientLight;
                RenderSettings.ambientSkyColor = s.ambientSky;
                RenderSettings.ambientEquatorColor = s.ambientEquator;
                RenderSettings.ambientGroundColor = s.ambientGround;
                RenderSettings.ambientIntensity = s.ambientIntensity;
                RenderSettings.reflectionIntensity = s.reflectionIntensity;
                RenderSettings.defaultReflectionMode = s.reflMode;
                RenderSettings.customReflection = s.customReflection;
                RenderSettings.skybox = s.skybox;
                RenderSettings.fog = s.fog;
                RenderSettings.fogColor = s.fogColor;
                RenderSettings.sun = s.sun;
                if (QualitySettings.shadowDistance != s.shadowDistance) report.Append("shadow distance ").Append(QualitySettings.shadowDistance).Append(" -> ").Append(s.shadowDistance).Append("; ");
                QualitySettings.shadowDistance = s.shadowDistance;
                QualitySettings.shadowCascades = s.shadowCascades;
                report.Append("RenderSettings and shadow settings; ");

                EditorDriver.StartupBehaviour = s.editorStartup;
                EditorDriver.editorFacility = s.editorFacility;
                EditorDriver.filePathToLoad = s.editorFile;
                report.Append("EditorDriver statics; ");

                int vIds = 0, pIds = 0;
                foreach (var id in new List<uint>(FlightGlobals.PersistentVesselIds.Keys))
                    if (!s.vesselIds.Contains(id)) { FlightGlobals.PersistentVesselIds.Remove(id); vIds++; }
                foreach (var id in new List<uint>(FlightGlobals.PersistentLoadedPartIds.Keys))
                    if (!s.partIds.Contains(id)) { FlightGlobals.PersistentLoadedPartIds.Remove(id); pIds++; }
                report.Append("dropped ").Append(vIds).Append(" vessel id(s) and ").Append(pIds).Append(" part id(s) the editor registered; ");

                // Input locks: exactly the set from before (the editor's own are removed, any it removed are put back).
                InputLockManager.RemoveControlLock(LockId);
                var extra = new List<string>();
                foreach (var key in new List<string>(InputLockManager.lockStack.Keys))
                    if (!s.locks.ContainsKey(key) && key != "gamePause") { InputLockManager.RemoveControlLock(key); extra.Add(key); }
                var back = new List<string>();
                foreach (var kv in s.locks)
                    if (!InputLockManager.lockStack.ContainsKey(kv.Key) && kv.Key != "gamePause") { InputLockManager.SetControlLock((ControlTypes)kv.Value, kv.Key); back.Add(kv.Key); }
                report.Append("input locks removed [").Append(string.Join(", ", extra.ToArray())).Append("] re-added [").Append(string.Join(", ", back.ToArray())).Append("]; ");

                // Pause: as it was. If we paused, unpausing restores timeScale through TimeWarp; otherwise the pause lock comes back.
                if (s.weePaused)
                {
                    FlightDriver.SetPause(false, false);
                    report.Append("unpaused (the game was running before)");
                }
                else
                {
                    if (s.hadGamePauseLock) InputLockManager.SetControlLock((ControlTypes)s.gamePauseMask, "gamePause");
                    Time.timeScale = s.timeScale;
                    report.Append("stayed paused (the game was paused before), 'gamePause' lock restored");
                }
                report.Append("; timeScale ").Append(Time.timeScale).Append(" pause ").Append(FlightDriver.Pause);
                if (!ReferenceEquals(HighLogic.CurrentGame, s.game))
                    Debug.LogError($"[{ShipyardVersion.Name}] hosted editor: HighLogic.CurrentGame was replaced while hosted");
            }

            private void OnDestroy()
            {
                if (Hosting)
                {
                    // Flight torn down while hosted (scene change): drop everything; the next scene starts clean anyway.
                    Application.logMessageReceived -= OnLog;
                    Hosting = false; Ready = false; Port = null;
                    if (saved != null)
                    {
                        EditorDriver.StartupBehaviour = saved.editorStartup;
                        EditorDriver.editorFacility = saved.editorFacility;
                        EditorDriver.filePathToLoad = saved.editorFile;
                    }
                    InputLockManager.RemoveControlLock(LockId);
                }
                if (runner == this) runner = null;
            }

            private static void LogCameras(string tag)
            {
                var sb = new StringBuilder();
                foreach (var c in Camera.allCameras) sb.Append(c.name).Append('@').Append(c.depth).Append(", ");
                int listeners = 0;
                foreach (var l in FindObjectsOfType<AudioListener>()) if (l.enabled) listeners++;
                Log($"{tag}: rendering cameras [{sb}] enabled audio listeners {listeners}");
            }
        }

        private static readonly string[] problemMarks = { "Only one instance", "already exist", "Instance exists", "duplicate", "usurper", "Can only have one" };

        private static void OnLog(string msg, string st, LogType type)
        {
            if (msg == null || msg.StartsWith("[" + ShipyardVersion.Name)) return;
            bool mark = false;
            foreach (var m in problemMarks) if (msg.IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0) { mark = true; break; }
            if (mark || type == LogType.Exception || type == LogType.Error)
                if (Problems.Count < 200) Problems.Add(type + ": " + msg.Split('\n')[0] + (type == LogType.Exception && st != null ? " @ " + st.Split('\n')[0] : ""));
        }

        internal static void SceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (!Hosting || mode != LoadSceneMode.Additive || scene.name != EditorSceneName) return;
            Scene = scene;
            var sb = new StringBuilder();
            foreach (var g in scene.GetRootGameObjects())
            {
                sb.Append(g.name).Append(g.activeSelf ? "" : "(off)").Append(" {");
                var types = new HashSet<string>();
                foreach (var c in g.GetComponentsInChildren<Component>(true)) if (c != null) types.Add(c.GetType().Name);
                sb.Append(string.Join(" ", new List<string>(types).ToArray())).Append("} ");
            }
            Log("editor scene roots: " + sb);
            // Before the first frame renders: the editor's cameras, audio listener and lights never run in flight.
            foreach (var g in scene.GetRootGameObjects()) Runner.Neutralise(g);
            CreateBounds();
        }

        /// <summary>Editor space (where VABCamera/SPHCamera work: up = +Y, origin at the floor centre) to world, through the port frame.</summary>
        internal static Vector3 ToWorld(Vector3 p) => Frame != null ? Frame.TransformPoint(p) : p;
        internal static Quaternion ToWorld(Quaternion q) => Frame != null ? Frame.rotation * q : q;
        internal static Vector3 ToEditor(Vector3 p) => Frame != null ? Frame.InverseTransformPoint(p) : p;
        internal static Quaternion ToEditor(Quaternion q) => Frame != null ? Quaternion.Inverse(Frame.rotation) * q : q;

        /// <summary>EditorBounds for the hosted editor, in editor space around the port (the building normally provides it).</summary>
        internal static void CreateBounds()
        {
            if (EditorBounds.Instance != null || !Scene.IsValid()) return;
            var go = new GameObject("KSPShipyard editor bounds");
            SceneManager.MoveGameObjectToScene(go, Scene);
            var center = new GameObject("KSPShipyard scenery center");
            SceneManager.MoveGameObjectToScene(center, Scene);
            center.transform.SetParent(go.transform, false);
            var b = go.AddComponent<EditorBounds>();
            b.sceneryCenter = center.transform;
            b.constructionBounds = new Bounds(Vector3.zero, new Vector3(100, 100, 100));
            b.cameraOffsetBounds = new Bounds(Vector3.zero, new Vector3(60, 60, 60));
            b.cameraMaxDistance = 60f;
            b.cameraMinDistance = 2f;
            b.cameraStartDistance = 15f;
            b.rootPartSpawnPoint = new Vector3(0, 2, 0);
            Log("EditorBounds created around the port");
        }

        internal static float SetTimeScaleGuard
        {
            set
            {
                if (Hosting && !Restoring)
                {
                    if (value != Time.timeScale) Debug.Log($"[{ShipyardVersion.Name}] hosted editor: blocked Time.timeScale = {value} (stays {Time.timeScale})");
                    return;
                }
                Time.timeScale = value;
            }
        }

        internal static float DeltaTime => Hosting ? Time.unscaledDeltaTime : Time.deltaTime;
    }
}
