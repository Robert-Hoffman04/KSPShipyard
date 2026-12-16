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
        const string StandLampPart = "groundLight2";     // Work Lamp - Stand
        const string GroundMarker = StandLampPart + "|Ground";     // ground stakes: the stand lamp
        static string MarkerModule(string type) => "\tMODULE\n\t{\n\t\tname = ModuleLight\n\t\tisOn = False\n\t}\n" + "\tMODULE\n\t{\n\t\tname = ModuleBuildMarker\n\t\tmarkerType = " + type + "\n\t}\n";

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
            var sf = SfSpec();
            if (sf != null)
            {
                SceneManager.sceneLoaded += OnSceneLoaded;
                var rs = ScaffoldFit(sf);
                while (rs.MoveNext()) yield return rs.Current;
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
            if (Flag("shipyard-dev-sitekeep")) { SceneManager.sceneLoaded += OnSceneLoaded; yield return SiteKeepTest(); yield break; }
            if (Flag("shipyard-dev-flowfix")) { SceneManager.sceneLoaded += OnSceneLoaded; yield return FlowFixTest(); yield break; }
            if (Flag("shipyard-dev-sitearea")) { SceneManager.sceneLoaded += OnSceneLoaded; yield return SiteAreaTest(); yield break; }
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
            string groundCraft = Path.Combine(shipDir, "ShipyardTestGround.craft");
            // Ground: 3 ground markers on horizontal beams near the bottom of the tank.
            File.WriteAllText(groundCraft, BuildCraft("ShipyardTestGround", GroundMarker, new[] {
                (0f, -1.5f, 0f), (120f, -1.5f, 0f), (240f, -1.5f, 0f) }));
            L("wrote " + groundCraft);

            SceneManager.sceneLoaded += OnSceneLoaded;
            if (Flag("shipyard-dev-ghissues")) { yield return GithubIssues(); yield break; }
            if (Flag("shipyard-dev-immersive")) { yield return Immersive(groundCraft); yield break; }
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

        Vector3 camLocalPos; Quaternion camLocalRot; float camFov, camNear;

        void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            L("scene loaded: '" + scene.name + "' mode " + mode);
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

        /// <summary>Regression check: the docking port's PAW opens in flight with the stock docking entries and ours.</summary>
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
