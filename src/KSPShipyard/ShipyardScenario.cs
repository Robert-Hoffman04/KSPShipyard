using KSPShipyard.Geometry;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace KSPShipyard
{
    public enum JobState { Pending, Running, Ready }

    /// <summary>A committed design (PLAN §5, §9). M3 only stores Pending jobs; charging and progress come in M5.</summary>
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
            j.Design = n.GetNode("DESIGN");
            return j;
        }

        public string Describe() =>
            $"job {Id} {State} '{ShipName}' vessel {VesselPersistentId} port {PortPartPersistentId} parts {PartCount} dry {DryMass:F3} t "
            + $"work {WorkRequired:F1} h cost [{string.Join(", ", Cost.Select(kv => kv.Key + " " + kv.Value.ToString("F2", CultureInfo.InvariantCulture)))}] "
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

        public override void OnLoad(ConfigNode node)
        {
            Jobs.Clear();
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
        }
    }
}
