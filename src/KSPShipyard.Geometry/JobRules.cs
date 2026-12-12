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

    /// <summary>One SUBSTITUTE node (PLAN §9.1): a contained resource that can't be transferred or made on site
    /// (stock: SolidFuel, Ablator) is not taken from the construction craft; it costs Factor units of PayWith per unit instead.</summary>
    public sealed class SubstituteSpec
    {
        public string Resource;
        public string PayWith;
        public double Factor;
    }

    /// <summary>Whether the VAB/SPH uses the immersive world scene or the stock editor building scene.</summary>
    public enum ImmersiveEditorMode
    {
        AlwaysOn,
        AlwaysOff,
        OrbitalOnly,
    }

    /// <summary>Mirror of KSPSHIPYARD_SETTINGS (PLAN §11). Defaults match KSPShipyard.cfg.</summary>
    public sealed class ShipyardSettings
    {
        public ImmersiveEditorMode ImmersiveEditorMode = ImmersiveEditorMode.AlwaysOn;
        public double GroundBuildHeight = 10000;
        public double GroundTolerance = 0.5;
        public double OrbitalTolerance = 0.05;
        public double GroundMarkerRange = 250;
        /// <summary>PLAN §18: max distance (m) from the active vessel to a pad for "Refit at nearest pad".</summary>
        public double NearestPadRange = 2000;
        public double WorkBaseHours = 10;
        public double WorkHoursPerTonne = 5;
        public double WorkHoursPerPart = 0.5;
        public double EngineerRate = 1;
        /// <summary>Experience effects (EXPERIENCE_TRAIT/EFFECT names); a kerbal with any of them can build.</summary>
        public List<string> BuilderSkills = new List<string> { "ConstructionSkill", "ELConstructionSkill", "RepairSkill", "ConverterSkill" };
        /// <summary>Flood marker: edge (m) of the cube around the marker its space must fit in (a leak beyond).</summary>
        public double FloodMaxSize = 250;
        /// <summary>Flood marker: voxel edge (m) of the fill.</summary>
        public double FloodVoxelSize = 0.2;
        /// <summary>Flood marker: colliders count this much (m) larger, closing hairline seams between parts.</summary>
        public double FloodGapClose = 0.05;
        /// <summary>Flood marker: containment tolerance (m) of design parts against the filled space.</summary>
        public double FloodTolerance = 0.3;
        /// <summary>PLAN §20: a scaffold cell is drawn only when at least this percentage of it is inside the colliders.</summary>
        public double ScaffoldFillPercent = 25;
        public List<MaterialSpec> Materials = new List<MaterialSpec>
        {
            new MaterialSpec { Resource = "Ore", TonnesPerTonne = 1 },
        };
        public List<SubstituteSpec> Substitutes = new List<SubstituteSpec>
        {
            new SubstituteSpec { Resource = "SolidFuel", PayWith = "Ore", Factor = 2 },
            new SubstituteSpec { Resource = "Ablator", PayWith = "Ore", Factor = 1 },
        };
        /// <summary>Resources whose definition is hidden (isVisible = false) are not materials: mods use them as internal
        /// state (Kerbalism's processes: _FuelCell, _Scrubber, ...). Left out of cost, checks, charging and refunds.</summary>
        public bool IgnoreHiddenResources = true;
        /// <summary>Resources that intakes collect from the surroundings (any part's ModuleResourceIntake: IntakeAir, CRP's
        /// IntakeAtm and IntakeLqd) are not materials: an intake's buffer refills itself and no tank stores them.</summary>
        public bool IgnoreIntakeResources = true;
        /// <summary>More resources to leave out, by name (IGNORE_RESOURCE nodes).</summary>
        public List<string> IgnoredResources = new List<string>();
        /// <summary>Resources named by some part's KSPSHIPYARD_COST (PLAN §9.4): always materials, like those of MATERIAL nodes.</summary>
        public HashSet<string> PartCostResources = new HashSet<string>();
    }

    /// <summary>The design's contained resources split by the SUBSTITUTE rules.</summary>
    public sealed class SubstituteResult
    {
        /// <summary>Contained resources taken as they are from the construction craft.</summary>
        public Dictionary<string, double> Direct { get; } = new Dictionary<string, double>();
        /// <summary>PayWith resource → units charged for substituted resources.</summary>
        public Dictionary<string, double> Charged { get; } = new Dictionary<string, double>();
        /// <summary>Substituted resource → the rule applied (for display).</summary>
        public Dictionary<string, SubstituteSpec> Rules { get; } = new Dictionary<string, SubstituteSpec>();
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
        public bool NeedsConfirmation => Lost.Count > 0 || PartsLost.Count > 0;
        /// <summary>Ingredient parts (by part name) that no cargo container has room for; only positive counts.</summary>
        public Dictionary<string, int> PartsLost { get; } = new Dictionary<string, int>();

        /// <summary>True when this plan loses nothing beyond what <paramref name="accepted"/> does.</summary>
        public bool NoWorseThan(RefundPlan accepted)
        {
            foreach (var kv in Lost)
                if (!accepted.Lost.TryGetValue(kv.Key, out double l) || kv.Value > l + 1e-3) return false;
            foreach (var kv in PartsLost)
                if (!accepted.PartsLost.TryGetValue(kv.Key, out int n) || kv.Value > n) return false;
            return true;
        }
    }

    /// <summary>Job cost, work and time formulas (PLAN §9). Pure functions.</summary>
    public static class JobRules
    {
        /// <summary>Amounts below this are treated as zero (floating-point noise in resource amounts).</summary>
        public const double AmountEpsilon = 1e-6;

        /// <param name="density">Resource name → tonnes per unit (KSP PartResourceDefinition.density).</param>
        /// <param name="errorText">Localised text for an error: (code, resource) where code is NoResource, OneOf or Massless.</param>
        public static MaterialCostResult MaterialCost(ShipyardSettings s, double dryMass, Func<string, double> density, Func<string, string, string> errorText = null)
        {
            var r = new MaterialCostResult();
            var errors = new List<string>();
            foreach (var m in s.Materials)
            {
                if (string.IsNullOrEmpty(m.Resource)) { errors.Add(errorText?.Invoke("NoResource", "") ?? "MATERIAL without resource"); continue; }
                double units;
                if (m.TonnesPerTonne.HasValue == m.UnitsPerTonne.HasValue)
                {
                    errors.Add(errorText?.Invoke("OneOf", m.Resource) ?? $"MATERIAL {m.Resource}: set exactly one of tonnesPerTonne or unitsPerTonne");
                    continue;
                }
                if (m.UnitsPerTonne.HasValue)
                    units = m.UnitsPerTonne.Value * dryMass;
                else
                {
                    double d = density(m.Resource);
                    if (!(d > 0))
                    {
                        errors.Add(errorText?.Invoke("Massless", m.Resource) ?? $"MATERIAL {m.Resource}: massless resource needs unitsPerTonne");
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

        /// <summary>
        /// True for a resource that is not a construction material: listed in IGNORE_RESOURCE, or (with ignoreHiddenResources)
        /// hidden by its definition. <paramref name="hidden"/> is the definition's !isVisible (false for an unknown resource).
        /// </summary>
        public static bool IsIgnoredResource(ShipyardSettings s, string name, bool hidden) => IsIgnoredResource(s, name, hidden, false);

        /// <param name="intake">The resource is collected by an intake (some part's ModuleResourceIntake names it).</param>
        public static bool IsIgnoredResource(ShipyardSettings s, string name, bool hidden, bool intake)
        {
            if (string.IsNullOrEmpty(name)) return true;
            if (s?.PartCostResources != null && s.PartCostResources.Contains(name)) return false;
            if (s?.IgnoredResources != null && s.IgnoredResources.Contains(name)) return true;
            if (s?.Materials != null) foreach (var m in s.Materials) if (m?.Resource == name) return false;   // a material is never left out
            if ((s == null || s.IgnoreIntakeResources) && intake) return true;
            return (s == null || s.IgnoreHiddenResources) && hidden;
        }

        /// <summary>The amounts without ignored resources (<see cref="IsIgnoredResource"/>).</summary>
        public static Dictionary<string, double> WithoutIgnored(ShipyardSettings s, IReadOnlyDictionary<string, double> amounts, Func<string, bool> hidden, Func<string, bool> intake = null)
        {
            var r = new Dictionary<string, double>();
            if (amounts == null) return r;
            foreach (var kv in amounts)
                if (!IsIgnoredResource(s, kv.Key, hidden != null && hidden(kv.Key), intake != null && intake(kv.Key))) r[kv.Key] = kv.Value;
            return r;
        }

        /// <summary>Splits contained resources: those with a SUBSTITUTE rule are charged as Factor·units of PayWith.</summary>
        public static SubstituteResult ApplySubstitutes(ShipyardSettings s, IReadOnlyDictionary<string, double> contained)
        {
            var r = new SubstituteResult();
            if (contained == null) return r;
            foreach (var kv in contained)
            {
                SubstituteSpec rule = null;
                if (s?.Substitutes != null)
                    foreach (var sub in s.Substitutes)
                        if (sub != null && sub.Resource == kv.Key && !string.IsNullOrEmpty(sub.PayWith) && sub.PayWith != sub.Resource && sub.Factor >= 0) { rule = sub; break; }
                if (rule == null)
                {
                    r.Direct.TryGetValue(kv.Key, out double d);
                    r.Direct[kv.Key] = d + kv.Value;
                    continue;
                }
                r.Rules[kv.Key] = rule;
                r.Charged.TryGetValue(rule.PayWith, out double prev);
                r.Charged[rule.PayWith] = prev + rule.Factor * kv.Value;
            }
            return r;
        }

        /// <summary>Total job cost with SUBSTITUTE rules: materials + directly taken contained resources + substitutes.</summary>
        public static Dictionary<string, double> TotalCost(IReadOnlyDictionary<string, double> materials, SubstituteResult contained)
        {
            var t = TotalCost(materials, (IReadOnlyDictionary<string, double>)contained.Direct);
            foreach (var kv in contained.Charged)
            {
                t.TryGetValue(kv.Key, out double prev);
                t[kv.Key] = prev + kv.Value;
            }
            return t;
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

        /// <summary>
        /// Refit (PLAN §14, pay the difference): what the changes cost against what the removed parts give back, netted per
        /// resource. Positive differences are charged, negative ones refunded; amounts below <see cref="AmountEpsilon"/> drop.
        /// </summary>
        public static void NetDifference(IReadOnlyDictionary<string, double> charge, IReadOnlyDictionary<string, double> refund,
            out Dictionary<string, double> netCharge, out Dictionary<string, double> netRefund)
        {
            netCharge = new Dictionary<string, double>();
            netRefund = new Dictionary<string, double>();
            var keys = new HashSet<string>();
            if (charge != null) keys.UnionWith(charge.Keys);
            if (refund != null) keys.UnionWith(refund.Keys);
            foreach (var k in keys)
            {
                double c = 0, r = 0;
                if (charge != null) charge.TryGetValue(k, out c);
                if (refund != null) refund.TryGetValue(k, out r);
                double n = c - r;
                if (n > AmountEpsilon) netCharge[k] = n;
                else if (n < -AmountEpsilon) netRefund[k] = -n;
            }
        }

        /// <summary><see cref="NetDifference(IReadOnlyDictionary{string,double},IReadOnlyDictionary{string,double},out Dictionary{string,double},out Dictionary{string,double})"/> for part counts.</summary>
        public static void NetDifference(IReadOnlyDictionary<string, int> charge, IReadOnlyDictionary<string, int> refund,
            out Dictionary<string, int> netCharge, out Dictionary<string, int> netRefund)
        {
            netCharge = new Dictionary<string, int>();
            netRefund = new Dictionary<string, int>();
            var keys = new HashSet<string>();
            if (charge != null) keys.UnionWith(charge.Keys);
            if (refund != null) keys.UnionWith(refund.Keys);
            foreach (var k in keys)
            {
                int c = 0, r = 0;
                if (charge != null) charge.TryGetValue(k, out c);
                if (refund != null) refund.TryGetValue(k, out r);
                if (c > r) netCharge[k] = c - r;
                else if (r > c) netRefund[k] = r - c;
            }
        }

        /// <summary>Engineer-hours: workBaseHours + workHoursPerTonne·dryMass + workHoursPerPart·partCount.</summary>
        public static double WorkHours(ShipyardSettings s, double dryMass, int partCount) =>
            s.WorkBaseHours + s.WorkHoursPerTonne * dryMass + s.WorkHoursPerPart * partCount;

        /// <summary>True when any of the kerbal's experience effects is a builder skill.</summary>
        public static bool HasBuilderSkill(ShipyardSettings s, IEnumerable<string> effects)
        {
            foreach (var e in effects) if (s.BuilderSkills.Contains(e)) return true;
            return false;
        }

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
