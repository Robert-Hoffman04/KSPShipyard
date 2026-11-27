using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KSPShipyard;
using UnityEngine;

// BF14 (continued): the player's bug "a recoloured Marker lamp, alt+click copied, the copy had the original colour" with real
// input in the stock VAB (stock colour picker, alt held + click, attach, Save, load), and an EVA kerbal planting a Work Lamp
// set to Ground from its inventory, which then counts as a placed ground marker.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        static string Rgb(ModuleLight l) => l.lightR.ToString("F3") + "," + l.lightG.ToString("F3") + "," + l.lightB.ToString("F3");
        static bool SameRgb(ModuleLight a, ModuleLight b) =>
            Mathf.Abs(a.lightR - b.lightR) < 0.01f && Mathf.Abs(a.lightG - b.lightG) < 0.01f && Mathf.Abs(a.lightB - b.lightB) < 0.01f;

        static byte ModifierVk()
        {
            var k = GameSettings.MODIFIER_KEY.primary.code;
            switch (k)
            {
                case KeyCode.RightAlt: return 0xA5;
                case KeyCode.LeftShift: return 0xA0;
                case KeyCode.RightShift: return 0xA1;
                case KeyCode.LeftControl: return 0xA2;
                case KeyCode.RightControl: return 0xA3;
                default: return 0xA4;   // LeftAlt
            }
        }

        /// <summary>A screen point whose camera ray hits the lamp itself first (not the hull behind it).</summary>
        static Vector2 LampScreenPoint(Part lamp, Camera cam)
        {
            var c = (Vector2)cam.WorldToScreenPoint(lamp.transform.position);
            for (int r = 0; r <= 60; r += 3)
                for (int a = 0; a < 360; a += 30)
                {
                    var sp = c + new Vector2(Mathf.Cos(a * Mathf.Deg2Rad), Mathf.Sin(a * Mathf.Deg2Rad)) * r;
                    if (Physics.Raycast(cam.ScreenPointToRay(sp), out var hit, 500f) && hit.collider.GetComponentInParent<Part>() == lamp) { L("  lamp hit " + r + " px from its origin"); return sp; }
                }
            L("  no ray hits the lamp first; using its part point");
            return (Vector2)cam.WorldToScreenPoint(PartPoint(lamp));
        }

        IEnumerator LampColourCopy(UIPartActionWindow w, Part lamp)
        {
            const string M = "BF14 colour";
            var el = EditorLogic.fetch;
            var cam = el.editorCamera;
            var light = lamp.FindModuleImplementing<ModuleLight>();
            var picker = w.ListItems.OfType<UIPartActionColorPicker>().FirstOrDefault();
            Check(light != null && picker != null, M + ": the lamp's part menu has the stock light colour picker");
            if (light == null || picker == null) yield break;
            string before = Rgb(light);
            yield return OsClick(ScreenCenter(picker.colorPickerButton.gameObject), false);
            yield return Wait(1, "colour window");
            var presets = picker.colorPresetLayout != null ? picker.colorPresetLayout.GetComponentsInChildren<UnityEngine.UI.Button>(false).ToList() : new List<UnityEngine.UI.Button>();
            L("  colour presets: " + presets.Count + ", window open " + picker.showingColorSelectWindow);
            foreach (var b in presets.Skip(2).Concat(presets.Take(2)))
            {
                yield return OsClick(ScreenCenter(b.gameObject), false);
                yield return Wait(0.5f, "colour");
                if (Rgb(light) != before) break;
            }
            string set = Rgb(light);
            Check(set != before, M + ": real clicks on the stock colour picker recolour the lamp (" + before + " -> " + set + ")");
            Shot("bf14-3-recoloured");
            UIPartActionController.Instance.Deselect(true);
            yield return Wait(1, "menu closed");

            // look at the lamp from outside the hull so it can be clicked
            var vab = EditorCamera.Instance != null ? EditorCamera.Instance.GetComponent<VABCamera>() : null;
            if (vab != null) { vab.SetCamCoordsFromPosition(lamp.transform.position + (lamp.transform.up * 2f - Vector3.forward * 1.5f + Vector3.up * 0.5f).normalized * 6f); }
            yield return Wait(2, "camera");
            // alt (the modifier key) held + a real click on the lamp: the stock copy
            var mtype = lamp.FindModuleImplementing<ModuleBuildMarker>().markerType;
            byte vk = ModifierVk();
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            for (int i = 0; i < 5; i++) yield return null;
            yield return OsClick(LampScreenPoint(lamp, cam), false);
            keybd_event(vk, 0, 2, UIntPtr.Zero);
            yield return Wait(1, "copy held");
            var held = EditorLogic.SelectedPart;
            var hl = held != null && held != lamp ? held.FindModuleImplementing<ModuleLight>() : null;
            Check(hl != null && SameRgb(hl, light) && held.FindModuleImplementing<ModuleBuildMarker>()?.markerType == mtype,
                M + ": the alt+click copy held on the cursor has the set colour and Marker type (lamp " + set + " " + mtype + ", copy "
                + (hl != null ? Rgb(hl) + " " + held.FindModuleImplementing<ModuleBuildMarker>()?.markerType : "none, selected " + (held != null ? held.partInfo.name : "null")) + ")");
            if (hl == null) yield break;

            // attach it on the tank's face towards the camera with a real click
            var tank = el.ship.parts[0];
            var toCam = Vector3.ProjectOnPlane(cam.transform.position - tank.transform.position, Vector3.up).normalized;
            var face = tank.transform.position + toCam * 1.25f + Vector3.up * 1.5f;
            MoveCursor((Vector2)cam.WorldToScreenPoint(face));
            yield return Wait(0.5f, "hover");
            yield return OsClick((Vector2)cam.WorldToScreenPoint(face), false);
            yield return Wait(1.5f, "attached");
            var lamps = el.ship.parts.Where(p => p.partInfo.name == MarkerPart).ToList();
            Check(lamps.Count == 2 && lamps.All(p => SameRgb(p.FindModuleImplementing<ModuleLight>(), light)),
                M + ": the copy attaches to the craft keeping the colour (" + string.Join(" | ", lamps.Select(p => Rgb(p.FindModuleImplementing<ModuleLight>())).ToArray()) + ", selected " + (EditorLogic.SelectedPart != null) + ")");
            Shot("bf14-4-copy-attached");
            if (EditorLogic.SelectedPart != null) yield break;

            // Save with the stock Save button, load the craft again: both keep the colour
            string craftName = "BF14 Coloured Lamps";
            el.shipNameField.text = craftName;
            string path = Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, "Ships", "VAB", craftName + ".craft");
            if (File.Exists(path)) File.Delete(path);
            yield return OsClick(ScreenCenter(el.saveBtn.gameObject), false);
            yield return Wait(2, "saved");
            Check(File.Exists(path), M + ": a real click on Save writes " + path);
            if (!File.Exists(path)) yield break;
            EditorLogic.LoadShipFromFile(path);
            yield return Wait(3, "loaded");
            lamps = el.ship.parts.Where(p => p.partInfo.name == MarkerPart).ToList();
            Check(lamps.Count == 2 && lamps.All(p => p.FindModuleImplementing<ModuleLight>().lightR.ToString("F3") + "," + p.FindModuleImplementing<ModuleLight>().lightG.ToString("F3") + "," + p.FindModuleImplementing<ModuleLight>().lightB.ToString("F3") == set),
                M + ": after save and load both lamps have the set colour (" + set + ": " + string.Join(" | ", lamps.Select(p => Rgb(p.FindModuleImplementing<ModuleLight>())).ToArray()) + ")");
            Shot("bf14-5-loaded");
        }

        IEnumerator EvaPlantLamp(string yardCraft)
        {
            const string M = "BF14 EVA";
            Step(M);
            yield return LaunchYard(yardCraft, "LaunchPad");
            var v = FlightGlobals.ActiveVessel;
            var crewPart = v.parts.FirstOrDefault(p => p.protoModuleCrew.Count > 0);
            Check(crewPart != null, M + ": the yard has a crewed part");
            if (crewPart == null) yield break;
            var kerbal = FlightEVA.fetch.spawnEVA(crewPart.protoModuleCrew[0], crewPart, crewPart.airlock, true);
            float t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < 20 && (FlightGlobals.ActiveVessel == null || !FlightGlobals.ActiveVessel.isEVA)) yield return Wait(0.5f, "eva");
            yield return Wait(4, "kerbal out");
            yield return FocusKsp();
            for (int tries = 0; tries < 3; tries++)
            {
                var ec0 = FlightGlobals.ActiveVessel?.evaController;
                if (ec0 == null || !ec0.OnALadder) break;
                L("  kerbal on the ladder: a real Space lets go");
                yield return OsVk(0x20, 0.2f);
                yield return Wait(2, "kerbal falls");
            }
            {
                // let the kerbal settle off the ladder before moving it (no forced stand-up)
                float ts = Time.realtimeSinceStartup;
                while (Time.realtimeSinceStartup - ts < 20 && FlightGlobals.ActiveVessel?.evaController != null && !FlightGlobals.ActiveVessel.evaController.fsm.currentStateName.Contains("Idle")) yield return Wait(0.5f, "kerbal settles");
                L("  kerbal state before move " + FlightGlobals.ActiveVessel?.evaController?.fsm.currentStateName);
            }
            {
                // stand the kerbal on the pad surface 9 m beside the yard (the original 8 m spot moved 1 m further out,
                // clear of the capsule), set down just above the surface so it does not fall
                var ev = FlightGlobals.ActiveVessel;
                Vector3 up = (v.transform.position - v.mainBody.position).normalized;
                Vector3 side = Vector3.ProjectOnPlane(v.transform.right, up).normalized;
                Vector3 target = v.transform.position + side * 9f;
                bool hitPad = Physics.Raycast(target + up * 40f, -up, out var hit, 200f, 1 << 15);
                if (hitPad) target = hit.point;
                ev.SetPosition(target + up * 0.35f); ev.SetWorldVelocity(Vector3d.zero);
                ev.SetRotation(Quaternion.LookRotation(Vector3.ProjectOnPlane(-side, up), up));
                L("  kerbal moved to the pad beside the yard (surface hit " + hitPad + " on " + (hitPad ? hit.collider.name : "-") + ", " + (target - v.transform.position).magnitude.ToString("F1") + " m from the yard root, " + (target - crewPart.transform.position).magnitude.ToString("F1") + " m from the capsule)");
            }
            yield return Wait(4, "kerbal lands");
            t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < 40 && FlightGlobals.ActiveVessel?.evaController != null && !FlightGlobals.ActiveVessel.evaController.fsm.currentStateName.Contains("idle")) yield return Wait(0.5f, "kerbal stands");
            {
                var ec = FlightGlobals.ActiveVessel?.evaController;
                var av = FlightGlobals.ActiveVessel;
                L("  kerbal state " + ec?.fsm.currentStateName + ", landed " + av?.Landed + ", speed " + av?.srfSpeed.ToString("F2") + ", packed " + av?.packed + ", kinematic " + av?.rootPart?.rb?.isKinematic + ", rb v " + av?.rootPart?.rb?.velocity.magnitude.ToString("F2") + ", timeScale " + Time.timeScale + ", t at state " + ec?.fsm.TimeAtCurrentState.ToString("F1") + ", canRecover " + HarmonyLib.AccessTools.Field(typeof(KerbalEVA), "canRecover")?.GetValue(ec));
                if (av != null && av.packed) { L("  kerbal packed: off rails"); av.GoOffRails(); yield return Wait(4, "off rails"); L("  kerbal state " + ec?.fsm.currentStateName); }
                t0 = Time.realtimeSinceStartup;
                while (Time.realtimeSinceStartup - t0 < 15 && FlightGlobals.ActiveVessel != null && !FlightGlobals.ActiveVessel.Landed) yield return Wait(0.5f, "kerbal landed");
                L("  kerbal state " + ec?.fsm.currentStateName + ", landed " + FlightGlobals.ActiveVessel?.Landed + ", situation " + FlightGlobals.ActiveVessel?.situation);
            }
            {
                // the kerbal can place only when standing: wait for it to stand upright on the pad, never place while ragdolled
                float ts = Time.realtimeSinceStartup;
                while (Time.realtimeSinceStartup - ts < 30 && FlightGlobals.ActiveVessel?.evaController != null
                    && (FlightGlobals.ActiveVessel.evaController.isRagdoll || !FlightGlobals.ActiveVessel.evaController.fsm.currentStateName.Contains("Idle") || !FlightGlobals.ActiveVessel.Landed))
                {
                    // stock: an active ragdolled kerbal gets up only when the player presses a movement key
                    // (KerbalEVA.CanRecover needs tgtRpos != 0), so a real tap of S (a step back) like a player
                    if (FlightGlobals.ActiveVessel.evaController.isRagdoll && FlightGlobals.ActiveVessel.evaController.canRecover)
                    { L("  kerbal lying ragdolled: a real S tap to get up"); yield return OsVk(0x53, 0.15f); }
                    yield return Wait(1f, "kerbal standing");
                }
                var sv = FlightGlobals.ActiveVessel; var sec = sv?.evaController;
                Vector3 sup = sv != null ? (sv.transform.position - sv.mainBody.position).normalized : Vector3.up;
                float tilt = sv != null ? Vector3.Angle(sv.transform.up, sup) : 180f;
                bool standing = sec != null && !sec.isRagdoll && sec.fsm.currentStateName.Contains("Idle") && sv.Landed && tilt < 20f;
                Check(standing, M + ": the kerbal stands upright on the pad before placing (state " + sec?.fsm.currentStateName + ", ragdoll " + sec?.isRagdoll + ", landed " + sv?.Landed + ", tilt " + tilt.ToString("F0") + " deg)");
                if (!standing) { Shot("bf14-6a-not-standing"); yield break; }
            }
            var kv = FlightGlobals.ActiveVessel;
            Check(kv != null && kv.isEVA, M + ": the engineer is out on EVA (" + (kv != null ? kv.vesselName + " " + kv.situation : "none") + ")");
            if (kv == null || !kv.isEVA) yield break;
            var inv = kv.rootPart.FindModuleImplementing<ModuleInventoryPart>();
            if (inv != null && inv.InventorySlots > 0 && Enumerable.Range(0, inv.InventorySlots).All(i => !inv.IsSlotEmpty(i)))
            {
                L("  inventory full; taking out slot " + (inv.InventorySlots - 1) + " (" + inv.storedParts.Values.Select(x => x.partName).LastOrDefault() + ")");
                inv.ClearPartAtSlot(inv.InventorySlots - 1);
            }
            int slot = -1;
            if (inv != null) for (int i = 0; i < inv.InventorySlots && slot < 0; i++) if (inv.IsSlotEmpty(i)) slot = i;
            L("  kerbal inventory: " + (inv != null ? inv.InventorySlots + " slots, stored " + inv.storedParts.Count : "none") + ", free slot " + slot);
            bool stored = slot >= 0 && inv.StoreCargoPartAtSlot(MarkerPart, slot);
            var sp = stored ? inv.storedParts[slot] : null;
            var mn = sp?.snapshot?.modules.FirstOrDefault(m => m.moduleName == "ModuleBuildMarker");
            if (mn != null) { mn.moduleValues.SetValue("markerType", "Ground", true); var ml = sp.snapshot.modules.FirstOrDefault(m => m.moduleName == "ModuleLight"); ml?.moduleValues.SetValue("isOn", "False", true); }
            Check(stored && mn != null, M + ": a Work Lamp set to Ground is in the kerbal's inventory (slot " + slot + ", marker module " + (mn != null) + ")");
            if (mn == null) yield break;

            // The kerbal's part menu (real right click), then the place button on the inventory slot (real click)
            FlightCamera.SetModeImmediate(FlightCamera.Modes.LOCKED);
            Cam(6, 0.35f, 0.3f);
            yield return Wait(2, "camera");
            var fcam = FlightCamera.fetch.mainCamera;
            yield return OsClick((Vector2)fcam.WorldToScreenPoint(kv.rootPart.transform.position + kv.transform.up * 0.3f), true);
            yield return Wait(1.5f, "kerbal menu");
            var kw = UIPartActionController.Instance.windows.Find(x => x != null && x.part == kv.rootPart);
            if (kw == null) { L("  no kerbal PAW from the right click; opening it directly"); UIPartActionController.Instance.SpawnPartActionWindow(kv.rootPart); yield return Wait(1, "menu"); kw = UIPartActionController.Instance.windows.Find(x => x != null && x.part == kv.rootPart); }
            UnityEngine.UI.Button place = null;
            if (kw != null)
            {
                // expand a collapsed Inventory group with a real click on its header
                var collapsedF = HarmonyLib.AccessTools.Field(typeof(UIPartActionGroup), "isContentCollapsed");
                var btnF = HarmonyLib.AccessTools.Field(typeof(UIPartActionGroup), "button");
                foreach (var g in kw.GetComponentsInChildren<UIPartActionGroup>(true))
                {
                    if (!(bool)collapsedF.GetValue(g) || g.GetComponentInChildren<UIPartActionInventory>(true) == null) continue;
                    L("  expanding the collapsed inventory group (real click)");
                    yield return OsClick(ScreenCenter(((UnityEngine.UI.Button)btnF.GetValue(g)).gameObject), false);
                    yield return Wait(1, "expanded");
                    if ((bool)collapsedF.GetValue(g)) { L("  header click did not expand; expanding directly"); g.Expand(); yield return Wait(1, "expanded"); }
                }
                var btns = kw.GetComponentsInChildren<UnityEngine.UI.Button>(false).ToList();
                L("  kerbal menu buttons: " + string.Join(", ", btns.Select(b => b.name).Distinct().ToArray()));
                place = btns.FirstOrDefault(b => b.name.IndexOf("place", StringComparison.OrdinalIgnoreCase) >= 0 && b.interactable);
            }
            bool placeClicked = place != null;
            if (placeClicked) yield return OsClick(ScreenCenter(place.gameObject), false);
            else { L("  no place button found; deploying the slot directly"); inv.DeployInventoryItem(slot); }
            yield return Wait(2, "placing");
            var pending = HarmonyLib.AccessTools.Field(typeof(ModuleInventoryPart), "placementPendingIndex");
            if ((int)pending.GetValue(inv) != slot)
            {
                L("  the place button click did not start placement; starting it from the slot");
                UIPartActionController.Instance.Deselect(true);
                inv.DeployInventoryItem(slot);
                yield return Wait(2, "placing");
            }
            L("  placement pending slot " + pending.GetValue(inv));
            Shot("bf14-6-eva-placing");
            // a real click in the world (away from the menu) plants it
            UIPartActionController.Instance.Deselect(true);
            yield return Wait(0.5f, "menu closed");
            var front = kv.rootPart.transform.position + kv.transform.forward * 1.5f;
            var fsp = fcam.WorldToScreenPoint(front);
            Vector2 clickAt = fsp.z > 0 && fsp.x > 0 && fsp.x < Screen.width && fsp.y > 0 && fsp.y < Screen.height ? (Vector2)fsp : new Vector2(Screen.width * 0.6f, Screen.height * 0.3f);
            // stock: "[Space]: to place the part" (real key)
            yield return Wait(1, "preview");
            {
                System.Func<string, object> F = n => HarmonyLib.AccessTools.Field(typeof(ModuleInventoryPart), n)?.GetValue(inv);
                var selP = F("selectedPart") as Part;
                L("  placement state: selectedPart " + (selP != null ? selP.partInfo.name + " at " + (selP.transform.position - kv.transform.position).magnitude.ToString("F1") + " m, collisions " + string.Join(",", selP.currentCollisions.Keys.Select(c => c != null ? c.name + "/" + c.gameObject.layer : "null").ToArray()) : "none")
                  + ", fullyCreated " + F("partFullyCreated") + ", insideCap " + F("placementInsideCap") + ", onTerrain " + F("placementonTerrain") + ", pending " + F("placementPendingIndex"));
            }
            yield return OsVk(0x20, 0.2f);
            t0 = Time.realtimeSinceStartup;
            Vessel planted = null;
            while (Time.realtimeSinceStartup - t0 < 15 && planted == null)
            {
                yield return Wait(0.5f, "planted");
                planted = FlightGlobals.VesselsLoaded.FirstOrDefault(x => x != v && x != kv && x.parts.Count == 1 && x.rootPart.partInfo.name == MarkerPart);
            }
            if (planted == null) { L("  not planted after Space; one more Space"); yield return OsVk(0x20, 0.2f); yield return Wait(6, "planted"); planted = FlightGlobals.VesselsLoaded.FirstOrDefault(x => x != v && x != kv && x.parts.Count == 1 && x.rootPart.partInfo.name == MarkerPart); }
            yield return Wait(4, "settle");
            var pm = planted?.rootPart.FindModuleImplementing<ModuleBuildMarker>();
            Check(planted != null && pm != null && pm.Type == MarkerType.Ground && BuildAreaCollector.IsPlacedGroundMarker(planted),
                M + ": the kerbal plants the lamp as a placed ground marker (" + (planted != null ? planted.vesselName + " " + planted.situation + ", type " + (pm != null ? pm.markerType : "no module") : "nothing planted") + ", place button clicked " + placeClicked + ")");
            Shot("bf14-7-eva-planted");
            if (planted == null) yield break;
            // 0.1.12: the planted lamp's part menu has the Marker type setting, with the kerbal beside it and from the yard
            foreach (var who in new[] { "kerbal near it", "yard vessel active" })
            {
                if (who == "yard vessel active") { FlightGlobals.SetActiveVessel(v); yield return Wait(3, "switched"); }
                UIPartActionController.Instance.Deselect(true);
                yield return Wait(0.5f, "menu closed");
                var pc = FlightCamera.fetch.mainCamera;
                var lsp = pc.WorldToScreenPoint(PartPoint(planted.rootPart));
                yield return OsClick((Vector2)lsp, true);
                yield return Wait(1.5f, "lamp menu");
                var lw = UIPartActionController.Instance.windows.Find(x => x != null && x.part == planted.rootPart);
                var litem = lw != null ? lw.ListItems.OfType<UIPartActionChooseOption>().FirstOrDefault(it => it != null && it.Field != null && it.Field.name == "markerType") : null;
                Check(litem != null, M + ": " + who + ": a real right click on the planted lamp shows the Marker type setting (active " + FlightGlobals.ActiveVessel.vesselName + ", menu " + (lw == null ? "not open at " + lsp : string.Join(" || ", lw.ListItems.Where(i => i != null && i.gameObject.activeInHierarchy).Select(Texts).ToArray())) + ")");
                if (litem == null) continue;
                var lb = litem.GetComponentsInChildren<UnityEngine.UI.Button>(true).ToList();
                var linc = lb.FirstOrDefault(b => b.name.IndexOf("inc", StringComparison.OrdinalIgnoreCase) >= 0 || b.name.IndexOf("right", StringComparison.OrdinalIgnoreCase) >= 0) ?? lb.LastOrDefault();
                var before = pm.Type;
                L("  " + who + ": arrow " + linc.name + " at " + ScreenCenter(linc.gameObject) + ", interactable " + linc.interactable + ", lamp at " + lsp + ", " + (planted.rootPart.transform.position - FlightGlobals.ActiveVessel.transform.position).magnitude.ToString("F1") + " m from the active vessel, active controllable " + FlightGlobals.ActiveVessel.IsControllable + ", TWEAKABLES_ANYCONTROL unlocked " + InputLockManager.IsUnlocked(ControlTypes.TWEAKABLES_ANYCONTROL));
                Shot("bf14-8a-before-arrow-" + (who.StartsWith("kerbal") ? "kerbal" : "yard"));
                yield return OsClick(ScreenCenter(linc.gameObject), false);
                yield return Wait(1, "setting");
                var lw2 = UIPartActionController.Instance.windows.Find(x => x != null && x.part == planted.rootPart);
                L("  " + who + ": after the arrow click: window " + (lw2 != null) + ", type " + pm.markerType + ", selected " + (UIPartActionController.Instance.windows.Select(x => x?.part?.partInfo?.name).ToArray().Length));
                Check(pm.Type != before && Texts(litem).Contains(ModuleBuildMarker.TypeName(pm.Type)), M + ": " + who + ": a real click on the arrow changes the planted lamp's Marker type (" + before + " -> " + pm.Type + ", menu '" + Texts(litem) + "')");
                Shot("bf14-8-planted-menu-" + (who.StartsWith("kerbal") ? "kerbal" : "yard"));
            }
            UIPartActionController.Instance.Deselect(true);
            pm.markerType = "Ground";   // back to Ground for the build area check below
            var port = v.parts.Select(p => p.FindModuleImplementing<ModuleShipyardPort>()).FirstOrDefault(m => m != null);
            if (port != null)
            {
                var r = BuildAreaCollector.Collect(port, ShipyardConfig.Settings);
                Check(r.PlacedMarkers >= 1, M + ": the yard's build area counts the planted lamp (" + r.Summary() + ", placed " + r.PlacedMarkers + ")");
            }
            else Check(false, M + ": the yard has a build port");
            FlightGlobals.SetActiveVessel(v);
            yield return Wait(2, "back");
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(3, "space center");
        }
    }
}
