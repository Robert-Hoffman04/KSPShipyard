using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace KSPShipyard.Geometry.Tests
{
    public class PartCostRulesTests
    {
        [Fact]
        public void AmountsAddUp()
        {
            var s = new PartCostSpec();
            s.Resources.Add(new PartCostResource { Name = "Ore", PerTonne = 2, PerVolume = 3, PerArea = 5, PerPart = 7 });
            s.Resources.Add(new PartCostResource { Name = "Ore", PerPart = 1 });
            s.Resources.Add(new PartCostResource { Name = "Insulation", PerArea = 2 });
            var r = PartCostRules.Resources(s, 10, 4, 0.5);
            Assert.Equal(20 + 1.5 + 20 + 7 + 1, r["Ore"], 9);
            Assert.Equal(8, r["Insulation"], 9);
            Assert.True(s.NeedsArea && s.NeedsVolume);
            Assert.Equal("a.b.c", PartCostRules.NormalizePartName(" a_b.c "));
        }

        [Fact]
        public void NamedResourceIsAlwaysAMaterial()
        {
            var s = new ShipyardSettings();
            s.IgnoredResources.Add("Glue");
            Assert.True(JobRules.IsIgnoredResource(s, "Glue", false));
            Assert.True(JobRules.IsIgnoredResource(s, "Hidden", true));
            s.PartCostResources.Add("Glue");
            s.PartCostResources.Add("Hidden");
            Assert.False(JobRules.IsIgnoredResource(s, "Glue", false, true));
            Assert.False(JobRules.IsIgnoredResource(s, "Hidden", true));
        }

        [Fact]
        public void HullMeasureBox()
        {
            var pts = new List<Vec3>();
            for (int i = 0; i < 8; i++) pts.Add(new Vec3(100 + ((i & 1) == 0 ? 0 : 2), (i & 2) == 0 ? 0 : 3, (i & 4) == 0 ? 0 : 4));
            PartCostRules.HullMeasure(pts, out double area, out double volume);
            Assert.Equal(52, area, 6);
            Assert.Equal(24, volume, 6);
            PartCostRules.HullMeasure(pts.Take(3).ToList(), out area, out volume);
            Assert.Equal(0, area + volume);
        }

        private static CargoItem Magnets(int n) => new CargoItem { Key = "magnet|", Quantity = n, StackSize = 4, Volume = 5, Mass = 0.005 };

        [Fact]
        public void FillsStacksThenSlots()
        {
            var sp = new CargoSpace { EmptySlots = 2 };
            sp.Stacks.Add(new CargoStack { Key = "magnet|", Free = 1, Slot = 3 });
            sp.Stacks.Add(new CargoStack { Key = "magnet|blue", Free = 3, Slot = 4 });
            var plan = PartCostRules.Fit(new[] { sp }, new[] { Magnets(3), Magnets(6) });
            Assert.Equal(new[] { 0, 0 }, plan.Left);
            Assert.Equal(9, plan.Placements.Sum(p => p.Count));
            Assert.Equal(new[] { 3, -1, -1, -2 }, plan.Placements.Select(p => p.Slot).ToArray());
            Assert.Equal(new[] { 1, 2, 2, 4 }, plan.Placements.Select(p => p.Count).ToArray());
            Assert.Equal(2, plan.Placements.Count(p => p.NewSlot));
        }

        [Fact]
        public void RespectsLimits()
        {
            CargoPlan Fit(CargoSpace s, params CargoItem[] i) => PartCostRules.Fit(new[] { s }, i);
            Assert.Equal(5, Fit(new CargoSpace { EmptySlots = 0 }, Magnets(5)).Left[0]);
            Assert.Equal(1, Fit(new CargoSpace { EmptySlots = 1 }, Magnets(5)).Left[0]);
            Assert.Equal(2, Fit(new CargoSpace { EmptySlots = 5, FreeVolume = 15 }, Magnets(5)).Left[0]);
            Assert.Equal(4, Fit(new CargoSpace { EmptySlots = 5, FreeMass = 0.0051 }, Magnets(5)).Left[0]);
            Assert.Equal(5, Fit(new CargoSpace { EmptySlots = 5, FreeVolume = -3 }, Magnets(5)).Left[0]);
            var gone = Magnets(2); gone.Storable = false;
            Assert.Equal(2, Fit(new CargoSpace { EmptySlots = 5 }, gone).Left[0]);
            // The bulky part first, so it isn't squeezed out.
            var big = new CargoItem { Key = "big|", Quantity = 1, Volume = 90 };
            Assert.Equal(new[] { 3, 0 }, Fit(new CargoSpace { EmptySlots = 5, FreeVolume = 100 }, Magnets(5), big).Left);
        }

        [Fact]
        public void RefundPlanWithParts()
        {
            var a = new RefundPlan();
            Assert.False(a.NeedsConfirmation);
            a.PartsLost["magnet"] = 2;
            Assert.True(a.NeedsConfirmation);
            var b = new RefundPlan();
            Assert.True(b.NoWorseThan(a));
            b.PartsLost["magnet"] = 3;
            Assert.False(b.NoWorseThan(a));
            b.PartsLost["magnet"] = 2;
            b.Lost["Ore"] = 1;
            Assert.False(b.NoWorseThan(a));
        }
    }
}
