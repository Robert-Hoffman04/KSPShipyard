using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HarmonyLib;
using KSPShipyard;
using UnityEngine;

// M4c: tweakables and loading in the hosted editor (PLAN §3, §8, §13). On a fresh ground construction craft: the world looks
// as in flight (no tint), a stale refusal message goes when the state changes, a stock variant switch (mass and cost), a B9
// subtype switch (resources), a TweakScale rescale (cost), a craft merged onto the design through the editor's Load dialog,
// plain Load refused, a subassembly placed, and Begin keeping all of it in the saved design.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        /// <summary>What decides how the world looks, without the camera list (the editor's are off anyway).</summary>
        static string WorldLook()
        {
            var d = EditorHost.RenderDump();
            int i = d.IndexOf("; cameras:", StringComparison.Ordinal);
            return i >= 0 ? d.Substring(0, i) : d;
        }

        /// <summary>A two-part craft: an FL-T100 (root) with an Aerodynamic Nose Cone stacked on top, node positions from the prefabs.</summary>
        static string MiniCraft(string name)
        {
            const string root = "fuelTankSmallFlat_1", nose = "noseCone_2";
            var top = PartLoader.getPartInfoByName("fuelTankSmallFlat").partPrefab.FindAttachNode("top").position;
            var bottom = PartLoader.getPartInfoByName("noseCone").partPrefab.FindAttachNode("bottom01").position;
            var np = top - bottom;
            var sb = new StringBuilder();
            sb.Append("ship = ").Append(name).Append("\nversion = 1.12.5\ndescription = KSPShipyard M4c test craft\ntype = VAB\nsize = 1,2,1\n")
              .Append("steamPublishedFileId = 0\npersistentId = 7\nrot = 0,0,0,1\nmissionFlag = Squad/Flags/default\nvesselType = Ship\n");
            Part(sb, root, Vector3.zero, Quaternion.identity, Vector3.zero, 0, new List<string> { nose }, new[] { "top," + nose }, null);
            Part(sb, nose, np, Quaternion.identity, np, 0, new List<string>(), new[] { "bottom01," + root }, null);
            return sb.ToString();
        }

        /// <summary>Attaches the part the editor holds (a merged craft or subassembly root) as a click on a valid attach point does.</summary>
        IEnumerator AttachHeld(Func<Part, object> attachmentFor, List<Part> result)
        {
            var el = EditorLogic.fetch;
            var held = EditorLogic.SelectedPart;
            if (held == null) throw new Exception("the editor holds nothing to attach");
            var att = attachmentFor(held);
            var tr = Traverse.Create(att);
            held.transform.SetPositionAndRotation(tr.Field("position").GetValue<Vector3>(), tr.Field("rotation").GetValue<Quaternion>());
            held.potentialParent = tr.Field("potentialParent").GetValue<Part>();
            held.attachMode = tr.Field("mode").GetValue<AttachModes>();
            Traverse.Create(el).Field("attachment").SetValue(att);
            el.symmetryMode = 0;
            Traverse.Create(el).Field("cPartAttachments").SetValue(Array.CreateInstance(AttachmentType, 0));
            var fsm = Traverse.Create(el).Field("fsm").GetValue<KerbalFSM>();
            fsm.RunEvent(Traverse.Create(el).Field("on_partAttached").GetValue<KFSMEvent>());
            yield return Wait(1, "attached");
            result.Clear();
            result.Add(held);
            L("attached held " + held.partInfo.name + " to " + (held.parent != null ? held.parent.partInfo.name : "nothing") + "; ship parts " + el.ship.parts.Count);
        }

        static T PawItem<T>(Part p) where T : Component
        {
            var w = UIPartActionController.Instance.windows.Find(x => x != null && x.part == p);
            return w != null ? w.GetComponentsInChildren<T>(true).FirstOrDefault() : null;
        }

        static Component PawItem(Part p, string typeName)
        {
            var w = UIPartActionController.Instance.windows.Find(x => x != null && x.part == p);
            return w != null ? w.GetComponentsInChildren<UIPartActionItem>(true).FirstOrDefault(c => c.GetType().Name == typeName) : null;
        }

        static Color lastMean;

        IEnumerator MeanColor()
        {
            yield return new WaitForEndOfFrame();
            var tex = ScreenCapture.CaptureScreenshotAsTexture();
            var px = tex.GetPixels32();
            long r = 0, g = 0, b = 0; int n = 0;
            // The world right of the part list and below the toolbar, sampled.
            for (int y = tex.height / 10; y < tex.height * 9 / 10; y += 7)
                for (int x = tex.width / 8; x < tex.width * 7 / 10; x += 7) { var c = px[y * tex.width + x]; r += c.r; g += c.g; b += c.b; n++; }
            Destroy(tex);
            lastMean = new Color(r / (255f * n), g / (255f * n), b / (255f * n));
        }

        static string C(Color c) => c.r.ToString("F3") + "," + c.g.ToString("F3") + "," + c.b.ToString("F3") + " (b/r " + (c.b / Mathf.Max(0.001f, c.r)).ToString("F2") + ")";

        /// <summary>Tint diagnosis: the screen's mean colour with each flight camera effect turned off in turn.</summary>
        IEnumerator TintProbe(string tag)
        {
            for (int i = 0; i < 3; i++) yield return null;
            yield return MeanColor();
            L(tag + " tint probe baseline: " + C(lastMean));
            foreach (var li in FindObjectsOfType<Light>())
            {
                if (!li.enabled || li.type != LightType.Directional) continue;
                li.enabled = false;
                for (int i = 0; i < 3; i++) yield return null;
                yield return MeanColor();
                li.enabled = true;
                L(tag + " tint probe without light " + li.name + ": " + C(lastMean));
            }
            if (tag.Contains("flight")) yield break;
            var fc = FlightCamera.fetch;
            fc.enabled = true;
            for (int i = 0; i < 5; i++) yield return null;
            yield return MeanColor();
            fc.enabled = false;
            L(tag + " tint probe with FlightCamera enabled: " + C(lastMean));
            if (EditorHost.Scene.IsValid())
                foreach (var g in EditorHost.Scene.GetRootGameObjects())
                {
                    if (!g.activeSelf || g.name == "SceneLogic") continue;
                    g.SetActive(false);
                    for (int i = 0; i < 3; i++) yield return null;
                    yield return MeanColor();
                    g.SetActive(true);
                    L(tag + " tint probe without editor root " + g.name + ": " + C(lastMean));
                }
            yield break;
            var cams = new List<Camera>();
            if (FlightCamera.fetch != null) cams.AddRange(FlightCamera.fetch.cameras);
            if (ScaledCamera.Instance != null) { cams.Add(ScaledCamera.Instance.cam); cams.Add(ScaledCamera.Instance.galaxyCamera); }
            foreach (var cam in cams.Where(c => c != null).Distinct())
                foreach (var b in cam.GetComponents<Behaviour>())
                {
                    if (b == null || !b.enabled || b is Camera) continue;
                    b.enabled = false;
                    for (int i = 0; i < 3; i++) yield return null;
                    yield return MeanColor();
                    b.enabled = true;
                    L(tag + " tint probe without " + cam.name + "/" + b.GetType().Name + ": " + C(lastMean));
                }
            for (int i = 0; i < 3; i++) yield return null;
        }

        static string ResText(Part p) => string.Join(", ", p.Resources.Cast<PartResource>().Select(r => r.resourceName + " " + r.amount.ToString("F1") + "/" + r.maxAmount.ToString("F1")).ToArray());

        static bool MessageShown(string text) =>
            FindObjectsOfType<TMPro.TextMeshProUGUI>().Any(t => t.isActiveAndEnabled && t.text != null && t.text.Contains(text) && t.color.a > 0.01f);

        IEnumerator M4c(string yardCraft)
        {
            const string M = "M4c";
            Step(M + " construction craft");
            yield return LaunchYard(yardCraft, "Runway");
            var port = Port();
            var vessel = port.vessel;
            yield return Wait(2, "port event refresh");
            Cam(14, 0.25f, 0.9f);
            yield return Wait(2, "camera");
            hostLog.Clear();
            Application.logMessageReceived += HostLogHook;
            int vesselsBefore = FlightGlobals.Vessels.Count;
            double utBefore = Planetarium.GetUniversalTime();

            // ---------------- tint: the world looks as in flight
            Step(M + " tint");
            string lookBefore = WorldLook();
            HideUI(true); yield return null; yield return null;
            yield return TintProbe(M + " flight");
            FlightDriver.SetPause(true, false);
            yield return TintProbe(M + " flight paused");
            FlightDriver.SetPause(false, false);
            Shot("m4c-0-flight-before-open");
            yield return Wait(1.5f, "screenshot"); HideUI(false);
            RecordUi();
            port.DesignCraftHere();
            yield return WaitReady(M + " open");
            var el = EditorLogic.fetch;
            var s = DesignSession.Instance;
            string lookOpen = WorldLook();
            yield return TintProbe(M + " hosted");
            L(M + " look before: " + lookBefore);
            L(M + " look open:   " + lookOpen);
            Check(lookOpen == lookBefore, M + " tint: lighting, ambient, fog and the sun are exactly flight's while the editor is open");
            Check(EditorHost.StartedAddons.Count > 0, M + ": the B9PartSwitch/TweakScale editor addons were started (" + string.Join(", ", EditorHost.StartedAddons.ToArray()) + ")");
            UiCheck(M + " open");
            yield return PanelCheck(M + " open");
            var vab = EditorCamera.Instance.GetComponent<VABCamera>();
            if (vab != null && vab.enabled) { vab.camHdg += 0.9f; vab.camPitch = 0.3f; }
            yield return Wait(2, "camera");
            Shot("m4c-1-editor-open-same-light");
            yield return Wait(1.5f, "screenshot");

            // ---------------- main tank, then a refused Begin whose message goes when fixed
            Step(M + " stale message");
            var got = new List<Part>();
            string rootNode = port.DockingNode.referenceNode.id;
            yield return PickAndAttach("fuelTank", h => StackOn(h, EditorLogic.RootPart, rootNode), 0, got);
            var tank = got[0];
            port.GetFrame(out var fp, out var fr);
            var tankPos = tank.transform.position;
            tank.transform.position = tankPos + fr * new Vector3(9f, 0, 0);
            GameEvents.onEditorShipModified.Fire(el.ship);
            s.Check();
            s.BeginConstruction();
            yield return Wait(1, "refused");
            bool shown = MessageShown("Can't begin construction");
            Check(shown && s.RefusalMessage != null, M + ": Begin with a part outside shows the refusal message");
            tank.transform.position = tankPos;
            GameEvents.onEditorShipModified.Fire(el.ship);
            s.Check();
            yield return Wait(1, "check");
            Check(s.OutsideParts.Count == 0 && s.RefusalMessage == null && !MessageShown("Can't begin construction"),
                M + ": with the part back inside the refusal message is cleared (cost panel and message agree)");
            Shot("m4c-2-stale-message-cleared");
            yield return Wait(1.5f, "screenshot");

            // ---------------- stock variant (RV-1X thruster block): the part menu's variant selector, mass and cost
            Step(M + " variant");
            yield return PickAndAttach("RCSblock.01.small", h => SurfaceOn(h, tank, tank.transform.right), 0, got);
            var rcs = got[0];
            s.Check();
            double dry0 = s.Cost.DryMass;
            float cost0 = rcs.GetModuleCosts(rcs.partInfo.cost);
            var paw = new List<string>();
            yield return OpenPaw(rcs, paw);
            var vs = PawItem<UIPartActionVariantSelector>(rcs);
            int idx = rcs.variants != null ? rcs.variants.variantList.FindIndex(v => v.Name == "5Horn") : -1;
            Check(vs != null && idx >= 0, M + " variant: the part menu has the stock variant selector (" + (rcs.variants?.SelectedVariant?.Name ?? "-") + ")");
            if (vs != null && idx >= 0) vs.OnButtonPressed(idx);   // the variant button's handler
            yield return Wait(1, "variant");
            s.Check();
            float cost1 = rcs.GetModuleCosts(rcs.partInfo.cost);
            L(M + " variant: " + rcs.variants?.SelectedVariant?.Name + " dry " + dry0.ToString("F5") + " -> " + s.Cost.DryMass.ToString("F5") + " module cost " + cost0 + " -> " + cost1);
            Check(rcs.variants?.SelectedVariant?.Name == "5Horn" && Math.Abs(s.Cost.DryMass - dry0 - 0.00125) < 1e-5 && Math.Abs(cost1 - cost0 - 5) < 1e-3,
                M + " variant: switched to Orthogonal 5-horn; design dry mass +0.00125 t and part cost +5 (" + (s.Cost.DryMass - dry0).ToString("F5") + " t, " + (cost1 - cost0) + ")");
            Shot("m4c-3-variant-switched");
            yield return Wait(1.5f, "screenshot");
            UIPartActionController.Instance.Deselect(true);

            // ---------------- B9PartSwitch subtype: resources switch
            Step(M + " B9PartSwitch");
            Part b9 = null;
            if (PartLoader.getPartInfoByName("KSPShipyardTest.B9Tank") == null)
                Check(false, M + " B9: the B9 test tank exists (B9PartSwitch installed in shipyard-dev)");
            else
            {
                yield return PickAndAttach("KSPShipyardTest.B9Tank", h => StackOn(h, tank, "top"), 0, got);
                b9 = got[0];
                string r0 = ResText(b9);
                var pw = new List<string>();
                yield return OpenPaw(b9, pw);
                var sel = PawItem(b9, "UIPartActionSubtypeSelector");
                Check(sel != null, M + " B9: the part menu has B9's subtype selector (" + r0 + ")");
                if (sel != null) AccessTools.Method(sel.GetType(), "NextSubtype").Invoke(sel, null);   // the selector's Next button
                yield return Wait(1, "subtype");
                s.Check();
                string r1 = ResText(b9);
                var b9m = b9.Modules["ModuleB9PartSwitch"];
                string sub = Traverse.Create(b9m).Property("CurrentSubtypeName").GetValue<string>();
                L(M + " B9: subtype " + sub + "; resources " + r0 + " -> " + r1);
                Check(sub == "LiquidFuel" && b9.Resources.Count == 1 && b9.Resources.Contains("LiquidFuel") && Math.Abs(b9.Resources["LiquidFuel"].amount - 100) < 1e-3,
                    M + " B9: switched LFO -> LiquidFuel; the tank holds 100 LiquidFuel and no Oxidizer (" + r1 + ")");
                double lfSum = el.ship.parts.Where(p => p != EditorLogic.RootPart && p.Resources.Contains("LiquidFuel")).Sum(p => p.Resources["LiquidFuel"].amount);
                Check(Math.Abs(s.Cost.Contained["LiquidFuel"] - lfSum) < 1e-3, M + " B9: the cost panel counts the switched resources (LiquidFuel " + s.Cost.Contained["LiquidFuel"] + ")");
                Shot("m4c-4-b9-subtype-switched");
                yield return Wait(1.5f, "screenshot");
                UIPartActionController.Instance.Deselect(true);
            }

            // ---------------- TweakScale: rescale the main tank
            Step(M + " TweakScale");
            var ts = tank.Modules.Contains("TweakScale") ? tank.Modules["TweakScale"] : null;
            if (ts == null) Check(false, M + " TweakScale: the FL-T400 has the TweakScale module (TweakScale installed in shipyard-dev)");
            else
            {
                s.Check();
                double tdry0 = s.Cost.DryMass, lf0 = s.Cost.Total["LiquidFuel"], tlf0 = tank.Resources["LiquidFuel"].maxAmount;
                var pw = new List<string>();
                yield return OpenPaw(tank, pw);
                var se = PawItem<UIPartActionScaleEdit>(tank);
                Check(se != null, M + " TweakScale: the tank's part menu has TweakScale's scale control (" + string.Join(" || ", pw.ToArray()) + ")");
                if (se != null) se.OnTap_dec();   // the scale control's "smaller" button
                yield return Wait(1.5f, "rescale");
                s.Check();
                float scale = Traverse.Create(ts).Field("tweakScale").GetValue<float>();
                double tlf1 = tank.Resources["LiquidFuel"].maxAmount;
                L(M + " TweakScale: scale " + scale + "; tank LF max " + tlf0 + " -> " + tlf1 + "; dry " + tdry0.ToString("F4") + " -> " + s.Cost.DryMass.ToString("F4") + "; total LF " + lf0 + " -> " + s.Cost.Total["LiquidFuel"]);
                Check(scale < 1.249f && tlf1 < tlf0 - 1 && s.Cost.DryMass < tdry0 - 1e-3 && s.Cost.Total["LiquidFuel"] < lf0 - 1,
                    M + " TweakScale: the tank is rescaled to " + scale + " m and the cost panel follows (dry " + s.Cost.DryMass.ToString("F3") + " t, LiquidFuel " + s.Cost.Total["LiquidFuel"].ToString("F1") + ")");
                Shot("m4c-5-tweakscale-rescaled");
                yield return Wait(1.5f, "screenshot");
                UIPartActionController.Instance.Deselect(true);
            }

            // ---------------- the editor's Load dialog: Merge onto the design, plain Load refused
            Step(M + " merge");
            var shipDir = Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, "Ships", "VAB");
            Directory.CreateDirectory(shipDir);
            var mergePath = Path.Combine(shipDir, "ShipyardMergeTest.craft");
            File.WriteAllText(mergePath, MiniCraft("ShipyardMergeTest"));
            int before = el.ship.parts.Count;
            el.loadBtn.onClick.Invoke();
            yield return Wait(2, "load dialog");
            var dlg = FindObjectOfType<KSP.UI.Screens.CraftBrowserDialog>();
            Check(dlg != null, M + " merge: the editor's Load button opens KSP's craft browser");
            Shot("m4c-6-load-dialog");
            yield return Wait(1.5f, "screenshot");
            if (dlg != null)
            {
                var onFile = dlg.OnFileSelected; var onNode = dlg.OnConfigNodeSelected;
                // Plain Load first: refused, the design and its port root stay.
                var rootBefore = EditorLogic.RootPart;
                if (onNode != null) onNode(ConfigNode.Load(mergePath), KSP.UI.Screens.CraftBrowserDialog.LoadType.Normal);
                else onFile?.Invoke(mergePath, KSP.UI.Screens.CraftBrowserDialog.LoadType.Normal);
                yield return Wait(1, "load");
                Check(EditorHost.Ready && EditorLogic.RootPart == rootBefore && el.ship.parts.Count == before && MessageShown("use Merge"),
                    M + " load: plain Load is refused with a message (it would replace the build port); the design is unchanged");
                Shot("m4c-7-load-refused");
                yield return Wait(1.5f, "screenshot");
                if (onNode != null) onNode(ConfigNode.Load(mergePath), KSP.UI.Screens.CraftBrowserDialog.LoadType.Merge);
                else onFile?.Invoke(mergePath, KSP.UI.Screens.CraftBrowserDialog.LoadType.Merge);
                if (dlg != null) dlg.Dismiss();
                yield return Wait(2, "merge");
                var held = EditorLogic.SelectedPart;
                Check(held != null && held.partInfo.name == "fuelTankSmallFlat" && held.children.Count == 1, M + " merge: the merged craft is held by the editor, ready to place");
                if (held != null)
                {
                    var parent = b9 ?? tank;
                    yield return AttachHeld(h => StackOn(h, parent, "top"), got);
                    s.Check();
                    Check(el.ship.parts.Count == before + 2 && got[0].parent == parent && got[0].children.All(c => el.ship.parts.Contains(c)),
                        M + " merge: the merged craft (FL-T100 + nose cone) is attached to the design on the port (" + el.ship.parts.Count + " parts)");
                }
            }
            Shot("m4c-8-merged-onto-port");
            yield return Wait(1.5f, "screenshot");

            // ---------------- subassembly
            Step(M + " subassembly");
            var subDir = Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, "Subassemblies");
            Directory.CreateDirectory(subDir);
            var subPath = Path.Combine(subDir, "ShipyardSubTest.craft");
            File.WriteAllText(subPath, MiniCraft("ShipyardSubTest"));
            before = el.ship.parts.Count;
            var st = ShipConstruction.LoadTemplate(subPath);
            Check(st != null, M + " subassembly: loaded as a ShipTemplate (as the part list's subassembly tab does)");
            if (st != null)
            {
                el.OnPartListIconTap(st);   // the subassembly icon's handler
                yield return Wait(2, "subassembly spawn");
                var held = EditorLogic.SelectedPart;
                Check(held != null && held.partInfo.name == "fuelTankSmallFlat", M + " subassembly: the editor holds the subassembly");
                if (held != null)
                {
                    yield return AttachHeld(h => SurfaceOn(h, tank, -tank.transform.right), got);
                }
            }
            yield return Wait(1, "settle");
            s.Check();
            L(M + " subassembly: parts " + before + " -> " + el.ship.parts.Count);
            Check(el.ship.parts.Count == before + 2, M + " subassembly: placed on the design (" + el.ship.parts.Count + " parts)");
            Shot("m4c-9-subassembly-placed");
            yield return Wait(1.5f, "screenshot");

            // ---------------- Begin: the tweakables survive into the saved design
            Step(M + " begin");
            s.Check();
            L(M + " before Begin: outside [" + string.Join(", ", s.OutsideParts.Select(p => p.partInfo.name).ToArray()) + "] reasons [" + string.Join(" | ", s.BlockReasons.ToArray()) + "]");
            Check(s.CanBegin, M + " begin: allowed (" + string.Join(" | ", s.BlockReasons.ToArray()) + ")");
            int partsDesign = el.ship.parts.Count;
            Check(FlightGlobals.Vessels.Count == vesselsBefore && Planetarium.GetUniversalTime() == utBefore,
                M + ": no vessel appeared or went while frozen (asteroid spawner) and time did not move (" + FlightGlobals.Vessels.Count + "/" + vesselsBefore + ")");
            el.launchBtn.onClick.Invoke();
            yield return WaitClosed("begin");
            yield return Wait(1, "charge");
            Application.logMessageReceived -= HostLogHook;
            var job = DesignSession.LastBegun;
            var design = job?.Design;
            var nodes = design?.GetNodes("PART") ?? new ConfigNode[0];
            ConfigNode Mod(string part, string module) => nodes.Where(n => n.GetValue("part").StartsWith(part + "_")).SelectMany(n => n.GetNodes("MODULE")).FirstOrDefault(m => m.GetValue("name") == module);
            ConfigNode PartNode(string part) => nodes.FirstOrDefault(n => n.GetValue("part").StartsWith(part + "_"));
            Check(job != null && nodes.Length == partsDesign, M + " begin: job stored with the " + partsDesign + "-part design (" + nodes.Length + ")");
            Check(Mod("RCSblock.01.small", "ModulePartVariants")?.GetValue("selectedVariant") == "5Horn", M + " begin: the variant is in the saved design (" + Mod("RCSblock.01.small", "ModulePartVariants")?.GetValue("selectedVariant") + ")");
            var b9n = PartNode("KSPShipyardTest.B9Tank");
            Check(b9n != null && Mod("KSPShipyardTest.B9Tank", "ModuleB9PartSwitch")?.GetValue("currentSubtype") == "LiquidFuel"
                && b9n.GetNodes("RESOURCE").Select(r => r.GetValue("name")).SequenceEqual(new[] { "LiquidFuel" }),
                M + " begin: the B9 subtype and its resources are in the saved design (" + Mod("KSPShipyardTest.B9Tank", "ModuleB9PartSwitch")?.GetValue("currentSubtype") + ")");
            var tsn = Mod("fuelTank", "TweakScale");
            Check(tsn != null && float.TryParse(tsn.GetValue("currentScale"), out var cs) && cs < 1.249f, M + " begin: the TweakScale size is in the saved design (currentScale " + tsn?.GetValue("currentScale") + ")");
            Check(job != null && job.State == JobState.Running, M + " begin: job charged and Running");
            Check(hostLog.Count == 0, M + ": log clean while designing (" + hostLog.Count + ")");
            foreach (var l in hostLog) L("  log: " + l);
            HideUI(true); yield return null; yield return null;
            Shot("m4c-10-after-begin");
            yield return Wait(1, "screenshot"); HideUI(false);
            L(M + " results:\n  " + string.Join("\n  ", m4Results.ToArray()));
        }
    }
}
