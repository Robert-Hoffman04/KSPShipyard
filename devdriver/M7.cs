using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using KSP.UI.Screens;
using KSPShipyard;
using UnityEngine;

// M7: the full completion path (PLAN §9.3, §10): Ready-on-load (landed and in orbit), the ground terrain hold (§10 step 8),
// the port blocked from docking during the job, the released craft's name and type, and a career game end to end with
// real mouse and keyboard input.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        const string M7Save = "shipyard-dev-m7", CareerSave = "shipyard-dev-career";

        IEnumerator ToSpaceCenter()
        {
            GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(4, "space center");
        }

        IEnumerator FocusVessel(uint id)
        {
            GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            var gp = GamePersistence.LoadGame("persistent", HighLogic.SaveFolder, true, false);
            FlightDriver.StartAndFocusVessel(gp, gp.flightState.protoVessels.FindIndex(pv => pv.persistentId == id));
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
        }

        /// <summary>At the Space Center (the construction craft unloaded): the job's last work is done; it must become Ready.</summary>
        IEnumerator CompleteUnloaded(string id)
        {
            var j = JobById(id);
            if (j == null) yield break;
            j.WorkDone = j.WorkRequired - 1e-6;
            for (int i = 0; i < 20 && j.State != JobState.Ready; i++) { ShipyardScenario.Instance.StepAll(); yield return Wait(1, "complete"); }
        }

        /// <summary>Back in flight: waits until the Ready job was placed (gone from the list) or held.</summary>
        IEnumerator WaitPlacedOrHeld(string id, float max = 60)
        {
            float t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < max)
            {
                var j = JobById(id);
                if (!ShipyardSpawner.Busy && (j == null || j.Held)) break;
                yield return null;
            }
            L("M7 placement: job " + (JobById(id) == null ? "placed" : "still " + JobById(id).State + (JobById(id).Held ? " (held)" : "")) + "; spawn " + (ShipyardSpawner.Last != null ? ShipyardSpawner.Last.Message : "none"));
            yield return Wait(1, "placed");
        }

        static bool EventSeen(string text, int from) => ShipyardScenario.Events.Skip(from).Any(e => e.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0);

        /// <summary>The design moved `metres` down along the port's axis (into the ground under an upright landed yard).</summary>
        static ConfigNode Sunk(ConfigNode design, float metres)
        {
            var d = design.CreateCopy();
            foreach (var pn in d.GetNodes("PART").Skip(1))
            {
                var p = pn.GetValue("pos").Split(',').Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToArray();
                p[1] -= metres;
                pn.SetValue("pos", string.Join(",", p.Select(x => x.ToString("R", CultureInfo.InvariantCulture)).ToArray()));
            }
            return d;
        }

        /// <summary>Releases the attached craft with a real right-click on the port and a real click on its stock entry.</summary>
        IEnumerator RealRelease(string tag, List<Vessel> result)
        {
            result.Clear();
            var port = Port();
            var root = port.DockingNode.referenceNode.attachedPart;
            string label = ReleaseLabel(port);
            var got = new List<string>();
            // Another camera angle when the craft on the port hides the port from this one.
            foreach (var pose in new[] { (16f, 0.3f, 2.2f), (14f, -0.25f, 2.2f), (14f, -0.25f, 0.6f), (18f, 0.05f, 4.0f) })
            {
                Cam(pose.Item1, pose.Item2, pose.Item3);
                yield return Wait(2, "camera");
                yield return PawButton(WorldToScreen, port.part, t => label != null && t == label, tag + " release", got);
                if (got.Count > 0) break;
                if (UIPartActionController.Instance != null) UIPartActionController.Instance.Deselect(true);
            }
            yield return Wait(3, "release");
            var craft = root != null ? root.vessel : null;
            Check(craft != null && craft != port.vessel, tag + ": released with the port's stock '" + label + "' (real right-click and click)");
            if (craft != null && craft != port.vessel) result.Add(craft);
        }

        /// <summary>The released craft carries the design's name and a type from its own parts (as stock gives a launched craft).</summary>
        void NameCheck(string tag, Vessel craft, string designName, string yardName)
        {
            var save = craft.vesselType;
            craft.vesselType = VesselType.Debris;
            var fromParts = craft.FindDefaultVesselType();
            craft.vesselType = save;
            Check(craft.vesselName == designName && craft.vesselType == fromParts && craft.vesselType != VesselType.Debris && craft.vesselName != yardName,
                tag + ": the released craft is named after its design and typed from its parts ('" + craft.vesselName + "' " + craft.vesselType + "; design '" + designName + "', from parts " + fromParts + ", yard '" + yardName + "')");
        }

        IEnumerator M7(string yardCraft, string orbitalYardCraft)
        {
            const string M = "M7";
            yield return NewSandbox(M7Save);

            // ---------------- landed: complete while unloaded, terrain hold, then placed on the next load
            Step(M + " landed");
            yield return LaunchYard(yardCraft, "Runway");
            var port = Port();
            var yard = port.vessel;
            uint yid = yard.persistentId;
            string yardName = yard.vesselName;
            yield return Wait(3, "port refresh");
            var tower = TowerDesign(port, "M7 tower", 3, 4);
            var job = MakeJob(port, new Dictionary<string, double> { ["Ore"] = 1 }, 0.5, "M7 landed tower");
            job.Design = Sunk(tower, 40);
            job.PartCount = tower.GetNodes("PART").Length - 1;
            string id = job.Id;
            int before = yard.parts.Count;
            yield return Wait(2, "port refresh");
            Check(job.State == JobState.Running && port.DockingBlocked && port.DockingNode.nodeTypes.Count == 1 && port.DockingNode.nodeTypes.Contains("KSPShipyardBusy"),
                M + " port: the build port can't dock while the job runs (node types [" + string.Join(",", port.DockingNode.nodeTypes.ToArray()) + "])");
            yield return ToSpaceCenter();
            int ev0 = ShipyardScenario.Events.Count;
            yield return CompleteUnloaded(id);
            job = JobById(id);
            Check(job != null && job.State == JobState.Ready && EventSeen("next loaded", ev0),
                M + " landed: the job completes while the construction craft is unloaded and becomes Ready (" + (job != null ? job.State.ToString() : "gone") + ")");
            ev0 = ShipyardScenario.Events.Count;
            yield return FocusVessel(yid);
            yield return WaitPlacedOrHeld(id);
            port = Port(); yard = port.vessel; job = JobById(id);
            var last = ShipyardSpawner.Last;
            Check(job != null && job.State == JobState.Ready && job.Held && last != null && last.HeldByTerrain && yard.parts.Count == before
                && FlightGlobals.VesselsLoaded.Count(v => v.vesselType != VesselType.Flag) == 1,
                M + " terrain: a design reaching below the ground is held, the job stays Ready and nothing is added (" + (last != null ? last.Message : "-") + "; yard " + yard.parts.Count + " parts)");
            Check(EventSeen("below the ground", ev0), M + " terrain: the player is told why (" + ShipyardScenario.Events.LastOrDefault() + ")");
            Check(port.DockingBlocked, M + " port: still blocked from docking while the job is Ready");
            Cam(18, 0.2f, 0.9f);
            yield return Wait(1, "camera");
            Shot("m7-1-terrain-held");
            yield return Wait(1.5f, "screenshot");
            yield return Wait(4, "no retry");
            Check(JobById(id) != null && yard.parts.Count == before, M + " terrain: no retry while the craft stays loaded");

            // The design fixed (as if the ground were clear), then the next load places it.
            yield return ToSpaceCenter();
            JobById(id).Design = tower.CreateCopy();
            yield return FocusVessel(yid);
            yield return WaitPlacedOrHeld(id);
            port = Port(); yard = port.vessel;
            Check(JobById(id) == null, M + " landed: Ready on load, the craft is placed the next time the construction craft loads");
            Cam(24, 0.15f, 0.9f);
            yield return SpawnChecks(M + " landed ready-on-load", port, tower, before, new Orbit(yard.orbit), true);
            Check(!port.DockingBlocked, M + " port: docking node types restored once the job is over");
            Shot("m7-2-landed-ready-on-load");
            yield return Wait(1.5f, "screenshot");
            var rel = new List<Vessel>();
            yield return RealRelease(M + " landed", rel);
            if (rel.Count > 0)
            {
                NameCheck(M + " landed", rel[0], "M7 landed tower", yardName);
                Cam(22, 0.2f, 0.9f); yield return Wait(1, "camera");
                Shot("m7-3-landed-released-named");
                yield return Wait(1.5f, "screenshot");
                string nm = rel[0].vesselName; uint cid = rel[0].persistentId;
                yield return SaveLoad(yid);
                var c2 = VesselById(cid);
                Check(c2 != null && c2.vesselName == nm, M + " landed: the released craft keeps its name through save/load ('" + (c2 != null ? c2.vesselName : "missing") + "')");
            }

            // ---------------- orbit: complete while unloaded, placed on the next load
            Step(M + " orbit");
            yield return LaunchYard(orbitalYardCraft, "LaunchPad");
            var home = FlightGlobals.GetHomeBody();
            for (int attempt = 0; attempt < 3; attempt++)
            {
                FlightGlobals.fetch.SetShipOrbit(FlightGlobals.Bodies.IndexOf(home), 0, home.Radius + 100000, 0, 0, 0, 0, 0);
                yield return Wait(12, "orbit settle");
                var av = FlightGlobals.ActiveVessel;
                if (av != null && av.situation == Vessel.Situations.ORBITING && av.orbit.PeA > home.atmosphereDepth) break;
            }
            yield return WarpToDay(FlightGlobals.ActiveVessel);
            yield return Wait(4, "after warp");
            port = Port(); yard = port.vessel; yid = yard.persistentId; yardName = yard.vesselName;
            Check(yard.situation == Vessel.Situations.ORBITING, M + " orbit: the construction craft is in orbit (" + yard.situation + ")");
            var otower = TowerDesign(port, "M7 tower", 3, 4);
            job = MakeJob(port, new Dictionary<string, double> { ["Ore"] = 1 }, 0.5, "M7 orbit tower");
            job.Design = otower; job.PartCount = otower.GetNodes("PART").Length - 1; id = job.Id;
            before = yard.parts.Count;
            yield return ToSpaceCenter();
            ev0 = ShipyardScenario.Events.Count;
            yield return CompleteUnloaded(id);
            job = JobById(id);
            Check(job != null && job.State == JobState.Ready, M + " orbit: the job completes while the construction craft is unloaded (" + (job != null ? job.State.ToString() : "gone") + ")");
            yield return FocusVessel(yid);
            var ob = new Orbit(FlightGlobals.ActiveVessel.orbit);
            yield return WaitPlacedOrHeld(id);
            port = Port(); yard = port.vessel;
            Check(JobById(id) == null, M + " orbit: Ready on load, the craft is placed the next time the construction craft loads");
            Cam(24, 0.15f, 0.9f);
            yield return SpawnChecks(M + " orbit ready-on-load", port, otower, before, ob, false);
            Shot("m7-4-orbit-ready-on-load");
            yield return Wait(1.5f, "screenshot");
            yield return RealRelease(M + " orbit", rel);
            if (rel.Count > 0) NameCheck(M + " orbit", rel[0], "M7 orbit tower", yardName);

            yield return M7Career(yardCraft);
            L(M + " results:\n  " + string.Join("\n  ", m4Results.ToArray()));
        }

        // ---------------------------------------------------------------- career, end to end, real input

        static List<KSP.UI.Screens.EditorPartIcon> Icons() =>
            FindObjectsOfType<KSP.UI.Screens.EditorPartIcon>().Where(i => i.gameObject.activeInHierarchy && i.partInfo != null).ToList();

        /// <summary>Types into the stock part search with real clicks and keys (clears it first).</summary>
        IEnumerator Search(string text)
        {
            var f = PartCategorizer.Instance != null ? PartCategorizer.Instance.searchField : null;
            if (f == null) { L("M7 career: no part search field"); yield break; }
            yield return OsClick(ScreenCenter(f.gameObject), false);
            yield return Wait(0.5f, "search focus");
            for (int i = 0; i < 16; i++) yield return OsKey(KeyCode.Backspace);
            foreach (char c in text.ToLowerInvariant()) yield return OsKey((KeyCode)((int)KeyCode.A + (c - 'a')));
            yield return OsKey(KeyCode.Return);
            yield return Wait(1.5f, "search results");
            L("M7 career: searched '" + f.text + "': icons [" + string.Join(", ", Icons().Select(i => i.partInfo.name).ToArray()) + "]");
        }

        /// <summary>
        /// Real input: a click on the part's icon picks it up, the cursor moves to the target's node (where stock snaps it) and a
        /// click places it. Returns the placed part.
        /// </summary>
        IEnumerator RealPlace(string partName, Part target, string targetNode, List<Part> result)
        {
            result.Clear();
            var icon = Icons().FirstOrDefault(i => i.partInfo.name == partName);
            if (icon == null) { L("M7 career: no icon for " + partName); yield break; }
            yield return OsClick(ScreenCenter(icon.gameObject), false);
            yield return Wait(1, "picked");
            var held = EditorLogic.SelectedPart;
            if (held == null) { L("M7 career: clicking " + partName + " held nothing"); yield break; }
            var node = target.FindAttachNode(targetNode);
            var wp = target.transform.TransformPoint(node.position);
            var dir = target.transform.TransformDirection(node.orientation).normalized;
            Vector2 aim = Vector2.zero;
            for (int k = 0; k < 6; k++)
            {
                aim = WorldToScreen(wp + dir * (0.15f + 0.15f * k));
                var from = aim + new Vector2(80, -60);
                for (int i = 0; i <= 15; i++) { MoveCursor(Vector2.Lerp(from, aim, i / 15f)); yield return null; }
                for (int i = 0; i < 15; i++) yield return null;
                L("M7 career: holding " + partName + " at " + aim + ": potential parent " + (held.potentialParent != null ? held.potentialParent.partInfo.name : "none"));
                if (held.potentialParent == target) break;
            }
            yield return OsClick(aim, false);
            yield return Wait(1, "placed");
            L("M7 career: placed " + partName + " on " + (held.parent != null ? held.parent.partInfo.name : "nothing") + "; ship parts " + EditorLogic.fetch.ship.parts.Count);
            if (held.parent == target) result.Add(held);
        }

        static void Research(params string[] techs)
        {
            foreach (var t in techs)
            {
                var parts = PartLoader.LoadedPartsList.Where(p => p.TechRequired == t).ToList();
                ResearchAndDevelopment.Instance.SetTechState(t, new ProtoTechNode { techID = t, state = RDTech.State.Available, scienceCost = 0, partsPurchased = parts });
                L("M7 career: researched " + t + " (" + parts.Count + " parts)");
            }
        }

        IEnumerator M7Career(string yardCraft)
        {
            const string M = "M7 career";
            Step(M);
            L("creating career game " + CareerSave);
            HighLogic.SaveFolder = CareerSave;
            var g = GamePersistence.CreateNewGame(CareerSave, Game.Modes.CAREER, new GameParameters(), "Squad/Flags/default", GameScenes.SPACECENTER, EditorFacility.VAB);
            HighLogic.CurrentGame = g;
            GamePersistence.SaveGame(g, "persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            g.Start();
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(5, "space center");
            Check(HighLogic.CurrentGame.Mode == Game.Modes.CAREER && Funding.Instance != null && ResearchAndDevelopment.Instance != null, M + ": a new career game (" + HighLogic.CurrentGame.Mode + ", funds " + (Funding.Instance != null ? Funding.Instance.Funds.ToString("F0") : "-") + ")");
            // The test yard with a large Ore tank: the Flea's SolidFuel costs 2x its units in Ore (PLAN 9.1), more than the radial tank holds.
            var careerYard = System.IO.Path.Combine(KSPUtil.ApplicationRootPath, "saves/" + CareerSave + "/Ships/VAB/ShipyardTestCareerYard.craft");
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(careerYard));
            System.IO.File.WriteAllText(careerYard, BuildCraft("ShipyardTestCareerYard", GroundMarker, new[] { (0f, -1.5f, 0f), (120f, -1.5f, 0f), (240f, -1.5f, 0f) },
                crewAndOre: true, orePart: "LargeTank", oreRadius: 2.5f));
            yield return LaunchYard(careerYard, "LaunchPad");
            yield return FocusKsp();
            var yard = FlightGlobals.ActiveVessel;
            uint yid = yard.persistentId;
            string yardName = yard.vesselName;

            // Tech tree: only researched parts, as the stock editor in career.
            yield return OpenByMenu(M + " open");
            var el = EditorLogic.fetch;
            yield return Search("stayputnik");
            var shown = Icons().Select(i => i.partInfo).ToList();
            bool probeBefore = shown.Any(p => p.name == "probeCoreSphere.v2");
            yield return Search("flea");
            shown = Icons().Select(i => i.partInfo).ToList();
            bool fleaShown = shown.Any(p => p.name == "solidBooster.sm.v2");
            yield return Search("");
            var all = Icons().Select(i => i.partInfo).ToList();
            Check(!probeBefore && fleaShown && all.Count > 0 && all.All(ResearchAndDevelopment.PartTechAvailable),
                M + ": the part list holds only researched parts (Stayputnik unresearched: shown " + probeBefore + "; Flea from the start node: shown " + fleaShown + "; " + all.Count + " icons, all researched " + all.All(ResearchAndDevelopment.PartTechAvailable) + ")");
            Shot("m7-5-career-start-parts");
            yield return M8CareerSweep(M);
            yield return Wait(1, "shot");
            yield return OsClick(ScreenCenter(el.exitBtn.gameObject), false);
            yield return WaitClosed(M + " exit");
            yield return Wait(2, "closed");

            // Research (as the R&D building does when a node is bought), then the editor offers the new parts.
            Research("basicRocketry", "engineering101", "basicScience");
            double funds0 = Funding.Instance.Funds;
            float sci0 = ResearchAndDevelopment.Instance.Science;
            yield return OpenByMenu(M + " reopen");
            el = EditorLogic.fetch;
            yield return Search("stayputnik");
            bool probeAfter = Icons().Any(i => i.partInfo.name == "probeCoreSphere.v2");
            Check(probeAfter, M + ": after researching Basic Science the Stayputnik is in the part list");

            // Design with real input: Flea on the port, Stayputnik on the Flea.
            var port = Port();
            var made = new List<Part>();
            yield return Search("flea");
            yield return RealPlace("solidBooster.sm.v2", EditorLogic.RootPart, port.DockingNode.referenceNode.id, made);
            var flea = made.FirstOrDefault();
            if (flea != null)
            {
                yield return Search("stayputnik");
                yield return RealPlace("probeCoreSphere.v2", flea, "top", made);
            }
            var probe = made.FirstOrDefault();
            Check(flea != null && probe != null, M + ": designed with real mouse input (Flea on the port, Stayputnik on the Flea; ship " + string.Join(", ", el.ship.parts.Select(p => p.partInfo.name).ToArray()) + ")");
            Shot("m7-6-career-design");
            yield return Wait(1, "shot");
            var s = DesignSession.Instance;
            s.Check();
            L(M + " canBegin " + s.CanBegin + " [" + string.Join(" | ", s.BlockReasons.ToArray()) + "]");
            string designName = el.ship.shipName;
            yield return OsClick(ScreenCenter(el.launchBtn.gameObject), false);
            yield return WaitClosed(M + " begin");
            yield return Wait(2, "charge");
            var job = DesignSession.LastBegun;
            Check(job != null && job.State == JobState.Running && Math.Abs(Funding.Instance.Funds - funds0) < 0.01 && Math.Abs(ResearchAndDevelopment.Instance.Science - sci0) < 0.01,
                M + ": Begin (real click) starts the job, charged in resources only, no funds (" + (job != null ? job.Describe() : "no job") + "; funds " + funds0.ToString("F0") + " -> " + Funding.Instance.Funds.ToString("F0") + ")");
            if (job == null || job.State != JobState.Running) yield break;
            string id = job.Id;
            designName = job.ShipName;
            port = Port();
            Check(port.DockingBlocked, M + ": the build port can't dock during the job");

            // Time passes: real time warp until the job completes (completion stops the warp and places the craft).
            double ut0 = Planetarium.GetUniversalTime();
            float t0 = Time.realtimeSinceStartup;
            TimeWarp.SetRate(5, true);
            while (JobById(id) != null && JobById(id).State == JobState.Running && Time.realtimeSinceStartup - t0 < 240) yield return Wait(1, "warp");
            L(M + " warp: " + ((Planetarium.GetUniversalTime() - ut0) / 3600).ToString("F2") + " h of game time; job " + (JobById(id) != null ? JobById(id).State.ToString() : "placed"));
            float tw = Time.realtimeSinceStartup;
            while (TimeWarp.CurrentRateIndex > 0 && Time.realtimeSinceStartup - tw < 10) yield return null;
            bool warpStopped = TimeWarp.CurrentRateIndex == 0;
            yield return WaitPlacedOrHeld(id);
            port = Port();
            var root = port.DockingNode.referenceNode.attachedPart;
            Check(warpStopped && JobById(id) == null && root != null && port.DockingNode.fsm.currentStateName == "PreAttached" && Planetarium.GetUniversalTime() - ut0 > 3600,
                M + ": after " + ((Planetarium.GetUniversalTime() - ut0) / 3600).ToString("F1") + " h of game time the job completes, time warp stops, and the craft is on the port (" + (ShipyardSpawner.Last != null ? ShipyardSpawner.Last.Message : "-") + ")");
            Cam(12, 0.25f, 2.2f); yield return Wait(2, "camera");
            Shot("m7-7-career-complete-attached");
            yield return Wait(1, "shot");

            // Undock (real input), name and type, then the craft flies and stages (real spacebar).
            var rel = new List<Vessel>();
            yield return RealRelease(M, rel);
            if (rel.Count == 0) yield break;
            var craft = rel[0];
            NameCheck(M, craft, designName, yardName);
            FlightGlobals.SetActiveVessel(craft);
            yield return Wait(3, "switch");
            yield return FocusKsp();
            double alt0 = craft.altitude;
            var sr = new StageRef();
            FlightInputHandler.state.mainThrottle = 0;
            yield return OsKey(KeyCode.Space);
            yield return Wait(3, "flying");
            var eng = craft.parts.Select(p => p.FindModuleImplementing<ModuleEngines>()).FirstOrDefault(e => e != null);
            Cam(25, 0.1f, 2.2f);
            Shot("m7-8-career-flies");
            yield return Wait(2, "climb");
            Check(eng != null && eng.EngineIgnited && craft.altitude - alt0 > 5 && craft.verticalSpeed > 1,
                M + ": a real spacebar press stages the released craft and it flies (Flea ignited " + (eng != null && eng.EngineIgnited) + ", climbed " + (craft.altitude - alt0).ToString("F1") + " m, vertical speed " + craft.verticalSpeed.ToString("F1") + " m/s)");
            yield return Wait(6, "flight");
            Shot("m7-9-career-flying-high");
            yield return Wait(1, "shot");
            FlightGlobals.SetActiveVessel(VesselById(yid));
            yield return Wait(3, "back to the yard");
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
        }
    }
}
