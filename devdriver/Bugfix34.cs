using System.Collections;
using System.IO;
using System.Linq;
using Expansions.Serenity;
using KSPShipyard;
using UnityEngine;

// Bug-fix pass 34: the user's "FLOOD FILL FAIL" save. A Sterling sun shield (strl-shl-sun01, a ModuleDeployableSolarPanel)
// sits on a robotic piston (Benjee10 stowaway tether). With the piston fully extended, a Flood scan must enclose the space.
// Flag file "shipyard-dev-bf34" holds "saveFolder|saveName".
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        static string Bf34Spec() { var f = Path.Combine(KSPUtil.ApplicationRootPath, "shipyard-dev-bf34"); return File.Exists(f) ? File.ReadAllText(f).Trim() : null; }

        static string Bf34Colliders(Part p)
        {
            return string.Join("; ", p.GetComponentsInChildren<Collider>(true).Where(c => c.GetComponentInParent<Part>() == p).Select(c =>
                c.GetType().Name + " " + c.name + (c.enabled ? "" : " OFF") + (c.gameObject.activeInHierarchy ? "" : " INACTIVE") + (c.isTrigger ? " T" : "")
                + " L" + c.gameObject.layer + " b" + c.bounds.size.ToString("F1")
                + (c is MeshCollider mc && mc.sharedMesh != null ? " mesh " + mc.sharedMesh.name + " v" + mc.sharedMesh.vertexCount + (mc.sharedMesh.isReadable ? "" : " UNREADABLE") + (mc.convex ? " convex" : "") : "")
                + " scale" + c.transform.lossyScale.ToString("F2")).ToArray());
        }

        // Along the port's outward axis (-2..12 m): '#' filled voxel at the point, '.' not; plus the nearest filled voxel centre
        // within 15 m of the port origin (marker frame) and its distance.
        static string Bf34Probe(ModuleBuildMarker mk, BuildAreaReport rx)
        {
            var reg = mk.Scan?.Region; if (reg == null) return "no region";
            var t = mk.part.transform;
            Vector3 o = t.InverseTransformPoint(rx.FramePosition), up = t.InverseTransformDirection(rx.FrameRotation * Vector3.up);
            var sb = new System.Text.StringBuilder();
            sb.Append("origin " + o.ToString("F2") + " out " + up.ToString("F2") + " voxel " + reg.VoxelSize.ToString("F2") + " line ");
            for (float d = -2; d <= 12.01f; d += 0.25f) { var q = o + up * d; sb.Append(reg.Contains(new KSPShipyard.Geometry.Vec3(q.x, q.y, q.z), 0) ? '#' : '.'); }
            double best = 1e9; Vector3 bp = Vector3.zero; double vs = reg.VoxelSize;
            int r = (int)(15 / vs);
            int cx = (int)System.Math.Round((o.x - reg.Origin.X) / vs), cy = (int)System.Math.Round((o.y - reg.Origin.Y) / vs), cz = (int)System.Math.Round((o.z - reg.Origin.Z) / vs);
            for (int z = cz - r; z <= cz + r; z++) for (int y = cy - r; y <= cy + r; y++) for (int x = cx - r; x <= cx + r; x++)
                if (reg.Filled(x, y, z)) { var c = new Vector3((float)(reg.Origin.X + x * vs), (float)(reg.Origin.Y + y * vs), (float)(reg.Origin.Z + z * vs)); double dd = (c - o).magnitude; if (dd < best) { best = dd; bp = c; } }
            sb.Append(" nearest filled " + (best < 1e8 ? bp.ToString("F2") + " at " + best.ToString("F2") + " m, along out " + Vector3.Dot(bp - o, up).ToString("F2") : "none within 15 m"));
            sb.Append(" region box " + reg.Origin + " n " + reg.NX + "x" + reg.NY + "x" + reg.NZ);
            return sb.ToString();
        }

        IEnumerator Bugfix34Save(string spec)
        {
            const string M = "BF34";
            var a = spec.Split('|');
            Step(M + " load " + a[0] + "/" + a[1]);
            yield return new WaitForSeconds(5);
            HighLogic.SaveFolder = a[0];
            var game = GamePersistence.LoadGame(a[1], a[0], true, false);
            if (game == null) throw new System.Exception("could not load " + a[0] + "/" + a[1]);
            HighLogic.CurrentGame = game;
            FlightDriver.StartAndFocusVessel(game, game.flightState.activeVesselIdx);
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
            yield return Wait(10, "settle");
            var v = FlightGlobals.ActiveVessel;
            var markers = v.parts.SelectMany(p => p.FindModulesImplementing<ModuleBuildMarker>()).Where(m => m.Type == MarkerType.Flood).ToList();
            var shield = v.parts.FirstOrDefault(p => p.partInfo.name == "strl-shl-sun01");
            var pistons = v.FindPartModulesImplementing<ModuleRoboticServoPiston>();
            L(M + ": vessel " + v.vesselName + " parts " + v.parts.Count + " flood markers " + markers.Count + " pistons " + pistons.Count + " shield " + (shield != null));
            Check(markers.Count > 0 && shield != null && pistons.Count > 0, M + ": the save loads with flood markers, the sun shield and a piston");
            if (markers.Count == 0 || shield == null) yield break;

            Step(M + " extend");
            foreach (var pi in pistons)
            {
                L(M + ": piston " + pi.part.partInfo.name + " ext " + pi.currentExtension + " target " + pi.targetExtension + " max " + pi.softMinMaxExtension.y + " locked " + pi.servoIsLocked);
                pi.DisengageServoLock();
                pi.ExtendPiston();
            }
            float t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < 120 && pistons.Any(pi => Mathf.Abs(pi.currentExtension - pi.softMinMaxExtension.y) > 0.05f)) yield return new WaitForSeconds(1);
            yield return Wait(3, "piston stops");
            foreach (var pi in pistons) { L(M + ": piston now ext " + pi.currentExtension); pi.EngageServoLock(); }
            Check(pistons.All(pi => Mathf.Abs(pi.currentExtension - pi.softMinMaxExtension.y) <= 0.05f), M + ": the pistons are fully extended");
            yield return Wait(2, "locked");
            L(M + ": shield colliders: " + Bf34Colliders(shield));
            var dsp = shield.FindModuleImplementing<ModuleDeployableSolarPanel>();
            L(M + ": shield deployState " + (dsp != null ? dsp.deployState.ToString() : "-"));

            Step(M + " scan");
            float ts = Time.realtimeSinceStartup;
            ScanAll(v.parts);
            L(M + ": scan start took " + ((Time.realtimeSinceStartup - ts) * 1000).ToString("F0") + " ms on the main thread (max size " + ShipyardConfig.Settings.FloodMaxSize + ")");
            t0 = Time.realtimeSinceStartup;
            float worstFrame = 0, lastT = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < 180 && markers.Any(m => m.Scanning || m.Scan == null))
            {
                yield return null;
                worstFrame = Mathf.Max(worstFrame, Time.realtimeSinceStartup - lastT); lastT = Time.realtimeSinceStartup;
            }
            L(M + ": scan took " + (Time.realtimeSinceStartup - t0).ToString("F1") + " s; worst frame " + (worstFrame * 1000).ToString("F0") + " ms");
            Check(worstFrame < 0.15f, M + ": the scan never stalls a frame by more than ~100 ms (worst " + (worstFrame * 1000).ToString("F0") + " ms)");
            foreach (var m in markers)
                L(M + ": marker on " + m.part.partInfo.name + " scan " + (m.Scan == null ? "none" : m.Scan.Problem + " visited " + m.Scan.Visited + " passes " + m.Scan.Passes
                    + " voxel " + m.Scan.VoxelSize.ToString("F3") + " cube " + m.Scan.CubeSize.ToString("F0") + " " + m.Scan.Milliseconds.ToString("F0") + " ms"
                    + (m.Scan.Region != null ? " volume " + m.Scan.Region.Volume.ToString("F0") + " m3" : "")));
            Check(markers.All(m => m.Scan != null && m.Scan.Ok && m.Scan.Region.Volume > 30000), M + ": with the piston extended every Flood marker's scan encloses the space (volume logged)");
            Check(markers.All(m => m.Scan != null && m.Scan.CubeSize >= ShipyardConfig.Settings.FloodMaxSize - 1e-6), M + ": the cube is not shrunk below floodMaxSize");
            var ports = v.FindPartModulesImplementing<ModuleShipyardPort>();
            var mk0 = markers[0].part.transform;
            foreach (var x in ports)
            {
                var rx = BuildAreaCollector.Collect(x, ShipyardConfig.Settings);
                L(M + ": port " + x.part.partInfo.name + " free " + x.IsPortFree(out var why) + " (" + why + ") at " + mk0.InverseTransformPoint(x.part.transform.position).ToString("F1") + " ok " + rx.Ok + " problems [" + string.Join(" | ", rx.Problems.ToArray()) + "]");
                L(M + ": probe " + Bf34Probe(markers[0], rx));
            }
            var port = ports.FirstOrDefault(x => BuildAreaCollector.Collect(x, ShipyardConfig.Settings).Ok)
                ?? ports.FirstOrDefault(x => BuildAreaCollector.Collect(x, ShipyardConfig.Settings).Result.Problem != KSPShipyard.Geometry.BuildAreaProblem.PortOutside) ?? ports.FirstOrDefault();
            var rep = port != null ? BuildAreaCollector.Collect(port, ShipyardConfig.Settings) : null;
            L(M + ": ports " + ports.Count + "; area " + (rep != null ? rep.Summary() : "-"));
            Check(rep != null && rep.Ok, M + ": the flood build area is valid at a port");
            Shot("bf34-after-scan");
            yield return Wait(1, "shot");
            if (rep != null && rep.Ok)
            {
                Step(M + " design");
                port.DesignCraftHere();
                yield return WaitReady(M);
                yield return Wait(3, "check");
                DesignSession.Instance.Check();
                L(M + " blocks: " + string.Join(" | ", DesignSession.Instance.BlockReasons.ToArray()) + "; outside " + DesignSession.Instance.OutsideParts.Count);
                // The design is empty (only the port), so "attach a part" is expected; nothing about the build area may block.
                Check(DesignSession.Instance.OutsideParts.Count == 0 && DesignSession.Instance.BlockReasons.All(b => b.StartsWith("Attach at least one part")),
                    M + ": the design view opens on the port with no build-area block (only the empty-design one)");
                Shot("bf34-editor"); yield return Wait(1, "shot");
                EditorLogic.fetch.exitBtn.onClick.Invoke();
                yield return Wait(3, "exit");
                for (float t = Time.realtimeSinceStartup; EditorHost.Hosting && Time.realtimeSinceStartup - t < 20;) yield return null;
                yield return WaitScene(GameScenes.FLIGHT);
                yield return Wait(5, "back in flight");
                v = FlightGlobals.ActiveVessel;
                markers = v.parts.SelectMany(p => p.FindModulesImplementing<ModuleBuildMarker>()).Where(m => m.Type == MarkerType.Flood).ToList();
                ports = v.FindPartModulesImplementing<ModuleShipyardPort>();
                port = ports.FirstOrDefault(x => x.part.flightID == port.part.flightID) ?? ports.FirstOrDefault();
            }

            // The same tunnel with a 40 m limit: a closed space larger than the limit says so, not "leaks out at the red ball".
            Step(M + " too large");
            var saved = ShipyardConfig.Settings.FloodMaxSize;
            ShipyardConfig.Settings.FloodMaxSize = 40;
            ScanAll(v.parts);
            t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < 120 && markers.Any(m => m.Scanning || m.Scan == null)) yield return new WaitForSeconds(0.5f);
            var rl = port != null ? BuildAreaCollector.Collect(port, ShipyardConfig.Settings) : null;
            L(M + ": at 40 m: " + string.Join(", ", markers.Select(m => m.Scan == null ? "none" : m.Scan.Problem.ToString()).ToArray()) + "; area " + (rl != null ? rl.Summary() : "-"));
            Check(markers.All(m => m.Scan != null && m.Scan.Problem == KSPShipyard.Geometry.FloodProblem.TooLarge), M + ": at 40 m the scan is TooLarge, not a leak");
            Check(rl != null && !rl.Ok && rl.Result.Problem == KSPShipyard.Geometry.BuildAreaProblem.TooLarge && rl.Problems.Any(p => p.Contains("larger than the flood limit (40 m)"))
                && !rl.Problems.Any(p => p.Contains("leaks")) && rl.Flood != null && rl.Flood.LeakPoints.Count == 0,
                M + ": the area says the space is larger than the flood limit (40 m), with no red ball");
            Shot("bf34-too-large"); yield return Wait(1, "shot");
            ShipyardConfig.Settings.FloodMaxSize = saved;
        }
    }
}
