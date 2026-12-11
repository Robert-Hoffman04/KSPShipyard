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
// (orbital hull in orbit, ground prism on the pad). M4a: the hosted editor, five open/close cycles. M4b: designing on the
// real port (area check, cost, Begin, Exit, save/load while open, staging and part menus). Not shipped.
[KSPAddon(KSPAddon.Startup.MainMenu, false)]
public partial class ShipyardDevDriver : MonoBehaviour
{
    static bool started;
    internal static string ShotDir => Path.Combine(KSPUtil.ApplicationRootPath, "shipyard-shots");
    internal static void L(string s)
    {
        Debug.Log("[KSPShipyardDev] " + s);
        // Progress marker for the test runner's stall check: every driver line, newest last.
        try { System.IO.File.WriteAllText(System.IO.Path.Combine(KSPUtil.ApplicationRootPath, "devdriver-marker.txt"), s.Length > 200 ? s.Substring(0, 200) : s); } catch { }
    }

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
        // The markers are the stock work lamps with KSPShipyard's Marker type setting. Test craft use "part|markerType" (see BuildCraft).
        const string MarkerPart = "groundLight1";        // Work Lamp - Small
        const string StandLampPart = "groundLight2";     // Work Lamp - Stand
        const string OldMarkerPart = "KSPShipyard.Marker";  // the hidden 0.1.x marker part, still loading for old craft
        const string OrbitalMarker = MarkerPart + "|Orbital";      // orbital beacons: the small lamp, mounted on a beam
        const string GroundMarker = StandLampPart + "|Ground";     // ground stakes: the stand lamp
        static string MarkerModule(string type) => "\tMODULE\n\t{\n\t\tname = ModuleLight\n\t\tisOn = False\n\t}\n" + "\tMODULE\n\t{\n\t\tname = ModuleBuildMarker\n\t\tmarkerType = " + type + "\n\t}\n";
        const string LegacyGroundMarker = "KSPShipyard.GroundMarker";
        const string LegacyOrbitalMarker = "KSPShipyard.OrbitalMarker";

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
            var bf12 = Bf12Spec();
            if (bf12 != null)
            {
                SceneManager.sceneLoaded += OnSceneLoaded;
                var r12 = Bugfix12(bf12);
                while (r12.MoveNext()) yield return r12.Current;
                yield break;
            }
            var bf30 = Bf30Spec();
            if (bf30 != null)
            {
                SceneManager.sceneLoaded += OnSceneLoaded;
                var r30 = Bugfix30(bf30);
                while (r30.MoveNext()) yield return r30.Current;
                yield break;
            }
            var sf = SfSpec();
            if (sf != null)
            {
                SceneManager.sceneLoaded += OnSceneLoaded;
                var rs = ScaffoldFit(sf);
                while (rs.MoveNext()) yield return rs.Current;
                yield break;
            }
            var bf31 = Bf31Spec();
            if (bf31 != null)
            {
                SceneManager.sceneLoaded += OnSceneLoaded;
                var r31 = Bugfix31Save(bf31);
                while (r31.MoveNext()) yield return r31.Current;
                yield break;
            }
            var rf = RfSpec();
            if (rf != null)
            {
                SceneManager.sceneLoaded += OnSceneLoaded;
                var rr = RefitFix(rf);
                while (rr.MoveNext()) yield return rr.Current;
                yield break;
            }
            var nr = NrSpec();
            if (nr != null)
            {
                SceneManager.sceneLoaded += OnSceneLoaded;
                var rn = NearRefitSetup(nr);
                while (rn.MoveNext()) yield return rn.Current;
                yield break;
            }
            var bf34 = Bf34Spec();
            if (bf34 != null)
            {
                SceneManager.sceneLoaded += OnSceneLoaded;
                var r34 = Bugfix34Save(bf34);
                while (r34.MoveNext()) yield return r34.Current;
                yield break;
            }
            var bf33 = Bf33Spec();
            if (bf33 != null)
            {
                SceneManager.sceneLoaded += OnSceneLoaded;
                var r33 = Bugfix33Save(bf33);
                while (r33.MoveNext()) yield return r33.Current;
                yield break;
            }
            var bf32 = Bf32Spec();
            if (bf32 != null)
            {
                SceneManager.sceneLoaded += OnSceneLoaded;
                var r32 = Bugfix32Save(bf32);
                while (r32.MoveNext()) yield return r32.Current;
                yield break;
            }
            var repro = ReproSpec();
            if (repro != null)
            {
                SceneManager.sceneLoaded += OnSceneLoaded;
                var r = Repro(repro);
                while (r.MoveNext()) yield return r.Current;
                yield break;
            }
            if (Flag("shipyard-dev-sitekeep")) { SceneManager.sceneLoaded += OnSceneLoaded; yield return SiteKeepTest(); yield break; }
            if (Flag("shipyard-dev-flowfix")) { SceneManager.sceneLoaded += OnSceneLoaded; yield return FlowFixTest(); yield break; }
            if (Flag("shipyard-dev-sitestaging")) { SceneManager.sceneLoaded += OnSceneLoaded; yield return SiteStagingTest(); yield break; }
            if (Flag("shipyard-dev-siteapp")) { SceneManager.sceneLoaded += OnSceneLoaded; yield return SiteAppTest(); yield break; }
            if (Flag("shipyard-dev-scaffold")) { SceneManager.sceneLoaded += OnSceneLoaded; yield return ScaffoldTest(); yield break; }
            if (Flag("shipyard-dev-site-launch")) { SceneManager.sceneLoaded += OnSceneLoaded; yield return SiteLaunch(); yield break; }
            if (Flag("shipyard-dev-site-bounds")) { SceneManager.sceneLoaded += OnSceneLoaded; yield return SiteBounds(); yield break; }
            if (Flag("shipyard-dev-site-frame")) { SceneManager.sceneLoaded += OnSceneLoaded; yield return SiteFrame(); yield break; }
            if (Flag("shipyard-dev-sp")) { SceneManager.sceneLoaded += OnSceneLoaded; yield return SitePicker(); yield break; }
            if (Flag("shipyard-dev-wasd")) { SceneManager.sceneLoaded += OnSceneLoaded; yield return Wasd(); yield break; }
            if (Flag("shipyard-dev-sites-fresh")) { SceneManager.sceneLoaded += OnSceneLoaded; yield return SitesFresh(); yield break; }
            if (Flag("shipyard-dev-sites")) { SceneManager.sceneLoaded += OnSceneLoaded; yield return Sites(); yield break; }
            if (Flag("shipyard-dev-immersive-light")) { SceneManager.sceneLoaded += OnSceneLoaded; yield return ImmersiveLight(); yield break; }
            if (Flag("shipyard-dev-make-manualtest")) { SceneManager.sceneLoaded += OnSceneLoaded; yield return MakeManualTest(); yield break; }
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
            // M4 orbital construction craft: the orbital craft plus the pod (engineer) and Ore tank; the upper ring is tilted
            // up further (70 deg, markers ~4.4 m up) so the hull reaches above the port and holds the M4b test design.
            File.WriteAllText(orbitalYardCraft, BuildCraft("ShipyardTestOrbitalYard", OrbitalMarker, new[] {
                (0f, 1.4f, 70f), (120f, 1.4f, 70f), (240f, 1.4f, 70f), (60f, -1.4f, 0f), (180f, -1.4f, 0f), (300f, -1.4f, 0f) }, crewAndOre: true));
            L("wrote " + orbitalCraft + ", " + groundCraft + ", " + yardCraft + " and " + orbitalYardCraft);

            SceneManager.sceneLoaded += OnSceneLoaded;
            if (Flag("shipyard-dev-ghissues")) { yield return GithubIssues(yardCraft); yield break; }
            if (Flag("shipyard-dev-immersive")) { yield return Immersive(groundCraft); yield break; }
            if (Flag("shipyard-dev-bugfix24")) { yield return Bugfix24(); yield break; }
            if (Flag("shipyard-dev-bugfix31")) { yield return Bugfix31(orbitalYardCraft); yield break; }
            if (Flag("shipyard-dev-bugfix29")) { if (!Flag("shipyard-dev-bugfix29-docked-only")) yield return Bugfix29(yardCraft); yield return Bugfix29Docked(orbitalYardCraft); yield break; }
            if (Flag("shipyard-dev-bugfix28")) { yield return Bugfix28(); yield break; }
            if (Flag("shipyard-dev-bugfix26")) { yield return Bugfix26(); yield break; }
            if (Flag("shipyard-dev-bugfix23")) { yield return Bugfix23(); yield break; }
            if (Flag("shipyard-dev-perf")) { yield return Perf(yardCraft); yield break; }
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
            if (!Flag("shipyard-dev-skip-m4b"))
            {
                var m4b = M4b(yardCraft, false);
                while (m4b.MoveNext()) yield return m4b.Current;
                // Orbital: the orbital construction craft (orbital markers) in a 100 km orbit.
                var m4bo = M4b(orbitalYardCraft, true);
                while (m4bo.MoveNext()) yield return m4bo.Current;
            }
            else L("M4b skipped (shipyard-dev-skip-m4b)");
            if (!Flag("shipyard-dev-skip-m4c"))
            {
                var m4c = M4c(yardCraft);
                while (m4c.MoveNext()) yield return m4c.Current;
            }
            else L("M4c skipped (shipyard-dev-skip-m4c)");
            if (!Flag("shipyard-dev-skip-m5"))
            {
                var m5 = M5(yardCraft);
                while (m5.MoveNext()) yield return m5.Current;
            }
            else L("M5 skipped (shipyard-dev-skip-m5)");
            if (!Flag("shipyard-dev-skip-m6"))
            {
                var m6 = M6(yardCraft, orbitalYardCraft);
                while (m6.MoveNext()) yield return m6.Current;
            }
            else L("M6 skipped (shipyard-dev-skip-m6)");
            if (!Flag("shipyard-dev-skip-bugfix"))
            {
                var bf = Bugfix(yardCraft);
                while (bf.MoveNext()) yield return bf.Current;
            }
            else L("bug-fix checks skipped (shipyard-dev-skip-bugfix)");
            if (!Flag("shipyard-dev-skip-bugfix3"))
            {
                var bf3 = Bugfix3(yardCraft);
                while (bf3.MoveNext()) yield return bf3.Current;
            }
            else L("bug-fix 3 checks skipped (shipyard-dev-skip-bugfix3)");
            if (!Flag("shipyard-dev-skip-bugfix4"))
            {
                var bf4 = Bugfix4(yardCraft);
                while (bf4.MoveNext()) yield return bf4.Current;
            }
            else L("bug-fix 4 checks skipped (shipyard-dev-skip-bugfix4)");
            if (!Flag("shipyard-dev-skip-bugfix5"))
            {
                var bf5 = Bugfix5(yardCraft);
                while (bf5.MoveNext()) yield return bf5.Current;
            }
            else L("bug-fix 5 checks skipped (shipyard-dev-skip-bugfix5)");
            if (!Flag("shipyard-dev-skip-bugfix6"))
            {
                var bf6 = Bugfix6(yardCraft);
                while (bf6.MoveNext()) yield return bf6.Current;
            }
            else L("bug-fix 6 checks skipped (shipyard-dev-skip-bugfix6)");
            if (!Flag("shipyard-dev-skip-bugfix7"))
            {
                var bf7 = Bugfix7(yardCraft);
                while (bf7.MoveNext()) yield return bf7.Current;
            }
            else L("bug-fix 7 checks skipped (shipyard-dev-skip-bugfix7)");
            if (!Flag("shipyard-dev-skip-bugfix8"))
            {
                var bf8 = Bugfix8(yardCraft, orbitalYardCraft);
                while (bf8.MoveNext()) yield return bf8.Current;
            }
            else L("bug-fix 8 checks skipped (shipyard-dev-skip-bugfix8)");
            if (!Flag("shipyard-dev-skip-bugfix9"))
            {
                var bf9 = Bugfix9(yardCraft, orbitalYardCraft);
                while (bf9.MoveNext()) yield return bf9.Current;
            }
            else L("bug-fix 9 checks skipped (shipyard-dev-skip-bugfix9)");
            if (!Flag("shipyard-dev-skip-bugfix11"))
            {
                string floodCraft = Path.Combine(shipDir, "ShipyardTestFloodYard.craft");
                File.WriteAllText(floodCraft, FloodYardCraft("ShipyardTestFloodYard"));
                var bf11 = Bugfix11(floodCraft);
                while (bf11.MoveNext()) yield return bf11.Current;
            }
            else L("bug-fix 11 checks skipped (shipyard-dev-skip-bugfix11)");
            if (!Flag("shipyard-dev-skip-bugfix13"))
            {
                string wallCraft = Path.Combine(shipDir, "ShipyardTestFloodWall.craft");
                File.WriteAllText(wallCraft, FloodYardCraft("ShipyardTestFloodWall", onWall: true));
                var bf13 = Bugfix13(wallCraft);
                while (bf13.MoveNext()) yield return bf13.Current;
            }
            else L("bug-fix 13 checks skipped (shipyard-dev-skip-bugfix13)");
            if (!Flag("shipyard-dev-skip-bugfix14"))
            {
                string lampCraft = Path.Combine(shipDir, "ShipyardTestLamp.craft"), oldCraft = Path.Combine(shipDir, "ShipyardTestOldMarkers.craft");
                File.WriteAllText(lampCraft, LampCraft("ShipyardTestLamp"));
                File.WriteAllText(oldCraft, OldMarkerCraft("ShipyardTestOldMarkers"));
                var bf14 = Bugfix14(lampCraft, oldCraft, yardCraft);
                while (bf14.MoveNext()) yield return bf14.Current;
            }
            else L("bug-fix 14 checks skipped (shipyard-dev-skip-bugfix14)");
            if (!Flag("shipyard-dev-skip-bugfix15"))
            {
                var bf15 = Bugfix15(yardCraft);
                while (bf15.MoveNext()) yield return bf15.Current;
            }
            else L("bug-fix 15 checks skipped (shipyard-dev-skip-bugfix15)");
            if (!Flag("shipyard-dev-skip-bugfix16"))
            {
                var bf16 = Bugfix16(yardCraft);
                while (bf16.MoveNext()) yield return bf16.Current;
            }
            else L("bug-fix 16 checks skipped (shipyard-dev-skip-bugfix16)");
            if (!Flag("shipyard-dev-skip-bugfix17"))
            {
                var bf17 = Bugfix17(yardCraft, orbitalYardCraft);
                while (bf17.MoveNext()) yield return bf17.Current;
            }
            else L("bug-fix 17 checks skipped (shipyard-dev-skip-bugfix17)");
            if (!Flag("shipyard-dev-skip-bugfix18"))
            {
                var bf18 = Bugfix18(yardCraft);
                while (bf18.MoveNext()) yield return bf18.Current;
            }
            else L("bug-fix 18 checks skipped (shipyard-dev-skip-bugfix18)");
            if (!Flag("shipyard-dev-skip-bugfix21"))
            {
                var bf21 = Bugfix21();
                while (bf21.MoveNext()) yield return bf21.Current;
            }
            else L("bug-fix 21 checks skipped (shipyard-dev-skip-bugfix21)");
            if (!Flag("shipyard-dev-skip-bugfix29"))
            {
                var bf29 = Bugfix29(yardCraft);
                while (bf29.MoveNext()) yield return bf29.Current;
                var bf29d = Bugfix29Docked(orbitalYardCraft);
                while (bf29d.MoveNext()) yield return bf29d.Current;
            }
            else L("bug-fix 29 checks skipped (shipyard-dev-skip-bugfix29)");
            if (!Flag("shipyard-dev-skip-m7"))
            {
                var m7 = M7(yardCraft, orbitalYardCraft);
                while (m7.MoveNext()) yield return m7.Current;
            }
            else L("M7 skipped (shipyard-dev-skip-m7)");
            if (!Flag("shipyard-dev-skip-m8"))
            {
                var m8 = M8(yardCraft, orbitalYardCraft);
                while (m8.MoveNext()) yield return m8.Current;
            }
            else L("M8 skipped (shipyard-dev-skip-m8)");
        }

        static bool Flag(string name) => File.Exists(Path.Combine(KSPUtil.ApplicationRootPath, name));

        // ---- checks ----

        readonly List<string> m4Results = new List<string>();

        void Check(bool ok, string what)
        {
            L((ok ? "CHECK ok: " : "CHECK-FAILED: ") + what);
            m4Results.Add((ok ? "ok   " : "FAIL ") + what);
            if (!ok) failed = true;
        }

        IEnumerator LaunchYard(string craft, string site = "LaunchPad")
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
            FlightDriver.StartWithNewLaunch(craft, "Squad/Flags/default", site, manifest);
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

        // ---- scenery guard: the VAB/SPH building must never load ----

        readonly List<string> sceneryLoads = new List<string>();
        /// <summary>M6 opens the real (stock) VAB/SPH on purpose; the guard is for the hosted design view.</summary>
        bool stockEditorVisit;

        void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            L("scene loaded: '" + scene.name + "' mode " + mode);
            if ((scene.name == "VABscenery" || scene.name == "SPHscenery") && !stockEditorVisit)
            {
                sceneryLoads.Add(scene.name);
                L("CHECK-FAILED: building scenery scene '" + scene.name + "' was loaded");
                failed = true;
            }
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

            var parts = new[] { ProtoVessel.CreatePartNode(StandLampPart, ShipConstruction.GetUniqueFlightID(HighLogic.CurrentGame.flightState)) };
            var mn = System.Linq.Enumerable.FirstOrDefault(parts[0].GetNodes("MODULE"), n => n.GetValue("name") == "ModuleBuildMarker");
            if (mn == null) { mn = parts[0].AddNode("MODULE"); mn.AddValue("name", "ModuleBuildMarker"); mn.AddValue("isEnabled", "True"); }
            mn.SetValue("markerType", "Ground", true);
            L("placed marker part node modules: " + parts[0].GetNodes("MODULE").Length);
            var node = ProtoVessel.CreateVesselNode("Ground marker " + bearingDeg, VesselType.DroppedPart, new Orbit(near.orbit), 0, parts);
            var worldRot = Quaternion.LookRotation((Vector3)north, (Vector3)up);   // the stand upright (part +Y up)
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
        static string BuildCraft(string name, string marker, (float angle, float y, float elev)[] markers, bool crewAndOre = false, string orePart = "RadialOreTank", float oreRadius = 1.45f)
        {
            var root = new Vector3(0, 10, 0);
            const string tank = "Rockomax32.BW_1", dock = "dockingPort2_2";
            const float beamHalf = 1.598274f;
            var sb = new StringBuilder();
            sb.Append("ship = ").Append(name).Append("\nversion = 1.12.5\ndescription = KSPShipyard test craft\ntype = VAB\nsize = 9,6,9\n")
              .Append("steamPublishedFileId = 0\npersistentId = 1\nrot = 0,0,0,1\nmissionFlag = Squad/Flags/default\nvesselType = Ship\n");
            var tankLinks = new List<string> { dock };
            for (int i = 0; i < markers.Length; i++) tankLinks.Add("structuralIBeam2_" + (20 + i));
            const string pod = "mk1pod.v2_30"; string ore = orePart + "_31";
            bool stackedOre = orePart == "LargeTank";   // a 2.5 m tank goes under the pod (on the side it would tip the craft)
            if (crewAndOre) { tankLinks.Add(pod); if (!stackedOre) tankLinks.Add(ore); }
            Part(sb, tank, root, Quaternion.identity, Vector3.zero, 0, tankLinks,
                crewAndOre ? new[] { "top," + dock, "bottom," + pod } : new[] { "top," + dock }, null);
            if (crewAndOre)
            {
                // Mk1 pod (for an engineer) under the tank, radial Ore tank on the tank's side between two marker beams.
                var podPos = new Vector3(0, -1.86f - 0.6423756f, 0);
                Part(sb, pod, root + podPos, Quaternion.identity, podPos, 0, stackedOre ? new List<string> { ore } : new List<string>(),
                    stackedOre ? new[] { "top," + tank, "bottom," + ore } : new[] { "top," + tank }, null);
                if (stackedOre)
                {
                    var oreStack = podPos + new Vector3(0, -0.4050379f - 0.9f, 0);
                    Part(sb, ore, root + oreStack, Quaternion.identity, oreStack - podPos, 0, new List<string>(), new[] { "top," + pod }, null);
                }
                else
                {
                var radial = new Vector3(Mathf.Cos(60 * Mathf.Deg2Rad), 0, Mathf.Sin(60 * Mathf.Deg2Rad));
                var orePos = radial * oreRadius;
                Part(sb, ore, root + orePos, Quaternion.LookRotation(-radial, Vector3.up), orePos, 1, new List<string>(), new string[0], "srfAttach," + tank);
                }
            }
            Part(sb, dock, root + new Vector3(0, 1.86f, 0), Quaternion.identity, new Vector3(0, 1.86f, 0), 0, new List<string>(), new[] { "bottom," + tank }, null);
            var markerSpec = marker.Split('|');
            marker = markerSpec[0];
            string markerModules = markerSpec.Length < 2 ? null : MarkerModule(markerSpec[1]);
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
                Part(sb, marker + "_" + (10 + i), root + markerPos, Quaternion.FromToRotation(Vector3.up, dir), markerPos - beamPos, 1,
                    new List<string>(), new string[0], "srfAttach," + beamId, markerModules);
            }
            return sb.ToString();
        }

        static void Part(StringBuilder sb, string id, Vector3 pos, Quaternion rot, Vector3 attPos0, int attm, List<string> links, string[] attN, string srfN, string modules = null)
        {
            sb.Append("PART\n{\n\tpart = ").Append(id).Append("\n\tpartName = Part\n\tpersistentId = ").Append(1000 + Math.Abs(id.GetHashCode() % 100000))
              .Append("\n\tpos = ").Append(V(pos)).Append("\n\tattPos = 0,0,0\n\tattPos0 = ").Append(V(attPos0))
              .Append("\n\trot = ").Append(Q(rot)).Append("\n\tattRot = 0,0,0,1\n\tattRot0 = ").Append(Q(rot))
              .Append("\n\tmir = 1,1,1\n\tsymMethod = Radial\n\tautostrutMode = Off\n\trigidAttachment = False\n\tistg = 0\n\tresPri = 0\n\tdstg = 0\n\tsidx = -1\n\tsqor = -1\n\tsepI = 0\n\tattm = ")
              .Append(attm).Append("\n\tmodCost = 0\n\tmodMass = 0\n\tmodSize = 0,0,0\n");
            foreach (var l in links) sb.Append("\tlink = ").Append(l).Append('\n');
            foreach (var n in attN) sb.Append("\tattN = ").Append(n).Append('\n');
            if (srfN != null) sb.Append("\tsrfN = ").Append(srfN).Append('\n');
            sb.Append("\tEVENTS\n\t{\n\t}\n\tACTIONS\n\t{\n\t}\n\tPARTDATA\n\t{\n\t}\n");
            if (modules != null) sb.Append(modules);
            sb.Append("}\n");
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
            var av = FlightGlobals.ActiveVessel;
            L("  control state: scene " + HighLogic.LoadedScene + " isEditor " + HighLogic.LoadedSceneIsEditor + " controllable " + av.IsControllable + " level " + av.CurrentControlLevel
                + " crew " + av.GetCrewCount() + " commands [" + string.Join(", ", av.FindPartModulesImplementing<ModuleCommand>().ConvertAll(c => c.part.partInfo.name + " " + c.ModuleState + " crew " + c.part.protoModuleCrew.Count).ToArray()) + "]");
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
            if (controlled && !string.Join(" || ", pe.ConvertAll(x => x ?? "").ToArray()).Contains("Control from Here"))
            {
                // The stock entries' visibility is refreshed by the menu itself; read it once more after it settled.
                L("  port menu without the stock entries on first read; reading again");
                L("  control state now: controllable " + FlightGlobals.ActiveVessel.IsControllable + " pause " + FlightDriver.Pause + " timeScale " + Time.timeScale
                    + " locks [" + string.Join(", ", new List<string>(InputLockManager.lockStack.Keys).ToArray()) + "]");
                // Stock hides a part's flight entries while KSP's window is unfocused (FlightDriver's focus lock locks everything):
                // that's the desktop, not the mod. The test takes the lock off (KSP removes it itself on refocus).
                if (InputLockManager.lockStack.ContainsKey("flightDriver_ApplicationFocus"))
                {
                    L("  KSP's window is not focused (flightDriver_ApplicationFocus lock): removed for the check");
                    InputLockManager.RemoveControlLock("flightDriver_ApplicationFocus");
                }
                UIPartActionController.Instance.Deselect(true);
                yield return Wait(3, "port menu refresh");
                pe.Clear();
                yield return OpenPaw(port.part, pe);
            }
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
