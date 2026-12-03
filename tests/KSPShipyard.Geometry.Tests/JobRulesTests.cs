using System.Collections.Generic;
using Xunit;

namespace KSPShipyard.Geometry.Tests
{
    public class JobRulesTests
    {
        private static double Density(string r) => r == "Ore" ? 0.01 : r == "LiquidFuel" ? 0.005 : 0;

        [Fact]
        public void DefaultWorkMatchesCfgComment()
        {
            Assert.Equal(75, JobRules.WorkHours(new ShipyardSettings(), 10, 30), 9);
        }

        [Fact]
        public void OreDensityConversion()
        {
            var r = JobRules.MaterialCost(new ShipyardSettings(), 1, Density);
            Assert.True(r.Ok);
            Assert.Equal(100, r.Amounts["Ore"], 9);
            Assert.Equal(1240, JobRules.MaterialCost(new ShipyardSettings(), 12.4, Density).Amounts["Ore"], 6);
        }

        [Fact]
        public void MasslessNeedsUnitsPerTonne()
        {
            var s = new ShipyardSettings();
            s.Materials.Add(new MaterialSpec { Resource = "ElectricCharge", TonnesPerTonne = 1 });
            var r = JobRules.MaterialCost(s, 2, Density);
            Assert.False(r.Ok);
            Assert.Contains("ElectricCharge", r.Error);
            Assert.Empty(r.Amounts);

            s.Materials[1] = new MaterialSpec { Resource = "ElectricCharge", UnitsPerTonne = 50 };
            r = JobRules.MaterialCost(s, 2, Density);
            Assert.True(r.Ok);
            Assert.Equal(100, r.Amounts["ElectricCharge"], 9);
            Assert.Equal(200, r.Amounts["Ore"], 9);

            s.Materials[1] = new MaterialSpec { Resource = "X" };
            Assert.False(JobRules.MaterialCost(s, 2, Density).Ok);
        }

        [Fact]
        public void BuilderSkillDecidesWhoBuilds()
        {
            var s = new ShipyardSettings();
            Assert.True(JobRules.HasBuilderSkill(s, new[] { "GeeForceTolerance", "RepairSkill" }));   // Engineer, MKS Mechanic
            Assert.True(JobRules.HasBuilderSkill(s, new[] { "ConverterSkill", "FundsBoost" }));       // MKS Technician
            Assert.False(JobRules.HasBuilderSkill(s, new[] { "ScienceSkill", "AutopilotSkill" }));
            Assert.False(JobRules.HasBuilderSkill(s, new string[0]));
        }

        [Fact]
        public void TotalCostMerges()
        {
            var t = JobRules.TotalCost(new Dictionary<string, double> { ["Ore"] = 100 },
                new Dictionary<string, double> { ["Ore"] = 50, ["LiquidFuel"] = 360 });
            Assert.Equal(150, t["Ore"]);
            Assert.Equal(360, t["LiquidFuel"]);
            Assert.Equal(2, t.Count);
        }

        [Fact]
        public void RateProgressAndEstimate()
        {
            var s = new ShipyardSettings();
            double rate = JobRules.Rate(s, new[] { 0, 2, 5 });
            Assert.Equal(1 + 3 + 6, rate);
            Assert.Equal(0, JobRules.Rate(s, new int[0]));

            double done = JobRules.Advance(0, 75, rate, 3600);
            Assert.Equal(10, done, 9);
            Assert.Equal(6.5, JobRules.EstimatedHours(75, done, rate), 9);
            Assert.Equal(75, JobRules.Advance(done, 75, rate, 100 * 3600));
            Assert.Equal(done, JobRules.Advance(done, 75, 0, 3600));
            Assert.Equal(done, JobRules.Advance(done, 75, rate, -5));
            Assert.Equal(double.PositiveInfinity, JobRules.EstimatedHours(75, done, 0));
            Assert.Equal(0, JobRules.EstimatedHours(75, 75, 0));
        }

        [Fact]
        public void RefitNetsChargeAgainstRefund()
        {
            JobRules.NetDifference(new Dictionary<string, double> { ["Ore"] = 10, ["LiquidFuel"] = 5, ["Oxidizer"] = 3 },
                new Dictionary<string, double> { ["Ore"] = 4, ["LiquidFuel"] = 5.0000000001, ["MonoPropellant"] = 7, ["Oxidizer"] = 9 },
                out var charge, out var refund);
            Assert.Equal(6, charge["Ore"], 9);
            Assert.False(charge.ContainsKey("LiquidFuel") || refund.ContainsKey("LiquidFuel"));
            Assert.Equal(7, refund["MonoPropellant"], 9);
            Assert.Equal(6, refund["Oxidizer"], 9);
            Assert.Single(charge);
            JobRules.NetDifference(new Dictionary<string, int> { ["a"] = 2, ["b"] = 1 }, new Dictionary<string, int> { ["b"] = 3, ["c"] = 1 }, out var pc, out var pr);
            Assert.Equal(2, pc["a"]);
            Assert.Equal(2, pr["b"]);
            Assert.Equal(1, pr["c"]);
        }

        [Fact]
        public void RefundAllFits()
        {
            var plan = JobRules.RefundSplit(new Dictionary<string, double> { ["Ore"] = 100, ["LiquidFuel"] = 50 },
                new Dictionary<string, double> { ["Ore"] = 500, ["LiquidFuel"] = 50 });
            Assert.False(plan.NeedsConfirmation);
            Assert.Equal(100, plan.Refundable["Ore"]);
            Assert.Equal(50, plan.Refundable["LiquidFuel"]);
            Assert.Empty(plan.Lost);
        }

        [Fact]
        public void RefundPartialAndMissingStorage()
        {
            var plan = JobRules.RefundSplit(
                new Dictionary<string, double> { ["Ore"] = 2000, ["LiquidFuel"] = 360, ["Oxidizer"] = 10 },
                new Dictionary<string, double> { ["Ore"] = 760, ["Oxidizer"] = 10.0000000001 });
            Assert.True(plan.NeedsConfirmation);
            Assert.Equal(760, plan.Refundable["Ore"]);
            Assert.Equal(1240, plan.Lost["Ore"]);
            Assert.Equal(0, plan.Refundable["LiquidFuel"]);
            Assert.Equal(360, plan.Lost["LiquidFuel"]);
            Assert.Equal(10, plan.Refundable["Oxidizer"]);
            Assert.False(plan.Lost.ContainsKey("Oxidizer"));
        }

        [Fact]
        public void FillPutsWhatFitsInOrder()
        {
            var add = JobRules.Fill(new[] { 10.0, 0, 50 }, 40, out double left);
            Assert.Equal(new[] { 10.0, 0, 30 }, add);
            Assert.Equal(0, left);
            add = JobRules.Fill(new[] { 10.0, 5 }, 40, out left);
            Assert.Equal(new[] { 10.0, 5 }, add);
            Assert.Equal(25, left, 9);
        }

        [Fact]
        public void StepAdvancesByRateAndCaps()
        {
            double done = 0;
            Assert.False(JobRules.Step(ref done, 10, 2, 0, 3600));   // 2 work-hours per hour for one hour
            Assert.Equal(2, done, 9);
            Assert.False(JobRules.Step(ref done, 10, 0, 3600, 7200)); // no engineers: paused
            Assert.Equal(2, done, 9);
            Assert.False(JobRules.Step(ref done, 10, 2, 7200, 3600)); // older UT: nothing
            Assert.Equal(2, done, 9);
            Assert.True(JobRules.Step(ref done, 10, 3, 0, 36000));
            Assert.Equal(10, done, 9);
            Assert.Equal(1, JobRules.Fraction(done, 10));
        }

        [Fact]
        public void RateCountsEngineerLevels()
        {
            Assert.Equal(1 + 3, JobRules.Rate(new ShipyardSettings(), new[] { 0, 2 }), 9);
        }
    
        [Fact]
        public void SolidFuelCostsTwiceItsUnitsInOreByDefault()
        {
            var s = new ShipyardSettings();
            var contained = new Dictionary<string, double> { ["SolidFuel"] = 300, ["LiquidFuel"] = 90 };
            var sub = JobRules.ApplySubstitutes(s, contained);
            Assert.False(sub.Direct.ContainsKey("SolidFuel"));
            Assert.Equal(90, sub.Direct["LiquidFuel"], 9);
            Assert.Equal(600, sub.Charged["Ore"], 9);
            Assert.Equal("Ore", sub.Rules["SolidFuel"].PayWith);
            var total = JobRules.TotalCost(new Dictionary<string, double> { ["Ore"] = 100 }, sub);
            Assert.Equal(700, total["Ore"], 9);
            Assert.False(total.ContainsKey("SolidFuel"));
            Assert.Equal(90, total["LiquidFuel"], 9);
        }

        [Fact]
        public void AblatorCostsItsUnitsInOreByDefault()
        {
            var sub = JobRules.ApplySubstitutes(new ShipyardSettings(), new Dictionary<string, double> { ["Ablator"] = 200, ["SolidFuel"] = 10 });
            Assert.Empty(sub.Direct);
            Assert.Equal(220, sub.Charged["Ore"], 9);
        }

        [Fact]
        public void SubstituteIsConfigurable()
        {
            var s = new ShipyardSettings();
            s.Substitutes.Clear();
            s.Substitutes.Add(new SubstituteSpec { Resource = "XenonGas", PayWith = "Metal", Factor = 0.5 });
            var sub = JobRules.ApplySubstitutes(s, new Dictionary<string, double> { ["SolidFuel"] = 10, ["XenonGas"] = 8 });
            Assert.Equal(10, sub.Direct["SolidFuel"], 9);
            Assert.Equal(4, sub.Charged["Metal"], 9);
            var none = JobRules.ApplySubstitutes(new ShipyardSettings { Substitutes = new List<SubstituteSpec>() }, new Dictionary<string, double> { ["SolidFuel"] = 5 });
            Assert.Equal(5, none.Direct["SolidFuel"], 9);
            Assert.Empty(none.Charged);
        }
    
        // Kerbalism processes are hidden pseudo-resources (RESOURCE_DEFINITION isVisible = false, e.g. _FuelCell).
        private static bool Hidden(string r) => r.StartsWith("_");

        [Fact]
        public void HiddenResourcesAreNotMaterials()
        {
            var s = new ShipyardSettings();
            Assert.True(s.IgnoreHiddenResources);
            Assert.True(JobRules.IsIgnoredResource(s, "_FuelCell", true));
            Assert.False(JobRules.IsIgnoredResource(s, "LiquidFuel", false));
            Assert.True(JobRules.IsIgnoredResource(s, "", false));
            var contained = new Dictionary<string, double> { ["_FuelCell"] = 1, ["_MonopropFuelCell"] = 0.5, ["Hydrogen"] = 100, ["SolidFuel"] = 10 };
            var kept = JobRules.WithoutIgnored(s, contained, Hidden);
            Assert.Equal(new[] { "Hydrogen", "SolidFuel" }, new List<string>(kept.Keys).ToArray());
            // The whole cost path: no pseudo-resource in the total, so nothing to be short of or to charge and refund.
            var total = JobRules.TotalCost(JobRules.MaterialCost(s, 1, Density).Amounts, JobRules.ApplySubstitutes(s, kept));
            Assert.False(total.ContainsKey("_FuelCell"));
            Assert.Equal(100 + 20, total["Ore"], 9);
            Assert.Equal(100, total["Hydrogen"], 9);
        }

        [Fact]
        public void IgnoreRulesAreConfigurable()
        {
            var s = new ShipyardSettings { IgnoreHiddenResources = false };
            Assert.False(JobRules.IsIgnoredResource(s, "_FuelCell", true));
            s.IgnoredResources.Add("IntakeAir");
            Assert.True(JobRules.IsIgnoredResource(s, "IntakeAir", false));
            var kept = JobRules.WithoutIgnored(s, new Dictionary<string, double> { ["_FuelCell"] = 1, ["IntakeAir"] = 2 }, Hidden);
            Assert.Equal(new[] { "_FuelCell" }, new List<string>(kept.Keys).ToArray());
            Assert.Empty(JobRules.WithoutIgnored(s, null, Hidden));
        }

        // Intake resources: what some part's ModuleResourceIntake collects (stock IntakeAir, CRP IntakeAtm and IntakeLqd).
        private static bool Intake(string r) => r == "IntakeAir" || r == "IntakeAtm" || r == "IntakeLqd";

        [Fact]
        public void IntakeResourcesAreNotMaterials()
        {
            var s = new ShipyardSettings();
            Assert.True(s.IgnoreIntakeResources);
            // IntakeAtm is visible (CRP) and IntakeAir hidden (stock): both are left out as intake resources.
            Assert.True(JobRules.IsIgnoredResource(s, "IntakeAtm", false, true));
            Assert.True(JobRules.IsIgnoredResource(s, "IntakeAir", true, true));
            Assert.True(JobRules.IsIgnoredResource(s, "IntakeLqd", false, true));
            Assert.False(JobRules.IsIgnoredResource(s, "LiquidFuel", false, false));
            var contained = new Dictionary<string, double> { ["IntakeAtm"] = 0.8, ["IntakeAir"] = 0.2, ["IntakeLqd"] = 1, ["LiquidFuel"] = 90, ["ElectricCharge"] = 50 };
            var kept = JobRules.WithoutIgnored(s, contained, r => r == "IntakeAir", Intake);
            Assert.Equal(new[] { "LiquidFuel", "ElectricCharge" }, new List<string>(kept.Keys).ToArray());
            // The whole cost path: nothing to be short of, charge or refund for the intakes.
            var total = JobRules.TotalCost(JobRules.MaterialCost(s, 1, Density).Amounts, JobRules.ApplySubstitutes(s, kept));
            Assert.False(total.ContainsKey("IntakeAtm"));
            Assert.False(total.ContainsKey("IntakeAir"));
            Assert.Equal(90, total["LiquidFuel"], 9);
            Assert.Equal(100, total["Ore"], 9);
        }

        [Fact]
        public void IntakeRuleIsConfigurableAndNeverDropsTheMaterial()
        {
            var s = new ShipyardSettings { IgnoreIntakeResources = false };
            Assert.False(JobRules.IsIgnoredResource(s, "IntakeAtm", false, true));
            // Hidden IntakeAir is still left out by the hidden rule.
            Assert.True(JobRules.IsIgnoredResource(s, "IntakeAir", true, true));
            // A material is charged even if an intake collects it or it is hidden.
            s = new ShipyardSettings();
            s.Materials[0].Resource = "IntakeAtm";
            Assert.False(JobRules.IsIgnoredResource(s, "IntakeAtm", false, true));
            Assert.False(JobRules.IsIgnoredResource(s, "IntakeAtm", true, true));
            // The three-argument form (no intake information) behaves as before.
            Assert.False(JobRules.IsIgnoredResource(new ShipyardSettings(), "IntakeAtm", false));
        }
}
}
