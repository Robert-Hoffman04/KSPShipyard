using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KSPShipyard;
using UnityEngine;

// Bug-fix pass 12 (0.1.8), run on a copy of a real save (flag file "shipyard-dev-bf12" in the KSP root holding
// "saveFolder|saveName|portPartName"): a landed wheeled craft stays still after the design view closes (Exit and Begin),
// and the build area's up arrow follows the port's Build direction.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        static string Bf12Spec() { var f = Path.Combine(KSPUtil.ApplicationRootPath, "shipyard-dev-bf12"); return File.Exists(f) ? File.ReadAllText(f).Trim() : null; }

        /// <summary>Samples the vessel for `seconds` (real time, physics running): its speed over the ground, how far its root part
        /// moved from where it was at the start, and its angular speed. Returns max speed, displacement, max angular speed.</summary>
        IEnumerator Still(Vessel v, float seconds, string tag, float[] into)
        {
            var b = v.mainBody;
            var p0 = v.rootPart.transform.position;
            double lat = b.GetLatitude(p0), lon = b.GetLongitude(p0), alt = b.GetAltitude(p0);
            float maxV = 0, maxW = 0, maxD = 0; int minG = int.MaxValue, nW = 0; bool allLanded = true;
            float end = Time.realtimeSinceStartup + seconds, nextLog = 0;
            while (Time.realtimeSinceStartup < end)
            {
                yield return new WaitForFixedUpdate();
                if (v == null || v.rootPart == null) break;
                var start = b.GetWorldSurfacePosition(lat, lon, alt);
                float d = (float)((Vector3d)v.rootPart.transform.position - start).magnitude;
                float sv = (float)v.srfSpeed, w = v.angularVelocity.magnitude;
                maxV = Mathf.Max(maxV, sv); maxW = Mathf.Max(maxW, w); maxD = Mathf.Max(maxD, d);
                var wl = v.FindPartModulesImplementing<ModuleWheelBase>(); nW = wl.Count;
                minG = Math.Min(minG, wl.Count(x => x.isGrounded)); allLanded &= v.Landed;
                if (Time.realtimeSinceStartup >= nextLog)
                {
                    nextLog = Time.realtimeSinceStartup + 0.5f;
                    var wheels = v.FindPartModulesImplementing<ModuleWheelBase>();
                    L(tag + string.Format(" t+{0:F1}s: speed {1:F3} m/s, moved {2:F3} m, angular {3:F3} rad/s, landed {4}, wheels grounded {5}/{6}",
                        seconds - (end - Time.realtimeSinceStartup), sv, d, w, v.Landed, wheels.Count(x => x.isGrounded), wheels.Count));
                }
            }
            into[0] = maxV; into[1] = maxD; into[2] = maxW; into[3] = minG; into[4] = nW; into[5] = allLanded ? 1 : 0;
            L(tag + string.Format(": over {0} s max speed {1:F3} m/s, max displacement {2:F3} m, max angular {3:F3} rad/s, min wheels grounded {4}/{5}, always landed {6}", seconds, maxV, maxD, maxW, minG, nW, allLanded));
        }

        IEnumerator Bugfix12(string spec)
        {
            const string M = "BF12";
            var a = spec.Split('|');
            string folder = a[0], saveName = a[1], portName = a[2];
            Step(M + " load " + folder + "/" + saveName);
            yield return new WaitForSeconds(5);
            HighLogic.SaveFolder = folder;
            var game = GamePersistence.LoadGame(saveName, folder, true, false);
            if (game == null) throw new Exception("could not load " + folder + "/" + saveName);
            HighLogic.CurrentGame = game;
            FlightDriver.StartAndFocusVessel(game, game.flightState.activeVesselIdx);
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
            var v = FlightGlobals.ActiveVessel;
            v.ActionGroups.SetGroup(KSPActionGroup.Brakes, true);
            yield return Wait(15, "craft settles (brakes on)");
            L(M + " vessel '" + v.vesselName + "' " + v.situation + " " + v.parts.Count + " parts, " + v.FindPartModulesImplementing<ModuleWheelBase>().Count + " wheels");
            Step(M + " markers");
            foreach (var bearing in new[] { 45f, 135f, 225f, 315f }) SpawnPlacedMarker(v, 14, bearing);
            yield return Wait(10, "markers land");
            var port = PortOn(portName);
            if (port == null) throw new Exception("no shipyard port on a " + portName);
            L(M + " port " + port.part.partInfo.name + " free " + port.IsPortFree(out var why) + " " + why + "; build sideways " + port.buildSideways);
            port.buildSideways = false;
            yield return FocusKsp();

            // ---------------- item 1: the up arrow (real clicks on Show build area and the Build direction entry)
            Step(M + " up arrow");
            FlightCamera.fetch.SetTargetPart(port.part);
            Cam(22, 0.35f, 1.2f);
            yield return Wait(3, "camera on the port");
            var got = new List<string>();
            yield return PawButton(WorldToScreen, port.part, t => t.StartsWith("Show build area"), M + " show", got);
            if (!port.AreaShown) { L(M + " Show build area not clicked; showing directly"); port.ShowBuildArea(); }
            yield return Wait(2, "area");
            var arrow = GameObject.Find("KSPShipyard design up arrow");
            port.GetDesignFrame(out _, out var dfr);
            Check(arrow != null, M + " 1: the up arrow is drawn with the build area");
            if (arrow != null)
            {
                var mf = arrow.GetComponentInChildren<MeshFilter>();
                var tip = arrow.transform.TransformPoint(mf.sharedMesh.vertices[2]) - arrow.transform.TransformPoint(mf.sharedMesh.vertices[0]);
                L(M + " along: arrow direction " + tip.normalized.ToString("F2") + ", design up " + (dfr * Vector3.up).ToString("F2"));
                Check(Vector3.Angle(tip, dfr * Vector3.up) < 5, M + " 1: along the port, the arrow points the design view's up");
            }
            Shot("bf12-arrow-along");
            yield return Wait(1, "shot");
            yield return PawButton(WorldToScreen, port.part, t => t.StartsWith("Build direction"), M + " direction", got);
            if (!port.buildSideways) { L(M + " direction entry not clicked; toggling directly"); port.ToggleBuildOrientation(); }
            yield return Wait(2, "arrow");
            arrow = GameObject.Find("KSPShipyard design up arrow");
            port.GetDesignFrame(out _, out dfr);
            if (arrow != null)
            {
                var mf = arrow.GetComponentInChildren<MeshFilter>();
                var tip = arrow.transform.TransformPoint(mf.sharedMesh.vertices[2]) - arrow.transform.TransformPoint(mf.sharedMesh.vertices[0]);
                L(M + " sideways: arrow direction " + tip.normalized.ToString("F2") + ", design up " + (dfr * Vector3.up).ToString("F2"));
                Check(Vector3.Angle(tip, dfr * Vector3.up) < 5, M + " 1: sideways, the arrow follows the toggle and points the design view's up");
            }
            else Check(false, M + " 1: sideways, the arrow follows the toggle");
            Shot("bf12-arrow-sideways");
            yield return Wait(1, "shot");
            port.HideBuildArea();
            yield return Wait(1, "hidden");

            // ---------------- item 2: still after Exit
            Step(M + " still before");
            var r = new float[6];
            yield return Still(v, 6, M + " before", r);
            Step(M + " open");
            FlightCamera.fetch.SetTargetPart(port.part);
            Cam(14, 0.3f, 1.2f);
            yield return Wait(2, "camera");
            yield return PawButton(WorldToScreen, port.part, t => t.StartsWith("Design craft"), M + " open", got);
            if (got.Count == 0 && !EditorHost.Hosting) { L(M + " no Design entry clicked; opening directly"); port.DesignCraftHere(); }
            yield return WaitReady(M + " open");
            yield return Wait(15, "in the design view");
            yield return ClickExit(M + " exit");
            Step(M + " still after Exit");
            yield return Still(v, 10, M + " after Exit", r);
            Shot("bf12-after-exit");
            Check(r[3] >= r[4] && r[5] > 0 && r[2] < 0.1f, M + string.Format(" 2: the craft stays put after Exit (wheels grounded min {0}/{1}, always landed {2}, max angular {3:F3} rad/s, max speed {4:F3} m/s, moved {5:F3} m)", r[3], r[4], r[5] > 0, r[2], r[0], r[1]));

            // ---------------- item 2: still after Begin
            Step(M + " begin");
            FlightCamera.fetch.SetTargetPart(port.part);
            Cam(14, 0.3f, 1.2f);
            yield return Wait(2, "camera");
            yield return PawButton(WorldToScreen, port.part, t => t.StartsWith("Design craft"), M + " open 2", got);
            if (got.Count == 0 && !EditorHost.Hosting) { L(M + " no Design entry clicked; opening directly"); port.DesignCraftHere(); }
            yield return WaitReady(M + " open 2");
            var el = EditorLogic.fetch;
            var root = EditorLogic.RootPart;
            var made = new List<Part>();
            yield return PickAndAttach("trussPiece1x", h => StackNodes(h, "bottom", root, port.DockingNode.referenceNode.id), 0, made);
            foreach (var p in el.ship.parts) if (p != root) foreach (PartResource pr in p.Resources) pr.amount = 0;
            ShipyardConfig.Settings.Materials.Clear();   // the rover carries no Ore; the cost is not what this checks
            var ds = DesignSession.Instance;
            ds.Check();
            yield return Wait(10, "in the design view");
            L(M + " design: " + (el.ship.parts.Count - 1) + " part(s); reasons [" + string.Join(" | ", ds.BlockReasons.ToArray()) + "]");
            yield return FocusKsp();
            yield return OsClick(ScreenCenter(el.launchBtn.gameObject), false);
            yield return WaitClosed(M + " begin");
            var job = DesignSession.LastBegun;
            L(M + " begun: " + (job != null ? job.Describe() : "none"));
            yield return Still(v, 10, M + " after Begin", r);
            Shot("bf12-after-begin");
            Check(job != null, M + " 2: Begin started the job");
            Check(r[3] >= r[4] && r[5] > 0 && r[2] < 0.1f, M + string.Format(" 2: the craft stays put after Begin (wheels grounded min {0}/{1}, always landed {2}, max angular {3:F3} rad/s, max speed {4:F3} m/s, moved {5:F3} m)", r[3], r[4], r[5] > 0, r[2], r[0], r[1]));
            foreach (var line in m4Results) L("summary " + line);
        }
    }
}
