using HarmonyLib;
using KSP.UI;
using KSP.UI.Screens;
using System.Linq;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>
    /// The stock launcher-app panel prefabs (GenericAppFrame + GenericCascadingList) that Engineer's Report and the
    /// Contracts app are built from. Found on whichever stock app is around (Engineer's Report in the hosted editor,
    /// the Contracts app in flight), or among loaded prefab assets, and kept once found.
    /// </summary>
    public static class StockAppUI
    {
        private static GameObject framePrefab, listPrefab;
        /// <summary>Where the prefabs were found (for logs and checks).</summary>
        public static string Source { get; private set; } = "";
        /// <summary>Forget the found prefabs (dev checks of the lookup).</summary>
        public static void Reset() { framePrefab = null; listPrefab = null; Source = ""; }

        /// <summary>The ER header colour (its "Design checklist" section title).</summary>
        public const string HeaderColor = "#e6752a";
        public static string Header(string s) => "<color=" + HeaderColor + ">" + s + "</color>";

        public static bool TryGet(out GameObject frame, out GameObject list)
        {
            // The scene-independent source: KSP's UIAppSpawner holds the app prefabs (Engineer's Report included) in every
            // scene, so this works in a fresh game where no stock app panel has been built yet (e.g. sandbox flight, no Contracts).
            if (framePrefab == null || listPrefab == null)
            {
                foreach (var sp in Resources.FindObjectsOfTypeAll<UIAppSpawner>())
                {
                    if (sp == null || sp.apps == null) continue;
                    foreach (var w in sp.apps)
                    {
                        var erp = w?.prefab != null ? w.prefab.GetComponentInChildren<EngineersReport>(true) : null;
                        if (erp == null) continue;
                        framePrefab = AccessTools.Field(typeof(EngineersReport), "appFramePrefab").GetValue(erp) as GameObject;
                        listPrefab = AccessTools.Field(typeof(EngineersReport), "cascadingListPrefab").GetValue(erp) as GameObject;
                        if (framePrefab != null && listPrefab != null) { Source = "UIAppSpawner/" + w.prefab.name; break; }
                    }
                    if (framePrefab != null && listPrefab != null) break;
                }
            }
            if (framePrefab == null || listPrefab == null)
            {
                var er = Resources.FindObjectsOfTypeAll<EngineersReport>().FirstOrDefault(e => e != null) ?? EngineersReport.Instance;
                if (er != null)
                {
                    framePrefab = AccessTools.Field(typeof(EngineersReport), "appFramePrefab").GetValue(er) as GameObject;
                    listPrefab = AccessTools.Field(typeof(EngineersReport), "cascadingListPrefab").GetValue(er) as GameObject;
                }
            }
            if (framePrefab == null || listPrefab == null)
            {
                var ca = Resources.FindObjectsOfTypeAll<ContractsApp>().FirstOrDefault(c => c != null);
                if (ca != null)
                {
                    framePrefab = (AccessTools.Field(typeof(ContractsApp), "appFramePrefab").GetValue(ca) as Component)?.gameObject;
                    listPrefab = (AccessTools.Field(typeof(ContractsApp), "cascadingListPrefab").GetValue(ca) as Component)?.gameObject;
                }
            }
            if (framePrefab == null)
                framePrefab = Resources.FindObjectsOfTypeAll<GenericAppFrame>().FirstOrDefault(f => !f.gameObject.scene.IsValid())?.gameObject;
            if (listPrefab == null)
                listPrefab = Resources.FindObjectsOfTypeAll<GenericCascadingList>().FirstOrDefault(f => !f.gameObject.scene.IsValid())?.gameObject;
            if (framePrefab != null && listPrefab != null && Source == "") Source = "loaded app/prefab objects";
            frame = framePrefab; list = listPrefab;
            return frame != null && list != null;
        }

        /// <summary>
        /// A stock app panel (the same GenericAppFrame + GenericCascadingList as Engineer's Report) shown in the launcher's app
        /// space where stock app panels open, without any launcher button: GenericAppFrame.Setup needs a button only to anchor
        /// itself, so the frame is set up here the same way with stock's top-right anchor (ApplicationLauncherButton.GetAnchorTopRight).
        /// </summary>
        public static bool CreatePanel(string appName, string title, int width, int height, out GenericAppFrame frame, out GenericCascadingList list)
        {
            frame = null; list = null;
            if (!TryGet(out var framePrefab, out var listPrefab) || ApplicationLauncher.Instance == null) return false;
            frame = Object.Instantiate(framePrefab).GetComponent<GenericAppFrame>();
            frame.name = "AppFrame " + appName;
            if (frame.header != null) frame.header.text = title;
            var rt = (RectTransform)frame.transform;
            rt.sizeDelta = new Vector2(width, height);
            frame.transform.SetParent(ApplicationLauncher.Instance.appSpace, false);
            rt.anchoredPosition = new Vector2(-41f, 0f);
            list = Object.Instantiate(listPrefab).GetComponent<GenericCascadingList>();
            list.Setup(frame.scrollList);
            list.transform.SetParent(ApplicationLauncher.Instance.appSpace, false);
            return true;
        }

        private const string HoverLockId = "KSPShipyard_panel";
        /// <summary>While the pointer is over a panel, clicks don't reach the flight scene (as a stock app's hover lock).</summary>
        public static void HoverLock(GenericAppFrame frame) =>
            frame.AddGlobalInputDelegate(_ => InputLockManager.SetControlLock(ControlTypes.ALLBUTCAMERAS, HoverLockId), _ => HoverUnlock());
        public static void HoverUnlock() => InputLockManager.RemoveControlLock(HoverLockId);

        /// <summary>A left click on a launcher button through stock's click path (exclusive app toggles included).</summary>
        public static void Click(ApplicationLauncherButton b)
        {
            if (b == null || b.toggleButton == null) return;
            var es = UnityEngine.EventSystems.EventSystem.current;
            var ev = new UnityEngine.EventSystems.PointerEventData(es) { button = UnityEngine.EventSystems.PointerEventData.InputButton.Left };
            UnityEngine.EventSystems.ExecuteEvents.Execute(b.toggleButton.gameObject, ev, UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
        }
    }
}
