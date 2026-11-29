using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KSPShipyard;
using KSPShipyard.Geometry;
using TMPro;
using UnityEngine;

// 0.1.21 (BF21): KSPSHIPYARD_COST on parts: resources per mass, volume, area and part, replaceDefault, work hours, ingredient
// parts from the cargo containers (never a kerbal's inventory), bad configs, and the ingredients' charge, save/load, refund,
// refund dialog and completion.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        const string Bf21Cost = "KSPShipyardTest.CostTank", Bf21Add = "KSPShipyardTest.AddTank", Bf21Bad = "KSPShipyardTest.BadTank",
            Bf21Magnet = "KSPShipyardTest.Magnet", Bf21Battery = "batteryPack", Bf21Filler = "evaRepairKit";

        static ModuleInventoryPart Bf21Box(Vessel v) =>
            v.parts.First(p => p.partInfo.name == "KSPShipyardTest.OreCargo").FindModuleImplementing<ModuleInventoryPart>();

        static void Bf21Put(ModuleInventoryPart inv, string part, int count, int slot = -1)
        {
            if (slot < 0) slot = inv.FirstEmptySlot();
            inv.StoreCargoPartAtSlot(PartLoader.getPartInfoByName(part).partPrefab, slot);
            if (count > 1) inv.UpdateStackAmountAtSlot(slot, count);
        }

        static void Bf21Clear(Vessel v)
        {
            foreach (var inv in v.FindPartModulesImplementing<ModuleInventoryPart>())
                for (int i = 0; i < inv.InventorySlots; i++) inv.ClearPartAtSlot(i);
        }

        static void Bf21Fill(Vessel v)
        {
            foreach (var inv in v.FindPartModulesImplementing<ModuleInventoryPart>())
                for (int i = inv.FirstEmptySlot(); i >= 0; i = inv.FirstEmptySlot()) Bf21Put(inv, Bf21Filler, 4, i);
        }

        static int Bf21Count(Vessel v, string part) => CargoStore.Count(v).TryGetValue(part, out int n) ? n : 0;

        static string Bf21Contents(Vessel v) => string.Join("; ", v.FindPartModulesImplementing<ModuleInventoryPart>().Select(inv => inv.part.partInfo.name + ": "
            + string.Join(", ", inv.storedParts.Values.Select(s => s.slotIndex + "=" + s.partName + " x" + s.quantity).ToArray())).ToArray());

        static bool Near(double a, double b, double tol = 1e-6) => Math.Abs(a - b) < tol;

        ShipyardJob Bf21Job(ModuleShipyardPort port, int magnets, int batteries, string name)
        {
            var j = new ShipyardJob
            {
                State = JobState.Pending, VesselPersistentId = port.vessel.persistentId, PortPartPersistentId = port.part.persistentId,
                PortNodeId = port.DockingNode.referenceNode?.id ?? "", ShipName = name, Cost = new Dictionary<string, double> { ["LiquidFuel"] = 5 },
                WorkRequired = 1000, PartCount = 1, DryMass = 0.5, CreatedUT = Planetarium.GetUniversalTime(), Design = new ConfigNode("DESIGN"),
            };
            if (magnets > 0) j.CostParts[Bf21Magnet] = magnets;
            if (batteries > 0) j.CostParts[Bf21Battery] = batteries;
            ShipyardScenario.Instance.AddJob(j);
            bool ok = ShipyardScenario.Instance.Charge(j);
            L("made " + j.Describe() + " charged " + ok);
            return j;
        }

        static string Bf21Dialog() => ShipyardScenario.RefundDialog != null
            ? string.Join(" | ", ShipyardScenario.RefundDialog.GetComponentsInChildren<TextMeshProUGUI>(true).Select(x => x.text).ToArray()) : "";

        static bool Bf21Block(string contains) => DesignSession.Instance.BlockReasons.Any(r => r.Contains(contains));

        IEnumerator Bf21Place(string part, List<Part> made, Part on = null)
        {
            var port = Port();
            if (on == null) yield return PickAndAttach(part, h => StackNodes(h, "bottom", EditorLogic.RootPart, port.DockingNode.referenceNode.id), 0, made);
            else yield return PickAndAttach(part, h => StackNodes(h, "bottom", on, "top"), 0, made);
            DesignSession.Instance.Check();
        }

        IEnumerator Bf21Panel(string shot)
        {
            var app = ShipyardApp.Instance;
            if (app != null && app.appLauncherButton != null && !app.IsShowing) ClickLauncher(app.appLauncherButton);
            yield return Wait(1.5f, "panel");
            DesignSession.Instance.Check();
            app.Refresh();
            L("panel:\n" + app.Text);
            Shot(shot);
            yield return Wait(1, "shot");
        }

        IEnumerator Bugfix21()
        {
            const string M = "BF21";
            string craft = Path.Combine(KSPUtil.ApplicationRootPath, "saves/" + Save + "/Ships/VAB/ShipyardTestCostYard.craft");
            File.WriteAllText(craft, BuildCraft("ShipyardTestCostYard", GroundMarker, new[] { (0f, -1.5f, 0f), (120f, -1.5f, 0f), (240f, -1.5f, 0f) },
                crewAndOre: true, orePart: "KSPShipyardTest.OreCargo"));
            var settings = ShipyardConfig.Settings;

            Step(M + " cost");
            yield return LaunchYard(craft);
            var port = Port();
            var v = port.vessel;
            uint vesselId = v.persistentId;
            Bf21Clear(v);
            Bf21Put(Bf21Box(v), Bf21Magnet, 2);
            var kerbal = v.GetVesselCrew()[0];
            var own = kerbal.KerbalInventoryModule;
            if (own.FirstEmptySlot() < 0) own.ClearPartAtSlot(0);
            Bf21Put(own, Bf21Magnet, 4);
            L(M + " containers: " + Bf21Contents(v) + "; kerbal: " + own.TotalAmountOfPartStored(Bf21Magnet));
            Check(own.TotalAmountOfPartStored(Bf21Magnet) == 4 && Bf21Count(v, Bf21Magnet) == 2, M + " kerbal: 4 magnets in the kerbal's inventory don't count, the container's 2 do (" + Bf21Count(v, Bf21Magnet) + ")");
            yield return OpenByMenu(M + " cost");
            var made = new List<Part>();
            yield return Bf21Place("fuelTankSmallFlat", made);
            var c = DesignSession.Instance.Cost;
            Check(Near(c.Total["Ore"], made[0].mass * 100, 1e-3) && c.Parts.Count == 0 && c.PartResources.Count == 0 && Near(c.WorkHours, JobRules.WorkHours(settings, c.DryMass, 1)),
                M + " default: a part without the node costs as before (Ore " + c.Total["Ore"] + ", " + c.DryMass + " t, work " + c.WorkHours + ")");
            RemovePart(made[0]);
            yield return Wait(1, "removed");
            made.Clear();
            yield return Bf21Place(Bf21Cost, made);
            c = DesignSession.Instance.Cost;
            var tank = made[0];
            var ap = tank.partInfo;
            double area = PartCosts.Area(ap), volume = PartCosts.Volume(ap), mass = tank.mass;
            double h = Math.Abs(tank.FindAttachNode("top").position.y - tank.FindAttachNode("bottom").position.y);
            double cylArea = Math.PI * 1.25 * h + Math.PI * 1.25 * 1.25 / 2, cylVol = Math.PI * 0.625 * 0.625 * h;
            L(M + " size: area " + area + " (cylinder " + cylArea + "), volume " + volume + " (cylinder " + cylVol + "), height " + h);
            Check(area > cylArea * 0.75 && area < cylArea * 1.5 && volume > cylVol * 0.7 && volume < cylVol * 1.3,
                M + " size: the 1.25 m tank's area " + area.ToString("F2") + " m2 and volume " + volume.ToString("F3") + " m3 are those of its cylinder (" + cylArea.ToString("F2") + ", " + cylVol.ToString("F3") + ")");
            double got(string r) => c.Total.TryGetValue(r, out double x) ? x : 0;
            Check(Near(got("LiquidFuel"), mass * 100 + 1, 1e-4), M + " perTonne + perPart: LiquidFuel " + got("LiquidFuel"));
            Check(Near(got("Oxidizer"), volume * 10, 1e-4), M + " perVolume: Oxidizer " + got("Oxidizer"));
            Check(Near(got("MonoPropellant"), area * 0.5, 1e-4), M + " perArea: MonoPropellant " + got("MonoPropellant"));
            Check(Near(got("Ore"), 3), M + " replaceDefault + perPart: Ore " + got("Ore") + " (its " + mass + " t left out)");
            Check(Near(c.WorkHours, JobRules.WorkHours(settings, c.DryMass, 1) + 5) && Near(c.DryMass, mass, 1e-5), M + " workHours: " + c.WorkHours);
            Check(c.Parts.TryGetValue(Bf21Magnet, out int nm) && nm == 3 && c.Parts.TryGetValue(Bf21Battery, out int nb) && nb == 1 && c.MaterialError == null,
                M + " ingredients: 3 magnets (named with '_' in the config) and a battery");
            Check(!DesignSession.Instance.CanBegin && Bf21Block("Shipyard test magnet in cargo containers: need 3, have 2") && Bf21Block("need 1, have 0"),
                M + " short: Begin is blocked by the missing parts (" + string.Join(" | ", DesignSession.Instance.BlockReasons.ToArray()) + ")");
            Check(!EditorLogic.fetch.launchBtn.interactable, M + " short: the Begin button is disabled");
            yield return Bf21Panel("bf21-1-panel-short");
            Check(ShipyardApp.Instance.Text.Contains("Shipyard test magnet") && ShipyardApp.Instance.Text.Contains("3\u00a0/\u00a02") && ShipyardApp.Instance.Text.Contains("part cost"), M + " panel: shows the parts required / available");
            var made2 = new List<Part>();
            yield return Bf21Place(Bf21Add, made2, tank);
            c = DesignSession.Instance.Cost;
            var add = made2[0];
            Check(Near(got("Ore"), 3 + add.mass * 100, 1e-3) && Near(got("MonoPropellant"), area * 0.5 + 1, 1e-4) && Near(got("Oxidizer"), volume * 10 + 3.5, 1e-4),
                M + " on top: without replaceDefault the cost adds to the default, with the area and volume overrides (Ore " + got("Ore") + ", MonoPropellant " + got("MonoPropellant") + ", Oxidizer " + got("Oxidizer") + ")");
            if (add.Modules.Contains("TweakScale"))
            {
                var pw = new List<string>();
                yield return OpenPaw(add, pw);
                var se = PawItem<UIPartActionScaleEdit>(add);
                if (se != null) se.OnTap_dec();
                yield return Wait(1.5f, "rescale");
                UIPartActionController.Instance.Deselect(true);
                DesignSession.Instance.Check();
                c = DesignSession.Instance.Cost;
                double k = add.rescaleFactor / add.partInfo.partPrefab.rescaleFactor;
                Check(k < 0.99 && Near(got("MonoPropellant"), area * 0.5 + k * k, 1e-4) && Near(got("Oxidizer"), volume * 10 + 0.5 + 3 * k * k * k, 1e-4),
                    M + " TweakScale: area and volume costs follow the scale (" + k + ": MonoPropellant " + got("MonoPropellant") + ", Oxidizer " + got("Oxidizer") + ")");
            }
            else L(M + " TweakScale not installed: scale check skipped");
            var made3 = new List<Part>();
            yield return Bf21Place(Bf21Bad, made3, add);
            c = DesignSession.Instance.Cost;
            L(M + " bad config: " + c.MaterialError);
            Check(c.MaterialError != null && new[] { "NoSuchResource", "NoSuchPart", "many", "part Rockomax64_BW", "Shipyard test bad tank" }.All(c.MaterialError.Contains) && Bf21Block("NoSuchResource"),
                M + " bad config: unknown resource, unknown part, bad number and a part that isn't cargo block Begin");
            yield return Bf21Panel("bf21-2-panel-bad-config");
            DesignSession.Instance.Exit();
            yield return WaitClosed(M + " exit");
            yield return Wait(2, "flight");

            // ---------------- charged from a stack, saved, loaded, cancelled
            Step(M + " charge");
            var box = Bf21Box(v);
            Bf21Clear(v);
            Bf21Put(box, Bf21Battery, 1);
            var bat = box.storedParts[0].snapshot.resources[0];
            bat.amount = 37; bat.UpdateConfigNodeAmounts();
            Bf21Put(box, Bf21Magnet, 4);
            yield return Bf21Begin(M + " charge");
            var job = DesignSession.LastBegun;
            port = Port(); v = port.vessel; box = Bf21Box(v);
            Check(job != null && job.State == JobState.Running, M + " charge: the job runs (" + job?.Describe() + ")");
            if (job == null) yield break;
            Check(Bf21Count(v, Bf21Magnet) == 1 && Bf21Count(v, Bf21Battery) == 0 && job.LedgerParts.Sum(t => t.Quantity) == 4 && own.TotalAmountOfPartStored(Bf21Magnet) == 4,
                M + " charge: 3 of the stack of 4 magnets and the battery taken, the kerbal's untouched (" + Bf21Contents(v) + ")");
            Check(ShipyardScenario.ChargedText(job).Contains("Shipyard test magnet x3"), M + " charge: the port's Charged line lists the parts (" + ShipyardScenario.ChargedText(job) + ")");
            yield return PawShot(port.part, "bf21-3-port-menu");
            yield return Bf21SaveLoad(vesselId);
            job = JobById(job.Id); port = Port(); v = port.vessel; box = Bf21Box(v);
            var lb = job?.LedgerParts.FirstOrDefault(t => t.Name == Bf21Battery);
            Check(job != null && job.State == JobState.Running && job.LedgerParts.Sum(t => t.Quantity) == 4 && lb?.Snapshot?.GetNode("RESOURCE")?.GetValue("amount") == "37"
                && Bf21Count(v, Bf21Magnet) == 1 && job.PartCostResources.Contains("Ore") && job.CostParts[Bf21Magnet] == 3,
                M + " load: the job and the parts it took are as saved, nothing duplicated (" + Bf21Contents(v) + ")");
            if (job == null) yield break;
            var before = VesselResources(v);
            var ledger = new Dictionary<string, double>(job.Ledger);
            port.CancelConstruction();
            yield return Wait(2, "cancel");
            var after = VesselResources(v);
            var back = box.storedParts.Values.FirstOrDefault(s => s.partName == Bf21Battery) ?? v.FindPartModulesImplementing<ModuleInventoryPart>().SelectMany(i => i.storedParts.Values).FirstOrDefault(s => s.partName == Bf21Battery);
            Check(ShipyardScenario.RefundDialog == null && JobById(job.Id) == null && Bf21Count(v, Bf21Magnet) == 4 && Bf21Count(v, Bf21Battery) == 1,
                M + " cancel: everything is back without the dialog (" + Bf21Contents(v) + ")");
            Check(box.storedParts.Values.Any(s => s.partName == Bf21Magnet && s.quantity == 4), M + " cancel: the magnets rejoined their stack");
            Check(back != null && Near(back.snapshot.resources[0].amount, 37), M + " cancel: the same battery came back with its 37 units of charge (" + (back != null ? back.snapshot.resources[0].amount : -1) + ")");
            Check(ledger.All(kv => Near(after[kv.Key], before[kv.Key] + kv.Value, 1e-3)), M + " cancel: the resources are back");
            Check(Near(box.volumeCapacity, box.storedParts.Values.Sum(s => s.quantity * s.snapshot.partPrefab.FindModuleImplementing<ModuleCargoPart>().packedVolume), 1e-3),
                M + " cancel: KSP counts the container's used volume right (" + box.volumeCapacity + " L)");
            yield return PawShot(box.part, "bf21-4-container-after-cancel");

            // ---------------- short at the charge: nothing taken
            Step(M + " short at charge");
            before = VesselResources(v);
            var js = Bf21Job(port, 5, 1, M + " short");
            after = VesselResources(v);
            Check(JobById(js.Id) == null && js.State == JobState.Pending && Bf21Count(v, Bf21Magnet) == 4 && Bf21Count(v, Bf21Battery) == 1 && Near(before["LiquidFuel"], after["LiquidFuel"], 1e-3),
                M + " short: with one magnet missing nothing is taken and the job is dropped");

            // ---------------- full containers: the dialog
            Step(M + " refund dialog");
            var jd = Bf21Job(port, 4, 1, M + " full");
            Bf21Fill(v);
            string full = Bf21Contents(v);
            port.CancelConstruction();
            yield return Wait(1.5f, "dialog");
            string dlg = Bf21Dialog();
            L(M + " dialog: " + dlg);
            Check(ShipyardScenario.RefundDialog != null && dlg.Contains("Shipyard test magnet x4") && dlg.Contains(PartCosts.PartTitle(Bf21Battery) + " x1") && !dlg.Contains("units"),
                M + " full: the dialog lists exactly the parts that don't fit");
            Shot("bf21-5-refund-dialog");
            yield return Wait(1, "shot");
            yield return ClickDialog("Keep building");
            Check(JobById(jd.Id) != null && jd.LedgerParts.Sum(t => t.Quantity) == 5 && Bf21Contents(v) == full, M + " full: Keep building changes nothing");
            // One slot freed: the magnets fit there, the battery is lost; filled again while the dialog is open: it asks again.
            box = Bf21Box(v);
            box.ClearPartAtSlot(0);
            port.CancelConstruction();
            yield return Wait(1.5f, "dialog");
            dlg = Bf21Dialog();
            L(M + " one slot: " + dlg);
            Check(dlg.Contains(PartCosts.PartTitle(Bf21Battery) + " x1") != dlg.Contains("Shipyard test magnet x4"), M + " one slot: only what doesn't fit into the one free slot is listed");
            Bf21Fill(v);
            yield return ClickDialog("Cancel and lose the excess");
            dlg = Bf21Dialog();
            Check(JobById(jd.Id) != null && dlg.Contains("Shipyard test magnet x4") && dlg.Contains(PartCosts.PartTitle(Bf21Battery) + " x1"), M + " filled meanwhile: the dialog comes back with the larger loss");
            yield return ClickDialog("Keep building");
            // Volume limit: a free slot, but room for one magnet only.
            box.ClearPartAtSlot(0);
            float limit = box.packedVolumeLimit, massLimit = box.massLimit;
            box.packedVolumeLimit = 2 * 4 * 5 + 5;
            port.CancelConstruction();
            yield return Wait(1.5f, "dialog");
            dlg = Bf21Dialog();
            L(M + " volume: " + dlg);
            Check(dlg.Contains("Shipyard test magnet x3") && dlg.Contains(" x1"), M + " volume limit: only one magnet fits the container's volume");
            yield return ClickDialog("Keep building");
            box.packedVolumeLimit = limit;
            // Mass limit: room for nothing.
            box.massLimit = box.GetPartMass(PartLoader.getPartInfoByName(Bf21Filler).partPrefab) * 8 + 0.0001f;
            port.CancelConstruction();
            yield return Wait(1.5f, "dialog");
            dlg = Bf21Dialog();
            Check(dlg.Contains("Shipyard test magnet x4") && dlg.Contains(PartCosts.PartTitle(Bf21Battery) + " x1"), M + " mass limit: nothing fits");
            yield return ClickDialog("Keep building");
            box.massLimit = massLimit;
            box.packedVolumeLimit = 2 * 4 * 5 + 5;
            port.CancelConstruction();
            yield return Wait(1.5f, "dialog");
            yield return ClickDialog("Cancel and lose the excess");
            Check(JobById(jd.Id) == null && Bf21Count(v, Bf21Magnet) == 1 && Bf21Count(v, Bf21Battery) == 0 && ShipyardScenario.Events.Any(e => e.Contains("Lost (no storage)") && e.Contains("Shipyard test magnet x3")),
                M + " lossy cancel: the one magnet that fits is back, the rest is reported lost (" + Bf21Contents(v) + ")");
            box.packedVolumeLimit = limit;

            // ---------------- completion
            Step(M + " completion");
            Bf21Clear(v);
            Bf21Put(box, Bf21Battery, 1);
            Bf21Put(box, Bf21Magnet, 3);
            SetRes(v, "Ore", r => r.maxAmount);
            SetRes(v, "MonoPropellant", r => r.maxAmount);
            yield return Bf21Begin(M + " completion");
            job = DesignSession.LastBegun;
            port = Port(); v = port.vessel;
            Check(job != null && job.State == JobState.Running && Bf21Count(v, Bf21Magnet) == 0 && Bf21Count(v, Bf21Battery) == 0, M + " completion: charged a whole stack (" + Bf21Contents(v) + ")");
            if (job == null) yield break;
            job.WorkDone = job.WorkRequired;
            ShipyardScenario.Instance.StepAll();
            float t0 = Time.realtimeSinceStartup;
            while ((ShipyardSpawner.Busy || ShipyardScenario.Instance.Jobs.Contains(job)) && Time.realtimeSinceStartup - t0 < 60) yield return null;
            yield return Wait(2, "spawned");
            Check(JobById(job.Id) == null && v.parts.Any(p => p.partInfo.name == Bf21Cost) && Bf21Count(v, Bf21Magnet) == 0 && Bf21Count(v, Bf21Battery) == 0,
                M + " completion: the craft is on the port and the ingredients stay used");
            Shot("bf21-6-spawned");
            yield return Wait(1, "shot");

            // ---------------- the container vanishes while the job runs (a hand-made job on another port state)
            Step(M + " container lost");
            foreach (var p in v.parts.Where(p => p.partInfo.name == Bf21Cost).ToList()) p.Die();
            yield return Wait(2, "removed");
            Bf21Put(box, Bf21Magnet, 2);
            var jl = Bf21Job(port, 2, 0, M + " vanish");
            Bf21Clear(v);
            foreach (var inv in v.FindPartModulesImplementing<ModuleInventoryPart>()) if (inv != box) Bf21Put(inv, Bf21Filler, 4);
            box.part.Die();
            yield return Wait(2, "container gone");
            port.CancelConstruction();
            yield return Wait(1.5f, "dialog");
            dlg = Bf21Dialog();
            Check(jl.LedgerParts.Sum(t => t.Quantity) == 2 && dlg.Contains("Shipyard test magnet x2"), M + " vanish: the container is gone; the dialog names the parts before anything is lost (" + dlg + ")");
            yield return ClickDialog("Keep building");
            Check(JobById(jl.Id) != null && jl.LedgerParts.Sum(t => t.Quantity) == 2, M + " vanish: the job keeps its parts");
            foreach (var inv in v.FindPartModulesImplementing<ModuleInventoryPart>()) inv.ClearPartAtSlot(0);
            port.CancelConstruction();
            yield return Wait(2, "cancel");
            Check(JobById(jl.Id) == null && Bf21Count(v, Bf21Magnet) == 2, M + " vanish: cancelled later, the parts go into the remaining container (" + Bf21Contents(v) + ")");

            // ---------------- a job saved by an older version
            var old = new ConfigNode("JOB");
            old.AddValue("state", "Running");
            old.AddValue("workRequired", "7");
            old.AddNode("COST").AddValue("Ore", "5");
            old.AddNode("LEDGER").AddValue("Ore", "5");
            var oj = ShipyardJob.Load(old);
            var re = new ConfigNode("JOB");
            oj.Save(re);
            Check(oj.State == JobState.Running && oj.Ledger["Ore"] == 5 && oj.CostParts.Count == 0 && oj.LedgerParts.Count == 0 && oj.PartCostResources.Count == 0
                && !re.HasNode("COST_PARTS") && !re.HasNode("LEDGER_PART") && !re.HasValue("partCostResource"), M + " old save: an older job loads and saves unchanged");
            L(M + " results:\n  " + string.Join("\n  ", m4Results.ToArray()));
        }

        /// <summary>Opens the design view, puts the cost tank on the port and Begins with a real click.</summary>
        IEnumerator Bf21Begin(string tag)
        {
            yield return OpenByMenu(tag);
            var made = new List<Part>();
            yield return Bf21Place(Bf21Cost, made);
            yield return Bf21Panel("bf21-" + tag.Replace(' ', '-') + "-panel");
            Check(DesignSession.Instance.CanBegin, tag + ": Begin is enabled (" + string.Join(" | ", DesignSession.Instance.BlockReasons.ToArray()) + ")");
            yield return FocusKsp();
            yield return OsClick(ScreenCenter(EditorLogic.fetch.launchBtn.gameObject), false);
            yield return Wait(1, "begin clicked");
            if (EditorHost.Ready && DesignSession.LastBegun == null) { L(tag + ": the click on Begin did nothing"); DesignSession.Instance.BeginConstruction(); }
            yield return WaitClosed(tag + " begin");
            yield return Wait(3, "charged");
        }

        IEnumerator Bf21SaveLoad(uint vesselId)
        {
            const string save = "shipyard-bf21";
            GamePersistence.SaveGame(HighLogic.CurrentGame.Updated(), save, HighLogic.SaveFolder, SaveMode.OVERWRITE);
            var g = GamePersistence.LoadGame(save, HighLogic.SaveFolder, true, false);
            FlightDriver.StartAndFocusVessel(g, g.flightState.protoVessels.FindIndex(pv => pv.persistentId == vesselId));
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
            yield return Wait(6, "after load");
        }
    }
}
