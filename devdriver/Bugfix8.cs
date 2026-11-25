using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using HarmonyLib;
using KSP.UI.Screens;
using KSPShipyard;
using UnityEngine;

// Bug-fix pass 8 (0.1.4): Show build area in the stock VAB, Load on an empty port without the unsaved-changes prompt, re-rooting
// a held subassembly (the attached design keeps the port as its root), mods' editor forms in the hosted editor (Kerbal Engineer's
// build window and button, Kerbalism's planner and process configuration), and hidden pseudo-resources (Kerbalism processes)
// left out of the cost, the checks, charging and refunds. Real mouse and keyboard for every interaction.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        static int plannerRenders, monitorRenders, configureBodies, configureBodiesEditor;
        static void PlannerRendered() => plannerRenders++;
        static void MonitorRendered() => monitorRenders++;
        static void ConfigureBody() { configureBodies++; if (HighLogic.LoadedSceneIsEditor) configureBodiesEditor++; }
        static bool bf8Patched;

        /// <summary>Counters on Kerbalism's planner (editor), monitor (flight vessel list) and process configuration window.</summary>
        static void PatchKerbalismProbes()
        {
            if (bf8Patched) return;
            bf8Patched = true;
            var h = new Harmony("KSPShipyardDev.bf8");
            void Post(string type, string method, string probe)
            {
                var m = AccessTools.Method(AccessTools.TypeByName(type), method);
                if (m == null) { L("BF8 probe: " + type + "." + method + " not found"); return; }
                h.Patch(m, postfix: new HarmonyMethod(typeof(Runner), probe));
            }
            Post("KERBALISM.Planner.Planner", "Render", nameof(PlannerRendered));
            Post("KERBALISM.Monitor", "Render", nameof(MonitorRendered));
            Post("KERBALISM.Configure", "Window_body", nameof(ConfigureBody));
        }

        static TMPro.TextMeshProUGUI FindText(Func<string, bool> match) =>
            FindObjectsOfType<TMPro.TextMeshProUGUI>().FirstOrDefault(t => t.isActiveAndEnabled && t.text != null && match(t.text));

        static PopupDialog UnsavedPrompt() =>
            FindObjectsOfType<PopupDialog>().FirstOrDefault(p => p.dialogToDisplay != null && p.dialogToDisplay.Options != null && p.dialogToDisplay.Options.Length >= 3);

        static ApplicationLauncherButton AddonButton(string typeName)
        {
            var t = AccessTools.TypeByName(typeName);
            var o = t != null ? FindObjectsOfType(t).Cast<Component>().FirstOrDefault(c => c != null) : null;
            return o != null ? Traverse.Create(o).Property("Button").GetValue<ApplicationLauncherButton>() : null;
        }

        /// <summary>Two FL-T100 tanks stacked (both can be the craft's root, which a nose cone can't: allowRoot).</summary>
        static string TwoTanks(string name)
        {
            const string a = "fuelTankSmallFlat_1", b = "fuelTankSmallFlat_2";
            var pp = PartLoader.getPartInfoByName("fuelTankSmallFlat").partPrefab;
            var np = pp.FindAttachNode("top").position - pp.FindAttachNode("bottom").position;
            var sb = new System.Text.StringBuilder();
            sb.Append("ship = ").Append(name).Append("\nversion = 1.12.5\ndescription = KSPShipyard BF8 test craft\ntype = VAB\nsize = 1,2,1\n")
              .Append("steamPublishedFileId = 0\npersistentId = 8\nrot = 0,0,0,1\nmissionFlag = Squad/Flags/default\nvesselType = Ship\n");
            Part(sb, a, Vector3.zero, Quaternion.identity, Vector3.zero, 0, new List<string> { b }, new[] { "top," + b }, null);
            Part(sb, b, np, Quaternion.identity, np, 0, new List<string>(), new[] { "bottom," + a }, null);
            return sb.ToString();
        }

        /// <summary>A button's label as shown (the craft browser's labels are localisation keys until displayed).</summary>
        static string Label(Component b) { var t = Texts(b).Trim(); return t.StartsWith("#") ? KSP.Localization.Localizer.Format(t) : t; }

        /// <summary>Closes an open craft browser with a real click on its Cancel (the stock way, which releases its input locks).</summary>
        IEnumerator CancelBrowser()
        {
            var d = FindObjectOfType<CraftBrowserDialog>();
            if (d == null) yield break;
            var c = FindObjectsOfType<UnityEngine.UI.Button>().FirstOrDefault(b => b.isActiveAndEnabled && b.GetComponentInParent<CraftBrowserDialog>() != null && Label(b) == "Cancel");
            if (c != null) { yield return OsClick(ScreenCenter(c.gameObject), false); yield return Wait(1, "browser closed"); }
            L("BF8 craft browser closed with Cancel: " + (FindObjectOfType<CraftBrowserDialog>() == null) + "; locks [" + string.Join(", ", InputLockManager.lockStack.Keys.ToArray()) + "]");
        }

        IEnumerator StockBuildArea(string M, string craft, string mode, int markers)
        {
            var el = EditorLogic.fetch;
            EditorLogic.LoadShipFromFile(craft);
            yield return Wait(3, "craft loaded");
            var port = el.ship.parts.Select(p => p.FindModuleImplementing<ModuleShipyardPort>()).FirstOrDefault(m => m != null);
            if (port == null) { Check(false, M + " stock VAB " + mode + ": the loaded craft has a build port"); yield break; }
            var cam = el.editorCamera;
            var got = new List<string>();
            yield return PawButton(w => (Vector2)cam.WorldToScreenPoint(w), port.part, t => t.StartsWith("Show build area"), M + " vab show " + mode, got);
            yield return Wait(1.5f, "area drawn");
            var a = ShipyardEditorArea.Instance;
            var rep = a != null ? a.Reports.FirstOrDefault(r => r.Mode.ToString() == mode) : null;
            int meshes = a != null ? a.Visuals.Where(v => v != null && v.activeInHierarchy).Sum(v => v.GetComponentsInChildren<MeshRenderer>().Count(r => r.enabled)) : 0;
            L(M + " stock VAB " + mode + ": clicked [" + string.Join(", ", got.ToArray()) + "]; shown port " + (a != null && a.ShownPort == port) + "; reports [" + (a != null ? string.Join(" / ", a.Reports.Select(r => r.Summary()).ToArray()) : "no controller") + "]; " + meshes + " mesh renderer(s)");
            Shot("bf8-vab-" + mode.ToLower() + "-build-area");
            yield return Wait(1, "shot");
            Check(got.Count == 1 && a != null && a.ShownPort == port && rep != null && rep.Ok && rep.Markers.Count == markers && meshes > markers,
                M + " stock VAB: a real click on the port's Show build area draws the " + mode + " build area from the craft's " + markers + " markers (" + (rep != null ? rep.Summary() : "none") + ", " + meshes + " meshes)");
            Check(!FindObjectsOfType<KSP.UI.GenericAppFrame>().Any(f => f.name.Contains("KSPShipyard")) && !EditorHost.Hosting, M + " stock VAB " + mode + ": outline only (no Shipyard panel), not the hosted design view");
            got.Clear();
            yield return PawButton(w => (Vector2)cam.WorldToScreenPoint(w), port.part, t => t.StartsWith("Hide build area"), M + " vab hide " + mode, got);
            yield return Wait(1, "hidden");
            Check(got.Count == 1 && a.ShownPort == null && a.Visuals.Count == 0, M + " stock VAB " + mode + ": Hide build area (real click) removes it");
        }

        IEnumerator Bugfix8(string yardCraft, string orbitalYardCraft)
        {
            const string M = "BF8";
            PatchKerbalismProbes();

            // ---------------- item 3: Show build area in the stock VAB
            Step(M + " stock VAB build area");
            if (HighLogic.LoadedScene != GameScenes.SPACECENTER)
            {
                HighLogic.LoadScene(GameScenes.SPACECENTER);
                yield return WaitScene(GameScenes.SPACECENTER);
                yield return Wait(3, "space center");
            }
            stockEditorVisit = true;
            EditorDriver.StartEditor(EditorFacility.VAB);
            yield return WaitScene(GameScenes.EDITOR);
            yield return Wait(6, "editor");
            yield return FocusKsp();
            var gotIt = FindText(t => t.Contains("Got it"));
            if (gotIt != null) { var btn = gotIt.GetComponentInParent<UnityEngine.UI.Button>(); ClickUi(btn != null ? btn.gameObject : gotIt.gameObject); yield return Wait(2, "dialog"); }
            yield return StockBuildArea(M, yardCraft, "Ground", 3);
            yield return StockBuildArea(M, orbitalYardCraft, "Orbital", 6);
            stockEditorVisit = false;
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(3, "space center");

            // ---------------- hosted
            Step(M + " hosted");
            yield return LaunchYard(yardCraft);
            yield return FocusKsp();
            var flightKer = AddonButton("KerbalEngineer.Flight.FlightAppLauncher");
            L(M + " flight: KER flight button " + (flightKer != null ? "present, shown " + flightKer.gameObject.activeInHierarchy : "none"));
            yield return OpenByMenu(M + " open");
            yield return Wait(2, "hosted");
            var el = EditorLogic.fetch;
            var root = EditorLogic.RootPart;
            var port = Port();
            L(M + " editor addons started: [" + string.Join(", ", EditorHost.StartedAddons.ToArray()) + "]; paused flight forms [" + string.Join(", ", HostedMods.PausedFlightForms.ToArray()) + "]; scoped scenarios [" + string.Join(", ", HostedMods.ScopedScenarios.ToArray()) + "]");
            Check(EditorHost.StartedAddons.Contains("KerbalEngineer.Editor.BuildAdvanced") && EditorHost.StartedAddons.Contains("KerbalEngineer.Editor.BuildAppLauncher"),
                M + " KER: its editor addons (build window, launcher button) start with the hosted editor");
            Check(HostedMods.ScopedScenarios.Contains("KERBALISM.Kerbalism"), M + " Kerbalism: its scenario (UI, planner) runs in the editor context while hosted");

            // ---------------- item 2: Load with nothing on the port: no unsaved-changes prompt
            Step(M + " load on an empty port");
            var shipDir = Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, "Ships", "VAB");
            Directory.CreateDirectory(shipDir);
            var mergePath = Path.Combine(shipDir, "ShipyardBf8Merge.craft");
            File.WriteAllText(mergePath, TwoTanks("ShipyardBf8Merge"));
            Check(el.ship.parts.All(p => p == root), M + " load: nothing on the port besides the proxy root (" + el.ship.parts.Count + " part(s))");
            yield return OsClick(ScreenCenter(el.loadBtn.gameObject), false);
            yield return Wait(2, "load");
            var prompt = UnsavedPrompt();
            var dlg = FindObjectOfType<CraftBrowserDialog>();
            Shot("bf8-load-empty-port");
            yield return Wait(0.5f, "shot");
            Check(prompt == null && dlg != null, M + " load: a real click on Load with an empty port opens the craft browser with no unsaved-changes prompt (prompt " + (prompt != null ? prompt.dialogToDisplay.name : "none") + ")");
            Part held = null;
            if (dlg != null)
            {
                var entry = FindText(t => t.Contains("ShipyardBf8Merge"));
                var entryFound = entry != null; // the list item is rebuilt (destroyed) after the click, so remember it now
                L(M + " craft browser entry " + (entry != null ? "found" : "missing") + "; texts [" + string.Join(" | ", FindObjectsOfType<TMPro.TextMeshProUGUI>().Where(t => t.isActiveAndEnabled && t.GetComponentInParent<CraftBrowserDialog>() != null).Select(t => t.text).ToArray()) + "]");
                if (entry != null) { yield return OsClick(ScreenCenter(entry.gameObject), false); yield return Wait(1, "selected"); }
                var buttons = FindObjectsOfType<UnityEngine.UI.Button>().Where(b => b.isActiveAndEnabled && b.GetComponentInParent<CraftBrowserDialog>() != null).ToList();
                var merge = buttons.FirstOrDefault(b => Label(b) == "Merge");
                L(M + " craft browser buttons [" + string.Join(", ", buttons.Select(b => Label(b) + (b.interactable ? "" : "(off)")).ToArray()) + "]");
                Shot("bf8-load-selected");
                yield return Wait(0.5f, "shot");
                if (merge != null) { yield return OsClick(ScreenCenter(merge.gameObject), false); yield return Wait(2, "merged"); }
                held = EditorLogic.SelectedPart;
                L(M + " after Merge: held " + (held != null ? held.partInfo.name : "nothing") + ", browser open " + (FindObjectOfType<CraftBrowserDialog>() != null) + ", locks [" + string.Join(", ", InputLockManager.lockStack.Keys.ToArray()) + "]");
                L(M + " merge check: entry " + entryFound + " merge " + (merge != null) + " held " + (held != null ? held.partInfo.name + " children " + held.children.Count : "-") + " root " + (EditorLogic.RootPart != null ? EditorLogic.RootPart.partInfo.name : "-"));
                Check(entryFound && merge != null && held != null && held.partInfo.name == "fuelTankSmallFlat" && held.children.Count == 1 && EditorLogic.RootPart != null && EditorLogic.RootPart.partInfo == port.part.partInfo && true,
                    M + " load: the craft picked and merged with real clicks is held by the editor; the port stays the root");
                yield return CancelBrowser();
            }

            // ---------------- item 1: re-root the held (not yet placed) craft
            Step(M + " re-root held");
            if (held != null)
            {
                var nose = held.children[0];
                var fsm0 = Traverse.Create(el).Field("fsm").GetValue<KerbalFSM>();
                L(M + " before root mode: state " + fsm0.currentStateName + ", held " + (EditorLogic.SelectedPart != null ? EditorLogic.SelectedPart.partInfo.name : "-") + ", localRoots " + (held.localRoot != null ? held.localRoot.partInfo.name : "-") + "/" + (nose.localRoot != null ? nose.localRoot.partInfo.name : "-") + ", root " + (EditorLogic.RootPart != null ? EditorLogic.RootPart.partInfo.name + (EditorLogic.RootPart == root ? " (same)" : " (new instance)") : "-"));
                yield return OsKey(KeyCode.Alpha4);
                yield return Wait(1, "root mode");
                var fsm = Traverse.Create(el).Field("fsm").GetValue<KerbalFSM>();
                L(M + " root mode: state " + fsm.currentStateName + ", held " + (EditorLogic.SelectedPart != null ? EditorLogic.SelectedPart.partInfo.name : "-"));
                yield return OsClick(WorldToScreen(PartPoint(nose)), false);
                yield return Wait(1, "rerooted");
                Shot("bf8-reroot-held");
                yield return Wait(0.5f, "shot");
                Check(nose.parent == null && held.parent == nose && EditorLogic.RootPart != null && EditorLogic.RootPart.partInfo == port.part.partInfo && !MessageShown("stays the root"),
                    M + " re-root: in root mode a real click on the held craft's nose cone makes it that craft's root (new root's parent " + (nose.parent != null ? nose.parent.partInfo.name : "none") + ", tank parent " + (held.parent != null ? held.parent.partInfo.name : "none") + "); the design root is still the port");
                yield return OsKey(KeyCode.Alpha1);
                yield return Wait(1, "place mode");
                // Drop it on the part list (stock: deletes it).
                if (EditorLogic.SelectedPart != null)
                {
                    var icon = FindObjectsOfType<EditorPartIcon>().FirstOrDefault(i => i.gameObject.activeInHierarchy && !i.isGrey);
                    if (icon != null) { yield return OsClick(ScreenCenter(icon.gameObject), false); yield return Wait(1, "dropped"); }
                }
                Check(EditorLogic.SelectedPart == null && el.ship.parts.All(p => p == root), M + " re-root: the held craft is dropped on the part list (gone)");
            }

            // ---------------- the design: a fuel cell (Kerbalism process), a tank and an engine (for Kerbal Engineer's stages)
            Step(M + " design");
            root = EditorLogic.RootPart;   // a load rebuilds the proxy root
            var made = new List<Part>();
            yield return PickAndAttach(TankName, h => StackOn(h, root, port.DockingNode.referenceNode.id), 0, made);
            var tank = made[0];
            yield return PickAndAttach(EngineName, h => StackNodes(h, "top", tank, "bottom"), 0, made);
            var engine = made[0];
            yield return PickAndAttach("FuelCell", h => SurfaceOn(h, tank, (tank.transform.right + tank.transform.forward).normalized), 0, made);
            var cell = made.Count > 0 ? made[0] : null;
            yield return Wait(2, "settled");
            L(M + " fuel cell resources: " + (cell != null ? ResText(cell) : "-") + "; modules [" + (cell != null ? string.Join(", ", cell.Modules.Cast<PartModule>().Select(m => m.moduleName).ToArray()) : "") + "]");
            Check(cell != null && cell.parent == tank && cell.Resources.Cast<PartResource>().Any(r => r.resourceName.StartsWith("_")),
                M + " design: the fuel cell carries Kerbalism's process pseudo-resource (" + (cell != null ? ResText(cell) : "-") + ")");

            // attached design: re-root stays refused (the port is its root)
            yield return OsKey(KeyCode.Alpha4);
            yield return Wait(1, "root mode");
            yield return OsClick(WorldToScreen(PartPoint(tank)), false);
            yield return Wait(1, "click");
            Check(EditorLogic.RootPart == root && tank.parent == root, M + " re-root: on the attached design (real key 4 and click on its tank) the port stays the root");
            yield return OsKey(KeyCode.Alpha1);
            yield return Wait(1, "place mode");

            // Load with parts on the port asks as in stock
            yield return OsClick(ScreenCenter(el.loadBtn.gameObject), false);
            yield return Wait(2, "load");
            prompt = UnsavedPrompt();
            Check(prompt != null, M + " load: with parts on the port, Load asks about unsaved changes as in stock");
            if (prompt != null)
            {
                var cancel = prompt.GetComponentsInChildren<UnityEngine.UI.Button>().FirstOrDefault(b => Label(b).Contains("Cancel"));
                if (cancel != null) yield return OsClick(ScreenCenter(cancel.gameObject), false);
                else prompt.Dismiss();
                yield return Wait(1, "cancelled");
            }
            yield return CancelBrowser();

            // ---------------- item 5: Kerbal Engineer's editor window and button, not its flight form
            Step(M + " KER");
            var kerBtn = AddonButton("KerbalEngineer.Editor.BuildAppLauncher");
            flightKer = AddonButton("KerbalEngineer.Flight.FlightAppLauncher");
            Check(kerBtn != null && kerBtn.gameObject.activeInHierarchy && (flightKer == null || !flightKer.gameObject.activeInHierarchy),
                M + " KER: its editor launcher button shows, its flight button doesn't (launcher [" + string.Join(", ", HostedLauncher.VisibleButtons().Select(HostedLauncher.Describe).ToArray()) + "])");
            var ba = FindObjectsOfType(AccessTools.TypeByName("KerbalEngineer.Editor.BuildAdvanced")).Cast<Component>().FirstOrDefault();
            if (kerBtn != null && ba != null)
            {
                bool wasVisible = Traverse.Create(ba).Property("Visible").GetValue<bool>();
                if (wasVisible) { yield return OsClick(ScreenCenter(kerBtn.toggleButton.gameObject), false); yield return Wait(1, "off"); }
                int w0 = HostedMods.WindowCalls, a0 = HostedMods.AddonCalls, f0 = HostedMods.FlightFormSkips;
                yield return OsClick(ScreenCenter(kerBtn.toggleButton.gameObject), false);
                yield return Wait(4, "KER simulates");
                var stages = Traverse.Create(ba).Field("stages").GetValue<Array>();
                double dv = 0; int n = 0;
                if (stages != null) foreach (var s in stages) { n++; dv += Traverse.Create(s).Field("deltaV").GetValue<double>(); }
                L(M + " KER: visible " + Traverse.Create(ba).Property("Visible").GetValue<bool>() + ", " + n + " stage(s), total dv " + dv.ToString("F0") + "; window calls " + (HostedMods.WindowCalls - w0) + ", addon calls " + (HostedMods.AddonCalls - a0) + ", flight-form calls paused " + (HostedMods.FlightFormSkips - f0));
                Shot("bf8-hosted-ker");
                yield return Wait(0.5f, "shot");
                Check(Traverse.Create(ba).Property("Visible").GetValue<bool>() && HostedMods.WindowCalls > w0 && n > 0 && dv > 100,
                    M + " KER: a real click on its button opens its editor build window with the design's stages (" + n + " stage(s), " + dv.ToString("F0") + " m/s), drawn in the editor context (" + (HostedMods.WindowCalls - w0) + " window call(s))");
                Check(HostedMods.PausedFlightForms.Contains("KerbalEngineer.Flight.FlightEngineerCore") && HostedMods.FlightFormSkips > f0 && FlightGui.Suppressed.Any(x => x == "DisplayStack" || x == "SectionWindow"),
                    M + " KER: its flight form is paused while hosted (core [" + string.Join(", ", HostedMods.PausedFlightForms.ToArray()) + "], flight windows not drawn)");
                yield return OsClick(ScreenCenter(kerBtn.toggleButton.gameObject), false);
                yield return Wait(1, "KER closed");
            }

            // ---------------- item 5: Kerbalism's planner (its editor form), not the flight vessel monitor
            Step(M + " Kerbalism planner");
            var texT = AccessTools.TypeByName("KERBALISM.Textures");
            var vesselsTex = texT != null ? AccessTools.Field(texT, "applauncher_vessels")?.GetValue(null) as Texture : null;
            var ksmBtn = HostedLauncher.AllButtons().FirstOrDefault(b => b != null && b.sprite is UnityEngine.UI.RawImage ri && vesselsTex != null && ri.texture == vesselsTex);
            Check(ksmBtn != null && ksmBtn.gameObject.activeInHierarchy, M + " Kerbalism: its launcher button shows in the design view");
            if (ksmBtn != null)
            {
                int p0 = plannerRenders, m0 = monitorRenders;
                yield return OsClick(ScreenCenter(ksmBtn.toggleButton.gameObject), false);
                MoveCursor(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f));
                yield return Wait(2, "planner");
                Shot("bf8-hosted-kerbalism-planner");
                yield return Wait(0.5f, "shot");
                L(M + " Kerbalism: planner renders " + (plannerRenders - p0) + ", monitor renders " + (monitorRenders - m0) + ", scenario UI calls " + HostedMods.ScenarioCalls);
                Check(plannerRenders - p0 > 0 && monitorRenders == m0, M + " Kerbalism: a real click on its button shows the editor planner (" + (plannerRenders - p0) + " frame(s)), not the flight vessel monitor (" + (monitorRenders - m0) + ")");
                yield return OsClick(ScreenCenter(ksmBtn.toggleButton.gameObject), false);
                yield return Wait(1, "planner closed");
            }

            // ---------------- item 5: Kerbalism's process configuration in the fuel cell's part menu
            Step(M + " Kerbalism configure");
            if (cell != null)
            {
                var got = new List<string>();
                int c0 = configureBodies, ce0 = configureBodiesEditor;
                yield return PawButton(WorldToScreen, cell, t => t.StartsWith("Configure"), M + " configure", got, true);
                MoveCursor(new Vector2(Screen.width * 0.5f, Screen.height * 0.3f));
                yield return Wait(2, "configure window");
                var w = UIPartActionController.Instance.windows.Find(x => x != null && x.part == cell);
                var entries = w != null ? w.ListItems.Where(i => i != null && i.gameObject.activeInHierarchy).Select(i => Texts(i).Trim()).ToList() : new List<string>();
                Shot("bf8-hosted-kerbalism-configure");
                yield return Wait(0.5f, "shot");
                L(M + " Kerbalism: fuel cell menu [" + string.Join(" || ", entries.ToArray()) + "]; configure window bodies " + (configureBodies - c0) + " (" + (configureBodiesEditor - ce0) + " in the editor context)");
                Check(got.Count == 1 && configureBodies - c0 > 0 && configureBodiesEditor - ce0 == configureBodies - c0,
                    M + " Kerbalism: the fuel cell's Configure (real click in its part menu) opens Kerbalism's configuration window in its editor form (" + (configureBodies - c0) + " frame(s), all in the editor context)");
                Check(entries.Any(e => e.IndexOf("fuel cell", StringComparison.OrdinalIgnoreCase) >= 0), M + " Kerbalism: the fuel cell's part menu shows its process entries");
                if (got.Count == 1) { yield return PawButton(WorldToScreen, cell, t => t.StartsWith("Configure"), M + " configure close", got); }
                UIPartActionController.Instance.Deselect(true);
                yield return Wait(1, "menu closed");
            }

            // ---------------- item 4: the pseudo-resource is no material: cost, checks, charge and refund
            Step(M + " pseudo-resources");
            var s0 = DesignSession.Instance;
            // The tank's own propellant would have to come from the yard (which carries Ore only): emptied for the job.
            foreach (var p in el.ship.parts) if (p != root) foreach (PartResource r in p.Resources) if (!r.resourceName.StartsWith("_")) r.amount = 0;
            s0.Check();
            yield return Wait(1, "check");
            L(M + " cost: contained [" + Fmt(s0.Cost.Contained) + "] total [" + Fmt(s0.Cost.Total) + "] reasons [" + string.Join(" | ", s0.BlockReasons.ToArray()) + "]");
            Check(!s0.Cost.Contained.Keys.Any(k => k.StartsWith("_")) && !s0.Cost.Total.Keys.Any(k => k.StartsWith("_")) && !s0.BlockReasons.Any(r => r.Contains("_")) && s0.CanBegin,
                M + " cost: the fuel cell's process pseudo-resource is not in the cost nor in the missing-material checks; Begin is allowed (total [" + Fmt(s0.Cost.Total) + "])");
            yield return OsClick(ScreenCenter(el.launchBtn.gameObject), false);
            yield return WaitClosed(M + " begin");
            yield return Wait(2, "charged");
            var job = DesignSession.LastBegun;
            L(M + " job: " + (job != null ? job.Describe() : "none") + "; ledger [" + (job != null ? Fmt(job.Ledger) : "") + "]");
            Check(job != null && job.State == JobState.Running && !job.Cost.Keys.Any(k => k.StartsWith("_")) && !job.Ledger.Keys.Any(k => k.StartsWith("_")) && job.Ledger.ContainsKey("Ore"),
                M + " charge: Begin (real click) charges the yard without the pseudo-resource (ledger [" + (job != null ? Fmt(job.Ledger) : "") + "])");
            Shot("bf8-charged");
            yield return Wait(0.5f, "shot");
            var vessel = FlightGlobals.ActiveVessel;
            double ore0 = vessel.parts.SelectMany(p => p.Resources.Cast<PartResource>()).Where(r => r.resourceName == "Ore").Sum(r => r.amount);
            var got2 = new List<string>();
            yield return PawButton(WorldToScreen, Port().part, t => t.StartsWith("Cancel construction"), M + " cancel", got2);
            yield return Wait(2, "cancel");
            var dlgR = ShipyardScenario.RefundDialog;
            if (dlgR != null) yield return ClickDialog("Cancel");
            double ore1 = vessel.parts.SelectMany(p => p.Resources.Cast<PartResource>()).Where(r => r.resourceName == "Ore").Sum(r => r.amount);
            Check(got2.Count == 1 && job != null && ShipyardScenario.Instance.JobForPort(Port().part.persistentId) == null && Math.Abs(ore1 - ore0 - job.Ledger["Ore"]) < 1e-3,
                M + " refund: Cancel construction (real click) refunds the ledger (Ore +" + (ore1 - ore0).ToString("F2") + ") with no pseudo-resource");
            Shot("bf8-refunded");
            yield return Wait(0.5f, "shot");
        }
    }
}
