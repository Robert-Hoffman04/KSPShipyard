using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using KSPShipyard;
using UnityEngine;
using UnityEngine.SceneManagement;

// Test-instance only: creates a sandbox save and launches generated test craft. M2 (optional): screenshots the build area
// (orbital hull in orbit, ground prism on the pad). M3: design view round trips (Exit x5, Begin x1). Not shipped.
[KSPAddon(KSPAddon.Startup.MainMenu, false)]
public partial class ShipyardDevDriver : MonoBehaviour
{
    static bool started;
    internal static string ShotDir => Path.Combine(KSPUtil.ApplicationRootPath, "shipyard-shots");
    internal static void L(string s) => Debug.Log("[KSPShipyardDev] " + s);

    void Start()
    {
        if (started) return;
        started = true;
        Directory.CreateDirectory(ShotDir);
        var go = new GameObject("KSPShipyardDevRunner");
        DontDestroyOnLoad(go);
        go.AddComponent<Runner>();
    }

    partial class Runner : MonoBehaviour
    {
        const string Save = "shipyard-dev-test";
        const string OrbitalMarker = "KSPShipyard.OrbitalMarker";
        const string GroundMarker = "KSPShipyard.GroundMarker";

        // Runs the script so that any exception ends it with a FAIL line, and always ends with done or FAIL.
        // Afterwards keeps logging a heartbeat: KSP.log is buffered, and the final line otherwise may not reach the
        // file until something else logs (launch-test.sh waits for it).
        IEnumerator Start()
        {
            // Nested IEnumerators are run here too (not by Unity), so an exception anywhere ends the script with FAIL.
            var stack = new Stack<IEnumerator>();
            stack.Push(Script());
            bool ok = true;
            while (stack.Count > 0)
            {
                object cur;
                try
                {
                    if (!stack.Peek().MoveNext()) { stack.Pop(); continue; }
                    cur = stack.Peek().Current;
                    if (cur is IEnumerator nested) { stack.Push(nested); continue; }
                }
                catch (Exception e)
                {
                    L("FAIL at step '" + step + "': " + e);
                    ok = false;
                    break;
                }
                yield return cur;
            }
            if (ok) L(failed ? "FAIL at step '" + step + "'" : "done");
            for (int i = 0; i < 60; i++)
            {
                yield return new WaitForSecondsRealtime(2);
                L("idle heartbeat " + i + new string('.', 200));
            }
        }

        string step = "start";
        bool failed;
        void Step(string s) { step = s; L("step: " + s); }

        IEnumerator Script()
        {
            yield return new WaitForSeconds(5);
            L("creating sandbox game " + Save);
            HighLogic.SaveFolder = Save;
            var g = GamePersistence.CreateNewGame(Save, Game.Modes.SANDBOX, new GameParameters(), "Squad/Flags/default", GameScenes.SPACECENTER, EditorFacility.VAB);
            HighLogic.CurrentGame = g;
            GamePersistence.SaveGame(g, "persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            g.Start();
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return new WaitForSeconds(5);

            var shipDir = Path.Combine(KSPUtil.ApplicationRootPath, "saves/" + Save + "/Ships/VAB");
            Directory.CreateDirectory(shipDir);
            string orbitalCraft = Path.Combine(shipDir, "ShipyardTestOrbital.craft");
            string groundCraft = Path.Combine(shipDir, "ShipyardTestGround.craft");
            // Orbital: 6 orbital markers on beams in two staggered rings (upper ring tilted up), a triangular antiprism.
            File.WriteAllText(orbitalCraft, BuildCraft("ShipyardTestOrbital", OrbitalMarker, new[] {
                (0f, 1.4f, 40f), (120f, 1.4f, 40f), (240f, 1.4f, 40f), (60f, -1.4f, 0f), (180f, -1.4f, 0f), (300f, -1.4f, 0f) }));
            // Ground: 3 ground markers on horizontal beams near the bottom of the tank.
            File.WriteAllText(groundCraft, BuildCraft("ShipyardTestGround", GroundMarker, new[] {
                (0f, -1.5f, 0f), (120f, -1.5f, 0f), (240f, -1.5f, 0f) }));
            string yardCraft = Path.Combine(shipDir, "ShipyardTestYard.craft");
            // M3 construction craft: the ground craft plus a Mk1 pod for an engineer and a radial Ore tank.
            File.WriteAllText(yardCraft, BuildCraft("ShipyardTestYard", GroundMarker, new[] {
                (0f, -1.5f, 0f), (120f, -1.5f, 0f), (240f, -1.5f, 0f) }, crewAndOre: true));
            string orbitalYardCraft = Path.Combine(shipDir, "ShipyardTestOrbitalYard.craft");
            // M4 orbital construction craft: the orbital craft plus the pod (engineer) and Ore tank.
            File.WriteAllText(orbitalYardCraft, BuildCraft("ShipyardTestOrbitalYard", OrbitalMarker, new[] {
                (0f, 1.4f, 40f), (120f, 1.4f, 40f), (240f, 1.4f, 40f), (60f, -1.4f, 0f), (180f, -1.4f, 0f), (300f, -1.4f, 0f) }, crewAndOre: true));
            L("wrote " + orbitalCraft + ", " + groundCraft + ", " + yardCraft + " and " + orbitalYardCraft);

            SceneManager.sceneLoaded += OnSceneLoaded;
            if (Flag("shipyard-dev-dump-sky")) KSPShipyard.SkyCapture.DumpDir = Path.Combine(ShotDir, "sky");
            if (Flag("shipyard-dev-m2"))
            {
                var m2 = M2(orbitalCraft, groundCraft);
                while (m2.MoveNext()) yield return m2.Current;
            }
            else L("M2 build-area screenshots skipped (create shipyard-dev-m2 in the KSP root to run them)");
            if (!Flag("shipyard-dev-skip-m4a"))
            {
                var m4a = M4a(yardCraft, groundCraft);
                while (m4a.MoveNext()) yield return m4a.Current;
            }
            else L("M4a skipped (shipyard-dev-skip-m4a)");
            // The editor-scene round trip (old M3/M4 phase 2) is no longer the entry point; those runs stay only behind flags
            // until M4b removes the code.
            if (Flag("shipyard-dev-old-m4"))
            {
                var m4 = M4(yardCraft, orbitalYardCraft, groundCraft);
                while (m4.MoveNext()) yield return m4.Current;
            }
            if (Flag("shipyard-dev-old-m3"))
            {
                var m3 = M3(yardCraft);
                while (m3.MoveNext()) yield return m3.Current;
            }
        }

        static bool Flag(string name) => File.Exists(Path.Combine(KSPUtil.ApplicationRootPath, name));

        // ---- M4: static scene, flight vs design view ----

        readonly List<string> m4Results = new List<string>();

        void Check(bool ok, string what)
        {
            L((ok ? "CHECK ok: " : "CHECK-FAILED: ") + what);
            m4Results.Add((ok ? "ok   " : "FAIL ") + what);
            if (!ok) failed = true;
        }

        IEnumerator LaunchYard(string craft)
        {
            var manifest = VesselCrewManifest.FromConfigNode(ConfigNode.Load(craft));
            ProtoCrewMember engineer = null;
            foreach (var c in HighLogic.CurrentGame.CrewRoster.Crew)
                if (c.trait == "Engineer" && c.rosterStatus == ProtoCrewMember.RosterStatus.Available) { engineer = c; break; }
            if (engineer == null)
            {
                engineer = HighLogic.CurrentGame.CrewRoster.GetNewKerbal(ProtoCrewMember.KerbalType.Crew);
                KerbalRoster.SetExperienceTrait(engineer, "Engineer");
                L("hired engineer " + engineer.name + " (" + engineer.trait + ")");
            }
            var pcm = manifest.GetCrewableParts()[0];
            foreach (var c in pcm.GetPartCrew()) if (c != null) pcm.RemoveCrew(c.name);
            pcm.AddCrewToSeat(engineer, 0);
            FlightDriver.StartWithNewLaunch(craft, "Squad/Flags/default", "LaunchPad", manifest);
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
            yield return Wait(8, "settle");
            foreach (var p in FlightGlobals.ActiveVessel.parts)
                if (p.Resources.Contains("Ore")) p.Resources["Ore"].amount = p.Resources["Ore"].maxAmount;
            var intro = FindObjectOfType<ScenarioNewGameIntro>();
            if (intro != null) intro.editorComplete = true;
            L("yard '" + FlightGlobals.ActiveVessel.vesselName + "' " + FlightGlobals.ActiveVessel.situation + " crew "
                + string.Join(", ", FlightGlobals.ActiveVessel.GetVesselCrew().ConvertAll(c => c.name + "/" + c.trait).ToArray()));
        }

        static void LogMemory(string label)
        {
            L("memory at " + label + ": managed " + (GC.GetTotalMemory(false) >> 20) + " MB, unity allocated "
                + (UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() >> 20) + " MB reserved "
                + (UnityEngine.Profiling.Profiler.GetTotalReservedMemoryLong() >> 20) + " MB, time " + DateTime.Now.ToString("HH:mm:ss"));
        }

        void HideUI(bool hide)
        {
            if (hide) GameEvents.onHideUI.Fire(); else GameEvents.onShowUI.Fire();
        }

        Vector3 camLocalPos; Quaternion camLocalRot; float camFov, camNear;

        /// <summary>Flight screenshot from the current camera; remembers the camera pose in the port frame for the design shot.</summary>
        IEnumerator FlightShot(string name)
        {
            var port = Port();
            if (port.AreaShown) port.HideBuildArea();
            yield return Wait(2.5f, "camera settle");
            var cam = FlightCamera.fetch.mainCamera;
            port.GetFrame(out var fp, out var fr);
            camLocalPos = Quaternion.Inverse(fr) * (cam.transform.position - fp);
            camLocalRot = Quaternion.Inverse(fr) * cam.transform.rotation;
            camFov = cam.fieldOfView;
            camNear = cam.nearClipPlane;
            L(name + ": flight camera in port frame pos " + camLocalPos + " rot " + camLocalRot.eulerAngles + " fov " + camFov
                + "; sun " + (Sun.Instance != null ? Sun.Instance.sunLight.intensity.ToString("F2") + " dir " + Sun.Instance.sunLight.transform.forward : "none")
                + "; situation " + port.vessel.situation + " alt " + port.vessel.altitude.ToString("F0") + "; " + SunInfo(port.vessel, out _, out _));
            HideUI(true);
            yield return null; yield return null;
            Shot(name);
            shotBefore = name;
            yield return Wait(1, "screenshot");
            HideUI(false);
        }

        /// <summary>Flight camera stack and global render state, for the before/after regression check.</summary>
        static string FlightRenderState()
        {
            var cams = new List<Camera>();
            if (ScaledCamera.Instance != null) { cams.Add(ScaledCamera.Instance.galaxyCamera); cams.Add(ScaledCamera.Instance.cam); }
            if (FlightCamera.fetch != null) cams.AddRange(FlightCamera.fetch.cameras);
            var sb = new StringBuilder();
            foreach (var c in cams)
                if (c != null)
                    sb.Append(c.name).Append(" clear ").Append(c.clearFlags).Append(" mask 0x").Append(c.cullingMask.ToString("X")).Append(" en ").Append(c.enabled)
                      .Append(" depth ").Append(c.depth).Append(" target ").Append(c.targetTexture != null ? c.targetTexture.name : "none").Append(" fov ").Append(c.fieldOfView.ToString("F1"))
                      .Append(" clip ").Append(c.nearClipPlane.ToString("G4")).Append("..").Append(c.farClipPlane.ToString("G4")).Append(" aspect ").Append(c.aspect.ToString("F3"))
                      .Append(" proj ").Append(c.projectionMatrix.m00.ToString("F3")).Append(",").Append(c.projectionMatrix.m11.ToString("F3")).Append(",").Append(c.projectionMatrix.m02.ToString("F3")).Append("; ");
            sb.Append("ambient ").Append(RenderSettings.ambientMode).Append(' ').Append(RenderSettings.ambientLight).Append(' ').Append(RenderSettings.ambientIntensity.ToString("F2"))
              .Append(" fog ").Append(RenderSettings.fog).Append(" refl ").Append(RenderSettings.defaultReflectionMode).Append(' ').Append(RenderSettings.customReflection != null ? RenderSettings.customReflection.name : "none")
              .Append(" skybox ").Append(RenderSettings.skybox != null ? RenderSettings.skybox.name : "none")
              .Append(" shadows ").Append(QualitySettings.shadowDistance.ToString("F0")).Append('/').Append(QualitySettings.shadowCascades)
              .Append(" boost ").Append(Shader.GetGlobalFloat("_SpecularAmbientBoostDiffuse").ToString("F2")).Append('/').Append(Shader.GetGlobalFloat("_SpecularAmbientBoostEmissive").ToString("F2"));
            return sb.ToString();
        }

        string stateBefore;
        FlightCamera.Modes camModeBefore;
        string shotBefore;

        IEnumerator EnterDesign(string tag)
        {
            stateBefore = FlightRenderState();
            camModeBefore = FlightCamera.fetch.mode;
            L(tag + ": flight render state before: " + stateBefore);
            var port = Port();
            yield return Wait(1.5f, "port event refresh");
            if (!port.Events["DesignCraftHere"].active) { Check(false, tag + ": Design craft here offered"); throw new Exception("Design craft here is not offered"); }
            LogMemory(tag + " before design");
            DesignView.EnterEditorSceneRoundTrip(port);
            yield return WaitContext();
            var ctx = ConstructionContext.Current;
            if (ctx == null) throw new Exception("no construction context");
            var snap = ctx.Snapshot;
            Check(snap != null, tag + ": snapshot taken");
            if (snap != null) L(tag + ": snapshot " + snap.Describe());
            yield return WaitScene(GameScenes.EDITOR);
            float t = Time.realtimeSinceStartup;
            while (ShipyardEditor.Instance == null || !ShipyardEditor.Instance.Ready)
            {
                if (Time.realtimeSinceStartup - t > 90) throw new TimeoutException("design view never became ready");
                yield return new WaitForSeconds(1);
                L("waiting for the design view...");
            }
            foreach (var sc in FindObjectsOfType<ScenarioNewGameIntro>()) Destroy(sc);
            foreach (var d in FindObjectsOfType<PopupDialog>()) Destroy(d.gameObject);
            yield return Wait(3, "editor settle");
            RemoveLeftoverLocks();
            LogMemory(tag + " in design");
            CheckNoBuilding(tag);
            var ed = ShipyardEditor.Instance;
            Check(ed.Scene != null, tag + ": design scene shown");
        }

        /// <summary>Lists every input lock with its control mask; removes the intro tutorial's leftovers, keeps the editor's own.</summary>
        void RemoveLeftoverLocks()
        {
            var g = HighLogic.CurrentGame?.Parameters?.Editor;
            L("game parameters: Editor.CanLaunch " + (g != null ? g.CanLaunch.ToString() : "?") + " CanLoad " + (g != null ? g.CanLoad.ToString() : "?")
                + " CanStartNew " + (g != null ? g.CanStartNew.ToString() : "?") + " mode " + HighLogic.CurrentGame?.Mode);
            foreach (var key in new List<string>(InputLockManager.lockStack.Keys))
            {
                ulong mask = InputLockManager.lockStack[key];
                bool launch = (mask & (ulong)ControlTypes.EDITOR_LAUNCH) != 0;
                L("input lock '" + key + "' mask 0x" + mask.ToString("X") + (launch ? " (includes EDITOR_LAUNCH)" : ""));
                if (key == ShipyardEditor.LockId || key == "EditorDriver_GameParameters") continue;
                L("removing leftover input lock '" + key + "'");
                InputLockManager.RemoveControlLock(key);
            }
        }

        /// <summary>Design view screenshot from the flight shot's camera pose (editor camera script paused), without UI.</summary>
        IEnumerator DesignShot(string name, bool withUi = true)
        {
            var ed = ShipyardEditor.Instance;
            var el = EditorLogic.fetch;
            var cam = el.editorCamera;
            var vab = cam.GetComponent<VABCamera>();
            var sph = cam.GetComponent<SPHCamera>();
            bool vabOn = vab != null && vab.enabled, sphOn = sph != null && sph.enabled;
            if (vab != null) vab.enabled = false;
            if (sph != null) sph.enabled = false;
            float fov = cam.fieldOfView, near = cam.nearClipPlane;
            var rect = cam.rect;
            L(name + ": editor camera rect " + rect + " projection m02 " + cam.projectionMatrix.m02 + " m12 " + cam.projectionMatrix.m12);
            // The editor shifts its view right of the part list; the flight shot is centred.
            cam.rect = new Rect(0, 0, 1, 1);
            var off = cam.GetComponent<CameraOffCenter>();
            bool offOn = off != null && off.enabled;
            if (off != null) off.enabled = false;
            cam.ResetProjectionMatrix();
            cam.transform.SetPositionAndRotation(ed.FrameWorldPosition + ed.FrameWorldRotation * camLocalPos, ed.FrameWorldRotation * camLocalRot);
            cam.fieldOfView = camFov;
            cam.nearClipPlane = camNear;
            ed.SetAreaVisible(false);
            HideUI(true);
            yield return null; yield return null; yield return null;
            L(name + ": editor camera " + cam.transform.position + " rot " + cam.transform.rotation.eulerAngles + " fov " + cam.fieldOfView);
            Shot(name);
            yield return Wait(1, "screenshot");
            HideUI(false);
            ed.SetAreaVisible(true);
            if (withUi)
            {
                yield return null; yield return null;
                Shot(name + "-ui");
                yield return Wait(1, "screenshot");
            }
            cam.fieldOfView = fov;
            cam.nearClipPlane = near;
            cam.rect = rect;
            if (off != null) off.enabled = offOn;
            if (vab != null) vab.enabled = vabOn;
            if (sph != null) sph.enabled = sphOn;
        }

        /// <summary>Orbits the editor camera for 40 frames and screenshots mid-motion: every frame must be fully cleared (no trails).</summary>
        IEnumerator MotionShot(string name)
        {
            var cam = EditorLogic.fetch.editorCamera;
            var ed = ShipyardEditor.Instance;
            var vab = cam.GetComponent<VABCamera>(); var sph = cam.GetComponent<SPHCamera>();
            bool vabOn = vab != null && vab.enabled, sphOn = sph != null && sph.enabled;
            if (vab != null) vab.enabled = false;
            if (sph != null) sph.enabled = false;
            var focus = ed.FrameWorldPosition;
            for (int i = 0; i < 40; i++)
            {
                var offset = Quaternion.Euler(0, 140f + i * 4f, 0) * new Vector3(0, 6f, -25f);
                cam.transform.position = focus + offset;
                cam.transform.LookAt(focus);
                if (i == 20) Shot(name);
                yield return null;
            }
            yield return Wait(1, "screenshot");
            if (vab != null) vab.enabled = vabOn;
            if (sph != null) sph.enabled = sphOn;
        }

        IEnumerator ExitDesign(string tag)
        {
            EditorLogic.fetch.exitBtn.onClick.Invoke();
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
            yield return Wait(4, "flight settle");
            Check(ConstructionContext.Current == null, tag + ": context cleared after Exit");
            FlightCamera.SetModeImmediate(camModeBefore);
            Cam(lastDist, lastPitch, lastHdg);
            yield return Wait(4, "camera settle");
            var after = FlightRenderState();
            L(tag + ": flight render state after: " + after);
            Check(after == stateBefore, tag + ": flight cameras and render settings identical after the design view");
            if (shotBefore != null)
            {
                var port = Port();
                if (port.AreaShown) port.HideBuildArea();
                HideUI(true);
                yield return null; yield return null;
                Shot(shotBefore + "-after");
                yield return Wait(1, "screenshot");
                HideUI(false);
            }
            LogMemory(tag + " back in flight");
        }

        IEnumerator M4(string yardCraft, string orbitalYardCraft, string groundCraft)
        {
            // ---- port menu on an uncrewed craft (no command part: the stock entries need control, ours must not) ----
            Step("M4 uncrewed launch");
            FlightDriver.StartWithNewLaunch(groundCraft, "Squad/Flags/default", "LaunchPad", new VesselCrewManifest());
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
            yield return Wait(8, "settle");
            yield return PortMenuCheck(false);

            // ---- landed, VAB style ----
            Step("M4 landed launch");
            yield return LaunchYard(yardCraft);
            var v = FlightGlobals.ActiveVessel;
            yield return PortMenuCheck(true);
            if (Flag("shipyard-dev-paw-only")) { L("paw only: rest of M4 skipped"); yield break; }
            if (!Flag("shipyard-dev-nomarkers"))
            {
                SpawnPlacedMarker(v, 12, 20);
                SpawnPlacedMarker(v, 40, 200);
                yield return Wait(8, "placed markers");
            }
            Step("M4 landed pair");
            yield return WarpToDay(FlightGlobals.ActiveVessel);
            Cam(30, 0.25f, 0.9f);
            yield return FlightShot("m4-landed-flight");
            if (Flag("shipyard-dev-shadow-diag")) yield return ShadowDiag("m4-landed-flight");
            yield return EnterDesign("landed");
            var snap = ConstructionContext.Current.Snapshot;
            if (snap != null)
            {
                Check(snap.CraftRenderers > 0, "landed: construction craft copied (" + snap.CraftRenderers + " renderers)");
                Check(snap.TerrainQuads > 0, "landed: terrain quads copied (" + snap.TerrainQuads + ")");
                Check(snap.VesselCount >= (Flag("shipyard-dev-nomarkers") ? 0 : 2), "landed: nearby vessels copied (" + snap.VesselCount + ")");
                Check(snap.SkyFaces[0] != null, "landed: sky captured");
                snap.TextureCheck(out int slots, out int dead, out int texCount);
                Check(slots > 0 && dead == 0, "landed: snapshot material textures alive in the design view (" + slots + " slots, " + texCount + " textures, " + dead + " destroyed)");
            }
            yield return DesignShot("m4-landed-design");
            yield return MotionShot("m4-landed-design-motion");

            bool quick = Flag("shipyard-dev-quick");
            if (quick)
            {
                yield return ExitDesign("landed");
                if (Flag("shipyard-dev-landed-only")) { L("landed only: rest of M4 skipped"); yield break; }
                L("quick: overlap and SPH trips skipped");
                goto night;
            }
            // Overlap warning (PLAN §7.2): a part pushed into the construction craft warns but doesn't block.
            Step("M4 overlap");
            var ed = ShipyardEditor.Instance;
            var el = EditorLogic.fetch;
            var root = EditorLogic.RootPart;
            var inside = AttachStack(root, "fuelTankSmallFlat", "top");
            yield return Wait(1.5f, "area check");
            ed.Check();
            Check(ed.OverlapParts.Count == 0, "overlap: a part attached normally to the port does not warn (overlap " + ed.OverlapParts.Count + ")");
            var into = AttachStack(inside, "fuelTankSmallFlat", "top");
            var down = -(ed.FrameWorldRotation * Vector3.up);
            into.transform.position = ed.FrameWorldPosition + down * 0.9f + ed.FrameWorldRotation * Vector3.right * 1.0f;
            into.attPos0 = into.transform.localPosition;
            yield return Wait(1.5f, "area check");
            ed.Check();
            var toWorld = Matrix4x4.TRS(ed.FrameWorldPosition, ed.FrameWorldRotation, Vector3.one);
            foreach (var b in ed.Context.Snapshot.CraftBoxes) { var w = b.Transformed(toWorld); L("craft box centre " + w.Center + " half " + w.A0.magnitude.ToString("F2") + "," + w.A1.magnitude.ToString("F2") + "," + w.A2.magnitude.ToString("F2")); }
            foreach (var b in ShipyardEditor.PartBoxes(into)) L("pushed part box centre " + b.Center + " half " + b.A0.magnitude.ToString("F2") + "," + b.A1.magnitude.ToString("F2") + "," + b.A2.magnitude.ToString("F2"));
            L("pushed part at " + into.transform.position + " colliders " + into.GetComponentsInChildren<Collider>(true).Length);
            Check(ed.OverlapParts.Contains(into), "overlap: a part pushed into the craft warns (overlap [" + string.Join(", ", ed.OverlapParts.ConvertAll(p => p.partInfo.name).ToArray()) + "], outside " + ed.OutsideParts.Count + ")");
            Check(!ed.OutsideParts.Contains(into) ? ed.CanBegin : true, "overlap: the warning alone does not block Begin (canBegin " + ed.CanBegin + ", reasons [" + string.Join(" | ", ed.BlockReasons.ToArray()) + "])");
            yield return DesignShot("m4-overlap-warning");
            yield return ExitDesign("landed");

            // ---- landed, SPH style ----
            Step("M4 SPH trip");
            yield return WarpToDay(FlightGlobals.ActiveVessel);
            var port = Port();
            port.designInSPH = true;
            port.UpdateEvents();
            Cam(30, 0.25f, 0.9f);
            yield return FlightShot("m4-sph-flight");
            yield return EnterDesign("sph");
            Check(EditorDriver.editorFacility == EditorFacility.SPH, "sph: editor facility " + EditorDriver.editorFacility);
            yield return DesignShot("m4-sph-design");
            yield return ExitDesign("sph");
            port = Port();
            port.designInSPH = false;
            port.UpdateEvents();

            // ---- landed at night: work lamp (deliberate night case) ----
            night:
            Step("M4 night");
            yield return WarpToNight();
            Cam(30, 0.25f, 0.9f);
            yield return FlightShot("m4-night-flight");
            yield return EnterDesign("night");
            ed = ShipyardEditor.Instance;
            Check(!ed.Scene.WorkLampOn, "night: work lamp off by default");
            yield return DesignShot("m4-night-design", false);
            ed.Scene.WorkLampOn = true;
            yield return DesignShot("m4-night-design-lamp");
            Check(ed.Scene.WorkLampOn, "night: work lamp toggled on");
            ed.Scene.WorkLampOn = false;
            yield return ExitDesign("night");

            // ---- orbiting ----
            Step("M4 orbital launch");
            yield return LaunchYard(orbitalYardCraft);
            var home = FlightGlobals.GetHomeBody();
            FlightGlobals.fetch.SetShipOrbit(FlightGlobals.Bodies.IndexOf(home), 0, home.Radius + 100000, 0, 0, 0, 0, 0);
            yield return Wait(12, "orbit settle");
            v = FlightGlobals.ActiveVessel;
            L("orbital yard situation " + v.situation + " altitude " + v.altitude.ToString("F0"));
            yield return WarpToDay(v);
            FlightCamera.SetModeImmediate(FlightCamera.Modes.LOCKED);
            Cam(28, 0.2f, 0.7f);
            yield return FlightShot("m4-orbit-flight");
            yield return EnterDesign("orbit");
            snap = ConstructionContext.Current?.Snapshot ?? ShipyardEditor.Instance.Context.Snapshot;
            if (snap != null) Check(snap.CraftRenderers > 0 && snap.TerrainQuads == 0, "orbit: craft copied, no terrain (" + snap.CraftRenderers + " renderers, " + snap.TerrainQuads + " quads)");
            yield return DesignShot("m4-orbit-design");
            yield return ExitDesign("orbit");
            L("M4 results:\n  " + string.Join("\n  ", m4Results.ToArray()));
        }

        bool IsNight(Vessel v)
        {
            var up = (v.transform.position - v.mainBody.position).normalized;
            var toSun = (Sun.Instance.sun.position - v.mainBody.position).normalized;
            return Vector3d.Dot(up, toSun) < -0.35;
        }

        IEnumerator WarpToNight()
        {
            var v = FlightGlobals.ActiveVessel;
            for (int i = 0; i < 8 && !IsNight(v); i++)
            {
                double target = Planetarium.GetUniversalTime() + v.mainBody.rotationPeriod / 8;
                TimeWarp.fetch.WarpTo(target);
                float t = Time.realtimeSinceStartup;
                while (Planetarium.GetUniversalTime() < target - 1 || TimeWarp.CurrentRate > 1f)
                {
                    if (Time.realtimeSinceStartup - t > 120) throw new TimeoutException("warp");
                    yield return new WaitForSeconds(1);
                    L("  warping to night (rate " + TimeWarp.CurrentRate + ")");
                }
                yield return Wait(3, "after warp");
                v = FlightGlobals.ActiveVessel;
            }
            L("night: " + IsNight(v));
            yield return Wait(15, "settle after warp (physics easing)");
        }

        /// <summary>Sun as seen from the vessel: elevation above the local horizon, and the first body blocking the line to the sun (with its margin in degrees).</summary>
        static string SunInfo(Vessel v, out bool visible, out double elevation) => SunInfo(v, out visible, out elevation, out _);

        static string SunInfo(Vessel v, out bool visible, out double elevation, out double clearance)
        {
            Vector3d pos = v.GetWorldPos3D();
            Vector3d sun = Sun.Instance.sun.position;
            Vector3d toSun = (sun - pos).normalized;
            Vector3d up = (pos - v.mainBody.position).normalized;
            elevation = Math.Asin(Math.Max(-1, Math.Min(1, Vector3d.Dot(up, toSun)))) * 180 / Math.PI;
            string occluder = "none";
            double minMargin = double.MaxValue;
            visible = true;
            foreach (var b in FlightGlobals.Bodies)
            {
                if (b == null || b == Sun.Instance.sun) continue;
                Vector3d toB = b.position - pos;
                double along = Vector3d.Dot(toB, toSun);
                if (along <= 0 || along > (sun - pos).magnitude) continue;
                double dist = toB.magnitude;
                // Angle between the sun direction and the body centre, minus the body's angular radius.
                double ang = Math.Acos(Math.Max(-1, Math.Min(1, along / dist))) * 180 / Math.PI;
                double rad = Math.Asin(Math.Min(1, b.Radius / dist)) * 180 / Math.PI;
                double margin = ang - rad;
                if (margin < minMargin) { minMargin = margin; occluder = b.bodyName + " margin " + margin.ToString("F1") + " deg"; }
                if (margin < 0) visible = false;
            }
            clearance = minMargin;
            return "sun visible: " + (visible ? "yes" : "no") + ", elevation " + elevation.ToString("F1") + " deg, occluder " + (visible ? "none (closest " + occluder + ")" : occluder);
        }

        /// <summary>Daylight for a comparison pair: the sun clearly visible (not occluded, at least 3 deg clear of any body's limb) and, landed, at least 30 deg high. Warps on rails until it is.</summary>
        IEnumerator WarpToDay(Vessel v)
        {
            bool landed = v.LandedOrSplashed;
            for (int i = 0; i < 40; i++)
            {
                var info = SunInfo(v, out bool vis, out double el, out double clearance);
                // At least 3 deg clear of every body's limb (not in or near an eclipse).
                bool clear = vis && clearance >= 3;
                bool ok = clear && el >= 30;   // orbit: well inside the sunlit half, so it stays lit for the whole pair
                if (ok)
                {
                    // Clouds count too: the port must not be in a cloud's shadow (EVE), measured with the snapshot's probe.
                    float cloudVis = float.NaN; string how = "";
                    yield return SceneSnapshot.MeasureSunVisibility(Port(), (x, d) => { cloudVis = x; how = d; });
                    info += ", cloud/shadow sun visibility at the port " + cloudVis.ToString("F2") + " (" + how + ")";
                    if (!(cloudVis >= 0.8f)) ok = false;
                }
                L("daylight check: " + info + (ok ? " -> ok" : " -> warping"));
                if (ok) yield break;
                double step = landed ? (clear && el >= 30 ? 600 : v.mainBody.rotationPeriod / 24) : v.orbit.period / 12;
                double target = Planetarium.GetUniversalTime() + step;
                TimeWarp.fetch.WarpTo(target);
                float t = Time.realtimeSinceStartup;
                while (Planetarium.GetUniversalTime() < target - 1 || TimeWarp.CurrentRate > 1f)
                {
                    if (Time.realtimeSinceStartup - t > 120) throw new TimeoutException("warp");
                    yield return new WaitForSeconds(1);
                    L("  warping to daylight (rate " + TimeWarp.CurrentRate + ")");
                }
                yield return Wait(landed ? 10 : 3, "after warp");
                v = FlightGlobals.ActiveVessel;
            }
            throw new Exception("no clear daylight found");
        }

        // ---- M2: build area in flight ----

        IEnumerator M2(string orbitalCraft, string groundCraft)
        {
            // ---- orbital ----
            Step("orbital launch");
            FlightDriver.StartWithNewLaunch(orbitalCraft, "Squad/Flags/default", "LaunchPad", new VesselCrewManifest());
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
            yield return new WaitForSeconds(8);
            var port = Port();
            if (port == null) { L("no ModuleShipyardPort on the active vessel"); failed = true; yield break; }
            L("port free: " + port.IsPortFree(out var why) + (why != null ? " (" + why + ")" : ""));

            // Orbital markers while landed: expect the wrong-type problem.
            port.ShowBuildArea();
            Cam(25, 0.3f, 0.6f);
            yield return new WaitForSeconds(3);
            LogReport("orbital craft on the pad");
            Shot("0-orbital-markers-landed-wrong-type");
            yield return new WaitForSeconds(2);

            var home = FlightGlobals.GetHomeBody();
            Step("set orbit"); L("setting orbit: 100 km around " + home.bodyName);
            FlightGlobals.fetch.SetShipOrbit(FlightGlobals.Bodies.IndexOf(home), 0, home.Radius + 100000, 0, 0, 0, 0, 0);
            yield return new WaitForSeconds(12);
            L("situation " + FlightGlobals.ActiveVessel.situation + " altitude " + FlightGlobals.ActiveVessel.altitude.ToString("F0"));
            if (!port.AreaShown) port.ShowBuildArea();
            // Locked mode: pitch and heading relative to the vessel, so the hull is seen from the side.
            FlightCamera.SetModeImmediate(FlightCamera.Modes.LOCKED);
            Cam(26, 0.25f, 0.6f);
            yield return new WaitForSeconds(3);
            LogReport("orbital craft in orbit");
            Shot("1-orbital-hull");
            Cam(26, -0.35f, 2.2f);
            yield return new WaitForSeconds(2);
            Shot("1b-orbital-hull-other-angle");
            yield return new WaitForSeconds(2);

            // ---- ground ----
            Step("ground launch");
            FlightDriver.StartWithNewLaunch(groundCraft, "Squad/Flags/default", "LaunchPad", new VesselCrewManifest());
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
            yield return new WaitForSeconds(10);
            var v = FlightGlobals.ActiveVessel;
            L("ground craft situation " + v.situation);
            Step("spawn placed markers");
            SpawnPlacedMarker(v, 11, 10);
            SpawnPlacedMarker(v, 10, 100);
            SpawnPlacedMarker(v, 400, 60);   // out of range: must not count
            yield return new WaitForSeconds(8);
            foreach (var pv in FlightGlobals.VesselsLoaded)
                if (pv != v) L($"loaded vessel '{pv.vesselName}' {pv.situation} landed={pv.Landed} parts={pv.parts.Count} distance {Vector3.Distance(pv.transform.position, v.transform.position):F1} m placedMarker={BuildAreaCollector.IsPlacedGroundMarker(pv)}");
            Step("ground show");
            port = Port();
            port.ShowBuildArea();
            Cam(55, 0.55f, 0.9f);
            yield return new WaitForSeconds(3);
            LogReport("ground craft with placed markers");
            Shot("2-ground-prism");
            Cam(70, 1.3f, 2.5f);
            yield return new WaitForSeconds(2);
            Shot("2b-ground-prism-from-above");
            yield return new WaitForSeconds(2);
            port.HideBuildArea();
            yield return new WaitForSeconds(1);
            L("area shown after hide: " + port.AreaShown);
            if (port.AreaShown) failed = true;
        }

        // ---- M3: design view round trips ----

        int roundTrips, roundTripsOk;
        readonly List<string> sceneryLoads = new List<string>();

        void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            L("scene loaded: '" + scene.name + "' mode " + mode);
            if (scene.name == "VABscenery" || scene.name == "SPHscenery")
            {
                sceneryLoads.Add(scene.name);
                L("CHECK-FAILED: building scenery scene '" + scene.name + "' was loaded");
                failed = true;
            }
        }

        IEnumerator M3(string yardCraft)
        {
            Step("M3 launch construction craft");
            yield return LaunchYard(yardCraft);
            var v = FlightGlobals.ActiveVessel;
            Step("M3 fill Ore");
            foreach (var p in v.parts)
                if (p.Resources.Contains("Ore")) { p.Resources["Ore"].amount = p.Resources["Ore"].maxAmount; L("Ore set to " + p.Resources["Ore"].amount + " in " + p.partInfo.name); }
            L("construction craft '" + v.vesselName + "' persistentId " + v.persistentId + " situation " + v.situation + " crew "
                + string.Join(", ", v.GetVesselCrew().ConvertAll(c => c.name + "/" + c.trait).ToArray()));
            uint vesselId = v.persistentId;
            var intro = FindObjectOfType<ScenarioNewGameIntro>();
            if (intro != null) { intro.editorComplete = true; L("new-game intro: editor part marked complete"); }

            for (int trip = 1; trip <= 6; trip++)
            {
                bool begin = trip == 6;
                bool attachTest = trip == 1 || begin;
                string tag = "trip " + trip + (begin ? " (Begin)" : " (Exit)");
                Step(tag + ": design craft here");
                var port = Port();
                if (port == null) throw new Exception("no build port on the active vessel");
                yield return Wait(2, "port event refresh");
                bool evt = port.Events["DesignCraftHere"].active;
                L(tag + ": Design craft here event active=" + evt + ", pre-check problems: [" + string.Join(" | ", DesignView.PreChecks(port, out _).ToArray()) + "]");
                if (!evt) { failed = true; throw new Exception("Design craft here is not offered"); }
                if (trip == 1)
                {
                    port.ShowBuildArea();
                    Cam(22, 0.35f, 0.8f);
                    yield return Wait(2, "show area");
                    Shot("m3-0-flight-construction-craft");
                    yield return Wait(1, "screenshot");
                    port.HideBuildArea();
                }
                DesignView.EnterEditorSceneRoundTrip(port);
                yield return WaitContext();
                var ctx = ConstructionContext.Current;
                if (ctx == null) throw new Exception("no construction context after Design craft here");
                L(tag + ": context " + ctx.Describe());
                yield return WaitScene(GameScenes.EDITOR);
                float t = Time.realtimeSinceStartup;
                while (ShipyardEditor.Instance == null || !ShipyardEditor.Instance.Ready)
                {
                    if (Time.realtimeSinceStartup - t > 90) throw new TimeoutException("design view never became ready");
                    L("waiting for the design view...");
                    yield return new WaitForSeconds(1);
                }
                // First editor visit of a new game shows the stock VAB intro; close it for the screenshots.
                foreach (var sc in FindObjectsOfType<ScenarioNewGameIntro>()) { L("removing new-game intro tutorial"); Destroy(sc); }
                foreach (var d in FindObjectsOfType<PopupDialog>()) { L("closing dialog '" + d.name + "'"); Destroy(d.gameObject); }
                yield return Wait(3, "editor settle");
                // The intro tutorial leaves its input locks behind when removed this way; drop everything but the design view's lock.
                RemoveLeftoverLocks();
                yield return null;
                var ed = ShipyardEditor.Instance;
                var el = EditorLogic.fetch;
                var root = EditorLogic.RootPart;
                L(tag + ": editor facility " + EditorDriver.editorFacility + ", root " + root.partInfo.name + " at " + root.transform.position + " rot " + root.transform.rotation.eulerAngles
                    + ", ship parts " + el.ship.parts.Count + ", canBegin " + ed.CanBegin + ", launch interactable " + el.launchBtn.interactable);
                CheckNoBuilding(tag);
                if (root.partInfo.name != ctx.PortPartName) { L(tag + ": CHECK-FAILED root is " + root.partInfo.name + ", expected " + ctx.PortPartName); failed = true; }
                if (el.launchBtn.interactable) { L(tag + ": CHECK-FAILED Begin enabled with only the root"); failed = true; }
                if (trip == 1) Shot("m3-1-editor-proxy-root-only");

                // Root lock: the editor refuses to delete the root.
                if (trip == 1)
                {
                    EditorLogic.DeletePart(root);
                    yield return null;
                    bool alive = EditorLogic.RootPart == root && root != null && el.ship.parts.Contains(root);
                    L(tag + ": root survives a delete attempt: " + alive);
                    if (!alive) { failed = true; throw new Exception("root lock failed"); }
                }

                if (attachTest)
                {
                    Step(tag + ": attach a part inside the area");
                    var inside = AttachStack(root, "fuelTankSmallFlat", "top");
                    yield return Wait(1.5f, "area check");
                    ed.Check();
                    L(tag + ": inside part at " + inside.transform.position + ": outside=" + ed.OutsideParts.Count + " canBegin " + ed.CanBegin
                        + " launch interactable " + el.launchBtn.interactable + " reasons [" + string.Join(" | ", ed.BlockReasons.ToArray()) + "]");
                    if (!ed.CanBegin || !el.launchBtn.interactable) { L(tag + ": CHECK-FAILED Begin should be enabled with only an inside part"); failed = true; }
                    if (trip == 1) { Shot("m3-2-inside-part-begin-enabled"); yield return Wait(1, "screenshot"); }

                    if (!begin)
                    {
                        Step(tag + ": attach a part outside the area");
                        var outside = AttachStack(inside, "fuelTankSmallFlat", "top");
                        var side = Vector3.ProjectOnPlane(-el.editorCamera.transform.right, Vector3.up).normalized;
                        outside.transform.position += side * 7f;
                        outside.attPos0 = outside.transform.localPosition;   // like the offset gizmo, outside the prism (circumradius 4.5 m)
                        yield return Wait(1.5f, "area check");
                        ed.Check();
                        bool red = ed.OutsideParts.Contains(outside) && !ed.OutsideParts.Contains(inside);
                        L(tag + ": outside part at " + outside.transform.position + ": outside list [" + string.Join(", ", ed.OutsideParts.ConvertAll(p => p.partInfo.name + "@" + p.transform.position).ToArray())
                            + "] highlight " + outside.HighlightActive + " canBegin " + ed.CanBegin + " launch interactable " + el.launchBtn.interactable
                            + " reasons [" + string.Join(" | ", ed.BlockReasons.ToArray()) + "]");
                        if (!red || ed.CanBegin || el.launchBtn.interactable) { L(tag + ": CHECK-FAILED outside part must be red and block Begin"); failed = true; }
                        // Pressing the (disabled) Begin must not leave the editor.
                        ed.BeginConstruction();
                        yield return Wait(1, "begin refused");
                        L(tag + ": still in editor after refused Begin: " + (HighLogic.LoadedScene == GameScenes.EDITOR));
                        yield return Wait(2, "camera move");
                        L(tag + ": at screenshot: outside part at " + outside.transform.position + " visible renderers " + Array.FindAll(outside.GetComponentsInChildren<Renderer>(), r => r.isVisible).Length + ", camera " + el.editorCamera.transform.position + " fwd " + el.editorCamera.transform.forward
                            + " rends [" + string.Join("; ", Array.ConvertAll(outside.GetComponentsInChildren<Renderer>(true), r => r.name + " L" + r.gameObject.layer + " en " + r.enabled + " act " + r.gameObject.activeInHierarchy + " c " + r.bounds.center + " vp " + el.editorCamera.WorldToViewportPoint(r.bounds.center))) + "]");
                        Shot("m3-3-outside-part-red-begin-disabled");
                        yield return Wait(1, "screenshot");
                        ed.enabled = false; outside.SetHighlightDefault(); outside.SetHighlight(false, false);
                        yield return Wait(1, "diag");
                        Shot("diag-no-highlight");
                        yield return Wait(1, "screenshot");
                        ed.enabled = true;

                        Step(tag + ": remove the outside part");
                        RemovePart(outside);
                        yield return Wait(1.5f, "area check");
                        ed.Check();
                        L(tag + ": after removal: outside=" + ed.OutsideParts.Count + " parts " + el.ship.parts.Count + " canBegin " + ed.CanBegin + " launch interactable " + el.launchBtn.interactable);
                        if (!ed.CanBegin || !el.launchBtn.interactable) { L(tag + ": CHECK-FAILED Begin should be enabled again"); failed = true; }
                        Shot("m3-4-outside-removed-begin-enabled");
                    }
                    else Shot("m3-5-begin-trip-before-begin");
                }

                yield return Wait(1.5f, "last screenshot");
                Step(tag + (begin ? ": press Begin construction" : ": press Exit"));
                if (begin) el.launchBtn.onClick.Invoke();
                else el.exitBtn.onClick.Invoke();
                yield return WaitScene(GameScenes.FLIGHT);
                yield return WaitVessel();
                yield return Wait(3, "flight settle");
                var av = FlightGlobals.ActiveVessel;
                bool same = av.persistentId == ctx.VesselPersistentId && av.persistentId == vesselId;
                roundTrips++;
                if (same) roundTripsOk++;
                L(tag + ": back in flight: active vessel '" + av.vesselName + "' persistentId " + av.persistentId + " vs context " + ctx.VesselPersistentId
                    + " -> " + (same ? "SAME" : "DIFFERENT") + "; context now " + (ConstructionContext.Current == null ? "cleared" : "STILL SET")
                    + "; round trips ok " + roundTripsOk + "/" + roundTrips);
                if (!same || ConstructionContext.Current != null) failed = true;
                if (begin)
                {
                    var sc = ShipyardScenario.Instance;
                    var job = sc?.JobForPort(ctx.PortPartPersistentId);
                    L(tag + ": scenario jobs " + (sc == null ? "no scenario" : sc.Jobs.Count.ToString()) + "; job for port: " + (job == null ? "none" : job.Describe()));
                    if (job == null || job.State != JobState.Pending || job.VesselPersistentId != vesselId || job.PartCount != 1) { L(tag + ": CHECK-FAILED no matching Pending job"); failed = true; }
                    yield return Wait(2, "port event refresh");
                    var port2 = Port();
                    L(tag + ": Design craft here offered after Begin: " + port2.Events["DesignCraftHere"].active + " (expected False: the port has a job)");
                    if (port2.Events["DesignCraftHere"].active) failed = true;
                    Shot("m3-6-flight-after-begin");
                }
            }
            L("M3 result: " + roundTripsOk + "/" + roundTrips + " round trips returned to the same vessel; scenery scene loads: " + sceneryLoads.Count);
        }

        void CheckNoBuilding(string tag)
        {
            var names = new List<string>();
            for (int i = 0; i < SceneManager.sceneCount; i++) names.Add(SceneManager.GetSceneAt(i).name);
            var standIn = GameObject.Find(EditorDriver.editorFacility == EditorFacility.SPH ? "SPHscenery" : "VABscenery");
            int standInRenderers = standIn != null ? standIn.GetComponentsInChildren<Renderer>(true).Length : -1;
            int standInColliders = standIn != null ? standIn.GetComponentsInChildren<Collider>(true).Length : -1;
            // Every renderer in the loaded scenes that isn't on a part, our build-area drawing or UI.
            var foreign = new List<string>();
            foreach (var r in FindObjectsOfType<Renderer>())
            {
                if (r.GetComponentInParent<Part>() != null) continue;
                if (r.gameObject.layer == 5 || r.GetType().Name == "ParticleSystemRenderer") continue;
                var top = r.transform.root.name;
                if (top.StartsWith("KSPShipyard") || top == "_UIMaster") continue;
                foreign.Add(top + "/" + r.name);
            }
            L(tag + ": scenes [" + string.Join(", ", names.ToArray()) + "], stand-in '" + (standIn != null ? standIn.name : "none") + "' renderers " + standInRenderers
                + " colliders " + standInColliders + ", non-part renderers " + foreign.Count + (foreign.Count > 0 ? ": " + string.Join(", ", foreign.GetRange(0, Math.Min(15, foreign.Count)).ToArray()) : ""));
            if (names.Contains("VABscenery") || names.Contains("SPHscenery") || standInRenderers != 0) { L(tag + ": CHECK-FAILED building present"); failed = true; }
        }

        static readonly BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        /// <summary>Spawns a part and attaches its bottom node to the parent's node, through EditorLogic's own attachPart.</summary>
        static Part AttachStack(Part parent, string partName, string parentNode)
        {
            var el = EditorLogic.fetch;
            var ap = PartLoader.getPartInfoByName(partName);
            var p = UnityEngine.Object.Instantiate(ap.partPrefab);
            p.gameObject.SetActive(true);
            p.name = ap.name;
            p.partInfo = ap;
            p.persistentId = FlightGlobals.CheckPartpersistentId(p.persistentId, p, false, true);
            p.InitializeModules();
            var pn = parent.FindAttachNode(parentNode);
            var cn = p.FindAttachNode("bottom");
            p.transform.rotation = parent.transform.rotation;
            p.transform.position = parent.transform.TransformPoint(pn.position) - p.transform.TransformVector(cn.position);
            var attType = typeof(EditorLogic).Assembly.GetType("Attachment");
            var att = Activator.CreateInstance(attType, true);
            attType.GetField("possible").SetValue(att, true);
            attType.GetField("mode").SetValue(att, AttachModes.STACK);
            attType.GetField("potentialParent").SetValue(att, parent);
            attType.GetField("caller").SetValue(att, p);
            attType.GetField("callerPartNode").SetValue(att, cn);
            attType.GetField("otherPartNode").SetValue(att, pn);
            attType.GetField("position").SetValue(att, p.transform.position);
            attType.GetField("rotation").SetValue(att, p.transform.rotation);
            typeof(EditorLogic).GetMethod("attachPart", Any).Invoke(el, new[] { p, att });
            p.gameObject.SetLayerRecursive(0, true, 2097152);
            GameEvents.onEditorPartEvent.Fire(ConstructionEventType.PartAttached, p);
            GameEvents.onEditorShipModified.Fire(el.ship);
            L("attached " + p.partInfo.name + " to " + parent.partInfo.name + " node " + parentNode + " at " + p.transform.position + "; ship parts " + el.ship.parts.Count);
            return p;
        }

        static void RemovePart(Part p)
        {
            var el = EditorLogic.fetch;
            typeof(EditorLogic).GetMethod("detachPart", Any).Invoke(el, new object[] { p });
            // deletePart directly: EditorLogic.DeletePart assumes a part held by the mouse.
            typeof(EditorLogic).GetMethod("deletePart", Any).Invoke(el, new object[] { p, false, true });
            GameEvents.onEditorPartEvent.Fire(ConstructionEventType.PartDeleted, p);
            GameEvents.onEditorShipModified.Fire(el.ship);
            L("removed " + p.name + "; ship parts " + el.ship.parts.Count);
        }

        /// <summary>Waits while logging a heartbeat each second (launch-test.sh stops on 90 s without log output).</summary>
        IEnumerator Wait(float seconds, string what)
        {
            float end = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < end)
            {
                // Realtime: the hosted editor keeps the game paused (timeScale 0), which would stall WaitForSeconds.
                yield return new WaitForSecondsRealtime(Math.Min(1f, end - Time.realtimeSinceStartup));
                if (Time.realtimeSinceStartup < end) L("  waiting: " + what);
            }
        }

        static ModuleShipyardPort Port() => FlightGlobals.ActiveVessel?.FindPartModuleImplementing<ModuleShipyardPort>();

        static void LogReport(string label)
        {
            var r = ShipyardFlight.Instance?.Report;
            if (r == null) { L(label + ": no report"); return; }
            L(label + ": " + r.Summary());
            var sb = new StringBuilder();
            foreach (var p in r.Points) sb.Append(' ').Append(p);
            L(label + ": points in port frame:" + sb + "; up " + r.Up);
        }

        static float lastDist, lastPitch, lastHdg;

        static void Cam(float dist, float pitch, float hdg)
        {
            lastDist = dist; lastPitch = pitch; lastHdg = hdg;
            var c = FlightCamera.fetch;
            if (c == null) return;
            c.SetDistance(dist);
            FlightCamera.CamPitch = pitch;
            FlightCamera.CamHdg = hdg;
        }

        /// <summary>A one-part landed vessel with a ground marker, like one placed on EVA.</summary>
        static void SpawnPlacedMarker(Vessel near, float distance, float bearingDeg)
        {
            var b = near.mainBody;
            Vector3d up = (near.transform.position - b.position).normalized;
            Vector3d north = Vector3d.Exclude(up, b.transform.up).normalized;
            Vector3d east = Vector3d.Cross(up, north);
            double a = bearingDeg * Math.PI / 180;
            Vector3d target = (Vector3d)near.transform.position + distance * (Math.Cos(a) * north + Math.Sin(a) * east);
            Vector3d surface = target;
            if (Physics.Raycast((Vector3)(target + up * 80), -(Vector3)up, out var hit, 300f, 1 << 15))
                surface = hit.point;
            else
                surface = b.GetWorldSurfacePosition(b.GetLatitude(target), b.GetLongitude(target), b.TerrainAltitude(b.GetLatitude(target), b.GetLongitude(target)));
            double lat = b.GetLatitude(surface), lon = b.GetLongitude(surface), alt = b.GetAltitude(surface) + 0.1;

            var parts = new[] { ProtoVessel.CreatePartNode(GroundMarker, ShipConstruction.GetUniqueFlightID(HighLogic.CurrentGame.flightState)) };
            var node = ProtoVessel.CreateVesselNode("Ground marker " + bearingDeg, VesselType.DroppedPart, new Orbit(near.orbit), 0, parts);
            var worldRot = Quaternion.LookRotation((Vector3)up, (Vector3)north);   // attach face (-Z) down
            var srfRot = Quaternion.Inverse(b.bodyTransform.rotation) * worldRot;
            node.SetValue("sit", Vessel.Situations.LANDED.ToString());
            node.SetValue("landed", "True");
            node.SetValue("lat", lat.ToString("R", CultureInfo.InvariantCulture));
            node.SetValue("lon", lon.ToString("R", CultureInfo.InvariantCulture));
            node.SetValue("alt", alt.ToString("R", CultureInfo.InvariantCulture));
            node.SetValue("hgt", "0.1");
            node.SetValue("rot", KSPUtil.WriteQuaternion(srfRot));
            var pv = HighLogic.CurrentGame.AddVessel(node);
            L($"spawned placed ground marker at {distance} m bearing {bearingDeg}: lat {lat:F6} lon {lon:F6} alt {alt:F2} -> {(pv?.vesselRef != null ? pv.vesselRef.vesselName : "null")}");
        }

        // ---- craft file ----

        static string V(Vector3 v) => string.Format(CultureInfo.InvariantCulture, "{0:R},{1:R},{2:R}", v.x, v.y, v.z);
        static string Q(Quaternion q) => string.Format(CultureInfo.InvariantCulture, "{0:R},{1:R},{2:R},{3:R}", q.x, q.y, q.z, q.w);

        /// <summary>
        /// Rockomax X200-32 tank (root) with a Clamp-O-Tron on top. Each marker sits at the outer end of a 3.2 m I-beam
        /// surface-attached to the tank at (angle, height), tilted up by elev degrees, so the area is larger than the tank.
        /// </summary>
        static string BuildCraft(string name, string marker, (float angle, float y, float elev)[] markers, bool crewAndOre = false)
        {
            var root = new Vector3(0, 10, 0);
            const string tank = "Rockomax32.BW_1", dock = "dockingPort2_2";
            const float beamHalf = 1.598274f;
            var sb = new StringBuilder();
            sb.Append("ship = ").Append(name).Append("\nversion = 1.12.5\ndescription = KSPShipyard test craft\ntype = VAB\nsize = 9,6,9\n")
              .Append("steamPublishedFileId = 0\npersistentId = 1\nrot = 0,0,0,1\nmissionFlag = Squad/Flags/default\nvesselType = Ship\n");
            var tankLinks = new List<string> { dock };
            for (int i = 0; i < markers.Length; i++) tankLinks.Add("structuralIBeam2_" + (20 + i));
            const string pod = "mk1pod.v2_30", ore = "RadialOreTank_31";
            if (crewAndOre) { tankLinks.Add(pod); tankLinks.Add(ore); }
            Part(sb, tank, root, Quaternion.identity, Vector3.zero, 0, tankLinks,
                crewAndOre ? new[] { "top," + dock, "bottom," + pod } : new[] { "top," + dock }, null);
            if (crewAndOre)
            {
                // Mk1 pod (for an engineer) under the tank, radial Ore tank on the tank's side between two marker beams.
                var podPos = new Vector3(0, -1.86f - 0.6423756f, 0);
                Part(sb, pod, root + podPos, Quaternion.identity, podPos, 0, new List<string>(), new[] { "top," + tank }, null);
                var radial = new Vector3(Mathf.Cos(60 * Mathf.Deg2Rad), 0, Mathf.Sin(60 * Mathf.Deg2Rad));
                var orePos = radial * 1.45f;
                Part(sb, ore, root + orePos, Quaternion.LookRotation(-radial, Vector3.up), orePos, 1, new List<string>(), new string[0], "srfAttach," + tank);
            }
            Part(sb, dock, root + new Vector3(0, 1.86f, 0), Quaternion.identity, new Vector3(0, 1.86f, 0), 0, new List<string>(), new[] { "bottom," + tank }, null);
            for (int i = 0; i < markers.Length; i++)
            {
                float a = markers[i].angle * Mathf.Deg2Rad, e = markers[i].elev * Mathf.Deg2Rad;
                var radial = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
                var dir = (radial * Mathf.Cos(e) + Vector3.up * Mathf.Sin(e)).normalized;
                var attach = radial * 1.25f + new Vector3(0, markers[i].y, 0);
                var beamId = "structuralIBeam2_" + (20 + i);
                var beamRot = Quaternion.FromToRotation(Vector3.up, dir);   // beam attach node is its -Y end
                var beamPos = attach + dir * beamHalf;
                Part(sb, beamId, root + beamPos, beamRot, beamPos, 1, new List<string> { marker + "_" + (10 + i) }, new string[0], "srfAttach," + tank);
                var markerPos = attach + dir * (2 * beamHalf);
                Part(sb, marker + "_" + (10 + i), root + markerPos, Quaternion.LookRotation(dir, Vector3.up), markerPos - beamPos, 1,
                    new List<string>(), new string[0], "srfAttach," + beamId);
            }
            return sb.ToString();
        }

        static void Part(StringBuilder sb, string id, Vector3 pos, Quaternion rot, Vector3 attPos0, int attm, List<string> links, string[] attN, string srfN)
        {
            sb.Append("PART\n{\n\tpart = ").Append(id).Append("\n\tpartName = Part\n\tpersistentId = ").Append(1000 + Math.Abs(id.GetHashCode() % 100000))
              .Append("\n\tpos = ").Append(V(pos)).Append("\n\tattPos = 0,0,0\n\tattPos0 = ").Append(V(attPos0))
              .Append("\n\trot = ").Append(Q(rot)).Append("\n\tattRot = 0,0,0,1\n\tattRot0 = ").Append(Q(rot))
              .Append("\n\tmir = 1,1,1\n\tsymMethod = Radial\n\tautostrutMode = Off\n\trigidAttachment = False\n\tistg = 0\n\tresPri = 0\n\tdstg = 0\n\tsidx = -1\n\tsqor = -1\n\tsepI = 0\n\tattm = ")
              .Append(attm).Append("\n\tmodCost = 0\n\tmodMass = 0\n\tmodSize = 0,0,0\n");
            foreach (var l in links) sb.Append("\tlink = ").Append(l).Append('\n');
            foreach (var n in attN) sb.Append("\tattN = ").Append(n).Append('\n');
            if (srfN != null) sb.Append("\tsrfN = ").Append(srfN).Append('\n');
            sb.Append("\tEVENTS\n\t{\n\t}\n\tACTIONS\n\t{\n\t}\n\tPARTDATA\n\t{\n\t}\n}\n");
        }

        // ---- part action windows ----

        static string GoPath(Transform t) => t == null ? "" : GoPath(t.parent) + "/" + t.name;

        static string Texts(Component c)
        {
            var parts = new List<string>();
            foreach (var comp in c.GetComponentsInChildren<Component>(true))
            {
                if (comp == null || comp.GetType().Name != "TextMeshProUGUI") continue;
                var t = comp.GetType().GetProperty("text")?.GetValue(comp, null) as string;
                if (!string.IsNullOrEmpty(t)) parts.Add(t);
            }
            return string.Join(" | ", parts.ToArray());
        }

        /// <summary>What a right click at the part would hit (Mouse.CheckHoveredPart casts one ray with Part.layerMask).</summary>
        static Part RayPart(Part p)
        {
            var cam = FlightCamera.fetch.mainCamera;
            var target = p.transform.position;
            var hits = Physics.RaycastAll(cam.transform.position, (target - cam.transform.position).normalized, 5000f, global::Part.layerMask.value);
            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            Part first = null;
            for (int i = 0; i < hits.Length && i < 6; i++)
            {
                var hp = FlightGlobals.GetPartUpwardsCached(hits[i].collider.gameObject);
                if (i == 0) first = hp;
                L("  ray to " + p.partInfo.name + " hit " + i + ": " + GoPath(hits[i].collider.transform) + " layer " + hits[i].collider.gameObject.layer
                    + " trigger " + hits[i].collider.isTrigger + " dist " + hits[i].distance.ToString("F2") + " part " + (hp != null ? hp.partInfo.name : "none"));
            }
            return first;
        }

        /// <summary>Opens the part's PAW like a click does; returns the texts of its entries, or null if no window opened.</summary>
        IEnumerator OpenPaw(Part p, List<string> entries)
        {
            var ctl = UIPartActionController.Instance;
            string err = null;
            Application.LogCallback cb = (msg, st, type) => { if (type == LogType.Exception || type == LogType.Error) err = err ?? msg + " " + st; };
            Application.logMessageReceived += cb;
            try { ctl.SpawnPartActionWindow(p); }
            catch (Exception e) { err = e.ToString(); }
            for (int i = 0; i < 10; i++) yield return null;
            Application.logMessageReceived -= cb;
            var w = ctl.windows.Find(x => x != null && x.part == p);
            if (err != null) L("  PAW of " + p.partInfo.name + ": error " + err);
            if (w == null) { L("  PAW of " + p.partInfo.name + ": no window"); entries.Clear(); entries.Add(null); yield break; }
            foreach (var it in w.ListItems)
                if (it != null && it.gameObject.activeInHierarchy) { var t = Texts(it); if (t.Length > 0) entries.Add(t); }
            L("  PAW of " + p.partInfo.name + ": active " + w.gameObject.activeInHierarchy + " entries: " + string.Join(" || ", entries.ToArray()));
        }

        /// <summary>Regression check: the docking port's PAW opens in flight with the stock docking entries and ours.</summary>
        IEnumerator PortMenuCheck(bool controlled)
        {
            string tag = controlled ? "crewed" : "uncrewed";
            Step("port menu (" + tag + ")");
            var port = Port();
            var tank = FlightGlobals.ActiveVessel.rootPart;
            yield return Wait(1.5f, "port event refresh");
            Cam(12, 0.3f, 0.9f);
            yield return Wait(1.5f, "camera");
            var hitPort = RayPart(port.part);
            var hitTank = RayPart(tank);
            Check(hitTank == tank, tag + ": a click on the tank hits the tank (" + (hitTank != null ? hitTank.partInfo.name : "nothing") + ")");
            Check(hitPort == port.part, tag + ": a click on the docking port hits the port (" + (hitPort != null ? hitPort.partInfo.name : "nothing") + ")");
            var te = new List<string>();
            yield return OpenPaw(tank, te);
            Check(te.Count > 0 && te[0] != null, tag + ": tank menu opens (" + te.Count + " entries)");
            var pe = new List<string>();
            yield return OpenPaw(port.part, pe);
            string all = string.Join(" || ", pe.ConvertAll(x => x ?? "").ToArray());
            bool opened = pe.Count > 0 && pe[0] != null;
            if (controlled) Check(opened && all.Contains("Control from Here"), tag + ": docking port menu opens with the stock docking entries");
            else Check(opened, tag + ": docking port menu opens on an uncrewed craft (stock entries hidden without control: " + !all.Contains("Control from Here") + ")");
            Check(opened && all.Contains(KSP.Localization.Localizer.Format("#KSPShipyard_ShowBuildArea")) && all.Contains("Design view:"),
                tag + ": docking port menu has Show build area and Design style");
            Check(!port.Events["DesignCraftHere"].active || all.Contains(KSP.Localization.Localizer.Format("#KSPShipyard_DesignCraftHere")),
                tag + ": docking port menu has Design craft here when it is offered (offered " + port.Events["DesignCraftHere"].active + ")");
            yield return Wait(0.5f, "menu layout");
            Shot("port-menu-" + tag);
            yield return Wait(1, "screenshot");
            UIPartActionController.Instance.Deselect(true);
        }

        // ---- helpers ----

        /// <summary>Diagnostic: what darkens the flight view with visual mods? Shots with shadow-related mod components off.</summary>
        IEnumerator ShadowDiag(string name)
        {
            var sun = Sun.Instance.sunLight;
            L("shadow diag: sun light " + sun.name + " colour " + sun.color + " intensity " + sun.intensity + " shadows " + sun.shadows + " strength " + sun.shadowStrength
                + " cookie " + (sun.cookie != null ? sun.cookie.name : "none") + " mask 0x" + sun.cullingMask.ToString("X") + " renderMode " + sun.renderMode
                + "; other lights: " + string.Join(", ", Array.ConvertAll(FindObjectsOfType<Light>(), l => l.name + "/" + l.type + "/" + l.intensity.ToString("F2") + "/" + (l.enabled ? "on" : "off"))));
            var cam = FlightCamera.fetch.mainCamera;
            var off = new List<Behaviour>();
            foreach (var b in cam.GetComponents<Behaviour>())
                if (b != null && b.enabled && b.GetType().Name.IndexOf("Shadow", StringComparison.OrdinalIgnoreCase) >= 0) { b.enabled = false; off.Add(b); }
            L("shadow diag: disabled " + string.Join(", ", off.ConvertAll(b => b.GetType().FullName).ToArray()));
            HideUI(true);
            yield return Wait(1, "settle");
            Shot(name + "-noshadowcomp");
            yield return Wait(1, "shot");
            foreach (var b in off) b.enabled = true;
            var prevShadows = sun.shadows;
            sun.shadows = LightShadows.None;
            yield return Wait(1, "settle");
            Shot(name + "-nosunshadows");
            yield return Wait(1, "shot");
            sun.shadows = prevShadows;
            HideUI(false);
            yield return Wait(1, "settle");
        }

        /// <summary>The snapshot takes a few frames (the sky is rendered by the frame loop) before the context is set.</summary>
        IEnumerator WaitContext()
        {
            float t = Time.realtimeSinceStartup;
            while (ConstructionContext.Current == null)
            {
                if (Time.realtimeSinceStartup - t > 60) throw new TimeoutException("no construction context after 60 s");
                yield return null;
            }
            L("snapshot capture took " + (Time.realtimeSinceStartup - t).ToString("F1") + " s");
        }

        IEnumerator WaitScene(GameScenes s)
        {
            float t = Time.realtimeSinceStartup;
            while (HighLogic.LoadedScene != s)
            {
                if (Time.realtimeSinceStartup - t > 180) throw new TimeoutException("waiting for scene " + s);
                yield return new WaitForSeconds(1);
                L("  waiting for scene " + s + " (now " + HighLogic.LoadedScene + ")");
            }
            L("in " + s);
        }

        IEnumerator WaitVessel()
        {
            float t = Time.realtimeSinceStartup;
            while (FlightGlobals.ActiveVessel == null || FlightGlobals.ActiveVessel.packed)
            {
                if (Time.realtimeSinceStartup - t > 120) throw new TimeoutException("waiting for an unpacked active vessel");
                yield return new WaitForSeconds(1);
                L("  waiting for an unpacked active vessel");
            }
            L("active vessel '" + FlightGlobals.ActiveVessel.vesselName + "' " + FlightGlobals.ActiveVessel.situation);
        }

        void Shot(string name)
        {
            var p = Path.Combine(ShotDir, name + ".png");
            ScreenCapture.CaptureScreenshot(p);
            L("screenshot " + p);
        }
    }
}
