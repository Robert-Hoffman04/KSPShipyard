using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using KSPShipyard;
using KSPShipyard.Geometry;
using UnityEngine;

// 0.1.7: the Flood marker (the enclosed space around it is the build area; a leak is shown and blocks) and building sideways
// (the port's design frame turned 90°). Real mouse and keyboard input for every UI interaction.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        const string FloodMarker = MarkerPart + "|Flood|LampOnly";
        const string BayName = "ServiceBay.250.v2", BayId = "ServiceBay.250.v2_50", CapId = "Rockomax8BW_51";
        const string SmallTank = "fuelTankSmallFlat", LongTank = "fuelTank", RcsName = "RCSBlock.v2";

        /// <summary>
        /// The Flood yard: X200-32 tank (root), a 2.5 m service bay on it (doors closed, toggled by action group 1), a
        /// Clamp-O-Tron on the bay's inner bottom node facing up into the bay, an X200-8 tank capping the bay, a Flood marker
        /// (lamp head) on the bay's inner floor beside the port, a Mk1 pod under the tank and a radial Ore tank.
        /// </summary>
        static string FloodYardCraft(string name, bool onWall = false)
        {
            var root = new Vector3(0, 10, 0);
            const string tank = "Rockomax32.BW_1", dock = "dockingPort2_2", pod = "mk1pod.v2_30", ore = "RadialOreTank_31", marker = "KSPShipyard.Marker_10";
            var sb = new StringBuilder();
            sb.Append("ship = ").Append(name).Append("\nversion = 1.12.5\ndescription = KSPShipyard flood test craft\ntype = VAB\nsize = 9,6,9\n")
              .Append("steamPublishedFileId = 0\npersistentId = 1\nrot = 0,0,0,1\nmissionFlag = Squad/Flags/default\nvesselType = Ship\n");
            Part(sb, tank, root, Quaternion.identity, Vector3.zero, 0, new List<string> { BayId, pod, ore }, new[] { "top," + BayId, "bottom," + pod }, null);
            var podPos = new Vector3(0, -1.86f - 0.6423756f, 0);
            Part(sb, pod, root + podPos, Quaternion.identity, podPos, 0, new List<string>(), new[] { "top," + tank }, null);
            var radial = new Vector3(Mathf.Cos(60 * Mathf.Deg2Rad), 0, Mathf.Sin(60 * Mathf.Deg2Rad));
            Part(sb, ore, root + radial * 1.45f, Quaternion.LookRotation(-radial, Vector3.up), radial * 1.45f, 1, new List<string>(), new string[0], "srfAttach," + tank);
            var bayPos = new Vector3(0, 1.86f + 0.65f, 0);
            Part(sb, BayId, root + bayPos, Quaternion.identity, bayPos, 0, new List<string> { dock, CapId, marker }, new[] { "bottom," + tank, "top," + CapId, "bottom2," + dock }, null,
                "\tMODULE\n\t{\n\t\tname = ModuleAnimateGeneric\n\t\tisEnabled = True\n\t\tACTIONS\n\t\t{\n\t\t\tToggleAction\n\t\t\t{\n\t\t\t\tactionGroup = Custom01\n\t\t\t}\n\t\t}\n\t}\n");
            var dockPos = bayPos + new Vector3(0, -0.55f, 0);
            Part(sb, dock, root + dockPos, Quaternion.identity, dockPos - bayPos, 0, new List<string>(), new[] { "bottom," + BayId }, null);
            var capPos = bayPos + new Vector3(0, 0.65f + 0.455f, 0);
            Part(sb, CapId, root + capPos, Quaternion.identity, capPos - bayPos, 0, new List<string>(), new[] { "bottom," + BayId }, null);
            var spec = FloodMarker.Split('|');
            // On the bay's inner floor (its bottom bulkhead, at the inner node bottom2) beside the port, pointing up into the bay:
            // the lamp is in the space above the port, not in the pocket between the tank top and the floor.
            // onWall: on the bay's inside wall (its doors) at mid height, pointing in across the bay.
            var mPos = onWall ? bayPos + new Vector3(1.15f, 0, 0) : bayPos + new Vector3(0.85f, -0.55f, 0);
            Part(sb, marker, root + mPos, onWall ? Quaternion.LookRotation(-Vector3.right, Vector3.up) : Quaternion.LookRotation(Vector3.up, Vector3.forward), mPos - bayPos, 1, new List<string>(), new string[0], "srfAttach," + BayId,
                "\tMODULE\n\t{\n\t\tname = ModuleB9PartSwitch\n\t\tmoduleID = KSPShipyardMarkerType\n\t\tcurrentSubtype = " + spec[1] + "\n\t}\n"
                + "\tMODULE\n\t{\n\t\tname = ModuleB9PartSwitch\n\t\tmoduleID = KSPShipyardMarkerStand\n\t\tcurrentSubtype = " + spec[2] + "\n\t}\n");
            return sb.ToString();
        }

        /// <summary>Logs the colliders of the parts around the space (port frame), to see what closes it or leaks.</summary>
        void DumpColliders(string tag, IEnumerable<Part> parts, ModuleShipyardPort port)
        {
            port.GetFrame(out var fp, out var fr);
            var toLocal = Matrix4x4.TRS(fp, fr, Vector3.one).inverse;
            foreach (var p in parts)
            {
                if (p == null || p.partInfo == null) continue;
                var sb = new StringBuilder();
                foreach (var c in p.GetComponentsInChildren<Collider>(true))
                {
                    if (c.GetComponentInParent<Part>() != p) continue;
                    var b = c.bounds;
                    int tris = c is MeshCollider mc && mc.sharedMesh != null ? (mc.sharedMesh.isReadable ? mc.sharedMesh.triangles.Length / 3 : -1) : 0;
                    sb.Append(" [").Append(c.name).Append(' ').Append(c.GetType().Name).Append(c.enabled ? "" : " off").Append(c.gameObject.activeInHierarchy ? "" : " inactive")
                      .Append(c.isTrigger ? " trigger" : "").Append(tris != 0 ? " tris " + tris : "").Append(c is MeshCollider m2 && m2.convex ? " convex" : "")
                      .Append(" at ").Append(toLocal.MultiplyPoint3x4(b.center).ToString("F2")).Append(" size ").Append(b.size.ToString("F2")).Append(']');
                }
                L(tag + " colliders of " + p.partInfo.name + ":" + sb);
            }
        }

        static Part FindPart(IEnumerable<Part> parts, string name) => parts.FirstOrDefault(p => p != null && p.partInfo != null && p.partInfo.name == name);

        /// <summary>Hides (or shows again) the renderers of the parts around the space, so a screenshot shows the outline inside.</summary>
        static void SeeInside(IEnumerable<Part> parts, bool hide)
        {
            foreach (var p in parts)
                if (p != null && (p.partInfo.name == BayName || p.partInfo.name == "Rockomax8BW"))
                    foreach (var r in p.GetComponentsInChildren<Renderer>(true)) r.enabled = !hide;
        }

        /// <summary>The flight report once the flood computation has finished.</summary>
        IEnumerator WaitFlood(ModuleShipyardPort port, BuildAreaReport[] into, float timeout = 20)
        {
            float t = Time.realtimeSinceStartup;
            ScanAll(port.vessel.parts);
            while (true)
            {
                var r = BuildAreaCollector.Collect(port, ShipyardConfig.Settings);
                bool busy = FloodArea.Busy || (r.Flood != null && r.Flood.Pending);
                into[0] = r;
                if (!busy || Time.realtimeSinceStartup - t > timeout) break;
                yield return new WaitForSecondsRealtime(0.25f);
            }
            // One more pass picks up a result that finished in between.
            yield return new WaitForSecondsRealtime(0.3f);
            into[0] = BuildAreaCollector.Collect(port, ShipyardConfig.Settings);
            L("  flood report: " + into[0].Summary());
        }

        /// <summary>0.1.10: nothing scans by itself; BF11 scans the craft's Flood markers where it used to wait for the sweep.</summary>
        static void ScanAll(IEnumerable<Part> parts)
        {
            foreach (var m in parts.Where(p => p != null).SelectMany(p => p.FindModulesImplementing<ModuleBuildMarker>()))
                if (m.Type == MarkerType.Flood) m.ScanVolume();
        }

        IEnumerator Bugfix11(string floodCraft)
        {
            const string M = "BF11";
            var rep = new BuildAreaReport[1];
            var got = new List<string>();

            // ---------------- the stock VAB preview: the bay capped (valid) and open at the top (leak, real clicks)
            Step(M + " stock VAB");
            if (HighLogic.LoadedScene != GameScenes.SPACECENTER) { HighLogic.LoadScene(GameScenes.SPACECENTER); yield return WaitScene(GameScenes.SPACECENTER); yield return Wait(3, "space center"); }
            stockEditorVisit = true;
            EditorDriver.StartEditor(EditorFacility.VAB);
            yield return WaitScene(GameScenes.EDITOR);
            yield return Wait(6, "editor");
            yield return FocusKsp();
            var gotIt = FindText(t => t.Contains("Got it"));
            if (gotIt != null) { var btn = gotIt.GetComponentInParent<UnityEngine.UI.Button>(); ClickUi(btn != null ? btn.gameObject : gotIt.gameObject); yield return Wait(2, "dialog"); }
            var el = EditorLogic.fetch;
            EditorLogic.LoadShipFromFile(floodCraft);
            yield return Wait(3, "craft loaded");
            var eport = el.ship.parts.Select(p => p.FindModuleImplementing<ModuleShipyardPort>()).FirstOrDefault(m => m != null);
            var mk = el.ship.parts.Select(p => p.FindModuleImplementing<ModuleBuildMarker>()).FirstOrDefault(m => m != null);
            Check(mk != null && mk.Type == MarkerType.Flood && mk.markerTypeDisplay == "Flood", M + " marker: the third Marker type variant is Flood (" + (mk != null ? mk.Type + ", shown '" + mk.markerTypeDisplay + "'" : "no marker") + ")");
            var light = mk != null ? mk.part.FindModuleImplementing<ModuleLight>() : null;
            Check(light != null && light.lightG > 0.9f && light.lightR < 0.5f && light.lightB < 0.5f, M + " marker: the Flood marker's light is green (" + (light != null ? light.lightR + "," + light.lightG + "," + light.lightB : "-") + ")");
            if (eport == null) { Check(false, M + " stock VAB: the flood craft has a build port"); yield break; }
            DumpColliders(M + " vab", el.ship.parts, eport);
            // Valid: the port is inside the closed bay (no click reaches it), so the preview is shown the way its menu entry does.
            ScanAll(el.ship.parts);
            ShipyardEditorArea.Instance.Show(eport);
            float t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < 15 && !ShipyardEditorArea.Instance.Reports.Any(r => r.Mode == BuildMode.Flood && r.Flood != null && !r.Flood.Pending)) yield return Wait(0.5f, "flood");
            yield return Wait(1, "drawn");
            var er = ShipyardEditorArea.Instance.Reports.FirstOrDefault(r => r.Mode == BuildMode.Flood);
            var vis = ShipyardEditorArea.Instance.Visuals.FirstOrDefault(v => v != null);
            Check(er != null && er.Ok && er.Result.Volume is FloodVolume fvE && fvE.Volume > 1 && vis != null && vis.transform.Find("outline") != null,
                M + " stock VAB: the closed bay's space is the build area, outline drawn (" + (er != null ? er.Summary() : "no report") + ")");
            SeeInside(el.ship.parts, true);
            yield return Wait(0.5f, "see inside");
            Shot("bf11-vab-flood-valid");
            yield return Wait(0.5f, "shot");
            SeeInside(el.ship.parts, false);
            ShipyardEditorArea.Instance.Hide();
            // The bay has its own bulkheads at both ends, so the way out is its doors: opened with a real click on the bay's Open.
            var vab = EditorCamera.Instance != null ? EditorCamera.Instance.GetComponent<VABCamera>() : null;
            if (vab != null) { vab.camPitch = 0.15f; vab.camHdg = 0.6f; vab.scrollHeight = eport.part.transform.position.y; }
            yield return Wait(2, "camera");
            var cam = el.editorCamera;
            var ebay = FindPart(el.ship.parts, BayName);
            yield return PawButton(w => (Vector2)cam.WorldToScreenPoint(w), ebay, t => t.Trim() == "Open", M + " vab open doors", got);
            yield return Wait(4, "doors open");
            var eanim = ebay.FindModuleImplementing<ModuleAnimateGeneric>();
            L(M + " vab doors: animTime " + eanim.animTime.ToString("F2"));
            // Close in and around the bay until a click point sees the port through the open doors.
            foreach (float hdg in new[] { 2.2f, 0.6f, -1.0f, 3.8f })
            {
                if (vab != null) { vab.camPitch = 0.3f; vab.camHdg = hdg; HarmonyLib.AccessTools.Field(typeof(VABCamera), "distance").SetValue(vab, Mathf.Max(vab.minDistance, 6f)); }
                yield return Wait(2, "camera");
                yield return PawButton(w => (Vector2)cam.WorldToScreenPoint(w), eport.part, t => t.StartsWith("Show build area"), M + " vab show leak", got);
                if (got.Count > 0) break;
            }
            ScanAll(el.ship.parts);
            t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < 15 && !ShipyardEditorArea.Instance.Reports.Any(r => r.Mode == BuildMode.Flood && r.Flood != null && !r.Flood.Pending)) yield return Wait(0.5f, "flood");
            yield return Wait(1, "drawn");
            er = ShipyardEditorArea.Instance.Reports.FirstOrDefault(r => r.Mode == BuildMode.Flood);
            vis = ShipyardEditorArea.Instance.Visuals.FirstOrDefault(v => v != null);
            Check(got.Count == 1 && er != null && !er.Ok && er.Result.Problem == BuildAreaProblem.Leak && er.Problems.Any(p => p.Contains("leaks")) && vis != null && vis.transform.Find("leak") != null && vis.transform.Find("leak path") != null,
                M + " stock VAB: with the doors opened by a real click, a real click on Show build area shows the leak (red way out and ball) and the reason (" + (er != null ? er.Summary() + " | " + string.Join(" | ", er.Problems.ToArray()) : "no report") + ")");
            if (er != null && er.Flood != null && er.Flood.LeakPoints.Count > 0)
            {
                var lp = er.Flood.LeakPoints[0];
                double rad = Math.Sqrt(lp.X * lp.X + lp.Z * lp.Z);
                L(M + " leak point in the port frame " + lp + " (bay inside y -0.1 to 1.1, wall radius about 1.25)");
                Check(lp.Y > -0.3 && lp.Y < 1.3 && rad > 0.8 && rad < 1.9, M + " stock VAB: the leak is marked at the bay's open doors (port frame " + lp + ", " + rad.ToString("F2") + " m off the axis)");
            }
            Shot("bf11-vab-flood-leak");
            yield return Wait(0.5f, "shot");
            ShipyardEditorArea.Instance.Hide();
            stockEditorVisit = false;

            // ---------------- flight, landed: doors open (leak, blocked) and closed (valid), real keys and clicks
            Step(M + " flight landed");
            yield return LaunchYard(floodCraft);
            yield return FocusKsp();
            var port = Port();
            var vessel = port.vessel;
            yield return WaitFlood(port, rep);
            Check(rep[0].Mode == BuildMode.Flood && rep[0].Ok && rep[0].Flood.Volume.Volume > 1, M + " landed: the closed bay is the build area (" + rep[0].Summary() + ")");
            DumpColliders(M + " flight", vessel.parts, port);
            int started = FloodArea.Started;
            var idle = new FrameStats();
            yield return MeasureFrames(5, idle);
            var r2 = BuildAreaCollector.Collect(port, ShipyardConfig.Settings);
            Check(FloodArea.Started == started && r2.Ok, M + " perf: no recompute while the craft doesn't change (" + (FloodArea.Started - started) + " computations in 5 s; frames " + idle + ")");

            Cam(9, 0.15f, 2.2f);
            var bay = FindPart(vessel.parts, BayName);
            var anim = bay != null ? bay.FindModuleImplementing<ModuleAnimateGeneric>() : null;
            yield return OsKey(KeyCode.Alpha1);
            yield return Wait(4, "doors open");
            L(M + " doors: animTime " + (anim != null ? anim.animTime.ToString("F2") : "-"));
            yield return WaitFlood(port, rep);
            yield return PawButton(WorldToScreen, port.part, t => t.StartsWith("Show build area"), M + " show leak", got);
            yield return Wait(1.5f, "drawn");
            var fr = ShipyardFlight.Instance.Report;
            var root = GameObject.Find("KSPShipyard BuildArea");
            Check(anim != null && anim.animTime > 0.9f && got.Count == 1 && fr != null && fr.Mode == BuildMode.Flood && !fr.Ok && fr.Result.Problem == BuildAreaProblem.Leak
                && root != null && root.transform.Find("leak") != null,
                M + " landed: doors opened with the real key 1, a real click on Show build area shows the leak in the outline (" + (fr != null ? fr.Summary() : "no report") + ")");
            var pre = DesignSession.PreChecks(port, out _);
            Check(pre.Any(p => p.Contains("leaks")) && !port.Events[nameof(ModuleShipyardPort.DesignCraftHere)].active,
                M + " landed: the leak blocks construction with its reason ([" + string.Join(" | ", pre.ToArray()) + "]; Design craft here hidden)");
            Shot("bf11-flight-leak");
            yield return Wait(0.5f, "shot");

            // Build direction: a real click on the port's new entry, kept open for the Design entry once the doors close.
            yield return PawButton(WorldToScreen, port.part, t => t.StartsWith("Build direction"), M + " sideways", got, keepOpen: true);
            yield return Wait(1, "toggled");
            Check(got.Count == 1 && port.buildSideways, M + " sideways: a real click on 'Build direction: along the port' turns it to sideways (" + port.buildSideways + ")");
            yield return OsKey(KeyCode.Alpha1);
            yield return Wait(5, "doors closed");
            yield return WaitFlood(port, rep);
            yield return Wait(1.5f, "redrawn");
            fr = ShipyardFlight.Instance.Report;
            root = GameObject.Find("KSPShipyard BuildArea");
            Check(anim != null && anim.animTime < 0.1f && fr != null && fr.Ok && root != null && root.transform.Find("outline") != null && root.transform.Find("leak") == null,
                M + " landed: doors closed with the real key 1, the outline of the filled space replaces the leak (" + (fr != null ? fr.Summary() : "no report") + ")");
            SeeInside(vessel.parts, true);
            yield return Wait(0.5f, "see inside");
            Shot("bf11-flight-valid");
            yield return Wait(0.5f, "shot");
            SeeInside(vessel.parts, false);
            yield return Wait(2, "design entry");
            // A real click on Design craft here in the menu still open.
            var ctl = UIPartActionController.Instance;
            var w = ctl.windows.Find(x => x != null && x.part == port.part);
            UIPartActionButton design = null;
            if (w != null) foreach (var it in w.ListItems) if (it is UIPartActionButton b && it.gameObject.activeInHierarchy && Texts(it).Trim().StartsWith("Design craft")) design = b;
            L(M + " open menu " + (w != null) + ", Design entry " + (design != null));
            if (design != null) yield return OsClick(ScreenCenter(design.button.gameObject), false);
            else { L(M + ": no Design entry in the open menu; opening directly"); port.DesignCraftHere(); }
            yield return WaitReady(M + " design");

            // ---------------- the design view, sideways
            Step(M + " design sideways");
            el = EditorLogic.fetch;
            var eroot = EditorLogic.RootPart;
            var frame = EditorHost.Frame;
            port.GetFrame(out var fp, out var portRot);
            var axis = portRot * Vector3.up;
            Check(design != null, M + " design: a real click on Design craft here opened the design view");
            Check(frame != null && Mathf.Abs(Vector3.Dot(frame.up, axis)) < 0.01f && Vector3.Dot(frame.forward, axis) < -0.99f,
                M + " design: the frame's up is square to the port's axis (dot " + (frame != null ? Vector3.Dot(frame.up, axis).ToString("F3") : "-") + "; the port's axis along the frame's -Z)");
            var flightCam = FlightCamera.fetch.mainCamera.transform;
            Check(Vector3.Dot(flightCam.up, frame.up) > 0.5f, M + " design: the camera stands upright in the frame (dot " + Vector3.Dot(flightCam.up, frame.up).ToString("F2") + ")");
            // A real click on a part icon: the held part is upright in the frame (not along the port's axis).
            yield return FocusKsp();
            var icon = FindObjectsOfType<KSP.UI.Screens.EditorPartIcon>().FirstOrDefault(i => i.gameObject.activeInHierarchy && !i.isGrey && i.partInfo != null);
            if (icon != null) { yield return OsClick(ScreenCenter(icon.gameObject), false); yield return Wait(1, "grab"); }
            var held = EditorLogic.SelectedPart;
            float upAngle = held != null ? Vector3.Angle(held.transform.up, frame.up) : -1;
            Check(held != null && upAngle < 1f, M + " design: a part taken from the list with a real click stands on the frame's up (" + (held != null ? held.partInfo.name + ", " + upAngle.ToString("F1") + "°" : "nothing held") + ")");
            if (held != null)
            {
                var before = held.transform.rotation;
                yield return OsKey(KeyCode.W);
                yield return Wait(1, "rotated");
                var turn = held.transform.rotation * Quaternion.Inverse(before);
                turn.ToAngleAxis(out float ang, out Vector3 ax);
                float axisUp = Mathf.Abs(Vector3.Dot(ax.normalized, frame.up));
                Check(Mathf.Abs(ang - 90) < 2 && axisUp < 0.05f && Mathf.Abs(Vector3.Dot(held.transform.up, frame.up)) < 0.05f,
                    M + " design: a real W turns the held part 90° about a horizontal axis of the frame (" + ang.ToString("F1") + "° about an axis " + axisUp.ToString("F2") + " along the frame's up)");
                yield return OsClick(ScreenCenter(icon.gameObject), false);   // dropped on the list: deleted, as stock
                yield return Wait(1, "dropped");
            }
            string nodeId = port.DockingNode.referenceNode.id;
            var made = new List<Part>();
            yield return PickAndAttach(SmallTank, h => StackNodes(h, "bottom", eroot, nodeId), 0, made);
            var small = made.FirstOrDefault();
            yield return PickAndAttach(RcsName, h => SurfaceOn(h, small, Vector3.Cross(axis, frame.up).normalized), 1, made);
            var rcs = made.ToList();
            Vector3 mid = rcs.Count == 2 ? (rcs[0].transform.position + rcs[1].transform.position) / 2 : Vector3.zero;
            float off = small != null ? Vector3.ProjectOnPlane(mid - small.transform.position, small.transform.up).magnitude : -1;
            Check(rcs.Count == 2 && off < 0.05f, M + " design: radial symmetry places the pair around the tank's axis (" + rcs.Count + " parts, midpoint " + off.ToString("F3") + " m off the axis)");
            var ds = DesignSession.Instance;
            ds.Check();
            yield return Wait(1, "check");
            Check(ds.Context.Mode == BuildMode.Flood && ds.Volume is FloodVolume && ds.OutsideParts.Count == 0,
                M + " design: the tank and RCS inside the bay are in the flood area (outside [" + string.Join(", ", ds.OutsideParts.Select(p => p.partInfo.name).ToArray()) + "])");
            yield return PickAndAttach(LongTank, h => StackNodes(h, "bottom", small, "top"), 0, made);
            var lng = made.FirstOrDefault();
            ds.Check();
            yield return Wait(1.5f, "check");
            Check(lng != null && ds.OutsideParts.Contains(lng) && ds.OutsideParts.Count == 1 && ds.BlockReasons.Any(b => b.Contains("outside")),
                M + " design: a long tank through the bay's cap turns red and blocks (outside [" + string.Join(", ", ds.OutsideParts.Select(p => p.partInfo.name).ToArray()) + "], reasons [" + string.Join(" | ", ds.BlockReasons.ToArray()) + "])");
            SeeInside(FlightGlobals.ActiveVessel.parts, true);
            yield return Wait(0.5f, "see inside");
            Shot("bf11-design-sideways-outside");
            yield return Wait(0.5f, "shot");
            SeeInside(FlightGlobals.ActiveVessel.parts, false);
            if (lng != null) RemovePart(lng);
            foreach (var p in el.ship.parts) if (p != eroot) foreach (PartResource r in p.Resources) r.amount = 0;
            ds.Check();
            yield return Wait(1, "check");
            L(M + " design: reasons [" + string.Join(" | ", ds.BlockReasons.ToArray()) + "] cost [" + Fmt(ds.Cost.Total) + "]");
            yield return FocusKsp();
            yield return OsClick(ScreenCenter(el.launchBtn.gameObject), false);
            yield return WaitClosed(M + " begin");
            yield return Wait(3, "charged");
            var job = DesignSession.LastBegun;
            Check(job != null && job.State == JobState.Running, M + " begin: a real click on Begin started the job (" + (job != null ? job.Describe() : "none") + ")");
            if (job == null) yield break;
            var jdesign = job.Design.CreateCopy();

            Step(M + " spawn sideways");
            port = Port(); vessel = port.vessel;
            int partsBefore = vessel.parts.Count;
            var ob = new Orbit(vessel.orbit);
            yield return CompleteAtWarp(job, 6);
            yield return Wait(1, "spawned");
            yield return SpawnChecks(M + " sideways landed", Port(), jdesign, partsBefore, ob, true);
            // Exactly as designed: every part's pose relative to the port equals the design's (saved relative to the port).
            var res = ShipyardSpawner.Last;
            float maxPos = 0, maxRot = 0; int matched = 0;
            if (res != null && res.Parts != null)
            {
                var pt = port.part.transform;
                var nodes = jdesign.GetNodes("PART").Skip(1).ToList();
                foreach (var p in res.Parts)
                {
                    var lp = pt.InverseTransformPoint(p.transform.position);
                    var lr = Quaternion.Inverse(pt.rotation) * p.transform.rotation;
                    float best = float.MaxValue, bestRot = 0;
                    foreach (var n in nodes.Where(n => PartName(n) == p.partInfo.name))
                    {
                        float d = (KSPUtil.ParseVector3(n.GetValue("pos")) - lp).magnitude;
                        if (d < best) { best = d; bestRot = Quaternion.Angle(KSPUtil.ParseQuaternion(n.GetValue("rot")), lr); }
                    }
                    if (best < float.MaxValue) { matched++; maxPos = Mathf.Max(maxPos, best); maxRot = Mathf.Max(maxRot, bestRot); }
                }
            }
            Check(res != null && matched == res.Parts.Count && matched > 0 && maxPos < 0.05f && maxRot < 1f,
                M + " spawn: every part sits on the port exactly as designed sideways (" + matched + " parts, max " + maxPos.ToString("F3") + " m, " + maxRot.ToString("F2") + "°)");
            Cam(12, 0.2f, 2.2f);
            SeeInside(vessel.parts, true);
            yield return Wait(0.5f, "see inside");
            Shot("bf11-spawned-sideways");
            yield return Wait(0.5f, "shot");
            SeeInside(vessel.parts, false);

            // ---------------- orbit: the same space is the build area in space
            Step(M + " orbit");
            yield return LaunchYard(floodCraft);
            var home = FlightGlobals.GetHomeBody();
            for (int attempt = 0; attempt < 3; attempt++)
            {
                FlightGlobals.fetch.SetShipOrbit(FlightGlobals.Bodies.IndexOf(home), 0, home.Radius + 100000, 0, 0, 0, 0, 0);
                yield return Wait(12, "orbit settle");
                var av = FlightGlobals.ActiveVessel;
                if (av != null && av.situation == Vessel.Situations.ORBITING && av.orbit.PeA > home.atmosphereDepth) break;
            }
            yield return Wait(3, "orbit");
            port = Port(); vessel = port.vessel;
            yield return WaitFlood(port, rep);
            ShipyardFlight.Instance.Show(port);
            yield return Wait(1.5f, "drawn");
            root = GameObject.Find("KSPShipyard BuildArea");
            Check(vessel.situation == Vessel.Situations.ORBITING && rep[0].Mode == BuildMode.Flood && rep[0].Ok && root != null && root.transform.Find("outline") != null,
                M + " orbit: the closed bay is the build area in orbit, outline drawn (" + vessel.situation + ", " + rep[0].Summary() + ")");
            Cam(9, 0.15f, 2.2f);
            SeeInside(vessel.parts, true);
            yield return Wait(0.5f, "see inside");
            Shot("bf11-orbit-valid");
            yield return Wait(0.5f, "shot");
            SeeInside(vessel.parts, false);
            ShipyardFlight.Instance.Hide();
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(3, "space center");
        }
    }
}
