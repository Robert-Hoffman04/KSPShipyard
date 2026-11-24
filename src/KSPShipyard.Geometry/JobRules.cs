using System;
using System.Collections.Generic;

namespace KSPShipyard.Geometry
{
    /// <summary>One MATERIAL node (PLAN §9.1). Exactly one of TonnesPerTonne / UnitsPerTonne is set.</summary>
    public sealed class MaterialSpec
    {
        public string Resource;
        public double? TonnesPerTonne;
        public double? UnitsPerTonne;
    }

    /// <summary>Mirror of KSPSHIPYARD_SETTINGS (PLAN §11). Defaults match KSPShipyard.cfg.</summary>
    public sealed class ShipyardSettings
    {
        public double GroundBuildHeight = 10000;
        public double GroundTolerance = 0.5;
        public double OrbitalTolerance = 0.05;
        public double GroundMarkerRange = 250;
        public double WorkBaseHours = 10;
        public double WorkHoursPerTonne = 5;
        public double WorkHoursPerPart = 0.5;
        public double EngineerRate = 1;
        public List<MaterialSpec> Materials = new List<MaterialSpec>
        {
            new MaterialSpec { Resource = "Ore", TonnesPerTonne = 1 },
        };
    }

    public sealed class MaterialCostResult
    {
        /// <summary>Resource name → units. Empty (not null) on error.</summary>
        public Dictionary<string, double> Amounts { get; } = new Dictionary<string, double>();
        /// <summary>Null when all materials could be computed.</summary>
        public string Error { get; internal set; }
        public bool Ok => Error == null;
    }

    /// <summary>Cancel refund split (PLAN §9.2).</summary>
    public sealed class RefundPlan
    {
        public Dictionary<string, double> Refundable { get; } = new Dictionary<string, double>();
        /// <summary>Only resources with a positive loss.</summary>
        public Dictionary<string, double> Lost { get; } = new Dictionary<string, double>();
        /// <summary>True when anything would be lost: show the "Not enough storage" dialog first.</summary>
        public bool NeedsConfirmation => Lost.Count > 0;
    }

    /// <summary>Job cost, work and time formulas (PLAN §9). Pure functions.</summary>
    public static class JobRules
    {
        /// <summary>Amounts below this are treated as zero (floating-point noise in resource amounts).</summary>
        public const double AmountEpsilon = 1e-6;

        /// <param name="density">Resource name → tonnes per unit (KSP PartResourceDefinition.density).</param>
        public static MaterialCostResult MaterialCost(ShipyardSettings s, double dryMass, Func<string, double> density)
        {
            var r = new MaterialCostResult();
            var errors = new List<string>();
            foreach (var m in s.Materials)
            {
                if (string.IsNullOrEmpty(m.Resource)) { errors.Add("MATERIAL without resource"); continue; }
                double units;
                if (m.TonnesPerTonne.HasValue == m.UnitsPerTonne.HasValue)
                {
                    errors.Add($"MATERIAL {m.Resource}: set exactly one of tonnesPerTonne or unitsPerTonne");
                    continue;
                }
                if (m.UnitsPerTonne.HasValue)
                    units = m.UnitsPerTonne.Value * dryMass;
                else
                {
                    double d = density(m.Resource);
                    if (!(d > 0))
                    {
                        errors.Add($"MATERIAL {m.Resource}: massless resource needs unitsPerTonne");
                        continue;
                    }
                    units = m.TonnesPerTonne.Value * dryMass / d;
                }
                r.Amounts.TryGetValue(m.Resource, out double prev);
                r.Amounts[m.Resource] = prev + units;
            }
            if (errors.Count > 0) { r.Amounts.Clear(); r.Error = string.Join("; ", errors); }
            return r;
        }

        /// <summary>Total job cost: materials plus the resources the design contains.</summary>
        public static Dictionary<string, double> TotalCost(IReadOnlyDictionary<string, double> materials,
            IReadOnlyDictionary<string, double> designResources)
        {
            var total = new Dictionary<string, double>();
            foreach (var src in new[] { materials, designResources })
            {
                if (src == null) continue;
                foreach (var kv in src)
                {
                    total.TryGetValue(kv.Key, out double prev);
                    total[kv.Key] = prev + kv.Value;
                }
            }
            return total;
        }

        /// <summary>Engineer-hours: workBaseHours + workHoursPerTonne·dryMass + workHoursPerPart·partCount.</summary>
        public static double WorkHours(ShipyardSettings s, double dryMass, int partCount) =>
            s.WorkBaseHours + s.WorkHoursPerTonne * dryMass + s.WorkHoursPerPart * partCount;

        /// <summary>Work-hours per game hour: Σ engineerRate·(1 + level).</summary>
        public static double Rate(ShipyardSettings s, IEnumerable<int> engineerLevels)
        {
            double rate = 0;
            foreach (int lvl in engineerLevels) rate += s.EngineerRate * (1 + lvl);
            return rate;
        }

        /// <summary>done + rate·dt/3600, clamped to [done, required]. Negative dt or rate does nothing.</summary>
        public static double Advance(double done, double required, double rate, double dtSeconds)
        {
            if (rate > 0 && dtSeconds > 0) done += rate * dtSeconds / 3600.0;
            return Math.Min(done, required);
        }

        /// <summary>Game hours left at this rate; +∞ when the rate is zero.</summary>
        public static double EstimatedHours(double required, double done, double rate)
        {
            double left = Math.Max(0, required - done);
            if (left <= 0) return 0;
            return rate > 0 ? left / rate : double.PositiveInfinity;
        }

        /// <summary>Split a full ledger refund into what fits (free capacity per resource) and what is lost.</summary>
        public static RefundPlan RefundSplit(IReadOnlyDictionary<string, double> ledger,
            IReadOnlyDictionary<string, double> freeCapacity)
        {
            var plan = new RefundPlan();
            foreach (var kv in ledger)
            {
                double amount = Math.Max(0, kv.Value);
                double free = 0;
                if (freeCapacity != null && freeCapacity.TryGetValue(kv.Key, out double f)) free = Math.Max(0, f);
                double fit = Math.Min(amount, free);
                double lost = amount - fit;
                if (lost <= AmountEpsilon) { fit = amount; lost = 0; }
                plan.Refundable[kv.Key] = fit;
                if (lost > 0) plan.Lost[kv.Key] = lost;
            }
            return plan;
        }
    
        /// <summary>
        /// Puts <paramref name="amount"/> into containers with the given free space, in order (Cancel refund into the
        /// construction craft's parts). Returns the amount added to each; <paramref name="leftover"/> is what did not fit.
        /// </summary>
        public static double[] Fill(IList<double> free, double amount, out double leftover)
        {
            var add = new double[free.Count];
            double left = Math.Max(0, amount);
            for (int i = 0; i < free.Count && left > 0; i++)
            {
                double f = Math.Max(0, free[i]);
                double put = Math.Min(f, left);
                add[i] = put;
                left -= put;
            }
            leftover = left <= AmountEpsilon ? 0 : left;
            return add;
        }

        /// <summary>Job progress fraction in [0, 1] (a zero-work job counts as complete).</summary>
        public static double Fraction(double done, double required) =>
            required > 0 ? Math.Max(0, Math.Min(1, done / required)) : 1;

        /// <summary>
        /// One progress step (PLAN §9.3): done += rate·(UT − lastUT), capped at required. Time never runs backwards
        /// (a smaller UT, e.g. an older save, applies nothing). Returns true when the job is complete afterwards.
        /// </summary>
        public static bool Step(ref double done, double required, double rate, double lastUT, double ut)
        {
            done = Advance(done, required, rate, ut - lastUT);
            return done >= required - AmountEpsilon;
        }
    }
}
