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

        /// <summary>The ER header colour (its "Design checklist" section title).</summary>
        public const string HeaderColor = "#e6752a";
        public static string Header(string s) => "<color=" + HeaderColor + ">" + s + "</color>";

        public static bool TryGet(out GameObject frame, out GameObject list)
        {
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
            frame = framePrefab; list = listPrefab;
            return frame != null && list != null;
        }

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
