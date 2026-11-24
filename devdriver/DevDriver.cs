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
public class ShipyardDevDriver : MonoBehaviour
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

    class Runner : MonoBehaviour
    {
        const string Save = "shipyard-dev-test";
        const string OrbitalMarker = "KSPShipyard.OrbitalMarker";
        const string GroundMarker = "KSPShipyard.GroundMarker";

        // Runs the script so that any exception ends it with a FAIL line, and always ends with done or FAIL.
        // Afterwards keeps logging a heartbeat: KSP.log is buffered, and the final line otherwise may not reach the
        // file until something else logs (launch-test.sh waits for it).
        IEnumerator Start()
        {
            var script = Script();
            bool ok = true;
            while (true)
            {
                object cur;
                try
                {
                    if (!script.MoveNext()) break;
                    cur = script.Current;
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
                yield return new WaitForSeconds(2);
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
            L("wrote " + orbitalCraft + ", " + groundCraft + " and " + yardCraft);

            SceneManager.sceneLoaded += OnSceneLoaded;
            if (File.Exists(Path.Combine(KSPUtil.ApplicationRootPath, "shipyard-dev-m2")))
            {
                var m2 = M2(orbitalCraft, groundCraft);
                while (m2.MoveNext()) yield return m2.Current;
            }
            else L("M2 build-area screenshots skipped (create shipyard-dev-m2 in the KSP root to run them)");
            var m3 = M3(yardCraft);
            while (m3.MoveNext()) yield return m3.Current;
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
                L("FAIL-CHECK: building scenery scene '" + scene.name + "' was loaded");
                failed = true;
            }
        }

        IEnumerator M3(string yardCraft)
        {
            Step("M3 launch construction craft");
            var manifest = VesselCrewManifest.FromConfigNode(ConfigNode.Load(yardCraft));
            var roster = HighLogic.CurrentGame.CrewRoster;
            ProtoCrewMember engineer = null;
            foreach (var c in roster.Crew)
                if (c.trait == "Engineer" && c.rosterStatus == ProtoCrewMember.RosterStatus.Available) { engineer = c; break; }
            if (engineer == null) throw new Exception("no available engineer in the roster");
            var pcm = manifest.GetCrewableParts()[0];
            foreach (var c in pcm.GetPartCrew()) if (c != null) pcm.RemoveCrew(c.name);
            pcm.AddCrewToSeat(engineer, 0);
            L("crew manifest: " + engineer.name + " (" + engineer.trait + ") in " + pcm.PartInfo.name);
            FlightDriver.StartWithNewLaunch(yardCraft, "Squad/Flags/default", "LaunchPad", manifest);
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
            yield return Wait(8, "settle on the pad");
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
                port.DesignCraftHere();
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
                foreach (var key in new List<string>(InputLockManager.lockStack.Keys))
                    if (key != ShipyardEditor.LockId) { L("removing leftover input lock '" + key + "'"); InputLockManager.RemoveControlLock(key); }
                yield return null;
                var ed = ShipyardEditor.Instance;
                var el = EditorLogic.fetch;
                var root = EditorLogic.RootPart;
                L(tag + ": editor facility " + EditorDriver.editorFacility + ", root " + root.partInfo.name + " at " + root.transform.position + " rot " + root.transform.rotation.eulerAngles
                    + ", ship parts " + el.ship.parts.Count + ", canBegin " + ed.CanBegin + ", launch interactable " + el.launchBtn.interactable);
                CheckNoBuilding(tag);
                if (root.partInfo.name != ctx.PortPartName) { L(tag + ": FAIL-CHECK root is " + root.partInfo.name + ", expected " + ctx.PortPartName); failed = true; }
                if (el.launchBtn.interactable) { L(tag + ": FAIL-CHECK Begin enabled with only the root"); failed = true; }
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
                    if (!ed.CanBegin || !el.launchBtn.interactable) { L(tag + ": FAIL-CHECK Begin should be enabled with only an inside part"); failed = true; }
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
                        if (!red || ed.CanBegin || el.launchBtn.interactable) { L(tag + ": FAIL-CHECK outside part must be red and block Begin"); failed = true; }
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
                        if (!ed.CanBegin || !el.launchBtn.interactable) { L(tag + ": FAIL-CHECK Begin should be enabled again"); failed = true; }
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
                    if (job == null || job.State != JobState.Pending || job.VesselPersistentId != vesselId || job.PartCount != 1) { L(tag + ": FAIL-CHECK no matching Pending job"); failed = true; }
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
            if (names.Contains("VABscenery") || names.Contains("SPHscenery") || standInRenderers != 0) { L(tag + ": FAIL-CHECK building present"); failed = true; }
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
                yield return new WaitForSeconds(Math.Min(1f, end - Time.realtimeSinceStartup));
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

        static void Cam(float dist, float pitch, float hdg)
        {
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

        // ---- helpers ----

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
