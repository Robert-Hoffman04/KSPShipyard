using KSPShipyard.Geometry;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace KSPShipyard
{
    public enum JobState { Running, Ready }

    /// <summary>A committed design (PLAN §5, §9). M4b stores the job at Begin and charges it; progress, cancel and spawning come in M5+.</summary>
    public sealed class ShipyardJob
    {
        public string Id = System.Guid.NewGuid().ToString("N");
        public JobState State = JobState.Running;
        public uint VesselPersistentId;
        public uint PortPartPersistentId;
        public string ShipName = "";
        public ConfigNode Design;
        /// <summary>Resources the job needs (materials plus contained resources), as estimated at Begin.</summary>
        public Dictionary<string, double> Cost = new Dictionary<string, double>();
        /// <summary>Exactly what was taken from the construction craft (PLAN §9.2).</summary>
        public Dictionary<string, double> Ledger = new Dictionary<string, double>();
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
        /// <summary>Consecutive progress steps that could not find the site part anywhere.</summary>
        internal int Missing;
        /// <summary>PLAN §10 step 8: the spawn was held (a part below the terrain, or the placement failed); retried the next time
        /// the construction craft loads (not saved).</summary>
        public bool Held;
        /// <summary>Since when (unscaled time) the construction craft has been loaded and unpacked, for the Ready-on-load spawn.</summary>
        internal float UnpackedSince = -1;
        /// <summary>A craft-site refit's refund, paid at launch; Cancel takes it back.</summary>
        public Dictionary<string, double> Refunded = new Dictionary<string, double>();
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
            if (Refunded.Count > 0)
            {
                var r = n.AddNode("REFIT");
                var x = r.AddNode("REFUNDED");
                foreach (var kv in Refunded) x.AddValue(kv.Key, F(kv.Value));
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
            System.Enum.TryParse(n.GetValue("state") ?? "Running", out j.State);
            uint.TryParse(n.GetValue("vesselPersistentId"), out j.VesselPersistentId);
            uint.TryParse(n.GetValue("portPartPersistentId"), out j.PortPartPersistentId);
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
            j.Design = n.GetNode("DESIGN");
            j.SiteData = n.GetNode("SITE_LAUNCH");
            j.SiteJob = j.SiteData != null;
            var rf = n.GetNode("REFIT")?.GetNode("REFUNDED");
            if (rf != null) foreach (ConfigNode.Value v in rf.values) j.Refunded[v.name] = D(v.value);
            return j;
        }

        public string Describe() =>
            $"job {Id} {State} '{ShipName}' vessel {VesselPersistentId} site part {PortPartPersistentId} parts {PartCount} dry {DryMass:F3} t "
            + $"work {WorkRequired:F1} h cost [{string.Join(", ", Cost.Select(kv => kv.Key + " " + kv.Value.ToString("F2", CultureInfo.InvariantCulture)))}] "
            + $"ledger [{string.Join(", ", Ledger.Select(kv => kv.Key + " " + kv.Value.ToString("F2", CultureInfo.InvariantCulture)))}] "
            + $"design {(Design != null ? Design.GetNodes("PART").Length + " parts" : "none")}";
    }

    /// <summary>Persistent shipyard state: jobs, plus a mirror of the active construction context (PLAN §5).</summary>
    [KSPScenario(ScenarioCreationOptions.AddToAllGames, GameScenes.FLIGHT, GameScenes.EDITOR, GameScenes.TRACKSTATION, GameScenes.SPACECENTER)]
    public class ShipyardScenario : ScenarioModule
    {
        public static ShipyardScenario Instance { get; private set; }

        public readonly List<ShipyardJob> Jobs = new List<ShipyardJob>();


        public override void OnAwake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        public void AddJob(ShipyardJob job)
        {
            Jobs.Add(job);
            Debug.Log($"[{ShipyardVersion.Name}] added {job.Describe()}");
        }

        public override void OnLoad(ConfigNode node)
        {
            Jobs.Clear();
            nextStep = 0;
            foreach (var n in node.GetNodes("JOB"))
            {
                var j = ShipyardJob.Load(n);
                if (j.SiteJob) Jobs.Add(j);
                else Debug.Log($"[{ShipyardVersion.Name}] scenario: build-port job '{j.ShipName}' dropped (port building was removed)");
            }
            Debug.Log($"[{ShipyardVersion.Name}] scenario loaded in {HighLogic.LoadedScene}: {Jobs.Count} job(s)");
            foreach (var j in Jobs) Debug.Log($"[{ShipyardVersion.Name}]   {j.Describe()}");
        }

        public override void OnSave(ConfigNode node)
        {
            foreach (var j in Jobs) j.Save(node.AddNode("JOB"));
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
            if (Jobs.Count == 0) return;
            if (Time.unscaledTime < nextStep) return;
            nextStep = Time.unscaledTime + StepSeconds;
            StepAll();
        }

        /// <summary>Where the job's site part is now: the vessel holding it (loaded or not), and its part if loaded.</summary>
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
            if (crew != null) foreach (var c in crew) if (c != null && CostCalc.IsEngineer(c)) levels.Add(c.experienceLevel);
            return levels;
        }

        /// <summary>Is this scene's vessel list trustworthy (so a missing site means the vessel is really gone)?</summary>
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

        /// <summary>One progress step for every job: advance Running ones, drop lost ones.</summary>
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
                    Debug.LogWarning($"[{ShipyardVersion.Name}] job lost (site part {job.PortPartPersistentId} not found): {job.Describe()}");
                    continue;
                }
                job.Missing = 0;
                if (v != null && v.persistentId != job.VesselPersistentId)
                {
                    Debug.Log($"[{ShipyardVersion.Name}] job {job.Id}: site part now on vessel {v.persistentId} ('{v.vesselName}')");
                    job.VesselPersistentId = v.persistentId;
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

        /// <summary>PLAN §9.3: Ready. With the craft loaded, time warp stops and the craft spawns at the site.</summary>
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
            if (job.Held || CraftSiteLaunch.Busy || Time.unscaledTime - job.UnpackedSince < 2f) return;
            Debug.Log($"[{ShipyardVersion.Name}] job {job.Id}: site job Ready; spawning the craft at the site");
            StartCoroutine(CraftSiteLaunch.SpawnJob(job));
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
            if (job.SiteJob && !CanTakeBack(job, out string missing)) { Note(Loc.T("#KSPShipyard_CantCancel", Loc.T("#KSPShipyard_WhyRefundUsed", missing))); return; }
            Locate(job, out var v, out _, out _);
            var plan = PlanRefund(job, v);
            LastRefundPlan = plan;
            if (!plan.NeedsConfirmation) { DoCancel(job); return; }
            if (RefundDialog != null) RefundDialog.Dismiss();
            string lost = FormatAmounts(plan.Lost.OrderBy(k => k.Key));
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
            return plan;
        }

        /// <summary>The player accepted the dialog's losses: cancel, unless more would be lost by now (then ask again).</summary>
        private void ConfirmCancel(ShipyardJob job, RefundPlan accepted)
        {
            if (Jobs.Contains(job) && CanCancel(job, out _) && Locate(job, out var v, out _, out _) && (!PlanRefund(job, v).NoWorseThan(accepted) || (job.SiteJob && !CanTakeBack(job, out _)))) RequestCancel(job);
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
            if (job.Refunded.Count > 0) TakeBack(job, v);
            CraftSiteLaunch.RestoreHeld(job);
            Jobs.Remove(job);
            Note(refunded.Count > 0 ? Loc.T("#KSPShipyard_CancelledReturned", FormatAmounts(refunded.OrderBy(k => k.Key))) : Loc.T("#KSPShipyard_CancelledNothing"));
            if (lost.Count > 0) Note(Loc.T("#KSPShipyard_LostNoStorage", FormatAmounts(lost.OrderBy(k => k.Key))), false);
            Debug.Log($"[{ShipyardVersion.Name}] job cancelled: refunded [{string.Join(", ", refunded.Select(k => k.Key + " " + k.Value.ToString("R", CultureInfo.InvariantCulture)).ToArray())}] lost [{string.Join(", ", lost.Select(k => k.Key + " " + k.Value.ToString("R", CultureInfo.InvariantCulture)).ToArray())}]: {job.Describe()}");
        }

        // ---------------- craft-site refit refund

        /// <summary>Cancelling a craft-site refit puts the original back, so what it gave back at launch must still be aboard to
        /// be taken back (else the ship would come back and keep its refund).</summary>
        private static bool CanTakeBack(ShipyardJob job, out string missing)
        {
            missing = null;
            Locate(job, out var v, out _, out _);
            if (v == null || !v.loaded) return true;
            var have = new Dictionary<string, double>();
            foreach (var p in v.parts) foreach (var r in p.Resources) { have.TryGetValue(r.resourceName, out double h); have[r.resourceName] = h + r.amount; }
            var shortRes = job.Refunded.Where(kv => kv.Value > (have.TryGetValue(kv.Key, out double h) ? h : 0) + 1e-3).ToList();
            if (shortRes.Count == 0) return true;
            missing = FormatAmounts(shortRes.OrderBy(k => k.Key));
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
            Debug.Log($"[{ShipyardVersion.Name}] refit cancel: took back what the launch returned [{FormatAmounts(job.Refunded.OrderBy(k => k.Key))}]");
            job.Refunded.Clear();
        }

        private void OnDisable()
        {
            DisableDialog();
        }
        private void DisableDialog() { if (RefundDialog != null) { RefundDialog.Dismiss(); RefundDialog = null; } }

        /// <summary>Part-menu line: progress (percent, or the state).</summary>
        public static string ProgressText(ShipyardJob job)
        {
            switch (job.State)
            {
                case JobState.Ready: return Loc.T("#KSPShipyard_StateComplete");
                default: return (job.Fraction * 100).ToString("F1", CultureInfo.InvariantCulture) + "%";
            }
        }

        /// <summary>Part-menu line: time left at the current engineer rate.</summary>
        public static string TimeLeftText(ShipyardJob job)
        {
            if (job.State == JobState.Ready) return "-";
            if (job.Rate <= 0) return Loc.T("#KSPShipyard_Paused");
            return KSPUtil.PrintTimeCompact(JobRules.EstimatedHours(job.WorkRequired, job.WorkDone, job.Rate) * 3600, false);
        }

    }
}
