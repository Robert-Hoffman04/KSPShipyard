using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using KSPShipyard;
using UnityEngine;

// Bug-fix pass 31 (0.1.29, PLAN §14 asteroids): an orbital yard builds a port + claw, the claw grabs a stock asteroid, and
// the docked side (port, claw, asteroid) is refitted: the asteroid is frozen and drawn, a part surface-attaches to it, the
// job completes with the asteroid unchanged; a second refit finds that part free, and Cancel brings everything back.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        const string Bf31Claw = "GrapplingDevice", Bf31Srf = "linearRcs";

        sealed class RockState { public int Seed; public string Url; public float Mass; public string Res; }

        static RockState Rock(Part p)
        {
            var m = p.FindModuleImplementing<ModuleAsteroid>();
            var res = string.Join(";", p.Modules.OfType<ModuleAsteroidResource>().Select(r => r.resourceName + "=" + r.abundance.ToString("R")).ToArray())
                + "|" + string.Join(";", p.Resources.Cast<PartResource>().Select(r => r.resourceName + "=" + r.amount.ToString("F3") + "/" + r.maxAmount.ToString("F3")).ToArray());
            return new RockState { Seed = m != null ? m.seed : 0, Url = m?.prefabBaseURL, Mass = p.mass, Res = res };
        }

        static string Desc(RockState r) => $"seed {r.Seed}, {r.Url}, mass {r.Mass:F4}, res [{r.Res}]";

        static bool SameRock(RockState a, RockState b) => a.Seed == b.Seed && a.Url == b.Url && Math.Abs(a.Mass - b.Mass) < 1e-3 && a.Res == b.Res;

        /// <summary>Surface attachment the editor's way, cast from far out (an asteroid is many metres across).</summary>
        static object SurfaceOnFar(Part held, Part parent, Vector3 dir, float far)
        {
            var origin = parent.transform.position + dir * far;
            var hits = Physics.RaycastAll(origin, -dir, far * 2, global::Part.layerMask.value | 1);
            var hit = hits.Where(h => h.collider.GetComponentInParent<Part>() == parent).OrderBy(h => h.distance).FirstOrDefault();
            if (hit.collider == null) throw new Exception("no surface on " + parent.partInfo.name + " (" + hits.Length + " hits: " + string.Join(", ", hits.Select(h => h.collider.name + "@" + h.collider.gameObject.layer).ToArray()) + ")");
            var rot = Quaternion.LookRotation(hit.normal, parent.transform.rotation * Vector3.up) * Quaternion.LookRotation(held.srfAttachNode.orientation, Vector3.up);
            var pos = hit.point - rot * held.attRotation * held.srfAttachNode.position;
            return MakeAttachment(held, parent, AttachModes.SRF_ATTACH, held.srfAttachNode, null, pos, rot);
        }

        IEnumerator Bugfix31(string orbitalYardCraft)
        {
            const string M = "BF31";
            Step(M + " build");
            var pr = PartLoader.getPartInfoByName("PotatoRoid");
            L(M + ": database PotatoRoid prefab " + (pr == null ? "no part" : pr.partPrefab == null ? "null" : "ok"));
            yield return LaunchYard(orbitalYardCraft, "Runway");
            var home = FlightGlobals.GetHomeBody();
            FlightGlobals.fetch.SetShipOrbit(FlightGlobals.Bodies.IndexOf(home), 0, home.Radius + 100000, 0, 0, 0, 0, 0);
            yield return Wait(12, "orbit settle");
            yield return FocusKsp();
            var port = Port();
            var yard = port.vessel;
            foreach (var p in yard.parts) if (p.Resources.Contains("Ore")) { p.Resources["Ore"].maxAmount = 400; p.Resources["Ore"].amount = 300; }
            port.DesignCraftHere();
            yield return WaitReady(M + " design");
            var made = new List<Part>();
            yield return PickAndAttach("dockingPort2", h => StackNodes(h, "top", EditorLogic.RootPart, port.DockingNode.referenceNode.id), 0, made);
            var dPort = made[0];
            yield return PickAndAttach(Bf31Claw, h => StackNodes(h, h.FindAttachNode("top") != null ? "top" : h.attachNodes[0].id, dPort, "bottom"), 0, made);
            DesignSession.Instance.Check();
            L(M + " build: " + string.Join(" | ", DesignSession.Instance.BlockReasons.ToArray()));
            EditorLogic.fetch.launchBtn.onClick.Invoke();
            yield return WaitClosed(M + " begin");
            yield return Wait(3, "charged");
            var job = DesignSession.LastBegun;
            if (job == null) { Check(false, M + ": no job"); yield break; }
            job.WorkDone = job.WorkRequired;
            ShipyardScenario.Instance.StepAll();
            float t0 = Time.realtimeSinceStartup;
            while ((ShipyardSpawner.Busy || ShipyardScenario.Instance.Jobs.Contains(job)) && Time.realtimeSinceStartup - t0 < 60) yield return null;
            yield return Wait(3, "spawned");
            var claw = ShipyardSpawner.Last.Parts.FirstOrDefault(p => p != null && p.partInfo.name == Bf31Claw);
            if (claw == null) { Check(false, M + ": no claw spawned"); yield break; }
            yard = port.vessel;
            if (FlightGlobals.ActiveVessel != yard) { FlightGlobals.ForceSetActiveVessel(yard); yield return Wait(2, "active"); }

            Step(M + " asteroid");
            var o = yard.orbit;
            var orb = new Orbit(o.inclination, o.eccentricity, o.semiMajorAxis, o.LAN, o.argumentOfPeriapsis, o.meanAnomalyAtEpoch + 60.0 / o.semiMajorAxis, o.epoch, o.referenceBody);
            var pv = DiscoverableObjectsUtil.SpawnAsteroid("BF31 rock", orb, 4242, UntrackedObjectClass.A, 1e7, 1e7);
            var av = pv.vesselRef;
            t0 = Time.realtimeSinceStartup;
            while ((av == null || !av.loaded || av.packed) && Time.realtimeSinceStartup - t0 < 30) { yield return null; av = pv.vesselRef; }
            if (av == null || !av.loaded) { Check(false, M + ": the asteroid never loaded"); yield break; }
            yield return Wait(2, "asteroid loaded");
            var rockPart = av.rootPart;
            L(M + ": asteroid " + av.vesselName + " part " + rockPart.partInfo.name + ", partInfo is database's " + (rockPart.partInfo == pr) + ", prefab " + (rockPart.partInfo.partPrefab == null ? "null" : "ok") + ", " + Desc(Rock(rockPart)));
            // The claw armed (its animation), the asteroid put 0.3 m in front of its grapple node, at rest: the stock claw grabs it.
            var anim = claw.FindModulesImplementing<ModuleAnimateGeneric>().FirstOrDefault();
            if (anim != null && anim.animTime < 0.5f) anim.Toggle();
            var gn = claw.FindModuleImplementing<ModuleGrappleNode>();
            yield return Wait(4, "claw armed");
            var nt = gn.nodeTransform;
            av.SetPosition(nt.position + nt.forward * 40f);
            av.ChangeWorldVelocity(yard.rootPart.rb.velocity - av.rootPart.rb.velocity);
            yield return new WaitForFixedUpdate(); yield return new WaitForFixedUpdate();
            var hits = Physics.RaycastAll(nt.position, nt.forward, 80f).Where(h => h.collider.GetComponentInParent<Part>() == rockPart).OrderBy(h => h.distance).ToList();
            if (hits.Count == 0) { Check(false, M + ": no ray hit on the asteroid"); yield break; }
            av.SetPosition(av.transform.position - nt.forward * (hits[0].distance - 0.3f));
            av.ChangeWorldVelocity(yard.rootPart.rb.velocity - av.rootPart.rb.velocity);
            t0 = Time.realtimeSinceStartup;
            while (rockPart.vessel != port.vessel && Time.realtimeSinceStartup - t0 < 6) yield return null;
            if (rockPart.vessel != port.vessel)
            {
                // The magnets didn't catch it: the claw's own contact step (its ray hit, then the stock Grapple).
                var h2 = Physics.RaycastAll(nt.position, nt.forward, 80f).Where(h => h.collider.GetComponentInParent<Part>() == rockPart).OrderBy(h => h.distance).ToList();
                L(M + ": no catch; gap now " + (h2.Count > 0 ? h2[0].distance.ToString("F2") : "no hit") + " m; grappling the stock way by its contact step");
                if (h2.Count > 0)
                {
                    var tr = Traverse.Create(gn);
                    tr.Field("hit").SetValue(h2[0]);
                    tr.Field("otherPart").SetValue(rockPart);
                    gn.dockedPartUId = rockPart.flightID;
                    AccessTools.Method(typeof(ModuleGrappleNode), "Grapple").Invoke(gn, new object[] { rockPart, rockPart });
                    { var f = Traverse.Create(gn).Field("fsm").GetValue<KerbalFSM>(); f.StartFSM(Traverse.Create(gn).Field("st_grappled").GetValue<KFSMState>()); }
                }
                t0 = Time.realtimeSinceStartup;
                while (rockPart.vessel != port.vessel && Time.realtimeSinceStartup - t0 < 10) yield return null;
            }
            yield return Wait(3, "grabbed");
            L(M + ": claw state " + gn.state + ", rock vessel same " + (rockPart.vessel == port.vessel));
            Check(rockPart.vessel == port.vessel, M + ": the claw grabbed the asteroid (" + gn.state + ")");
            if (rockPart.vessel != port.vessel) yield break;
            yield return Bf31Refit(port, rockPart);
        }

        static string Bf31Spec() { var f = System.IO.Path.Combine(KSPUtil.ApplicationRootPath, "shipyard-dev-bf31"); return System.IO.File.Exists(f) ? System.IO.File.ReadAllText(f).Trim() : null; }

        /// <summary>BF31 from a save with the asteroid already grappled (flag file "shipyard-dev-bf31": "saveFolder|saveName").</summary>
        IEnumerator Bugfix31Save(string spec)
        {
            const string M = "BF31";
            var a = spec.Split('|');
            Step(M + " load " + a[0] + "/" + a[1]);
            yield return new WaitForSeconds(5);
            HighLogic.SaveFolder = a[0];
            var game = GamePersistence.LoadGame(a[1], a[0], true, false);
            if (game == null) throw new Exception("could not load " + a[0] + "/" + a[1]);
            HighLogic.CurrentGame = game;
            FlightDriver.StartAndFocusVessel(game, game.flightState.activeVesselIdx);
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
            yield return Wait(10, "settle");
            yield return FocusKsp();
            var port = Port();
            var rockPart = port?.vessel.parts.FirstOrDefault(p => p.FindModuleImplementing<ModuleAsteroid>() != null);
            var gn = port?.vessel.FindPartModuleImplementing<ModuleGrappleNode>();
            L(M + ": vessel " + port?.vessel.vesselName + " " + port?.vessel.parts.Count + " parts, claw " + gn?.state + ", rock " + (rockPart == null ? "none" : rockPart.partInfo.name + " prefab " + (rockPart.partInfo.partPrefab == null ? "null" : "ok") + ", " + Desc(Rock(rockPart))));
            Check(port != null && rockPart != null, M + ": the save loads with the asteroid grappled (" + gn?.state + ")");
            if (port == null || rockPart == null) yield break;
            L(M + ": area " + BuildAreaCollector.Collect(port, ShipyardConfig.Settings).Summary() + "; other " + RefitState.FindOther(port)?.partInfo.name);
            yield return Bf31Refit(port, rockPart);
        }

        IEnumerator Bf31Refit(ModuleShipyardPort port, Part rockPart)
        {
            const string M = "BF31";
            var made = new List<Part>();
            ShipyardJob job;
            float t0;
            var yard = port.vessel;
            FlightCamera.fetch.SetTargetPart(port.part);
            if (FlightGlobals.ActiveVessel != yard) { FlightGlobals.ForceSetActiveVessel(yard); yield return Wait(2, "active"); }
            var rock0 = Rock(rockPart);
            L(M + ": rock before " + Desc(rock0) + "; prefab " + (rockPart.partInfo.partPrefab == null ? "null" : "ok"));
            Cam(40, 0.3f, 2.2f);
            yield return Wait(1, "cam");
            Shot("bf31-grabbed");
            yield return Wait(0.5f, "shot");

            // ---------------- refit 1: frozen, drawn, a part surface-attached to the rock, Begin, complete.
            Step(M + " refit");
            var yardRes0 = VesselResources(yard);
            yield return Bf29Click(port, t => t.StartsWith("Refit"), M + " open");
            yield return WaitReady(M + " open");
            var ds = DesignSession.Instance;
            var el = EditorLogic.fetch;
            var st = ds?.Refit;
            Check(EditorHost.Hosting && st != null, M + ": the refit opens with an asteroid on the docked side");
            if (st == null) yield break;
            var dRock = el.ship.parts.FirstOrDefault(p => p.partInfo.name == "PotatoRoid");
            var dClaw = el.ship.parts.FirstOrDefault(p => p.partInfo.name == Bf31Claw);
            var dPort2 = el.ship.parts.FirstOrDefault(p => p.partInfo.name == "dockingPort2" && p != EditorLogic.RootPart);
            L(M + ": design parts " + string.Join(", ", el.ship.parts.Select(p => p.partInfo.name).ToArray()));
            Check(dRock != null, M + ": the asteroid is in the design");
            if (dRock == null) { EditorHost.Close(M + " close"); yield return WaitClosed(M + " close"); yield break; }
            var rends = dRock.GetComponentsInChildren<Renderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy).ToList();
            var cols = dRock.GetComponentsInChildren<Collider>(true).Where(c => c.enabled && !c.isTrigger).ToList();
            float size = rends.Count > 0 ? rends.Select(r => r.bounds.size.magnitude).Max() : 0;
            L(M + ": design rock " + rends.Count + " renderer(s), " + cols.Count + " collider(s) (layers " + string.Join(",", cols.Select(c => c.gameObject.layer.ToString()).ToArray()) + "), size " + size.ToString("F2") + ", mass " + dRock.mass.ToString("F3"));
            Check(rends.Count > 0 && size > 2 && cols.Count > 0, M + ": the asteroid is drawn (" + rends.Count + " renderers, size " + size.ToString("F1") + " m) with a collider");
            Check(st.IsFrozen(dRock) && dClaw != null && st.IsFrozen(dClaw) && dPort2 != null && st.IsFrozen(dPort2), M + ": the asteroid, the claw and the port are frozen (" + st.Frozen.Count + ")");
            Cam(40, 0.3f, 2.2f);
            yield return Wait(1, "cam");
            Shot("bf31-design");
            yield return Wait(0.5f, "shot");
            var away = (dRock.transform.position - dClaw.transform.position).normalized;
            var side = Vector3.Cross(away, dRock.transform.up).normalized;
            if (side.sqrMagnitude < 0.1f) side = Vector3.Cross(away, Vector3.right).normalized;
            Exception ex = null;
            var attach = PickAndAttach(Bf31Srf, h => SurfaceOnFar(h, dRock, side, 60f), 0, made);
            while (true)
            {
                try { if (!attach.MoveNext()) break; }
                catch (Exception e) { ex = e; break; }
                yield return attach.Current;
            }
            if (ex != null) L(M + ": surface attach failed: " + ex.Message);
            var dNew = made.FirstOrDefault();
            Check(ex == null && dNew != null && dNew.parent == dRock && dNew.attachMode == AttachModes.SRF_ATTACH && !st.IsFrozen(dNew),
                M + ": a new part surface-attaches to the asteroid and is free");
            ds.Check();
            yield return Wait(1, "checked");
            var c = ds.Cost;
            L(M + ": cost frozen " + c.Frozen + ", kept " + c.Kept + ", added " + c.Added + ", removed " + c.Removed + ", total [" + Fmt(c.Total) + "], refund [" + Fmt(c.Refund) + "]; reasons [" + string.Join(" | ", ds.BlockReasons.ToArray()) + "]");
            Check(c.Added == 1 && c.Removed == 0 && c.Refund.Count == 0, M + ": only the new part is charged; the asteroid is neither charged nor refunded");
            Shot("bf31-attached");
            yield return Wait(0.5f, "shot");
            yield return FocusKsp();
            yield return OsClick(ScreenCenter(el.launchBtn.gameObject), false);
            yield return WaitClosed(M + " begin");
            yield return Wait(3, "charged");
            job = DesignSession.LastBegun;
            Check(job != null && job.Refit && job.State == JobState.Running, M + ": Begin starts the refit job (" + job?.Describe() + ")");
            if (job == null || !job.Refit) yield break;
            job.WorkDone = job.WorkRequired;
            ShipyardScenario.Instance.StepAll();
            t0 = Time.realtimeSinceStartup;
            while ((ShipyardSpawner.Busy || ShipyardScenario.Instance.Jobs.Contains(job)) && Time.realtimeSinceStartup - t0 < 60) yield return null;
            yield return Wait(5, "spawned");
            var res = ShipyardSpawner.Last.Parts.Where(p => p != null).ToList();
            var nRock = res.FirstOrDefault(p => p.partInfo.name == "PotatoRoid");
            var nSrf = res.FirstOrDefault(p => p.partInfo.name == Bf31Srf);
            L(M + ": refitted " + (ShipyardSpawner.Last.Ok ? "ok" : "FAILED " + ShipyardSpawner.Last.Message) + ": " + string.Join(", ", res.Select(p => p.partInfo.name).ToArray()));
            Check(ShipyardSpawner.Last.Ok && nRock != null && nSrf != null && nSrf.parent == nRock, M + ": the refitted ship spawns with the asteroid and the new part on it");
            if (nRock == null) yield break;
            var rock1 = Rock(nRock);
            L(M + ": rock after " + Desc(rock1));
            Check(SameRock(rock0, rock1), M + ": the asteroid's seed, size, mass and resources are unchanged (" + Desc(rock0) + " -> " + Desc(rock1) + ")");
            yard = port.vessel;
            Cam(40, 0.3f, 2.2f);
            yield return Wait(1, "cam");
            Shot("bf31-refitted");
            yield return Wait(0.5f, "shot");

            // ---------------- refit 2: the part on the asteroid is free (real click picks it up); it is removed, Begin, then Cancel.
            Step(M + " refit 2");
            yield return Bf29Click(port, t => t.StartsWith("Refit"), M + " open 2");
            yield return WaitReady(M + " open 2");
            ds = DesignSession.Instance; el = EditorLogic.fetch; st = ds?.Refit;
            if (st == null) { Check(false, M + ": the second refit opens"); yield break; }
            dRock = el.ship.parts.FirstOrDefault(p => p.partInfo.name == "PotatoRoid");
            var dSrf = el.ship.parts.FirstOrDefault(p => p.partInfo.name == Bf31Srf);
            Check(dRock != null && st.IsFrozen(dRock) && dSrf != null && !st.IsFrozen(dSrf) && dSrf.parent == dRock, M + ": the part on the asteroid is free, the asteroid frozen");
            if (dSrf != null)
            {
                // An editor view where the part on the asteroid is the first thing under the cursor (the rock can hide it).
                yield return FocusKsp();
                var cam = el.editorCamera;
                var vab = EditorCamera.Instance != null ? EditorCamera.Instance.GetComponent<VABCamera>() : null;
                bool seen = false;
                for (int i = 0; i < 32 && vab != null && !seen; i++)
                {
                    // Editor space (the VAB camera orbits the frame's vertical axis): look at the part from its own side of the rock.
                    var pe = EditorHost.Frame.InverseTransformPoint(dSrf.transform.position);
                    float baseHdg = Mathf.Atan2(-pe.x, -pe.z);
                    vab.camPitch = (i / 8) % 2 == 0 ? 0.1f : -0.3f; vab.camHdg = baseHdg + ((i % 8) - 3.5f) * 0.15f; vab.scrollHeight = pe.y;
                    AccessTools.Field(typeof(VABCamera), "distance").SetValue(vab, Mathf.Clamp(i < 16 ? 55f : 90f, vab.minDistance, vab.maxDistance));
                    yield return Wait(1, "editor camera");
                    var ray = cam.ScreenPointToRay(cam.WorldToScreenPoint(dSrf.transform.position));
                    seen = Physics.Raycast(ray, out var hit, 500f, ~0, QueryTriggerInteraction.Ignore) && hit.collider.GetComponentInParent<Part>() == dSrf;
                }
                L(M + ": editor view on the part on the asteroid " + (seen ? "found" : "not found") + " (part at " + dSrf.transform.position + ", camera at " + cam.transform.position + ", max distance " + (vab != null ? vab.maxDistance : 0) + ")");
                var at = cam.WorldToScreenPoint(dSrf.transform.position);
                yield return OsClick(at, false);
                yield return Wait(1, "pick");
                Check(EditorLogic.SelectedPart == dSrf, M + ": a real click on the part on the asteroid picks it up (" + (EditorLogic.SelectedPart != null ? EditorLogic.SelectedPart.partInfo.name : "nothing") + ")");
                Shot("bf31-picked");
                yield return Wait(0.5f, "shot");
                if (EditorLogic.SelectedPart == dSrf)
                    typeof(EditorLogic).GetMethod("deletePart", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public).Invoke(el, new object[] { dSrf, false, true });
                yield return Wait(1, "delete");
            }
            ds.Check();
            yield return Wait(1, "checked");
            L(M + " 2: cost removed " + ds.Cost.Removed + ", refund [" + Fmt(ds.Cost.Refund) + "], parts " + el.ship.parts.Count);
            var yardRes1 = VesselResources(yard);
            yield return FocusKsp();
            yield return OsClick(ScreenCenter(el.launchBtn.gameObject), false);
            yield return WaitClosed(M + " begin 2");
            yield return Wait(3, "begun");
            job = DesignSession.LastBegun;
            Check(job != null && job.Refit && job.State == JobState.Running, M + ": the second refit begins (" + job?.Describe() + ")");
            if (job == null || !job.Refit) yield break;
            port.CancelConstruction();
            yield return Wait(2, "cancel");
            t0 = Time.realtimeSinceStartup;
            while ((ShipyardSpawner.Busy || ShipyardScenario.Instance.Jobs.Contains(job)) && Time.realtimeSinceStartup - t0 < 60) yield return null;
            yield return Wait(5, "restored");
            res = ShipyardSpawner.Last.Parts.Where(p => p != null).ToList();
            nRock = res.FirstOrDefault(p => p.partInfo.name == "PotatoRoid");
            nSrf = res.FirstOrDefault(p => p.partInfo.name == Bf31Srf);
            L(M + " cancel: " + (ShipyardSpawner.Last.Ok ? "ok" : "FAILED " + ShipyardSpawner.Last.Message) + ": " + string.Join(", ", res.Select(p => p.partInfo.name).ToArray()) + "; yard " + Fmt(yardRes1) + " -> " + Fmt(VesselResources(port.vessel)));
            Check(!ShipyardScenario.Instance.Jobs.Contains(job) && nRock != null && nSrf != null && nSrf.parent == nRock, M + ": Cancel brings the ship back whole, the part on the asteroid included");
            if (nRock != null)
            {
                var rock2 = Rock(nRock);
                Check(SameRock(rock0, rock2), M + ": after Cancel the asteroid is unchanged (" + Desc(rock2) + ")");
            }
            var yr = VesselResources(port.vessel);
            Check(yr.TryGetValue("Ore", out double ore1) && yardRes1.TryGetValue("Ore", out double ore0) && Math.Abs(ore1 - ore0) < 1e-3, M + ": Cancel leaves the yard's Ore (the material) as before the second refit (crew life support uses the rest meanwhile)");
            Cam(40, 0.3f, 2.2f);
            yield return Wait(1, "cam");
            Shot("bf31-cancelled");
            yield return Wait(0.5f, "shot");
        }
    }
}
