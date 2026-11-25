using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KSPShipyard;
using UnityEngine;

// Bug-fix pass 4 (user's hand-play list): the hosted editor leaves no trace in the stock editor (Space Center -> VAB/SPH) or the
// flight reverts (Revert to Launch / to VAB/SPH), Save writes the design without the port proxy, hovered parts highlight like
// stock, and a disabled Begin button holds still under the cursor. Real mouse/keyboard input on the real controls.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        sealed class StockStatics
        {
            public ConfigNode shipConfig; public EditorFacility shipType; public int backups; public object postInit, preLaunch;
            public bool canPost, canPre; public string newPath, site; public EditorFacility gameFacility; public GameScenes startScene;
            public static StockStatics Now() => new StockStatics
            {
                shipConfig = ShipConstruction.ShipConfig, shipType = ShipConstruction.ShipType, backups = ShipConstruction.backups.Count,
                postInit = FlightDriver.PostInitState, preLaunch = FlightDriver.PreLaunchState, canPost = FlightDriver.CanRevertToPostInit,
                canPre = FlightDriver.CanRevertToPrelaunch, newPath = FlightDriver.newShipToLoadPath, site = FlightDriver.LaunchSiteName,
                gameFacility = HighLogic.CurrentGame.editorFacility, startScene = HighLogic.CurrentGame.startScene,
            };
            public string Diff(StockStatics o)
            {
                var d = new List<string>();
                if (!ReferenceEquals(shipConfig, o.shipConfig)) d.Add("ShipConfig " + Craft(o.shipConfig) + " -> " + Craft(shipConfig));
                if (shipType != o.shipType) d.Add("ShipType " + o.shipType + " -> " + shipType);
                if (backups != o.backups) d.Add("backups " + o.backups + " -> " + backups);
                if (!ReferenceEquals(postInit, o.postInit)) d.Add("PostInitState");
                if (!ReferenceEquals(preLaunch, o.preLaunch)) d.Add("PreLaunchState");
                if (canPost != o.canPost || canPre != o.canPre) d.Add("CanRevert flags");
                if (newPath != o.newPath) d.Add("newShipToLoadPath");
                if (site != o.site) d.Add("LaunchSiteName");
                if (gameFacility != o.gameFacility || startScene != o.startScene) d.Add("game editorFacility/startScene");
                return d.Count == 0 ? "identical" : string.Join("; ", d.ToArray());
            }
        }

        static string Craft(ConfigNode n) => n == null ? "null" : (n.GetValue("ship") ?? "?") + "/" + n.GetNodes("PART").Length + "p/root " + RootName(n);
        static string RootName(ConfigNode n) { var p = n?.GetNodes("PART").FirstOrDefault(); var id = p?.GetValue("part") ?? ""; int i = id.LastIndexOf('_'); return i > 0 ? id.Substring(0, i) : id; }
        static string EditorShip() { var s = EditorLogic.fetch?.ship; return s == null ? "none" : s.shipName + "/" + s.parts.Count + "p/root " + (s.parts.Count > 0 ? s.parts[0].partInfo.name : "-"); }

        /// <summary>Green rise in a box at the part's screen point: the cursor on it, then moved off (real OS cursor).</summary>
        IEnumerator HoverGreen(Func<Vector3, Vector2> toScreen, Part p, string tag, float[] result)
        {
            Vector2 at = toScreen(p.transform.position);
            Vector2 off = new Vector2(Screen.width * 0.92f, Screen.height * 0.5f);
            MoveCursor(off);
            for (int i = 0; i < 30; i++) yield return null;
            Shot("bf4-" + tag + "-nohover");
            for (int i = 0; i < 5; i++) yield return null;
            MoveCursor(at);
            for (int i = 0; i < 40; i++) yield return null;
            bool over = p.MouseOver, hl = p.HighlightActive;
            string hovered = Mouse.HoveredPart != null ? Mouse.HoveredPart.partInfo.name : "none";
            var rim = Shader.PropertyToID("_RimColor");
            var mpbD = new MaterialPropertyBlock();
            var rinfo = new List<string>();
            foreach (var r in p.GetComponentsInChildren<Renderer>().Take(4))
            {
                r.GetPropertyBlock(mpbD);
                rinfo.Add(r.name + ":" + (r.sharedMaterial != null ? r.sharedMaterial.shader.name : "-") + " mpbRim " + (mpbD.isEmpty ? "empty" : mpbD.GetColor(rim).ToString())
                    + " matRim " + (r.sharedMaterial != null && r.sharedMaterial.HasProperty(rim) ? r.sharedMaterial.GetColor(rim).ToString() : "-") + " layer " + r.gameObject.layer
                    + " falloff " + mpbD.GetFloat("_RimFalloff") + " opacity " + mpbD.GetFloat("_Opacity") + " kw [" + (r.sharedMaterial != null ? string.Join(",", r.sharedMaterial.shaderKeywords) : "") + "]"
                    + " matFalloff " + (r.sharedMaterial != null && r.sharedMaterial.HasProperty("_RimFalloff") ? r.sharedMaterial.GetFloat("_RimFalloff").ToString() : "-"));
            }
            L("BF4 " + tag + " renderers: " + string.Join(" ; ", rinfo.ToArray()) + "; HighlighterLimit " + Highlighting.Highlighter.HighlighterLimit);
            Shot("bf4-" + tag + "-hover");
            for (int i = 0; i < 5; i++) yield return null;
            MoveCursor(off);
            yield return Wait(1.5f, "screenshots written");
            // The written screenshots (what the player sees, after every image effect).
            var t0 = new Texture2D(2, 2); t0.LoadImage(File.ReadAllBytes(Path.Combine(ShotDir, "bf4-" + tag + "-nohover.png")));
            var t1 = new Texture2D(2, 2); t1.LoadImage(File.ReadAllBytes(Path.Combine(ShotDir, "bf4-" + tag + "-hover.png")));
            // Pixels that turned green (the rim highlight is strongest at the part's outline, so a wide box is counted).
            int g = 0;
            for (int y = (int)at.y - 240; y < at.y + 240; y += 2)
                for (int x = (int)at.x - 240; x < at.x + 240; x += 2)
                {
                    if (x < 0 || y < 0 || x >= t0.width || y >= t0.height) continue;
                    Color a = t0.GetPixel(x, y), b = t1.GetPixel(x, y);
                    if ((b.g - (b.r + b.b) / 2) - (a.g - (a.r + a.b) / 2) > 0.12f) g++;
                }
            Destroy(t0); Destroy(t1);
            result[0] = g; result[1] = over && hl ? 1 : 0;
            L("BF4 " + tag + " hover on " + p.partInfo.name + " at " + at + ": Mouse.HoveredPart " + hovered + ", MouseOver " + over + ", highlight " + hl
                + ", highlightType " + p.highlightType + ", colour " + p.highlightColor + ", pixels turned green " + result[0]);
            MoveCursor(off);
            for (int i = 0; i < 10; i++) yield return null;
        }

        /// <summary>Opens the pause menu with a real Escape press and clicks the revert option whose text contains `option`.</summary>
        IEnumerator PauseRevert(string option)
        {
            yield return OsKey(KeyCode.Escape);
            yield return Wait(1.5f, "pause menu");
            var revert = FindObjectsOfType<TMPro.TextMeshProUGUI>().FirstOrDefault(t => t.isActiveAndEnabled && t.text != null && t.text.Contains("Revert"));
            L("BF4 pause menu revert entry: " + (revert != null ? revert.text : "none"));
            if (revert == null) yield break;
            yield return OsClick(ScreenCenter((revert.GetComponentInParent<UnityEngine.UI.Button>()?.gameObject) ?? revert.gameObject), false);
            yield return Wait(1.5f, "revert dialog");
            var opt = FindObjectsOfType<TMPro.TextMeshProUGUI>().FirstOrDefault(t => t.isActiveAndEnabled && t.text != null && t.text.Contains(option));
            L("BF4 revert options: " + string.Join(" | ", FindObjectsOfType<TMPro.TextMeshProUGUI>().Where(t => t.isActiveAndEnabled && t.text != null && t.text.Contains("Revert")).Select(t => t.text).ToArray()));
            if (opt == null) yield break;
            yield return OsClick(ScreenCenter((opt.GetComponentInParent<UnityEngine.UI.Button>()?.gameObject) ?? opt.gameObject), false);
        }

        IEnumerator OpenHosted(string tag)
        {
            var port = Port();
            yield return Wait(2, "port refresh");
            Cam(14, 0.3f, 2.2f);
            yield return Wait(2, "flight camera");
            port.DesignCraftHere();
            yield return WaitReady(tag);
        }

        IEnumerator Bugfix4(string yardCraft)
        {
            const string M = "BF4";
            string yardName = Path.GetFileNameWithoutExtension(yardCraft);
            var stockHover = new float[2];
            var hostedHover = new float[2];
            var flightHover = new float[2];

            // ---------------- stock VAB: a craft of the player's, and the hover reference
            Step(M + " stock VAB");
            stockEditorVisit = true;
            EditorDriver.StartEditor(EditorFacility.VAB);
            yield return WaitScene(GameScenes.EDITOR);
            yield return Wait(6, "editor");
            var kspWin = FindWindow(null, "Kerbal Space Program");
            if (kspWin != IntPtr.Zero) { window = kspWin; SetForegroundWindow(kspWin); }
            yield return Wait(1, "focus");
            var gotIt = FindObjectsOfType<TMPro.TextMeshProUGUI>().FirstOrDefault(t => t.isActiveAndEnabled && t.text != null && t.text.Contains("Got it"));
            if (gotIt != null)
            {
                yield return OsClick(ScreenCenter(gotIt.gameObject), false); yield return Wait(2, "dialog");
                if (gotIt != null && gotIt.isActiveAndEnabled) { var btn = gotIt.GetComponentInParent<UnityEngine.UI.Button>(); ClickUi(btn != null ? btn.gameObject : gotIt.gameObject); yield return Wait(2, "dialog"); }
            }
            if (EditorLogic.RootPart == null)
            {
                yield return OsClick(ScreenCenter(FindObjectsOfType<KSP.UI.Screens.EditorPartIcon>().First(i => i.gameObject.activeInHierarchy && !i.isGrey).gameObject), false);
                MoveCursor(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f));
                for (int i = 0; i < 20; i++) yield return null;
                yield return OsClick(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f), false);
                yield return Wait(1, "root placed");
                if (EditorLogic.SelectedPart != null) { yield return OsClick(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f), false); yield return Wait(1, "root placed"); }
            }
            L(M + " stock VAB ship " + EditorShip());
            var cam = EditorLogic.fetch.editorCamera;
            if (EditorLogic.RootPart != null) yield return HoverGreen(w => cam.WorldToScreenPoint(w), EditorLogic.RootPart, "stock", stockHover);
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            stockEditorVisit = false;
            yield return Wait(3, "space center");

            // ---------------- hosted: flicker, hover, save
            Step(M + " hosted");
            yield return LaunchYard(yardCraft);
            var before = StockStatics.Now();
            { var fp = FlightGlobals.ActiveVessel.parts.FirstOrDefault(q => q.partInfo.name.Contains("fuelTank") || q.partInfo.name.Contains("Rockomax")) ?? FlightGlobals.ActiveVessel.rootPart;
              Cam(14, 0.3f, 2.2f); yield return Wait(2, "cam"); yield return HoverGreen(WorldToScreen, fp, "flight", flightHover); }
            L(M + " before hosting: ShipConfig " + Craft(before.shipConfig) + ", ShipType " + before.shipType + ", canRevert " + before.canPost + "/" + before.canPre);
            yield return OpenHosted(M + " open");
            var el = EditorLogic.fetch;
            var s = DesignSession.Instance;
            // Begin is blocked (nothing on the port): real cursor on the button for 90 frames.
            Vector2 launchAt = ScreenCenter(el.launchBtn.gameObject);
            MoveCursor(new Vector2(launchAt.x - 60, launchAt.y - 40));
            for (int i = 0; i < 10; i++) yield return null;
            int flips = 0, interactableFrames = 0; bool? last = null; var colours = new HashSet<string>();
            for (int f = 0; f < 90; f++)
            {
                MoveCursor(launchAt + new Vector2((f % 10) - 5, ((f / 10) % 4) * 3 - 6));
                yield return new WaitForEndOfFrame();
                bool it = el.launchBtn.interactable;
                if (it) interactableFrames++;
                if (last.HasValue && last.Value != it) flips++;
                last = it;
                if (el.launchBtn.targetGraphic != null) colours.Add(el.launchBtn.targetGraphic.canvasRenderer.GetColor().ToString());
                if (f == 45) Shot("bf4-begin-disabled-hover");
                yield return null;
            }
            L(M + " Begin under the cursor: reasons [" + string.Join(" | ", s.BlockReasons.ToArray()) + "], interactable frames " + interactableFrames + ", flips " + flips + ", colours " + string.Join(" ", colours.ToArray()));
            var app = ShipyardApp.Instance;
            if (app != null && !app.IsShowing && app.appLauncherButton != null) { ClickLauncher(app.appLauncherButton); yield return Wait(1.5f, "app"); }
            app?.Refresh();
            Check(!s.CanBegin && interactableFrames == 0 && flips == 0 && colours.Count == 1 && app != null && app.Text.Contains("Attach at least one part"),
                M + " Begin disabled holds still under the real cursor for 90 frames (interactable " + interactableFrames + " frames, " + flips + " flips, " + colours.Count
                + " colour(s)); the reason is in the Shipyard panel");
            MoveCursor(new Vector2(Screen.width * 0.92f, Screen.height * 0.5f));

            var port = Port();
            var made = new List<Part>();
            yield return PickAndAttach("fuelTank", h => StackOn(h, EditorLogic.RootPart, port.DockingNode.referenceNode.id), 0, made);
            var tank = made[0];
            yield return PickAndAttach("probeCoreOcto", h => StackOn(h, tank, "top"), 0, made);
            yield return Wait(1.5f, "check");
            L(M + " Begin after attaching: canBegin " + s.CanBegin + ", interactable " + el.launchBtn.interactable);
            Check(s.CanBegin == el.launchBtn.interactable, M + " Begin enables again when the design is valid (canBegin " + s.CanBegin + ", interactable " + el.launchBtn.interactable + ")");

            yield return HoverGreen(WorldToScreen, tank, "hosted", hostedHover);
            Check(hostedHover[1] == 1 && stockHover[1] == 1 && hostedHover[0] >= 300 && stockHover[0] >= 300 && flightHover[0] >= 300,
                M + " hover: a real cursor on a design part highlights it like the stock VAB (pixels turned green: hosted " + hostedHover[0] + ", stock VAB " + stockHover[0] + ", flight " + flightHover[0] + ")");

            // Save with the stock Save button (real click).
            string craftName = "BF4 Saved Design";
            el.shipNameField.text = craftName;
            string path = Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, "Ships", EditorHost.Facility == EditorFacility.SPH ? "SPH" : "VAB", craftName + ".craft");
            if (File.Exists(path)) File.Delete(path);
            yield return OsClick(ScreenCenter(el.saveBtn.gameObject), false);
            yield return Wait(2, "saved");
            var saved = File.Exists(path) ? ConfigNode.Load(path) : null;
            var partNames = saved != null ? saved.GetNodes("PART").Select(n => { var id = n.GetValue("part"); return id.Substring(0, id.LastIndexOf('_')); }).ToList() : new List<string>();
            L(M + " saved " + path + ": " + (saved != null ? "parts [" + string.Join(", ", partNames.ToArray()) + "] root pos " + saved.GetNodes("PART")[0].GetValue("pos") : "missing"));
            Check(saved != null && partNames.Count == 2 && partNames[0] == "fuelTank" && !partNames.Contains(port.part.partInfo.name),
                M + " Save: the .craft holds only the design, rooted on the part on the port (" + string.Join(", ", partNames.ToArray()) + "; port " + port.part.partInfo.name + ")");
            Shot("bf4-hosted-saved");
            yield return Wait(1, "screenshot");

            EditorHost.Close(M + " close");
            yield return WaitClosed(M + " close");
            yield return Wait(2, "flight");
            var after = StockStatics.Now();
            string diff = after.Diff(before);
            Check(diff == "identical", M + " closing the hosted editor leaves the stock editor and revert statics as before (" + diff + ")");

            // ---------------- Revert to Launch (pause menu, real clicks)
            Step(M + " revert to launch");
            int yardParts = FlightGlobals.ActiveVessel.parts.Count;
            yield return PauseRevert("Launch");
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
            yield return Wait(6, "settle");
            var av = FlightGlobals.ActiveVessel;
            L(M + " after Revert to Launch: '" + av.vesselName + "' " + av.situation + " parts " + av.parts.Count + "; ShipConfig " + Craft(ShipConstruction.ShipConfig));
            Check(av.vesselName == yardName && av.parts.Count == yardParts && av.situation == Vessel.Situations.PRELAUNCH && FlightDriver.CanRevertToPrelaunch == before.canPre,
                M + " Revert to Launch after the hosted editor returns the original craft on the pad ('" + av.vesselName + "', " + av.parts.Count + " parts, " + av.situation + ")");
            Shot("bf4-reverted-launch");
            yield return Wait(1, "screenshot");

            // ---------------- hosted again (SPH style), then Revert to VAB/SPH
            Step(M + " revert to editor");
            foreach (var p in FlightGlobals.ActiveVessel.parts) if (p.Resources.Contains("Ore")) p.Resources["Ore"].amount = p.Resources["Ore"].maxAmount;
            var before2 = StockStatics.Now();
            yield return OpenHosted(M + " reopen");
            yield return PickAndAttach("fuelTank", h => StackOn(h, EditorLogic.RootPart, Port().DockingNode.referenceNode.id), 0, made);
            yield return Wait(1, "attached");
            EditorHost.Close(M + " close 2");
            yield return WaitClosed(M + " close 2");
            yield return Wait(2, "flight");
            string expectShip = Craft(before2.shipConfig);
            EditorFacility expectFacility = before2.shipType == EditorFacility.SPH ? EditorFacility.SPH : EditorFacility.VAB;
            stockEditorVisit = true;
            yield return PauseRevert(expectFacility == EditorFacility.SPH ? "Space" : "Vehicle");
            yield return WaitScene(GameScenes.EDITOR);
            yield return Wait(6, "editor");
            string got = EditorShip();
            L(M + " after Revert to editor: facility " + EditorDriver.editorFacility + " (expected " + expectFacility + "), ship " + got + " (ShipConfig before hosting " + expectShip + ")");
            Check(EditorDriver.editorFacility == expectFacility && EditorLogic.fetch.ship.parts.Count == before2.shipConfig.GetNodes("PART").Length
                && EditorLogic.fetch.ship.parts[0].partInfo.name == RootName(before2.shipConfig),
                M + " Revert to VAB/SPH after the hosted editor opens the original facility with the original craft (" + EditorDriver.editorFacility + ", " + got + ")");
            Shot("bf4-reverted-editor");
            yield return Wait(1, "screenshot");
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            stockEditorVisit = false;
            yield return Wait(3, "space center");

            // ---------------- flight -> Space Center -> SPH after the hosted editor
            Step(M + " space center to SPH");
            yield return LaunchYard(yardCraft);
            var before3 = StockStatics.Now();
            yield return OpenHosted(M + " open 3");
            yield return PickAndAttach("fuelTank", h => StackOn(h, EditorLogic.RootPart, Port().DockingNode.referenceNode.id), 0, made);
            yield return Wait(1, "attached");
            EditorHost.Close(M + " close 3");
            yield return WaitClosed(M + " close 3");
            yield return Wait(2, "flight");
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(3, "space center");
            stockEditorVisit = true;
            EditorDriver.StartEditor(EditorFacility.SPH);
            yield return WaitScene(GameScenes.EDITOR);
            yield return Wait(6, "editor");
            got = EditorShip();
            int expectParts = before3.shipConfig != null ? before3.shipConfig.GetNodes("PART").Length : 0;
            L(M + " SPH after the hosted editor: ship " + got + " (ShipConfig before hosting " + Craft(before3.shipConfig) + ")");
            Check(EditorLogic.fetch.ship.parts.Count == expectParts && (expectParts == 0 || EditorLogic.fetch.ship.parts[0].partInfo.name == RootName(before3.shipConfig)),
                M + " Space Center -> SPH after the hosted editor shows the player's previous craft, not the design (" + got + ", expected " + Craft(before3.shipConfig) + ")");
            Shot("bf4-sph-after-hosted");
            yield return Wait(1, "screenshot");

            // ---------------- the saved design in the stock VAB
            Step(M + " saved craft in the VAB");
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(2, "space center");
            EditorDriver.StartAndLoadVessel(path, EditorFacility.VAB);
            yield return WaitScene(GameScenes.EDITOR);
            yield return Wait(6, "editor");
            var ship = EditorLogic.fetch.ship;
            float minY = ship.parts.Count > 0 ? ship.parts.Min(p => p.transform.position.y) : 0;
            got = EditorShip();
            L(M + " saved design in the VAB: " + got + ", lowest part origin y " + minY.ToString("F2") + ", parts [" + string.Join(", ", ship.parts.Select(p => p.partInfo.name).ToArray()) + "]");
            Check(ship.parts.Count == 2 && ship.parts[0].partInfo.name == "fuelTank" && minY > 0.5f,
                M + " the saved design loads in the stock VAB as just the design, above the floor (" + got + ")");
            Shot("bf4-saved-in-vab");
            yield return Wait(1, "screenshot");
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            stockEditorVisit = false;
            yield return Wait(3, "space center");
            L(M + " results:\n  " + string.Join("\n  ", m4Results.ToArray()));
        }
    }
}
