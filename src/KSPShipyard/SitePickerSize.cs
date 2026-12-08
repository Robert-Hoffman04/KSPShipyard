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
        internal const float ScaleX = 1.5f, ScaleY = 3f;   // list box 224x121 -> 336x364
        internal const float ItemHeight = 46, NameSize = 13.5f;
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
            Vector2 d = Vector2.Scale(box.sizeDelta, new Vector2(ScaleX - 1, ScaleY - 1));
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
            ClipToBacking(sr);
            foreach (Transform t in c.launchsiteGrid) Widen(t);
            Debug.Log($"[KSPShipyard] launch-site selector enlarged: list {box.sizeDelta}, open position {c.positionHovered} (world growth {w})");
        }

        /// <summary>The list's mask (its viewport) covers the list box up to its edges, and the backing's frame is drawn over the
        /// box's bottom and top 8 px, so partly scrolled entries were drawn over the frame. The ScrollRect drives its viewport's
        /// size (scroll bar auto-hide), so the Scroll Rect itself is inset top and bottom (list box units, as measured in the
        /// stock layout: the viewport ended 4 px above the box's bottom, the frame 9 px above it).</summary>
        internal const float ClipInset = 7;

        internal static void ClipToBacking(ScrollRect sr)
        {
            var sx = (RectTransform)sr.transform;
            sx.offsetMin += new Vector2(0, ClipInset);
            sx.offsetMax -= new Vector2(0, ClipInset);
            if (sr.verticalScrollbar != null) ((RectTransform)sr.verticalScrollbar.transform).sizeDelta -= new Vector2(0, 2 * ClipInset);
        }

        internal static void Widen(Transform item)
        {
            var le = item.GetComponent<LayoutElement>();
            if (le == null || AddWidth <= 0 || item.GetComponent<SitePickerWidened>() != null) return;
            item.gameObject.AddComponent<SitePickerWidened>();
            le.minWidth += AddWidth;
            le.preferredWidth += AddWidth;
            le.minHeight = le.preferredHeight = ItemHeight;
            var pad = item.GetComponent("EditorLaunchPadItem");
            var tx = pad != null ? Traverse.Create(pad).Field("textName").GetValue<TMPro.TextMeshProUGUI>() : null;
            if (tx != null) { tx.alignment = TMPro.TextAlignmentOptions.MidlineLeft; tx.fontSize = NameSize; }
            foreach (var im in item.GetComponentsInChildren<Image>(true)) im.preserveAspect = true;   // the pad button stretches to the row height
        }
    }

    /// <summary>The second line of a launch-site entry: where the site is.</summary>
    internal static class SiteSubtitle
    {
        private static string BodyName(CelestialBody b) => b.displayName.LocalizeRemoveGender();

        private static readonly string[] kscMini = { "KSC", "LaunchPad", "Runway", "VAB", "SPH", "Administration", "AstronautComplex", "Crawlerway",
            "FlagPole", "MissionControl", "R&D", "TrackingStation", "KSC Ground" };

        private static string Ksc(CelestialBody b) => "Kerbal Space Center, " + BodyName(b);

        private static string Ground(CelestialBody b, double lat, double lon, string site)
        {
            string biome = null;
            try { biome = ScienceUtil.GetExperimentBiome(b, lat, lon); } catch { }
            if (string.IsNullOrEmpty(biome)) return BodyName(b);
            foreach (var m in kscMini) if (biome.StartsWith(m, System.StringComparison.OrdinalIgnoreCase)) return Ksc(b);
            string shown = ScienceUtil.GetBiomedisplayName(b, biome);
            // A biome that repeats the site's name says nothing more: the body alone.
            if (site != null && (site.IndexOf(shown, System.StringComparison.OrdinalIgnoreCase) >= 0 || shown.IndexOf(site, System.StringComparison.OrdinalIgnoreCase) >= 0)) return BodyName(b);
            return shown + ", " + BodyName(b);
        }

        internal static string For(string name)
        {
            try
            {
                if (CraftSites.IsSite(name))
                {
                    var pv = CraftSites.Find(name)?.Vessel;
                    if (pv == null || pv.orbitSnapShot == null) return null;
                    var b = FlightGlobals.Bodies[pv.orbitSnapShot.ReferenceBodyIndex];
                    switch (pv.situation)
                    {
                        case Vessel.Situations.LANDED: case Vessel.Situations.SPLASHED: case Vessel.Situations.PRELAUNCH:
                            return Ground(b, pv.latitude, pv.longitude, pv.vesselName);
                        default:
                            double alt = pv.altitude;
                            if (pv.situation == Vessel.Situations.ORBITING || pv.situation == Vessel.Situations.ESCAPING || pv.situation == Vessel.Situations.SUB_ORBITAL)
                                alt = pv.orbitSnapShot.Load().getRelativePositionAtUT(Planetarium.GetUniversalTime()).magnitude - b.Radius;
                            return (alt < b.scienceValues.spaceAltitudeThreshold ? "Low " : "High ") + BodyName(b) + " Orbit";
                    }
                }
                var fac = PSystemSetup.Instance.GetSpaceCenterFacility(name);
                if (fac != null) return fac.hostBody != null ? Ksc(fac.hostBody) : null;   // the KSC's LaunchPad and Runway
                var ls = PSystemSetup.Instance.GetLaunchSite(name);
                if (ls != null) return SpawnLs(ls.Body, ls.spawnPoints?.Length > 0 ? ls.spawnPoints[0] : null, KSP.Localization.Localizer.Format(ls.launchSiteName));
            }
            catch (System.Exception e) { Debug.LogWarning("[KSPShipyard] launch-site subtitle for " + name + ": " + e.Message); }
            return null;
        }

        private static string SpawnLs(CelestialBody b, LaunchSite.SpawnPoint sp, string site)
        {
            if (b == null) return null;
            if (sp == null) return BodyName(b);
            if (!sp.latlonaltSet) { var t = sp.GetSpawnPointTransform(); if (t == null) return BodyName(b); return Ground(b, b.GetLatitude(t.position), b.GetLongitude(t.position), site); }
            return Ground(b, sp.latitude, sp.longitude, site);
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
            if (g == null || g.childCount == 0) return;
            var item = g.GetChild(g.childCount - 1);
            SitePickerSize.Widen(item);
            var pad = item.GetComponent("EditorLaunchPadItem");
            if (pad == null) return;
            var tx = Traverse.Create(pad).Field("textName").GetValue<TMPro.TextMeshProUGUI>();
            string sub = SiteSubtitle.For(Traverse.Create(pad).Field("siteName").GetValue<string>());
            if (tx != null && !string.IsNullOrEmpty(sub)) tx.text = KSP.Localization.Localizer.Format(tx.text) + "\n<size=78%>" + sub + "</size>";
            // Long names wrap: the row grows to fit its lines (name column: row width less the dot, pad button and padding).
            var le = item.GetComponent<LayoutElement>();
            if (tx != null && le != null)
            {
                float h = tx.GetPreferredValues(tx.text, le.preferredWidth - 30 - 25 - 7, 0).y + 10;
                le.minHeight = le.preferredHeight = Mathf.Max(SitePickerSize.ItemHeight, h);
            }
        }
    }
}
