using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>Cost and requirement summary of a craft (PLAN §8, §9.1).</summary>
    public sealed class DesignCost
    {
        public int PartCount;
        public double DryMass;
        public Dictionary<string, double> Materials = new Dictionary<string, double>();
        public Dictionary<string, double> Contained = new Dictionary<string, double>();
        /// <summary>Contained resources split by the SUBSTITUTE rules (SolidFuel → Ore ×2, Ablator → Ore ×1 by default).</summary>
        public SubstituteResult Substitutes = new SubstituteResult();
        /// <summary>The parts' own costs (KSPSHIPYARD_COST, PLAN §9.4): resources, ingredient parts by name, work, and the dry
        /// mass that replaceDefault leaves out of <see cref="Materials"/>.</summary>
        public Dictionary<string, double> PartResources = new Dictionary<string, double>();
        public Dictionary<string, int> Parts = new Dictionary<string, int>();
        public double PartWorkHours;
        public double ReplacedMass;
        public Dictionary<string, double> Total = new Dictionary<string, double>();
        public string MaterialError;
        public double WorkHours;
        public double Rate;
        public double EstimatedHours;
    }

    /// <summary>A craft's construction cost (PLAN §9.1): materials, contained resources, part costs and work.</summary>
    public static class CostCalc
    {
        private static readonly System.Reflection.FieldInfo[] crewMassFields = new[] { "kerbalMass", "kerbalInventoryMass", "kerbalResourceMass" }
            .Select(n => HarmonyLib.AccessTools.Field(typeof(Part), n)).Where(f => f != null).ToArray();

        /// <summary>What a part's mass holds for its crew (kerbals, their inventories and EVA resources), in t.</summary>
        public static float CrewMass(Part p)
        {
            float m = 0f;
            foreach (var f in crewMassFields) m += (float)f.GetValue(p);
            return System.Math.Max(0f, System.Math.Min(m, p.mass));
        }

        public static DesignCost ComputeCost(List<Part> parts)
        {
            var s = ShipyardConfig.Settings;
            var c = new DesignCost { PartCount = parts.Count };
            var partErrors = new List<string>();
            foreach (var p in parts)
            {
                // As the editor does it (ShipConstruct.GetShipMass): Part.UpdateMass, then the part's mass (prefab plus what the
                // modules add: variants, B9, TweakScale).
                p.UpdateMass();
                // Crew are not built: Part.UpdateMass adds the seated kerbals, their inventories and EVA resources to the
                // part's mass (internal kerbal*Mass fields), and when that happens differs (the editor applies it late), so an
                // unchanged refit looked heavier. Only the hardware counts.
                float m = p.mass - CrewMass(p);
                c.DryMass += m;
                if (PartCosts.Add(p, c, partErrors)) c.ReplacedMass += m;
                foreach (var r in p.Resources)
                {
                    // Not materials: hidden pseudo-resources (Kerbalism processes) and IGNORE_RESOURCE (PLAN §9.1).
                    if (r.amount <= 0 || ShipyardConfig.Ignored(r.resourceName)) continue;
                    c.Contained.TryGetValue(r.resourceName, out double prev);
                    c.Contained[r.resourceName] = prev + r.amount;
                }
            }
            var mat = JobRules.MaterialCost(s, System.Math.Max(0, c.DryMass - c.ReplacedMass), name => PartResourceLibrary.Instance?.GetDefinition(name)?.density ?? 0,
                (code, res) => Loc.T(code == "NoResource" ? "#KSPShipyard_MaterialError_NoResource"
                    : code == "OneOf" ? "#KSPShipyard_MaterialError_OneOf" : "#KSPShipyard_MaterialError_Massless", res));
            c.MaterialError = partErrors.Count == 0 ? mat.Error : string.Join("; ", (mat.Error != null ? new[] { mat.Error } : new string[0]).Concat(partErrors).ToArray());
            c.Materials = mat.Amounts;
            if (c.ReplacedMass > 0)
                foreach (var k in c.Materials.Where(kv => kv.Value <= JobRules.AmountEpsilon).Select(kv => kv.Key).ToList()) c.Materials.Remove(k);
            c.Substitutes = JobRules.ApplySubstitutes(s, c.Contained);
            c.Total = JobRules.TotalCost(JobRules.TotalCost(c.Materials, c.Substitutes), c.PartResources);
            c.WorkHours = parts.Count == 0 ? 0 : JobRules.WorkHours(s, c.DryMass, c.PartCount) + c.PartWorkHours;
            c.Rate = JobRules.Rate(s, new int[0]);
            c.EstimatedHours = JobRules.EstimatedHours(c.WorkHours, 0, c.Rate);
            return c;
        }



        /// <summary>A kerbal who can build: their profession has one of the BUILDER_SKILLS effects (never its name: mods add
        /// professions, and ExperienceTrait.TypeName is the localised title).</summary>
        public static bool IsEngineer(ProtoCrewMember crew)
        {
            var trait = crew?.experienceTrait;
            if (trait == null) return false;
            return JobRules.HasBuilderSkill(ShipyardConfig.Settings,
                trait.Effects.Where(e => e != null).Select(e => e.Name)
                    .Concat(trait.Config?.Effects?.Where(e => e != null).Select(e => e.Name) ?? Enumerable.Empty<string>()));
        }
    }
}
