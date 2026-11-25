using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KSP.UI.Screens;
using HarmonyLib;
using KSPShipyard;
using KSPShipyard.Geometry;
using TMPro;
using UnityEngine;

// M6: the spawn test (PLAN §10): a Ready job's craft appears attached to the build port (landed and in orbit), matches its
// design, sits still, survives save/load, and is released by the port's stock decouple. Plus the stock-style flight
// build-area panel and the job window in a fresh sandbox game.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        /// <summary>The M4c design (variants, B9 subtypes, TweakScale, merged craft and subassembly), kept for M6.</summary>
        internal static ConfigNode M4cDesign;

        /// <summary>No Shipyard button among the launcher's buttons (the button belongs only to the hosted design view).</summary>
        internal static bool NoShipyardButton()
        {
            var al = ApplicationLauncher.Instance;
            if (al == null) return true;
            var btns = Resources.FindObjectsOfTypeAll<ApplicationLauncherButton>().Where(b => b != null && b.gameObject.scene.IsValid()).ToList();
            bool appBtn = Resources.FindObjectsOfTypeAll<ShipyardApp>().Any(a => a != null && a.gameObject.scene.IsValid() && a.appLauncherButton != null);
            bool named = btns.Any(b => b.gameObject.activeInHierarchy && b.sprite != null && b.sprite.texture != null && b.sprite.texture.name.Contains("Shipyard"));
            return !appBtn && !named;
        }

        IEnumerator NoButtonCheck(string what)
        {
            yield return Wait(1, "launcher");
            Check(NoShipyardButton(), "no Shipyard launcher button " + what);
        }

        const string FreshSave = "shipyard-dev-fresh";

        IEnumerator NewSandbox(string save)
        {
            L("creating sandbox game " + save);
            HighLogic.SaveFolder = save;
            var g = GamePersistence.CreateNewGame(save, Game.Modes.SANDBOX, new GameParameters(), "Squad/Flags/default", GameScenes.SPACECENTER, EditorFacility.VAB);
            HighLogic.CurrentGame = g;
            GamePersistence.SaveGame(g, "persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            g.Start();
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(5, "space center");
        }

        /// <summary>
        /// A generated design of `tanks` FL-T100 tanks stacked on the port's node, each with `cubes` octagonal struts
        /// surface-attached around it, in the design format (first PART is the proxy root: the port at the origin).
        /// </summary>
        static ConfigNode TowerDesign(ModuleShipyardPort port, string name, int tanks, int cubes)
        {
            var dn = port.DockingNode;
            string nodeId = dn.referenceNode.id;
            var portTop = dn.referenceNode.position;
            var tankP = PartLoader.getPartInfoByName("fuelTankSmallFlat").partPrefab;
            var cubeP = PartLoader.getPartInfoByName("strutCube").partPrefab;
            var tTop = tankP.FindAttachNode("top").position; var tBot = tankP.FindAttachNode("bottom").position;
            float h = tTop.y - tBot.y;
            var srf = cubeP.srfAttachNode;
            uint id = 100000;
            string Id(string part) => part + "_" + (id++);
            string proxy = port.part.partInfo.name + "_99999";
            var tankIds = Enumerable.Range(0, tanks).Select(_ => Id("fuelTankSmallFlat")).ToList();
            // A probe core on top (in place of one strut cube), so the released craft is a vessel, not debris
            // (stock removes landed debris at KSC on load).
            var probeP = PartLoader.getPartInfoByName("probeCoreOcto").partPrefab;
            string probeId = Id(probeP.partInfo.name);
            var sb = new StringBuilder();
            sb.Append("ship = ").Append(name).Append("\nversion = 1.12.5\ndescription = KSPShipyard M6 tower\ntype = VAB\nsize = 3,5,3\n")
              .Append("steamPublishedFileId = 0\npersistentId = 0\nrot = 0,0,0,1\nmissionFlag = Squad/Flags/default\nvesselType = Ship\n");
            Part(sb, proxy, Vector3.zero, Quaternion.identity, Vector3.zero, 0, new List<string> { tankIds[0] }, new[] { nodeId + ", " + tankIds[0] }, null);
            for (int i = 0; i < tanks; i++)
            {
                var pos = portTop - tBot + Vector3.up * (h * i);
                bool last = i + 1 == tanks;
                int n = last ? cubes - 1 : cubes;
                var cubeIds = Enumerable.Range(0, n).Select(_ => Id("strutCube")).ToList();
                var links = new List<string>(cubeIds);
                links.Add(last ? probeId : tankIds[i + 1]);
                var attN = new List<string> { "bottom, " + (i == 0 ? proxy : tankIds[i - 1]) };
                attN.Add("top, " + (last ? probeId : tankIds[i + 1]));
                Part(sb, tankIds[i], pos, Quaternion.identity, pos, 0, links, attN.ToArray(), null);
                if (last)
                {
                    var ppos = pos + tTop - probeP.FindAttachNode("bottom").position;
                    Part(sb, probeId, ppos, Quaternion.identity, ppos, 0, new List<string>(), new[] { "bottom, " + tankIds[i] }, null);
                }
                for (int c = 0; c < n; c++)
                {
                    float a = (c % 8) * 45f * Mathf.Deg2Rad + (c / 8) * 0.2f;
                    var radial = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
                    float dy = ((c / 8) - (cubes / 8 - 1) / 2f) * 0.16f;
                    var surface = pos + radial * 0.625f + Vector3.up * dy;
                    var rot = Quaternion.FromToRotation(srf.orientation, radial);
                    var cpos = surface - rot * srf.position;
                    Part(sb, cubeIds[c], cpos, rot, cpos - pos, 1, new List<string>(), new string[0], "srfAttach, " + tankIds[i]);
                }
            }
            return ConfigNode.Parse(sb.ToString());
        }

        /// <summary>Opens the part's menu and clicks the entry with this label, like a player does. Returns the labels seen.</summary>
        IEnumerator ClickPaw(Part p, string label, List<string> seen)
        {
            var ctl = UIPartActionController.Instance;
            ctl.SpawnPartActionWindow(p);
            for (int i = 0; i < 10; i++) yield return null;
            var w = ctl.windows.Find(x => x != null && x.part == p);
            if (w == null) { L("  PAW of " + p.partInfo.name + ": no window"); yield break; }
            for (int i = 0; i < 30 && w.ListItems.Count == 0; i++) yield return null;
            UIPartActionButton hit = null;
            foreach (var it in w.ListItems)
            {
                if (it == null || !it.gameObject.activeInHierarchy) continue;
                var t = Texts(it);
                if (t.Length > 0) seen.Add(t);
                if (hit == null && it is UIPartActionButton b && t.Trim() == label) hit = b;
            }
            L("  PAW of " + p.partInfo.name + " buttons: " + string.Join(" || ", seen.ToArray()) + "; clicking '" + label + "': " + (hit != null));
            if (hit != null) hit.button.onClick.Invoke();
            yield return null;
            ctl.Deselect(true);
        }

        /// <summary>The probe core on the tower draws ElectricCharge while it runs; everything else must match exactly.</summary>
        static double ResTolerance(string res) => res == "ElectricCharge" ? 0.5 : 1e-3;

        static Dictionary<string, double> PartResources(IEnumerable<Part> parts) =>
            parts.SelectMany(p => p.Resources.Cast<PartResource>()).GroupBy(r => r.resourceName).ToDictionary(g => g.Key, g => g.Sum(r => r.amount));

        static string PartName(ConfigNode pn) { var s = pn.GetValue("part"); int i = s.LastIndexOf('_'); return i < 0 ? s : s.Substring(0, i); }

        /// <summary>A module's persisted value, as it goes into the save (the same form as the design).</summary>
        static string ModVal(Part p, string module, string field)
        {
            var m = p.Modules.Cast<PartModule>().FirstOrDefault(x => x.moduleName == module);
            if (m == null) return null;
            var n = new ConfigNode("MODULE");
            m.Save(n);
            return n.GetValue(field);
        }

        /// <summary>A Ready job on this port with this design, completed while loaded; returns once the spawn has finished.</summary>
        IEnumerator CompleteAndSpawn(ModuleShipyardPort port, ConfigNode design, string name, List<ShipyardJob> made)
        {
            var job = MakeJob(port, new Dictionary<string, double> { ["Ore"] = 1 }, 0.5, name);
            job.Design = design.CreateCopy();
            job.PartCount = design.GetNodes("PART").Length - 1;
            made.Add(job);
            job.WorkDone = job.WorkRequired - 1e-6;
            yield return Wait(1, "job");
            ShipyardScenario.Instance.StepAll();
            float t0 = Time.realtimeSinceStartup;
            while ((job.State != JobState.Ready || ShipyardSpawner.Busy || ShipyardScenario.Instance.Jobs.Contains(job)) && Time.realtimeSinceStartup - t0 < 60)
            {
                if (job.State == JobState.Ready && !ShipyardSpawner.Busy && ShipyardSpawner.Last != null && !ShipyardSpawner.Last.Ok && Time.realtimeSinceStartup - t0 > 5) break;
                yield return null;
            }
            L("spawn result: " + (ShipyardSpawner.Last != null ? ShipyardSpawner.Last.Message : "none"));
        }

        /// <summary>Spawned craft checks: attached, matches the design, stable.</summary>
        IEnumerator SpawnChecks(string M, ModuleShipyardPort port, ConfigNode design, int partsBefore, Orbit orbitBefore, bool landed)
        {
            var res = ShipyardSpawner.Last;
            var v = port.vessel;
            var designParts = design.GetNodes("PART").Skip(1).ToList();
            Check(res != null && res.Ok && res.Vessel == v, M + " spawn: the Ready job's craft was placed (" + res?.Message + ")");
            if (res == null || res.Root == null) yield break;
            var dn = port.DockingNode;
            Check(v.parts.Count == partsBefore + designParts.Count && res.Parts.All(p => p != null && p.vessel == v),
                M + " spawn: the craft is part of the construction vessel (" + partsBefore + " + " + designParts.Count + " = " + v.parts.Count + " parts)");
            Check(dn.referenceNode.attachedPart == res.Root && res.Root.parent == port.part && dn.fsm.currentStateName == "PreAttached",
                M + " spawn: attached node to node to the build port, port in the stock PreAttached state (" + dn.fsm.currentStateName + ", root " + res.Root.partInfo.name + ")");
            Check(landed ? v.LandedOrSplashed : v.situation == Vessel.Situations.ORBITING, M + " spawn: the construction vessel is still " + (landed ? "landed" : "in orbit") + " (" + v.situation + ")");
            var want = designParts.Select(PartName).OrderBy(x => x).ToList();
            var got = res.Parts.Select(p => p.partInfo.name).OrderBy(x => x).ToList();
            Check(want.SequenceEqual(got), M + " match: the parts are the design's (" + got.Count + " parts)");
            // Resources: as designed where the design lists them, otherwise the part's defaults (full tanks).
            bool resOk = true; var resLog = new List<string>();
            foreach (var g in res.Parts.GroupBy(p => p.partInfo.name))
            {
                var nodes = designParts.Where(n => PartName(n) == g.Key).ToList();
                var dRes = new Dictionary<string, double>();
                foreach (var n in nodes)
                {
                    var rn = n.GetNodes("RESOURCE");
                    if (rn.Length == 0) foreach (var r in PartLoader.getPartInfoByName(g.Key).partPrefab.Resources.Cast<PartResource>()) { dRes.TryGetValue(r.resourceName, out double d0); dRes[r.resourceName] = d0 + r.amount; }
                    foreach (var r in rn) { dRes.TryGetValue(r.GetValue("name"), out double d0); dRes[r.GetValue("name")] = d0 + double.Parse(r.GetValue("amount"), CultureInfo.InvariantCulture); }
                }
                var sRes = PartResources(g);
                foreach (var k in dRes.Keys.Union(sRes.Keys))
                {
                    dRes.TryGetValue(k, out double a); sRes.TryGetValue(k, out double b);
                    if (Math.Abs(a - b) > ResTolerance(k)) { resOk = false; resLog.Add(g.Key + " " + k + " design " + a + " spawned " + b); }
                }
            }
            var tot = PartResources(res.Parts);
            Check(resOk, M + " match: every part's resources are as designed (" + (resLog.Count > 0 ? string.Join("; ", resLog.ToArray()) : string.Join(", ", tot.Select(k => k.Key + " " + k.Value.ToString("F1")).ToArray())) + ")");
            bool fullOk = res.Parts.All(p => p.Resources.Cast<PartResource>().All(r => designParts.Any(n => n.GetNodes("RESOURCE").Length > 0) || Math.Abs(r.amount - r.maxAmount) < Math.Max(1e-6, ResTolerance(r.resourceName))));
            Check(fullOk, M + " match: tanks are full as designed");
            var ids = FlightGlobals.VesselsLoaded.SelectMany(x => x.parts).Select(p => p.persistentId).ToList();
            var fids = FlightGlobals.VesselsLoaded.SelectMany(x => x.parts).Select(p => p.flightID).ToList();
            Check(ids.Distinct().Count() == ids.Count && fids.Distinct().Count() == fids.Count && res.Parts.All(p => p.flightID != 0),
                M + " spawn: every part has its own flight ID and persistent ID");
            // Stability: watched by the spawner for its first seconds, then a few more here.
            L(M + " spawn watch: " + res.Message);
            Check(res.MaxSpeedChange < (landed ? 0.1f : 0.05f) && res.MaxPartDrift < 0.05f && res.PartsLost == 0,
                M + " stable: no velocity kick or drift after unpacking (speed change " + res.MaxSpeedChange.ToString("F4") + " m/s, part drift " + res.MaxPartDrift.ToString("F4") + " m)");
            var rel = res.Parts.ToDictionary(p => p, p => port.part.transform.InverseTransformPoint(p.transform.position));
            double sma0 = v.orbit.semiMajorAxis;
            yield return Wait(5, "stability");
            float drift = rel.Max(kv => kv.Key == null ? 999f : (port.part.transform.InverseTransformPoint(kv.Key.transform.position) - kv.Value).magnitude);
            Check(v.parts.Count == partsBefore + designParts.Count && drift < 0.05f && (landed ? v.srfSpeed < 0.1 : Math.Abs(v.orbit.semiMajorAxis - orbitBefore.semiMajorAxis) < 100),
                M + " stable: 5 s later nothing broke or moved (parts " + v.parts.Count + ", drift " + drift.ToString("F4") + " m, "
                + (landed ? "ground speed " + v.srfSpeed.ToString("F4") + " m/s" : "semi-major axis change " + (v.orbit.semiMajorAxis - orbitBefore.semiMajorAxis).ToString("F2") + " m") + ")");
        }

        /// <summary>The port's stock release entry: Decouple Node / Undock, whichever stock shows for a PreAttached port.</summary>
        static string ReleaseLabel(ModuleShipyardPort port)
        {
            var dn = port.DockingNode;
            foreach (var n in new[] { "Decouple", "Undock" })
            {
                var e = dn.Events[n];
                if (e != null && e.active && e.guiActive) return e.GUIName;
            }
            return null;
        }

        IEnumerator SaveLoad(uint vesselId)
        {
            GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            var gp = GamePersistence.LoadGame("persistent", HighLogic.SaveFolder, true, false);
            L("save holds " + string.Join("; ", gp.flightState.protoVessels.Select(pv => pv.vesselName + " " + pv.persistentId + " " + pv.situation + " " + pv.protoPartSnapshots.Count + "p")));
            var dpv = gp.flightState.protoVessels.FirstOrDefault(pv => pv.persistentId == vesselId);
            if (dpv != null) foreach (var ps in dpv.protoPartSnapshots.Where(ps => ps.modules.Any(m => m.moduleName == "ModuleShipyardPort" || m.moduleName == "ModuleDockingNode")).Take(4))
                L("saved part " + ps.partName + " idx " + dpv.protoPartSnapshots.IndexOf(ps) + " parent " + ps.parentIdx + " attN [" + string.Join("; ", ps.attachNodes.Select(a => a.id + "," + a.partIdx)) + "] dn.state " + ps.modules.Where(m => m.moduleName == "ModuleDockingNode").Select(m => m.moduleValues.GetValue("state")).FirstOrDefault());
            FlightDriver.StartAndFocusVessel(gp, gp.flightState.protoVessels.FindIndex(pv => pv.persistentId == vesselId));
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
            yield return Wait(6, "back in flight");
            L("after load: vessels " + string.Join("; ", FlightGlobals.Vessels.Where(x => x != null).Select(x => x.vesselName + " " + x.persistentId + " " + x.situation + " " + (x.loaded ? x.parts.Count + "p" : "unloaded"))));
        }

        static string PortFreeText() { var p = Port(); if (p == null) return "no port"; string why; return p.IsPortFree(out why) ? "yes" : "no: " + why; }

        static Vessel VesselById(uint id) => FlightGlobals.Vessels.FirstOrDefault(x => x != null && x.persistentId == id);

        /// <summary>Save/load with the craft attached, then release with the stock decouple, then save/load again.</summary>
        IEnumerator ReleaseChecks(string M, string sp, int designParts, bool landed)
        {
            var port = Port();
            var v = port.vessel;
            uint vid = v.persistentId;
            int total = v.parts.Count;
            var resBefore = PartResources(v.parts);
            yield return SaveLoad(vid);
            port = Port(); v = port.vessel;
            var dn = port.DockingNode;
            L("after load: refNode " + (dn.referenceNode != null ? dn.referenceNode.id : "null") + " attached " + (dn.referenceNode?.attachedPart != null ? dn.referenceNode.attachedPart.partInfo.name : "null") + " state " + dn.state + " fsm " + dn.fsm.currentStateName + " port nodes [" + string.Join("; ", port.part.attachNodes.Select(a => a.id + "=" + (a.attachedPart != null ? a.attachedPart.partInfo.name : "-"))) + "]");
            Check(v.persistentId == vid && v.parts.Count == total && dn.referenceNode.attachedPart != null && dn.fsm.currentStateName == "PreAttached",
                M + " save/load: attached, the vessel reloads whole with the port PreAttached (" + v.parts.Count + " parts, " + dn.fsm.currentStateName + ")");
            var resAfter = PartResources(v.parts);
            Check(resBefore.All(kv => resAfter.TryGetValue(kv.Key, out double a) && Math.Abs(a - kv.Value) < Math.Max(1e-2, ResTolerance(kv.Key))),
                M + " save/load: resources unchanged");
            string label = ReleaseLabel(port);
            Check(label != null, M + " release: the port offers the stock release entry (" + label + ")");
            yield return PawShot(port.part, sp + "attached-port-menu");
            if (label == null) yield break;
            var root = dn.referenceNode.attachedPart;
            int vesselsBefore = FlightGlobals.Vessels.Count;
            var seen = new List<string>();
            yield return ClickPaw(port.part, label, seen);
            yield return Wait(1, "release");
            var craft = root != null ? root.vessel : null;
            Check(craft != null && craft != v && FlightGlobals.Vessels.Count == vesselsBefore + 1 && craft.parts.Count == designParts && v.parts.Count == total - designParts,
                M + " release: '" + label + "' separates the craft as its own vessel (" + (craft != null ? craft.parts.Count : 0) + " parts; construction vessel " + v.parts.Count + ")");
            Check(dn.referenceNode.attachedPart == null && dn.fsm.currentStateName != "PreAttached", M + " release: the port is free again (" + dn.fsm.currentStateName + ")");
            uint cid = craft != null ? craft.persistentId : 0;
            if (craft == null) yield break;
            yield return Wait(4, "after release");
            var rel = (craft.obt_velocity - v.obt_velocity).magnitude;
            Check(craft.parts.Count == designParts && v.parts.Count == total - designParts && rel < 1.5,
                M + " release: clean, nothing broke (craft " + craft.parts.Count + " parts, relative speed " + rel.ToString("F3") + " m/s)");
            Cam(landed ? 22 : 30, 0.2f, 0.9f);
            yield return Wait(1.5f, "camera");
            Shot(sp + "released");
            yield return Wait(1.5f, "screenshot");
            // Stock counts only ground contact as landed; the mod counts a craft resting on the construction craft as landed
            // (RestingOnYardLanded), within a physics frame or so of release.
            for (int i = 0; i < 20 && landed && craft != null && craft.situation == Vessel.Situations.FLYING; i++) yield return Wait(1, "craft settles");
            L(M + " released craft situation before save: " + (craft != null ? craft.situation.ToString() : "-"));
            if (landed) Check(craft != null && craft.situation == Vessel.Situations.LANDED, M + " release: the released craft resting on the construction craft counts as landed (" + (craft != null ? craft.situation.ToString() : "-") + ")");
            string craftName = craft.vesselName;
            yield return SaveLoad(vid);
            v = VesselById(vid); craft = VesselById(cid) ?? FlightGlobals.Vessels.FirstOrDefault(x => x != null && x.vesselName == craftName);
            Check(v != null && craft != null && craft.parts.Count == designParts && v.parts.Count == total - designParts && Port() != null && Port().IsPortFree(out _),
                M + " save/load after release: both vessels are back whole and the port is free (craft " + (craft != null ? craft.parts.Count + (craft.loaded ? " loaded" : " unloaded") : "missing") + ", construction vessel " + (v != null ? v.parts.Count.ToString() : "missing") + ", port free " + PortFreeText() + ")");
        }

        IEnumerator M6(string yardCraft, string orbitalYardCraft)
        {
            const string M = "M6";
            var made = new List<ShipyardJob>();

            // ---------------- a fresh sandbox game: nothing has built a stock app panel since loading
            Step(M + " fresh sandbox");
            yield return NewSandbox(FreshSave);
            yield return LaunchYard(yardCraft, "Runway");
            var port = Port();
            var vessel = port.vessel;
            yield return Wait(3, "port refresh");
            Cam(16, 0.25f, 0.9f);
            yield return NoButtonCheck("in flight before a job");
            StockAppUI.Reset();
            var j0 = MakeJob(port, new Dictionary<string, double> { ["Ore"] = 5 }, 100, "M6 fresh");
            yield return Wait(2, "port refresh");
            yield return NoButtonCheck("in flight during a job");
            Check(!FindObjectsOfType<KSP.UI.GenericAppFrame>().Any(f => f.name.Contains("KSPShipyard")), M + " fresh: no Shipyard panel in flight during a job");
            ShipyardScenario.Instance.DoCancel(j0);
            yield return Wait(2, "port refresh");
            yield return NoButtonCheck("in flight after the job");

            // ---------------- the port's Show/Hide build area toggles only the outline (no flight panel)
            Step(M + " area outline");
            port.ShowBuildArea();
            yield return Wait(2, "area shown");
            Check(ShipyardFlight.Instance != null && ShipyardFlight.Instance.ShownPort == port && GameObject.Find("KSPShipyard BuildArea") != null
                && !FindObjectsOfType<KSP.UI.GenericAppFrame>().Any(f => f.name.Contains("KSPShipyard")) && AccessTools.TypeByName("KSPShipyard.ShipyardAreaApp") == null,
                M + " area: Show build area draws the outline and opens no panel");
            Check(typeof(ShipyardFlight).GetMethod("OnGUI", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic) == null,
                M + " area: no IMGUI box");
            Check(NoShipyardButton(), M + " area: no Shipyard launcher button with the outline shown");
            Shot("m6-2-area-outline-no-panel");
            yield return Wait(1.5f, "screenshot");
            port.HideBuildArea();
            yield return Wait(1.5f, "hide");
            Check((ShipyardFlight.Instance == null || ShipyardFlight.Instance.ShownPort == null) && GameObject.Find("KSPShipyard BuildArea") == null,
                M + " area: Hide build area removes the outline");

            // ---------------- 200 parts, landed
            Step(M + " landed 200");
            var tower = TowerDesign(port, "M6 tower", 8, 24);
            L(M + ": tower design with " + (tower.GetNodes("PART").Length - 1) + " parts");
            int before = vessel.parts.Count;
            var ob = new Orbit(vessel.orbit);
            yield return CompleteAndSpawn(port, tower, "M6 tower landed", made);
            Cam(24, 0.15f, 0.9f);
            yield return SpawnChecks(M + " landed", port, tower, before, ob, true);
            Shot("m6-3-landed-200-attached");
            yield return Wait(1.5f, "screenshot");
            yield return ReleaseChecks(M + " landed", "m6-4-landed-", 200, true);

            // ---------------- the M4c design (variants, B9, TweakScale), in orbit
            Step(M + " orbit design");
            if (M4cDesign == null) { Check(false, M + " orbit: the M4c design is available (run M4c)"); yield break; }
            yield return LaunchYard(orbitalYardCraft, "LaunchPad");
            var home = FlightGlobals.GetHomeBody();
            // KSP's Set Orbit cheat can be undone when it lands while the craft is still settling on the pad (packing, clamps):
            // set it again until the orbit holds (periapsis above the atmosphere).
            for (int attempt = 0; attempt < 3; attempt++)
            {
                FlightGlobals.fetch.SetShipOrbit(FlightGlobals.Bodies.IndexOf(home), 0, home.Radius + 100000, 0, 0, 0, 0, 0);
                yield return Wait(12, "orbit settle");
                var av = FlightGlobals.ActiveVessel;
                L(M + " orbit set (attempt " + (attempt + 1) + "): " + (av != null ? av.situation + " PeA " + av.orbit.PeA.ToString("F0") + " ApA " + av.orbit.ApA.ToString("F0") : "no vessel"));
                if (av != null && av.situation == Vessel.Situations.ORBITING && av.orbit.PeA > home.atmosphereDepth) break;
            }
            yield return WarpToDay(FlightGlobals.ActiveVessel);
            yield return Wait(4, "after warp");
            port = Port(); vessel = port.vessel;
            Check(vessel.situation == Vessel.Situations.ORBITING, M + " orbit: the construction craft is in orbit (" + vessel.situation + ")");
            before = vessel.parts.Count; ob = new Orbit(vessel.orbit);
            yield return CompleteAndSpawn(port, M4cDesign, "M6 design orbit", made);
            Cam(14, 0.2f, 0.9f);
            yield return SpawnChecks(M + " orbit", port, M4cDesign, before, ob, false);
            var res = ShipyardSpawner.Last;
            if (res != null && res.Parts.Count > 0)
            {
                var rcs = res.Parts.FirstOrDefault(p => p.partInfo.name == "RCSblock.01.small");
                Check(rcs != null && rcs.variants?.SelectedVariant?.Name == "5Horn", M + " match: the stock variant is as designed (" + rcs?.variants?.SelectedVariant?.Name + ")");
                var b9 = res.Parts.FirstOrDefault(p => p.partInfo.name == "KSPShipyardTest.B9Tank");
                string sub = b9 != null ? ModVal(b9, "ModuleB9PartSwitch", "currentSubtype") : null;
                Check(b9 != null && sub == "LiquidFuel" && b9.Resources.Count == 1 && b9.Resources.Contains("LiquidFuel"),
                    M + " match: the B9 subtype and its resources are as designed (" + sub + ", " + (b9 != null ? string.Join(",", b9.Resources.Cast<PartResource>().Select(r => r.resourceName + " " + r.amount).ToArray()) : "-") + ")");
                var ts = res.Parts.FirstOrDefault(p => p.partInfo.name == "fuelTank");
                string scale = ts != null ? ModVal(ts, "TweakScale", "currentScale") : null;
                string dscale = M4cDesign.GetNodes("PART").Where(n => PartName(n) == "fuelTank").SelectMany(n => n.GetNodes("MODULE")).FirstOrDefault(m => m.GetValue("name") == "TweakScale")?.GetValue("currentScale");
                Check(ts != null && scale != null && dscale != null && Math.Abs(float.Parse(scale, CultureInfo.InvariantCulture) - float.Parse(dscale, CultureInfo.InvariantCulture)) < 1e-3,
                    M + " match: the TweakScale size is as designed (" + scale + " / design " + dscale + ")");
            }
            Shot("m6-5-orbit-design-attached");
            yield return Wait(1.5f, "screenshot");
            int designCount = M4cDesign.GetNodes("PART").Length - 1;
            yield return ReleaseChecks(M + " orbit", "m6-6-orbit-", designCount, false);

            // ---------------- 200 parts, in orbit (the released design craft is removed first)
            Step(M + " orbit 200");
            port = Port(); vessel = port.vessel;
            foreach (var other in FlightGlobals.VesselsLoaded.Where(x => x != vessel).ToList()) { L("removing released '" + other.vesselName + "'"); other.Die(); }
            yield return Wait(3, "removed");
            before = vessel.parts.Count; ob = new Orbit(vessel.orbit);
            tower = TowerDesign(port, "M6 tower", 8, 24);
            yield return CompleteAndSpawn(port, tower, "M6 tower orbit", made);
            Cam(24, 0.15f, 0.9f);
            yield return SpawnChecks(M + " orbit 200", port, tower, before, ob, false);
            Shot("m6-7-orbit-200-attached");
            yield return Wait(1.5f, "screenshot");
            yield return ReleaseChecks(M + " orbit 200", "m6-8-orbit-200-", 200, false);

            // ---------------- the stock VAB and SPH: no Shipyard button
            foreach (var fac in new[] { EditorFacility.VAB, EditorFacility.SPH })
            {
                Step(M + " stock " + fac);
                stockEditorVisit = true;
                EditorDriver.StartEditor(fac);
                yield return WaitScene(GameScenes.EDITOR);
                yield return Wait(6, "editor");
                Check(!EditorHost.Hosting && NoShipyardButton() && FindObjectsOfType<ShipyardApp>().Length == 0, M + " stock " + fac + ": no Shipyard launcher button in the stock editor");
                Shot("m6-9-stock-" + fac.ToString().ToLowerInvariant());
                yield return Wait(1.5f, "screenshot");
            }
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            stockEditorVisit = false;
            L(M + " results:\n  " + string.Join("\n  ", m4Results.ToArray()));
        }
    }
}
