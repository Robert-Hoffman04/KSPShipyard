using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using KSPShipyard;
using KSPShipyard.Geometry;
using UnityEngine;

// File "shipyard-dev-scaffit" (contents "save|craft") in the KSP root: load the save, launch the craft at the first craft site
// as a site job (cheat "No building requirements" on), then rebuild its scaffold at 25 % and 10 % fill threshold and shoot both
// from one camera pose. Logs the fill of every cell overlapping a radiator part. Progress goes to "scaffit-marker".
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        static string SfSpec() { var f = Path.Combine(KSPUtil.ApplicationRootPath, "shipyard-dev-scaffit"); return File.Exists(f) ? File.ReadAllText(f).Trim() : null; }
        static void SfMark(string s) { File.AppendAllText(Path.Combine(KSPUtil.ApplicationRootPath, "scaffit-marker"), s + "\n"); L("SF marker: " + s); }

        // Fill of every grid cell overlapping a box of a part whose name contains "radiator", per part.
        static void SfFinReport(ConfigNode design, double pct)
        {
            var t = typeof(Scaffolding);
            var db = t.GetMethod("DesignBoxes", BindingFlags.Static | BindingFlags.NonPublic);
            var shape = t.GetMethod("Shape", BindingFlags.Static | BindingFlags.NonPublic);
            var boxT = t.GetNestedType("Box", BindingFlags.NonPublic);
            ObbBox Obb(object b)
            {
                Vec3 V(string f) { var v = (Vector3)boxT.GetField(f).GetValue(b); return new Vec3(v.x, v.y, v.z); }
                return new ObbBox(V("C"), V("X"), V("Y"), V("Z"), V("H"));
            }
            var all = (IList)db.Invoke(null, new object[] { design, Matrix4x4.identity });
            var args = new object[] { all, pct, null };
            var grid = (ScaffoldGrid)shape.Invoke(null, args);
            var half = new Vec3(grid.Cell.X / 2, grid.Cell.Y / 2, grid.Cell.Z / 2);
            var finCells = new Dictionary<(int, int, int), double>();
            var perPart = new List<string>();
            foreach (var pn in design.GetNodes("PART"))
            {
                string id = pn.GetValue("part") ?? "";
                if (!id.Contains("radiator")) continue;
                var one = new ConfigNode(); one.AddNode(pn);
                var pb = ((IList)db.Invoke(null, new object[] { one, Matrix4x4.identity })).Cast<object>().Select(Obb).ToList();
                var fills = new List<double>(); int keptP = 0;
                foreach (var kv in grid.Fill)
                {
                    var c = grid.Corner(kv.Key.Item1, kv.Key.Item2, kv.Key.Item3) + half;
                    if (pb.Any(b => ScaffoldGrid.Overlaps(b, c, half))) { fills.Add(kv.Value); finCells[kv.Key] = kv.Value; if (grid.Cells.ContainsKey(kv.Key)) keptP++; }
                }
                string thick = string.Join(",", pb.Select(b => (System.Math.Min(b.H.X, System.Math.Min(b.H.Y, b.H.Z)) * 2).ToString("F3")).ToArray());
                perPart.Add(id + " (thickness " + thick + " m): " + fills.Count + " cells, kept " + keptP + "; fills % [" + string.Join(" ", fills.OrderBy(f => f).Select(f => (f * 100).ToString("F1")).ToArray()) + "]");
            }
            int kept = finCells.Keys.Count(k => grid.Cells.ContainsKey(k));
            L("SF " + pct + "%: radiator cells " + finCells.Count + ", kept " + kept + ", max fill " + (finCells.Count > 0 ? (finCells.Values.Max() * 100).ToString("F1") : "-") + "%, fills % [" + string.Join(" ", finCells.Values.OrderBy(f => f).Select(f => (f * 100).ToString("F1")).ToArray()) + "]");
            L("SF " + pct + "%: kept radiator cells fills % [" + string.Join(" ", finCells.Where(kv => grid.Cells.ContainsKey(kv.Key)).Select(kv => kv.Value).OrderBy(f => f).Select(f => (f * 100).ToString("F1")).ToArray()) + "]");
            foreach (var s in perPart) L("SF " + pct + "%: " + s);
        }

        static Vector3 sfEditorCentre; static float sfEditorFloor;

        // The three centres in world space: the site area (as Show build area computes it), the scaffold mesh, the editor craft.
        // Also draws the area (returned) for the shots.
        static GameObject SfGeom(ShipyardJob job)
        {
            ScSiteUp(job, out var site);
            var sp = site.parts.First(x => x.persistentId == job.PortPartPersistentId);
            ModuleBuildPad.SiteFrameOf(sp, out var lp, out var lr);
            var fpos = sp.transform.position + sp.transform.rotation * lp; var frot = sp.transform.rotation * lr;
            var body = site.mainBody;
            var markers = site.parts.SelectMany(p => p.FindModulesImplementing<ModuleBuildMarker>()).ToList();
            var mode = markers.Any(m => m.Type == MarkerType.Flood) ? BuildMode.Flood : site.LandedOrSplashed ? BuildMode.Ground : BuildMode.Orbital;
            var r = BuildAreaCollector.CollectParts(fpos, frot, (fpos - body.position).normalized, site.parts, mode, ShipyardConfig.Settings);
            bool any = false; Vector3 lo = Vector3.zero, hi = Vector3.zero;
            foreach (var v in r.Result.Volume.GetMesh(BuildAreaVisual.GroundDisplayHeight).Vertices)
            { var w = fpos + frot * BuildAreaCollector.ToVector3(v); if (!any) { lo = hi = w; any = true; } lo = Vector3.Min(lo, w); hi = Vector3.Max(hi, w); }
            var areaC = (lo + hi) * 0.5f;
            var go = Object.FindObjectsOfType<MeshFilter>().First(f => f.sharedMesh != null && f.sharedMesh.name == "scaffold");
            var scC = go.GetComponent<MeshRenderer>().bounds.center;
            float.TryParse(job.SiteData?.GetValue("floorY"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out sfEditorFloor); var edC = go.transform.TransformPoint(sfEditorCentre - new Vector3(0, sfEditorFloor, 0));
            var inv = Quaternion.Inverse(frot);
            string S(Vector3 w) => w.ToString("F2") + " site-frame " + (inv * (w - fpos)).ToString("F2");
            L("SF: GEOM area world AABB " + lo.ToString("F2") + ".." + hi.ToString("F2") + " centre " + S(areaC));
            L("SF: GEOM scaffold world centre " + S(scC) + " (scaffold frame origin " + S(go.transform.position) + ")");
            L("SF: GEOM editor craft centre mapped to world " + S(edC));
            L("SF: GEOM scaffold-area " + (scC - areaC).magnitude.ToString("F2") + " m, editor-scaffold " + (edC - scC).magnitude.ToString("F2") + " m");
            var vis = BuildAreaVisual.Create("SF area", r.Mode, r.LampPoints, r.Result.Volume);
            vis.transform.SetPositionAndRotation(fpos, frot); vis.transform.SetParent(sp.transform, true);
            return vis;
        }

        IEnumerator ScaffoldFit(string spec)
        {
            const string M = "SF";
            var a = spec.Split('|');
            string save = a[0], craft = a.Length > 1 ? a[1] : "Discovery Drive";
            File.Delete(Path.Combine(KSPUtil.ApplicationRootPath, "scaffit-marker"));
            yield return new WaitForSeconds(5);
            Step(M + " load " + save);
            var g = GamePersistence.LoadGame("persistent", save, true, false);
            HighLogic.SaveFolder = save; HighLogic.CurrentGame = g; g.Start();
            yield return StWaitScene(GameScenes.SPACECENTER, "start");
            if (aiTimedOut) yield break;
            SfMark("ksc");
            ShipyardCheats.NoBuildingRequirements = true;
            ImmersiveEditor.Enabled = true; stockEditorVisit = true;
            yield return Wait(3, "ksc");
            var sites = CraftSites.All();
            L(M + ": sites [" + string.Join(", ", sites.Select(s => s.Name + "/" + s.Display + "/" + s.Editor).ToArray()) + "]");
            var site = sites.FirstOrDefault(s => s.Editor == "SPH") ?? sites.FirstOrDefault();
            if (site == null) { Check(false, M + ": a craft site"); yield break; }
            SpaceCenterBuilding b = site.Editor == "VAB" ? (SpaceCenterBuilding)Object.FindObjectOfType<VehicleAssemblyBuilding>() : Object.FindObjectOfType<SpacePlaneHangarBuilding>();
            Step(M + " editor");
            yield return StOpen(b, M + " " + site.Editor);
            if (aiTimedOut) yield break;
            SfMark("editor");
            yield return StPick(M, site.Name, "sf-site");
            SfMark("site");
            yield return LtLoadDialog(M, "sf-load", craft);
            yield return Wait(3, "craft");
            yield return AiCloseDialogs(M);
            SfMark("loaded");
            {
                bool any = false; var eb = new Bounds();
                foreach (var q in EditorLogic.fetch.ship.parts) foreach (var c in q.GetComponentsInChildren<Collider>()) { if (!c.enabled || c.isTrigger) continue; if (!any) { eb = c.bounds; any = true; } else eb.Encapsulate(c.bounds); }
                sfEditorCentre = eb.center; sfEditorFloor = 0;
                L(M + ": GEOM editor craft bounds centre " + eb.center.ToString("F2") + " size " + eb.size.ToString("F2") + " floorY " + sfEditorFloor.ToString("F2") + " (editor space; area centre is the origin)");
            }
            Step(M + " launch");
            yield return SlLaunchClick(M);
            yield return StWaitScene(GameScenes.FLIGHT, "launch");
            yield return ScUntil(() => ScJob() != null && Scaffolding.Events.Any(e => e.Contains("collider(s) ->")), 40, "job + scaffold");
            var job = ScJob();
            if (job == null) { Check(false, M + ": site job made"); Shot("sf-nojob"); yield break; }
            SfMark("scaffold");
            yield return Wait(4, "settle");

            GameObject areaGo = null;
            try { areaGo = SfGeom(job); } catch (System.Exception ex) { L(M + ": GEOM failed: " + ex); }
            Vector3 tp = Vector3.zero, dir = Vector3.zero; float d = 0;
            GameEvents.onHideUI.Fire();   // F2: closes Kerbal Engineer's flight windows (and the HUD) for the pillar shots
            L(M + ": UI hidden (F2) for the shots");
            foreach (var pct in new[] { 25.0, 10.0 })
            {
                Step(M + " " + pct);
                int n = Scaffolding.Events.Count(e => e.Contains("collider(s) ->"));
                Scaffolding.DevFillPercent = pct; Scaffolding.DevRebuild = true;
                yield return ScUntil(() => Scaffolding.Events.Count(e => e.Contains("collider(s) ->")) > n, 20, "rebuild " + pct);
                foreach (var e in Scaffolding.Events.Skip(Scaffolding.Events.FindLastIndex(e => e.Contains("rebuild requested")))) L(M + " " + pct + "%: scaffold: " + (e.Length > 4000 ? e.Substring(0, 4000) + "..." : e));
                try { SfFinReport(job.Design, pct); } catch (System.Exception ex) { L(M + ": fin report failed: " + ex); }
                yield return Wait(2, "mesh");
                ScNoHighlight(); ScCensus(M);
                if (d == 0)
                {
                    var rend = Object.FindObjectsOfType<MeshFilter>().Where(f => f.sharedMesh != null && f.sharedMesh.name == "scaffold").Select(f => f.GetComponent<MeshRenderer>()).FirstOrDefault(r => r != null);
                    if (rend == null) { L(M + ": no scaffold renderer"); tp = FlightCamera.fetch.transform.position + FlightCamera.fetch.transform.forward * 30; d = 40; dir = -FlightCamera.fetch.transform.forward; }
                    else
                    {
                        tp = rend.bounds.center; float size = rend.bounds.size.magnitude;
                        var fwd = ScSiteFwd(job); var up = ScSiteUp(job, out _);
                        if (fwd == Vector3.zero) fwd = -FlightCamera.fetch.transform.forward;
                        var right = Vector3.Cross(up, fwd).normalized;
                        d = Mathf.Max(10f, size * 1.1f);
                        var cands = new[] { fwd + right * 0.6f + up * 0.4f, -fwd + right * 0.6f + up * 0.4f, right + up * 0.4f, -right + up * 0.4f, fwd + up, -fwd + up };
                        dir = cands.FirstOrDefault(c => ScClear(tp + c.normalized * d, tp, null));
                        if (dir == Vector3.zero) dir = cands[0];
                        L(M + ": camera on scaffold centre " + tp + " size " + size.ToString("F1") + " from " + d.ToString("F1") + " m dir " + dir.normalized + " clear " + ScClear(tp + dir.normalized * d, tp, null));
                    }
                }
                yield return ScLook(tp, dir, d, "sf-fill" + pct.ToString("F0"));
                SfMark("shot " + pct);
            }
            Scaffolding.DevFillPercent = null;
            if (areaGo != null)
            {
                // Two perpendicular views from outside the dock, build area hidden.
                BuildAreaVisual.Destroy(areaGo);
                var fwd2 = ScSiteFwd(job); var up2 = ScSiteUp(job, out _); var right2 = Vector3.Cross(up2, fwd2).normalized;
                yield return ScLook(tp, fwd2 + up2 * 0.15f, 130f, "sf-axis-fwd");
                yield return ScLook(tp, right2 + up2 * 0.15f, 70f, "sf-axis-side");
                yield return ScLook(tp, up2, 90f, "sf-axis-up");
            }
            GameEvents.onShowUI.Fire();
            SfMark("finished");
        }
    }
}
