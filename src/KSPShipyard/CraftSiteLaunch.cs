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
            /// <summary>The design's lowest collider point (editor y); a ground site puts it on the floor, as stock does. NaN: old job (FloorY).</summary>
            public float LowestY = float.NaN;
            /// <summary>The build area's offset in the site frame (ModuleBuildPad.AreaFrameOf); zero for old jobs.</summary>
            public Vector3 AreaOffset;
            public bool Landed;
            public Dictionary<string, double> Cost = new Dictionary<string, double>();
            /// <summary>PLAN §14: what a refit's removed parts give back to the site.</summary>
            public Dictionary<string, double> Refund = new Dictionary<string, double>();
            /// <summary>PLAN §18: the refit vessel's own crew, seated in the new craft (not taken from the site).</summary>
            internal List<DesignCrew.Seat> OwnSeats = new List<DesignCrew.Seat>();
            internal List<DesignCrew.Seat> Seats = new List<DesignCrew.Seat>();
            /// <summary>PLAN §20.1: the work of this launch, and the refitted vessel replaced at completion (0: none).</summary>
            public double Work, DryMass;
            public int PartCount;
            public uint RefitPid;
            /// <summary>Set when spawning a completed job (already charged).</summary>
            public ShipyardJob Job;

            public ConfigNode ToNode()
            {
                var n = new ConfigNode("SITE_LAUNCH");
                n.AddValue("site", Site); n.AddValue("siteDisplay", SiteDisplay);
                n.AddValue("floorY", FloorY.ToString("R", CultureInfo.InvariantCulture));
                if (!float.IsNaN(LowestY)) n.AddValue("lowestY", LowestY.ToString("R", CultureInfo.InvariantCulture));
                n.AddValue("areaOffset", ConfigNode.WriteVector(AreaOffset));
                n.AddValue("landed", Landed); n.AddValue("refitPid", RefitPid);
                void S(string name, List<DesignCrew.Seat> l) { foreach (var x in l) { var c = n.AddNode(name); c.AddValue("craftId", x.CraftId); c.AddValue("index", x.Index); c.AddValue("name", x.Name); } }
                S("SEAT", Seats); S("OWN_SEAT", OwnSeats);
                return n;
            }

            public static Pending FromJob(ShipyardJob j)
            {
                var n = j.SiteData;
                var p = new Pending { Job = j, Site = n.GetValue("site"), SiteDisplay = n.GetValue("siteDisplay") ?? "", ShipName = j.ShipName,
                    VesselPid = j.VesselPersistentId, PartPid = j.PortPartPersistentId, Craft = j.Design };
                float.TryParse(n.GetValue("floorY"), NumberStyles.Float, CultureInfo.InvariantCulture, out p.FloorY);
                p.LowestY = LowestOf(n);
                bool.TryParse(n.GetValue("landed"), out p.Landed);
                p.AreaOffset = ModuleBuildPad.AreaOffsetOf(n);
                uint.TryParse(n.GetValue("refitPid"), out p.RefitPid);
                List<DesignCrew.Seat> S(string name) => n.GetNodes(name).Select(c =>
                {
                    uint.TryParse(c.GetValue("craftId"), out uint id); int.TryParse(c.GetValue("index"), out int i);
                    return new DesignCrew.Seat { CraftId = id, Index = i, Name = c.GetValue("name") };
                }).ToList();
                p.Seats = S("SEAT"); p.OwnSeats = S("OWN_SEAT");
                return p;
            }
        }

        public static bool Busy { get; private set; }

        /// <summary>A new part moves rigidly with the site: the site's velocity at the part's position and its spin. Applied every physics step for the first
        /// seconds after off rails (see the spawn's match loop).</summary>
        static void MatchSite(Part q, Vessel site)
        {
            var srb = site.rootPart.Rigidbody;
            if (srb == null) { q.Rigidbody.velocity = Vector3.zero; q.Rigidbody.angularVelocity = Vector3.zero; return; }
            q.Rigidbody.velocity = srb.GetPointVelocity(q.Rigidbody.worldCenterOfMass);
            q.Rigidbody.angularVelocity = srb.angularVelocity;
        }
        /// <summary>Dev check: the last spawned root's position from the design mapping, in the site part's space.</summary>
        public static Vector3 DesignRootLocal;
        /// <summary>Dev check: game time when <see cref="Spawned"/> was set.</summary>
        public static float SpawnedAt;

        /// <summary>A cancelled refit job: its held original goes back into the world as it was (pose, orbit, crew, resources).</summary>
        internal static void RestoreHeld(ShipyardJob job)
        {
            var n = job.SiteData?.GetNode("HELD_ORIGINAL");
            if (n == null) return;
            var fs = HighLogic.CurrentGame.flightState;
            var pv = new ProtoVessel(n, HighLogic.CurrentGame);
            fs.protoVessels.Add(pv);
            if (HighLogic.LoadedSceneIsFlight) pv.Load(fs);
            job.SiteData.RemoveNode("HELD_ORIGINAL");
            Log($"refit cancelled: '{pv.vesselName}' restored ({pv.protoPartSnapshots.Count} parts, crew {string.Join(", ", pv.GetVesselCrew().Select(c => c.name).ToArray())})");
        }

        /// <summary>PLAN §20.1: a completed site job's craft spawns at the site (the job was charged at launch).</summary>
        internal static IEnumerator SpawnJob(ShipyardJob job)
        {
            Busy = true;
            var p = Pending.FromJob(job);
            var e = Spawn(p);
            while (true)
            {
                bool more;
                try { more = e.MoveNext(); }
                catch (System.Exception ex) { Debug.LogError($"[{ShipyardVersion.Name}] site job spawn failed: {ex}"); more = false; }
                if (!more) break;
                yield return e.Current;
            }
            Busy = false;
            var sc = ShipyardScenario.Instance;
            if (Spawned != null && sc != null)
            {
                sc.Jobs.Remove(job);
                Scaffolding.OnSpawned(job);
                Log($"site job {job.Id} done: '{job.ShipName}' spawned");
                SetRevertStates(p, Spawned);
            }
            else { job.Held = true; Log($"site job {job.Id}: not spawned; retried the next time the site loads"); }
        }

        public static Pending Current;
        private static GameBackup PreLaunch;
        private static string PreLaunchSite;
        private static ConfigNode RevertShip;
        private static GameBackup OurPostInit, OurPreLaunch;
        private static ConfigNode OurShip;

        /// <summary>After Revert to Launch into a site craft: stock FlightDriver.Start only keeps the reverts for a PRELAUNCH vessel
        /// (an orbital site craft is ORBITING) and clears ShipConstruction.ShipConfig, so they are put back as they were at the
        /// spawn. Runs as a postfix of FlightDriver.Start (stock's PostInit later replaces PostInitState with an equivalent backup
        /// and fires onFlightReady; it does not touch the revert flags), keyed on the reverted-to vessel being our spawn's.</summary>
        internal static void AfterFlightDriverStart()
        {
            if (OurPostInit == null || FlightDriver.StartupBehaviour != FlightDriver.StartupBehaviours.RESUME_SAVED_CACHE) return;
            int i = FlightDriver.FocusVesselAfterLoad;
            var v = i >= 0 && i < FlightGlobals.Vessels.Count ? FlightGlobals.Vessels[i] : null;
            if (v == null || v.id != OurPostInit.ActiveVesselID) { OurPostInit = null; OurShip = null; OurPreLaunch = null; return; }
            ShipConstruction.ShipConfig = OurShip;
            FlightDriver.PostInitState = OurPostInit;
            FlightDriver.CanRevertToPostInit = true;
            if (OurPreLaunch != null) { FlightDriver.PreLaunchState = OurPreLaunch; FlightDriver.CanRevertToPrelaunch = true; }
            Log($"revert: reverts kept after Revert to Launch (to editor {OurPreLaunch != null})");
        }

        /// <summary>The spawned craft is a fresh launch, as stock's FlightDriver sets it up after a pad launch: PRELAUNCH on the
        /// ground, PostInitState (Revert to Launch) taken now with the craft active and saved as "persistent", and the
        /// pre-launch state from the site's editor (Revert to VAB/SPH) when this session launched it.</summary>
        private static void SetRevertStates(Pending p, Vessel nv)
        {
            if (nv == null || FlightGlobals.ActiveVessel != nv) { Log("revert: craft not active; reverts not set"); return; }
            if (p.Landed && nv.LandedOrSplashed) nv.situation = Vessel.Situations.PRELAUNCH;
            bool pre = PreLaunch != null && PreLaunchSite == p.Site && RevertShip != null;
            ShipConstruction.ShipConfig = pre ? RevertShip : p.Craft;
            FlightDriver.PostInitState = new GameBackup(HighLogic.CurrentGame.Updated());
            FlightDriver.CanRevertToPostInit = true;
            if (pre) FlightDriver.PreLaunchState = PreLaunch;
            FlightDriver.CanRevertToPrelaunch = pre;
            if (FlightGlobals.ClearToSave() == ClearToSaveStatus.CLEAR)
                GamePersistence.SaveGame(FlightDriver.PostInitState, "persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            OurPostInit = FlightDriver.PostInitState; OurShip = ShipConstruction.ShipConfig; OurPreLaunch = pre ? PreLaunch : null;
            PreLaunch = null; PreLaunchSite = null; RevertShip = null;
            Log($"revert: post-init state set ({nv.situation}), revert to editor {(pre ? "set" : "not available (launched in another session)")}");
        }
        /// <summary>The dev driver's view of the last launch.</summary>
        public static readonly List<string> Events = new List<string>();

        internal static void Log(string s) { Debug.Log($"[{ShipyardVersion.Name}] site launch: {s}"); Events.Add(s); }

        /// <summary>The open editor launches at a craft site (crew come from the site, cost from its vessel).</summary>
        public static bool AtCraftSite => HighLogic.LoadedSceneIsEditor && ImmersiveEditor.Enabled && EditorLogic.fetch != null && CraftSites.IsSite(EditorLogic.fetch.launchSiteName);

        /// <summary>The kerbals aboard the open craft site's vessel.</summary>
        public static List<ProtoCrewMember> SiteCrew()
        {
            var s = AtCraftSite ? CraftSites.Find(EditorLogic.fetch.launchSiteName) : null;
            return s != null ? CrewOf(s.Vessel) : new List<ProtoCrewMember>();
        }

        /// <summary>The kerbals aboard a site's vessel. Loaded: its parts' crew. Unloaded (editor, KSC): read from its part snapshots, which are what the save
        /// holds; ProtoVessel.GetVesselCrew is a list cached when the vessel was loaded from the save and misses a kerbal
        /// seated in a part snapshot since.</summary>
        public static List<ProtoCrewMember> CrewOf(ProtoVessel pv)
        {
            if (pv == null) return new List<ProtoCrewMember>();
            var v = pv.vesselRef;
            if (v != null && v.loaded) return v.GetVesselCrew().Where(c => c != null).ToList();
            return pv.protoPartSnapshots.SelectMany(pp => pp.protoModuleCrew).Where(c => c != null).Distinct().ToList();
        }

        /// <summary>The one design-to-site mapping: editor (design) coordinates to the site part's local space. The build-area
        /// frame (ModuleBuildPad.AreaFrameOf) with the editor floor on it, plus the ground clearance on the ground. The
        /// scaffold, the spawned craft (new and refit) all use it, so the craft lands where its scaffold stood.</summary>
        /// On the ground the craft is floored as stock floors a launch: its lowest collider (lowestY) on the frame plane plus
        /// the clearance; in orbit the editor floor (floorY) is the frame plane and nothing is floored.</summary>
        public static Matrix4x4 DesignToSitePart(Part sitePart, Vector3 areaOffset, float floorY, float lowestY, bool landed)
        {
            ModuleBuildPad.AreaFrameOf(sitePart, areaOffset, out var fp, out var fr);
            return Matrix4x4.TRS(fp, fr, Vector3.one) * Matrix4x4.Translate(Vector3.up * DesignLift(floorY, lowestY, landed));
        }

        /// <summary>The vertical part of DesignToSitePart (the scaffold applies the frame itself).</summary>
        public static float DesignLift(float floorY, float lowestY, bool landed) =>
            landed ? GroundClearance - (float.IsNaN(lowestY) ? floorY : lowestY) : -floorY;

        /// <summary>A job's stored lowest design point (NaN when an old job has none).</summary>
        public static float LowestOf(ConfigNode siteData) =>
            float.TryParse(siteData?.GetValue("lowestY"), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : float.NaN;

        /// <summary>The lowest point of a craft's solid colliders (world y; the editor's up is world up).</summary>
        public static float LowestCollider(IEnumerable<Part> parts)
        {
            float lowest = float.MaxValue;
            foreach (var q in parts)
                foreach (var c in q.GetComponentsInChildren<Collider>())
                {
                    if (!c.enabled || c.isTrigger || c.gameObject.layer == 21) continue;
                    lowest = Mathf.Min(lowest, c.bounds.min.y);
                }
            return lowest == float.MaxValue ? float.NaN : lowest;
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

        /// <summary>What a launch at the open craft site would cost and take (PLAN §9.3/§20.1), and what blocks it. Shared by
        /// Launch and the Shipyard app.</summary>
        public sealed class Estimate
        {
            public CraftSites.Site Site;
            public bool Landed, Refit;
            public List<Part> Parts = new List<Part>();
            public DesignCost Cost;
            public Dictionary<string, double> Refund = new Dictionary<string, double>();
            public Dictionary<string, double> Have = new Dictionary<string, double>();
            public List<int> EngineerLevels = new List<int>();
            public double Work, Rate, Hours;
            public int Changed;
            public List<string> Blockers = new List<string>();
            public bool Cheat;
        }

        public static Estimate Evaluate(EditorLogic el, bool log = false)
        {
            var e = new Estimate { Cheat = ShipyardCheats.NoBuildingRequirements };
            var site = CraftSites.Find(el.launchSiteName);
            e.Site = site;
            if (site == null) { e.Blockers.Add(Loc.T("#KSPShipyard_SiteAreaInvalid")); return e; }
            foreach (var c in CrewOf(site.Vessel)) if (c != null && ConstructionContext.IsEngineer(c)) e.EngineerLevels.Add(c.experienceLevel);
            e.Have = Have(site.Vessel);
            if (el.ship == null || EditorLogic.RootPart == null) return e;
            bool landed = e.Landed = CraftSites.Landed(site.Name);
            // Off the ground the launch clamps are left out (see ClampSubtrees), so they cost nothing.
            var dropped = landed ? new HashSet<Part>() : ClampSubtrees(el.ship.parts);
            var parts = e.Parts = el.ship.parts.Where(q => !dropped.Contains(q)).ToList();
            var cost = e.Cost = DesignSession.ComputeCost(parts, new ConstructionContext());
            if (!string.IsNullOrEmpty(cost.MaterialError)) { e.Blockers.Add(Loc.T("#KSPShipyard_SiteLaunchFailed", site.Display, cost.MaterialError)); return e; }
            bool refit = e.Refit = SiteRefit.Nearest && SiteRefit.Site == site.Name;
            var refund = e.Refund;
            // PLAN §19: vessels brought in from the Nearby craft tab count as a baseline too (only their difference is paid).
            var baseline = NearbyCraft.Baseline(el);
            if (refit && SiteRefit.Baseline != null)
                foreach (var kv in SiteRefit.Baseline) { baseline.TryGetValue(kv.Key, out double v); baseline[kv.Key] = v + kv.Value; }
            if (baseline.Count > 0)
            {
                // PLAN §14/§18: a vessel refitted from flight pays only the difference to what it already is; what its
                // removed parts were worth goes back to the site.
                var net = new Dictionary<string, double>();
                foreach (var k in cost.Total.Keys.Union(baseline.Keys).ToList())
                {
                    double d = (cost.Total.TryGetValue(k, out double a) ? a : 0) - (baseline.TryGetValue(k, out double b) ? b : 0);
                    if (d > JobRules.AmountEpsilon) net[k] = d;
                    else if (d < -JobRules.AmountEpsilon && !ShipyardConfig.Ignored(k)) refund[k] = -d;
                }
                if (log)
                {
                    foreach (var q in parts)
                        if (!SiteRefit.BaselineMass.TryGetValue(q.craftID, out float m0)) Log($"mass: new part {q.partInfo.name} {q.mass - DesignSession.CrewMass(q):F4} t");
                        else if (System.Math.Abs(q.mass - DesignSession.CrewMass(q) - m0) > 1e-5f) Log($"mass: {q.partInfo.name} {m0:F4} -> {q.mass - DesignSession.CrewMass(q):F4} t");
                    Log($"refit from flight: dry {cost.DryMass:F4} t; full cost {Amounts(cost.Total)}; charged the difference {Amounts(net)}; refund {Amounts(refund)}");
                }
                cost.Total = net;
            }
            if (e.Cheat) { if (log) Log($"cheat 'No building requirements': nothing charged (cost would be {Amounts(cost.Total)})"); cost.Total = new Dictionary<string, double>(); }
            // PLAN §20.1: a refit's work counts only the added or changed parts.
            var changed = refit ? parts.Where(q => !SiteRefit.BaselineMass.TryGetValue(q.craftID, out float m0) || System.Math.Abs(q.mass - DesignSession.CrewMass(q) - m0) > 1e-5f).ToList() : parts;
            var workCost = refit ? DesignSession.ComputeCost(changed, new ConstructionContext()) : cost;
            e.Changed = changed.Count;
            e.Work = changed.Count == 0 ? 0 : workCost.WorkHours;
            e.Rate = JobRules.Rate(ShipyardConfig.Settings, e.EngineerLevels);
            e.Hours = JobRules.EstimatedHours(e.Work, 0, e.Rate);
            // PLAN §9.3: building needs a kerbal who can build aboard the site (the cheat waives it, as it does the cost).
            if (e.EngineerLevels.Count == 0 && !e.Cheat) e.Blockers.Add(Loc.T("#KSPShipyard_SiteNoEngineer", site.Display));
            var shortBy = cost.Total.Where(kv => kv.Value > (e.Have.TryGetValue(kv.Key, out double h) ? h : 0) + JobRules.AmountEpsilon).ToList();
            if (shortBy.Count > 0)
            {
                string what = string.Join(", ", shortBy.Select(kv => ShipyardApp.ResName(kv.Key) + " (" + kv.Value.ToString("F1", CultureInfo.InvariantCulture) + " needed, "
                    + (e.Have.TryGetValue(kv.Key, out double h) ? h : 0).ToString("F1", CultureInfo.InvariantCulture) + " aboard)").ToArray());
                e.Blockers.Add(Loc.T("#KSPShipyard_SiteLaunchShort", site.Display, what));
            }
            return e;
        }

        /// <summary>Launch pressed at a craft site. Returns false (and says why) if the site can't pay or has no one to build.</summary>
        public static bool Launch(EditorLogic el)
        {
            var est = Evaluate(el, true);
            var site = est.Site;
            if (site == null) { Log("no site"); Msg(est.Blockers.FirstOrDefault() ?? "no site"); return false; }
            if (el.ship == null || EditorLogic.RootPart == null) { Log("no craft"); return false; }
            var cost = est.Cost; var parts = est.Parts; bool landed = est.Landed, refit = est.Refit; var refund = est.Refund;
            Log($"'{el.ship.shipName}' at '{site.Display}': cost {Amounts(cost.Total)}; site has {Amounts(est.Have)}; engineers {est.EngineerLevels.Count}");
            if (est.Blockers.Count > 0)
            {
                foreach (var b in est.Blockers) Msg(b);
                Log("refused: " + string.Join(" | ", est.Blockers.ToArray()));
                return false;
            }

            // Seats: the editor's choice where it names a kerbal at the site; any other filled seat takes the next free site kerbal.
            var crew = CrewOf(site.Vessel);
            var m = DesignCrew.Current();
            var seats = new List<DesignCrew.Seat>();
            var ownSeats = new List<DesignCrew.Seat>();
            var own = refit ? new HashSet<string>(SiteRefit.OwnCrew) : new HashSet<string>();
            own.UnionWith(NearbyCraft.ConsumedCrew(el));
            int nearbySeated = NearbyCraft.SeatInto(m, el);
            if (nearbySeated > 0) Log($"{nearbySeated} brought-in crew seated");
            if (m != null)
            {
                var used = new HashSet<string>();
                var others = new List<KeyValuePair<uint, int>>();
                foreach (var pcm in m.PartManifests)
                    for (int i = 0; i < pcm.partCrew.Length; i++)
                    {
                        var n = pcm.partCrew[i];
                        if (string.IsNullOrEmpty(n)) continue;
                        if (own.Contains(n)) { ownSeats.Add(new DesignCrew.Seat { CraftId = pcm.PartID, Index = i, Name = n }); continue; }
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
            if (seats.Count == 0 && ownSeats.Count == 0 && crew.Count > 0)
            {
                // Nobody seated in the editor: the site's kerbals take the first seats, as stock auto-crews at the pads.
                var free = new Queue<ProtoCrewMember>(crew);
                foreach (var part in parts)
                    for (int i = 0; i < part.CrewCapacity && free.Count > 0; i++)
                        seats.Add(new DesignCrew.Seat { CraftId = part.craftID, Index = i, Name = free.Dequeue().name });
            }
            Log($"site crew {string.Join(", ", crew.Select(c => c.name).ToArray())}; seats {string.Join(", ", seats.Select(s => s.Name + "@" + s.CraftId + "/" + s.Index).ToArray())}; own crew {string.Join(", ", ownSeats.Select(s => s.Name + "@" + s.CraftId + "/" + s.Index).ToArray())}");

            var craft = el.ship.SaveShip();
            craft.RemoveNodes(DesignCrew.NodeName);
            // The craft spawns without the stock crew: the kerbals come over from the site in flight.
            foreach (var pn in craft.GetNodes("PART")) pn.RemoveValues("crew");
            Current = new Pending
            {
                Site = site.Name, SiteDisplay = site.Display, ShipName = el.ship.shipName,
                VesselPid = site.Vessel.persistentId, PartPid = site.Part.persistentId, Craft = craft,
                FloorY = EditorStockFloor.Y, LowestY = landed ? LowestCollider(parts) : float.NaN, AreaOffset = CraftSites.AreaOffsetFor(site.Name),
                Landed = landed, Cost = cost.Total, Seats = seats, OwnSeats = ownSeats, Refund = refund,
            };
            // PLAN §20.1: the launch becomes a construction job (Evaluate counted a refit's added or changed parts only); the
            // original vessel is replaced when the job completes (see Spawn).
            Current.Work = est.Work;
            Current.DryMass = cost.DryMass; Current.PartCount = parts.Count;
            if (refit && SiteRefit.Nearest) { Current.RefitPid = SiteRefit.VesselPid; SiteRefit.Clear(); }
            Log($"work {Current.Work:F1} h ({est.Changed} of {parts.Count} part(s) to build){(Current.RefitPid != 0 ? $", replaces vessel {Current.RefitPid} at completion" : "")}");
            NearbyCraft.BeforeCraftSiteLaunch(el);
            int idx = HighLogic.CurrentGame.flightState.protoVessels.IndexOf(site.Vessel);
            Log($"flight on '{site.Display}' (vessel {idx}), floor y {Current.FloorY:F2}, {(Current.Landed ? "landed" : "orbital")}");
            // Stock reverts (FlightDriver.StartWithNewLaunch): the pre-launch state, with the editor's site and craft, is what
            // Revert to VAB/SPH restores; it is taken before the job is created and charged, so reverting undoes both.
            if (el.ship.shipFacility == EditorFacility.SPH) HighLogic.CurrentGame.defaultSPHLaunchSite = site.Name;
            else HighLogic.CurrentGame.defaultVABLaunchSite = site.Name;
            RevertShip = el.ship.SaveShip();
            PreLaunch = new GameBackup(HighLogic.CurrentGame.Updated());
            PreLaunchSite = site.Name;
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

            Dictionary<string, double> taken = null;
            if (p.Job == null)
            {
            // The cost, vessel-wide and all or nothing (as a shipyard job is charged, PLAN §9.2).
            var have = new Dictionary<string, double>();
            foreach (var q in site.parts) foreach (var r in q.Resources) { have.TryGetValue(r.resourceName, out double h); have[r.resourceName] = h + r.amount; }
            var shortBy = p.Cost.Where(kv => kv.Value > (have.TryGetValue(kv.Key, out double h) ? h : 0) + JobRules.AmountEpsilon).Select(kv => kv.Key).ToList();
            if (shortBy.Count > 0) { Fail(p, "not enough " + string.Join(", ", shortBy.Select(ShipyardApp.ResName).ToArray())); yield break; }
            taken = new Dictionary<string, double>();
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
            var refunded = new Dictionary<string, double>();
            var lost = new Dictionary<string, double>();
            foreach (var kv in p.Refund)
            {
                var holders = site.parts.Select(q => q.Resources.Get(kv.Key)).Where(r => r != null).ToList();
                var add = JobRules.Fill(holders.Select(r => System.Math.Max(0, r.maxAmount - r.amount)).ToList(), kv.Value, out double left);
                for (int i = 0; i < holders.Count; i++) holders[i].amount = System.Math.Min(holders[i].maxAmount, holders[i].amount + add[i]);
                if (kv.Value - left > JobRules.AmountEpsilon) refunded[kv.Key] = kv.Value - left;
                if (left > JobRules.AmountEpsilon) lost[kv.Key] = left;
            }
            if (p.Refund.Count > 0) Log($"refunded to '{site.vesselName}': {Amounts(refunded)}; no room for {Amounts(lost)}");
            if (lost.Count > 0) Msg(Loc.T("#KSPShipyard_LostNoStorage", Amounts(lost)));

            // PLAN §20.1: charged; the craft is built over the construction time (§9.3) and spawns when the job completes.
            double ut = Planetarium.GetUniversalTime();
            var job = new ShipyardJob
            {
                State = JobState.Running, SiteJob = true, SiteData = p.ToNode(),
                VesselPersistentId = site.persistentId, PortPartPersistentId = sitePart.persistentId, PortNodeId = "",
                ShipName = p.ShipName, Design = p.Craft, Cost = new Dictionary<string, double>(p.Cost), Ledger = taken,
                WorkRequired = p.Work, DryMass = p.DryMass, PartCount = p.PartCount, CreatedUT = ut, LastUT = ut,
                Refunded = refunded, // a refit's refund paid now; Cancel takes it back (the original stays)
            };
            ShipyardScenario.Instance.AddJob(job);
            Log($"construction job {job.Id} started at '{p.SiteDisplay}': {p.Work:F1} work-hours");
            // A refit's original is being rebuilt: it leaves the world now and is held, crew aboard, in the job (saved with it);
            // Cancel puts it back (HeldOriginal), completion spawns the new craft and seats its own crew.
            if (p.RefitPid != 0)
            {
                var orig = FlightGlobals.Vessels.FirstOrDefault(v => v != null && v.persistentId == p.RefitPid);
                if (orig != null)
                {
                    if (FlightGlobals.ActiveVessel == orig) { FlightGlobals.ForceSetActiveVessel(site); yield return null; yield return new WaitForFixedUpdate(); }
                    var held = job.SiteData.AddNode("HELD_ORIGINAL");
                    orig.BackupVessel().Save(held);
                    var crew = new List<ProtoCrewMember>();
                    if (orig.loaded) foreach (var q in orig.parts.ToList()) foreach (var c in q.protoModuleCrew.ToList()) { q.RemoveCrewmember(c); crew.Add(c); }
                    else foreach (var pp in orig.protoVessel.protoPartSnapshots) foreach (var c in pp.protoModuleCrew.ToList()) { pp.RemoveCrew(c); crew.Add(c); }
                    foreach (var c in crew) c.rosterStatus = ProtoCrewMember.RosterStatus.Assigned;   // held with the vessel, not hireable
                    Log($"refit: '{orig.vesselName}' held in job {job.Id} while it is rebuilt (crew {string.Join(", ", crew.Select(c => c.name).ToArray())})");
                    orig.Die();
                }
            }
            ScreenMessages.PostScreenMessage(Loc.T("#KSPShipyard_SiteLaunchCharged", p.SiteDisplay, Amounts(taken)), 6f, ScreenMessageStyle.UPPER_CENTER);
            yield break;
            }

            // An old save's refit job without a held original: the original is still in the world and is replaced now
            // (the original being the active vessel made KSP switch vessels mid-assembly and flip the craft: switch first).: its own crew come out first and are seated in the new craft.
            if (p.RefitPid != 0)
            {
                var orig = FlightGlobals.Vessels.FirstOrDefault(v => v != null && v.persistentId == p.RefitPid);
                if (orig != null)
                {
                    if (orig.loaded)
                        foreach (var q in orig.parts.ToList()) foreach (var c in q.protoModuleCrew.ToList()) { q.RemoveCrewmember(c); c.rosterStatus = ProtoCrewMember.RosterStatus.Available; }
                    else
                        foreach (var pp in orig.protoVessel.protoPartSnapshots) foreach (var c in pp.protoModuleCrew.ToList()) { pp.RemoveCrew(c); c.rosterStatus = ProtoCrewMember.RosterStatus.Available; }
                    Log($"replacing '{orig.vesselName}' (refit)");
                    if (FlightGlobals.ActiveVessel == orig) { FlightGlobals.ForceSetActiveVessel(site); yield return null; yield return new WaitForFixedUpdate(); }
                    orig.Die();
                    for (int i = 0; i < 10; i++) yield return new WaitForFixedUpdate();
                    yield return null;
                    yield return new WaitForFixedUpdate();
                }
                else Log($"refit original {p.RefitPid} already gone");
            }

            // The craft, posed with its editor floor on the site frame. This follows Extraplanetary Launchpads' build-and-launch
            // (ELBuildControl.BuildAndLaunchCraft / CaptureCraft): the root is posed and given an orbit driver with the site's
            // orbit before stock ship assembly; on the ground the vessel is left to KSP (LANDED, idle orbit driver, it unpacks by
            // itself); in orbit it is re-posed and its orbit set from the site's each frame, held packed, until every part has
            // started, then it goes off rails once.
            var ship = new ShipConstruct();
            if (!ship.LoadShip(p.Craft)) { Fail(p, "the craft did not load"); yield break; }
            ship.shipName = p.ShipName;
            if (!p.Landed || DevStripClamps)
            {
                // Launch clamps at an orbital site are discarded, as stock does for a craft that starts in orbit (Making History,
                // EditorLogic.MissionCheckLaunchClamps): a clamp off the ground anchors to space when the craft unpacks and
                // tears it apart (Kerbal X at the dock: ~25 joints broken at force 0).
                var drop = ClampSubtrees(ship.parts);
                foreach (var q in drop.Where(q => q.parent != null && !drop.Contains(q.parent)).ToList())
                {
                    q.parent.children.Remove(q);
                    foreach (var n in q.parent.attachNodes) if (n.attachedPart == q) n.attachedPart = null;
                    if (q.parent.srfAttachNode != null && q.parent.srfAttachNode.attachedPart == q) q.parent.srfAttachNode.attachedPart = null;
                }
                foreach (var q in drop) { ship.parts.Remove(q); Object.Destroy(q.gameObject); }
                if (drop.Count > 0)
                {
                    Log($"{drop.Count} launch clamp part(s) left out (orbital site)");
                    ScreenMessages.PostScreenMessage(Loc.T("#KSPShipyard_SiteLaunchClamps", p.SiteDisplay, drop.Count), 8f, ScreenMessageStyle.UPPER_CENTER);
                }
            }
            ModuleBuildPad.AreaFrameOf(sitePart, p.AreaOffset, out var fp, out var fr);
            float lowest = float.MaxValue;
            foreach (var q in ship.parts)
                foreach (var c in q.GetComponentsInChildren<Collider>())
                {
                    if (!c.enabled || c.isTrigger || c.gameObject.layer == 21) continue;
                    lowest = Mathf.Min(lowest, c.bounds.min.y);
                }
            // The editor pose through the one design-to-site mapping (DesignToSitePart), so the craft stands where the player
            // saw it in the editor and where its scaffold stood.
            float lift = p.Landed ? GroundClearance : 0;
            var root = ship.parts[0].localRoot;
            float editorRootY = root.transform.position.y;
            var design = DesignToSitePart(sitePart, p.AreaOffset, p.FloorY, p.LowestY, p.Landed);
            DesignRootLocal = design.MultiplyPoint3x4(root.transform.position);
            Log($"design root in site-part frame {DesignRootLocal:F2} (lowest {p.LowestY:F2}, floor {p.FloorY:F2})");
            var rootLocal = new Pose(design.MultiplyPoint3x4(root.transform.position), design.rotation * root.transform.rotation);   // in the site part's space
            Vector3 RootPos() => sitePart.transform.TransformPoint(rootLocal.position);
            Quaternion RootRot() => sitePart.transform.rotation * rootLocal.rotation;
            root.transform.SetPositionAndRotation(RootPos(), RootRot());   // the other parts are its children until assembly
            if (p.Landed)
            {
                // The ground under the craft: the frame plane, the site's own colliders (deck, rim) and the terrain, straight
                // beneath sample points of every craft collider. The craft is only raised out of anything above its bottom.
                Physics.SyncTransforms();
                var up = (sitePart.transform.rotation * fr) * Vector3.up;
                var fpw = sitePart.transform.TransformPoint(fp);
                bool clamped = ship.parts.Any(q => q.FindModuleImplementing<LaunchClamp>() != null);
                float minGap = float.MaxValue;
                foreach (var q in ship.parts)
                    foreach (var c in q.GetComponentsInChildren<Collider>())
                    {
                        if (!c.enabled || c.isTrigger || c.gameObject.layer == 21) continue;
                        var b = c.bounds;
                        float bottom = Vector3.Dot(b.center - fpw, up) - Vector3.Dot(b.extents, new Vector3(Mathf.Abs(up.x), Mathf.Abs(up.y), Mathf.Abs(up.z)));
                        for (int i = 0; i < 5; i++)
                        {
                            var pt = b.center + (i == 0 ? Vector3.zero : Vector3.ProjectOnPlane(new Vector3((i & 1) * 2 - 1, 0, (i & 2) - 1), up).normalized * b.extents.magnitude * 0.5f);
                            float ground = 0;
                            foreach (var h in Physics.RaycastAll(pt + up * 100f, -up, 200f, ~0, QueryTriggerInteraction.Ignore))
                            {
                                var hp = FlightGlobals.GetPartUpwardsCached(h.collider.gameObject);
                                bool terrain = hp == null && h.collider.gameObject.layer == 15;
                                if (!terrain && (hp == null || hp.vessel != site)) continue;
                                if (Vector3.Dot(h.point - b.center, up) > 0) continue;   // above this collider's centre: not ground under it
                                ground = Mathf.Max(ground, Vector3.Dot(h.point - fpw, up));
                            }
                            minGap = Mathf.Min(minGap, bottom - ground);
                        }
                    }
                // Raise only: DesignToSitePart already floored the craft (lowest collider on the frame plane, as stock does
                // and as the scaffold stands); this only lifts it out of site colliders or terrain above that plane.
                float shift = minGap == float.MaxValue ? 0 : Mathf.Max(0, GroundClearance - minGap);
                if (shift != 0) { rootLocal.position += fr * Vector3.up * shift; root.transform.SetPositionAndRotation(RootPos(), RootRot()); }
                Log($"raised {shift:F2} m out of the ground under the craft (lowest gap {minGap:F2} m{(clamped ? ", clamped" : "")})");
            }
            var od = root.gameObject.GetComponent<OrbitDriver>() ?? root.gameObject.AddComponent<OrbitDriver>();
            od.orbit = new Orbit(site.orbit);
            {
                float launchAbove = Vector3.Dot(RootPos() - sitePart.transform.TransformPoint(fp), (sitePart.transform.rotation * fr) * Vector3.up);
                float launchFloor = launchAbove - (editorRootY - (p.Landed && !float.IsNaN(p.LowestY) ? p.LowestY : p.FloorY)) - lift;   // 0 = the launch floor is the editor floor
                Log($"floors: editor floor y {p.FloorY:F2}, root {editorRootY - p.FloorY:F2} m above it in the editor, {launchAbove:F2} m above the site frame at launch (clearance {lift:F2}); launch floor - editor floor {launchFloor:F2} m{(Mathf.Abs(launchFloor) < 0.01f ? " (match)" : " (MISMATCH)")}");
            }
            Log($"'{p.ShipName}': area offset {p.AreaOffset:F2}, root at {RootPos()}");
            Log($"'{p.ShipName}': {ship.parts.Count} part(s), lowest {lowest:F2} floor {p.FloorY:F2} lift {lift:F2}; frame at {sitePart.transform.TransformPoint(fp)} up {(sitePart.transform.rotation * fr) * Vector3.up}");

            // On the ground the site stays the active vessel until the craft has unpacked: switching at once repacks the site,
            // and as it unpacks again stock's ground-contact search lifts it into the craft (seen at the Minimus pad).
            assemble.Invoke(null, new object[] { ship, "", "", sitePart.flagURL ?? HighLogic.CurrentGame.flagURL, HighLogic.CurrentGame, new VesselCrewManifest(),
                true, !p.Landed, p.Landed, false, null, false, false });   // isLanded only on the ground (in orbit it broke joints)
            var nv = root.GetComponent<Vessel>();
            od.vessel = nv;
            Watch(nv, site);
            IgnoreSite(nv, site);
            {
                var bodyUp = (nv.rootPart.transform.position - site.mainBody.position).normalized;
                Log($"root up {nv.rootPart.transform.up} body up {(Vector3)bodyUp} angle {Vector3.Angle(nv.rootPart.transform.up, bodyUp):F1}; frame up angle {Vector3.Angle((sitePart.transform.rotation * fr) * Vector3.up, bodyUp):F1}; root {Vector3.Dot(nv.rootPart.transform.position - sitePart.transform.TransformPoint(fp), (sitePart.transform.rotation * fr) * Vector3.up):F2} m above the frame; site collider top {SiteTop(site, (sitePart.transform.rotation * fr) * Vector3.up, sitePart.transform.TransformPoint(fp)):F2} m");
            }
            if (!p.Landed) FlightGlobals.ForceSetActiveVessel(nv);
            void SetCraftOrbit(OrbitDriver.UpdateMode mode)
            {
                nv.orbitDriver.SetOrbitMode(mode);
                // The orbit driver places the root at the orbit position minus localCoM. A new packed vessel has no localCoM
                // yet (zero until its rigidbodies run), so the first off-rails update moved the craft by its whole CoM
                // offset (Kerbal X: 9.9 m off its scaffold). The CoM from the parts' masses, as VesselPrecalculate takes it.
                double ms = 0; Vector3d sum = Vector3d.zero;
                foreach (var q in nv.parts)
                {
                    double pm = q.mass + q.GetResourceMass();
                    if (pm <= 0) continue;
                    sum += (Vector3d)q.partTransform.TransformPoint(q.CoMOffset) * pm; ms += pm;
                }
                if (ms > 0) nv.localCoM = nv.vesselTransform.InverseTransformPoint(sum / ms);
                var off = (Vector3d)(nv.rootPart.partTransform.TransformPoint(nv.localCoM) - site.rootPart.partTransform.TransformPoint(site.localCoM));
                nv.orbit.UpdateFromStateVectors(site.orbit.pos + off.xzy, site.orbit.vel, site.orbit.referenceBody, Planetarium.GetUniversalTime());
            }
            SetCraftOrbit(OrbitDriver.UpdateMode.IDLE);
            if (p.Landed)
            {
                bool loaded = nv.loaded, packed = nv.packed;
                nv.loaded = true; nv.packed = false;
                nv.situation = Vessel.Situations.LANDED;
                nv.GetHeightFromTerrain(false);
                nv.loaded = loaded; nv.packed = packed;
                KSP.UI.Screens.StageManager.BeginFlight();
                for (float t3 = Time.realtimeSinceStartup; (nv.packed || nv.parts.Any(q => !q.started)) && Time.realtimeSinceStartup - t3 < 20; ) yield return null;
                for (float t4 = Time.realtimeSinceStartup; Time.realtimeSinceStartup - t4 < 2; ) yield return new WaitForFixedUpdate();
                Log($"unpacked on the ground: {nv.situation}, site {(site.packed ? "packed" : "unpacked")}; switching to the craft");
                FlightGlobals.ForceSetActiveVessel(nv);
            }
            else
            {
                nv.Landed = nv.Splashed = false;
                KSP.UI.Screens.StageManager.BeginFlight();
                FlightGlobals.overrideOrbit = true;
                try
                {
                    for (float t2 = Time.realtimeSinceStartup; Time.realtimeSinceStartup - t2 < 20; )
                    {
                        // The cause of the dock's broken joints (force 0): KSP unpacked the craft while this loop still
                        // teleported every part each frame (HoldVesselUnpack did not hold it). Never re-pose unpacked parts.
                        if (!nv.packed) { Log($"unpacked by KSP during the re-pose at t+{Time.time - WatchStart:F2}; re-pose stopped"); break; }
                        bool started = nv.parts.All(q => q.started);
                        nv.SetRotation(RootRot(), true);
                        nv.SetPosition(RootPos(), true);
                        SetCraftOrbit(OrbitDriver.UpdateMode.UPDATE);
                        if (started) break;
                        OrbitPhysicsManager.HoldVesselUnpack(2);
                        yield return null;
                    }
                }
                finally { FlightGlobals.overrideOrbit = false; }
                if (nv.packed) SetCraftOrbit(OrbitDriver.UpdateMode.UPDATE);
                nv.situation = Vessel.Situations.ORBITING;
                // Off rails once, then the parts take the site's velocity in the physics frame: stock unpacking an assembled
                // craft gives it the body-fixed (prelaunch) velocity, which in orbit is a few km/s off.
                // G-forces ignored from before the parts get rigidbodies, and the site's velocity given in the same step as
                // off rails: a velocity jump one step later counted as a huge acceleration and broke joints (force 0) and
                // exploded parts.
                nv.IgnoreGForces(240);
                if (!nv.packed)
                {
                    foreach (var q in nv.parts) if (q.Rigidbody != null) { MatchSite(q, site); }
                }
                for (float t3 = Time.realtimeSinceStartup; nv.packed && Time.realtimeSinceStartup - t3 < 5; )
                {
                    nv.GoOffRails();
                    if (!nv.packed)
                    {
                        int rb = 0; foreach (var q in nv.parts) if (q.Rigidbody != null) { MatchSite(q, site); rb++; }
                        Log($"off rails at t+{Time.time - WatchStart:F2}: site velocity set on {rb}/{nv.parts.Count} rigidbodies in the same step");
                        break;
                    }
                    yield return new WaitForFixedUpdate();
                }
                // Keep the craft locked to the site's motion for the first seconds: a one-step velocity kick (about one physics
                // step of gravity, 0.062 m/s) arrived after the earlier 5-step match, as the new vessel's integration started,
                // and drifted the craft ~0.5 m off its scaffold in 8 s. Each kick seen is logged.
                int kicks = 0; float maxKick = 0;
                for (float t5 = Time.time; Time.time - t5 < 3f && nv != null && site != null; )
                {
                    var srb = site.rootPart?.Rigidbody; var rrb = nv.rootPart?.Rigidbody;
                    if (srb != null && rrb != null)
                    {
                        float rel = (rrb.velocity - srb.GetPointVelocity(rrb.worldCenterOfMass)).magnitude;
                        if (rel > 0.005f) { kicks++; maxKick = Mathf.Max(maxKick, rel); if (kicks <= 6) Log($"match: {rel:F3} m/s relative at t+{Time.time - WatchStart:F2} (fi {(nv.GetComponent<FlightIntegrator>()?.enabled == true ? "on" : "off")}); re-matched"); }
                    }
                    foreach (var q in nv.parts) if (q.Rigidbody != null) { MatchSite(q, site); }
                    yield return new WaitForFixedUpdate();
                }
                Log($"match: {kicks} kick(s) over 3 s, max {maxKick:F3} m/s");
                Log($"off rails: packed {nv.packed}, {nv.situation}, relative {(nv.obt_velocity - site.obt_velocity).magnitude:F3} m/s");
            }
            if (nv.parts.Any(q => q == null || !q.started)) { Fail(p, "the new parts did not start"); yield break; }
            yield return new WaitForFixedUpdate();
            Spawned = nv; SpawnedAt = Time.time;
            Log($"spawned '{nv.vesselName}' ({nv.parts.Count} parts) {(nv.packed ? "packed" : "unpacked")} {nv.situation}, {(nv.transform.position - site.transform.position).magnitude:F1} m from the site, relative {(nv.obt_velocity - site.obt_velocity).magnitude:F3} m/s; site '{site.vesselName}' {site.situation}");

            yield return new WaitForSeconds(1);
            int own = 0;
            foreach (var s in p.OwnSeats)
            {
                var c = HighLogic.CurrentGame.CrewRoster[s.Name];
                var target = nv.parts.FirstOrDefault(q => q != null && q.craftID == s.CraftId);
                if (c == null || target == null) { Log($"{s.Name}: own crew not seated (kerbal or part {s.CraftId} missing)"); continue; }
                if (FlightGlobals.Vessels.Any(v => v != null && v.GetVesselCrew().Contains(c))) { Log($"{s.Name}: already aboard another vessel"); continue; }
                bool ok = s.Index >= 0 && s.Index < target.CrewCapacity && target.protoModuleCrew.All(x => x.seatIdx != s.Index) ? target.AddCrewmemberAt(c, s.Index) : target.AddCrewmember(c);
                if (ok) { c.rosterStatus = ProtoCrewMember.RosterStatus.Assigned; own++; Log($"{s.Name} (refit vessel's own crew) seated in {target.partInfo.title} seat {c.seatIdx}"); }
                else Log($"{s.Name}: no free seat in {target.partInfo.title}");
            }
            // A held refit original's crew not in the seat plan: any free seat (they stay with their rebuilt vessel).
            var heldCrew = p.Job?.SiteData?.GetNode("HELD_ORIGINAL")?.GetNodes("PART").SelectMany(pn => pn.GetValues("crew")).ToList() ?? new List<string>();
            foreach (var name in heldCrew)
            {
                var c = HighLogic.CurrentGame.CrewRoster[name];
                if (c == null || FlightGlobals.Vessels.Any(v => v != null && v.GetVesselCrew().Contains(c))) continue;
                var target = nv.parts.FirstOrDefault(q => q != null && q.protoModuleCrew.Count < q.CrewCapacity);
                if (target == null) { Log($"{name}: no free seat for the held crew; back to the roster"); c.rosterStatus = ProtoCrewMember.RosterStatus.Available; continue; }
                if (target.AddCrewmember(c)) { c.rosterStatus = ProtoCrewMember.RosterStatus.Assigned; own++; Log($"{name} (held with the refit original) seated in {target.partInfo.title} seat {c.seatIdx}"); }
            }
            if (own > 0) { Vessel.CrewWasModified(nv); nv.DespawnCrew(); yield return null; nv.SpawnCrew(); }
            int moved = DesignCrew.MoveIn(p.Seats, site, nv.parts, p.ShipName);
            if (moved > 0) { Vessel.CrewWasModified(nv); nv.DespawnCrew(); yield return null; nv.SpawnCrew(); }
            Log($"crew moved from '{site.vesselName}': {moved} ({string.Join(", ", nv.GetVesselCrew().Select(c => c.name).ToArray())}); site keeps {string.Join(", ", site.GetVesselCrew().Select(c => c.name).ToArray())}");
            ScreenMessages.PostScreenMessage(p.Job != null ? Loc.T("#KSPShipyard_Complete", p.ShipName) : taken == null || taken.Count == 0 ? Loc.T("#KSPShipyard_SiteLaunchFree", p.SiteDisplay) : Loc.T("#KSPShipyard_SiteLaunchCharged", p.SiteDisplay, Amounts(taken)), 6f, ScreenMessageStyle.UPPER_CENTER);
        }

        public static bool DevStripClamps;

        /// <summary>The launch clamps of a craft and every part attached below them (stock removes a clamp with its children).
        /// The root is never dropped.</summary>
        public static HashSet<Part> ClampSubtrees(List<Part> parts)
        {
            var drop = new HashSet<Part>();
            void Add(Part q) { if (q == null || q.parent == null || !drop.Add(q)) return; foreach (var c in q.children) Add(c); }
            foreach (var q in parts) if (q.FindModuleImplementing<LaunchClamp>() != null) Add(q);
            return drop;
        }

        /// <summary>Craft colliders that overlap (or touch) the site's ignore each other, as ShipyardSpawner.IgnoreOverlaps does
        /// within one vessel: a craft built in the site's frame may sit in its colliders at the spawn.</summary>
        private static void IgnoreSite(Vessel nv, Vessel site)
        {
            Physics.SyncTransforms();
            var siteCols = site.parts.SelectMany(q => q.GetComponentsInChildren<Collider>()).Where(c => c.enabled && !c.isTrigger).ToList();
            int n = 0; var names = new HashSet<string>();
            foreach (var q in nv.parts) foreach (var c in q.GetComponentsInChildren<Collider>())
            {
                if (!c.enabled || c.isTrigger) continue;
                var b = c.bounds; b.Expand(0.1f);
                foreach (var o in siteCols)
                    if (b.Intersects(o.bounds) && !Physics.GetIgnoreCollision(c, o)) { Physics.IgnoreCollision(c, o, true); n++; if (names.Count < 8) names.Add(q.partInfo.name + " x " + FlightGlobals.GetPartUpwardsCached(o.gameObject)?.partInfo?.name); }
            }
            Log($"collision ignores with the site: {n} overlapping pair(s){(names.Count > 0 ? ": " + string.Join("; ", names.ToArray()) : "")}");
        }

        private static float SiteTop(Vessel site, Vector3 up, Vector3 origin)
        {
            float top = float.MinValue;
            foreach (var q in site.parts) foreach (var c in q.GetComponentsInChildren<Collider>())
                if (c.enabled && !c.isTrigger) { var b = c.bounds; for (int i = 0; i < 8; i++) { var v = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1)); top = Mathf.Max(top, Vector3.Dot(v - origin, up)); } }
            return top;
        }

        /// <summary>Logs the first part deaths, joint breaks and collisions of the new craft (where it comes apart).</summary>
        private static float WatchStart;
        private static void Watch(Vessel nv, Vessel site)
        {
            int n = 0; float t0 = WatchStart = Time.time;
            var craft = new HashSet<Part>(nv.parts);
            bool leaving = false; EventData<GameScenes>.OnEvent scene = null;
            scene = g => { leaving = true; GameEvents.onGameSceneLoadRequested.Remove(scene); };
            GameEvents.onGameSceneLoadRequested.Add(scene);
            foreach (var q in nv.parts) foreach (var m in q.Modules.OfType<ModuleWheels.ModuleWheelDeployment>())
                Log($"dev: leg {q.partInfo.name}: deploy state {m.stateString}, position {m.position:F2}, autostrut {q.autoStrutMode}");
            EventData<Part>.OnEvent die = null; EventData<PartJoint, float>.OnEvent brk = null; EventData<EventReport>.OnEvent col = null;
            void Done() { GameEvents.onPartDie.Remove(die); GameEvents.onPartJointBreak.Remove(brk); GameEvents.onCollision.Remove(col); GameEvents.onCrash.Remove(col); GameEvents.onOverheat.Remove(col); }
            bool Count() { if (++n > 25 || Time.time - t0 > 30) { Done(); return false; } return true; }
            die = q => { if (craft.Contains(q) && Count()) Log($"dev: t+{Time.time - t0:F2} part died {q.partInfo?.name} ({q.vessel?.vesselName})"); };
            // PartJoint.DestroyJoint fires onPartJointBreak with force 0 for joints that are only released, not broken: the
            // autostruts KSP rebuilds when the craft goes off rails (a leg to the heaviest part / grandparent) and every joint
            // as the scene unloads. Those are not breaks: only a part's own attach joint that leaves its part attached is.
            brk = (j, f) =>
            {
                if (j == null || !(craft.Contains(j.Child) || craft.Contains(j.Parent)) || leaving) return;
                bool attach = j.Child != null && j.Child.attachJoint == j;
                if (Count()) Log(attach ? $"dev: t+{Time.time - t0:F2} joint broke {j.Child?.partInfo?.name} - {j.Parent?.partInfo?.name} force {f:F0}"
                                        : $"dev: t+{Time.time - t0:F2} autostrut released {j.Child?.partInfo?.name} - {j.Parent?.partInfo?.name} (not a break)");
            };
            col = r => { if (r != null && r.origin != null && craft.Contains(r.origin) && Count()) Log($"dev: t+{Time.time - t0:F2} {r.eventType} {r.origin.partInfo?.name} with {r.other} {r.msg}"); };
            GameEvents.onPartDie.Add(die); GameEvents.onPartJointBreak.Add(brk); GameEvents.onCollision.Add(col); GameEvents.onCrash.Add(col); GameEvents.onOverheat.Add(col);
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

    [HarmonyPatch(typeof(FlightDriver), "Start")]
    internal static class FlightDriverStartSiteReverts
    {
        private static void Postfix() => CraftSiteLaunch.AfterFlightDriverStart();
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
