using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using KSPShipyard;
using UnityEngine;

// M4b: designing on the real port in the hosted editor (PLAN §3, §7.2, §8, §9, §13). Builds a design with KSP's own
// attach and symmetry code onto the build port, checks the area (inside and outside), the cost of a full tank, the
// editor's staging list and part menus, saves while open, exits, loads the save (the design view reopens with the design),
// and begins construction (resources taken, job stored).
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        // ---------------------------------------------------------------- UI ownership (flight UI must not show over the editor)

        readonly List<GameObject> uiBefore = new List<GameObject>();
        readonly List<Canvas> rootCanvasesBefore = new List<Canvas>();

        void RecordUi()
        {
            uiBefore.Clear(); rootCanvasesBefore.Clear();
            foreach (var t in EditorHost.UiParents()) foreach (Transform c in t) uiBefore.Add(c.gameObject);
            foreach (var c in FindObjectsOfType<Canvas>()) if (c.isRootCanvas && !EditorHost.IsUiMasterCanvas(c)) rootCanvasesBefore.Add(c);
        }

        /// <summary>Whether anything of this UI object can be seen: active, with a non-zero effective CanvasGroup alpha and an
        /// enabled graphic, or any enabled renderer (the navball ball).</summary>
        static bool Visible(GameObject g)
        {
            if (g == null || !g.activeInHierarchy) return false;
            if (g.GetComponentsInChildren<Renderer>().Any(r => r.enabled)) return true;
            float alpha = 1;
            for (var t = g.transform; t != null; t = t.parent)
            {
                var cg = t.GetComponent<CanvasGroup>();
                if (cg != null && cg.enabled) { alpha *= cg.alpha; if (cg.ignoreParentGroups) break; }
            }
            return alpha > 0.01f && g.GetComponentsInChildren<UnityEngine.UI.Graphic>().Any(x => x.enabled && x.color.a > 0.01f);
        }

        /// <summary>Lists every visible UI object under the UI layers while the editor is open; fails on any that flight had.</summary>
        void UiCheck(string tag)
        {
            var active = new List<string>();
            var leaks = new List<string>();
            foreach (var t in EditorHost.UiParents())
                foreach (Transform c in t)
                    if (Visible(c.gameObject))
                    {
                        bool flight = uiBefore.Contains(c.gameObject);
                        active.Add(t.name + "/" + c.name + (flight ? " [FLIGHT]" : ""));
                        if (flight) leaks.Add(t.name + "/" + c.name);
                    }
            foreach (var c in FindObjectsOfType<Canvas>())
                if (c.isRootCanvas && c.enabled && !EditorHost.IsUiMasterCanvas(c))
                {
                    bool flight = rootCanvasesBefore.Contains(c);
                    active.Add("root canvas " + c.name + (flight ? " [FLIGHT]" : ""));
                    if (flight) leaks.Add("root canvas " + c.name);
                }
            L(tag + ": visible UI while open: " + string.Join(", ", active.ToArray()));
            Check(leaks.Count == 0, tag + ": no flight UI visible over the editor (" + leaks.Count + " leak(s)" + (leaks.Count > 0 ? ": " + string.Join(", ", leaks.ToArray()) : "") + ")");
        }

        // ---------------------------------------------------------------- driving KSP's own attach code like a click

        static readonly Type AttachmentType = typeof(EditorLogic).Assembly.GetType("Attachment");

        static object MakeAttachment(Part caller, Part parent, AttachModes mode, AttachNode callerNode, AttachNode otherNode, Vector3 pos, Quaternion rot)
        {
            var att = Activator.CreateInstance(AttachmentType, true);
            var tr = Traverse.Create(att);
            tr.Field("possible").SetValue(true);
            tr.Field("mode").SetValue(mode);
            tr.Field("potentialParent").SetValue(parent);
            tr.Field("caller").SetValue(caller);
            tr.Field("callerPartNode").SetValue(callerNode);
            tr.Field("otherPartNode").SetValue(otherNode);
            tr.Field("position").SetValue(pos);
            tr.Field("rotation").SetValue(rot);
            return att;
        }

        /// <summary>Picks a part from the part list (as a click on its icon), then drops it as the editor does on a valid attach
        /// point: the attachment is set, KSP's createSymmetry makes the counterparts, and the FSM's on_partAttached event attaches all.</summary>
        IEnumerator PickAndAttach(string partName, Func<Part, object> attachmentFor, int symMode, List<Part> result)
        {
            var el = EditorLogic.fetch;
            el.OnPartListIconTap(PartLoader.getPartInfoByName(partName));
            yield return Wait(1, "part held");
            var held = EditorLogic.SelectedPart;
            if (held == null) throw new Exception("picking " + partName + " held nothing");
            var att = attachmentFor(held);
            var tr = Traverse.Create(att);
            held.transform.SetPositionAndRotation(tr.Field("position").GetValue<Vector3>(), tr.Field("rotation").GetValue<Quaternion>());
            held.potentialParent = tr.Field("potentialParent").GetValue<Part>();
            held.attachMode = tr.Field("mode").GetValue<AttachModes>();
            Traverse.Create(el).Field("attachment").SetValue(att);
            el.symmetryMode = symMode;
            if (symMode > 0)
            {
                AccessTools.Method(typeof(EditorLogic), "createSymmetry").Invoke(el, new[] { (object)symMode, att });
                // As the place state does each frame: the counterparts' own attachments.
                Traverse.Create(el).Field("cPartAttachments").SetValue(AccessTools.Method(typeof(EditorLogic), "CheckSymPartsAttach").Invoke(el, new[] { att }));
            }
            else Traverse.Create(el).Field("cPartAttachments").SetValue(Array.CreateInstance(AttachmentType, 0));
            // Same frame: the place state recomputes the attachment from the mouse every frame.
            var fsm = Traverse.Create(el).Field("fsm").GetValue<KerbalFSM>();
            var evt = Traverse.Create(el).Field("on_partAttached").GetValue<KFSMEvent>();
            fsm.RunEvent(evt);
            yield return Wait(1, "attached");
            result.Clear();
            result.Add(held);
            result.AddRange(held.symmetryCounterparts);
            L("attached " + partName + " x" + result.Count + " to " + (held.parent != null ? held.parent.partInfo.name : "nothing") + "; ship parts " + el.ship.parts.Count + ", selected " + (EditorLogic.SelectedPart != null));
            el.symmetryMode = 0;
        }

        static object StackOn(Part held, Part parent, string parentNode)
        {
            var pn = parent.FindAttachNode(parentNode);
            var cn = held.FindAttachNode("bottom");
            var rot = parent.transform.rotation;
            var pos = parent.transform.TransformPoint(pn.position) - rot * cn.position;
            return MakeAttachment(held, parent, AttachModes.STACK, cn, pn, pos, rot);
        }

        /// <summary>Surface attachment found the editor's way: a ray onto the parent's collider, rotation and position as EditorLogic computes them.</summary>
        static object SurfaceOn(Part held, Part parent, Vector3 dir)
        {
            var origin = parent.transform.position + dir * 6f;
            var hits = Physics.RaycastAll(origin, -dir, 12f, global::Part.layerMask.value | 1);
            var hit = hits.Where(h => h.collider.GetComponentInParent<Part>() == parent).OrderBy(h => h.distance).FirstOrDefault();
            if (hit.collider == null) throw new Exception("no surface on " + parent.partInfo.name);
            var rot = Quaternion.LookRotation(hit.normal, parent.transform.rotation * Vector3.up) * Quaternion.LookRotation(held.srfAttachNode.orientation, Vector3.up);
            var pos = hit.point - rot * held.attRotation * held.srfAttachNode.position;
            return MakeAttachment(held, parent, AttachModes.SRF_ATTACH, held.srfAttachNode, null, pos, rot);
        }

        // ---------------------------------------------------------------- the test

        static Dictionary<string, double> VesselResources(Vessel v)
        {
            var d = new Dictionary<string, double>();
            foreach (var p in v.parts) foreach (var r in p.Resources) { d.TryGetValue(r.resourceName, out double h); d[r.resourceName] = h + r.amount; }
            return d;
        }

        static string Fmt(Dictionary<string, double> d) => string.Join(", ", d.OrderBy(k => k.Key).Select(k => k.Key + " " + k.Value.ToString("F2")).ToArray());

        IEnumerator WaitReady(string what)
        {
            float t = Time.realtimeSinceStartup;
            while (!EditorHost.Ready || DesignSession.Instance == null)
            {
                if (Time.realtimeSinceStartup - t > 80) throw new TimeoutException(what + ": the hosted editor never became ready");
                yield return new WaitForSecondsRealtime(0.5f);
                L("  waiting for " + what);
            }
            yield return Wait(3, "editor settle");
        }

        IEnumerator WaitClosed(string what)
        {
            float t = Time.realtimeSinceStartup;
            while (EditorHost.Hosting)
            {
                if (Time.realtimeSinceStartup - t > 60) throw new TimeoutException(what + ": the hosted editor did not close");
                yield return new WaitForSecondsRealtime(0.25f);
                L("  waiting for " + what + " to close");
            }
            yield return null; yield return null;
        }

        void RootCheck(string tag, ModuleShipyardPort port)
        {
            var root = EditorLogic.RootPart;
            var pt = port.part.transform;
            float d = (root.transform.position - pt.position).magnitude, a = Quaternion.Angle(root.transform.rotation, pt.rotation);
            var rn = root.FindAttachNode(port.DockingNode.referenceNode.id);
            port.GetFrame(out var fp, out _);
            float nd = (root.transform.TransformPoint(rn.position) - fp).magnitude;
            L(tag + ": design root " + root.partInfo.name + " at " + root.transform.position + " real port at " + pt.position + " (offset " + d.ToString("F4") + " m, " + a.ToString("F3") + " deg); root node to port node " + nd.ToString("F4") + " m");
            Check(root.partInfo.name == port.part.partInfo.name && d < 0.001f && a < 0.05f && nd < 0.001f, tag + ": the design is rooted on the real build port (same part, same position and orientation)");
            bool hidden = root.GetComponentsInChildren<Renderer>(true).Where(r => r.GetComponentInParent<global::Part>() == root).All(r => !r.enabled);
            Check(hidden, tag + ": the design root's own meshes are hidden (the real port renders there)");
        }

        IEnumerator M4b(string yardCraft)
        {
            Step("M4b construction craft");
            if (FlightGlobals.ActiveVessel == null || FlightGlobals.ActiveVessel.vesselName != "ShipyardTestYard")
                yield return LaunchYard(yardCraft);
            var port = Port();
            var vessel = port.vessel;
            yield return Wait(2, "port event refresh");
            var resBefore = VesselResources(vessel);
            L("M4b: construction craft resources " + Fmt(resBefore));
            string globalBefore = FlightGlobalState(), renderBefore = FlightRenderState();
            float tsBefore = Time.timeScale;
            hostLog.Clear();
            Application.logMessageReceived += HostLogHook;

            // ---------------- open, root on the real port
            Step("M4b open");
            RecordUi();
            port.DesignCraftHere();
            yield return WaitReady("M4b open");
            var el = EditorLogic.fetch;
            Check(Time.timeScale == 0f && FlightDriver.Pause, "M4b: frozen while open");
            RootCheck("M4b", port);
            Check(el.ship.parts.Count == 1, "M4b: the design starts with the root only (" + el.ship.parts.Count + ")");
            UiCheck("M4b open");
            var rootPart = EditorLogic.RootPart;

            // ---------------- build: tank on the port, 3 radial decouplers (symmetry), probe core on top
            Step("M4b build");
            var got = new List<Part>();
            string rootNode = port.DockingNode.referenceNode.id;
            yield return PickAndAttach("fuelTank", h => StackOn(h, EditorLogic.RootPart, rootNode), 0, got);
            var tank = got[0];
            Check(tank.parent == EditorLogic.RootPart && el.ship.parts.Contains(tank), "M4b: FL-T400 attached to the port root by KSP's attach code");
            yield return PickAndAttach("radialDecoupler", h => SurfaceOn(h, tank, tank.transform.right), 2, got);
            var decouplers = new List<Part>(got);
            Check(decouplers.Count == 3 && decouplers.All(p => p.parent == tank && el.ship.parts.Contains(p)) && decouplers[0].symmetryCounterparts.Count == 2,
                "M4b: 3 radial decouplers attached with KSP's radial symmetry (" + decouplers.Count + " part(s), counterparts " + decouplers[0].symmetryCounterparts.Count + ")");
            yield return PickAndAttach("probeCoreOcto", h => StackOn(h, tank, "top"), 0, got);
            var probe = got[0];
            Check(probe.parent == tank, "M4b: probe core stacked on the tank");
            Check(el.ship.parts.Count == 6, "M4b: design has 6 parts with the root (" + el.ship.parts.Count + ")");
            // Positions in the live world, relative to the real port.
            port.GetFrame(out var fp, out var fr);
            foreach (var p in el.ship.parts)
                L("  design part " + p.partInfo.name + " at port-frame " + (Quaternion.Inverse(fr) * (p.transform.position - fp)).ToString("F3") + " visible renderers " + p.GetComponentsInChildren<Renderer>().Count(r => r.enabled));
            var tankLocal = Quaternion.Inverse(fr) * (tank.transform.position - fp);
            Check(Mathf.Abs(tankLocal.x) < 0.05f && Mathf.Abs(tankLocal.z) < 0.05f && tankLocal.y > 0.3f && tankLocal.y < 3f, "M4b: the tank sits on the real port, along its outward axis (" + tankLocal.ToString("F3") + ")");
            Check(tank.GetComponentsInChildren<Renderer>().Any(r => r.enabled) && tank.gameObject.activeInHierarchy, "M4b: design parts are visible in the world");
            DesignSession.Instance.Check();
            yield return Wait(2, "check");
            var vab = EditorCamera.Instance.GetComponent<VABCamera>();
            if (vab != null && vab.enabled) { vab.camHdg += 0.9f; vab.camPitch = 0.35f; }
            yield return Wait(3, "camera");
            Shot("m4b-1-design-on-port");
            yield return Wait(1.5f, "screenshot");

            // ---------------- area check: inside, then outside (the offset gizmo's move), then inside again
            Step("M4b area");
            var s = DesignSession.Instance;
            Check(s.OutsideParts.Count == 0, "M4b: all design parts inside the build area (" + s.OutsideParts.Count + " outside)");
            Check(s.CanBegin && el.launchBtn.interactable, "M4b: Begin enabled with everything inside (reasons: " + string.Join(" | ", s.BlockReasons.ToArray()) + ")");
            var probePos = probe.transform.position;
            probe.transform.position = probePos + fr * new Vector3(9f, 0, 0);   // as the offset gizmo moves a part
            GameEvents.onEditorShipModified.Fire(el.ship);
            s.Check();
            yield return Wait(1.5f, "check");
            Check(s.OutsideParts.Contains(probe), "M4b: a part moved 9 m sideways is outside the build area (" + string.Join(", ", s.OutsideParts.Select(p => p.partInfo.name).ToArray()) + ")");
            Check(!s.CanBegin && !el.launchBtn.interactable && s.BlockReasons.Any(r => r.Contains("outside")), "M4b: Begin is disabled with the reason shown (" + string.Join(" | ", s.BlockReasons.ToArray()) + ")");
            int jobsBefore = ShipyardScenario.Instance.Jobs.Count;
            s.BeginConstruction();
            yield return Wait(1, "begin refused");
            Check(EditorHost.Ready && ShipyardScenario.Instance.Jobs.Count == jobsBefore, "M4b: Begin with a part outside creates no job and keeps the editor open");
            Shot("m4b-2-area-outside");
            yield return Wait(1.5f, "screenshot");
            probe.transform.position = probePos;
            GameEvents.onEditorShipModified.Fire(el.ship);
            s.Check();
            yield return Wait(1, "check");
            Check(s.OutsideParts.Count == 0 && s.CanBegin, "M4b: moved back inside, Begin enabled again");

            // ---------------- cost (full tank)
            Step("M4b cost");
            var c = s.Cost;
            double lf = tank.Resources["LiquidFuel"].maxAmount, ox = tank.Resources["Oxidizer"].maxAmount;
            double ore = c.DryMass / PartResourceLibrary.Instance.GetDefinition("Ore").density;
            L("M4b cost: dry " + c.DryMass.ToString("F4") + " t parts " + c.PartCount + " work " + c.WorkHours.ToString("F2") + " h rate " + c.Rate + " est " + c.EstimatedHours.ToString("F2")
                + " h; materials " + Fmt(c.Materials) + "; contained " + Fmt(c.Contained) + "; total " + Fmt(c.Total));
            Check(c.PartCount == 5, "M4b cost: 5 design parts (root excluded) (" + c.PartCount + ")");
            Check(c.Total.TryGetValue("LiquidFuel", out var tlf) & c.Total.TryGetValue("Oxidizer", out var tox) && Math.Abs(tlf - lf) < 1e-3 && Math.Abs(tox - ox) < 1e-3,
                "M4b cost: the full tank costs its full contents (LiquidFuel " + tlf + "/" + lf + ", Oxidizer " + tox + "/" + ox + ")");
            Check(c.Total.TryGetValue("Ore", out var tore) && Math.Abs(tore - ore) < 1e-3, "M4b cost: Ore = dry mass x tonnesPerTonne 1 / Ore density (" + tore.ToString("F3") + " vs " + ore.ToString("F3") + ")");
            Check(c.Contained.ContainsKey("ElectricCharge"), "M4b cost: the probe core's ElectricCharge is a contained cost");
            double expectWork = 10 + 5 * c.DryMass + 0.5 * c.PartCount;
            Check(Math.Abs(c.WorkHours - expectWork) < 1e-6 && c.Rate > 0 && c.EstimatedHours > 0, "M4b cost: work " + c.WorkHours.ToString("F3") + " engineer-hours (expected " + expectWork.ToString("F3") + "), time " + c.EstimatedHours.ToString("F2") + " h with the engineer aboard");
            // Half-empty tank costs half (the editor's own resource slider sets the amount).
            tank.Resources["LiquidFuel"].amount = lf / 2;
            GameEvents.onEditorShipModified.Fire(el.ship);
            s.Check();
            Check(Math.Abs(s.Cost.Total["LiquidFuel"] - lf / 2) < 1e-3, "M4b cost: a half-full tank costs half its LiquidFuel (" + s.Cost.Total["LiquidFuel"] + ")");
            tank.Resources["LiquidFuel"].amount = lf;
            GameEvents.onEditorShipModified.Fire(el.ship);
            s.Check();
            Shot("m4b-3-cost-panel");
            yield return Wait(1.5f, "screenshot");

            // ---------------- the editor's staging list and part menu
            Step("M4b staging and part menu");
            var sm = KSP.UI.Screens.StageManager.Instance;
            Check(sm != null && EditorHost.FlightStageManager != null && sm != EditorHost.FlightStageManager, "M4b staging: the editor's own StageManager is active while hosted (flight's set aside)");
            Check(sm != null && sm.gameObject.activeInHierarchy && !uiBefore.Any(g => sm.transform.IsChildOf(g.transform)), "M4b staging: the editor staging list is visible and is the editor's UI");
            int stages = KSP.UI.Screens.StageManager.StageCount;
            var stagedParts = sm.Stages.SelectMany(g => g.Icons).Select(i => i.Part).Where(p => p != null).ToList();
            bool decInStage = decouplers.Any(p => stagedParts.Contains(p));
            L("M4b staging: staged parts [" + string.Join(", ", stagedParts.Select(p => p.partInfo.name).ToArray()) + "]");
            L("M4b staging: " + stages + " stage(s); decoupler inverseStage " + string.Join(",", decouplers.Select(p => p.inverseStage.ToString()).ToArray()));
            Check(stages >= 1 && decInStage, "M4b staging: the radial decouplers appear in the editor's staging list (" + stages + " stage(s))");
            var entries = new List<string>();
            yield return OpenPaw(tank, entries);
            var w = UIPartActionController.Instance.windows.Find(x => x != null && x.part == tank);
            bool editorSliders = w != null && w.GetComponentsInChildren<UIPartActionResourceEditor>(true).Length >= 2;
            Check(w != null && editorSliders, "M4b part menu: the tank's menu opens in editor mode with resource amount sliders (" + (w != null ? w.GetComponentsInChildren<UIPartActionResourceEditor>(true).Length : 0) + " editor resource item(s))");
            Check(w != null && w.transform.IsChildOf(KSP.UI.UIMasterController.Instance.actionCanvas.transform) && w.gameObject.activeInHierarchy, "M4b part menu: the window is visible over the editor");
            yield return Wait(1, "menu layout");
            Shot("m4b-4-staging-and-part-menu");
            yield return Wait(1.5f, "screenshot");
            UIPartActionController.Instance.Deselect(true);
            UiCheck("M4b staging");

            // ---------------- the root can't be deleted or picked
            Step("M4b root lock");
            AccessTools.Method(typeof(EditorLogic), "deletePart").Invoke(el, new object[] { EditorLogic.RootPart, false, false });
            yield return null;
            Check(EditorLogic.RootPart != null && el.ship.parts.Contains(EditorLogic.RootPart), "M4b: deleting the root (build port) is refused");

            // ---------------- VAB/SPH switch: per port, keeps the design
            Step("M4b style switch");
            var namesBefore = el.ship.parts.Select(p => p.partInfo.name).OrderBy(n => n).ToList();
            var oldSession = DesignSession.Instance;
            el.switchEditorBtn.onClick.Invoke();
            float ts0 = Time.realtimeSinceStartup;
            bool sawUnfrozen = false;
            while (DesignSession.Instance == null || DesignSession.Instance == oldSession || !EditorHost.Ready)
            {
                if (Time.timeScale != 0f || !FlightDriver.Pause) sawUnfrozen = true;
                if (Time.realtimeSinceStartup - ts0 > 60) throw new TimeoutException("the style switch did not reopen");
                yield return null;
            }
            L("style switch reopened after " + (Time.realtimeSinceStartup - ts0).ToString("F1") + " s");
            Check(!sawUnfrozen, "M4b: the game stayed frozen through the style switch");
            yield return Wait(3, "editor settle");
            el = EditorLogic.fetch;
            var namesNow = el.ship.parts.Select(p => p.partInfo.name).OrderBy(n => n).ToList();
            Check(EditorHost.Facility == EditorFacility.SPH && port.designInSPH && EditorCamera.Instance.GetComponent<SPHCamera>().enabled,
                "M4b: the VAB/SPH switch sets the port's style to SPH and reopens with SPH controls");
            Check(namesNow.SequenceEqual(namesBefore), "M4b: the design is kept across the style switch (" + namesNow.Count + " parts)");
            Check(Time.timeScale == 0f && FlightDriver.Pause, "M4b: still frozen after the switch");
            RootCheck("M4b after switch", port);
            UiCheck("M4b after switch");
            Shot("m4b-5-sph-style");
            yield return Wait(1.5f, "screenshot");

            // ---------------- save while open
            Step("M4b save while open");
            const string openSave = "shipyard-m4b-open";
            var game = HighLogic.CurrentGame;
            game.Updated();
            GamePersistence.SaveGame(game, openSave, HighLogic.SaveFolder, SaveMode.OVERWRITE);
            var saved = ConfigNode.Load(Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, openSave + ".sfs"));
            var scen = saved.GetNode("GAME").GetNodes("SCENARIO").FirstOrDefault(n => n.GetValue("name") == "ShipyardScenario");
            var open = scen?.GetNode("OPEN_DESIGN");
            var savedNames = open?.GetNode("DESIGN")?.GetNodes("PART").Select(n => { var v = n.GetValue("part"); return v.Substring(0, v.LastIndexOf('_')); }).OrderBy(n => n).ToList() ?? new List<string>();
            Check(open != null && savedNames.SequenceEqual(namesBefore),
                "M4b save: the save holds the open design (" + savedNames.Count + " parts: " + string.Join(", ", savedNames.ToArray()) + ")");

            // ---------------- Exit: closes in place, no trace
            Step("M4b exit");
            el.exitBtn.onClick.Invoke();
            yield return WaitClosed("exit");
            Application.logMessageReceived -= HostLogHook;
            string globalAfter = FlightGlobalState();
            Check(Time.timeScale == tsBefore && !EditorHost.Hosting, "M4b exit: closed in place, time as before (timeScale " + Time.timeScale + ")");
            Check(globalAfter == globalBefore, "M4b exit: flight globals identical (camera, scenes, locks, ids, staging, UI)");
            if (globalAfter != globalBefore) L("M4b exit DIFF\n   before: " + globalBefore + "\n   after:  " + globalAfter);
            Check(FlightRenderState() == renderBefore, "M4b exit: render state identical");
            Check(ShipyardScenario.Instance.Jobs.Count == jobsBefore && ConstructionContext.Current == null, "M4b exit: no job, no context");
            var resExit = VesselResources(vessel);
            Check(resExit.All(kv => Math.Abs(kv.Value - resBefore[kv.Key]) < 1e-6), "M4b exit: nothing taken from the construction craft");
            Check(FindObjectsOfType<global::Part>().Count(p => p.vessel == null) == 0, "M4b exit: no design parts left in the world");
            Check(hostLog.Count == 0, "M4b: log clean while designing (" + hostLog.Count + ")");
            foreach (var l in hostLog) L("  log: " + l);
            yield return Wait(3, "flight after exit");
            Check(vessel.srfSpeed < 0.1, "M4b exit: flight carries on normally (vessel at rest)");
            yield return PortMenuCheck(true);   // flight's own part menus work again
            HideUI(true); yield return null; yield return null;
            Shot("m4b-6-after-exit");
            yield return Wait(1, "screenshot"); HideUI(false);

            // ---------------- load the save made while open: re-frozen, design view reopened with the design
            Step("M4b load the open save");
            var g2 = GamePersistence.LoadGame(openSave, HighLogic.SaveFolder, true, false);
            int idx = g2.flightState.protoVessels.FindIndex(pv => pv.persistentId == vessel.persistentId);
            L("M4b: loading " + openSave + ", vessel index " + idx);
            FlightDriver.StartAndFocusVessel(g2, idx);
            yield return WaitScene(GameScenes.FLIGHT);
            float t0 = Time.realtimeSinceStartup;
            while (!EditorHost.Ready || DesignSession.Instance == null)
            {
                if (Time.realtimeSinceStartup - t0 > 180) throw new TimeoutException("the design view did not reopen after loading");
                yield return new WaitForSecondsRealtime(1f);
                L("  waiting for the design view to reopen");
            }
            yield return Wait(3, "reopened");
            hostLog.Clear();
            Application.logMessageReceived += HostLogHook;
            port = Port(); vessel = port.vessel; el = EditorLogic.fetch;
            var namesLoaded = el.ship.parts.Select(p => p.partInfo.name).OrderBy(n => n).ToList();
            Check(Time.timeScale == 0f && FlightDriver.Pause, "M4b load: the game is frozen again after loading");
            Check(namesLoaded.SequenceEqual(namesBefore), "M4b load: the design view reopened with the design (" + namesLoaded.Count + " parts: " + string.Join(", ", namesLoaded.ToArray()) + ")");
            Check(EditorHost.Facility == EditorFacility.SPH, "M4b load: reopened in the saved style (SPH)");
            RootCheck("M4b load", port);
            var tank2 = el.ship.parts.First(p => p.partInfo.name == "fuelTank");
            port.GetFrame(out fp, out fr);
            var tankLocal2 = Quaternion.Inverse(fr) * (tank2.transform.position - fp);
            Check((tankLocal2 - tankLocal).magnitude < 0.01f, "M4b load: design parts at the same place on the port (" + tankLocal2.ToString("F3") + ")");
            var dec2 = el.ship.parts.First(p => p.partInfo.name == "radialDecoupler");
            Check(dec2.symmetryCounterparts.Count == 2, "M4b load: symmetry restored");
            UiCheck("M4b load");
            yield return Wait(1, "settle");
            Shot("m4b-7-reopened-after-load");
            yield return Wait(1.5f, "screenshot");

            // ---------------- Begin: job stored, all resources taken, closes in place
            Step("M4b begin");
            resBefore = VesselResources(vessel);
            s = DesignSession.Instance;
            s.Check();
            var cost = new Dictionary<string, double>(s.Cost.Total);
            Check(s.CanBegin, "M4b begin: allowed (" + string.Join(" | ", s.BlockReasons.ToArray()) + ")");
            jobsBefore = ShipyardScenario.Instance.Jobs.Count;
            el.launchBtn.onClick.Invoke();
            yield return WaitClosed("begin");
            yield return Wait(1, "charge");
            Application.logMessageReceived -= HostLogHook;
            var job = DesignSession.LastBegun;
            var resAfter = VesselResources(vessel);
            L("M4b begin: job " + (job != null ? job.Describe() : "none") + "; resources before " + Fmt(resBefore) + "; after " + Fmt(resAfter));
            Check(job != null && ShipyardScenario.Instance.Jobs.Contains(job) && ShipyardScenario.Instance.Jobs.Count == jobsBefore + 1, "M4b begin: the job is stored in ShipyardScenario");
            Check(job != null && job.State == JobState.Running && job.PortPartPersistentId == port.part.persistentId && job.Design != null && job.Design.GetNodes("PART").Length == 6,
                "M4b begin: job charged (Running) on this port with the 6-part design rooted on the port");
            bool taken = cost.All(kv => Math.Abs((resBefore[kv.Key] - resAfter[kv.Key]) - kv.Value) < 1e-3) && job != null && cost.All(kv => Math.Abs(job.Ledger[kv.Key] - kv.Value) < 1e-6);
            Check(taken, "M4b begin: all resources taken at Begin, and the ledger records exactly that (" + Fmt(cost) + ")");
            Check(!EditorHost.Hosting && Time.timeScale > 0f && !FlightDriver.Pause, "M4b begin: closed in place and the game runs again (timeScale " + Time.timeScale + ")");
            Check(FindObjectsOfType<global::Part>().Count(p => p.vessel == null) == 0, "M4b begin: placeholders removed");
            yield return Wait(2, "port events");
            Check(!port.Events["DesignCraftHere"].active, "M4b begin: Design craft here is no longer offered on the busy port");
            Check(hostLog.Count == 0, "M4b: log clean after reopening and Begin (" + hostLog.Count + ")");
            foreach (var l in hostLog) L("  log: " + l);
            GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            var p2 = ConfigNode.Load(Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, "persistent.sfs"));
            var sc2 = p2.GetNode("GAME").GetNodes("SCENARIO").FirstOrDefault(n => n.GetValue("name") == "ShipyardScenario");
            Check(sc2 != null && sc2.GetNodes("JOB").Length == 1 && sc2.GetNode("JOB").GetNode("LEDGER") != null && sc2.GetNode("OPEN_DESIGN") == null, "M4b begin: the job and its ledger are in the save; no open-design flag");
            HideUI(true); yield return null; yield return null;
            Shot("m4b-8-after-begin");
            yield return Wait(1, "screenshot"); HideUI(false);
            L("M4b results:\n  " + string.Join("\n  ", m4Results.ToArray()));
        }
    }
}
