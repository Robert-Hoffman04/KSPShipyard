using System.Collections.Generic;
using System.Linq;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>Ingredient parts a job took from one cargo slot (PLAN §9.4), with the stored part's snapshot.</summary>
    public sealed class TakenPart
    {
        public string Name = "";
        public string Variant = "";
        public int Quantity;
        /// <summary>The stored ProtoPartSnapshot, as saved by KSP; null only if a save was edited.</summary>
        public ConfigNode Snapshot;

        public void Save(ConfigNode n)
        {
            n.AddValue("name", Name);
            n.AddValue("variant", Variant);
            n.AddValue("quantity", Quantity);
            if (Snapshot != null) Snapshot.CopyTo(n.AddNode("PART"));
        }

        public static TakenPart Load(ConfigNode n)
        {
            var t = new TakenPart { Name = n.GetValue("name") ?? "", Variant = n.GetValue("variant") ?? "", Snapshot = n.GetNode("PART") };
            int.TryParse(n.GetValue("quantity"), out t.Quantity);
            return t;
        }
    }

    /// <summary>Ingredient parts in the construction craft's cargo containers (stock ModuleInventoryPart). Kerbals' own
    /// inventories never count: EVA kerbals (also in a command seat), command seats, and the crew's (kept on a separate object).</summary>
    public static class CargoStore
    {
        public static List<ModuleInventoryPart> Containers(Vessel v, ICollection<Part> exclude = null)
        {
            var r = new List<ModuleInventoryPart>();
            if (v == null || v.isEVA) return r;
            foreach (var p in v.parts)
            {
                if (p == null || p.State == PartStates.DEAD || p.isKerbalEVA() || p.isKerbalSeat() || (exclude != null && exclude.Contains(p))) continue;
                foreach (PartModule m in p.Modules)
                    if (m is ModuleInventoryPart inv && !inv.kerbalMode && inv.storedParts != null) r.Add(inv);
            }
            return r;
        }

        private static IEnumerable<StoredPart> Usable(ModuleInventoryPart inv)
        {
            foreach (var sp in inv.storedParts.Values.ToList())
                if (sp != null && sp.snapshot?.partInfo != null && sp.quantity > 0) yield return sp;
        }

        private static string NameOf(StoredPart sp) => PartCostRules.NormalizePartName(sp.partName);

        /// <summary>Part name → how many are stored.</summary>
        public static Dictionary<string, int> Count(Vessel v, ICollection<Part> exclude = null)
        {
            var r = new Dictionary<string, int>();
            foreach (var inv in Containers(v, exclude))
                foreach (var sp in Usable(inv))
                {
                    r.TryGetValue(NameOf(sp), out int n);
                    r[NameOf(sp)] = n + sp.quantity;
                }
            return r;
        }

        /// <summary>Takes the parts from the containers. All or nothing: null, with nothing changed, if any is short.</summary>
        public static List<TakenPart> Take(Vessel v, IReadOnlyDictionary<string, int> need)
        {
            var taken = new List<TakenPart>();
            var from = new List<KeyValuePair<ModuleInventoryPart, int>>();
            var containers = Containers(v);
            foreach (var kv in need)
            {
                int left = kv.Value;
                foreach (var inv in containers)
                {
                    if (left <= 0) break;
                    foreach (var sp in Usable(inv))
                    {
                        if (left <= 0) break;
                        if (NameOf(sp) != kv.Key) continue;
                        int n = System.Math.Min(left, sp.quantity);
                        var snap = new ConfigNode("PART");
                        sp.snapshot.Save(snap);
                        taken.Add(new TakenPart { Name = kv.Key, Variant = sp.variantName ?? "", Quantity = n, Snapshot = snap });
                        from.Add(new KeyValuePair<ModuleInventoryPart, int>(inv, sp.slotIndex));
                        left -= n;
                    }
                }
                if (left > 0) return null;
            }
            for (int i = 0; i < taken.Count; i++)
            {
                var inv = from[i].Key;
                int slot = from[i].Value, stored = inv.GetStackAmountAtSlot(slot);
                try
                {
                    if (stored > taken[i].Quantity) inv.UpdateStackAmountAtSlot(slot, stored - taken[i].Quantity);
                    else inv.ClearPartAtSlot(slot);
                }
                catch (System.Exception e) { Debug.LogError($"[{ShipyardVersion.Name}] cargo: a listener failed while taking {taken[i].Name}: {e}"); }
                // The ledger holds what really left the container, even if another mod's event listener threw.
                taken[i].Quantity = stored - inv.GetStackAmountAtSlot(slot);
                Debug.Log($"[{ShipyardVersion.Name}] cargo: took {taken[i].Quantity} {taken[i].Name} from {inv.part.partInfo.name} slot {slot} (had {stored}, left {inv.GetStackAmountAtSlot(slot)})");
            }
            taken.RemoveAll(t => t.Quantity <= 0);
            return taken;
        }

        private static string Key(string name, string variant) => name + "|" + variant;

        private static CargoPlan Plan(List<ModuleInventoryPart> containers, List<TakenPart> parts)
        {
            var spaces = new List<CargoSpace>();
            foreach (var inv in containers)
            {
                var s = new CargoSpace { EmptySlots = inv.TotalEmptySlots() };
                // Occupied as stock counts it (ModuleInventoryPart.UpdateCapacityValues).
                double vol = 0, mass = 0;
                foreach (var sp in Usable(inv))
                {
                    var prefab = sp.snapshot.partPrefab;
                    if (prefab == null) continue;
                    var cargo = prefab.FindModuleImplementing<ModuleCargoPart>();
                    if (cargo != null) vol += cargo.packedVolume * (double)sp.quantity;
                    mass += inv.GetPartMass(prefab) * (double)sp.quantity;
                    if (sp.CanStack && sp.quantity < sp.stackCapacity && sp.snapshot.resources.Count == 0)
                        s.Stacks.Add(new CargoStack { Key = Key(NameOf(sp), sp.variantName ?? ""), Free = sp.stackCapacity - sp.quantity, Slot = sp.slotIndex });
                }
                if (inv.HasPackedVolumeLimit) s.FreeVolume = inv.packedVolumeLimit - vol;
                if (inv.HasMassLimit) s.FreeMass = inv.massLimit - mass;
                spaces.Add(s);
            }
            var items = new List<CargoItem>();
            foreach (var t in parts)
            {
                var prefab = PartLoader.getPartInfoByName(t.Name)?.partPrefab;
                var cargo = prefab != null ? prefab.FindModuleImplementing<ModuleCargoPart>() : null;
                var it = new CargoItem { Key = Key(t.Name, t.Variant), Quantity = t.Quantity, Storable = cargo != null };
                if (cargo != null)
                {
                    it.Volume = cargo.packedVolume;
                    it.Mass = prefab.GetResourceMass() + prefab.mass;
                    it.StackSize = cargo.stackableQuantity;
                    var saved = t.Snapshot?.GetValue("moduleCargoStackableQuantity");
                    if (saved != null && int.TryParse(saved, out int sq)) it.StackSize = sq;
                    if (t.Snapshot != null && t.Snapshot.HasNode("RESOURCE")) it.StackSize = 1;
                }
                items.Add(it);
            }
            return PartCostRules.Fit(spaces, items);
        }

        /// <summary>Part name → how many would not fit back into the containers now.</summary>
        public static Dictionary<string, int> WouldLose(Vessel v, List<TakenPart> parts, ICollection<Part> exclude = null)
        {
            var lost = new Dictionary<string, int>();
            var plan = Plan(Containers(v, exclude), parts);
            for (int i = 0; i < parts.Count; i++)
            {
                if (plan.Left[i] <= 0) continue;
                lost.TryGetValue(parts[i].Name, out int n);
                lost[parts[i].Name] = n + plan.Left[i];
            }
            return lost;
        }

        /// <summary>Puts the parts back. What went back is taken off <paramref name="parts"/>: what is left there did not fit.</summary>
        public static Dictionary<string, int> Store(Vessel v, List<TakenPart> parts)
        {
            var stored = new Dictionary<string, int>();
            var containers = Containers(v);
            var plan = Plan(containers, parts);
            var newSlots = new Dictionary<string, int>();   // "container:new slot" → its real slot
            foreach (var pl in plan.Placements)
            {
                var t = parts[pl.Item];
                var inv = containers[pl.Space];
                int slot = pl.Slot, had = 0;
                try
                {
                    string id = pl.Space + ":" + pl.Slot;
                    if (pl.NewSlot)
                    {
                        slot = inv.FirstEmptySlot();
                        if (slot < 0) continue;
                        newSlots[id] = slot;
                        if (!StoreNew(inv, t, slot)) continue;
                        if (pl.Count > 1) inv.UpdateStackAmountAtSlot(slot, pl.Count);
                    }
                    else
                    {
                        if (slot < 0 && !newSlots.TryGetValue(id, out slot)) continue;
                        had = inv.GetStackAmountAtSlot(slot);
                        if (had <= 0) continue;   // its slot was not started after all
                        inv.UpdateStackAmountAtSlot(slot, had + pl.Count);
                    }
                }
                catch (System.Exception e)
                {
                    Debug.LogError($"[{ShipyardVersion.Name}] cargo: putting {t.Name} back into {inv.part.partInfo.name} failed: {e}");
                }
                // Whatever KSP did store counts as returned, so nothing can come back twice.
                int added = slot >= 0 ? inv.GetStackAmountAtSlot(slot) - had : 0;
                t.Quantity -= added;
                stored.TryGetValue(t.Name, out int n);
                stored[t.Name] = n + added;
                Debug.Log($"[{ShipyardVersion.Name}] cargo: returned {added} {t.Name} to {inv.part.partInfo.name} slot {slot}");
            }
            parts.RemoveAll(t => t.Quantity <= 0);
            return stored;
        }

        private static bool StoreNew(ModuleInventoryPart inv, TakenPart t, int slot)
        {
            var ap = PartLoader.getPartInfoByName(t.Name);
            if (ap == null) return false;
            if (t.Snapshot != null)
            {
                var snap = new ProtoPartSnapshot(t.Snapshot.CreateCopy(), null, null);
                snap.pVesselRef = inv.vessel != null ? inv.vessel.protoVessel : null;
                if (snap.partInfo != null) return inv.StoreCargoPartAtSlot(snap, slot);
            }
            return inv.StoreCargoPartAtSlot(ap.partPrefab, slot);
        }
    }
}
