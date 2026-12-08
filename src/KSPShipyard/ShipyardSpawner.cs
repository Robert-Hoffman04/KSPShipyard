using KSPShipyard.Geometry;
using HarmonyLib;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>
    /// PLAN §10: the finished craft becomes part of the construction vessel, attached to the build port in the stock
    /// PreAttached state, released with the port's stock decouple. The design's proxy root (the copy of the port) is dropped,
    /// the rest is loaded as a ShipConstruct, posed through the real port's transform, made a vessel by
    /// ShipConstruction.AssembleForLaunch (internal overload, the construction vessel's orbit or landed state) and coupled to
    /// the port node to node, all while the construction vessel is on rails; then it unpacks.
    /// </summary>
    public static class ShipyardSpawner
    {
        public sealed class Result
        {
            public bool Ok;
            public string Message = "";
            public Vessel Vessel;
            public Part Root;
            public List<Part> Parts = new List<Part>();
            public int CrewMoved;
            public uint VesselPersistentIdBefore;
            /// <summary>Largest speed change of the construction vessel, m/s, over the watch after unpacking.</summary>
            public float MaxSpeedChange;
            /// <summary>Largest movement (m) of a new part relative to the build port over the watch.</summary>
            public float MaxPartDrift;
            public int PartsLost;
            /// <summary>Largest movement (m) of the construction vessel's root part from where it was before the spawn (landed).</summary>
            public float MaxRootMove;
            /// <summary>Largest turn (degrees) of the construction vessel's root part from its pose before the spawn (landed).</summary>
            public float MaxRootTurn;
            /// <summary>Overlapping same-vessel collider pairs (new part against the vessel) that were not ignored and now are.</summary>
            public int UnignoredPairs;
            public float WatchSeconds;
            /// <summary>The ground check found a part below the terrain (PLAN §10 step 8).</summary>
            public bool HeldByTerrain;
        }

        /// <summary>
        /// PLAN §10 step 8: a downward raycast onto the terrain (local scenery) from above every part. A hit means the surface is
        /// above the part's centre: more than the ground tolerance below it, the part is below the terrain.
        /// </summary>
        public static bool BelowTerrain(IEnumerable<Part> parts, CelestialBody body, out Part worst, out double depth)
        {
            worst = null; depth = 0;
            const float above = 500f;
            int mask = 1 << 15;
            double tol = ShipyardConfig.Settings.GroundTolerance;
            foreach (var p in parts)
            {
                if (p == null) continue;
                var c = p.transform.position;
                var up = (c - (Vector3)body.position).normalized;
                // Only the terrain counts: buildings, launch pads and overhangs share layer 15, so the nearest hit on a
                // terrain quad (PQ) is used and anything above it is ignored.
                float best = float.MaxValue;
                foreach (var h in Physics.RaycastAll(c + up * above, -up, above, mask, QueryTriggerInteraction.Ignore))
                    if (h.distance < best && IsTerrain(h.collider)) best = h.distance;
                if (best == float.MaxValue) continue;
                double d = above - best;
                if (d > tol && d > depth) { depth = d; worst = p; }
            }
            if (worst != null) Log(string.Format(CultureInfo.InvariantCulture, "ground check: {0} is {1:F2} m below the terrain", worst.partInfo.name, depth));
            else Log("ground check: every part is above the terrain");
            return worst != null;
        }

        /// <summary>A collider of the planet's terrain (a PQS quad), not a building or other scenery object on layer 15.</summary>
        public static bool IsTerrain(Collider c) => c != null && c.GetComponent<PQ>() != null;

        public static bool Busy { get; private set; }
        public static Result Last { get; private set; }
        /// <summary>Seconds the speed and part drift are watched after unpacking (PLAN §10 step 9).</summary>
        public const float WatchSeconds = 6f;

        private static readonly MethodInfo assemble = AccessTools.GetDeclaredMethods(typeof(ShipConstruction))
            .FirstOrDefault(m => m.Name == "AssembleForLaunch" && m.GetParameters().Length == 13);

        private static void Log(string s) => Debug.Log($"[{ShipyardVersion.Name}] spawn: {s}");

        /// <summary>Can this Ready job spawn now (flight, loaded, port free, not in the design view)?</summary>
        public static bool CanSpawn(ShipyardJob job, out Part portPart, out string why)
        {
            portPart = null; why = null;
            if (Busy) { why = Loc.T("#KSPShipyard_WhyBusy"); return false; }
            if (job == null || job.State != JobState.Ready) { why = Loc.T("#KSPShipyard_WhyNotComplete"); return false; }
            if (job.Design == null || job.Design.GetNodes("PART").Length < 2) { why = Loc.T("#KSPShipyard_WhyNoDesign"); return false; }
            if (!HighLogic.LoadedSceneIsFlight || EditorHost.Hosting) { why = Loc.T("#KSPShipyard_WhyNotFlight"); return false; }
            if (!ShipyardScenario.Locate(job, out var v, out portPart, out _) || portPart == null || v == null || !v.loaded) { why = Loc.T("#KSPShipyard_WhyNotLoaded"); return false; }
            // Only from a settled flight state: never in time warp nor while the craft is still packed (on rails) from it. A
            // landed craft unpacked straight after on-rails warp gets the stale frame velocity of its warp-time orbit (a kick of
            // up to twice the surface rotation speed, ~14 m/s on Minimus) and slams into the ground; the scenario waits until
            // the craft has been off rails for a while (ShipyardScenario.ReadyStep).
            if (v.packed || TimeWarp.CurrentRate > 1.01f || TimeWarp.CurrentRateIndex > 0) { why = Loc.T("#KSPShipyard_WhySettling"); return false; }
            var port = portPart.FindModuleImplementing<ModuleShipyardPort>();
            var dn = port?.DockingNode;
            if (dn == null || dn.referenceNode == null) { why = Loc.T("#KSPShipyard_WhyPortNoNode"); return false; }
            if (dn.referenceNode.attachedPart != null || dn.otherNode != null) { why = Loc.T("#KSPShipyard_WhySomethingAttached"); return false; }
            if (assemble == null) { why = "ShipConstruction.AssembleForLaunch (internal overload) not found"; return false; }
            return true;
        }

        /// <summary>The design node without its proxy root: the part on the port's node becomes the root (PLAN §10 steps 2-3).</summary>
        internal static ConfigNode StripProxy(ShipyardJob job, out string rootId, out string rootNodeId, out string why)
        {
            rootId = null; rootNodeId = null; why = null;
            var parts = job.Design.GetNodes("PART");
            var proxy = parts[0];
            string proxyId = proxy.GetValue("part");
            // "node, part_id" or the 1.12 form "node, part_id_x|y|z_dx|dy|dz_..." (the node's position and direction follow the id).
            string RefId(string v)
            {
                int c = v.IndexOf(',');
                var r = (c < 0 ? v : v.Substring(c + 1)).Trim();
                int bar = r.IndexOf('|');
                if (bar >= 0) { r = r.Substring(0, bar); int u = r.LastIndexOf('_'); if (u > 0) r = r.Substring(0, u); }
                return r;
            }
            string NodeOf(string v) { int c = v.IndexOf(','); return c < 0 ? "" : v.Substring(0, c).Trim(); }
            foreach (var a in proxy.GetValues("attN"))
                if (NodeOf(a) == job.PortNodeId && RefId(a) != "Null" && RefId(a) != "") { rootId = RefId(a); break; }
            var children = proxy.GetValues("link").ToList();
            string rid = rootId;
            if (rootId == null) { why = Loc.T("#KSPShipyard_WhyNoPartOnNode", job.PortNodeId); return null; }
            var outNode = new ConfigNode();
            foreach (ConfigNode.Value v in job.Design.values) outNode.AddValue(v.name, v.value);
            ConfigNode rootPart = null;
            var rest = new List<ConfigNode>();
            foreach (var pn in parts.Skip(1))
            {
                var c = pn.CreateCopy();
                string id = c.GetValue("part");
                var attN = c.GetValues("attN");
                c.RemoveValues("attN");
                foreach (var a in attN)
                {
                    if (RefId(a) != proxyId) { c.AddValue("attN", a); continue; }
                    if (id == rootId) rootNodeId = NodeOf(a);   // the port side: no entry (the node is joined to the real port after Couple)
                    else if (children.Contains(id)) c.AddValue("attN", NodeOf(a) + ", " + rootId);
                }
                string srf = c.GetValue("srfN");
                if (srf != null && RefId(srf) == proxyId) { if (id == rootId) c.RemoveValue("srfN"); else c.SetValue("srfN", NodeOf(srf) + ", " + rootId); }
                if (id == rootId) rootPart = c; else rest.Add(c);
            }
            if (rootPart == null) { why = Loc.T("#KSPShipyard_WhyRootMissing", rootId); return null; }
            // Other parts on the proxy (rare: e.g. surface-attached to the port) hang off the new root instead.
            foreach (var extra in children.Where(x => x != rid)) { rootPart.AddValue("link", extra); Log("part " + extra + " was on the port itself; reattached to " + rootId); }
            outNode.AddNode(rootPart);
            foreach (var c in rest) outNode.AddNode(c);
            foreach (var n in job.Design.nodes.Cast<ConfigNode>().Where(n => n.name != "PART" && n.name != DesignCrew.NodeName)) outNode.AddNode(n.CreateCopy());
            if (rootNodeId == null) rootNodeId = "bottom";
            return outNode;
        }

        /// <summary>Spawns a Ready job's craft on its port (a coroutine on the scenario). The job is removed when it worked.</summary>
        public static IEnumerator Spawn(ShipyardJob job)
        {
            var res = new Result();
            Last = res;
            if (!CanSpawn(job, out var portPart, out string why)) { res.Message = why; Log("not spawned: " + why); yield break; }
            Busy = true;
            cloneJointsStripped = 0;
            TimingManager.FixedUpdateAdd(TimingManager.TimingStage.BetterLateThanNever, StripDragClones);
            var e = SpawnInner(job, portPart, res);
            while (true)
            {
                bool more;
                try { more = e.MoveNext(); }
                catch (System.Exception ex) { Debug.LogError($"[{ShipyardVersion.Name}] spawn failed: {ex}"); res.Message = "error: " + ex.Message; more = false; }
                if (!more) break;
                yield return e.Current;
            }
            TimingManager.FixedUpdateRemove(TimingManager.TimingStage.BetterLateThanNever, StripDragClones);
            if (cloneJointsStripped > 0) Log("drag rendering clones: " + cloneJointsStripped + " joint(s) removed during the spawn");
            Busy = false;
            if (!res.Ok && string.IsNullOrEmpty(res.Message)) res.Message = "failed";
            // Not placed (terrain hold or an error): the job stays Ready and is tried again the next time the craft loads.
            if (res.Vessel == null && ShipyardScenario.Instance != null && ShipyardScenario.Instance.Jobs.Contains(job)) job.Held = true;
            Log((res.Ok ? "done: " : "FAILED: ") + res.Message);
        }

        private static IEnumerator SpawnInner(ShipyardJob job, Part portPart, Result res)
        {
            var vessel = portPart.vessel;
            res.VesselPersistentIdBefore = vessel.persistentId;
            var port = portPart.FindModuleImplementing<ModuleShipyardPort>();
            var dn = port.DockingNode;
            var refNode = dn.referenceNode;
            if (TimeWarp.CurrentRateIndex > 0) TimeWarp.SetRate(0, true);
            while (TimeWarp.CurrentRate > 1.01f) yield return null;
            var body = vessel.mainBody;
            // Where the construction vessel's root is before anything happens, in the body's frame (landed: it must not move).
            Vector3 rootPos0 = body.bodyTransform.InverseTransformPoint(vessel.rootPart.transform.position);
            Quaternion rootRot0 = Quaternion.Inverse(body.bodyTransform.rotation) * vessel.rootPart.transform.rotation;
            float RootMove() => (body.bodyTransform.InverseTransformPoint(vessel.rootPart.transform.position) - rootPos0).magnitude;
            float RootTurn() => Quaternion.Angle(rootRot0, Quaternion.Inverse(body.bodyTransform.rotation) * vessel.rootPart.transform.rotation);

            var node = StripProxy(job, out string rootId, out string rootNodeId, out string why);
            if (node == null) { res.Message = why; ShipyardScenario.Notify("<color=orange>" + Loc.T("#KSPShipyard_CantPlace", job.ShipName, why) + ".</color>"); yield break; }
            Log($"'{job.ShipName}': {node.GetNodes("PART").Length} part(s), root {rootId} on its '{rootNodeId}' node to port node '{refNode.id}'; construction vessel '{vessel.vesselName}' {vessel.situation}");

            // 1. On rails, held there until the craft is coupled.
            bool holding = true;
            IEnumerator Hold() { while (holding) { OrbitPhysicsManager.HoldVesselUnpack(2); yield return null; } }
            ShipyardScenario.Instance.StartCoroutine(Hold());
            try
            {
                vessel.GoOnRails();
                yield return null;
                yield return new WaitForFixedUpdate();
                bool wasLanded = vessel.LandedOrSplashed;

                // 3. Load the design.
                var ship = new ShipConstruct();
                if (!ship.LoadShip(node)) { res.Message = Loc.T("#KSPShipyard_WhyLoadFailed"); ShipyardScenario.Notify("<color=orange>" + Loc.T("#KSPShipyard_CantPlace", job.ShipName, res.Message) + "</color>"); yield break; }
                ship.shipName = job.ShipName;
                var root = ship.parts.FirstOrDefault(p => p.craftID.ToString() == rootId.Substring(rootId.LastIndexOf('_') + 1)) ?? ship.parts[0];
                // Poses relative to the port (the proxy sat exactly on the port with an identity pose).
                var local = ship.parts.Select(p => new KeyValuePair<Part, Pose>(p, new Pose(p.transform.position, p.transform.rotation)))
                    .OrderBy(kv => Depth(kv.Key)).ToList();
                void Place()
                {
                    var t = portPart.transform;
                    foreach (var kv in local) kv.Key.transform.SetPositionAndRotation(t.TransformPoint(kv.Value.position), t.rotation * kv.Value.rotation);
                }
                Place();

                // 8. Ground mode: no part may start below the terrain (checked before anything joins the construction vessel).
                if (wasLanded && BelowTerrain(ship.parts, vessel.mainBody, out var deep, out double depth))
                {
                    res.Message = string.Format(CultureInfo.InvariantCulture, "held: {0} would be {1:F1} m below the terrain", deep.partInfo.title, depth);
                    res.HeldByTerrain = true;
                    foreach (var p in ship.parts) if (p != null) UnityEngine.Object.Destroy(p.gameObject);
                    ShipyardScenario.Notify("<color=orange>" + Loc.T("#KSPShipyard_HeldBelowGround", job.ShipName) + "</color>");
                    yield break;
                }

                // 5. A vessel, with the construction vessel's orbit or landed state.
                var orbit = new Orbit(vessel.orbit);
                var crew = VesselCrewManifest.FromConfigNode(node);
                var nv = (Vessel)assemble.Invoke(null, new object[] { ship, "", "", portPart.flagURL ?? HighLogic.CurrentGame.flagURL, HighLogic.CurrentGame, crew,
                    true, false, wasLanded, false, orbit, !wasLanded, vessel.Splashed });
                res.Parts.AddRange(ship.parts);
                Log($"assembled '{nv.vesselName}' ({nv.parts.Count} parts, packed {nv.packed}); waiting for the parts to start");
                float t0 = Time.realtimeSinceStartup;
                while (ship.parts.Any(p => p != null && !p.started) && Time.realtimeSinceStartup - t0 < 20) { Place(); yield return null; }
                if (ship.parts.Any(p => p == null || !p.started)) { res.Message = "the new parts did not start"; yield break; }
                // Drag cubes the new parts render as they start (B9PartSwitch's refresh, KSPCF DragCubeGeneration) are done on
                // temporary copies of the live parts: let them finish (and go) before the craft joins the vessel and unpacks.
                float t2 = Time.realtimeSinceStartup;
                int clones = DragClones();
                if (clones > 0) Log(clones + " drag rendering clone(s) present; waiting for the drag cubes");
                while (DragClones() > 0 && Time.realtimeSinceStartup - t2 < 5) { Place(); yield return null; }
                if (clones > 0) Log(string.Format(CultureInfo.InvariantCulture, "drag cubes done after {0:F2} s; clones left {1}", Time.realtimeSinceStartup - t2, DragClones()));
                Place();

                // 6. Node to node: the root's node and the port's node point at each other, then Couple.
                root.attachMode = AttachModes.STACK;
                var childNode = root.FindAttachNode(rootNodeId);
                if (childNode != null) childNode.attachedPart = portPart;
                // The module's referenceNode can be a different AttachNode object from the part's own node of that id
                // (the part's node list gets rebuilt after the module cached it); the save writes the part's list, so
                // link the part's node and point the module back at it, as stock's OnLoad does on the next load.
                var partNode = portPart.FindAttachNode(refNode.id);
                if (partNode != null && partNode != refNode) { Log("port's referenceNode was a stale copy of '" + refNode.id + "'; relinking"); dn.referenceNode = partNode; refNode = partNode; }
                refNode.attachedPart = root;
                foreach (var p in ship.parts) if (!p.packed) p.Pack();
                root.Couple(portPart);
                Log($"coupled to '{vessel.vesselName}': now {vessel.parts.Count} parts, root {vessel.rootPart.partInfo.name}");

                // 7. The stock PreAttached state, on the port and (if the root is a docking port too) on the other side.
                var otherDn = root.FindModulesImplementing<ModuleDockingNode>().FirstOrDefault(m => m.referenceNode == childNode && childNode != null);
                if (otherDn != null) { otherDn.otherNode = dn; dn.otherNode = otherDn; if (otherDn.fsm != null && otherDn.st_preattached != null) { otherDn.fsm.StartFSM(otherDn.st_preattached); otherDn.state = otherDn.st_preattached.name; } }
                dn.fsm.StartFSM(dn.st_preattached);
                dn.state = dn.st_preattached.name;   // the persisted state, so a save keeps it PreAttached
                Log($"port state {dn.state} / fsm {dn.fsm.currentStateName}" + (otherDn != null ? $"; the craft's port {otherDn.fsm.currentStateName}" : ""));

                // The craft's colliders may sit inside the construction vessel's own parts (clipped in the design view, as in the
                // VAB). Parts of one vessel don't collide (stock CollisionManager), but only for the colliders active when its
                // pass ran: make sure every overlapping pair between a new part and the vessel is ignored before physics starts.
                res.UnignoredPairs += IgnoreOverlaps(vessel, res.Parts, "after coupling");
                ShipyardScenario.Instance.Jobs.Remove(job);
                Scaffolding.OnSpawned(job);
                ShipyardScenario.Instance.Attached[root.persistentId] = new KeyValuePair<string, uint>(job.ShipName, portPart.persistentId);
                res.Vessel = vessel;
                res.Root = root;
            }
            finally { holding = false; }

            // 9. Unpack and watch.
            yield return null;
            if (wasLandedForWatch(vessel))
            {
                float mv = RootMove(), tr = RootTurn();
                Log(string.Format(CultureInfo.InvariantCulture, "before unpacking: root moved {0:F3} m, turned {1:F2} deg while on rails; centre of mass {2}", mv, tr, vessel.localCoM));
                if (mv > 0.005f || tr > 0.05f)
                {
                    // Landed, the construction vessel must unpack exactly where it stood: put it back (pristine part positions).
                    vessel.SetRotation(body.bodyTransform.rotation * rootRot0, true);
                    vessel.SetPosition(body.bodyTransform.TransformPoint(rootPos0), true);
                    body.GetLatLonAlt(vessel.vesselTransform.position, out vessel.latitude, out vessel.longitude, out vessel.altitude);
                    vessel.srfRelRotation = Quaternion.Inverse(body.bodyTransform.rotation) * vessel.vesselTransform.rotation;
                    Log(string.Format(CultureInfo.InvariantCulture, "root put back: now {0:F3} m, {1:F2} deg from where it stood", RootMove(), RootTurn()));
                }
            }
            res.UnignoredPairs += IgnoreOverlaps(vessel, res.Parts, "before unpacking");
            // What stock's GoOffRails hands Krakensbane for the active vessel: the orbit's velocity minus the rotating frame's.
            Vector3d frameVel = vessel.orbit.GetVel() - (vessel.orbit.referenceBody.inverseRotation ? vessel.orbit.referenceBody.getRFrmVel(vessel.vesselTransform.position) : Vector3d.zero);
            Log(string.Format(CultureInfo.InvariantCulture, "unpacking: packed {0}, warp {1}x, rotating frame {2}, orbit velocity in the frame {3:F3} m/s, surface speed {4:F3} m/s",
                vessel.packed, TimeWarp.CurrentRate, FlightGlobals.RefFrameIsRotating, frameVel.magnitude, vessel.srfSpeed));
            if (vessel.packed) vessel.GoOffRails();
            float w0 = Time.realtimeSinceStartup;
            while (vessel.packed && Time.realtimeSinceStartup - w0 < 10) yield return null;
            yield return new WaitForFixedUpdate();
            // The crew chosen in the design view board now, from the construction vessel (user request 2026-11-28).
            if (vessel != null) res.CrewMoved = DesignCrew.MoveIn(DesignCrew.Read(job.Design), vessel, res.Parts, job.ShipName);
            var rel = res.Parts.Where(p => p != null).ToDictionary(p => p, p => portPart.transform.InverseTransformPoint(p.transform.position));
            Vector3 v0 = (Vector3)vessel.srf_velocity;
            // In orbit the velocity vector turns with gravity; a kick shows as a change of specific orbital energy.
            double Energy() => vessel.obt_velocity.sqrMagnitude / 2 - vessel.mainBody.gravParameter / (vessel.CoMD - vessel.mainBody.position).magnitude;
            double e0 = Energy();
            float t1 = Time.realtimeSinceStartup;
            bool landedWatch = wasLandedForWatch(vessel);
            int steps = 0;
            while (Time.realtimeSinceStartup - t1 < WatchSeconds)
            {
                yield return new WaitForFixedUpdate();
                if (vessel == null || portPart == null) break;
                float el = Time.realtimeSinceStartup - t1;
                // Colliders a module switches on after unpacking (a variant, a shroud, a deployable) are new to the stock pass.
                if (el < 3f) res.UnignoredPairs += IgnoreOverlaps(vessel, res.Parts, null);
                if (landedWatch) { res.MaxRootMove = Mathf.Max(res.MaxRootMove, RootMove()); res.MaxRootTurn = Mathf.Max(res.MaxRootTurn, RootTurn()); }
                var dv = vessel.LandedOrSplashed ? ((Vector3)vessel.srf_velocity - v0).magnitude : (float)(System.Math.Abs(Energy() - e0) / System.Math.Max(1, vessel.obt_speed));
                if (++steps <= 10)
                {
                    Part fast = null; float fv = 0;
                    foreach (var p in vessel.parts) if (p != null && p.rb != null) { float m = (p.rb.velocity - (Vector3)vessel.rootPart.rb.velocity).magnitude; if (m > fv) { fv = m; fast = p; } }
                    Log(string.Format(CultureInfo.InvariantCulture, "watch step {0}: speed change {1:F3} m/s, root moved {2:F4} m; fastest part relative to the root: {3} {4:F3} m/s{5}",
                        steps, dv, RootMove(), fast != null ? fast.partInfo.name : "-", fv, fast != null && res.Parts.Contains(fast) ? " (new)" : ""));
                }
                if (dv > res.MaxSpeedChange + 0.05f) Log(string.Format(CultureInfo.InvariantCulture, "watch +{0:F2} s: speed change {1:F3} m/s (surface speed {2:F3}, {3})", Time.realtimeSinceStartup - t1, dv, vessel.srfSpeed, vessel.situation));
                res.MaxSpeedChange = Mathf.Max(res.MaxSpeedChange, dv);
                foreach (var kv in rel)
                {
                    if (kv.Key == null) continue;
                    res.MaxPartDrift = Mathf.Max(res.MaxPartDrift, (portPart.transform.InverseTransformPoint(kv.Key.transform.position) - kv.Value).magnitude);
                }
            }
            res.WatchSeconds = Time.realtimeSinceStartup - t1;
            res.PartsLost = res.Parts.Count(p => p == null || p.vessel != vessel);
            res.Ok = res.PartsLost == 0;
            res.Message = string.Format(CultureInfo.InvariantCulture, "{0} part(s) on '{1}' ({2}); over {3:F1} s: speed change {4:F4} m/s, part drift {5:F4} m, parts lost {6}, root moved {7:F3} m turned {8:F2} deg, overlapping pairs not ignored {9}",
                res.Parts.Count, vessel.vesselName, vessel.situation, res.WatchSeconds, res.MaxSpeedChange, res.MaxPartDrift, res.PartsLost, res.MaxRootMove, res.MaxRootTurn, res.UnignoredPairs);
            ShipyardScenario.Notify(Loc.T("#KSPShipyard_ReadyOnPort", job.ShipName));
        }

        private const string DragCloneSuffix = " Drag Rendering Clone";
        private static int cloneJointsStripped;

        /// <summary>Drag rendering clones (temporary part copies of the drag cube renderer) that still exist.</summary>
        private static int DragClones()
        {
            int n = 0;
            foreach (var rb in Object.FindObjectsOfType<Rigidbody>()) if (rb != null && rb.name.EndsWith(DragCloneSuffix)) n++;
            return n;
        }

        /// <summary>
        /// KSPCF's DragCubeGeneration (which B9PartSwitch's in-flight drag cube refresh goes through) renders a part's drag cubes
        /// on an <c>Instantiate</c> copy of the live part at the world origin and keeps it for a frame per cube. The copy keeps
        /// the part's rigidbody and its attach joint, locked and connected to the real parent's rigidbody, so while it exists
        /// physics pulls the real parent to the world origin (the spawn jerk). Run just before each physics step while a craft
        /// is placed: the clones lose their joints and their rigidbodies stop taking part.
        /// </summary>
        private static void StripDragClones()
        {
            foreach (var rb in Object.FindObjectsOfType<Rigidbody>())
            {
                if (rb == null || !rb.name.EndsWith(DragCloneSuffix)) continue;
                foreach (var j in rb.GetComponents<Joint>())
                {
                    if (cloneJointsStripped < 12) Log(string.Format(CultureInfo.InvariantCulture, "drag rendering clone '{0}' at {1}: removing its {2} to '{3}'",
                        rb.name, rb.position, j.GetType().Name, j.connectedBody != null ? j.connectedBody.name : "nothing"));
                    Object.DestroyImmediate(j); cloneJointsStripped++;
                }
                rb.isKinematic = true;
                rb.detectCollisions = false;
            }
        }

        private static bool wasLandedForWatch(Vessel v) => v != null && v.LandedOrSplashed;

        private static readonly Collider[] hits = new Collider[512];

        /// <summary>
        /// Every collider of a new part that overlaps (or touches) a collider of another part of the same vessel ignores it, as
        /// the stock CollisionManager does for parts of one vessel (unless both parts opt in to same-vessel collisions). Returns
        /// how many such pairs were not ignored yet. Logs when <paramref name="when"/> is given or when it fixed any.
        /// </summary>
        internal static int IgnoreOverlaps(Vessel v, List<Part> newParts, string when)
        {
            if (v == null) return 0;
            Physics.SyncTransforms();
            int overlapping = 0, fixedPairs = 0;
            var names = new HashSet<string>();
            foreach (var p in newParts)
            {
                if (p == null) continue;
                foreach (var c in p.GetComponentsInChildren<Collider>(false))
                {
                    if (c == null || !c.enabled || c.isTrigger || FlightGlobals.GetPartUpwardsCached(c.gameObject) != p) continue;
                    var b = c.bounds;
                    int n = Physics.OverlapBoxNonAlloc(b.center, b.extents + Vector3.one * 0.05f, hits, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore);
                    for (int i = 0; i < n; i++)
                    {
                        var o = hits[i];
                        if (o == null || o == c || o.attachedRigidbody == c.attachedRigidbody) continue;
                        var op = FlightGlobals.GetPartUpwardsCached(o.gameObject);
                        if (op == null || op == p || op.vessel != v || (p.sameVesselCollision && op.sameVesselCollision)) continue;
                        overlapping++;
                        if (Physics.GetIgnoreCollision(c, o)) continue;
                        Physics.IgnoreCollision(c, o, true);
                        fixedPairs++;
                        if (names.Count < 12) names.Add(p.partInfo.name + "/" + c.name + " x " + op.partInfo.name + "/" + o.name);
                    }
                }
            }
            if (when != null || fixedPairs > 0)
                Log($"collision ignores{(when != null ? " " + when : "")}: {overlapping} overlapping same-vessel collider pair(s) with the new parts, {fixedPairs} not ignored (now ignored)"
                    + (names.Count > 0 ? ": " + string.Join("; ", names.ToArray()) : ""));
            return fixedPairs;
        }

        private static int Depth(Part p) { int d = 0; while (p.parent != null) { p = p.parent; d++; } return d; }
    }
}
