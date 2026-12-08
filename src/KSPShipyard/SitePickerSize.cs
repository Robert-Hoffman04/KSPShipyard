using HarmonyLib;
using KSP.UI;
using UnityEngine;
using UnityEngine.UI;

namespace KSPShipyard
{
    /// <summary>The editor's launch-site selector (the panel that slides out under the launch button) lists every craft site
    /// too, so it is made 1.5x as wide and tall. Its prefab sizes are fixed: the list box ("Scroll Rect bg", a sliced image),
    /// the scroll bar and the items' widths are grown by the same amounts, and the backing ("LaunchSites/bg", a sliced image
    /// stretched over its parent) follows its parent, so the borders keep their pixel size. The panel grows up and left from
    /// its bottom-right corner (where the tab hangs), so the closed panel stays hidden under the top bar; the open position is
    /// moved down by the added height so the list's top lands where it was.</summary>
    internal static class SitePickerSize
    {
        internal const float Scale = 1.5f;
        internal static float AddWidth;

        internal static void Apply(UILaunchsiteController c)
        {
            var sr = c.launchsiteGrid != null ? c.launchsiteGrid.GetComponentInParent<ScrollRect>() : null;
            var box = sr != null ? sr.transform.parent as RectTransform : null;    // "Scroll Rect bg"
            var sites = box != null ? box.parent as RectTransform : null;           // "LaunchSites" (the backing's parent)
            if (sites == null || c.panel == null) { Debug.LogWarning("[KSPShipyard] launch-site selector: unexpected layout, size kept"); return; }
            // The list box grows by half its size; LaunchSites (the backing's parent) and the panel's slide grow by the same
            // world amount, each converted to its own units (LaunchSites and its parent carry their own scales).
            var bg = sites.Find("bg") as RectTransform;
            var bg0 = new Vector3[4];
            if (bg != null) bg.GetWorldCorners(bg0);
            Vector2 d = box.sizeDelta * (Scale - 1);
            AddWidth = d.x;
            Vector2 w = Vector2.Scale(d, box.lossyScale);
            Vector3 sl = sites.lossyScale, pl = sites.parent.lossyScale;
            box.sizeDelta += d;                                       // anchored at the top-left of LaunchSites
            sites.sizeDelta += new Vector2(w.x / sl.x, w.y / sl.y);
            // Bottom-right corner fixed (pivot at the centre: move by half the growth, in the parent's units).
            sites.anchoredPosition += new Vector2(-w.x / 2 / pl.x, w.y / 2 / pl.y);
            // The backing ("bg", sliced, stretched over LaunchSites) carries its own non-uniform scale, so stretching with its
            // parent does not grow it by the world growth: its corners are set to the stock corners moved out left and up by
            // the growth. Its scale stays, so the sliced border keeps its pixel thickness.
            if (bg != null)
            {
                var tmin = bg0[0] + new Vector3(-w.x, 0, 0);
                var tmax = bg0[2] + new Vector3(0, w.y, 0);
                var cw = new Vector3[4];
                for (int i = 0; i < 40; i++)
                {
                    bg.GetWorldCorners(cw);
                    Vector3 dMin = bg.InverseTransformVector(tmin - cw[0]), dMax = bg.InverseTransformVector(tmax - cw[2]);
                    if (dMin.sqrMagnitude + dMax.sqrMagnitude < 1e-4f) break;
                    bg.offsetMin += (Vector2)dMin;
                    bg.offsetMax += (Vector2)dMax;
                }
            }
            if (sr.verticalScrollbar != null) ((RectTransform)sr.verticalScrollbar.transform).sizeDelta += new Vector2(0, d.y);
            c.positionHovered.y -= w.y / Mathf.Max(1e-6f, c.panel.parent.lossyScale.y);
            foreach (Transform t in c.launchsiteGrid) Widen(t);
            Debug.Log($"[KSPShipyard] launch-site selector enlarged {Scale}x: list {box.sizeDelta}, open position {c.positionHovered} (world growth {w})");
        }

        internal static void Widen(Transform item)
        {
            var le = item.GetComponent<LayoutElement>();
            if (le == null || AddWidth <= 0 || item.GetComponent<SitePickerWidened>() != null) return;
            item.gameObject.AddComponent<SitePickerWidened>();
            le.minWidth += AddWidth;
            le.preferredWidth += AddWidth;
        }
    }

    internal class SitePickerWidened : MonoBehaviour { }

    [HarmonyPatch(typeof(UILaunchsiteController), "Start")]
    internal static class SitePickerSizeStart
    {
        // Before Start: stock Start sets the panel to positionNormal and adds the items (each widened as it is added).
        private static void Prefix(UILaunchsiteController __instance) => SitePickerSize.Apply(__instance);
    }

    [HarmonyPatch(typeof(UILaunchsiteController), "addlaunchPadItem")]
    internal static class SitePickerSizeItem
    {
        private static void Postfix(UILaunchsiteController __instance)
        {
            var g = __instance.launchsiteGrid;
            if (g != null && g.childCount > 0) SitePickerSize.Widen(g.GetChild(g.childCount - 1));
        }
    }
}
