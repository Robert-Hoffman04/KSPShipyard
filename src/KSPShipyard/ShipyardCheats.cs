using HarmonyLib;
using KSP.UI.Screens.DebugToolbar.Screens;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>KSPShipyard's cheat, kept like stock's CheatOptions: a static, not saved, off at every game start.
    /// On: craft-site launches and shipyard jobs need and take no resources or parts, and need no engineers.</summary>
    public static class ShipyardCheats
    {
        public static bool NoBuildingRequirements;
    }

    /// <summary>The cheat's toggle in the debug menu (Alt+F12, Cheats), as stock's InfiniteElectricity toggle.</summary>
    public class NoBuildingRequirementsToggle : DebugScreenToggle
    {
        protected override void SetupValues() => SetToggle(ShipyardCheats.NoBuildingRequirements);
        // The label is localised when shown (the row may be made before the localisation loads), and the toggle follows the value.
        private void OnEnable() { SetToggleText(Loc.T("#KSPShipyard_CheatNoBuildingRequirements")); SetToggle(ShipyardCheats.NoBuildingRequirements); }
        protected override void OnToggleChanged(bool state)
        {
            ShipyardCheats.NoBuildingRequirements = state;
            Debug.Log($"[{Geometry.ShipyardVersion.Name}] cheat 'No building requirements' {(state ? "on" : "off")}");
        }
    }

    /// <summary>Every Cheats screen (the debug toolbar's, built once at startup and kept, and any prefab copy) gets a copy of
    /// stock's "Infinite Electricity" row right after it, driving <see cref="ShipyardCheats.NoBuildingRequirements"/>.
    /// Checked at startup and on every scene load.</summary>
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    internal class CheatToggleInserter : MonoBehaviour
    {
        private void Awake()
        {
            DontDestroyOnLoad(this);
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += (s, m) => InsertAll();
        }
        private void Start() => InsertAll();

        internal static void InsertAll()
        {
            foreach (var src in Resources.FindObjectsOfTypeAll<KSP.UI.Screens.DebugToolbar.Screens.Cheats.InfiniteElectricity>())
                if (src != null) Insert(src);
        }

        internal static void Insert(KSP.UI.Screens.DebugToolbar.Screens.Cheats.InfiniteElectricity src)
        {
            var go = src.gameObject;
            var parent = go.transform.parent;
            // Only live screens: a prefab asset can't take new children at runtime.
            if (!go.scene.IsValid()) return;
            if (parent == null || parent.GetComponentInChildren<NoBuildingRequirementsToggle>(true) != null) return;
            bool active = go.activeSelf;
            // Copied inactive so the copy's stock component never wakes (it would hook Infinite Electricity to the new toggle).
            go.SetActive(false);
            var copy = Object.Instantiate(go, parent, false);
            go.SetActive(active);
            copy.name = "NoBuildingRequirements";
            copy.transform.SetSiblingIndex(go.transform.GetSiblingIndex() + 1);
            var old = copy.GetComponent<KSP.UI.Screens.DebugToolbar.Screens.Cheats.InfiniteElectricity>();
            var t = copy.AddComponent<NoBuildingRequirementsToggle>();
            t.toggle = old.toggle;
            t.toggleText = old.toggleText;
            t.text = Loc.T("#KSPShipyard_CheatNoBuildingRequirements");
            t.initiallyOn = false;
            Object.DestroyImmediate(old);
            copy.SetActive(active);
            var srt = go.transform as RectTransform;
            string layout = parent.GetComponent<UnityEngine.UI.LayoutGroup>() is UnityEngine.UI.LayoutGroup lg ? lg.GetType().Name : "none";
            Debug.Log($"[{Geometry.ShipyardVersion.Name}] cheats screen: 'No building requirements' toggle added after Infinite Electricity (under '{parent.name}' active {parent.gameObject.activeInHierarchy}, layout {layout}, "
                + $"row {(srt != null ? srt.anchoredPosition + " size " + srt.rect.size : "-")}, sibling {copy.transform.GetSiblingIndex()}/{parent.childCount}, scene '{go.scene.name}')");
        }
    }

    /// <summary>A Cheats screen made later (the debug window builds its screens when opened) gets the row as its Infinite
    /// Electricity toggle wakes.</summary>
    [HarmonyPatch(typeof(DebugScreenToggle), "Awake")]
    internal static class DebugScreenToggleAwake
    {
        private static void Postfix(DebugScreenToggle __instance)
        {
            if (__instance is KSP.UI.Screens.DebugToolbar.Screens.Cheats.InfiniteElectricity ie) CheatToggleInserter.Insert(ie);
        }
    }
}
