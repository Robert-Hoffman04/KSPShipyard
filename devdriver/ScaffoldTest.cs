using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using KSPShipyard;
using UnityEngine;

// Flag "shipyard-dev-scaffold" (PLAN §20/§20.1) on a fresh copy of saves/ManualTest: stock pad launch is instant; at the dock
// a site launch becomes a job with a scaffold; cancel removes it and refunds; a second launch is completed and its teardown
// frozen at 50 % for a shot; then the new craft is refitted at the dock through the altimeter's nearest-site route (a leaf
// part removed, so a refund), and that refit is cancelled: the refund is taken back and the original stays.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        static ShipyardJob ScJob() => ShipyardScenario.Instance?.Jobs.FirstOrDefault(j => j.SiteJob);
        static bool ScBaseline() => typeof(SiteRefit).GetField("Baseline", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null) != null;

        IEnumerator ScUntil(System.Func<bool> c, float max, string what)
        {
            for (float t = Time.realtimeSinceStartup; !c() && Time.realtimeSinceStartup - t < max;) yield return new WaitForSeconds(0.25f);
            if (!c()) L("SC: timed out waiting for " + what);
        }

        // A still shot from a fixed pose: the flight camera's own update is paused so it cannot pull back to its target.
        IEnumerator ScLook(Vector3 target, Vector3 fromDir, float dist, string shot)
        {
            var fc = FlightCamera.fetch;
            fc.DeactivateUpdate();
            for (int i = 0; i < 30; i++)
            {
                fc.transform.position = target + fromDir.normalized * dist;
                fc.transform.LookAt(target, FlightGlobals.getUpAxis(target));
                yield return null;
            }
            Shot(shot); yield return Wait(1.5f, "shot");
            fc.ActivateUpdate();
        }

        // The site frame's up (the craft's editor up) of the job's site part.
        static Vector3 ScSiteUp(ShipyardJob job, out Vessel site)
        {
            Locate(job, out site);
            var sp = site?.parts.FirstOrDefault(x => x.persistentId == job.PortPartPersistentId);
            if (sp == null) return Vector3.zero;
            ModuleBuildPad.SiteFrameOf(sp, out _, out var fr);
            return (sp.transform.rotation * fr) * Vector3.up;
        }

        // The site frame's forward: the dock's open axis.
        static Vector3 ScSiteFwd(ShipyardJob job)
        {
            Locate(job, out var site);
            var sp = site?.parts.FirstOrDefault(x => x.persistentId == job.PortPartPersistentId);
            if (sp == null) return Vector3.zero;
            ModuleBuildPad.SiteFrameOf(sp, out _, out var fr);
            return (sp.transform.rotation * fr) * Vector3.forward;
        }

        // Renderer census: every scaffold-related renderer/GameObject in the scene with its vertex count; exactly one, the
        // pillar mesh, must exist (no lattice shell, cached mesh or second GameObject).
        void ScCensus(string M, int expect = 1)
        {
            var hits = new List<string>(); int shells = 0; int pillarVerts = -1;
            foreach (var r in Resources.FindObjectsOfTypeAll<Renderer>())
            {
                if (!r.gameObject.scene.IsValid()) continue;
                var mf = r.GetComponent<MeshFilter>(); var mn = mf != null && mf.sharedMesh != null ? mf.sharedMesh.name : "";
                string path = r.gameObject.name; for (var t = r.transform.parent; t != null; t = t.parent) path = t.name + "/" + path;
                var low = (path + " " + mn).ToLowerInvariant().Replace("scaffold kerman", "");   // the test's Engineer, not a mesh
                if (!r.gameObject.activeInHierarchy || (!low.Contains("scaffold") && !low.Contains("lattice"))) continue;   // live renderers only ("tube" matched stock tuberia/test tubes)
                int vc = mf != null && mf.sharedMesh != null ? mf.sharedMesh.vertexCount : -1;
                hits.Add(r.GetType().Name + " '" + path + "' mesh '" + mn + "' " + vc + " v active " + r.gameObject.activeInHierarchy + " enabled " + r.enabled);
                if (r.gameObject.name.StartsWith("KSPShipyard scaffold")) { shells++; pillarVerts = vc; }
            }
            var gos = Resources.FindObjectsOfTypeAll<GameObject>().Count(g => g.scene.IsValid() && g.name.StartsWith("KSPShipyard scaffold"));
            L(M + ": CENSUS " + hits.Count + " scaffold-related renderer(s), " + gos + " scaffold GameObject(s): " + string.Join(" || ", hits.ToArray()));
            // During the teardown the shell has two children (the sliding tops and the resting top_bottoms).
            int stray = hits.Count(h => !h.Contains("/KSPShipyard scaffold") && !h.Contains("'KSPShipyard scaffold"));
            if (expect == 0) { Check(hits.Count == 0 && gos == 0, M + ": census: no scaffold left (" + hits.Count + " renderer(s), " + gos + " GameObject(s))"); return; }
            Check(stray == 0 && shells == 1 && gos == 1 && pillarVerts > 0, M + ": census: exactly one scaffold GameObject (with its teardown children), the pillar mesh (" + pillarVerts + " v)");
        }

        // A view of the scaffold from its sunlit side (sun behind and to one side of the camera), close enough that it
        // fills about half the frame; the first candidate with a clear line of sight wins.
        static Vector3 ScSunDir(Vector3 tp, float d, out bool clear)
        {
            var sun = (Planetarium.fetch.Sun.transform.position - tp).normalized;
            var up = FlightGlobals.getUpAxis(tp);
            var side = Vector3.Cross(sun, up); if (side.sqrMagnitude < 1e-4f) side = Vector3.Cross(sun, Vector3.forward);
            side.Normalize(); var up2 = Vector3.Cross(side, sun).normalized;
            foreach (var c in new[] { sun + side * 0.5f, sun - side * 0.5f, sun + up2 * 0.5f, sun - up2 * 0.5f, sun + side, sun - side, sun, side, -side })
                if (ScClear(tp + c.normalized * d, tp, null)) { clear = true; return c.normalized; }
            clear = false; return (sun + side * 0.5f).normalized;
        }
        static float ScHalfFrameDist(float size) => Mathf.Max(5f, size / (Mathf.Tan(FlightCamera.fetch.mainCamera.fieldOfView * 0.5f * Mathf.Deg2Rad) * 2f) * 1.6f);

        static void ScNoHighlight()
        {
            foreach (var v in FlightGlobals.VesselsLoaded) foreach (var p in v.parts) { p.SetHighlight(false, false); p.SetHighlightDefault(); p.SetHighlightType(global::Part.HighlightType.Disabled); }
        }

        // Is the line of sight from cam to target clear of colliders other than those of the given vessel?
        static bool ScClear(Vector3 cam, Vector3 target, Vessel except)
        {
            var d = target - cam;
            foreach (var h in Physics.RaycastAll(cam, d.normalized, d.magnitude * 0.85f, ~0, QueryTriggerInteraction.Ignore))
            {
                var hp = h.collider.GetComponentInParent<global::Part>();
                if (hp != null && (except == null || hp.vessel != except)) return false;
            }
            return true;
        }

        IEnumerator ScWatch(Vessel v, Vector3 up, string M, string what, int parts)
        {
            int pc0 = v.parts.Count;
            for (float t = 0; t < 10; t += 1f) yield return Wait(1, "watch 10 s");
            float ang = Vector3.Angle(v.rootPart.transform.up, up);
            var br = CraftSiteLaunch.Events.Where(e => e.Contains("joint broke")).ToList();
            L(M + ": " + what + " after 10 s: parts " + pc0 + " -> " + v.parts.Count + ", root up vs site frame up " + ang.ToString("F1") + ", joints broke " + br.Count + "; autostrut releases " + CraftSiteLaunch.Events.Count(e => e.Contains("autostrut released")));
            Check(pc0 == parts && v.parts.Count == parts && ang < 20 && br.Count == 0, M + ": " + what + " intact (" + parts + " parts, upright in the site frame, no broken joints in 10 s)");
        }

        IEnumerator ScDockLaunch(string M, string tag)
        {
            var dock = CraftSites.All().FirstOrDefault(x => x.Display.StartsWith("Kerbin Ship Yard") && x.Editor == "VAB");
            yield return StOpen(Object.FindObjectOfType<VehicleAssemblyBuilding>(), M + " VAB dock");
            if (aiTimedOut) yield break;
            dock = CraftSites.All().FirstOrDefault(x => x.Display.StartsWith("Kerbin Ship Yard") && x.Editor == "VAB");
            yield return StPick(M, dock.Name, tag + "-site");
            yield return LtLoadDialog(M, tag + "-load", "Kerbal X");
            yield return Wait(3, "craft");
            yield return AiCloseDialogs(M);
            yield return SlLaunchClick(M);
            yield return StWaitScene(GameScenes.FLIGHT, tag + " launch");
            yield return ScUntil(() => ScJob() != null && Scaffolding.Events.Any(e => e.Contains("collider(s) ->")), 40, "job + scaffold");
        }

        IEnumerator ScaffoldTest()
        {
            const string M = "SC";
            yield return new WaitForSeconds(5);
            string root = KSPUtil.ApplicationRootPath, src = Path.Combine(root, "saves/ManualTest"), dst = Path.Combine(root, "saves/" + StSave);
            if (Directory.Exists(dst)) Directory.Delete(dst, true);
            foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories)) { var d = Path.Combine(dst, f.Substring(src.Length + 1)); Directory.CreateDirectory(Path.GetDirectoryName(d)); File.Copy(f, d); }
            var sfsPath = Path.Combine(dst, "persistent.sfs");
            var sfs = ConfigNode.Load(sfsPath);
            var game = sfs.GetNode("GAME");
            var fs = game.GetNode("FLIGHTSTATE");
            foreach (var vn in fs.GetNodes("VESSEL"))
            {
                if (vn.GetValue("name") == "Kerbin Ship Yard - Alpha") SlFill(vn.GetNodes("PART")[0]);
                if (vn.GetValue("landedAt") == "LaunchPad") { fs.RemoveNode(vn); L(M + ": removed '" + vn.GetValue("name") + "' from the LaunchPad in the copy"); }
            }
            {
                // The site needs a builder aboard (ManualTest's yard has none): an Engineer seated in the save itself, in the
                // site part's crew and in the roster as Assigned, as KSP saves crew. (Seating him in the loaded game's part
                // snapshot was lost: the game is reloaded from the save before the editor, and he never reached it.)
                var yard = fs.GetNodes("VESSEL").FirstOrDefault(v => v.GetValue("name") == "Kerbin Ship Yard - Alpha");
                var roster = game.GetNode("ROSTER");
                var bill = roster?.GetNodes("KERBAL").FirstOrDefault(k => k.GetValue("trait") == "Engineer");
                if (yard != null && bill != null)
                {
                    var k = bill.CreateCopy();
                    k.SetValue("name", "Scaffold Kerman"); k.SetValue("state", "Assigned"); k.SetValue("idx", "0"); k.SetValue("hero", "False");
                    roster.AddNode(k);
                    yard.GetNodes("PART")[0].AddValue("crew", "Scaffold Kerman");
                    // A second Engineer, so one stays at the site after the first craft takes its crew (the refit needs a builder).
                    // The craft's free seats are filled from the site first, so spare Engineers fill them and Refit Kerman stays.
                    foreach (var nm in new[] { "Spare1 Kerman", "Spare2 Kerman", "Spare3 Kerman", "Refit Kerman" })
                    {
                        var k2 = bill.CreateCopy();
                        k2.SetValue("name", nm); k2.SetValue("state", "Assigned"); k2.SetValue("hero", "False");
                        roster.AddNode(k2);
                        yard.GetNodes("PART")[0].AddValue("crew", nm);
                    }
                    L(M + ": Engineers Scaffold Kerman, Refit Kerman seated in the save's site part " + yard.GetNodes("PART")[0].GetValue("name"));
                }
                else L(M + ": could not seat an Engineer (yard " + (yard != null) + ", engineer template " + (bill != null) + ")");
            }
            sfs.Save(sfsPath);
            var g = GamePersistence.LoadGame("persistent", StSave, true, false);
            HighLogic.SaveFolder = StSave; HighLogic.CurrentGame = g; g.Start();
            { var nk = g.CrewRoster.GetNewKerbal(ProtoCrewMember.KerbalType.Crew); nk.rosterStatus = ProtoCrewMember.RosterStatus.Available; L(M + ": added available kerbal " + nk.name + " to the roster"); }
            yield return StWaitScene(GameScenes.SPACECENTER, "start");
            if (aiTimedOut) yield break;
            ImmersiveEditor.Enabled = true; stockEditorVisit = true;
            ShipyardCheats.NoBuildingRequirements = false; L(M + ": no cheat: the Engineer aboard must count");
            yield return Wait(3, "ksc");

            // ---- 4. stock pad: instant, no job.
            Step(M + " stock");
            yield return StOpen(Object.FindObjectOfType<VehicleAssemblyBuilding>(), M + " VAB stock");
            if (aiTimedOut) yield break;
            if (CraftSites.IsSite(EditorLogic.fetch.launchSiteName)) { var ls = typeof(EditorLogic).GetMethod("setLaunchSite", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, new[] { typeof(string) }, null); ls?.Invoke(EditorLogic.fetch, new object[] { "LaunchPad" }); }
            yield return LtLoadDialog(M, "sc-stock-load");
            yield return Wait(2, "craft"); yield return AiCloseDialogs(M);
            float t0 = Time.realtimeSinceStartup;
            yield return SlLaunchClick(M);
            yield return StWaitScene(GameScenes.FLIGHT, "stock");
            yield return ScUntil(() => FlightGlobals.ActiveVessel != null && !FlightGlobals.ActiveVessel.packed, 30, "stock vessel");
            var sv = FlightGlobals.ActiveVessel;
            L(M + ": stock launch '" + sv?.vesselName + "' at '" + sv?.landedAt + "' in " + (Time.realtimeSinceStartup - t0).ToString("F1") + " s; site jobs " + (ScJob() != null));
            Check(sv != null && sv.landedAt.Contains("LaunchPad") && ScJob() == null && CraftSiteLaunch.Events.Count == 0, M + ": 4 stock pad launch is instant (no job)");
            Shot("sc-stock"); yield return Wait(1, "shot");
            sv.Die(); yield return Wait(1, "die");
            yield return StToKsc();

            // ---- 2. dock launch -> job + scaffold; cancel.
            Step(M + " cancel");
            yield return ScDockLaunch(M, "sc-c1");
            var job = ScJob();
            var engEv = CraftSiteLaunch.Events.LastOrDefault(e => e.Contains("; engineers "));
            L(M + ": engineer event: " + engEv);
            Check(engEv != null && !engEv.EndsWith("engineers 0") && !ShipyardCheats.NoBuildingRequirements, M + ": engineer aboard counted without the cheat");
            Check(job != null, M + ": dock launch made a site job (" + job?.Describe() + ")");
            if (job == null) yield break;
            Locate(job, out var site);
            yield return Wait(3, "scaffold shows");
            var before = SlHave(site);
            Shot("sc-cancel-before"); yield return Wait(1, "shot");
            ShipyardScenario.Instance.DoCancel(job);
            yield return ScUntil(() => Scaffolding.Events.Any(e => e.Contains("cancelled")), 10, "scaffold removed");
            var after = SlHave(site);
            L(M + ": cancel: site before " + SlStr(before) + " after " + SlStr(after) + "; scaffold events " + string.Join(" | ", Scaffolding.Events.ToArray()));
            Check(ScJob() == null && Scaffolding.Events.Any(e => e.Contains("cancelled")) && after.TryGetValue("Ore", out double oa) && oa > before["Ore"] + 1, M + ": 2 cancel removed the scaffold and refunded Ore");
            Shot("sc-cancel-after"); yield return Wait(1, "shot");
            yield return StToKsc();

            // ---- 1. launch again, complete; teardown frozen at 50 %.
            Step(M + " teardown");
            Scaffolding.Events.Clear(); CraftSiteLaunch.Events.Clear(); CraftSiteLaunch.Spawned = null;
            yield return ScDockLaunch(M, "sc-t1");
            job = ScJob();
            if (job == null) { Check(false, M + ": second job"); yield break; }
            yield return Wait(3, "scaffold");
            Vector3 scLocal = Vector3.zero; Part scSp = null;
            {
                ScSiteUp(job, out var scV); scSp = scV?.parts.FirstOrDefault(x => x.persistentId == job.PortPartPersistentId);
                var sr = Object.FindObjectsOfType<MeshFilter>().Where(f => f.sharedMesh != null && f.sharedMesh.name == "scaffold").Select(f => f.GetComponent<MeshRenderer>()).FirstOrDefault(r => r != null);
                if (scSp != null && sr != null) { scLocal = scSp.transform.InverseTransformPoint(sr.bounds.center); L(M + ": GEOM scaffold centre in site-part frame " + scLocal.ToString("F2")); }
            }
            {
                // The FULL scaffold before the teardown, framed from outside with highlighting off; frame time with it standing.
                var fr0 = Object.FindObjectsOfType<MeshFilter>().Where(f => f.sharedMesh != null && f.sharedMesh.name == "scaffold").Select(f => f.GetComponent<MeshRenderer>()).FirstOrDefault(r => r != null);
                if (fr0 != null)
                {
                    ScNoHighlight(); ScCensus(M + " full");
                    var tp = fr0.bounds.center; float size = fr0.bounds.size.magnitude;
                    var fwd = ScSiteFwd(job); if (fwd == Vector3.zero) fwd = -FlightCamera.fetch.transform.forward;
                    float d = Mathf.Max(6f, size * 1.2f);
                    var dir = ScClear(tp + fwd * d, tp, null) || !ScClear(tp - fwd * d, tp, null) ? fwd : -fwd;
                    var fc = FlightCamera.fetch; fc.DeactivateUpdate();
                    float sum = 0; int nf = 0;
                    for (float t = Time.realtimeSinceStartup; Time.realtimeSinceStartup - t < 3; nf++) { fc.transform.position = tp + dir * d; fc.transform.LookAt(tp, FlightGlobals.getUpAxis(tp)); yield return null; if (nf > 5) sum += Time.unscaledDeltaTime; }
                    float withMs = sum / Mathf.Max(1, nf - 6) * 1000;
                    fr0.enabled = false; sum = 0; nf = 0;
                    for (float t = Time.realtimeSinceStartup; Time.realtimeSinceStartup - t < 3; nf++) { yield return null; if (nf > 5) sum += Time.unscaledDeltaTime; }
                    float withoutMs = sum / Mathf.Max(1, nf - 6) * 1000;
                    fr0.enabled = true;
                    L(M + ": PERF frame time (same view) scaffold shown " + withMs.ToString("F2") + " ms, hidden " + withoutMs.ToString("F2") + " ms; " + fr0.GetComponent<MeshFilter>().sharedMesh.vertexCount + " v");
                    fc.ActivateUpdate();
                    yield return ScLook(tp, dir, d, "sc-full-closeup");
                }
            }
            {
                // Lit scaffold from outside with the sun to one side: shading and occlusion against the station.
                var fr1 = Object.FindObjectsOfType<MeshFilter>().Where(f => f.sharedMesh != null && f.sharedMesh.name == "scaffold").Select(f => f.GetComponent<MeshRenderer>()).FirstOrDefault(r => r != null);
                if (fr1 != null)
                {
                    var tp = fr1.bounds.center; float d = ScHalfFrameDist(fr1.bounds.size.magnitude * 0.7f);
                    var sun = (Planetarium.fetch.Sun.transform.position - tp).normalized;
                    var best = ScSunDir(tp, d, out bool clr);
                    foreach (var m in fr1.sharedMaterials) L(M + ": material " + m.name + " shader " + m.shader.name + " _Color " + m.color + (m.HasProperty("_MainTex") ? " tex " + m.GetTexture("_MainTex") : ""));
                    L(M + ": LIT shot from the sunlit side: sun angle to view " + Vector3.Angle(sun, best).ToString("F0") + " deg, " + d.ToString("F1") + " m, clear " + clr + ", shader " + fr1.sharedMaterial?.shader?.name + ", queue " + fr1.sharedMaterial?.renderQueue + ", submeshes " + fr1.GetComponent<MeshFilter>().sharedMesh.subMeshCount + ", shadows " + fr1.shadowCastingMode);
                    Check(fr1.sharedMaterials.Length == 3 && fr1.sharedMaterial.renderQueue == 2000, M + ": scaffold is opaque and lit (3 submesh materials, geometry queue)");
                    yield return ScLook(tp, best, d, "sc-lit");
                }
            }
            Scaffolding.DevFreezeAt = new[] { 0.25f, 0.5f, 0.75f };
            job.WorkDone = job.WorkRequired;
            foreach (var f in new[] { "0.25", "0.50", "0.75" })
            {
                yield return ScUntil(() => Scaffolding.Events.Any(e => e.StartsWith("frozen " + f)), 40, "frozen " + f);
                bool fz = Scaffolding.Events.Any(e => e.StartsWith("frozen " + f));
                Check(fz, M + ": 1 teardown frozen at " + f);
                if (!fz) break;
                var rend = Object.FindObjectsOfType<MeshFilter>().Where(x => x.sharedMesh != null && x.sharedMesh.name == "scaffold").Select(x => x.GetComponent<MeshRenderer>()).FirstOrDefault(r => r != null);
                if (rend != null)
                {
                    ScNoHighlight(); ScCensus(M + " " + f);
                    var tp = rend.bounds.center;
                    float size = rend.bounds.size.magnitude;
                    var fwd = ScSiteFwd(job); if (fwd == Vector3.zero) fwd = -FlightCamera.fetch.transform.forward;
                    // Framed on the scaffold's base half (where the stepped pillars stand), from the sunlit side.
                    var su = ScSiteUp(job, out _);
                    tp -= su * (Vector3.Dot(rend.bounds.extents, new Vector3(Mathf.Abs(su.x), Mathf.Abs(su.y), Mathf.Abs(su.z))) * 0.4f);
                    float d = ScHalfFrameDist(size * 0.6f);
                    var dir = ScSunDir(tp, d, out _);
                    yield return ScLook(tp, dir, d, "sc-teardown-" + f.Replace("0.", "") + "-closeup");
                }
                Scaffolding.DevHeld = false;
            }
            Scaffolding.DevFreezeAt = null; Scaffolding.DevHeld = false;
            yield return ScUntil(() => Scaffolding.Events.Contains("teardown done") && CraftSiteLaunch.Spawned != null, 30, "teardown done");
            var nv = CraftSiteLaunch.Spawned;
            Check(nv != null && Scaffolding.Events.Contains("teardown done"), M + ": 1 craft spawned, teardown done");
            if (nv == null) yield break;
            if (scSp != null)
            {
                bool any = false; var cb = new Bounds();
                foreach (var q in nv.parts) foreach (var c in q.GetComponentsInChildren<Collider>()) { if (!c.enabled || c.isTrigger || c.gameObject.layer == 21) continue; if (!any) { cb = c.bounds; any = true; } else cb.Encapsulate(c.bounds); }
                var cl = scSp.transform.InverseTransformPoint(cb.center);
                L(M + ": GEOM spawned craft centre in site-part frame " + cl.ToString("F2") + " vs scaffold " + scLocal.ToString("F2") + ": " + (cl - scLocal).magnitude.ToString("F2") + " m apart");
                L(M + ": (info only) collider-bounds centre vs scaffold-bounds centre " + (cl - scLocal).magnitude.ToString("F2") + " m");
            }
            if (scSp != null)
            {
                var rl = scSp.transform.InverseTransformPoint(nv.rootPart.transform.position);
                float dr = (rl - Scaffolding.LastRootLocal).magnitude;
                L(M + ": GEOM root: scaffold design " + Scaffolding.LastRootLocal.ToString("F2") + ", spawn design " + CraftSiteLaunch.DesignRootLocal.ToString("F2") + ", spawned " + rl.ToString("F2") + ": " + dr.ToString("F2") + " m");
                Check(dr < 0.3f, M + ": spawned root within 0.3 m of the scaffold's design root (" + dr.ToString("F2") + " m)");
            }
            if (scSp != null)
            {
                for (float tw = Time.realtimeSinceStartup; Time.time - CraftSiteLaunch.SpawnedAt < 10.5f && Time.realtimeSinceStartup - tw < 15; ) yield return null;
                bool any = false; var cb = new Bounds();
                foreach (var q in nv.parts) foreach (var c in q.GetComponentsInChildren<Collider>()) { if (!c.enabled || c.isTrigger || c.gameObject.layer == 21) continue; if (!any) { cb = c.bounds; any = true; } else cb.Encapsulate(c.bounds); }
                var cl = scSp.transform.InverseTransformPoint(cb.center);
                var rl = scSp.transform.InverseTransformPoint(nv.rootPart.transform.position);
                float dd = (rl - Scaffolding.LastRootLocal).magnitude;
                L(M + ": GEOM DRIFT at t+" + (Time.time - CraftSiteLaunch.SpawnedAt).ToString("F1") + " s after spawn: root " + rl.ToString("F2") + " vs design root " + Scaffolding.LastRootLocal.ToString("F2") + ": " + dd.ToString("F2") + " m; relative " + (nv.obt_velocity - scSp.vessel.obt_velocity).magnitude.ToString("F3") + " m/s; (info) collider-bounds centre vs scaffold-bounds centre " + (cl - scLocal).magnitude.ToString("F2") + " m");
                Check(dd < 0.3f, M + ": spawned root within 0.3 m of the design root 10 s after spawn (" + dd.ToString("F2") + " m)");
            }
            yield return ScWatch(nv, ScSiteUp(job, out _), M, "1 site-job craft", 70);

            // ---- 3. refit at the dock through the nearest-site route.
            Step(M + " refit");
            FlightGlobals.SetActiveVessel(nv); yield return Wait(2, "active");
            // The site has no kerbals, so the new craft spawned empty: seat one so the refit has crew to carry over.
            if (nv.GetCrewCount() == 0)
            {
                var cap = nv.parts.FirstOrDefault(p => p.CrewCapacity > 0);
                var k = HighLogic.CurrentGame.CrewRoster.Crew.FirstOrDefault(c => c.rosterStatus == ProtoCrewMember.RosterStatus.Available);
                if (k == null) { k = HighLogic.CurrentGame.CrewRoster.GetNewKerbal(ProtoCrewMember.KerbalType.Crew); k.rosterStatus = ProtoCrewMember.RosterStatus.Available; L(M + ": roster had no available kerbal; hired " + k.name); }
                if (cap != null && k != null) { cap.AddCrewmember(k); k.rosterStatus = ProtoCrewMember.RosterStatus.Assigned; nv.CrewListSetDirty(); GameEvents.onVesselCrewWasModified.Fire(nv); }
                L(M + ": seated " + k?.name + " in " + cap?.partInfo.name);
                yield return Wait(1, "seated");
            }
            var crew0 = nv.GetVesselCrew().Select(c => c.name).ToList(); uint pid0 = nv.persistentId;
            var nr = typeof(ShipyardScenario).Assembly.GetType("KSPShipyard.NearestRefit");
            var target = nr.GetMethod("Find", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { nv });
            Check(target != null, M + ": nearest site found for the refit");
            if (target == null) yield break;
            nr.GetMethod("Go", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new[] { target });
            yield return StWaitScene(GameScenes.EDITOR, "refit editor");
            yield return ScUntil(() => EditorLogic.fetch != null && EditorLogic.fetch.ship != null && EditorLogic.fetch.ship.parts.Count > 0 && ScBaseline(), 60, "refit editor loaded + baseline");
            Check(ScBaseline(), M + ": refit editor loaded and cost baseline taken");
            if (!ScBaseline()) yield break;
            yield return Wait(1, "settle");
            var el = EditorLogic.fetch;
            // Any free stack node on the ship takes the battery.
            Part host = null; string hostNode = null;
            foreach (var p in el.ship.parts) { var fn = p.attachNodes.FirstOrDefault(n => n.attachedPart == null && n.nodeType == AttachNode.NodeType.Stack); if (fn != null) { host = p; hostNode = fn.id; break; } }
            L(M + ": refit in editor: " + el.ship.parts.Count + " parts; adding a battery on " + host?.partInfo.name + " node " + hostNode);
            int n0 = el.ship.parts.Count;
            if (host != null) AttachStack(host, "batteryBankMini", hostNode);
            yield return Wait(2, "modified");
            Check(el.ship.parts.Count == n0 + 1, M + ": battery added in the refit editor");
            Shot("sc-refit-editor"); yield return Wait(1, "shot");
            CraftSiteLaunch.Events.Clear(); CraftSiteLaunch.Spawned = null; Scaffolding.Events.Clear();
            yield return SlLaunchClick(M);
            yield return StWaitScene(GameScenes.FLIGHT, "refit launch");
            yield return ScUntil(() => ScJob() != null || CraftSiteLaunch.Spawned != null, 40, "refit job");
            L(M + ": refit events " + string.Join(" | ", CraftSiteLaunch.Events.ToArray()));
            job = ScJob();
            Check(CraftSiteLaunch.Events.Any(e => e.Contains("(1 of ")) && job != null && job.WorkRequired > 0, M + ": 3 refit work counts only the added part (1 of N, work " + job?.WorkRequired.ToString("F2") + " h)");
            if (job == null) yield break;
            yield return ScUntil(() => FlightGlobals.ready && !FlightGlobals.Vessels.Any(v => v.persistentId == pid0), 30, "original held");
            Check(!FlightGlobals.Vessels.Any(v => v.persistentId == pid0) && job.SiteData.HasNode("HELD_ORIGINAL"), M + ": 3 original gone (held in the job) while the refit job runs; scaffold " + Scaffolding.Events.Count + " event(s)");
            Shot("sc-refit-running"); yield return Wait(1, "shot");
            string jobId = job.Id;
            GamePersistence.SaveGame("sc-precancel", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            yield return Wait(1, "saved");
            Locate(job, out site);
            var b2 = SlHave(site);
            var refunded = new Dictionary<string, double>(job.Refunded);
            L(M + ": refit job refunded [" + SlStr(refunded) + "]");
            ShipyardScenario.Instance.DoCancel(job);
            yield return ScUntil(() => ScJob() == null, 10, "cancel");
            yield return Wait(1, "cancel settles");
            Locate(job, out site);
            var a2 = SlHave(site ?? FlightGlobals.Vessels.FirstOrDefault(v => v.persistentId == job.VesselPersistentId));
            L(M + ": refit cancel: site before " + SlStr(b2) + " after " + SlStr(a2));
            bool tookBack = refunded.All(kv => (b2.TryGetValue(kv.Key, out double bb) ? bb : 0) - (a2.TryGetValue(kv.Key, out double aa) ? aa : 0) > kv.Value - 1e-3);
            yield return ScUntil(() => FlightGlobals.Vessels.Any(v => v.persistentId == pid0 && v.loaded && !v.packed), 30, "original restored");
            var origAfter = FlightGlobals.Vessels.FirstOrDefault(v => v.persistentId == pid0);
            if (origAfter != null) { var bu = (origAfter.rootPart.transform.position - origAfter.mainBody.position).normalized; L(M + ": restored original crew " + string.Join(", ", origAfter.GetVesselCrew().Select(c => c.name).ToArray()) + " root up angle " + Vector3.Angle(origAfter.rootPart.transform.up, bu).ToString("F1") + " situation " + origAfter.situation); }
            Check(origAfter != null && crew0.All(c => origAfter.GetVesselCrew().Any(x => x.name == c)), M + ": 3 cancel restores the original's crew");
            Check(ScJob() == null && origAfter != null && origAfter.parts.Count == nv.parts.Count && tookBack, M + ": 3 refit cancel: job gone, refund taken back (" + refunded.Count + " res), original intact (" + origAfter?.parts.Count + " parts)");
            Shot("sc-refit-cancel"); yield return Wait(1, "shot");

            // Back to the save before the cancel; complete the job there.
            var g2 = GamePersistence.LoadGame("sc-precancel", HighLogic.SaveFolder, true, false);
            int ai = g2.flightState.protoVessels.FindIndex(pv => pv.persistentId == job.VesselPersistentId);   // the site: the original is held in the job
            FlightDriver.StartAndFocusVessel(g2, ai < 0 ? 0 : ai);
            yield return ScUntil(() => HighLogic.LoadedScene == GameScenes.FLIGHT && FlightGlobals.ready && ScJob() != null && ScJob().Id == jobId, 60, "reloaded with the job");
            job = ScJob();
            Check(job != null, M + ": quickload to the pre-cancel save restores the refit job");
            if (job == null) yield break;
            yield return Wait(3, "settle");
            CraftSiteLaunch.Spawned = null;
            job.WorkDone = job.WorkRequired;
            var rScRoot = Scaffolding.LastRootLocal; uint rPort = job.PortPartPersistentId;
            yield return ScUntil(() => CraftSiteLaunch.Spawned != null && !FlightGlobals.Vessels.Any(v => v.persistentId == pid0), 60, "refit spawn");
            if (CraftSiteLaunch.Spawned != null)
            {
                ScSiteUp(job, out var rsv); var rsp = rsv?.parts.FirstOrDefault(x => x.persistentId == rPort);
                if (rsp != null)
                {
                    var rl = rsp.transform.InverseTransformPoint(CraftSiteLaunch.Spawned.rootPart.transform.position);
                    float dr = (rl - rScRoot).magnitude;
                    L(M + ": GEOM refit root: scaffold design " + rScRoot.ToString("F2") + ", spawned " + rl.ToString("F2") + ": " + dr.ToString("F2") + " m");
                    Check(dr < 0.3f, M + ": 3 refit spawned root within 0.3 m of its scaffold's design root (" + dr.ToString("F2") + " m)");
                }
                else L(M + ": refit alignment: site part not found");
            }
            yield return Wait(3, "crew moves");
            var rv = CraftSiteLaunch.Spawned;
            var crew1 = rv != null ? rv.GetVesselCrew().Select(c => c.name).ToList() : new List<string>();
            if (rv != null) { FlightGlobals.SetActiveVessel(rv); yield return ScUntil(() => rv.loaded && !rv.packed, 20, "new craft unpacked"); crew1 = rv.GetVesselCrew().Select(c => c.name).ToList(); }
            L(M + ": refit completed; parts " + rv?.parts.Count + "; crew " + string.Join(", ", crew0.ToArray()) + " -> " + string.Join(", ", crew1.ToArray()) + "; original present " + FlightGlobals.Vessels.Any(v => v.persistentId == pid0));
            Check(rv != null && crew0.Count > 0 && crew0.All(crew1.Contains) && !FlightGlobals.Vessels.Any(v => v.persistentId == pid0), M + ": 3 refit replaced the original, crew in the new craft (" + string.Join(", ", crew1.ToArray()) + ")");
            if (rv != null)
            {
                yield return ScWatch(rv, ScSiteUp(job, out var rs), M, "3 refit craft", 71);
                ScNoHighlight(); ScCensus(M + " refit done", 0);
                var rb = rv.rootPart.transform.position; float sz = 0;
                foreach (var q in rv.parts) sz = Mathf.Max(sz, (q.transform.position - rb).magnitude);
                var fwd = ScSiteFwd(job); if (fwd == Vector3.zero) fwd = Vector3.forward;
                float d = Mathf.Max(10f, sz * 3f);
                bool cp = ScClear(rv.CoM + fwd * d, rv.CoM, rv), cm = ScClear(rv.CoM - fwd * d, rv.CoM, rv);
                var dir = cp || !cm ? fwd : -fwd;
                L(M + ": refit-done shot along " + (dir == fwd ? "+" : "-") + "site forward from " + d.ToString("F1") + " m; clear +" + cp + " -" + cm);
                yield return ScLook(rv.CoM, dir, d, "sc-refit-done");
            }
            else { Shot("sc-refit-done"); yield return Wait(1, "shot"); }
            L("SC: end");
        }

        static void Locate(ShipyardJob job, out Vessel v) => ShipyardScenario.Locate(job, out v, out _, out _);
    }
}
