using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using KSPShipyard;
using UnityEngine;

// Test-instance only: creates a sandbox save, launches generated test craft and screenshots the build area
// (orbital hull in orbit, ground prism on the launch pad with on-craft and placed markers). Not shipped.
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
            L("wrote " + orbitalCraft + " and " + groundCraft);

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
        static string BuildCraft(string name, string marker, (float angle, float y, float elev)[] markers)
        {
            var root = new Vector3(0, 10, 0);
            const string tank = "Rockomax32.BW_1", dock = "dockingPort2_2";
            const float beamHalf = 1.598274f;
            var sb = new StringBuilder();
            sb.Append("ship = ").Append(name).Append("\nversion = 1.12.5\ndescription = KSPShipyard test craft\ntype = VAB\nsize = 9,6,9\n")
              .Append("steamPublishedFileId = 0\npersistentId = 1\nrot = 0,0,0,1\nmissionFlag = Squad/Flags/default\nvesselType = Ship\n");
            var tankLinks = new List<string> { dock };
            for (int i = 0; i < markers.Length; i++) tankLinks.Add("structuralIBeam2_" + (20 + i));
            Part(sb, tank, root, Quaternion.identity, Vector3.zero, 0, tankLinks, new[] { "top," + dock }, null);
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
