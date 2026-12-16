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

    }
}
