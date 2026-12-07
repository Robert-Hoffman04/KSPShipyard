using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>
    /// PLAN §15/§16 launch-cost provider. A stock pad: stock funds and the stock crew assignment, unchanged. A craft site: the
    /// craft's shipyard cost (§9.1) must be aboard the site's vessel (checked at Launch, refused with a message if short); the
    /// seats are filled from the kerbals aboard the site; flight opens on the site's vessel, the cost is drawn from it, the craft
    /// is spawned with its editor floor on the site frame (orbit and velocity of the site) and becomes the active vessel, and the
    /// seated kerbals move over from the site.
    /// </summary>
    public static class CraftSiteLaunch
    {
        public sealed class Pending
        {
            public string Site, SiteDisplay, ShipName;
            public uint VesselPid, PartPid;
            public ConfigNode Craft;
            public float FloorY;
            public bool Landed;
            public Dictionary<string, double> Cost = new Dictionary<string, double>();
            internal List<DesignCrew.Seat> Seats = new List<DesignCrew.Seat>();
        }

        public static Pending Current;
        /// <summary>The dev driver's view of the last launch.</summary>
        public static readonly List<string> Events = new List<string>();

        internal static void Log(string s) { Debug.Log($"[{ShipyardVersion.Name}] site launch: {s}"); Events.Add(s); }

        /// <summary>The open editor launches at a craft site (crew come from the site, cost from its vessel).</summary>
        public static bool AtCraftSite => HighLogic.LoadedSceneIsEditor && ImmersiveEditor.Enabled && EditorLogic.fetch != null && CraftSites.IsSite(EditorLogic.fetch.launchSiteName);

        /// <summary>The kerbals aboard the open craft site's vessel.</summary>
        public static List<ProtoCrewMember> SiteCrew()
        {
            var s = AtCraftSite ? CraftSites.Find(EditorLogic.fetch.launchSiteName) : null;
            return s != null ? s.Vessel.GetVesselCrew().Where(c => c != null).ToList() : new List<ProtoCrewMember>();
        }

        public static Dictionary<string, double> Have(ProtoVessel pv)
        {
            var have = new Dictionary<string, double>();
            foreach (var pp in pv.protoPartSnapshots)
                foreach (var r in pp.resources) { have.TryGetValue(r.resourceName, out double h); have[r.resourceName] = h + r.amount; }
            return have;
        }

        private static string Amounts(Dictionary<string, double> d) =>
            string.Join(", ", d.Select(kv => ShipyardApp.ResName(kv.Key) + " " + kv.Value.ToString("F1", CultureInfo.InvariantCulture)).ToArray());

        /// <summary>Launch pressed at a craft site. Returns false (and says why) if the site can't pay.</summary>
        public static bool Launch(EditorLogic el)
        {
            var site = CraftSites.Find(el.launchSiteName);
            if (site == null || el.ship == null || EditorLogic.RootPart == null) { Log("no site or no craft"); return false; }
            var parts = el.ship.parts;
            var cost = DesignSession.ComputeCost(parts, new ConstructionContext());
            if (!string.IsNullOrEmpty(cost.MaterialError)) { Msg(Loc.T("#KSPShipyard_SiteLaunchFailed", site.Display, cost.MaterialError)); return false; }
            var have = Have(site.Vessel);
            var shortBy = cost.Total.Where(kv => kv.Value > (have.TryGetValue(kv.Key, out double h) ? h : 0) + JobRules.AmountEpsilon).ToList();
            Log($"'{el.ship.shipName}' at '{site.Display}': cost {Amounts(cost.Total)}; site has {Amounts(have)}");
            if (shortBy.Count > 0)
            {
                string what = string.Join(", ", shortBy.Select(kv => ShipyardApp.ResName(kv.Key) + " (" + kv.Value.ToString("F1", CultureInfo.InvariantCulture) + " needed, "
                    + (have.TryGetValue(kv.Key, out double h) ? h : 0).ToString("F1", CultureInfo.InvariantCulture) + " aboard)").ToArray());
                Msg(Loc.T("#KSPShipyard_SiteLaunchShort", site.Display, what));
                Log("refused: short of " + what);
                return false;
            }

            // Seats: the editor's choice where it names a kerbal at the site; any other filled seat takes the next free site kerbal.
            var crew = site.Vessel.GetVesselCrew().Where(c => c != null).ToList();
            var m = DesignCrew.Current();
            var seats = new List<DesignCrew.Seat>();
            if (m != null)
            {
                var used = new HashSet<string>();
                var others = new List<KeyValuePair<uint, int>>();
                foreach (var pcm in m.PartManifests)
                    for (int i = 0; i < pcm.partCrew.Length; i++)
                    {
                        var n = pcm.partCrew[i];
                        if (string.IsNullOrEmpty(n)) continue;
                        if (crew.Any(c => c.name == n) && used.Add(n)) seats.Add(new DesignCrew.Seat { CraftId = pcm.PartID, Index = i, Name = n });
                        else others.Add(new KeyValuePair<uint, int>(pcm.PartID, i));
                    }
                foreach (var o in others)
                {
                    var c = crew.FirstOrDefault(x => !used.Contains(x.name));
                    if (c == null) break;
                    used.Add(c.name);
                    seats.Add(new DesignCrew.Seat { CraftId = o.Key, Index = o.Value, Name = c.name });
                }
            }
            if (seats.Count == 0 && crew.Count > 0)
            {
                // Nobody seated in the editor: the site's kerbals take the first seats, as stock auto-crews at the pads.
                var free = new Queue<ProtoCrewMember>(crew);
                foreach (var part in parts)
                    for (int i = 0; i < part.CrewCapacity && free.Count > 0; i++)
                        seats.Add(new DesignCrew.Seat { CraftId = part.craftID, Index = i, Name = free.Dequeue().name });
            }
            Log($"site crew {string.Join(", ", crew.Select(c => c.name).ToArray())}; seats {string.Join(", ", seats.Select(s => s.Name + "@" + s.CraftId + "/" + s.Index).ToArray())}");

            var craft = el.ship.SaveShip();
            craft.RemoveNodes(DesignCrew.NodeName);
            // The craft spawns without the stock crew: the kerbals come over from the site in flight.
            foreach (var pn in craft.GetNodes("PART")) pn.RemoveValues("crew");
            Current = new Pending
            {
                Site = site.Name, SiteDisplay = site.Display, ShipName = el.ship.shipName,
                VesselPid = site.Vessel.persistentId, PartPid = site.Part.persistentId, Craft = craft,
                FloorY = EditorBounds.Instance != null ? EditorBounds.Instance.constructionBounds.min.y : 0,
                Landed = CraftSites.Landed(site.Name), Cost = cost.Total, Seats = seats,
            };
            int idx = HighLogic.CurrentGame.flightState.protoVessels.IndexOf(site.Vessel);
            Log($"flight on '{site.Display}' (vessel {idx}), floor y {Current.FloorY:F2}, {(Current.Landed ? "landed" : "orbital")}");
            GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            FlightDriver.StartAndFocusVessel("persistent", idx);
            return true;
        }

        private static void Msg(string s) => ScreenMessages.PostScreenMessage("<color=orange>" + s + "</color>", 8f, ScreenMessageStyle.UPPER_CENTER);

        // ---------------------------------------------------------------- in flight

        private static readonly MethodInfo assemble = AccessTools.GetDeclaredMethods(typeof(ShipConstruction))
            .FirstOrDefault(mi => mi.Name == "AssembleForLaunch" && mi.GetParameters().Length == 13);

        /// <summary>Above a ground site's floor: KSP sets craft down from slightly above the pad.</summary>
        public const float GroundClearance = 0.3f;

        public static Vessel Spawned;

        internal static IEnumerator Spawn(Pending p)
        {
            Spawned = null;
            Vessel site = null;
            for (float t0 = Time.realtimeSinceStartup; Time.realtimeSinceStartup - t0 < 30; )
            {
                site = FlightGlobals.Vessels.FirstOrDefault(v => v != null && v.persistentId == p.VesselPid);
                if (site != null && site.loaded && !site.packed && FlightGlobals.ready) break;
                yield return null;
            }
            if (site == null || !site.loaded || site.packed) { Fail(p, "the site's vessel did not load"); yield break; }
            for (float t1 = Time.realtimeSinceStartup; Time.realtimeSinceStartup - t1 < 2; ) yield return new WaitForFixedUpdate();
            var sitePart = site.parts.FirstOrDefault(x => x.persistentId == p.PartPid);
            if (sitePart == null) { Fail(p, "the site part is gone"); yield break; }

            // The cost, vessel-wide and all or nothing (as a shipyard job is charged, PLAN §9.2).
            var have = new Dictionary<string, double>();
            foreach (var q in site.parts) foreach (var r in q.Resources) { have.TryGetValue(r.resourceName, out double h); have[r.resourceName] = h + r.amount; }
            var shortBy = p.Cost.Where(kv => kv.Value > (have.TryGetValue(kv.Key, out double h) ? h : 0) + JobRules.AmountEpsilon).Select(kv => kv.Key).ToList();
            if (shortBy.Count > 0) { Fail(p, "not enough " + string.Join(", ", shortBy.Select(ShipyardApp.ResName).ToArray())); yield break; }
            var taken = new Dictionary<string, double>();
            foreach (var kv in p.Cost)
            {
                double left = kv.Value;
                foreach (var q in site.parts)
                {
                    if (left <= 0) break;
                    var r = q.Resources.Get(kv.Key);
                    if (r == null || r.amount <= 0) continue;
                    double take = System.Math.Min(r.amount, left);
                    r.amount -= take;
                    left -= take;
                }
                taken[kv.Key] = kv.Value - System.Math.Max(0, left);
            }
            Log($"charged '{site.vesselName}': {Amounts(taken)} (had {Amounts(have)})");

            // The craft, posed with its editor floor on the site frame.
            var ship = new ShipConstruct();
            if (!ship.LoadShip(p.Craft)) { Fail(p, "the craft did not load"); yield break; }
            ship.shipName = p.ShipName;
            ModuleBuildPad.SiteFrameOf(sitePart, out var fp, out var fr);
            float lowest = float.MaxValue;
            var phq = new PartHeightQuery(float.MaxValue);
            foreach (var q in ship.parts)
            {
                phq.lowestOnParts[q] = float.MaxValue;
                foreach (var c in q.GetComponentsInChildren<Collider>())
                {
                    if (!c.enabled || c.isTrigger || c.gameObject.layer == 21) continue;
                    lowest = Mathf.Min(lowest, c.bounds.min.y);
                    phq.lowestOnParts[q] = Mathf.Min(phq.lowestOnParts[q], c.bounds.min.y);
                }
            }
            phq.lowestPoint = lowest;
            // Ground: the lowest point just above the floor (launch clamps reach down to it, OnPutToGround). Orbit: the editor pose.
            float lift = p.Landed && lowest < float.MaxValue ? p.FloorY + GroundClearance - lowest : 0;
            if (p.Landed) foreach (var q in ship.parts) q.SendMessage("OnPutToGround", phq, SendMessageOptions.DontRequireReceiver);
            var local = ship.parts.Select(q => new KeyValuePair<Part, Pose>(q, new Pose(q.transform.position + Vector3.up * (lift - p.FloorY), q.transform.rotation))).ToList();
            void Place()
            {
                var pos = sitePart.transform.TransformPoint(fp);
                var rot = sitePart.transform.rotation * fr;
                foreach (var kv in local) if (kv.Key != null) kv.Key.transform.SetPositionAndRotation(pos + rot * kv.Value.position, rot * kv.Value.rotation);
            }
            Place();
            Log($"'{p.ShipName}': {ship.parts.Count} part(s), lowest {lowest:F2} floor {p.FloorY:F2} lift {lift:F2}; frame at {sitePart.transform.TransformPoint(fp)} up {(sitePart.transform.rotation * fr) * Vector3.up}");

            bool holding = true;
            IEnumerator Hold() { while (holding) { OrbitPhysicsManager.HoldVesselUnpack(2); yield return null; } }
            var host = ShipyardScenario.Instance;
            host.StartCoroutine(Hold());
            var crew = VesselCrewManifest.FromConfigNode(p.Craft);
            var nv = (Vessel)assemble.Invoke(null, new object[] { ship, "", "", sitePart.flagURL ?? HighLogic.CurrentGame.flagURL, HighLogic.CurrentGame, crew,
                true, false, false, false, new Orbit(site.orbit), !p.Landed, false });
            nv.skipGroundPositioning = true;
            // Packed until it is placed: an assembled craft starts with physics on (at rest, PRELAUNCH), so on the ground it
            // would fall while being placed, and in orbit it would lose the site's velocity.
            foreach (var q in ship.parts) if (q != null && !q.packed) q.Pack();
            for (float t2 = Time.realtimeSinceStartup; ship.parts.Any(q => q != null && !q.started) && Time.realtimeSinceStartup - t2 < 20; ) { Place(); yield return null; }
            if (ship.parts.Any(q => q == null || !q.started)) { holding = false; Fail(p, "the new parts did not start"); yield break; }
            for (int i = 0; i < 10; i++) { Place(); yield return null; }
            yield return new WaitForFixedUpdate();
            Place();
            // A craft from ship assembly starts as PRELAUNCH at rest on the body. GoOffRails gives the parts the surface
            // velocity for a landed/prelaunch vessel and the orbit's velocity otherwise, so the situation and the orbit (from
            // this pose and the site's orbital velocity) are set before it goes off rails.
            nv.vesselSpawning = false;
            if (p.Landed) { nv.situation = Vessel.Situations.LANDED; nv.Landed = true; nv.landedAt = site.landedAt; }
            else
            {
                nv.situation = site.situation; nv.Landed = false; nv.Splashed = false;
                double ut = Planetarium.GetUniversalTime();
                nv.orbit.UpdateFromStateVectors((nv.transform.position - site.mainBody.position).xzy, site.obt_velocity.xzy, site.mainBody, ut);
                // Assembly leaves the orbit driver in its landed (body-fixed) mode; on rails it must follow the orbit.
                nv.orbitDriver.updateMode = OrbitDriver.UpdateMode.UPDATE;
            }
            holding = false;
            // Off rails here, from this pose; wait until the parts really have physics before matching velocities.
            for (float t3 = Time.realtimeSinceStartup; nv.packed && Time.realtimeSinceStartup - t3 < 5; ) { nv.GoOffRails(); yield return new WaitForFixedUpdate(); }
            Log($"off rails: packed {nv.packed}, {nv.situation}, obt {nv.obt_velocity.magnitude:F1} m/s, {(nv.transform.position - site.transform.position).magnitude:F1} m from the site");
            nv.IgnoreGForces(20);
            for (int i = 0; i < 5; i++)
            {
                var sv = site.rootPart.Rigidbody != null ? site.rootPart.Rigidbody.velocity : Vector3.zero;
                foreach (var q in nv.parts) if (q.Rigidbody != null) { q.Rigidbody.velocity = sv; q.Rigidbody.angularVelocity = Vector3.zero; }
                if (i == 0) Log($"velocity matched to the site's: {sv.magnitude:F2} m/s (frame), site obt {site.obt_velocity.magnitude:F1} m/s");
                yield return new WaitForFixedUpdate();
            }
            Log($"after 5 physics frames: craft obt {nv.obt_velocity.magnitude:F1} m/s, site obt {site.obt_velocity.magnitude:F1} m/s, relative {(nv.obt_velocity - site.obt_velocity).magnitude:F3} m/s, {nv.situation}");
            FlightGlobals.ForceSetActiveVessel(nv);
            Spawned = nv;
            Log($"spawned '{nv.vesselName}' ({nv.parts.Count} parts) {(nv.packed ? "packed" : "unpacked")} at {(nv.transform.position - sitePart.transform.TransformPoint(fp)).magnitude:F2} m from the frame; site '{site.vesselName}' {site.situation}");

            yield return new WaitForSeconds(1);
            int moved = DesignCrew.MoveIn(p.Seats, site, nv.parts, p.ShipName);
            if (moved > 0) { Vessel.CrewWasModified(nv); nv.DespawnCrew(); yield return null; nv.SpawnCrew(); }
            Log($"crew moved from '{site.vesselName}': {moved} ({string.Join(", ", nv.GetVesselCrew().Select(c => c.name).ToArray())}); site keeps {string.Join(", ", site.GetVesselCrew().Select(c => c.name).ToArray())}");
            ScreenMessages.PostScreenMessage(Loc.T("#KSPShipyard_SiteLaunchCharged", p.SiteDisplay, Amounts(taken)), 6f, ScreenMessageStyle.UPPER_CENTER);
        }

        private static void Fail(Pending p, string why)
        {
            Log("failed: " + why);
            Msg(Loc.T("#KSPShipyard_SiteLaunchFailed", p.SiteDisplay, why));
        }
    }

    [KSPAddon(KSPAddon.Startup.Flight, false)]
    internal class CraftSiteLaunchFlight : MonoBehaviour
    {
        private IEnumerator Start()
        {
            var p = CraftSiteLaunch.Current;
            CraftSiteLaunch.Current = null;
            if (p == null) yield break;
            while (ShipyardScenario.Instance == null) yield return null;
            yield return ShipyardScenario.Instance.StartCoroutine(CraftSiteLaunch.Spawn(p));
        }
    }

    /// <summary>Launch at a craft site goes through the site's cost provider (PLAN §15/§16); stock pads launch as stock.</summary>
    [HarmonyPatch(typeof(EditorLogic), nameof(EditorLogic.launchVessel), new System.Type[0])]
    internal static class LaunchVesselCraftSite
    {
        private static bool Prefix(EditorLogic __instance)
        {
            if (!CraftSites.IsSite(__instance.launchSiteName)) return true;
            CraftSiteLaunch.Launch(__instance);
            return false;
        }
    }

    [HarmonyPatch(typeof(EditorLogic), nameof(EditorLogic.launchVessel), new[] { typeof(string) })]
    internal static class LaunchVesselSiteCraftSite
    {
        private static bool Prefix(EditorLogic __instance, string siteName)
        {
            if (!CraftSites.IsSite(siteName)) return true;
            CraftSiteLaunch.Launch(__instance);
            return false;
        }
    }
}
