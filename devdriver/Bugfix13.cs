using System.Collections;
using System.Collections.Generic;
using System.Linq;
using KSPShipyard;
using KSPShipyard.Geometry;
using UnityEngine;

// 0.1.10: the Flood marker's Scan Volume (scanned once, stored, used until the next scan) and its seed point clear of the
// lamp and the wall it is mounted on (a marker on a cargo bay's inside wall). Real mouse and keyboard input.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        IEnumerator Bugfix13(string wallCraft)
        {
            const string M = "BF13";
            var got = new List<string>();
            Step(M + " scan volume");
            yield return LaunchYard(wallCraft);
            yield return FocusKsp();
            var port = Port();
            var vessel = port.vessel;
            var mk = vessel.parts.Select(p => p.FindModuleImplementing<ModuleBuildMarker>()).FirstOrDefault(m => m != null && m.Type == MarkerType.Flood);
            if (mk == null) { Check(false, M + ": the craft has a Flood marker"); yield break; }
            yield return Wait(3, "settle");
            int started = FloodArea.Started;
            var r0 = BuildAreaCollector.Collect(port, ShipyardConfig.Settings);
            var pre = DesignSession.PreChecks(port, out _);
            Check(r0.Mode == BuildMode.Flood && !r0.Ok && r0.Result.Problem == BuildAreaProblem.NotScanned && pre.Any(p => p.Contains("not been scanned")) && FloodArea.Started == started,
                M + " unscanned: the area is not valid and blocks with its reason; nothing scanned by itself (" + r0.Summary() + "; [" + string.Join(" | ", pre.ToArray()) + "])");
            port.GetFrame(out var fp, out var fr0);
            var toLocal = Matrix4x4.TRS(fp, fr0, Vector3.one).inverse;
            var seed = toLocal.MultiplyPoint3x4(FloodArea.SeedWorld(mk, ShipyardConfig.Settings));
            float seedR = new Vector2(seed.x, seed.z).magnitude;
            L(M + " seed in the port frame " + seed.ToString("F2") + ", " + seedR.ToString("F2") + " m off the axis; marker base " + toLocal.MultiplyPoint3x4(mk.part.transform.position).ToString("F2"));
            Check(seedR < 1.0f && seed.y > 0 && seed.y < 1.1f, M + " seed: raised off the wall into the bay (" + seed.ToString("F2") + ", " + seedR.ToString("F2") + " m off the axis)");

            Cam(9, 0.15f, 2.2f);
            yield return Wait(1, "camera");
            yield return ClickScan(mk, M + " scan closed", got);
            var r1 = BuildAreaCollector.Collect(port, ShipyardConfig.Settings);
            int id1 = mk.ScanId;
            double vol1 = r1.Flood?.Volume?.Volume ?? 0;
            Check(got.Count == 1 && r1.Ok && vol1 > 1 && FloodArea.Started == started + 1,
                M + " scan: a real click on Scan Volume on the marker on the bay's inside wall gives a valid area (" + r1.Summary() + ")");
            ShipyardFlight.Instance.Show(port);
            SeeInside(vessel.parts, true);
            yield return Wait(1.5f, "drawn");
            Shot("bf13-scanned-closed");
            yield return Wait(0.5f, "shot");
            SeeInside(vessel.parts, false);

            var bay = FindPart(vessel.parts, BayName);
            var anim = bay != null ? bay.FindModuleImplementing<ModuleAnimateGeneric>() : null;
            yield return OsKey(KeyCode.Alpha1);
            yield return Wait(5, "doors open");
            var r2 = BuildAreaCollector.Collect(port, ShipyardConfig.Settings);
            var fr = ShipyardFlight.Instance.Report;
            Check(anim != null && anim.animTime > 0.9f && r2.Ok && mk.ScanId == id1 && System.Math.Abs((r2.Flood?.Volume?.Volume ?? 0) - vol1) < 1e-6 && FloodArea.Started == started + 1 && fr != null && fr.Ok,
                M + " doors open: the stored area is unchanged until a rescan (doors " + (anim != null ? anim.animTime.ToString("F2") : "-") + ", " + r2.Summary() + ")");
            Shot("bf13-doors-open-stored");
            yield return Wait(0.5f, "shot");

            yield return ClickScan(mk, M + " rescan open", got);
            yield return Wait(1.5f, "redrawn");
            var r3 = BuildAreaCollector.Collect(port, ShipyardConfig.Settings);
            fr = ShipyardFlight.Instance.Report;
            var root = GameObject.Find("KSPShipyard BuildArea");
            var pre3 = DesignSession.PreChecks(port, out _);
            Check(got.Count == 1 && !r3.Ok && r3.Result.Problem == BuildAreaProblem.Leak && r3.Flood.LeakPoints.Count > 0 && pre3.Any(p => p.Contains("leaks"))
                && root != null && root.transform.Find("leak") != null && fr != null && !fr.Ok,
                M + " rescan: a real click on Scan Volume with the doors open shows the leak and blocks (" + r3.Summary() + ")");
            Shot("bf13-rescan-leak");
            yield return Wait(0.5f, "shot");
            ShipyardFlight.Instance.Hide();
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(3, "space center");
        }

        /// <summary>A real click on the marker's Scan Volume; the bay and its cap let the mouse through meanwhile (the marker is inside).</summary>
        IEnumerator ClickScan(ModuleBuildMarker mk, string tag, List<string> got)
        {
            var off = new List<Collider>();
            foreach (var p in mk.vessel.parts)
                if (p.partInfo.name == BayName || p.partInfo.name == "Rockomax8BW")
                    foreach (var c in p.GetComponentsInChildren<Collider>()) if (c.enabled && c.GetComponentInParent<Part>() == p) { c.enabled = false; off.Add(c); }
            yield return PawButton(WorldToScreen, mk.part, t => t.Trim() == "Scan Volume", tag, got);
            foreach (var c in off) if (c != null) c.enabled = true;
            float t0 = Time.realtimeSinceStartup;
            while ((mk.Scanning || FloodArea.Busy) && Time.realtimeSinceStartup - t0 < 20) yield return new WaitForSecondsRealtime(0.25f);
            yield return Wait(0.5f, "picked up");
        }
    }
}
