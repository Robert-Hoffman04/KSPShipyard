using System;
using System.Collections.Generic;

namespace KSPShipyard.Geometry
{
    /// <summary>One RESOURCE in a part's KSPSHIPYARD_COST node; the amounts add up.</summary>
    public sealed class PartCostResource
    {
        public string Name;
        public double PerTonne, PerVolume, PerArea, PerPart;
    }

    /// <summary>One PART (ingredient) in a part's KSPSHIPYARD_COST node.</summary>
    public sealed class PartCostIngredient
    {
        public string Name;
        public int Count = 1;
    }

    /// <summary>A part's KSPSHIPYARD_COST (PLAN §9.4).</summary>
    public sealed class PartCostSpec
    {
        public bool ReplaceDefault;
        public double WorkHours;
        public double? Area, Volume;
        public List<PartCostResource> Resources = new List<PartCostResource>();
        public List<PartCostIngredient> Parts = new List<PartCostIngredient>();
        /// <summary>Config problems (localised): the part can't be built while there are any.</summary>
        public List<string> Errors = new List<string>();

        public bool NeedsArea { get { foreach (var r in Resources) if (r.PerArea > 0) return true; return false; } }
        public bool NeedsVolume { get { foreach (var r in Resources) if (r.PerVolume > 0) return true; return false; } }
    }

    /// <summary>A container's free room for a cargo refund.</summary>
    public sealed class CargoSpace
    {
        public int EmptySlots;
        public double FreeVolume = double.PositiveInfinity, FreeMass = double.PositiveInfinity;
        public List<CargoStack> Stacks = new List<CargoStack>();
    }

    /// <summary>A partly filled stack. Slot is negative for one this refund starts: the nth new slot of its container is -n.</summary>
    public sealed class CargoStack
    {
        public string Key;
        public int Free;
        public int Slot;
    }

    /// <summary>Parts to put back: Quantity parts of one kind (Key: part and variant).</summary>
    public sealed class CargoItem
    {
        public string Key;
        public int Quantity;
        public int StackSize = 1;
        public double Volume, Mass;
        /// <summary>False for a part that can't be stored at all (its mod is gone).</summary>
        public bool Storable = true;
    }

    public sealed class CargoPlacement
    {
        public int Item, Space, Slot, Count;
        /// <summary>True when this placement starts the slot.</summary>
        public bool NewSlot;
    }

    public sealed class CargoPlan
    {
        public List<CargoPlacement> Placements = new List<CargoPlacement>();
        /// <summary>Per item: how many don't fit.</summary>
        public int[] Left = new int[0];
    }

    /// <summary>Per-part construction costs and cargo refunds (PLAN §9.4). Pure functions.</summary>
    public static class PartCostRules
    {
        /// <summary>KSP turns '_' in part names into '.'.</summary>
        public static string NormalizePartName(string name) => name?.Trim().Replace('_', '.');

        /// <summary>Units of each resource for one part. Area and volume already include the part's scale.</summary>
        public static Dictionary<string, double> Resources(PartCostSpec spec, double dryMass, double area, double volume)
        {
            var r = new Dictionary<string, double>();
            foreach (var c in spec.Resources)
            {
                double units = c.PerTonne * dryMass + c.PerVolume * volume + c.PerArea * area + c.PerPart;
                r.TryGetValue(c.Name, out double prev);
                r[c.Name] = prev + units;
            }
            return r;
        }

        /// <summary>Surface and volume of the convex hull of the points; zero for fewer than four or flat point sets.</summary>
        public static void HullMeasure(IReadOnlyList<Vec3> points, out double area, out double volume)
        {
            area = volume = 0;
            if (points == null || points.Count < 4) return;
            var h = ConvexHull3D.Build(points, 1e-4);
            if (!h.Ok) return;
            for (int i = 0; i + 2 < h.Triangles.Count; i += 3)
            {
                Vec3 a = h.Vertices[h.Triangles[i]], b = h.Vertices[h.Triangles[i + 1]], c = h.Vertices[h.Triangles[i + 2]];
                area += 0.5 * Vec3.Cross(b - a, c - a).Length;
                // Relative to a hull vertex, so a part far from its origin loses no precision.
                volume += Vec3.Dot(a - h.Vertices[0], Vec3.Cross(b - h.Vertices[0], c - h.Vertices[0])) / 6;
            }
            volume = Math.Abs(volume);
        }

        /// <summary>Where a cargo refund goes: existing stacks of the same kind first, then empty slots, within every container's
        /// volume and mass limits; the bulkiest parts first. The spaces are used up.</summary>
        public static CargoPlan Fit(IList<CargoSpace> spaces, IList<CargoItem> items)
        {
            var plan = new CargoPlan { Left = new int[items.Count] };
            var order = new List<int>();
            for (int i = 0; i < items.Count; i++) order.Add(i);
            order.Sort((a, b) => { int c = items[b].Volume.CompareTo(items[a].Volume); return c != 0 ? c : a.CompareTo(b); });
            var started = new int[spaces.Count];
            foreach (int i in order)
            {
                var it = items[i];
                int left = it.Quantity;
                if (it.Storable)
                    for (int s = 0; s < spaces.Count && left > 0; s++)
                    {
                        var sp = spaces[s];
                        foreach (var st in sp.Stacks)
                        {
                            if (left <= 0) break;
                            if (st.Key != it.Key || st.Free <= 0 || it.StackSize <= 1) continue;
                            int n = Math.Min(Math.Min(left, st.Free), Room(sp, it));
                            if (n <= 0) continue;
                            st.Free -= n;
                            Use(sp, it, n);
                            left -= n;
                            plan.Placements.Add(new CargoPlacement { Item = i, Space = s, Slot = st.Slot, Count = n });
                        }
                    }
                if (it.Storable)
                    for (int s = 0; s < spaces.Count && left > 0; s++)
                    {
                        var sp = spaces[s];
                        while (left > 0 && sp.EmptySlots > 0)
                        {
                            int n = Math.Min(Math.Min(left, Math.Max(1, it.StackSize)), Room(sp, it));
                            if (n <= 0) break;
                            sp.EmptySlots--;
                            int slot = -(++started[s]);
                            Use(sp, it, n);
                            left -= n;
                            plan.Placements.Add(new CargoPlacement { Item = i, Space = s, Slot = slot, Count = n, NewSlot = true });
                            if (n < it.StackSize) sp.Stacks.Add(new CargoStack { Key = it.Key, Free = it.StackSize - n, Slot = slot });
                        }
                    }
                plan.Left[i] = left;
            }
            return plan;
        }

        private static int Room(CargoSpace sp, CargoItem it)
        {
            double n = int.MaxValue;
            if (it.Volume > 0) n = Math.Min(n, Math.Floor((sp.FreeVolume + 1e-4) / it.Volume));
            if (it.Mass > 0) n = Math.Min(n, Math.Floor((sp.FreeMass + 1e-6) / it.Mass));
            return (int)Math.Max(0, Math.Min(int.MaxValue, n));
        }

        private static void Use(CargoSpace sp, CargoItem it, int n)
        {
            sp.FreeVolume -= it.Volume * n;
            sp.FreeMass -= it.Mass * n;
        }
    }
}
