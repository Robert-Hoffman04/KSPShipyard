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
            /// <summary>Physics contacts of the new parts or the parts around the port during the watch.</summary>
            public int Contacts;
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
            foreach (var n in job.Design.nodes.Cast<ConfigNode>().Where(n => n.name != "PART")) outNode.AddNode(n.CreateCopy());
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
            var e = SpawnInner(job, portPart, res);
            while (true)
            {
                bool more;
                try { more = e.MoveNext(); }
                catch (System.Exception ex) { Debug.LogError($"[{ShipyardVersion.Name}] spawn failed: {ex}"); res.Message = "error: " + ex.Message; more = false; }
                if (!more) break;
                yield return e.Current;
            }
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

            LogPristine(vessel, portPart, null, "before the spawn");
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
                LogPristine(vessel, portPart, root, "after coupling");
                ShipyardScenario.Instance.Jobs.Remove(job);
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
            LogPristine(vessel, portPart, res.Root, "before unpacking");
            res.UnignoredPairs += IgnoreOverlaps(vessel, res.Parts, "before unpacking");
            // What stock's GoOffRails hands Krakensbane for the active vessel: the orbit's velocity minus the rotating frame's.
            Vector3d frameVel = vessel.orbit.GetVel() - (vessel.orbit.referenceBody.inverseRotation ? vessel.orbit.referenceBody.getRFrmVel(vessel.vesselTransform.position) : Vector3d.zero);
            Log(string.Format(CultureInfo.InvariantCulture, "unpacking: packed {0}, warp {1}x, rotating frame {2}, orbit velocity in the frame {3:F3} m/s, surface speed {4:F3} m/s",
                vessel.packed, TimeWarp.CurrentRate, FlightGlobals.RefFrameIsRotating, frameVel.magnitude, vessel.srfSpeed));
            var probes = AddProbes(vessel, res.Parts, portPart);
            LogPoses(vessel, portPart, res.Parts, "before GoOffRails");
            if (vessel.packed) vessel.GoOffRails();
            LogPoses(vessel, portPart, res.Parts, "after GoOffRails");
            float w0 = Time.realtimeSinceStartup;
            while (vessel.packed && Time.realtimeSinceStartup - w0 < 10) { yield return null; LogPoses(vessel, portPart, res.Parts, "frame while packed"); }
            LogPoses(vessel, portPart, res.Parts, "unpacked");
            yield return new WaitForFixedUpdate();
            LogPoses(vessel, portPart, res.Parts, "physics step 1");
            var rel = res.Parts.Where(p => p != null).ToDictionary(p => p, p => portPart.transform.InverseTransformPoint(p.transform.position));
            Vector3 v0 = (Vector3)vessel.srf_velocity;
            // In orbit the velocity vector turns with gravity; a kick shows as a change of specific orbital energy.
            double Energy() => vessel.obt_velocity.sqrMagnitude / 2 - vessel.mainBody.gravParameter / (vessel.CoMD - vessel.mainBody.position).magnitude;
            double e0 = Energy();
            float t1 = Time.realtimeSinceStartup;
            bool landedWatch = wasLandedForWatch(vessel);
            float nextSample = 0;
            while (Time.realtimeSinceStartup - t1 < WatchSeconds)
            {
                yield return new WaitForFixedUpdate();
                if (vessel == null || portPart == null) break;
                float el = Time.realtimeSinceStartup - t1;
                // Colliders a module switches on after unpacking (a variant, a shroud, a deployable) are new to the stock pass.
                if (el < 3f) res.UnignoredPairs += IgnoreOverlaps(vessel, res.Parts, null);
                if (el < 0.1f) LogPoses(vessel, portPart, res.Parts, "watch +" + el.ToString("F2", CultureInfo.InvariantCulture));
                if (landedWatch) { res.MaxRootMove = Mathf.Max(res.MaxRootMove, RootMove()); res.MaxRootTurn = Mathf.Max(res.MaxRootTurn, RootTurn()); }
                if (el >= nextSample)
                {
                    nextSample = el < 1 ? el + 0.1f : el + 0.5f;
                    var pr = res.Root != null ? res.Root : portPart;
                    Log(string.Format(CultureInfo.InvariantCulture, "watch +{0:F2} s: surface speed {1:F3} m/s, root moved {2:F3} m turned {3:F2} deg, craft root {4} from the port, {5} contact(s)",
                        el, vessel.srfSpeed, landedWatch ? RootMove() : 0, landedWatch ? RootTurn() : 0, portPart.transform.InverseTransformPoint(pr.transform.position), ContactProbe.Count));
                }
                var dv = vessel.LandedOrSplashed ? ((Vector3)vessel.srf_velocity - v0).magnitude : (float)(System.Math.Abs(Energy() - e0) / System.Math.Max(1, vessel.obt_speed));
                if (dv > res.MaxSpeedChange + 0.05f) Log(string.Format(CultureInfo.InvariantCulture, "watch +{0:F2} s: speed change {1:F3} m/s (surface speed {2:F3}, {3})", Time.realtimeSinceStartup - t1, dv, vessel.srfSpeed, vessel.situation));
                res.MaxSpeedChange = Mathf.Max(res.MaxSpeedChange, dv);
                foreach (var kv in rel)
                {
                    if (kv.Key == null) continue;
                    res.MaxPartDrift = Mathf.Max(res.MaxPartDrift, (portPart.transform.InverseTransformPoint(kv.Key.transform.position) - kv.Value).magnitude);
                }
            }
            res.WatchSeconds = Time.realtimeSinceStartup - t1;
            res.Contacts = ContactProbe.Count;
            foreach (var pb in probes) if (pb != null) UnityEngine.Object.Destroy(pb);
            res.PartsLost = res.Parts.Count(p => p == null || p.vessel != vessel);
            res.Ok = res.PartsLost == 0;
            res.Message = string.Format(CultureInfo.InvariantCulture, "{0} part(s) on '{1}' ({2}); over {3:F1} s: speed change {4:F4} m/s, part drift {5:F4} m, parts lost {6}, root moved {7:F3} m turned {8:F2} deg, overlapping pairs not ignored {9}, contacts {10}",
                res.Parts.Count, vessel.vesselName, vessel.situation, res.WatchSeconds, res.MaxSpeedChange, res.MaxPartDrift, res.PartsLost, res.MaxRootMove, res.MaxRootTurn, res.UnignoredPairs, res.Contacts);
            ShipyardScenario.Notify(Loc.T("#KSPShipyard_ReadyOnPort", job.ShipName));
        }

        private static bool wasLandedForWatch(Vessel v) => v != null && v.LandedOrSplashed;

        /// <summary>Where Vessel.SetPosition(usePristineCoords) would put a part (vessel transform + orgPos) against where it is.</summary>
        private static float PristineOffset(Vessel v, Part p) =>
            ((Vector3)(v.vesselTransform.position + v.vesselTransform.rotation * p.orgPos) - p.partTransform.position).magnitude;

        /// <summary>New parts and the port: transform against pristine pose (vessel + orgPos) and against the rigidbody.</summary>
        private static void LogPoses(Vessel v, Part port, List<Part> parts, string when)
        {
            var all = parts.Where(p => p != null).Concat(new[] { port }).ToList();
            string One(Part p)
            {
                var rb = p.rb;
                float rbOff = rb != null ? (rb.position - p.partTransform.position).magnitude : -1;
                var rel = port.partTransform.InverseTransformPoint(p.partTransform.position);
                return string.Format(CultureInfo.InvariantCulture, "{0} pristine {1:F3} rb {2:F3} kin {3} v {4:F2} at {5}", p.partInfo.name, PristineOffset(v, p), rbOff,
                    rb != null && rb.isKinematic, rb != null ? rb.velocity.magnitude : -1, rel.ToString("F2"));
            }
            var worst = all.OrderByDescending(p => Mathf.Max(PristineOffset(v, p), p.rb != null ? (p.rb.position - p.partTransform.position).magnitude : 0)).Take(3);
            Log("poses " + when + " (packed " + v.packed + "): port: " + One(port) + "; worst: " + string.Join(" | ", worst.Select(One).ToArray()));
            // Joint anchor errors: where each joint's anchor is on its body against where its connected anchor is on the other.
            var errs = new List<KeyValuePair<float, string>>();
            foreach (var p in all)
                foreach (var j in p.GetComponents<ConfigurableJoint>())
                {
                    if (j == null || j.connectedBody == null) continue;
                    var a1 = j.transform.TransformPoint(j.anchor);
                    var a2 = j.connectedBody.transform.TransformPoint(j.connectedAnchor);
                    var op = j.connectedBody.GetComponent<Part>();
                    errs.Add(new KeyValuePair<float, string>((a1 - a2).magnitude, string.Format(CultureInfo.InvariantCulture, "{0} -> {1} err {2:F3} anchor {3} connected {4} auto {5} proj {6}",
                        p.partInfo.name, op != null ? op.partInfo.name : j.connectedBody.name, (a1 - a2).magnitude, j.anchor.ToString("F2"), j.connectedAnchor.ToString("F2"), j.autoConfigureConnectedAnchor, j.projectionMode)));
                }
            // orgRot consistency (KSPCF's AutoStrutDrift builds autostrut joints from orgPos/orgRot) and the autostruts themselves.
            var rotWorst = all.Select(p => new KeyValuePair<float, string>(Quaternion.Angle(v.vesselTransform.rotation * p.orgRot, p.partTransform.rotation), p.partInfo.name)).OrderByDescending(kv => kv.Key).Take(3)
                .Select(kv => kv.Value + " " + kv.Key.ToString("F1", CultureInfo.InvariantCulture) + " deg").ToArray();
            var struts = new List<string>();
            foreach (var p in all)
                if (Traverse.Create(p).Field("autoStrutJoints").GetValue() is List<PartJoint> asj)
                    foreach (var sj in asj)
                        if (sj != null && sj.Joint != null && sj.Joint.connectedBody != null)
                        {
                            var j = sj.Joint;
                            var e1 = (j.transform.TransformPoint(j.anchor) - j.connectedBody.transform.TransformPoint(j.connectedAnchor)).magnitude;
                            struts.Add(string.Format(CultureInfo.InvariantCulture, "{0} ({1}) -> {2} err {3:F2}", p.partInfo.name, p.autoStrutMode, sj.Target != null ? sj.Target.partInfo.name : "?", e1));
                        }
            Log("orgRot off " + when + ": [" + string.Join(", ", rotWorst) + "]; autostruts (" + struts.Count + "): [" + string.Join(", ", struts.Take(12).ToArray()) + "]");
            Log("joints " + when + ": " + errs.Count + " joint(s); worst: " + string.Join(" | ", errs.OrderByDescending(e => e.Key).Take(3).Select(e => e.Value).ToArray()));
        }

        private static void LogPristine(Vessel v, Part port, Part craftRoot, string when)
        {
            var worst = v.parts.Where(p => p != null).Select(p => new KeyValuePair<Part, float>(p, PristineOffset(v, p))).OrderByDescending(kv => kv.Value).Take(5).ToList();
            var chain = new List<string>();
            for (var p = port; p != null; p = p.parent)
                foreach (var m in p.Modules) if (m.GetType().Name.Contains("Robotic") || m.GetType().Name.Contains("Servo")) chain.Add(p.partInfo.name + "/" + m.GetType().Name);
            Log(string.Format(CultureInfo.InvariantCulture, "pristine poses {0}: port {1:F3} m off, craft root {2:F3} m off; worst [{3}]; servos above the port [{4}]",
                when, PristineOffset(v, port), craftRoot != null ? PristineOffset(v, craftRoot) : -1, string.Join(", ", worst.Select(kv => kv.Key.partInfo.name + " " + kv.Value.ToString("F3", CultureInfo.InvariantCulture)).ToArray()),
                string.Join(", ", chain.ToArray())));
        }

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

        /// <summary>Logs the first physics contacts of the new parts and the parts near them (what pushes, if anything does).</summary>
        private sealed class ContactProbe : MonoBehaviour
        {
            public static int Count;
            public Part part;
            public bool isNew;
            private void OnCollisionEnter(Collision c) => Note(c, "enter");
            private void OnCollisionStay(Collision c) { if (Count < 3) Note(c, "stay"); }
            private void Note(Collision c, string what)
            {
                Count++;
                if (Count > 40) return;
                var op = c.collider != null ? FlightGlobals.GetPartUpwardsCached(c.collider.gameObject) : null;
                string other = op != null ? op.partInfo.name + (op.vessel == part.vessel ? " (same vessel)" : " (vessel " + op.vessel?.vesselName + ")")
                    : c.collider != null ? c.collider.name + " layer " + c.collider.gameObject.layer + (ShipyardSpawner.IsTerrain(c.collider) ? " (terrain)" : "") : "?";
                Log(string.Format(CultureInfo.InvariantCulture, "contact {0}: {1}{2} with {3}, impulse {4:F2}, relative speed {5:F3} m/s",
                    what, part.partInfo.name, isNew ? " (new)" : "", other, c.impulse.magnitude, c.relativeVelocity.magnitude));
            }
        }

        private static List<ContactProbe> AddProbes(Vessel v, List<Part> newParts, Part port)
        {
            ContactProbe.Count = 0;
            var list = new List<ContactProbe>();
            var set = new HashSet<Part>(newParts.Where(p => p != null));
            // The vessel's parts within reach of the craft too (the port's neighbourhood): a push shows on either side.
            var b = new Bounds(port.transform.position, Vector3.zero);
            foreach (var p in set) foreach (var r in p.GetComponentsInChildren<Collider>(false)) b.Encapsulate(r.bounds);
            b.Expand(2f);
            foreach (var p in v.parts)
                if (p != null && p.rb != null && (set.Contains(p) || b.Contains(p.transform.position)))
                {
                    var pr = p.gameObject.AddComponent<ContactProbe>();
                    pr.part = p; pr.isNew = set.Contains(p);
                    list.Add(pr);
                }
            return list;
        }

        /// <summary>Diagnostics: a variant moving a part on one of its nodes while a craft is being placed.</summary>
        [HarmonyPatch(typeof(ModulePartVariants), nameof(ModulePartVariants.UpdatePartPosition))]
        private static class VariantMoveProbe
        {
            private static void Prefix(AttachNode currentNode, AttachNode newNode)
            {
                if (!Busy || !HighLogic.LoadedSceneIsFlight || currentNode == null || newNode == null || currentNode.originalPosition == newNode.originalPosition || newNode == null || currentNode.attachedPart == null || currentNode.owner == null) return;
                var t = currentNode.owner.transform;
                var d = t.TransformPoint(newNode.originalPosition) - t.TransformPoint(currentNode.originalPosition);
                Log(string.Format(CultureInfo.InvariantCulture, "variant node move: {0} node '{1}' moves {2} by {3:F3} m (original position {4} -> {5}); {6}",
                    currentNode.owner.partInfo.name, currentNode.id, currentNode.attachedPart.partInfo.name, d.magnitude, currentNode.originalPosition.ToString("F2"), newNode.originalPosition.ToString("F2"),
                    "OnStart"));
            }
        }

        private static int Depth(Part p) { int d = 0; while (p.parent != null) { p = p.parent; d++; } return d; }
    }
}
