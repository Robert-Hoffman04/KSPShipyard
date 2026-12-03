using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using KSPShipyard;
using UnityEngine;
using UnityEngine.UI;

// 0.1.29 (BF29, GitHub issue #4, PLAN §14): refit of a ship docked to a build port. Run with shipyard-dev-bugfix29.
// A ship (FL-T100 + Mk1 crew cabin) is built and spawned on the yard's port; then, with real clicks on the port's part menu:
// a refit refused for lack of seats, a refit opened and exited (crew and ship back), a refit with a removed part, an added part
// and a drained tank whose refund doesn't fit (the dialog: Keep designing, then Begin and lose the excess), the original ship
// removed into the job, Cancel putting it back exactly, and a second refit completed on the port.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        const string Bf29Tank = "fuelTankSmallFlat", Bf29Cabin = "MK1CrewCabin", Bf29Pod = "mk1pod.v2";

        static double Res(IEnumerable<Part> parts, string r) => parts.Where(p => p != null).Sum(p => p.Resources.Contains(r) ? p.Resources[r].amount : 0);

        static Part OnPort(ModuleShipyardPort port) => RefitState.FindOther(port);

        IEnumerator Bf29Click(ModuleShipyardPort port, Func<string, bool> match, string tag)
        {
            // A view where the port itself is the first thing under the cursor (a docked ship can hide it).
            var views = new[] { (0.3f, 2.2f), (0.3f, 0.6f), (0.3f, 3.8f), (0.3f, 5.4f), (-0.4f, 2.2f), (0.9f, 2.2f), (-0.4f, 0.6f), (0.9f, 3.8f) };
            foreach (var (pitch, hdg) in views)
            {
                Cam(14, pitch, hdg);
                yield return Wait(1, "flight camera");
                var cam = FlightCamera.fetch.mainCamera;
                var ray = cam.ScreenPointToRay(cam.WorldToScreenPoint(port.part.transform.position));
                if (Physics.Raycast(ray, out var hit, 200f, ~0, QueryTriggerInteraction.Ignore) && hit.collider.GetComponentInParent<Part>() == port.part) break;
            }
            yield return Wait(1, "flight camera");
            var got = new List<string>();
            yield return PawButton(WorldToScreen, port.part, match, tag, got);
            Check(got.Count > 0, tag + ": a real click on the port's part menu entry (" + string.Join(", ", got.ToArray()) + ")");
        }

        static Button DialogButton(PopupDialog d, string text) =>
            d == null ? null : d.GetComponentsInChildren<Button>(true).FirstOrDefault(b => b.GetComponentsInChildren<TMPro.TextMeshProUGUI>(true).Any(t => t.text.Contains(text)));

        IEnumerator Bf29Changes(string tag, ModuleShipyardPort port, double tankFuel)
        {
            var el = EditorLogic.fetch;
            var tank = el.ship.parts.FirstOrDefault(p => p.partInfo.name == Bf29Tank);
            var cabin = el.ship.parts.FirstOrDefault(p => p.partInfo.name == Bf29Cabin);
            Check(tank != null && cabin != null, tag + ": the docked ship is the design (" + string.Join(", ", el.ship.parts.Select(p => p.partInfo.name + "#" + p.craftID).ToArray()) + ")");
            if (tank == null || cabin == null) yield break;
            tank.Resources["LiquidFuel"].amount = tankFuel;
            RemovePart(cabin);
            yield return Wait(1, "removed");
            var made = new List<Part>();
            yield return PickAndAttach(Bf29Pod, h => StackNodes(h, "bottom", tank, "top"), 0, made);
            foreach (var r in made[0].Resources) r.amount = 0;   // the yard has no MonoPropellant
            DesignSession.Instance.Check();
            yield return Wait(1, "checked");
        }

        IEnumerator Bugfix29(string yardCraft)
        {
            const string M = "BF29";
            Step(M + " build the ship");
            yield return LaunchYard(yardCraft);
            yield return FocusKsp();
            var port = Port();
            var yard = port.vessel;
            // Test setup: a bigger Ore store (the crew cabin needs more Ore than the test yard's radial tank holds).
            foreach (var p in yard.parts) if (p.Resources.Contains("Ore")) { p.Resources["Ore"].maxAmount = 400; p.Resources["Ore"].amount = 300; }
            port.DesignCraftHere();
            yield return WaitReady(M + " design");
            var made = new List<Part>();
            yield return PickAndAttach(Bf29Tank, h => StackNodes(h, "bottom", EditorLogic.RootPart, port.DockingNode.referenceNode.id), 0, made);
            var dTank = made[0];
            yield return PickAndAttach(Bf29Cabin, h => StackNodes(h, "bottom", dTank, "top"), 0, made);
            DesignSession.Instance.Check();
            L(M + " build: " + string.Join(" | ", DesignSession.Instance.BlockReasons.ToArray()));
            EditorLogic.fetch.launchBtn.onClick.Invoke();
            yield return WaitClosed(M + " begin");
            yield return Wait(3, "charged");
            var job = DesignSession.LastBegun;
            Check(job != null && job.State == JobState.Running, M + ": the ship's job runs (" + job?.Describe() + ")");
            if (job == null) yield break;
            job.WorkDone = job.WorkRequired;
            ShipyardScenario.Instance.StepAll();
            float t0 = Time.realtimeSinceStartup;
            while ((ShipyardSpawner.Busy || ShipyardScenario.Instance.Jobs.Contains(job)) && Time.realtimeSinceStartup - t0 < 60) yield return null;
            yield return Wait(3, "spawned");
            var ship = ShipyardSpawner.Last.Parts.Where(p => p != null).ToList();
            var cabin = ship.FirstOrDefault(p => p.partInfo.name == Bf29Cabin);
            var tank = ship.FirstOrDefault(p => p.partInfo.name == Bf29Tank);
            Check(cabin != null && tank != null && OnPort(port) == tank, M + ": the ship is on the port (" + port.DockingNode.state + ")");
            if (cabin == null || tank == null) yield break;
            int yardParts = yard.parts.Count - ship.Count;
            var yardPod = yard.parts.First(p => p.partInfo.name == "mk1pod.v2" && !ship.Contains(p));
            var engineer = yardPod.protoModuleCrew.FirstOrDefault();

            // ---------------- refused: two kerbals aboard the ship, one free seat on the yard
            Step(M + " refused");
            var guest = HighLogic.CurrentGame.CrewRoster.GetNewKerbal(ProtoCrewMember.KerbalType.Crew);
            KerbalRoster.SetExperienceTrait(guest, "Pilot");
            yardPod.RemoveCrewmember(engineer);
            cabin.AddCrewmember(engineer);
            cabin.AddCrewmember(guest);
            Vessel.CrewWasModified(yard);
            yield return Wait(2, "crew");
            L(M + ": cabin crew [" + string.Join(", ", cabin.protoModuleCrew.Select(c => c.name).ToArray()) + "], yard pod crew " + yardPod.protoModuleCrew.Count);
            yield return Bf29Click(port, t => t.StartsWith("Refit"), M + " refused");
            yield return Wait(1, "message");
            var msg = FindText(t => t.Contains("Can't refit"));
            Check(!EditorHost.Hosting && msg != null && msg.text.Contains("seats"), M + ": refused with a message (" + (msg != null ? msg.text : "none") + ")");
            Shot("bf29-refused");
            yield return Wait(4, "message gone");
            cabin.RemoveCrewmember(guest);
            guest.rosterStatus = ProtoCrewMember.RosterStatus.Available;
            HighLogic.CurrentGame.CrewRoster.Remove(guest.name);
            Vessel.CrewWasModified(yard);
            yield return Wait(2, "crew");

            // ---------------- open and Exit: everything as before
            Step(M + " exit");
            int seat = engineer.seatIdx;
            yield return Bf29Click(port, t => t.StartsWith("Refit"), M + " open");
            yield return WaitReady(M + " open");
            var s = DesignSession.Instance;
            var el = EditorLogic.fetch;
            Check(s.Refit != null && el.ship.parts.Count == 3 && el.ship.parts.Count(p => p.partInfo.name == Bf29Cabin) == 1 && el.ship.parts.Count(p => p.partInfo.name == Bf29Tank) == 1,
                M + ": the design view opens with the docked ship as the design (" + string.Join(", ", el.ship.parts.Select(p => p.partInfo.name).ToArray()) + ")");
            Check(yardPod.protoModuleCrew.Contains(engineer) && cabin.protoModuleCrew.Count == 0, M + ": " + engineer.name + " moved to the yard's pod");
            Check(cabin.GetComponentsInChildren<Renderer>().All(r => !r.enabled) && tank.GetComponentsInChildren<Renderer>().All(r => !r.enabled), M + ": the real ship is hidden while designing");
            var dTank2 = el.ship.parts.First(p => p.partInfo.name == Bf29Tank);
            Check(Math.Abs(dTank2.Resources["LiquidFuel"].amount - tank.Resources["LiquidFuel"].amount) < 1e-6, M + ": the design's tank holds what the real one does (" + dTank2.Resources["LiquidFuel"].amount + ")");
            var seats = ShipConstruction.ShipManifest?.GetAllCrew(false);
            Check(seats != null && seats.Contains(engineer), M + ": the design keeps " + engineer.name + "'s seat in the cabin");
            var c = s.Cost;
            Check(c.IsRefit && c.Kept == 2 && c.Added == 0 && c.Removed == 0 && c.Total.Count == 0 && c.Refund.Count == 0 && s.CanBegin,
                M + ": unchanged, the refit costs nothing (kept " + c.Kept + ", total [" + Fmt(c.Total) + "], refund [" + Fmt(c.Refund) + "], reasons [" + string.Join(" | ", s.BlockReasons.ToArray()) + "])");
            var app = ShipyardApp.Instance;
            if (app != null && !app.IsShowing) { ClickLauncher(app.appLauncherButton); yield return Wait(1.5f, "app"); }
            Shot("bf29-open");
            yield return Wait(0.5f, "shot");
            var saveNode = new ConfigNode();
            ShipyardScenario.Instance.OnSave(saveNode);
            var rn = saveNode.GetNode("OPEN_DESIGN")?.GetNode("REFIT");
            Check(rn != null && rn.GetValues("part").Length == 2 && rn.GetValues("crew").Length == 1 && rn.HasNode("DESIGN"), M + ": a save while open keeps the refit (" + (rn != null ? rn.GetValues("part").Length + " parts, " + rn.GetValues("crew").Length + " crew" : "none") + ")");
            yield return FocusKsp();
            L(M + ": exit button at " + ScreenCenter(el.exitBtn.gameObject) + " interactable " + el.exitBtn.interactable + " locks [" + string.Join(", ", InputLockManager.lockStack.Keys.ToArray()) + "]");
            yield return OsClick(ScreenCenter(el.exitBtn.gameObject), false);
            yield return Wait(3, "exit click");
            Check(!EditorHost.Ready || !EditorHost.Hosting, M + ": a real click on Exit closes the design view");
            if (EditorHost.Ready) el.exitBtn.onClick.Invoke();
            yield return WaitClosed(M + " exit");
            yield return Wait(2, "closed");
            Check(cabin.protoModuleCrew.Contains(engineer)  && !yardPod.protoModuleCrew.Contains(engineer), M + ": Exit puts " + engineer.name + " back in the cabin");
            Check(cabin.GetComponentsInChildren<Renderer>().Any(r => r.enabled) && OnPort(port) == tank && RefitState.Current == null, M + ": Exit shows the ship again, still on the port");
            {
                yield return Wait(2, "portraits");
                var gal = KSP.UI.Screens.Flight.KerbalPortraitGallery.Instance;
                var av = FlightGlobals.ActiveVessel;
                int crewN = av != null ? av.GetCrewCount() : 0, ports = gal != null ? gal.Portraits.Count(pp => pp != null) : -1;
                L(M + ": after Exit active vessel crew " + crewN + ", portraits " + ports + ", gallery active " + (gal != null && gal.isActiveAndEnabled));
                Check(gal != null && crewN > 0 && ports > 0, M + ": after Exit the crew portraits are shown (" + ports + " for " + crewN + " crew)");
            }
            Shot("bf29-exited");
            yield return Wait(0.5f, "shot");

            // ---------------- changes; the refund doesn't fit: the dialog
            Step(M + " changes");
            foreach (var p in yard.parts) if (!ship.Contains(p) && p.Resources.Contains("LiquidFuel")) p.Resources["LiquidFuel"].amount = p.Resources["LiquidFuel"].maxAmount;
            var yardRes = VesselResources(yard);
            L(M + ": yard before [" + Fmt(yardRes) + "]");
            double oreBefore = Res(yard.parts.Where(p => !ship.Contains(p)), "Ore"), lfBefore = Res(yard.parts.Where(p => !ship.Contains(p)), "LiquidFuel");
            yield return Bf29Click(port, t => t.StartsWith("Refit"), M + " open 2");
            yield return WaitReady(M + " open 2");
            s = DesignSession.Instance;
            el = EditorLogic.fetch;
            yield return Bf29Changes(M, port, 10);
            c = s.Cost;
            var podPart = el.ship.parts.First(p => p.partInfo.name == Bf29Pod);
            podPart.UpdateMass();
            double podMass = podPart.mass, cabinMass = s.Refit.Original[s.Refit.OriginalPartName.First(kv => kv.Value == Bf29Cabin).Key].DryMass;
            double oreNet = podMass - cabinMass;   // Ore at 1 t per t, 1 Ore unit = 0.01 t
            double oreUnits = oreNet / PartResourceLibrary.Instance.GetDefinition("Ore").density;
            L(M + ": pod " + podMass + " t, cabin " + cabinMass + " t; cost total [" + Fmt(c.Total) + "] refund [" + Fmt(c.Refund) + "]");
            Check(c.Kept == 1 && c.Added == 1 && c.Removed == 1, M + ": kept 1, added 1, removed 1 (" + c.Kept + "/" + c.Added + "/" + c.Removed + ")");
            Check(c.Refund.TryGetValue("LiquidFuel", out double lfBack) && Math.Abs(lfBack - 35) < 1e-3, M + ": draining the kept tank to 10 refunds 35 LiquidFuel");
            bool oreOk = oreUnits >= 0 ? c.Total.TryGetValue("Ore", out double o1) && Math.Abs(o1 - oreUnits) < 1e-2 : c.Refund.TryGetValue("Ore", out double o2) && Math.Abs(o2 + oreUnits) < 1e-2;
            Check(oreOk && !c.Total.ContainsKey("LiquidFuel"), M + ": the pod and the cabin net to " + oreUnits.ToString("F2") + " Ore (charged [" + Fmt(c.Total) + "], refunded [" + Fmt(c.Refund) + "])");
            app = ShipyardApp.Instance;   // each design view has its own panel; the first one went with the first Exit
            Check(app != null, M + ": the Shipyard panel exists in the second design view");
            if (app != null && !app.IsShowing) { ClickLauncher(app.appLauncherButton); yield return Wait(1.5f, "app"); }
            app?.Refresh();
            L(M + " app text: " + (app != null ? app.Text.Replace("\n", " | ") : "none"));
            Shot("bf29-changes");
            yield return Wait(0.5f, "shot");
            // The yard's LiquidFuel is full: Begin asks first.
            yield return FocusKsp();
            yield return OsClick(ScreenCenter(el.launchBtn.gameObject), false);
            yield return Wait(2, "dialog");
            var d = DesignSession.RefitDialog;
            var keep = DialogButton(d, "Keep designing");
            Check(d != null && keep != null && EditorHost.Hosting && ShipyardScenario.LastRefundPlan != null && ShipyardScenario.LastRefundPlan.Lost.ContainsKey("LiquidFuel"),
                M + ": Begin with a full LiquidFuel tank shows the 'Not enough storage' dialog (lost [" + (ShipyardScenario.LastRefundPlan != null ? Fmt(ShipyardScenario.LastRefundPlan.Lost) : "-") + "])");
            Shot("bf29-dialog");
            yield return Wait(0.5f, "shot");
            if (keep != null) yield return OsClick(ScreenCenter(keep.gameObject), false);
            yield return Wait(2, "kept");
            Check(EditorHost.Hosting && DesignSession.RefitDialog == null && DesignSession.LastBegun == null, M + ": Keep designing stays in the design view, no job");
            // Room for 20 of the 35.
            var yTank = yard.parts.First(p => !ship.Contains(p) && p.Resources.Contains("LiquidFuel"));
            yTank.Resources["LiquidFuel"].amount -= 20;
            lfBefore -= 20;
            yield return OsClick(ScreenCenter(el.launchBtn.gameObject), false);
            yield return Wait(2, "dialog 2");
            d = DesignSession.RefitDialog;
            var lose = DialogButton(d, "lose the excess");
            Check(d != null && lose != null && Math.Abs(ShipyardScenario.LastRefundPlan.Lost["LiquidFuel"] - 15) < 1e-3, M + ": the dialog now loses 15 LiquidFuel");
            if (lose != null) yield return OsClick(ScreenCenter(lose.gameObject), false);
            yield return WaitClosed(M + " begin");
            yield return Wait(3, "charged");
            job = DesignSession.LastBegun;
            Check(job != null && job.Refit && job.State == JobState.Running && job.Original != null && job.Original.GetNodes("PART").Length == 3,
                M + ": 'Begin and lose the excess' starts the refit job with the original stored (" + job?.Describe() + ")");
            if (job == null) yield break;
            Check(job.Refunded.TryGetValue("LiquidFuel", out double lfRef) && Math.Abs(lfRef - 20) < 1e-3 && Math.Abs(Res(yard.parts, "LiquidFuel") - (lfBefore + 20)) < 1e-3,
                M + ": 20 LiquidFuel went back into the yard (refunded [" + Fmt(job.Refunded) + "])");
            Check(cabin == null && tank == null && port.IsPortFree(out _) && yard.parts.Count == yardParts && FlightGlobals.ActiveVessel == yard,
                M + ": the original ship left the port into the job (yard " + yard.parts.Count + " parts, port " + port.DockingNode.state + ")");
            Check(port.DockingBlocked, M + ": the port can't dock during the refit job");
            Check(yard.GetVesselCrew().Contains(engineer) && job.Rate >= 0, M + ": " + engineer.name + " works from the yard");
            var jn = new ConfigNode();
            job.Save(jn);
            var j2 = ShipyardJob.Load(jn);
            Check(j2.Refit && j2.Original != null && j2.Original.GetNodes("PART").Length == 3 && Math.Abs(j2.Refunded["LiquidFuel"] - 20) < 1e-6 && j2.OriginalName == job.OriginalName,
                M + ": the refit job saves and loads ('" + j2.OriginalName + "')");
            Shot("bf29-begun");
            yield return Wait(0.5f, "shot");

            // ---------------- Cancel: the original back exactly, the charge refunded, the refund taken back
            Step(M + " cancel");
            yield return Wait(3, "port menu refresh");
            yield return Bf29Click(port, t => t.StartsWith("Cancel construction"), M + " cancel");
            t0 = Time.realtimeSinceStartup;
            while ((ShipyardSpawner.Busy || ShipyardScenario.Instance.Jobs.Contains(job)) && Time.realtimeSinceStartup - t0 < 60) yield return null;
            yield return Wait(3, "restored");
            var back = ShipyardSpawner.Last.Parts.Where(p => p != null).ToList();
            cabin = back.FirstOrDefault(p => p.partInfo.name == Bf29Cabin);
            tank = back.FirstOrDefault(p => p.partInfo.name == Bf29Tank);
            Check(cabin != null && tank != null && back.Count == 2 && OnPort(port) == tank, M + ": Cancel puts the original ship back on the port (" + string.Join(", ", back.Select(p => p.partInfo.name).ToArray()) + ")");
            Check(tank != null && Math.Abs(tank.Resources["LiquidFuel"].amount - 45) < 1e-3 && Math.Abs(tank.Resources["Oxidizer"].amount - 55) < 1e-3, M + ": its tank as it was (LF " + tank?.Resources["LiquidFuel"].amount + ")");
            Check(cabin != null && cabin.protoModuleCrew.Contains(engineer), M + ": " + engineer.name + " is back in the cabin");
            var yardNow = yard.parts.Where(p => !back.Contains(p)).ToList();
            Check(Math.Abs(Res(yardNow, "Ore") - oreBefore) < 1e-2 && Math.Abs(Res(yardNow, "LiquidFuel") - lfBefore) < 1e-3,
                M + ": the yard's Ore and LiquidFuel are as before the refit (Ore " + Res(yardNow, "Ore").ToString("F2") + " vs " + oreBefore.ToString("F2") + ", LF " + Res(yardNow, "LiquidFuel").ToString("F2") + " vs " + lfBefore.ToString("F2") + ")");
            Cam(14, 0.3f, 2.2f);
            yield return Wait(1, "cam");
            Shot("bf29-cancelled");
            yield return Wait(0.5f, "shot");
            if (cabin == null || tank == null) yield break;
            ship = back;

            // ---------------- a refit completed
            Step(M + " complete");
            yTank = yard.parts.First(p => !ship.Contains(p) && p.Resources.Contains("LiquidFuel"));
            yTank.Resources["LiquidFuel"].amount -= 40;
            lfBefore = Res(yard.parts.Where(p => !ship.Contains(p)), "LiquidFuel");
            oreBefore = Res(yard.parts.Where(p => !ship.Contains(p)), "Ore");
            yield return Bf29Click(port, t => t.StartsWith("Refit"), M + " open 3");
            yield return WaitReady(M + " open 3");
            el = EditorLogic.fetch;
            yield return Bf29Changes(M + " 3", port, 10);
            yield return FocusKsp();
            yield return OsClick(ScreenCenter(el.launchBtn.gameObject), false);
            yield return WaitClosed(M + " begin 3");
            yield return Wait(3, "charged");
            job = DesignSession.LastBegun;
            Check(job != null && job.Refit && DesignSession.RefitDialog == null, M + ": with room for the refund, Begin asks nothing (" + job?.Describe() + ")");
            if (job == null) yield break;
            var yardNow2 = yard.parts.ToList();
            Check(Math.Abs(Res(yardNow2, "LiquidFuel") - (lfBefore + 35)) < 1e-3, M + ": the 35 LiquidFuel went back into the yard");
            job.WorkDone = job.WorkRequired;
            ShipyardScenario.Instance.StepAll();
            t0 = Time.realtimeSinceStartup;
            while ((ShipyardSpawner.Busy || ShipyardScenario.Instance.Jobs.Contains(job)) && Time.realtimeSinceStartup - t0 < 60) yield return null;
            yield return Wait(3, "spawned");
            var refit = ShipyardSpawner.Last.Parts.Where(p => p != null).ToList();
            var nTank = refit.FirstOrDefault(p => p.partInfo.name == Bf29Tank);
            Check(refit.Count == 2 && refit.Any(p => p.partInfo.name == Bf29Pod) && nTank != null && OnPort(port) == nTank && Math.Abs(nTank.Resources["LiquidFuel"].amount - 10) < 1e-3 && Math.Abs(nTank.Resources["Oxidizer"].amount - 55) < 1e-3,
                M + ": the refitted ship spawns on the port (" + string.Join(", ", refit.Select(p => p.partInfo.name).ToArray()) + ", tank LF " + nTank?.Resources["LiquidFuel"].amount + ")");
            Check(ShipyardSpawner.Last.Ok, M + ": spawn " + ShipyardSpawner.Last.Message);
            Cam(14, 0.3f, 2.2f);
            yield return Wait(1, "cam");
            Shot("bf29-refitted");
            yield return Wait(0.5f, "shot");
            if (nTank == null) yield break;
            yield return Bf29Frozen(port, yard, refit);
        }

        // ---------------- frozen parts (PLAN §14): the docked ship sticks out of the build area
        // The area's height is lowered (test setting) so the pod on top of the tank is outside: the refit opens anyway with the
        // pod (outside), and the tank (on the path from the port to the pod, and attached to it) frozen. A new RCS port goes on
        // the frozen tank's side inside the area; only it is charged; the frozen parts come back exactly as they were.
        IEnumerator Bf29Frozen(ModuleShipyardPort port, Vessel yard, List<Part> ship)
        {
            const string M = "BF29 frozen";
            Step(M);
            var tank = ship.First(p => p.partInfo.name == Bf29Tank);
            var pod = ship.First(p => p.partInfo.name == Bf29Pod);
            var s0 = ShipyardConfig.Settings;
            double heightWas = s0.GroundBuildHeight;
            var report = BuildAreaCollector.Collect(port, s0);
            var prism = report.Result.Volume as KSPShipyard.Geometry.GroundPrism;
            Check(prism != null, M + ": the yard's area is a ground prism");
            if (prism == null) yield break;
            port.GetFrame(out var fp, out var fr);
            var toFrame = Matrix4x4.TRS(fp, fr, Vector3.one).inverse;
            double Top(Part p) => DesignSession.TestPoints(p).Max(w => prism.Height(BuildAreaCollector.ToVec3(toFrame.MultiplyPoint3x4(w))));
            double tankTop = Top(tank), podTop = Top(pod);
            s0.GroundBuildHeight = (tankTop + podTop) / 2 - prism.LowestMarkerHeight;
            L(M + ": area height " + heightWas + " -> " + s0.GroundBuildHeight.ToString("F3") + " (tank top " + tankTop.ToString("F3") + ", pod top " + podTop.ToString("F3") + ", lowest marker " + prism.LowestMarkerHeight.ToString("F3") + ")");
            double tankLf = tank.Resources["LiquidFuel"].amount, tankOx = tank.Resources["Oxidizer"].amount;
            var yardOnly = yard.parts.Where(p => !ship.Contains(p)).ToList();
            var yardBefore = new Dictionary<string, double>();
            foreach (var p in yardOnly) foreach (var r in p.Resources) { yardBefore.TryGetValue(r.resourceName, out double h); yardBefore[r.resourceName] = h + r.amount; }
            yield return Bf29Click(port, t => t.StartsWith("Refit"), M + " open");
            yield return WaitReady(M + " open");
            var ds = DesignSession.Instance;
            var el = EditorLogic.fetch;
            var st = ds?.Refit;
            Check(EditorHost.Hosting && st != null, M + ": the refit opens although the pod is outside the build area");
            if (st == null) { s0.GroundBuildHeight = heightWas; yield break; }
            var dTank = el.ship.parts.First(p => p.partInfo.name == Bf29Tank);
            var dPod = el.ship.parts.First(p => p.partInfo.name == Bf29Pod);
            Check(st.IsFrozen(dTank) && st.IsFrozen(dPod) && st.Frozen.Count == 2, M + ": frozen: the pod (outside) and the tank (path, attached to it) (" + st.Frozen.Count + ")");
            // Real left click on the pod: nothing is picked up.
            var cam = el.editorCamera;
            yield return FocusKsp();
            yield return OsClick(cam.WorldToScreenPoint(dPod.transform.position), false);
            yield return Wait(1, "pick");
            var fmsg = FindText(t => t.Contains("Frozen"));
            Check(EditorLogic.SelectedPart == null && dPod.parent == dTank, M + ": a real click on the frozen pod picks nothing (" + (fmsg != null ? fmsg.text : "no message") + ")");
            // Real right click on the tank: no part menu.
            yield return OsClick(cam.WorldToScreenPoint(dTank.transform.position), true);
            yield return Wait(1, "menu");
            var ctl = UIPartActionController.Instance;
            Check(ctl == null || !ctl.windows.Any(w => w != null && (w.part == dTank || w.part == dPod)), M + ": a real right click on the frozen tank opens no part menu");
            // Delete (the editor's own delete, as the drop on the part list calls it).
            typeof(EditorLogic).GetMethod("deletePart", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public).Invoke(el, new object[] { dPod, false, true });
            yield return Wait(1, "delete");
            Check(dPod != null && el.ship.parts.Contains(dPod), M + ": the editor's delete leaves the frozen pod");
            var redTank = dTank.HighlightActive;
            // A new part surface-attached to the side of the frozen tank (the editor's own surface ray; stock attach does not go through pickPart), inside the area.
            var made = new List<Part>();
            yield return PickAndAttach("linearRcs", h => SurfaceOn(h, dTank, dTank.transform.right), 0, made);
            ds.Check();
            yield return Wait(1, "checked");
            var c = ds.Cost;
            var alone = DesignSession.ComputeCost(new List<Part> { made[0] }, ds.Context);
            bool sameCost = alone.Total.Count == c.Total.Count && alone.Total.All(kv => c.Total.TryGetValue(kv.Key, out double v) && Math.Abs(v - kv.Value) < 1e-3);
            Check(made[0].parent == dTank && made[0].attachMode == AttachModes.SRF_ATTACH && c.Frozen == 2 && c.Kept == 0 && c.Added == 1 && c.Removed == 0 && c.Refund.Count == 0 && sameCost,
                M + ": the RCS port surface-attaches to the frozen tank (" + (made[0].parent == dTank && made[0].attachMode == AttachModes.SRF_ATTACH) + "); only it is charged (frozen " + c.Frozen + ", kept " + c.Kept + ", added " + c.Added + ", cost [" + Fmt(c.Total) + "] vs part alone [" + Fmt(alone.Total) + "], refund [" + Fmt(c.Refund) + "])");
            Check(ds.CanBegin && !ds.OutsideParts.Contains(dPod), M + ": the frozen pod is left out of the area check (reasons [" + string.Join(" | ", ds.BlockReasons.ToArray()) + "])");
            Check(redTank && dPod.HighlightActive, M + ": the frozen parts are tinted");
            Shot("bf29-frozen-design");
            yield return Wait(0.5f, "shot");
            yield return FocusKsp();
            yield return OsClick(ScreenCenter(el.launchBtn.gameObject), false);
            yield return WaitClosed(M + " begin");
            yield return Wait(3, "charged");
            var job = DesignSession.LastBegun;
            Check(job != null && job.Refit && job.State == JobState.Running, M + ": Begin starts the refit job (" + job?.Describe() + ")");
            s0.GroundBuildHeight = heightWas;
            if (job == null) yield break;
            var dn = job.Design.GetNodes("PART").FirstOrDefault(n => (n.GetValue("part") ?? "").StartsWith(Bf29Tank + "_"));
            var on = job.Original.GetNodes("PART").FirstOrDefault(n => (n.GetValue("part") ?? "").StartsWith(Bf29Tank + "_"));
            Check(dn != null && on != null && dn.GetNodes("RESOURCE").Length == on.GetNodes("RESOURCE").Length && dn.GetValue("pos") == on.GetValue("pos"), M + ": the job's tank node is the original's");
            job.WorkDone = job.WorkRequired;
            ShipyardScenario.Instance.StepAll();
            float t0 = Time.realtimeSinceStartup;
            while ((ShipyardSpawner.Busy || ShipyardScenario.Instance.Jobs.Contains(job)) && Time.realtimeSinceStartup - t0 < 60) yield return null;
            yield return Wait(3, "spawned");
            var res = ShipyardSpawner.Last.Parts.Where(p => p != null).ToList();
            var nTank = res.FirstOrDefault(p => p.partInfo.name == Bf29Tank);
            var nPod = res.FirstOrDefault(p => p.partInfo.name == Bf29Pod);
            Check(ShipyardSpawner.Last.Ok && res.Count == 3 && nTank != null && nPod != null && res.Any(p => p.partInfo.name == "linearRcs") && OnPort(port) == nTank && nPod.parent == nTank,
                M + ": the refitted ship spawns with the frozen parts and the new one (" + string.Join(", ", res.Select(p => p.partInfo.name).ToArray()) + ")");
            Check(nTank != null && Math.Abs(nTank.Resources["LiquidFuel"].amount - tankLf) < 1e-3 && Math.Abs(nTank.Resources["Oxidizer"].amount - tankOx) < 1e-3,
                M + ": the frozen tank keeps its contents (LF " + nTank?.Resources["LiquidFuel"].amount + " / " + tankLf + ", Ox " + nTank?.Resources["Oxidizer"].amount + " / " + tankOx + ")");
            Check(nTank != null && nPod != null && Vector3.Angle(nPod.transform.up, port.part.transform.up) < 2,
                M + ": the frozen pod stands on the tank as before");
            Cam(14, 0.3f, 2.2f);
            yield return Wait(1, "cam");
            Shot("bf29-frozen-refitted");
            yield return Wait(0.5f, "shot");
            if (nTank == null || nPod == null) yield break;
            yield return Bf29FrozenFree(port, res);
        }

        // ---------------- a kept free part next to frozen ones: the refitted ship (tank + pod + the RCS port on the tank's
        // side) is opened again with the pod outside. The tank and pod freeze; the RCS port (attached to the tank, not to an
        // outside part, inside the area) stays free: a real right click opens its menu, a real left click picks it up. Clicks
        // on the frozen pod show the "Frozen" message; the frozen tint survives hovering.
        IEnumerator Bf29FrozenFree(ModuleShipyardPort port, List<Part> ship)
        {
            const string M = "BF29 frozen free";
            Step(M);
            var s0 = ShipyardConfig.Settings;
            double heightWas = s0.GroundBuildHeight;
            var tank = ship.First(p => p.partInfo.name == Bf29Tank);
            var pod = ship.First(p => p.partInfo.name == Bf29Pod);
            var report = BuildAreaCollector.Collect(port, s0);
            var prism = report.Result.Volume as KSPShipyard.Geometry.GroundPrism;
            if (prism == null) { Check(false, M + ": the yard's area is a ground prism"); yield break; }
            port.GetFrame(out var fp, out var fr);
            var toFrame = Matrix4x4.TRS(fp, fr, Vector3.one).inverse;
            double Top(Part p) => DesignSession.TestPoints(p).Max(w => prism.Height(BuildAreaCollector.ToVec3(toFrame.MultiplyPoint3x4(w))));
            s0.GroundBuildHeight = (Top(tank) + Top(pod)) / 2 - prism.LowestMarkerHeight;
            yield return Bf29Click(port, t => t.StartsWith("Refit"), M + " open");
            yield return WaitReady(M + " open");
            var ds = DesignSession.Instance;
            var el = EditorLogic.fetch;
            var st = ds?.Refit;
            Check(EditorHost.Hosting && st != null, M + ": the refit opens");
            if (st == null) { s0.GroundBuildHeight = heightWas; yield break; }
            var dTank = el.ship.parts.First(p => p.partInfo.name == Bf29Tank);
            var dPod = el.ship.parts.First(p => p.partInfo.name == Bf29Pod);
            var dRcs = el.ship.parts.FirstOrDefault(p => p.partInfo.name == "linearRcs");
            Check(dRcs != null && st.IsFrozen(dTank) && st.IsFrozen(dPod) && !st.IsFrozen(dRcs) && st.Frozen.Count == 2,
                M + ": tank and pod frozen, the RCS port next to them free (" + st.Frozen.Count + " frozen)");
            if (dRcs == null) { EditorHost.Close(M + " close"); yield return WaitClosed(M + " close"); s0.GroundBuildHeight = heightWas; yield break; }
            ds.Check();
            yield return Wait(1, "checked");
            Check(ds.Cost.Frozen == 2 && ds.Cost.Kept == 1 && ds.Cost.Added == 0 && ds.Cost.Removed == 0 && ds.CanBegin,
                M + ": the free RCS port counts as kept (frozen " + ds.Cost.Frozen + ", kept " + ds.Cost.Kept + ", added " + ds.Cost.Added + ")");
            var cam = el.editorCamera;
            yield return FocusKsp();
            // Real left click on the frozen pod: refused with the message; the mouse stays over it, and the tint stays the frozen colour.
            yield return OsClick(cam.WorldToScreenPoint(dPod.transform.position), false);
            yield return Wait(1, "pod click");
            var fmsg = FindText(t => t.Contains("Frozen"));
            Check(fmsg != null && EditorLogic.SelectedPart == null, M + ": a click on the frozen pod shows the Frozen message (" + (fmsg != null ? fmsg.text : "none") + ")");
            Check(dPod.HighlightActive && dPod.highlightColor == DesignSession.FrozenColor && dTank.HighlightActive && dTank.highlightColor == DesignSession.FrozenColor,
                M + ": the frozen tint holds under the mouse (pod " + dPod.highlightColor + ", tank " + dTank.highlightColor + ")");
            Shot("bf29-frozen-free-tint");
            yield return Wait(0.5f, "shot");
            // Real right click on the free RCS port: its part menu opens.
            var rcsAt = cam.WorldToScreenPoint(dRcs.transform.position);
            yield return OsClick(rcsAt, true);
            yield return Wait(1, "menu");
            var ctl = UIPartActionController.Instance;
            Check(ctl != null && ctl.windows.Any(w => w != null && w.part == dRcs), M + ": a real right click on the free RCS port opens its part menu");
            ctl?.Deselect(true);
            yield return Wait(0.5f, "menu closed");
            // Real left click on it: it is picked up although it sits on a frozen tank.
            yield return OsClick(rcsAt, false);
            yield return Wait(1, "pick");
            Check(EditorLogic.SelectedPart == dRcs, M + ": a real click on the free RCS port picks it up (" + (EditorLogic.SelectedPart != null ? EditorLogic.SelectedPart.partInfo.name : "nothing") + ")");
            Check(dTank.HighlightActive && dTank.highlightColor == DesignSession.FrozenColor && el.ship.parts.Contains(dPod), M + ": the frozen parts are untouched and still tinted");
            Shot("bf29-frozen-free-picked");
            yield return Wait(0.5f, "shot");
            EditorHost.Close(M + " close");
            yield return WaitClosed(M + " close");
            s0.GroundBuildHeight = heightWas;
            Check(ShipyardScenario.Instance.Jobs.All(j => !j.Refit || j.State != JobState.Running), M + ": closing without Begin starts no job");
        }
    }
}

// BF29 docked: a ship docked the stock way (Docked state, not PreAttached) to an orbital yard's port, refitted.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        IEnumerator Bugfix29Docked(string orbitalYardCraft)
        {
            const string M = "BF29 docked";
            Step(M + " build");
            yield return LaunchYard(orbitalYardCraft, "Runway");
            var home = FlightGlobals.GetHomeBody();
            FlightGlobals.fetch.SetShipOrbit(FlightGlobals.Bodies.IndexOf(home), 0, home.Radius + 100000, 0, 0, 0, 0, 0);
            yield return Wait(12, "orbit settle");
            yield return FocusKsp();
            var port = Port();
            var yard = port.vessel;
            foreach (var p in yard.parts) if (p.Resources.Contains("Ore")) { p.Resources["Ore"].maxAmount = 400; p.Resources["Ore"].amount = 300; }
            port.DesignCraftHere();
            yield return WaitReady(M + " design");
            var made = new List<Part>();
            yield return PickAndAttach("dockingPort2", h => StackNodes(h, "top", EditorLogic.RootPart, port.DockingNode.referenceNode.id), 0, made);
            var dPort = made[0];
            yield return PickAndAttach(Bf29Tank, h => StackNodes(h, "top", dPort, "bottom"), 0, made);
            DesignSession.Instance.Check();
            L(M + " build: " + string.Join(" | ", DesignSession.Instance.BlockReasons.ToArray()));
            EditorLogic.fetch.launchBtn.onClick.Invoke();
            yield return WaitClosed(M + " begin");
            yield return Wait(3, "charged");
            var job = DesignSession.LastBegun;
            if (job == null) { Check(false, M + ": no job"); yield break; }
            job.WorkDone = job.WorkRequired;
            ShipyardScenario.Instance.StepAll();
            float t0 = Time.realtimeSinceStartup;
            while ((ShipyardSpawner.Busy || ShipyardScenario.Instance.Jobs.Contains(job)) && Time.realtimeSinceStartup - t0 < 60) yield return null;
            yield return Wait(3, "spawned");
            var ship = ShipyardSpawner.Last.Parts.Where(p => p != null).ToList();
            var sp = ship.FirstOrDefault(p => p.partInfo.name == "dockingPort2")?.FindModuleImplementing<ModuleDockingNode>();
            if (sp == null) { Check(false, M + ": no ship port"); yield break; }
            // Undock, move the ship away and back: the ports dock the stock way.
            sp.undockEjectionForce = 0;
            port.DockingNode.undockEjectionForce = 0;
            port.DockingNode.Undock();
            for (int i = 0; i < 5; i++) yield return new WaitForFixedUpdate();
            L(M + ": undocked; active " + FlightGlobals.ActiveVessel.vesselName + ", ship '" + sp.vessel.vesselName + "' packed " + sp.vessel.packed);
            // Still touching: both ports straight back to Ready (skipping the Disengage wait for 1 m), so they capture and dock.
            port.DockingNode.fsm.StartFSM(port.DockingNode.st_ready);
            sp.fsm.StartFSM(sp.st_ready);
            L(M + ": ports apart " + (sp.nodeTransform.position - port.DockingNode.nodeTransform.position).magnitude.ToString("F3") + " m; states " + port.DockingNode.state + " / " + sp.state);
            {
                // Place the ship 0.3 m in front of the yard's port, facing it, at rest: the stock magnets capture and dock.
                var sv = sp.vessel;
                var pn = port.DockingNode.nodeTransform;
                var away = (sp.nodeTransform.position - pn.position).normalized;
                L(M + ": after undock: yard port fwd . away " + Vector3.Dot(pn.forward, away).ToString("F3") + ", ship port fwd . away " + Vector3.Dot(sp.nodeTransform.forward, away).ToString("F3") + ", fwd . fwd " + Vector3.Dot(sp.nodeTransform.forward, pn.forward).ToString("F3"));
                // The ship's free port faces away from the yard: turn the ship around (every part and rigidbody together,
                // about its port) so the port faces the yard's port 0.35 m out, at rest; the stock magnets then capture and dock.
                var q = Quaternion.FromToRotation(sp.nodeTransform.forward, -pn.forward);
                var pivot = sp.nodeTransform.position;
                var target = pn.position + pn.forward * 0.35f;
                foreach (var p in sv.parts)
                {
                    var np = target + q * (p.transform.position - pivot);
                    var nr = q * p.transform.rotation;
                    p.transform.SetPositionAndRotation(np, nr);
                    if (p.rb != null) { p.rb.position = np; p.rb.rotation = nr; p.rb.angularVelocity = Vector3.zero; }
                }
                sv.ChangeWorldVelocity(yard.rootPart.rb.velocity - sv.rootPart.rb.velocity);
                L(M + ": placed; ports apart " + (sp.nodeTransform.position - pn.position).magnitude.ToString("F3") + " m, facing dot " + Vector3.Dot(sp.nodeTransform.forward, pn.forward).ToString("F3"));
            }
            t0 = Time.realtimeSinceStartup;
            float nextLog = 0;
            while (!(port.DockingNode.state ?? "").StartsWith("Docked") && Time.realtimeSinceStartup - t0 < 20)
            {
                if (Time.realtimeSinceStartup - t0 > nextLog && sp != null && sp.nodeTransform != null)
                {
                    nextLog += 2;
                    L(M + ": t " + (Time.realtimeSinceStartup - t0).ToString("F0") + " apart " + (sp.nodeTransform.position - port.DockingNode.nodeTransform.position).magnitude.ToString("F3") + " dot " + Vector3.Dot(sp.nodeTransform.forward, port.DockingNode.nodeTransform.forward).ToString("F3") + " states " + port.DockingNode.state + " / " + sp.state);
                }
                yield return null;
            }
            yield return Wait(3, "docked");
            L(M + ": port " + port.DockingNode.state + ", ship port " + sp.state + ", vessels same " + (sp.vessel == port.vessel));
            Check((port.DockingNode.state ?? "").StartsWith("Docked") && sp.vessel == port.vessel, M + ": the ship docked the stock way (" + port.DockingNode.state + ")");
            if (sp.vessel != port.vessel) yield break;
            yard = port.vessel;
            if (FlightGlobals.ActiveVessel != yard) { FlightGlobals.ForceSetActiveVessel(yard); yield return Wait(2, "active"); }
            int yardParts = yard.parts.Count - ship.Count;

            Step(M + " refit");
            yield return Bf29Click(port, t => t.StartsWith("Refit"), M + " open");
            yield return WaitReady(M + " open");
            var el = EditorLogic.fetch;
            Check(DesignSession.Instance.Refit != null && el.ship.parts.Count == 3, M + ": the docked ship is the design (" + string.Join(", ", el.ship.parts.Select(p => p.partInfo.name).ToArray()) + ")");
            var tank = el.ship.parts.FirstOrDefault(p => p.partInfo.name == Bf29Tank);
            if (tank == null) yield break;
            yield return PickAndAttach(Bf29Tank, h => StackNodes(h, "top", tank, "bottom"), 0, made);
            DesignSession.Instance.Check();
            var c = DesignSession.Instance.Cost;
            Check(c.Kept == 2 && c.Added == 1 && c.Removed == 0, M + ": kept 2, added 1 (" + c.Kept + "/" + c.Added + "/" + c.Removed + "), cost [" + Fmt(c.Total) + "]");
            Shot("bf29-docked-design");
            yield return Wait(0.5f, "shot");
            yield return FocusKsp();
            yield return OsClick(ScreenCenter(el.launchBtn.gameObject), false);
            yield return WaitClosed(M + " begin");
            yield return Wait(3, "charged");
            job = DesignSession.LastBegun;
            Check(job != null && job.Refit && job.State == JobState.Running && port.IsPortFree(out _) && yard.parts.Count == yardParts && FlightGlobals.ActiveVessel == port.vessel,
                M + ": Begin undocks the ship into the job (yard " + port.vessel.parts.Count + " parts, port " + port.DockingNode.state + ", vessels loaded " + FlightGlobals.VesselsLoaded.Count + ")");
            if (job == null) yield break;
            job.WorkDone = job.WorkRequired;
            ShipyardScenario.Instance.StepAll();
            t0 = Time.realtimeSinceStartup;
            while ((ShipyardSpawner.Busy || ShipyardScenario.Instance.Jobs.Contains(job)) && Time.realtimeSinceStartup - t0 < 60) yield return null;
            yield return Wait(3, "spawned");
            var refit = ShipyardSpawner.Last.Parts.Where(p => p != null).ToList();
            Check(refit.Count == 3 && refit.Count(p => p.partInfo.name == Bf29Tank) == 2 && ShipyardSpawner.Last.Ok && RefitState.FindOther(port) != null,
                M + ": the refitted ship spawns on the port (" + string.Join(", ", refit.Select(p => p.partInfo.name).ToArray()) + "; " + ShipyardSpawner.Last.Message + ")");
            Cam(14, 0.3f, 2.2f);
            yield return Wait(1, "cam");
            Shot("bf29-docked-refitted");
            yield return Wait(0.5f, "shot");
        }
    }
}
