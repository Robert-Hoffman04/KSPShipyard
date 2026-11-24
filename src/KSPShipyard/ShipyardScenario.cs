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
        public double WorkRequired;
        public double WorkDone;
        public double DryMass;
        public int PartCount;
        public double CreatedUT;
        public double LastUT;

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
            j.Design = n.GetNode("DESIGN");
            return j;
        }

        public string Describe() =>
            $"job {Id} {State} '{ShipName}' vessel {VesselPersistentId} port {PortPartPersistentId} parts {PartCount} dry {DryMass:F3} t "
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
            var shortBy = job.Cost.Where(kv => kv.Value > (have.TryGetValue(kv.Key, out double h) ? h : 0) + JobRules.AmountEpsilon).Select(kv => kv.Key).ToList();
            if (shortBy.Count > 0)
            {
                Jobs.Remove(job);
                ScreenMessages.PostScreenMessage("<color=orange>Construction cancelled: not enough " + string.Join(", ", shortBy.ToArray()) + " aboard any more.</color>", 8f, ScreenMessageStyle.UPPER_CENTER);
                Debug.LogWarning($"[{ShipyardVersion.Name}] charge failed (short of {string.Join(", ", shortBy.ToArray())}); job discarded: {job.Describe()}");
                return false;
            }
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
            Debug.Log($"[{ShipyardVersion.Name}] charged: {job.Describe()}");
            ScreenMessages.PostScreenMessage("Construction started: " + string.Join(", ", job.Ledger.Select(kv => kv.Key + " " + kv.Value.ToString("F1", CultureInfo.InvariantCulture)).ToArray()) + " taken.", 6f, ScreenMessageStyle.UPPER_CENTER);
            return true;
        }

        /// <summary>The design view was open when this game was saved (PLAN §3): flight re-freezes and reopens it after loading.</summary>
        public OpenDesign PendingReopen { get; set; }

        public sealed class OpenDesign
        {
            public uint VesselPersistentId, PortPartPersistentId;
            public bool Sph;
            public ConfigNode Design;
        }

        public override void OnLoad(ConfigNode node)
        {
            Jobs.Clear();
            var open = node.GetNode("OPEN_DESIGN");
            PendingReopen = null;
            if (open != null)
            {
                var o = new OpenDesign { Design = open.GetNode("DESIGN") };
                uint.TryParse(open.GetValue("vesselPersistentId"), out o.VesselPersistentId);
                uint.TryParse(open.GetValue("portPartPersistentId"), out o.PortPartPersistentId);
                bool.TryParse(open.GetValue("sph"), out o.Sph);
                if (HighLogic.LoadedSceneIsFlight) PendingReopen = o;
                Debug.Log($"[{ShipyardVersion.Name}] scenario: the design view was open when saved (port {o.PortPartPersistentId}, {(o.Design != null ? o.Design.GetNodes("PART").Length : 0)} part(s))"
                    + (HighLogic.LoadedSceneIsFlight ? "; reopening it" : "; not in flight, dropped"));
            }
            foreach (var n in node.GetNodes("JOB")) Jobs.Add(ShipyardJob.Load(n));
            var c = node.GetNode(ConstructionContext.NodeName);
            SavedContext = c != null ? ConstructionContext.Load(c) : null;
            Debug.Log($"[{ShipyardVersion.Name}] scenario loaded in {HighLogic.LoadedScene}: {Jobs.Count} job(s)"
                + (SavedContext != null ? ", saved context for vessel " + SavedContext.VesselPersistentId : ""));
            foreach (var j in Jobs) Debug.Log($"[{ShipyardVersion.Name}]   {j.Describe()}");
        }

        public override void OnSave(ConfigNode node)
        {
            foreach (var j in Jobs) j.Save(node.AddNode("JOB"));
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
            }
        }
    }
}
