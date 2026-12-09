using System.Collections;
using System.IO;
using System.Linq;
using KSP.UI;
using KSP.UI.Screens;
using KSPShipyard;
using UnityEngine;

// Flag "shipyard-dev-sites" (PLAN §16): a copy of saves/ManualTest (never the original). Each of the user's two craft (the
// space dock and the Minimus launch pad) is loaded in flight so its site records validity; a Construction Flag is placed as a
// craft's root in the VAB with real clicks and launched with a real click on Launch, then set to SPH. In the VAB and SPH the
// stock launch-site list is opened with the real mouse and each craft site chosen with a real click; screenshots.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        const string StSave = "shipyard-dev-sites";

        IEnumerator StWaitScene(GameScenes s, string tag)
        {
            float t = Time.realtimeSinceStartup;
            while (HighLogic.LoadedScene != s && Time.realtimeSinceStartup - t < 90) yield return new WaitForSeconds(0.5f);
            aiTimedOut = HighLogic.LoadedScene != s;
            Check(!aiTimedOut, "ST: scene " + s + " (" + tag + ")");
        }

        IEnumerator StVisit(string vesselName, string tag)
        {
            var fs = HighLogic.CurrentGame.flightState;
            int idx = fs.protoVessels.FindIndex(p => p.vesselName == vesselName);
            Check(idx >= 0, "ST: vessel '" + vesselName + "' in the save");
            if (idx < 0) yield break;
            GamePersistence.SaveGame("persistent", StSave, SaveMode.OVERWRITE);
            FlightDriver.StartAndFocusVessel("persistent", idx);
            yield return StWaitScene(GameScenes.FLIGHT, tag);
            if (aiTimedOut) yield break;
            ModuleConstructionSite site = null;
            for (float t = Time.realtimeSinceStartup; Time.realtimeSinceStartup - t < 20; )
            {
                yield return new WaitForSeconds(1);
                var v = FlightGlobals.ActiveVessel;
                site = v != null ? v.FindPartModulesImplementing<ModuleConstructionSite>().FirstOrDefault() : null;
                if (site != null && site.siteValid) break;
            }
            Check(site != null && site.siteValid, "ST: " + vesselName + " site valid in flight (" + (site != null ? site.siteState : "no site module") + ")");
            Shot("st-flight-" + tag);
            yield return Wait(1, "shot");
        }

        IEnumerator StToKsc()
        {
            GamePersistence.SaveGame("persistent", StSave, SaveMode.OVERWRITE);
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return StWaitScene(GameScenes.SPACECENTER, "ksc");
            yield return Wait(5, "ksc settles");
        }

        void StClickDiag(string M, Vector2 at)
        {
            var es = UnityEngine.EventSystems.EventSystem.current;
            var hits = new System.Collections.Generic.List<UnityEngine.EventSystems.RaycastResult>();
            if (es != null) es.RaycastAll(new UnityEngine.EventSystems.PointerEventData(es) { position = at }, hits);
            L(M + ": miss diag: pointer over UI " + (es != null && es.IsPointerOverGameObject()) + ", UI hits [" + string.Join(", ", hits.Select(h => h.gameObject.name + "@" + h.gameObject.transform.root.name).ToArray())
                + "], scene " + HighLogic.LoadedScene + ", loadingScreen " + (LoadingScreen.Instance != null && LoadingScreen.Instance.isActiveAndEnabled) + ", timeScale " + Time.timeScale + ", ShipConfig " + (ShipConstruction.ShipConfig != null) + ", CanGoInVAB " + HighLogic.CurrentGame.Parameters.SpaceCenter.CanGoInVAB);
        }

        IEnumerator StOpen(SpaceCenterBuilding b, string M)
        {
            yield return AiCloseDialogs(M);
            bool ok = b != null && BuildingPoint(b, out var at, out var how);
            Check(ok, M + ": a screen point on the building");
            if (!ok) { aiTimedOut = true; yield break; }
            // Retry: a click can land while the KSC camera still moves or a dialog fades (seen before the flag site).
            for (int tries = 0; tries < 6 && HighLogic.LoadedScene == GameScenes.SPACECENTER; tries++)
            {
                yield return AiCloseDialogs(M);
                if (!BuildingPoint(b, out at, out how)) { yield return Wait(1, "building point"); continue; }
                yield return OsClick(at, false);
                yield return Wait(1, "hover");
                if (HighLogic.LoadedScene == GameScenes.SPACECENTER) yield return OsClick(at, false);
                for (float tw = Time.realtimeSinceStartup; HighLogic.LoadedScene == GameScenes.SPACECENTER && Time.realtimeSinceStartup - tw < 4;) yield return null;
                if (HighLogic.LoadedScene == GameScenes.SPACECENTER) { L(M + ": building click " + (tries + 1) + " at " + at + " (" + how + ") did not open the editor, retrying; input locks " + InputLockManager.PrintLockStack()); StClickDiag(M, at); if (tries == 0) { Shot("st-click-miss"); yield return Wait(1, "shot"); } }
            }
            ImmersiveEditor.Enabled = true;
            yield return StWaitScene(GameScenes.EDITOR, M);
            if (aiTimedOut) yield break;
            float t0 = Time.realtimeSinceStartup;
            while ((ImmersiveEditor.HoldingLoadingScreen || !ImmersiveEditor.Active) && Time.realtimeSinceStartup - t0 < 30) yield return null;
            yield return Wait(4, "terrain");
            yield return AiCloseDialogs(M);
        }

        /// <summary>Hovers the launch-site panel with the real mouse so it slides out; returns its items.</summary>
        IEnumerator StShowList(string M, string shot)
        {
            var c = Resources.FindObjectsOfTypeAll<UILaunchsiteController>().FirstOrDefault(x => x.gameObject.scene.IsValid());
            Check(c != null, M + ": launch-site panel exists");
            if (c == null) yield break;
            yield return StSlideOut(c, M);
            yield return null;
            Shot(shot);
            yield return Wait(1, "shot");
        }

        /// <summary>The stock launch-site tab (UILaunchsiteController.launchSitesSelectable) mostly sits above the screen's top
        /// edge; its visible sliver is found by UI raycasts (the topmost hit must be the tab) and hovered with the real mouse,
        /// as a player does. Waits until the panel has slid to its hovered position.</summary>
        IEnumerator StSlideOut(UILaunchsiteController c, string M)
        {
            var sel = (Component)typeof(UILaunchsiteController).GetField("launchSitesSelectable", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(c);
            var rt = (RectTransform)sel.transform;
            var canvas = sel.GetComponentInParent<Canvas>();
            var cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            var w = new Vector3[4]; rt.GetWorldCorners(w);
            Vector2 a = RectTransformUtility.WorldToScreenPoint(cam, w[0]), b = RectTransformUtility.WorldToScreenPoint(cam, w[2]);
            L(M + ": launch-site tab screen rect " + a + " - " + b + " (screen " + Screen.width + "x" + Screen.height + "), panel at " + c.panel.anchoredPosition + " normal " + c.positionNormal + " hovered " + c.positionHovered);
            Vector2 at = Vector2.zero; bool found = false;
            var es = UnityEngine.EventSystems.EventSystem.current;
            var hits = new System.Collections.Generic.List<UnityEngine.EventSystems.RaycastResult>();
            for (float t0 = Time.realtimeSinceStartup; !found && Time.realtimeSinceStartup - t0 < 15;)
            {
                for (float y = Mathf.Min(b.y, Screen.height - 2); !found && y >= Mathf.Max(a.y, 0); y -= 3)
                    for (float x = a.x + 2; !found && x <= b.x - 2; x += 4)
                    {
                        hits.Clear();
                        es.RaycastAll(new UnityEngine.EventSystems.PointerEventData(es) { position = new Vector2(x, y) }, hits);
                        if (hits.Count > 0 && hits[0].gameObject.transform.IsChildOf(sel.transform)) { at = new Vector2(x, y); found = true; }
                    }
                if (found) break;
                hits.Clear();
                es.RaycastAll(new UnityEngine.EventSystems.PointerEventData(es) { position = new Vector2((a.x + b.x) / 2, Screen.height - 5) }, hits);
                L(M + ": no tab hit yet; topmost there: " + (hits.Count > 0 ? hits[0].gameObject.name + " (" + hits[0].gameObject.transform.parent?.name + ")" : "nothing") + "; locks: " + InputLockManager.PrintLockStack().Replace("\n", " | "));
                yield return new WaitForSeconds(1);
            }
            Check(found, M + ": a visible point on the launch-site tab (" + at + ")");
            if (!found) yield break;
            // The panel slides only on a real hover enter: retry (cursor off and back on, a little lower each time) if it stays put.
            for (int tr = 0; tr < 4 && (c.panel.anchoredPosition - c.positionHovered).sqrMagnitude > 1; tr++)
            {
                if (tr > 0) { L(M + ": launch-site panel did not slide; hover retry " + tr); MoveCursor(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f)); yield return new WaitForSeconds(0.5f); }
                MoveCursor(at + new Vector2(0, -6 * tr));
                for (float t = Time.realtimeSinceStartup; (c.panel.anchoredPosition - c.positionHovered).sqrMagnitude > 1 && Time.realtimeSinceStartup - t < 4;) yield return null;
            }
            Check((c.panel.anchoredPosition - c.positionHovered).sqrMagnitude <= 1, M + ": launch-site panel slid out under the real mouse (at " + c.panel.anchoredPosition + ")");
            yield return Wait(1, "panel open");
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "mouse_event")] static extern void MouseWheel(uint flags, int dx, int dy, int data, System.UIntPtr extra);

        /// <summary>Scrolls the launch-site list with the real mouse wheel over it until the toggle is the topmost UI hit at its
        /// centre (in view, not clipped by the list's viewport).</summary>
        IEnumerator StScrollTo(UILaunchsiteController c, GameObject tog, string M)
        {
            var es = UnityEngine.EventSystems.EventSystem.current;
            var hits = new System.Collections.Generic.List<UnityEngine.EventSystems.RaycastResult>();
            var over = ScreenCenter(c.launchsiteGrid.parent.gameObject);
            for (int i = 0; i < 60; i++)
            {
                var p = ScreenCenter(tog);
                hits.Clear();
                es.RaycastAll(new UnityEngine.EventSystems.PointerEventData(es) { position = p }, hits);
                if (p.y < Screen.height && hits.Count > 0 && hits[0].gameObject.transform.IsChildOf(tog.transform.parent)) { L(M + ": list entry in view at " + p + " after " + i + " wheel step(s)"); yield break; }
                MoveCursor(new Vector2(over.x, Mathf.Min(over.y, Screen.height - 60)));
                yield return null;
                MouseWheel(0x0800, 0, 0, -120, System.UIntPtr.Zero);   // one wheel notch down
                yield return new WaitForSeconds(0.2f);
            }
            Check(false, M + ": list entry scrolled into view");
        }

        IEnumerator StPick(string M, string siteName, string shot)
        {
            var c = Resources.FindObjectsOfTypeAll<UILaunchsiteController>().FirstOrDefault(x => x.gameObject.scene.IsValid());
            yield return StSlideOut(c, M);
            var itemType = typeof(EditorLogic).Assembly.GetType("KSP.UI.Screens.EditorLaunchPadItem");
            Component item = null;
            foreach (Component x in c.GetComponentsInChildren(itemType, true))
            {
                string n = (string)itemType.GetField("siteName").GetValue(x);
                L(M + ": list item '" + n + "' text '" + ((TMPro.TextMeshProUGUI)itemType.GetField("textName").GetValue(x)).text + "'");
                if (n == siteName) item = x;
            }
            Check(item != null, M + ": '" + siteName + "' in the launch-site list");
            if (item == null) { Shot(shot + "-missing"); yield break; }
            var tog = (UnityEngine.UI.Toggle)itemType.GetField("toggleSetDefault").GetValue(item);
            yield return StScrollTo(c, tog.gameObject, M);
            Shot(shot + "-list");
            yield return null;
            yield return OsClick(ScreenCenter(tog.gameObject), false);
            float t0 = Time.realtimeSinceStartup;
            while (ImmersiveEditor.SiteName != siteName && Time.realtimeSinceStartup - t0 < 10) yield return null;
            while (ImmersiveEditor.HoldingLoadingScreen && Time.realtimeSinceStartup - t0 < 30) yield return null;
            Check(ImmersiveEditor.SiteName == siteName, M + ": the world moved to '" + siteName + "' (now '" + ImmersiveEditor.SiteName + "')");
            MoveCursor(new Vector2(Screen.width * 0.6f, Screen.height * 0.5f));
            yield return Wait(5, "terrain builds");
            Shot(shot);
            yield return Wait(1, "shot");
        }

        IEnumerator StPlaceRoot(string M, string partName)
        {
            var info = PartLoader.getPartInfoByName(partName);
            Check(info != null, M + ": part " + partName + " exists");
            if (info == null) yield break;
            EditorPartIcon icon = null;
            for (float ti = Time.realtimeSinceStartup; icon == null && Time.realtimeSinceStartup - ti < 10;)
            {
                icon = EditorPartList.Instance != null ? EditorPartList.Instance.GetComponentsInChildren<EditorPartIcon>().FirstOrDefault(i => i.partInfo == info && i.gameObject.activeInHierarchy) : null;
                yield return null;
            }
            if (icon == null) { L(M + ": no visible icon for " + partName + "; held with SpawnPart, dropped with a real click"); EditorLogic.fetch.SpawnPart(info); }
            else yield return OsClick(ScreenCenter(icon.gameObject), false);
            MoveCursor(new Vector2(Screen.width * 0.55f, Screen.height * 0.5f));
            yield return Wait(1, "held");
            if (EditorLogic.SelectedPart != null) yield return OsClick(new Vector2(Screen.width * 0.55f, Screen.height * 0.5f), false);
            yield return Wait(1, "placed");
            Check(EditorLogic.RootPart != null && EditorLogic.RootPart.partInfo == info, M + ": " + partName + " placed as root");
        }

        IEnumerator Sites()
        {
            const string M = "ST";
            yield return new WaitForSeconds(5);
            string root = KSPUtil.ApplicationRootPath, src = Path.Combine(root, "saves/ManualTest"), dst = Path.Combine(root, "saves/" + StSave);
            if (Directory.Exists(dst)) Directory.Delete(dst, true);
            foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories)) { var d = Path.Combine(dst, f.Substring(src.Length + 1)); Directory.CreateDirectory(Path.GetDirectoryName(d)); File.Copy(f, d); }
            var g = GamePersistence.LoadGame("persistent", StSave, true, false);
            HighLogic.SaveFolder = StSave;
            HighLogic.CurrentGame = g;
            g.Start();
            yield return StWaitScene(GameScenes.SPACECENTER, "start");
            if (aiTimedOut) yield break;
            ImmersiveEditor.Enabled = true;
            stockEditorVisit = true;
            yield return Wait(3, "ksc");

            Step(M + " visit craft");
            yield return StVisit("Kerbin Ship Yard - Alpha", "dock");
            if (aiTimedOut) yield break;
            yield return StToKsc();
            yield return StVisit("Minimus Launch Pad - Alpha", "pad");
            if (aiTimedOut) yield break;
            yield return StToKsc();

            Step(M + " place flag");
            yield return StOpen(Object.FindObjectOfType<VehicleAssemblyBuilding>(), M + " VAB (flag)");
            if (aiTimedOut) yield break;
            yield return StPlaceRoot(M, "KSPShipyard.ConstructionFlag");
            Shot("st-vab-flag-placed");
            yield return Wait(1, "shot");
            yield return OsClick(ScreenCenter(EditorLogic.fetch.launchBtn.gameObject), false);
            for (float t = Time.realtimeSinceStartup; HighLogic.LoadedScene == GameScenes.EDITOR && Time.realtimeSinceStartup - t < 10;)
            {
                yield return Wait(1, "launch");
                yield return AiCloseDialogs(M + " launch");
            }
            yield return StWaitScene(GameScenes.FLIGHT, "flag launch");
            if (aiTimedOut) yield break;
            yield return Wait(8, "flag settles");
            var flag = FlightGlobals.ActiveVessel?.FindPartModulesImplementing<ModuleConstructionSite>().FirstOrDefault();
            Check(flag != null, M + ": flag vessel in flight");
            if (flag != null)
            {
                // The Editor setting through its part-menu field (as the PAW's chooser sets it).
                flag.siteEditor = "SPH";
                FlightGlobals.ActiveVessel.vesselName = "Flag Site";
                flag.Check();
                yield return Wait(2, "arrow");
                Check(flag.siteValid, M + ": flag site valid (" + flag.siteState + ")");
                var arrow = flag.part.transform.Find("KSPShipyard site forward arrow");
                Check(arrow != null, M + ": SPH forward arrow on the flag");
                FlightCamera.fetch.SetDistance(12);
                yield return Wait(2, "camera");
                Shot("st-flight-flag-sph");
                yield return Wait(1, "shot");
            }
            yield return StToKsc();

            var sites = CraftSites.All();
            foreach (var s in sites) L(M + ": saved site '" + s.Name + "' '" + s.Display + "' " + s.Editor);
            var dock = sites.FirstOrDefault(s => s.Display.StartsWith("Kerbin Ship Yard"));
            var pad = sites.FirstOrDefault(s => s.Display.StartsWith("Minimus Launch Pad"));
            var fl = sites.FirstOrDefault(s => s.Display.StartsWith("Flag Site"));
            Check(dock != null && pad != null && fl != null, M + ": three valid sites saved (dock " + (dock != null) + ", pad " + (pad != null) + ", flag " + (fl != null) + ")");

            Step(M + " VAB list");
            yield return StOpen(Object.FindObjectOfType<VehicleAssemblyBuilding>(), M + " VAB");
            if (aiTimedOut) yield break;
            yield return StShowList(M, "st-vab-list");
            if (dock != null) yield return StPick(M, dock.Name, "st-vab-dock");
            if (pad != null) yield return StPick(M, pad.Name, "st-vab-pad");
            yield return OsClick(ScreenCenter(EditorLogic.fetch.exitBtn.gameObject), false);
            yield return Wait(2, "exit");
            yield return AiCloseDialogs(M + " exit");
            yield return StWaitScene(GameScenes.SPACECENTER, "exit vab");
            if (aiTimedOut) yield break;
            yield return Wait(4, "ksc");

            Step(M + " SPH list");
            yield return StOpen(Object.FindObjectOfType<SpacePlaneHangarBuilding>(), M + " SPH");
            if (aiTimedOut) yield break;
            // Stock hides the launch-site tab while the editor is empty (rootPartMode: Launch disabled, top bar dimmed), as
            // the VAB pass had a craft loaded; a part is placed first, as a player must.
            yield return StPlaceRoot(M, "Mark1Cockpit");
            yield return Wait(2, "cockpit");
            yield return StShowList(M, "st-sph-list");
            if (fl != null)
            {
                yield return StPick(M, fl.Name, "st-sph-flag");
                Shot("st-sph-flag-cockpit");
                yield return Wait(1, "shot");
            }
        }

        // Flag "shipyard-dev-sites-fresh": a fresh copy of saves/ManualTest opened straight into the VAB (no flight visit, empty
        // editor); the launch-site tab is hovered with the real mouse and both craft must be listed.
        IEnumerator SitesFresh()
        {
            const string M = "SF";
            yield return new WaitForSeconds(5);
            string root = KSPUtil.ApplicationRootPath, src = Path.Combine(root, "saves/ManualTest"), dst = Path.Combine(root, "saves/" + StSave);
            if (Directory.Exists(dst)) Directory.Delete(dst, true);
            foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories)) { var d = Path.Combine(dst, f.Substring(src.Length + 1)); Directory.CreateDirectory(Path.GetDirectoryName(d)); File.Copy(f, d); }
            var g = GamePersistence.LoadGame("persistent", StSave, true, false);
            HighLogic.SaveFolder = StSave;
            HighLogic.CurrentGame = g;
            g.Start();
            yield return StWaitScene(GameScenes.SPACECENTER, "start");
            if (aiTimedOut) yield break;
            ImmersiveEditor.Enabled = true;
            stockEditorVisit = true;
            yield return Wait(3, "ksc");
            Step(M + " VAB empty");
            yield return StOpen(Object.FindObjectOfType<VehicleAssemblyBuilding>(), M + " VAB");
            if (aiTimedOut) yield break;
            Check(EditorLogic.RootPart == null, M + ": editor empty");
            yield return StShowList(M, "sf-vab-empty-list");
            var c = Resources.FindObjectsOfTypeAll<UILaunchsiteController>().FirstOrDefault(x => x.gameObject.scene.IsValid());
            var itemType = typeof(EditorLogic).Assembly.GetType("KSP.UI.Screens.EditorLaunchPadItem");
            bool dock = false, pad = false;
            GameObject dockTog = null;
            if (c != null)
                foreach (Component x in c.GetComponentsInChildren(itemType, true))
                {
                    string t = ((TMPro.TextMeshProUGUI)itemType.GetField("textName").GetValue(x)).text;
                    L(M + ": list item '" + itemType.GetField("siteName").GetValue(x) + "' text '" + t + "'");
                    dock |= t.StartsWith("Kerbin Ship Yard"); pad |= t.StartsWith("Minimus Launch Pad");
                    if (t.StartsWith("Kerbin Ship Yard")) dockTog = ((UnityEngine.UI.Toggle)itemType.GetField("toggleSetDefault").GetValue(x)).gameObject;
                }
            Check(dock && pad, M + ": both craft listed (dock " + dock + ", pad " + pad + ")");
            if (dockTog != null)
            {
                // The last entry scrolled into view with the real wheel: the pad entry sits just above it.
                yield return StScrollTo(c, dockTog, M);
                yield return Wait(1, "scroll");
                Shot("sf-vab-both-listed");
                yield return Wait(1, "shot");
            }
            var sites = CraftSites.All();
            var pd = sites.FirstOrDefault(s => s.Display.StartsWith("Minimus Launch Pad"));
            if (pd != null) yield return StPick(M, pd.Name, "sf-vab-pad");
        }
    }
}
