using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KSP.UI.Screens;
using KSPShipyard;
using UnityEngine;

// Bug-fix pass 10 (0.1.6), run on a copy of a real save (flag file "shipyard-dev-repro" in the KSP root holding
// "saveFolder|saveName|craftFile|portPartName"): a craft clipping into the construction vessel is placed without a lasting
// push after a near-max time warp (A), and the build port proxy takes parts only on its docking node, checked with real
// drags from the part list (B).
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        static string ReproSpec() { var f = Path.Combine(KSPUtil.ApplicationRootPath, "shipyard-dev-repro"); return File.Exists(f) ? File.ReadAllText(f).Trim() : null; }

        static ModuleShipyardPort PortOn(string partName)
        {
            foreach (var v in FlightGlobals.VesselsLoaded)
                foreach (var p in v.parts)
                    if (p.partInfo.name == partName) { var m = p.FindModuleImplementing<ModuleShipyardPort>(); if (m != null) return m; }
            return null;
        }

        int partDeaths;
        void OnPartDie(Part p) { partDeaths++; L("  part died: " + (p != null ? p.partInfo.name + " of " + p.vessel?.vesselName : "?")); }
        int jointBreaks;
        void OnJointBreak(EventReport r) { jointBreaks++; L("  joint break: " + r.origin?.partInfo?.name + " " + r.msg); }

        IEnumerator Repro(string spec)
        {
            const string M = "BF10";
            var a = spec.Split('|');
            string folder = a[0], saveName = a[1], craft = Path.Combine(KSPUtil.ApplicationRootPath, "saves", a[0], "Ships", "VAB", a[2]), portName = a[3];
            Step(M + " load " + folder + "/" + saveName);
            yield return new WaitForSeconds(5);
            HighLogic.SaveFolder = folder;
            var game = GamePersistence.LoadGame(saveName, folder, true, false);
            if (game == null) throw new Exception("could not load " + folder + "/" + saveName);
            HighLogic.CurrentGame = game;
            FlightDriver.StartAndFocusVessel(game, game.flightState.activeVesselIdx);
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
            yield return Wait(15, "base settles");
            GameEvents.onPartDie.Add(OnPartDie);
            GameEvents.onJointBreak.Add(OnJointBreak);
            var port = PortOn(portName);
            if (port == null) throw new Exception("no shipyard port on a " + portName);
            if (FlightGlobals.ActiveVessel != port.vessel) { FlightGlobals.SetActiveVessel(port.vessel); yield return Wait(5, "switch"); port = PortOn(portName); }
            var vessel = port.vessel;
            L(M + " base '" + vessel.vesselName + "' " + vessel.situation + " " + vessel.parts.Count + " parts; port " + port.part.partInfo.name + " node " + port.DockingNode.referenceNode.id);
            yield return FocusKsp();

            // ---------------- B: the proxy takes parts only on its docking node (real drags from the part list)
            Step(M + " proxy nodes");
            FlightCamera.fetch.SetTargetPart(port.part);
            Cam(9, 0.12f, 2.2f);
            yield return Wait(3, "camera on the port");
            port.DesignCraftHere();
            yield return WaitReady(M + " open");
            var el = EditorLogic.fetch;
            var root = EditorLogic.RootPart;
            string nodeId = port.DockingNode.referenceNode.id;
            var vabc = EditorCamera.Instance != null ? EditorCamera.Instance.GetComponent<VABCamera>() : null;
            if (vabc != null)
            {
                HarmonyLib.AccessTools.Field(typeof(VABCamera), "distance").SetValue(vabc, Mathf.Max(vabc.minDistance, 6f));
                vabc.camPitch = 0.15f;
                yield return Wait(2, "editor camera close");
            }
            L(M + " proxy nodes [" + string.Join(", ", root.attachNodes.Select(n => n.id).ToArray()) + "], surface attach " + root.attachRules.allowSrfAttach);
            Check(root.attachNodes.All(n => n.id == nodeId) && !root.attachRules.allowSrfAttach, M + " B: the proxy keeps only its docking node '" + nodeId + "' and no surface attach");
            var others = port.part.partInfo.partPrefab.attachNodes.Where(n => n.id != nodeId).ToList();
            var icon = FindObjectsOfType<EditorPartIcon>().FirstOrDefault(i => i.gameObject.activeInHierarchy && !i.isGrey && i.partInfo != null
                && i.partInfo.partPrefab.attachNodes.Count >= 2 && i.partInfo.partPrefab.attachRules.stack);
            if (icon == null) { Check(false, M + " B: no stackable part icon in the list"); }
            else
            {
                L(M + " B: dragging " + icon.partInfo.name);
                var targets = new List<KeyValuePair<string, Vector3>>();
                foreach (var n in others) targets.Add(new KeyValuePair<string, Vector3>("node " + n.id, root.transform.TransformPoint(n.position)));
                // The proxy's side (surface attach).
                var rb = root.GetComponentsInChildren<Collider>().Where(c => c.enabled).Select(c => c.bounds).FirstOrDefault();
                targets.Add(new KeyValuePair<string, Vector3>("side", rb.center + FlightCamera.fetch.mainCamera.transform.right * -rb.extents.magnitude * 0.6f));
                targets.Add(new KeyValuePair<string, Vector3>("docking node " + nodeId, root.transform.TransformPoint(root.FindAttachNode(nodeId).position)));
                foreach (var t in targets)
                {
                    yield return FocusKsp();
                    var before = new HashSet<Part>(FindObjectsOfType<Part>());
                    int kids = root.children.Count;
                    var to = WorldToScreen(t.Value);
                    L(M + " B drag to " + t.Key + " at " + to + " (world " + t.Value + ")");
                    // KSP picks a part from the list on a click; it then follows the cursor and a click places it.
                    var from = ScreenCenter(icon.gameObject);
                    yield return OsClick(from, false);
                    yield return Wait(1, "picked");
                    L(M + " B picked: held " + (EditorLogic.SelectedPart != null ? EditorLogic.SelectedPart.partInfo.name : "none"));
                    for (int k = 1; k <= 30; k++) { MoveCursor(Vector2.Lerp(from, to, k / 30f)); yield return null; }
                    yield return Wait(1, "hover");
                    var hp = EditorLogic.SelectedPart;
                    L(M + " B hovering " + t.Key + ": held " + (hp != null ? hp.partInfo.name + " potential parent " + (hp.potentialParent != null ? hp.potentialParent.partInfo.name : "none") : "none"));
                    Shot("bf10-hover-" + t.Key.Replace(' ', '-'));
                    yield return Wait(0.5f, "shot");
                    yield return OsClick(to, false);
                    yield return Wait(1.5f, "drop");
                    var added = FindObjectsOfType<Part>().Where(p => !before.Contains(p)).ToList();
                    bool attached = root.children.Count > kids;
                    foreach (var np in added.Where(x => x != null))
                    {
                        var on = root.attachNodes.FirstOrDefault(n => n.attachedPart == np);
                        L(M + " B " + t.Key + ": " + np.partInfo.name + " attach mode " + np.attachMode + ", on proxy node " + (on != null ? on.id : "none")
                            + ", surface on proxy " + (np.srfAttachNode != null && np.srfAttachNode.attachedPart == root) + ", at " + root.transform.InverseTransformPoint(np.transform.position).ToString("F2") + " in the proxy's frame");
                        if (!t.Key.StartsWith("docking") && attached) attached = on == null || on.id != nodeId;   // snapped to the docking node instead: correct
                    }
                    L(M + " B " + t.Key + ": root children " + kids + " -> " + root.children.Count + ", new parts [" + string.Join(", ", added.Select(p => p.partInfo.name + (p.parent != null ? " on " + p.parent.partInfo.name : " loose") + (el.ship.parts.Contains(p) ? " in ship" : "")).ToArray()) + "], held " + (EditorLogic.SelectedPart != null ? EditorLogic.SelectedPart.partInfo.name : "none"));
                    Shot("bf10-drag-" + t.Key.Replace(' ', '-'));
                    yield return Wait(0.5f, "shot");
                    if (t.Key.StartsWith("docking")) Check(attached, M + " B: a real drag onto the docking node attaches the part");
                    else Check(!attached, M + " B: a real drag onto the proxy's " + t.Key + " does not attach the part");
                    // Clean up: a held part is dropped on the part list (stock: deleted); an attached or loose one is deleted.
                    if (EditorLogic.SelectedPart != null) { yield return OsClick(ScreenCenter(icon.gameObject), false); yield return Wait(1, "deleted"); }
                    foreach (var p in added.Where(p => p != null && p.parent == root)) RemovePart(p);
                    foreach (var p in FindObjectsOfType<Part>().Where(p => !before.Contains(p) && p.parent == null && p != EditorLogic.RootPart)) { L(M + " B: deleting loose " + p.partInfo.name); Destroy(p.gameObject); }
                    yield return Wait(1, "clean");
                }
            }

            // ---------------- the design: the craft merged and put on the docking node
            Step(M + " merge");
            el.loadBtn.onClick.Invoke();
            yield return Wait(1, "unsaved-changes popup");
            var pop = FindObjectsOfType<PopupDialog>().FirstOrDefault(p => p.dialogToDisplay != null && p.dialogToDisplay.Options != null && p.dialogToDisplay.Options.Length >= 3);
            if (pop != null) (pop.dialogToDisplay.Options[2] as DialogGUIButton)?.uiItem?.GetComponent<UnityEngine.UI.Button>()?.onClick.Invoke();
            yield return Wait(2, "load dialog");
            var dlg = FindObjectOfType<CraftBrowserDialog>();
            if (dlg == null) throw new Exception("no craft browser");
            if (dlg.OnConfigNodeSelected != null) dlg.OnConfigNodeSelected(ConfigNode.Load(craft), CraftBrowserDialog.LoadType.Merge);
            else dlg.OnFileSelected?.Invoke(craft, CraftBrowserDialog.LoadType.Merge);
            dlg.Dismiss();
            yield return Wait(3, "merge");
            var held = EditorLogic.SelectedPart;
            L(M + " merged: held " + (held != null ? held.partInfo.name + " variant " + held.variants?.SelectedVariant?.Name : "nothing"));
            var got = new List<Part>();
            yield return AttachHeld(h => StackNodes(h, "bottom", root, nodeId), got);
            var ds = DesignSession.Instance;
            ds.Check();
            yield return Wait(2, "check");
            L(M + " design: " + (el.ship.parts.Count - 1) + " parts; reasons [" + string.Join(" | ", ds.BlockReasons.ToArray()) + "]");
            Cam(25, 0.3f, 2.2f);
            Shot("bf10-design");
            yield return Wait(0.5f, "shot");
            yield return FocusKsp();
            yield return OsClick(ScreenCenter(el.launchBtn.gameObject), false);
            yield return WaitClosed(M + " begin");
            yield return Wait(3, "charged");
            var job = DesignSession.LastBegun;
            Check(job != null && job.State == JobState.Running, M + " begin: the job runs (" + (job != null ? job.Describe() : "none") + ")");
            if (job == null) yield break;
            var design = job.Design.CreateCopy();

            // ---------------- A: completed at near-max warp, placed without a lasting push
            Step(M + " spawn at warp");
            port = PortOn(portName); vessel = port.vessel;
            int before0 = vessel.parts.Count;
            var ob = new Orbit(vessel.orbit);
            partDeaths = 0; jointBreaks = 0;
            yield return CompleteAtWarp(job, 6);
            yield return Wait(1, "spawned");
            var res = ShipyardSpawner.Last;
            port = PortOn(portName);
            Cam(30, 0.3f, 2.2f);
            Shot("bf10-spawned");
            yield return SpawnChecks(M + " warp landed", port, design, before0, ob, true);
            // Ten more seconds: nothing may keep moving, break or explode.
            var craftRoot = res?.Root;
            Vector3 rel0 = craftRoot != null ? port.part.transform.InverseTransformPoint(craftRoot.transform.position) : Vector3.zero;
            for (int i = 0; i < 10; i++)
            {
                yield return Wait(1, "after");
                L(M + " +" + (i + 1) + " s: surface speed " + vessel.srfSpeed.ToString("F3") + ", parts " + vessel.parts.Count + ", craft root drift " + (craftRoot != null ? (port.part.transform.InverseTransformPoint(craftRoot.transform.position) - rel0).magnitude.ToString("F4") : "-") + ", deaths " + partDeaths + ", joint breaks " + jointBreaks);
            }
            Shot("bf10-after");
            yield return Wait(0.5f, "shot");
            Check(res != null && res.Ok && res.MaxSpeedChange < 0.1f && res.MaxPartDrift < 0.05f && res.MaxRootMove < 0.05f && res.MaxRootTurn < 0.5f && partDeaths == 0 && jointBreaks == 0
                && vessel.parts.Count == before0 + design.GetNodes("PART").Length - 1 && vessel.srfSpeed < 0.05,
                M + " A: placed without a push (" + (res != null ? res.Message : "none") + "; deaths " + partDeaths + ", joint breaks " + jointBreaks + ", parts " + vessel.parts.Count + ")");
            GameEvents.onPartDie.Remove(OnPartDie);
            GameEvents.onJointBreak.Remove(OnJointBreak);
        }
    }
}
