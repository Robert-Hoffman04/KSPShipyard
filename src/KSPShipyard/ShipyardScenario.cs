using KSPShipyard.Geometry;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace KSPShipyard
{
    public enum JobState { Pending, Running, Ready }

    /// <summary>A committed design (PLAN §5, §9). M4b stores the job at Begin and charges it; progress, cancel and spawning come in M5+.</summary>
    public sealed class ShipyardJob
    {
        public string Id = System.Guid.NewGuid().ToString("N");
        public JobState State = JobState.Pending;
        public uint VesselPersistentId;
        public uint PortPartPersistentId;
        public string PortNodeId = "";
        public string ShipName = "";
        public ConfigNode Design;
        /// <summary>Resources the job needs (materials plus contained resources), as estimated at Begin.</summary>
        public Dictionary<string, double> Cost = new Dictionary<string, double>();
        /// <summary>Exactly what was taken from the construction craft (PLAN §9.2); empty while Pending.</summary>
        public Dictionary<string, double> Ledger = new Dictionary<string, double>();
        /// <summary>Ingredient parts the job needs, by part name (PLAN §9.4).</summary>
        public Dictionary<string, int> CostParts = new Dictionary<string, int>();
        /// <summary>Exactly the ingredient parts taken from the construction craft's containers; empty while Pending.</summary>
        public List<TakenPart> LedgerParts = new List<TakenPart>();
        /// <summary>Resources a part's own cost named: charged and refunded even if hidden or ignored otherwise.</summary>
        public HashSet<string> PartCostResources = new HashSet<string>();
        public double WorkRequired;
        public double WorkDone;
        public double DryMass;
        public int PartCount;
        public double CreatedUT;
        public double LastUT;
        /// <summary>Work-hours per hour at the last progress step (not saved; recomputed from the crew).</summary>
        public double Rate;
        public int Engineers;
        /// <summary>Consecutive progress steps that could not find the build port anywhere.</summary>
        internal int Missing;
        /// <summary>PLAN §10 step 8: the spawn was held (a part below the terrain, or the placement failed); retried the next time
        /// the construction craft loads (not saved).</summary>
        public bool Held;
        /// <summary>Since when (unscaled time) the construction craft has been loaded and unpacked, for the Ready-on-load spawn.</summary>
        internal float UnpackedSince = -1;
        internal string LastWhy;
        /// <summary>Refit (PLAN §14): the job rebuilds a ship that was docked to the port; <see cref="Original"/> is that ship
        /// as a design (stored at Begin), put back on the port by Cancel.</summary>
        public bool Refit;
        public ConfigNode Original;
        public string OriginalName = "";
        /// <summary>Refit: what the removed parts give back (netted against the charge), and what was really returned.</summary>
        public Dictionary<string, double> Refund = new Dictionary<string, double>();
        public Dictionary<string, int> RefundParts = new Dictionary<string, int>();
        public Dictionary<string, double> Refunded = new Dictionary<string, double>();
        public Dictionary<string, int> RefundedParts = new Dictionary<string, int>();
        /// <summary>The cancelled refit's original ship, waiting to be put back on the port (a Ready job placing <see cref="Design"/>).</summary>
        public bool Restoring;
        /// <summary>PLAN §20.1: a craft-site launch waiting for its construction time (Design is the craft, no proxy root;
        /// PortPartPersistentId is the site part). <see cref="SiteData"/> holds the launch's site, floor and seats.</summary>
        public bool SiteJob;
        public ConfigNode SiteData;

        public double Fraction => JobRules.Fraction(WorkDone, WorkRequired);

        private static string F(double d) => d.ToString("R", CultureInfo.InvariantCulture);
        private static double D(string s, double def = 0) =>
            s != null && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : def;

        public void Save(ConfigNode n)
        {
            n.AddValue("id", Id);
            n.AddValue("state", State.ToString());
            n.AddValue("vesselPersistentId", VesselPersistentId);
            n.AddValue("portPartPersistentId", PortPartPersistentId);
            n.AddValue("portNodeId", PortNodeId);
            n.AddValue("shipName", ShipName);
            n.AddValue("workRequired", F(WorkRequired));
            n.AddValue("workDone", F(WorkDone));
            n.AddValue("dryMass", F(DryMass));
            n.AddValue("partCount", PartCount);
            n.AddValue("createdUT", F(CreatedUT));
            n.AddValue("lastUT", F(LastUT));
            var cost = n.AddNode("COST");
            foreach (var kv in Cost) cost.AddValue(kv.Key, F(kv.Value));
            var ledger = n.AddNode("LEDGER");
            foreach (var kv in Ledger) ledger.AddValue(kv.Key, F(kv.Value));
            foreach (var r in PartCostResources) n.AddValue("partCostResource", r);
            if (CostParts.Count > 0)
            {
                var cp = n.AddNode("COST_PARTS");
                foreach (var kv in CostParts) cp.AddValue(kv.Key, kv.Value);
            }
            foreach (var t in LedgerParts) t.Save(n.AddNode("LEDGER_PART"));
            if (Refit || Restoring || Refunded.Count + RefundedParts.Count > 0)
            {
                var r = n.AddNode("REFIT");
                r.AddValue("refit", Refit);
                r.AddValue("restoring", Restoring);
                r.AddValue("originalName", OriginalName);
                void Dict(string name, IEnumerable<KeyValuePair<string, double>> d) { var x = r.AddNode(name); foreach (var kv in d) x.AddValue(kv.Key, F(kv.Value)); }
                void Ints(string name, IEnumerable<KeyValuePair<string, int>> d) { var x = r.AddNode(name); foreach (var kv in d) x.AddValue(kv.Key, kv.Value); }
                Dict("REFUND", Refund); Dict("REFUNDED", Refunded); Ints("REFUND_PARTS", RefundParts); Ints("REFUNDED_PARTS", RefundedParts);
                if (Original != null) Original.CopyTo(r.AddNode("ORIGINAL"));
            }
            if (SiteJob && SiteData != null) SiteData.CopyTo(n.AddNode("SITE_LAUNCH"));
            if (Design != null)
            {
                var d = n.AddNode("DESIGN");
                Design.CopyTo(d);
            }
        }

        public static ShipyardJob Load(ConfigNode n)
        {
            var j = new ShipyardJob { Id = n.GetValue("id") ?? System.Guid.NewGuid().ToString("N") };
            System.Enum.TryParse(n.GetValue("state") ?? "Pending", out j.State);
            uint.TryParse(n.GetValue("vesselPersistentId"), out j.VesselPersistentId);
            uint.TryParse(n.GetValue("portPartPersistentId"), out j.PortPartPersistentId);
            j.PortNodeId = n.GetValue("portNodeId") ?? "";
            j.ShipName = n.GetValue("shipName") ?? "";
            j.WorkRequired = D(n.GetValue("workRequired"));
            j.WorkDone = D(n.GetValue("workDone"));
            j.DryMass = D(n.GetValue("dryMass"));
            int.TryParse(n.GetValue("partCount"), out j.PartCount);
            j.CreatedUT = D(n.GetValue("createdUT"));
            j.LastUT = D(n.GetValue("lastUT"));
            var cost = n.GetNode("COST");
            if (cost != null) foreach (ConfigNode.Value v in cost.values) j.Cost[v.name] = D(v.value);
            var ledger = n.GetNode("LEDGER");
            if (ledger != null) foreach (ConfigNode.Value v in ledger.values) j.Ledger[v.name] = D(v.value);
            foreach (var r in n.GetValues("partCostResource")) j.PartCostResources.Add(r);
            var cp = n.GetNode("COST_PARTS");
            if (cp != null) foreach (ConfigNode.Value v in cp.values) if (int.TryParse(v.value, out int count) && count > 0) j.CostParts[v.name] = count;
            foreach (var t in n.GetNodes("LEDGER_PART").Select(TakenPart.Load)) if (t.Quantity > 0) j.LedgerParts.Add(t);
            j.Design = n.GetNode("DESIGN");
            j.SiteData = n.GetNode("SITE_LAUNCH");
            j.SiteJob = j.SiteData != null;
            var rf = n.GetNode("REFIT");
            if (rf != null)
            {
                bool.TryParse(rf.GetValue("refit"), out j.Refit);
                bool.TryParse(rf.GetValue("restoring"), out j.Restoring);
                j.OriginalName = rf.GetValue("originalName") ?? "";
                void Dict(string name, Dictionary<string, double> d) { var x = rf.GetNode(name); if (x != null) foreach (ConfigNode.Value v in x.values) d[v.name] = D(v.value); }
                void Ints(string name, Dictionary<string, int> d) { var x = rf.GetNode(name); if (x != null) foreach (ConfigNode.Value v in x.values) if (int.TryParse(v.value, out int k)) d[v.name] = k; }
                Dict("REFUND", j.Refund); Dict("REFUNDED", j.Refunded); Ints("REFUND_PARTS", j.RefundParts); Ints("REFUNDED_PARTS", j.RefundedParts);
                j.Original = rf.GetNode("ORIGINAL");
            }
            return j;
        }

        public string Describe() =>
            $"job {Id} {State} '{ShipName}' vessel {VesselPersistentId} port {PortPartPersistentId} parts {PartCount} dry {DryMass:F3} t "
            + $"work {WorkRequired:F1} h cost [{string.Join(", ", Cost.Select(kv => kv.Key + " " + kv.Value.ToString("F2", CultureInfo.InvariantCulture)))}] "
            + $"ledger [{string.Join(", ", Ledger.Select(kv => kv.Key + " " + kv.Value.ToString("F2", CultureInfo.InvariantCulture)))}] "
            + (CostParts.Count > 0 ? $"parts [{ShipyardScenario.FormatParts(CostParts)}] taken [{ShipyardScenario.FormatParts(ShipyardScenario.CountParts(LedgerParts))}] " : "")
            + $"design {(Design != null ? Design.GetNodes("PART").Length + " parts" : "none")}"
            + (Refit ? $" refit of '{OriginalName}' (original {(Original != null ? Original.GetNodes("PART").Length : 0)} part nodes) refund [{string.Join(", ", Refund.Select(kv => kv.Key + " " + kv.Value.ToString("F2", CultureInfo.InvariantCulture)))}] refunded [{string.Join(", ", Refunded.Select(kv => kv.Key + " " + kv.Value.ToString("F2", CultureInfo.InvariantCulture)))}]" : "")
            + (Restoring ? " (putting the original back)" : "");
    }

    /// <summary>Persistent shipyard state: jobs, plus a mirror of the active construction context (PLAN §5).</summary>
    [KSPScenario(ScenarioCreationOptions.AddToAllGames, GameScenes.FLIGHT, GameScenes.EDITOR, GameScenes.TRACKSTATION, GameScenes.SPACECENTER)]
    public class ShipyardScenario : ScenarioModule
    {
        public static ShipyardScenario Instance { get; private set; }

        public readonly List<ShipyardJob> Jobs = new List<ShipyardJob>();

        /// <summary>The context stored in the save, if any (informational: the static context is what drives the editor).</summary>
        public ConstructionContext SavedContext { get; private set; }

        public override void OnAwake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        public ShipyardJob JobForPort(uint portPartPersistentId) =>
            Jobs.FirstOrDefault(j => j.PortPartPersistentId == portPartPersistentId);

        public void AddJob(ShipyardJob job)
        {
            Jobs.Add(job);
            Debug.Log($"[{ShipyardVersion.Name}] added {job.Describe()}");
        }

        /// <summary>
        /// Charges a Pending job (PLAN §9.2): everything at once, vessel-wide, all or nothing. If anything is short the job is
        /// discarded with a message; otherwise it becomes Running and its ledger records exactly what was taken.
        /// </summary>
        public bool Charge(ShipyardJob job)
        {
            var v = FlightGlobals.Vessels.FirstOrDefault(x => x != null && x.loaded && x.persistentId == job.VesselPersistentId);
            if (v == null) { Debug.LogWarning($"[{ShipyardVersion.Name}] charge: construction vessel {job.VesselPersistentId} not loaded; job stays Pending"); return false; }
            var have = new Dictionary<string, double>();
            foreach (var p in v.parts) foreach (var r in p.Resources) { have.TryGetValue(r.resourceName, out double h); have[r.resourceName] = h + r.amount; }
            // A job saved before pseudo-resources were left out may still list them: they are never taken (or refunded).
            foreach (var k in job.Cost.Keys.Where(k => ShipyardConfig.Ignored(k) && !job.PartCostResources.Contains(k)).ToList())
            {
                Debug.Log($"[{ShipyardVersion.Name}] charge: '{k}' is not a construction material (hidden or ignored resource); not taken");
                job.Cost.Remove(k);
            }
            if (ShipyardCheats.NoBuildingRequirements)
            {
                // Cheat: the job starts without taking (or ledgering) anything; a cancel then refunds nothing.
                Debug.Log($"[{ShipyardVersion.Name}] charge: cheat 'No building requirements', nothing taken for {job.Describe()}");
                job.LedgerParts.Clear(); job.Ledger.Clear();
                job.State = JobState.Running;
                job.LastUT = Planetarium.GetUniversalTime();
                if (job.Refit) PayRefund(job, v);
                return true;
            }
            var shortBy = job.Cost.Where(kv => kv.Value > (have.TryGetValue(kv.Key, out double h) ? h : 0) + JobRules.AmountEpsilon).Select(kv => kv.Key).ToList();
            var haveParts = job.CostParts.Count > 0 ? CargoStore.Count(v) : new Dictionary<string, int>();
            var shortParts = job.CostParts.Where(kv => kv.Value > (haveParts.TryGetValue(kv.Key, out int n) ? n : 0)).Select(kv => kv.Key).ToList();
            // The parts first: nothing is taken unless every resource and every part is there.
            List<TakenPart> taken = null;
            if (shortBy.Count == 0 && shortParts.Count == 0)
            {
                taken = CargoStore.Take(v, job.CostParts);
                if (taken == null) shortParts.AddRange(job.CostParts.Keys);
            }
            if (taken == null)
            {
                if (job.Refit) { Restore(job, "charge failed"); job.Refit = false; }
                else Jobs.Remove(job);
                ScreenMessages.PostScreenMessage("<color=orange>" + Loc.T("#KSPShipyard_CancelledShort", string.Join(", ", shortBy.Select(ShipyardApp.ResName).Concat(shortParts.Select(PartCosts.PartTitle)).ToArray())) + "</color>", 8f, ScreenMessageStyle.UPPER_CENTER);
                Debug.LogWarning($"[{ShipyardVersion.Name}] charge failed (short of {string.Join(", ", shortBy.Concat(shortParts).ToArray())}); job discarded: {job.Describe()}");
                return false;
            }
            job.LedgerParts.Clear();
            job.LedgerParts.AddRange(taken);
            job.Ledger.Clear();
            foreach (var kv in job.Cost)
            {
                double left = kv.Value;
                foreach (var p in v.parts)
                {
                    if (left <= 0) break;
                    var r = p.Resources.Get(kv.Key);
                    if (r == null || r.amount <= 0) continue;
                    double take = System.Math.Min(r.amount, left);
                    r.amount -= take;
                    left -= take;
                }
                job.Ledger[kv.Key] = kv.Value - System.Math.Max(0, left);
            }
            job.State = JobState.Running;
            job.LastUT = Planetarium.GetUniversalTime();
            if (job.Refit) PayRefund(job, v);
            Debug.Log($"[{ShipyardVersion.Name}] charged: {job.Describe()}");
            ScreenMessages.PostScreenMessage(Loc.T("#KSPShipyard_Started", string.Join(", ", job.Ledger.Select(kv => ShipyardApp.ResName(kv.Key) + " " + kv.Value.ToString("F1", CultureInfo.InvariantCulture)).Concat(PartTexts(CountParts(job.LedgerParts))).ToArray())), 6f, ScreenMessageStyle.UPPER_CENTER);
            return true;
        }

        /// <summary>The design view was open when this game was saved (PLAN §3): flight re-freezes and reopens it after loading.</summary>
        public OpenDesign PendingReopen { get; set; }

        public sealed class OpenDesign
        {
            public uint VesselPersistentId, PortPartPersistentId;
            public bool Sph;
            public ConfigNode Design;
            /// <summary>A refit was open (PLAN §14): its state (RefitState.Save).</summary>
            public ConfigNode Refit;
        }

        /// <summary>Show the build-area outline in the design view (the Shipyard app's toggle); remembered in the save.</summary>
        public bool ShowAreaInEditor = true;

        public override void OnLoad(ConfigNode node)
        {
            Jobs.Clear();
            ShowAreaInEditor = !bool.TryParse(node.GetValue("showAreaInEditor"), out bool sa) || sa;
            nextStep = 0;
            var open = node.GetNode("OPEN_DESIGN");
            PendingReopen = null;
            if (open != null)
            {
                var o = new OpenDesign { Design = open.GetNode("DESIGN"), Refit = open.GetNode(RefitState.NodeName) };
                uint.TryParse(open.GetValue("vesselPersistentId"), out o.VesselPersistentId);
                uint.TryParse(open.GetValue("portPartPersistentId"), out o.PortPartPersistentId);
                bool.TryParse(open.GetValue("sph"), out o.Sph);
                if (HighLogic.LoadedSceneIsFlight) PendingReopen = o;
                Debug.Log($"[{ShipyardVersion.Name}] scenario: the design view was open when saved (port {o.PortPartPersistentId}, {(o.Design != null ? o.Design.GetNodes("PART").Length : 0)} part(s))"
                    + (HighLogic.LoadedSceneIsFlight ? "; reopening it" : "; not in flight, dropped"));
            }
            foreach (var n in node.GetNodes("JOB")) Jobs.Add(ShipyardJob.Load(n));
            Attached.Clear();
            foreach (var n in node.GetNodes("ATTACHED"))
                if (uint.TryParse(n.GetValue("root"), out uint r) && uint.TryParse(n.GetValue("port"), out uint pp)) Attached[r] = new KeyValuePair<string, uint>(n.GetValue("name") ?? "", pp);
            var c = node.GetNode(ConstructionContext.NodeName);
            SavedContext = c != null ? ConstructionContext.Load(c) : null;
            Debug.Log($"[{ShipyardVersion.Name}] scenario loaded in {HighLogic.LoadedScene}: {Jobs.Count} job(s)"
                + (SavedContext != null ? ", saved context for vessel " + SavedContext.VesselPersistentId : ""));
            foreach (var j in Jobs) Debug.Log($"[{ShipyardVersion.Name}]   {j.Describe()}");
        }

        public override void OnSave(ConfigNode node)
        {
            node.AddValue("showAreaInEditor", ShowAreaInEditor);
            foreach (var j in Jobs) j.Save(node.AddNode("JOB"));
            foreach (var kv in Attached) { var n = node.AddNode("ATTACHED"); n.AddValue("root", kv.Key); n.AddValue("name", kv.Value.Key); n.AddValue("port", kv.Value.Value); }
            var ctx = ConstructionContext.Current;
            if (ctx != null) ctx.Save(node.AddNode(ConstructionContext.NodeName));
            // Saving while the design view is open (PLAN §3): the design and an "open" flag.
            var s = DesignSession.Instance;
            if (EditorHost.Ready && s != null && s.Port != null)
            {
                var design = DesignSession.SaveDesign();
                var open = node.AddNode("OPEN_DESIGN");
                open.AddValue("vesselPersistentId", s.Port.vessel.persistentId);
                open.AddValue("portPartPersistentId", s.Port.part.persistentId);
                open.AddValue("sph", EditorHost.Facility == EditorFacility.SPH);
                if (design != null) design.CopyTo(open.AddNode("DESIGN"));
                if (s.Refit != null) s.Refit.Save(open.AddNode(RefitState.NodeName));
                Debug.Log($"[{ShipyardVersion.Name}] scenario: saved with the design view open ({(design != null ? design.GetNodes("PART").Length : 0)} part(s))");
            }
            else if (PendingReopen != null)
            {
                // Saved again before the reopen happened: keep the flag.
                var o = PendingReopen;
                var open = node.AddNode("OPEN_DESIGN");
                open.AddValue("vesselPersistentId", o.VesselPersistentId);
                open.AddValue("portPartPersistentId", o.PortPartPersistentId);
                open.AddValue("sph", o.Sph);
                if (o.Design != null) o.Design.CopyTo(open.AddNode("DESIGN"));
                if (o.Refit != null) o.Refit.CopyTo(open.AddNode(RefitState.NodeName));
            }
        }

        // ---------------------------------------------------------------- M5: progress, completion, cancel (PLAN §9.2, §9.3)

        private float nextStep;
        private const float StepSeconds = 1f;
        private float flightReadySince = -1;

        /// <summary>Messages and log lines for the dev driver (the last few).</summary>
        public static readonly List<string> Events = new List<string>();
        private static void Note(string s, bool screen = true, float secs = 6f)
        {
            Debug.Log($"[{ShipyardVersion.Name}] job: {s}");
            Events.Add(s);
            if (Events.Count > 50) Events.RemoveAt(0);
            if (screen) ScreenMessages.PostScreenMessage(s, secs, ScreenMessageStyle.UPPER_CENTER);
        }

        internal static void Notify(string s) => Note(s, true, 8f);

        private void Update()
        {
            RefitState.Watch();
            if (Jobs.Count == 0 || EditorHost.Hosting) return;
            if (Time.unscaledTime < nextStep) return;
            nextStep = Time.unscaledTime + StepSeconds;
            StepAll();
        }

        /// <summary>Where the job's build port is now: the vessel holding it (loaded or not), and its part if loaded.</summary>
        public static bool Locate(ShipyardJob job, out Vessel vessel, out Part part, out ProtoVessel proto)
        {
            vessel = null; part = null; proto = null;
            if (HighLogic.LoadedSceneIsFlight)
            {
                foreach (var v in FlightGlobals.Vessels)
                {
                    if (v == null) continue;
                    if (v.loaded)
                    {
                        foreach (var p in v.parts)
                            if (p != null && p.persistentId == job.PortPartPersistentId) { vessel = v; part = p; proto = v.protoVessel; return true; }
                    }
                    else if (v.protoVessel != null)
                        foreach (var pp in v.protoVessel.protoPartSnapshots)
                            if (pp.persistentId == job.PortPartPersistentId) { vessel = v; proto = v.protoVessel; return true; }
                }
                return false;
            }
            var fs = HighLogic.CurrentGame?.flightState;
            if (fs == null) return false;
            foreach (var pv in fs.protoVessels)
                foreach (var pp in pv.protoPartSnapshots)
                    if (pp.persistentId == job.PortPartPersistentId) { proto = pv; vessel = pv.vesselRef; return true; }
            return false;
        }

        /// <summary>Engineer levels aboard (PLAN §9.3): the loaded vessel's crew, or the ProtoVessel's while unloaded.</summary>
        public static List<int> EngineerLevels(Vessel v, ProtoVessel pv)
        {
            var levels = new List<int>();
            var crew = v != null && v.loaded ? v.GetVesselCrew() : pv?.GetVesselCrew();
            if (crew != null) foreach (var c in crew) if (c != null && ConstructionContext.IsEngineer(c)) levels.Add(c.experienceLevel);
            return levels;
        }

        /// <summary>Is this scene's vessel list trustworthy (so a missing port means the vessel is really gone)?</summary>
        private bool WorldReady()
        {
            if (HighLogic.LoadedSceneIsFlight)
            {
                if (!FlightGlobals.ready || FlightGlobals.ActiveVessel == null) { flightReadySince = -1; return false; }
                if (flightReadySince < 0) flightReadySince = Time.unscaledTime;
                return Time.unscaledTime - flightReadySince > 3f;
            }
            return HighLogic.LoadedScene == GameScenes.SPACECENTER || HighLogic.LoadedScene == GameScenes.TRACKSTATION;
        }

        /// <summary>One progress step for every job: charge Pending ones that are loaded, advance Running ones, drop lost ones.</summary>
        public void StepAll()
        {
            if (!WorldReady()) return;
            double ut = Planetarium.GetUniversalTime();
            foreach (var job in Jobs.ToList())
            {
                if (!Locate(job, out var v, out var part, out var pv))
                {
                    if (++job.Missing < 2) continue;
                    Jobs.Remove(job);
                    Note("<color=orange>" + Loc.T("#KSPShipyard_JobLost", job.ShipName) + "</color>", true, 8f);
                    Debug.LogWarning($"[{ShipyardVersion.Name}] job lost (port {job.PortPartPersistentId} not found): {job.Describe()}");
                    continue;
                }
                job.Missing = 0;
                if (v != null && v.persistentId != job.VesselPersistentId)
                {
                    Debug.Log($"[{ShipyardVersion.Name}] job {job.Id}: build port now on vessel {v.persistentId} ('{v.vesselName}')");
                    job.VesselPersistentId = v.persistentId;
                }
                if (job.State == JobState.Pending)
                {
                    if (part != null && !Charge(job)) continue;
                    continue;
                }
                if (job.State == JobState.Ready) { job.LastUT = ut; ReadyStep(job, v, part); continue; }
                if (job.State != JobState.Running) { job.LastUT = ut; continue; }
                var levels = EngineerLevels(v, pv);
                job.Engineers = levels.Count;
                job.Rate = JobRules.Rate(ShipyardConfig.Settings, levels);
                // Cheat: no engineers needed; an unstaffed job works at one level-0 engineer's rate.
                if (job.Rate <= 0 && ShipyardCheats.NoBuildingRequirements) job.Rate = JobRules.Rate(ShipyardConfig.Settings, new[] { 0 });
                bool complete = JobRules.Step(ref job.WorkDone, job.WorkRequired, job.Rate, job.LastUT, ut);
                if (ut > job.LastUT) job.LastUT = ut;
                if (complete) Complete(job, v);
            }
        }

        /// <summary>PLAN §9.3: Ready. With the craft loaded, time warp stops and the craft is placed on the port (§10).</summary>
        private void Complete(ShipyardJob job, Vessel v)
        {
            job.State = JobState.Ready;
            job.WorkDone = job.WorkRequired;
            bool warped = TimeWarp.CurrentRateIndex > 0 || (v != null && v.packed);
            if (v != null && v.loaded && TimeWarp.CurrentRateIndex > 0) TimeWarp.SetRate(0, true);
            job.UnpackedSince = -1;
            bool loaded = v != null && v.loaded;
            Note(Loc.T(loaded ? "#KSPShipyard_Complete" : "#KSPShipyard_CompleteUnloaded", job.ShipName), true, 8f);
            Debug.Log($"[{ShipyardVersion.Name}] job complete (Ready): {job.Describe()}");
            // PLAN §10: completed with the construction craft loaded, the craft appears attached to the port (M6).
            // Ready jobs found on loading and the ground terrain hold are the full completion path (M7).
            // Completed during time warp: placed once the craft is off rails and settled (ReadyStep), never in the warp's frame.
            // Always through ReadyStep: the craft is placed once the construction craft has been off rails at 1x for 2 s. A job
            // that completes just after a warp ended (the craft unpacked a moment ago, still settling) waits the same way.
            Debug.Log($"[{ShipyardVersion.Name}] job {job.Id}: " + (warped ? "completed during time warp; " : "") + "the craft is placed once the construction craft has settled at 1x");
        }

        /// <summary>
        /// PLAN §9.3 Ready-on-load: a Ready job spawns as soon as its construction craft is loaded, unpacked and settled (2 s),
        /// the same way as a job completed while loaded (§10). A held spawn waits until the craft is loaded again.
        /// </summary>
        private void ReadyStep(ShipyardJob job, Vessel v, Part part)
        {
            if (!HighLogic.LoadedSceneIsFlight || part == null || v == null || !v.loaded) { job.Held = false; job.UnpackedSince = -1; return; }
            if (v.packed || TimeWarp.CurrentRateIndex > 0) { job.UnpackedSince = -1; return; }
            if (job.UnpackedSince < 0) { job.UnpackedSince = Time.unscaledTime; return; }
            if (job.Held || ShipyardSpawner.Busy || CraftSiteLaunch.Busy || Time.unscaledTime - job.UnpackedSince < 2f) return;
            if (job.SiteJob)
            {
                Debug.Log($"[{ShipyardVersion.Name}] job {job.Id}: site job Ready; spawning the craft at the site");
                StartCoroutine(CraftSiteLaunch.SpawnJob(job));
                return;
            }
            if (ShipyardSpawner.CanSpawn(job, out _, out string why))
            {
                Debug.Log($"[{ShipyardVersion.Name}] job {job.Id}: Ready on load; placing the craft on the build port");
                StartCoroutine(ShipyardSpawner.Spawn(job));
                job.LastWhy = null;
            }
            else if (why != job.LastWhy) { job.LastWhy = why; Debug.Log($"[{ShipyardVersion.Name}] job {job.Id}: Ready, not placed yet ({why})"); }
        }

        // ---------------- released craft names (stock VesselNaming is not used: it would rename the construction craft while attached)

        /// <summary>Root parts of spawned craft still on their port: root persistentId -> (design name, port persistentId).</summary>
        public readonly Dictionary<uint, KeyValuePair<string, uint>> Attached = new Dictionary<uint, KeyValuePair<string, uint>>();
        private bool namesDirty;

        private void OnEnable()
        {
            GameEvents.onPartUndockComplete.Add(OnSplit);
            GameEvents.onPartDeCoupleComplete.Add(OnSplit);
            GameEvents.onVesselCreate.Add(OnVesselCreate);
            GameEvents.onVesselWillDestroy.Add(OnVesselGone);
            GameEvents.onPartDie.Add(OnPartGone);
        }
        private bool pruneDirty = true;
        private void OnVesselGone(Vessel v) => pruneDirty = true;
        private void OnPartGone(Part p) => pruneDirty = true;
        private void OnSplit(Part p) => namesDirty = true;
        private void OnVesselCreate(Vessel v) => namesDirty = true;

        private void LateUpdate()
        {
            if (pruneDirty && HighLogic.LoadedSceneIsFlight && FlightGlobals.ready && Attached.Count > 0) { pruneDirty = false; PruneAttached(); }
            if (!namesDirty || !HighLogic.LoadedSceneIsFlight || Attached.Count == 0) return;
            namesDirty = false;
            NameReleased();
        }

        /// <summary>
        /// Drops name entries whose root part no longer exists in any vessel, loaded or not (the craft or its root part was
        /// destroyed before release), so the scenario doesn't keep them forever.
        /// </summary>
        public void PruneAttached()
        {
            var alive = new HashSet<uint>();
            foreach (var v in FlightGlobals.Vessels)
            {
                if (v == null) continue;
                if (v.loaded) { foreach (var p in v.parts) if (p != null && p.State != PartStates.DEAD) alive.Add(p.persistentId); }
                else if (v.protoVessel != null) foreach (var pp in v.protoVessel.protoPartSnapshots) alive.Add(pp.persistentId);
            }
            foreach (var id in Attached.Keys.ToList())
                if (!alive.Contains(id))
                {
                    Debug.Log($"[{ShipyardVersion.Name}] released-name entry for '{Attached[id].Key}' (root {id}) pruned: the craft no longer exists");
                    Attached.Remove(id);
                }
        }

        /// <summary>
        /// A released craft (its root no longer on the construction vessel's port) takes the design's name, and its type from its
        /// own parts as stock gives a launched craft (Vessel.FindDefaultVesselType: a command part makes it a ship or probe).
        /// </summary>
        public void NameReleased()
        {
            foreach (var kv in Attached.ToList())
            {
                Vessel rv = null; Part root = null;
                foreach (var v in FlightGlobals.VesselsLoaded)
                {
                    root = v.parts.FirstOrDefault(p => p != null && p.persistentId == kv.Key);
                    if (root != null) { rv = v; break; }
                }
                if (rv == null || rv.parts.Any(p => p.persistentId == kv.Value.Value)) continue;
                string from = rv.vesselName;
                var t0 = rv.vesselType;
                rv.vesselType = VesselType.Debris;
                rv.vesselType = rv.FindDefaultVesselType();
                rv.vesselName = kv.Value.Key;
                if (rv.protoVessel != null) { rv.protoVessel.vesselName = rv.vesselName; rv.protoVessel.vesselType = rv.vesselType; }
                Attached.Remove(kv.Key);
                GameEvents.onVesselRename.Fire(new GameEvents.HostedFromToAction<Vessel, string>(rv, from, rv.vesselName));
                Debug.Log($"[{ShipyardVersion.Name}] released craft '{from}' ({t0}) named '{rv.vesselName}' ({rv.vesselType})");
            }
        }

        // ---------------- cancel (PLAN §9.2)

        /// <summary>Free capacity per resource on the loaded vessel, and the parts that hold it.</summary>
        private static Dictionary<string, double> FreeCapacity(Vessel v)
        {
            var free = new Dictionary<string, double>();
            foreach (var p in v.parts) foreach (var r in p.Resources)
            {
                free.TryGetValue(r.resourceName, out double f);
                free[r.resourceName] = f + System.Math.Max(0, r.maxAmount - r.amount);
            }
            return free;
        }

        public static Dictionary<string, int> CountParts(IEnumerable<TakenPart> parts)
        {
            var r = new Dictionary<string, int>();
            foreach (var t in parts) { r.TryGetValue(t.Name, out int n); r[t.Name] = n + t.Quantity; }
            return r;
        }

        private static IEnumerable<string> PartTexts(IEnumerable<KeyValuePair<string, int>> parts) =>
            parts.OrderBy(k => k.Key).Select(kv => Loc.T("#KSPShipyard_PartCount", PartCosts.PartTitle(kv.Key), kv.Value.ToString()));

        public static string FormatParts(IEnumerable<KeyValuePair<string, int>> parts) => string.Join(" · ", PartTexts(parts).ToArray());

        private static string Join(string a, string b) => a.Length == 0 ? b : b.Length == 0 ? a : a + " · " + b;

        public static string FormatAmounts(IEnumerable<KeyValuePair<string, double>> amounts)
        {
            string U(double d) => d.ToString("#,0.#", CultureInfo.InvariantCulture).Replace(",", " ");
            return string.Join(" · ", amounts.Select(kv =>
            {
                double dens = PartResourceLibrary.Instance?.GetDefinition(kv.Key)?.density ?? 0;
                return dens > 0 ? Loc.T("#KSPShipyard_UnitsTonnes", ShipyardApp.ResName(kv.Key), U(kv.Value), (kv.Value * dens).ToString("0.##", CultureInfo.InvariantCulture)) : Loc.T("#KSPShipyard_Units", ShipyardApp.ResName(kv.Key), U(kv.Value));
            }).ToArray());
        }

        public bool CanCancel(ShipyardJob job, out string why)
        {
            why = null;
            if (job.State == JobState.Ready) { why = Loc.T("#KSPShipyard_WhyComplete"); return false; }
            if (!Locate(job, out var v, out var part, out _) || part == null || v == null || !v.loaded) { why = Loc.T("#KSPShipyard_WhyNotLoaded"); return false; }
            return true;
        }

        /// <summary>The ledger without resources that are not construction materials (never charged by this version).</summary>
        private static Dictionary<string, double> Refundable(ShipyardJob job) =>
            job.Ledger.Where(kv => !ShipyardConfig.Ignored(kv.Key) || job.PartCostResources.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);

        /// <summary>The open "Not enough storage" dialog, if any (for checks).</summary>
        public static PopupDialog RefundDialog { get; private set; }
        public static RefundPlan LastRefundPlan { get; private set; }

        /// <summary>
        /// Cancel construction: refund 100% of the ledger into the construction craft. If it can't all fit, ask first
        /// ("Keep building" / "Cancel and lose the excess"); otherwise cancel straight away.
        /// </summary>
        public void RequestCancel(ShipyardJob job)
        {
            if (!CanCancel(job, out string why)) { Note(Loc.T("#KSPShipyard_CantCancel", why)); return; }
            if ((job.Refit || job.SiteJob) && !CanTakeBack(job, out string missing)) { Note(Loc.T("#KSPShipyard_CantCancel", Loc.T("#KSPShipyard_WhyRefundUsed", missing))); return; }
            Locate(job, out var v, out _, out _);
            var plan = PlanRefund(job, v);
            LastRefundPlan = plan;
            if (!plan.NeedsConfirmation) { DoCancel(job); return; }
            if (RefundDialog != null) RefundDialog.Dismiss();
            string lost = Join(FormatAmounts(plan.Lost.OrderBy(k => k.Key)), FormatParts(plan.PartsLost));
            Debug.Log($"[{ShipyardVersion.Name}] job: cancel needs confirmation; would lose {lost}");
            RefundDialog = PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new MultiOptionDialog("KSPShipyardRefund",
                    Loc.T("#KSPShipyard_RefundLostBody") + "\n" + lost,
                    Loc.T("#KSPShipyard_RefundLostTitle"), HighLogic.UISkin,
                    new DialogGUIButton(Loc.T("#KSPShipyard_KeepBuilding"), () => { RefundDialog = null; Note(Loc.T("#KSPShipyard_Continues"), false); }, true),
                    new DialogGUIButton(Loc.T("#KSPShipyard_CancelLoseExcess"), () => { RefundDialog = null; ConfirmCancel(job, plan); }, true)),
                false, HighLogic.UISkin);
        }

        private static RefundPlan PlanRefund(ShipyardJob job, Vessel v)
        {
            var plan = JobRules.RefundSplit(Refundable(job), FreeCapacity(v));
            if (job.LedgerParts.Count > 0) foreach (var kv in CargoStore.WouldLose(v, job.LedgerParts)) plan.PartsLost[kv.Key] = kv.Value;
            return plan;
        }

        /// <summary>The player accepted the dialog's losses: cancel, unless more would be lost by now (then ask again).</summary>
        private void ConfirmCancel(ShipyardJob job, RefundPlan accepted)
        {
            if (Jobs.Contains(job) && CanCancel(job, out _) && Locate(job, out var v, out _, out _) && (!PlanRefund(job, v).NoWorseThan(accepted) || ((job.Refit || job.SiteJob) && !CanTakeBack(job, out _)))) RequestCancel(job);
            else DoCancel(job);
        }

        /// <summary>Refund everything that fits now, log what is lost, and remove the job.</summary>
        public void DoCancel(ShipyardJob job)
        {
            if (!Jobs.Contains(job)) return;
            if (!CanCancel(job, out string why)) { Note(Loc.T("#KSPShipyard_CantCancel", why)); return; }
            Locate(job, out var v, out _, out _);
            var refunded = new Dictionary<string, double>();
            var lost = new Dictionary<string, double>();
            foreach (var kv in Refundable(job))
            {
                var holders = v.parts.Select(p => p.Resources.Get(kv.Key)).Where(r => r != null).ToList();
                var add = JobRules.Fill(holders.Select(r => System.Math.Max(0, r.maxAmount - r.amount)).ToList(), kv.Value, out double left);
                for (int i = 0; i < holders.Count; i++) holders[i].amount = System.Math.Min(holders[i].maxAmount, holders[i].amount + add[i]);
                refunded[kv.Key] = kv.Value - left;
                if (left > 0) lost[kv.Key] = left;
            }
            var partsBack = job.LedgerParts.Count > 0 ? CargoStore.Store(v, job.LedgerParts) : new Dictionary<string, int>();
            var partsLost = CountParts(job.LedgerParts);
            if (job.Refit) { TakeBack(job, v); Restore(job, "cancelled"); }
            else { if (job.SiteJob && job.Refunded.Count > 0) TakeBack(job, v); if (job.SiteJob) CraftSiteLaunch.RestoreHeld(job); Jobs.Remove(job); }
            Note(refunded.Count + partsBack.Count > 0 ? Loc.T("#KSPShipyard_CancelledReturned", Join(FormatAmounts(refunded.OrderBy(k => k.Key)), FormatParts(partsBack))) : Loc.T("#KSPShipyard_CancelledNothing"));
            if (lost.Count + partsLost.Count > 0) Note(Loc.T("#KSPShipyard_LostNoStorage", Join(FormatAmounts(lost.OrderBy(k => k.Key)), FormatParts(partsLost))), false);
            Debug.Log($"[{ShipyardVersion.Name}] job cancelled: refunded [{string.Join(", ", refunded.Select(k => k.Key + " " + k.Value.ToString("R", CultureInfo.InvariantCulture)).ToArray())}] lost [{string.Join(", ", lost.Select(k => k.Key + " " + k.Value.ToString("R", CultureInfo.InvariantCulture)).ToArray())}]: {job.Describe()}");
        }

        // ---------------- refit (PLAN §14)

        internal static void SetLastRefundPlan(RefundPlan p) => LastRefundPlan = p;

        /// <summary>The "Not enough storage" dialog's list of what would be lost.</summary>
        internal static string FormatLoss(RefundPlan plan) => Join(FormatAmounts(plan.Lost.OrderBy(k => k.Key)), FormatParts(plan.PartsLost));

        /// <summary>A refit's refund at its charge: the removed parts' material and contents (netted against the charge) go into
        /// the construction craft; what does not fit was accepted as lost at Begin.</summary>
        private static void PayRefund(ShipyardJob job, Vessel v)
        {
            job.Refunded.Clear();
            job.RefundedParts.Clear();
            var lost = new Dictionary<string, double>();
            foreach (var kv in job.Refund)
            {
                var holders = v.parts.Select(p => p.Resources.Get(kv.Key)).Where(r => r != null).ToList();
                var add = JobRules.Fill(holders.Select(r => System.Math.Max(0, r.maxAmount - r.amount)).ToList(), kv.Value, out double left);
                for (int i = 0; i < holders.Count; i++) holders[i].amount = System.Math.Min(holders[i].maxAmount, holders[i].amount + add[i]);
                if (kv.Value - left > JobRules.AmountEpsilon) job.Refunded[kv.Key] = kv.Value - left;
                if (left > 0) lost[kv.Key] = left;
            }
            var parts = RefitState.PartList(job.RefundParts);
            if (parts.Count > 0) foreach (var kv in CargoStore.Store(v, parts)) if (kv.Value > 0) job.RefundedParts[kv.Key] = kv.Value;
            var partsLost = CountParts(parts);
            string back = Join(FormatAmounts(job.Refunded.OrderBy(k => k.Key)), FormatParts(job.RefundedParts));
            if (back.Length > 0) Note(Loc.T("#KSPShipyard_RefitReturned", back), true, 8f);
            if (lost.Count + partsLost.Count > 0) Note(Loc.T("#KSPShipyard_LostNoStorage", Join(FormatAmounts(lost.OrderBy(k => k.Key)), FormatParts(partsLost))), false);
            Debug.Log($"[{ShipyardVersion.Name}] refit refund: returned [{back}] lost [{string.Join(", ", lost.Select(k => k.Key + " " + k.Value.ToString("R", CultureInfo.InvariantCulture)).ToArray())}{(partsLost.Count > 0 ? "; " + FormatParts(partsLost) : "")}]");
        }

        /// <summary>Cancelling a refit puts the original ship back, so what its removed parts gave back at Begin must still be
        /// aboard to be taken back (else the ship would come back and keep its refund).</summary>
        private static bool CanTakeBack(ShipyardJob job, out string missing)
        {
            missing = null;
            Locate(job, out var v, out _, out _);
            if (v == null || !v.loaded) return true;
            var have = new Dictionary<string, double>();
            foreach (var p in v.parts) foreach (var r in p.Resources) { have.TryGetValue(r.resourceName, out double h); have[r.resourceName] = h + r.amount; }
            var shortRes = job.Refunded.Where(kv => kv.Value > (have.TryGetValue(kv.Key, out double h) ? h : 0) + 1e-3).ToList();
            var haveParts = job.RefundedParts.Count > 0 ? CargoStore.Count(v) : new Dictionary<string, int>();
            var shortParts = job.RefundedParts.Where(kv => kv.Value > (haveParts.TryGetValue(kv.Key, out int n) ? n : 0)).ToList();
            if (shortRes.Count + shortParts.Count == 0) return true;
            missing = Join(FormatAmounts(shortRes.OrderBy(k => k.Key)), FormatParts(shortParts));
            return false;
        }

        private static void TakeBack(ShipyardJob job, Vessel v)
        {
            foreach (var kv in job.Refunded)
            {
                double left = kv.Value;
                foreach (var p in v.parts)
                {
                    if (left <= 0) break;
                    var r = p.Resources.Get(kv.Key);
                    if (r == null || r.amount <= 0) continue;
                    double take = System.Math.Min(r.amount, left);
                    r.amount -= take;
                    left -= take;
                }
            }
            if (job.RefundedParts.Count > 0 && CargoStore.Take(v, job.RefundedParts) == null) Debug.LogWarning($"[{ShipyardVersion.Name}] refit cancel: the returned parts could not be taken back");
            Debug.Log($"[{ShipyardVersion.Name}] refit cancel: took back what Begin returned [{Join(FormatAmounts(job.Refunded.OrderBy(k => k.Key)), FormatParts(job.RefundedParts))}]");
            job.Refunded.Clear();
            job.RefundedParts.Clear();
        }

        /// <summary>The refit's original ship goes back on the port: the job becomes a Ready job placing the original (PLAN §10),
        /// done as soon as the construction craft is settled.</summary>
        private void Restore(ShipyardJob job, string why)
        {
            job.Design = job.Original;
            job.ShipName = string.IsNullOrEmpty(job.OriginalName) ? job.ShipName : job.OriginalName;
            job.Refit = false;
            job.Restoring = true;
            job.Cost.Clear(); job.CostParts.Clear(); job.Ledger.Clear(); job.LedgerParts.Clear();
            job.Refund.Clear(); job.RefundParts.Clear();
            job.State = JobState.Ready;
            job.WorkDone = job.WorkRequired;
            job.UnpackedSince = -1;
            job.Held = false;
            if (!Jobs.Contains(job)) Jobs.Add(job);
            Note(Loc.T("#KSPShipyard_RefitRestoring", job.ShipName), true, 8f);
            Debug.Log($"[{ShipyardVersion.Name}] refit {why}: the original ship goes back on the port: {job.Describe()}");
        }

        private void OnDisable()
        {
            GameEvents.onPartUndockComplete.Remove(OnSplit);
            GameEvents.onPartDeCoupleComplete.Remove(OnSplit);
            GameEvents.onVesselCreate.Remove(OnVesselCreate);
            GameEvents.onVesselWillDestroy.Remove(OnVesselGone);
            GameEvents.onPartDie.Remove(OnPartGone);
            DisableDialog();
        }
        private void DisableDialog() { if (RefundDialog != null) { RefundDialog.Dismiss(); RefundDialog = null; } }

        /// <summary>Part-menu line: progress (percent, or the state).</summary>
        public static string ProgressText(ShipyardJob job)
        {
            switch (job.State)
            {
                case JobState.Pending: return Loc.T("#KSPShipyard_StatePending");
                case JobState.Ready: return Loc.T("#KSPShipyard_StateComplete");
                default: return (job.Fraction * 100).ToString("F1", CultureInfo.InvariantCulture) + "%";
            }
        }

        /// <summary>Part-menu line: time left at the current engineer rate.</summary>
        public static string TimeLeftText(ShipyardJob job)
        {
            if (job.State == JobState.Ready) return "-";
            if (job.State == JobState.Pending) return Loc.T("#KSPShipyard_ChargedWhenLoaded");
            if (job.Rate <= 0) return Loc.T("#KSPShipyard_Paused");
            return KSPUtil.PrintTimeCompact(JobRules.EstimatedHours(job.WorkRequired, job.WorkDone, job.Rate) * 3600, false);
        }

        /// <summary>Part-menu line: what the job has taken (refunded in full on cancel).</summary>
        public static string ChargedText(ShipyardJob job)
            => job.Ledger.Count + job.LedgerParts.Count > 0 ? string.Join(", ", job.Ledger.OrderBy(k => k.Key).Select(k => ShipyardApp.ResName(k.Key) + " " + k.Value.ToString("F1", CultureInfo.InvariantCulture)).Concat(PartTexts(CountParts(job.LedgerParts))).ToArray()) : Loc.T("#KSPShipyard_NothingYet");

        public static string StatusText(ShipyardJob job)
        {
            switch (job.State)
            {
                case JobState.Pending: return Loc.T("#KSPShipyard_StatePendingLong");
                case JobState.Ready: return Loc.T("#KSPShipyard_StateComplete");
                default:
                    string pct = (job.Fraction * 100).ToString("F1", CultureInfo.InvariantCulture) + "%";
                    if (job.Rate <= 0) return pct + ", " + Loc.T("#KSPShipyard_Paused");
                    return pct + ", " + Loc.T("#KSPShipyard_TimeLeftValue", KSPUtil.PrintTimeCompact(JobRules.EstimatedHours(job.WorkRequired, job.WorkDone, job.Rate) * 3600, false));
            }
        }
    }
}
