using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KSPShipyard;
using UnityEngine;

// 0.1.11: the markers are the stock work lamps with a Marker type setting (None, Ground, Orbital, Flood) in the part menu.
// BF14: the setting cycles with real clicks in the stock VAB on a small work lamp (Scan Volume shown only for Flood), and a
// craft saved with the old KSPShipyard_Marker part (old B9PartSwitch module data) still loads and makes an orbital area.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        static string LampCraft(string name)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("ship = ").Append(name).Append("\nversion = 1.12.5\ndescription = KSPShipyard lamp test craft\ntype = VAB\nsize = 1,1,1\n")
              .Append("steamPublishedFileId = 0\npersistentId = 1\nrot = 0,0,0,1\nmissionFlag = Squad/Flags/default\nvesselType = Ship\n");
            // A Rockomax X200-32 tank (root) with the small lamp surface-attached on its +X side, standing out from the hull.
            Part(sb, "Rockomax32.BW_1", new Vector3(0, 10, 0), Quaternion.identity, Vector3.zero, 0, new List<string> { MarkerPart + "_2" }, new string[0], null);
            Part(sb, MarkerPart + "_2", new Vector3(1.25f, 10, 0), Quaternion.Euler(0, 0, -90), new Vector3(1.25f, 0, 0), 1, new List<string>(), new string[0], "srfAttach,Rockomax32.BW_1");
            return sb.ToString();
        }

        /// <summary>The orbital yard as an 0.1.10 craft: the old marker part with its old B9PartSwitch module data.</summary>
        static string OldMarkerCraft(string name)
        {
            var s = BuildCraft(name, OldMarkerPart + "|Orbital", new[] {
                (0f, 1.4f, 70f), (120f, 1.4f, 70f), (240f, 1.4f, 70f), (60f, -1.4f, 0f), (180f, -1.4f, 0f), (300f, -1.4f, 0f) }, crewAndOre: true);
            return s.Replace("\tMODULE\n\t{\n\t\tname = ModuleBuildMarker\n",
                "\tMODULE\n\t{\n\t\tname = ModuleB9PartSwitch\n\t\tmoduleID = KSPShipyardMarkerType\n\t\tcurrentSubtype = Orbital\n\t}\n"
                + "\tMODULE\n\t{\n\t\tname = ModuleB9PartSwitch\n\t\tmoduleID = KSPShipyardMarkerStand\n\t\tcurrentSubtype = LampOnly\n\t}\n"
                + "\tMODULE\n\t{\n\t\tname = ModuleBuildMarker\n");
        }

        IEnumerator Bugfix14(string lampCraft, string oldCraft, string yardCraft)
        {
            const string M = "BF14";
            yield return NewSandbox("shipyard-dev-bf14");
            Step(M + " stock VAB");
            stockEditorVisit = true;
            EditorDriver.StartEditor(EditorFacility.VAB);
            yield return WaitScene(GameScenes.EDITOR);
            yield return Wait(6, "editor");
            yield return FocusKsp();
            var gotIt = FindObjectsOfType<TMPro.TextMeshProUGUI>().FirstOrDefault(t => t.isActiveAndEnabled && t.text != null && t.text.Contains("Got it"));
            if (gotIt != null) { var btn = gotIt.GetComponentInParent<UnityEngine.UI.Button>(); ClickUi(btn != null ? btn.gameObject : gotIt.gameObject); yield return Wait(2, "dialog"); }

            // ---- the Marker type setting, cycled with real clicks on the part menu's arrow
            EditorLogic.LoadShipFromFile(lampCraft);
            yield return Wait(3, "lamp loaded");
            var lamp = EditorLogic.fetch.ship.parts.FirstOrDefault(p => p.partInfo.name == MarkerPart);
            var mk = lamp != null ? lamp.FindModuleImplementing<ModuleBuildMarker>() : null;
            Check(mk != null && mk.Type == MarkerType.None, M + ": a new small work lamp is a plain lamp (Marker type " + (mk != null ? mk.markerType : "no module") + ")");
            if (mk == null) yield break;
            var cam = EditorLogic.fetch.editorCamera;
            yield return OsClick((Vector2)cam.WorldToScreenPoint(PartPoint(lamp)), true);
            yield return Wait(1, "part menu");
            var w = UIPartActionController.Instance.windows.Find(x => x != null && x.part == lamp);
            if (w == null) { L("  no PAW from the right click; opening it directly"); UIPartActionController.Instance.SpawnPartActionWindow(lamp); yield return Wait(1, "part menu"); w = UIPartActionController.Instance.windows.Find(x => x != null && x.part == lamp); }
            Check(w != null, M + ": the lamp's part menu opens");
            if (w == null) yield break;
            var item = w.ListItems.OfType<UIPartActionChooseOption>().FirstOrDefault(it => it != null && it.Field != null && it.Field.name == "markerType");
            Check(item != null, M + ": the part menu has the Marker type setting (" + string.Join(" || ", w.ListItems.Where(i => i != null && i.gameObject.activeInHierarchy).Select(Texts).ToArray()) + ")");
            if (item == null) yield break;
            var buttons = item.GetComponentsInChildren<UnityEngine.UI.Button>(true).ToList();
            L("  chooser buttons: " + string.Join(", ", buttons.Select(b => b.name).ToArray()));
            var inc = buttons.FirstOrDefault(b => b.name.IndexOf("inc", StringComparison.OrdinalIgnoreCase) >= 0 || b.name.IndexOf("right", StringComparison.OrdinalIgnoreCase) >= 0) ?? buttons.LastOrDefault();
            foreach (var want in new[] { MarkerType.Ground, MarkerType.Orbital, MarkerType.Flood })
            {
                yield return OsClick(ScreenCenter(inc.gameObject), false);
                yield return Wait(1, "setting");
                bool scanShown = mk.Events[nameof(ModuleBuildMarker.ScanVolume)].guiActiveEditor;
                Check(mk.Type == want && scanShown == (want == MarkerType.Flood) && Texts(item).Contains(ModuleBuildMarker.TypeName(want)),
                    M + ": a real click on the arrow sets Marker type " + want + " (now " + mk.markerType + ", menu '" + Texts(item) + "', Scan Volume shown " + scanShown + ")");
                Shot("bf14-1-type-" + want.ToString().ToLowerInvariant());
            }
            yield return LampColourCopy(w, lamp);
            UIPartActionController.Instance.Deselect(true);

            // ---- an 0.1.10 craft with the old KSPShipyard_Marker part loads and still marks an orbital area
            EditorLogic.LoadShipFromFile(oldCraft);
            yield return Wait(3, "old craft loaded");
            var ship = EditorLogic.fetch.ship;
            var olds = ship.parts.Where(p => p.partInfo.name == OldMarkerPart).ToList();
            int meshes = olds.Count > 0 ? olds[0].GetComponentsInChildren<MeshRenderer>(false).Length : 0;
            Check(olds.Count == 6 && olds.All(p => p.FindModuleImplementing<ModuleBuildMarker>()?.Type == MarkerType.Orbital) && meshes > 0,
                M + ": the old craft loads its " + olds.Count + " KSPShipyard_Marker parts as Orbital markers with the lamp model (" + meshes + " meshes)");
            var port = ship.parts.Select(p => p.FindModuleImplementing<ModuleShipyardPort>()).FirstOrDefault(m => m != null);
            if (port != null)
            {
                var r = BuildAreaCollector.CollectEditor(port, ship.parts, BuildMode.Orbital, ShipyardConfig.Settings);
                Check(r.Ok && r.Markers.Count == 6, M + ": the old markers make the orbital build area (" + r.Summary() + ")");
            }
            else Check(false, M + ": the old craft has a build port");
            Shot("bf14-2-old-marker-craft");
            yield return CloseShot("bf14-2b-old-marker-close", olds.FirstOrDefault(), cam, Vector3.up, 1.2f);
            stockEditorVisit = false;
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(3, "space center");

            yield return EvaPlantLamp(yardCraft);
        }
    }
}
