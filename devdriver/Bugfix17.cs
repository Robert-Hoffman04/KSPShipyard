using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using KSP.UI.Screens;
using KSPShipyard;
using UnityEngine;

// 0.1.16 (BF17): Merge in the design view (the Load dialog's Merge, real clicks) behaves as in the stock VAB: the camera stays
// by the design (it was thrown to a height taken from the flight world's coordinates) and the merged craft is held at the
// cursor (it could be left far off screen). Small and large craft, repeated merges, on the pad and in orbit.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        /// <summary>A stack of n small tanks, its root at height y (as a VAB craft saved off the floor).</summary>
        static string TankStack(string name, int n, float y)
        {
            var pp = PartLoader.getPartInfoByName("fuelTankSmallFlat").partPrefab;
            var step = pp.FindAttachNode("top").position - pp.FindAttachNode("bottom").position;
            var sb = new StringBuilder();
            sb.Append("ship = ").Append(name).Append("\nversion = 1.12.5\ndescription = KSPShipyard BF17 test craft\ntype = VAB\nsize = 1,").Append(n).Append(",1\n")
              .Append("steamPublishedFileId = 0\npersistentId = 17\nrot = 0,0,0,1\nmissionFlag = Squad/Flags/default\nvesselType = Ship\n");
            for (int i = 0; i < n; i++)
            {
                string id = "fuelTankSmallFlat_" + (i + 1);
                var links = new List<string>();
                var att = new List<string>();
                if (i + 1 < n) { links.Add("fuelTankSmallFlat_" + (i + 2)); att.Add("top,fuelTankSmallFlat_" + (i + 2)); }
                if (i > 0) att.Add("bottom,fuelTankSmallFlat_" + i);
                var pos = new Vector3(0, y, 0) + step * i;
                Part(sb, id, pos, Quaternion.identity, step * i, 0, links, att.ToArray(), null);
            }
            return sb.ToString();
        }

        Camera EditorCam => EditorLogic.fetch != null ? EditorLogic.fetch.editorCamera : null;

        /// <summary>Merges a craft with real clicks (Load, the craft's entry, Merge), moves the real cursor into the view and checks
        /// the camera stayed by the design and the craft is held at the cursor; then drops it on the part list (stock: deleted).</summary>
        IEnumerator MergeOnce(string tag, string craftName, int parts)
        {
            var el = EditorLogic.fetch;
            var port = Port();
            var cam = EditorCam;
            Vector3 camBefore = cam.transform.position;
            Vector3 portW = EditorHost.Frame.position;
            yield return OsClick(ScreenCenter(el.loadBtn.gameObject), false);
            yield return Wait(2, "load dialog");
            var entry = FindText(t => t.Contains(craftName));
            if (entry == null) { Check(false, tag + ": the craft browser lists " + craftName); yield return CancelBrowser(); yield break; }
            yield return OsClick(ScreenCenter(entry.gameObject), false);
            yield return Wait(1, "selected");
            var merge = FindObjectsOfType<UnityEngine.UI.Button>().FirstOrDefault(b => b.isActiveAndEnabled && b.GetComponentInParent<CraftBrowserDialog>() != null && Label(b) == "Merge");
            if (merge == null) { Check(false, tag + ": the craft browser has a Merge button"); yield return CancelBrowser(); yield break; }
            yield return OsClick(ScreenCenter(merge.gameObject), false);
            // The real cursor goes into the view, as a player's would after Merge.
            var cursor = new Vector2(Screen.width * 0.8f, Screen.height * 0.75f);   // empty space, away from the port's node (stock snaps a held part onto a node under the cursor)
            for (int i = 0; i < 20; i++) { MoveCursor(Vector2.Lerp(ScreenCenter(merge.gameObject), cursor, i / 19f)); yield return null; }
            yield return Wait(2.5f, "held");
            var held = EditorLogic.SelectedPart;
            cam = EditorCam;
            Vector3 camAfter = cam.transform.position;
            float camMoved = (camAfter - camBefore).magnitude, camToPort = (camAfter - portW).magnitude;
            Vector3 portScr = cam.WorldToScreenPoint(portW);
            bool portOnScreen = portScr.z > 0 && portScr.x >= 0 && portScr.x <= Screen.width && portScr.y >= 0 && portScr.y <= Screen.height;
            Vector3 heldScr = held != null ? cam.WorldToScreenPoint(held.transform.position) : Vector3.zero;
            float px = held != null ? new Vector2(heldScr.x - cursor.x, heldScr.y - cursor.y).magnitude : float.MaxValue;
            float heldDist = held != null ? (held.transform.position - camAfter).magnitude : float.MaxValue;
            var vab = cam.GetComponent<VABCamera>();
            L(tag + $": camera moved {camMoved:F1} m, {camToPort:F1} m from the port (port on screen {portOnScreen}, scrollHeight {(vab != null ? vab.scrollHeight.ToString("F1") : "-")}); "
                + $"held {(held != null ? held.partInfo.name + " +" + held.children.Count + " child, " + heldDist.ToString("F1") + " m from the camera, " + px.ToString("F0") + " px from the cursor at " + cursor : "nothing")}; "
                + $"port world {portW}, held world {(held != null ? held.transform.position.ToString() : "-")}, ship centre world {ShipConstruction.FindCraftCenter(el.ship, true)}");
            Shot("bf17-" + tag.Replace(' ', '-').Replace(":", ""));
            yield return Wait(0.5f, "shot");
            Check(held != null && held.localRoot.GetComponentsInChildren<Part>().Length == parts, tag + ": the merged craft (" + parts + " parts) is held by the editor");
            Check(camToPort < 70f && portOnScreen, tag + ": the camera stays by the design (" + camToPort.ToString("F1") + " m from the port, port on screen " + portOnScreen + ")");
            // Stock VABCamera on a merge: height = the ship's centre, in the editor's own (editor-space) coordinates.
            float want = EditorHost.Frame.InverseTransformPoint(ShipConstruction.FindCraftCenter(el.ship, true)).y;
            if (vab != null) Check(Mathf.Abs(Mathf.Clamp(want, vab.minHeight, vab.maxHeight) - vab.scrollHeight) < 0.05f,
                tag + ": the camera height is the ship centre's in editor space, as in the VAB (" + vab.scrollHeight.ToString("F2") + ", centre " + want.ToString("F2") + ")");
            // As in the VAB, the held craft follows the cursor on the drag plane through the design's axis (here the port's),
            // not tens of metres away behind it.
            float heldToPort = held != null ? (held.transform.position - portW).magnitude : float.MaxValue;
            Check(heldToPort < 15f, tag + ": the held craft is on the drag plane by the design (" + heldToPort.ToString("F1") + " m from the port)");
            Check(held != null && heldScr.z > 0 && px < 60f && heldDist < 100f, tag + ": the held craft is at the cursor (" + px.ToString("F0") + " px away, " + heldDist.ToString("F1") + " m from the camera)");
            // Drop it on the part list: stock deletes a held part released there.
            var icon = FindObjectsOfType<EditorPartIcon>().FirstOrDefault(i => i.gameObject.activeInHierarchy && !i.isGrey);
            if (icon != null && EditorLogic.SelectedPart != null) { yield return OsClick(ScreenCenter(icon.gameObject), false); yield return Wait(1.5f, "dropped"); }
            Check(EditorLogic.SelectedPart == null, tag + ": a real click on the part list drops the held craft");
        }

        IEnumerator Bugfix17(string yardCraft, string orbitalYardCraft)
        {
            const string M = "BF17";
            yield return NewSandbox("shipyard-dev-bf17");
            var shipDir = Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, "Ships", "VAB");
            Directory.CreateDirectory(shipDir);
            File.WriteAllText(Path.Combine(shipDir, "ShipyardBf17Small.craft"), TankStack("ShipyardBf17Small", 2, 12f));
            File.WriteAllText(Path.Combine(shipDir, "ShipyardBf17Large.craft"), TankStack("ShipyardBf17Large", 30, 40f));
            var sites = new[] { ("pad", yardCraft, "LaunchPad", false), ("orbit", orbitalYardCraft, "LaunchPad", true) };
            foreach (var (site, craft, launch, orbit) in sites)
            {
                Step(M + " " + site);
                yield return LaunchYard(craft, launch);
                if (orbit)
                {
                    var home = FlightGlobals.GetHomeBody();
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        FlightGlobals.fetch.SetShipOrbit(FlightGlobals.Bodies.IndexOf(home), 0, home.Radius + 100000, 0, 0, 0, 0, 0);
                        yield return Wait(12, "orbit settle");
                        var av = FlightGlobals.ActiveVessel;
                        if (av != null && av.situation == Vessel.Situations.ORBITING && av.orbit.PeA > home.atmosphereDepth) break;
                    }
                }
                yield return WarpToDay(FlightGlobals.ActiveVessel);
                yield return Wait(3, "settle");
                yield return FocusKsp();
                L(M + " " + site + ": yard " + FlightGlobals.ActiveVessel.situation + ", port world " + Port().transform.position + ", world up there " + FlightGlobals.getUpAxis(Port().transform.position));
                yield return OpenByMenu(M + " " + site);
                Check(EditorHost.Ready, M + " " + site + ": the design view opens");
                if (!EditorHost.Ready) continue;
                yield return Wait(2, "editor");
                int n = 0;
                foreach (var (name, parts) in new[] { ("ShipyardBf17Small", 2), ("ShipyardBf17Large", 30), ("ShipyardBf17Small", 2) })
                {
                    n++;
                    var it = MergeOnce(M + " " + site + " merge " + n, name, parts);
                    while (it.MoveNext()) yield return it.Current;
                }
                yield return ClickExit(M + " " + site);
                Check(!EditorHost.Hosting, M + " " + site + ": Exit closes the design view");
            }
        }
    }
}
