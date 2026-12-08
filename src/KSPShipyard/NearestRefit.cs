using System.Collections;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using KSP.UI;
using KSP.UI.Screens;
using KSP.UI.TooltipTypes;
using KSPShipyard.Geometry;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KSPShipyard
{
    /// <summary>
    /// PLAN §18: "Refit at nearest pad" in the flight altimeter's hover menu (AltimeterSliderButtons, beside Space Center and
    /// Recover). Offered while a stock launch site or a §16 craft site is within nearestPadRange of the active vessel (world
    /// positions: landed or in orbit, site vessel loaded or not). Clicking saves the flight as Space Center does and opens the
    /// pad's editor; there the vessel is loaded through SiteRefit (§17). The vessel stays where it is until the refit launches.
    /// </summary>
    public static class NearestRefit
    {
        internal sealed class Target { public string Site, Display; public EditorFacility Facility; public double Distance; }

        /// <summary>Set on click, consumed by the editor once it is up.</summary>
        internal static Target Pending;
        internal static uint PendingPid;

        internal static void Log(string s) => Debug.Log($"[{ShipyardVersion.Name}] nearest refit: {s}");

        internal static Target Find(Vessel v)
        {
            if (v == null || v.isEVA) return null;
            double range = ShipyardConfig.Settings.NearestPadRange;
            Vector3d here = v.GetWorldPos3D();
            Target best = null;
            void Consider(string site, string display, EditorFacility f, Vector3d at)
            {
                double d = (at - here).magnitude;
                if (d <= range && (best == null || d < best.Distance)) best = new Target { Site = site, Display = display, Facility = f, Distance = d };
            }
            var sites = PSystemSetup.Instance != null ? PSystemSetup.Instance.LaunchSites : null;
            if (sites != null)
                foreach (var ls in sites)
                {
                    if (ls?.Body != v.mainBody || ls.spawnPoints == null || ls.spawnPoints.Length == 0) continue;
                    ls.spawnPoints[0].GetSpawnPointLatLonAlt(out double lat, out double lon, out double alt);
                    Consider(ls.name, ls.launchSiteName, ls.editorFacility == EditorFacility.SPH ? EditorFacility.SPH : EditorFacility.VAB,
                        v.mainBody.GetWorldSurfacePosition(lat, lon, alt));
                }
            var ksc = PSystemSetup.Instance != null ? PSystemSetup.Instance.SpaceCenterFacilityLaunchSites : null;
            if (ksc != null)
                foreach (var f in ksc)
                {
                    if (f?.hostBody != v.mainBody || f.spawnPoints == null || f.spawnPoints.Length == 0) continue;
                    f.spawnPoints[0].GetSpawnPointLatLonAlt(out double lat, out double lon, out double alt);
                    Consider(f.facilityName, f.facilityName, f.editorFacility == EditorFacility.SPH ? EditorFacility.SPH : EditorFacility.VAB,
                        v.mainBody.GetWorldSurfacePosition(lat, lon, alt));
                }
            foreach (var s in CraftSites.All())
            {
                if (s.Vessel.persistentId == v.persistentId) continue; // its own site: the vessel can't be refitted onto itself
                var sv = FlightGlobals.Vessels.FirstOrDefault(x => x.persistentId == s.Vessel.persistentId);
                if (sv == null || sv.mainBody != v.mainBody) continue;
                var part = sv.loaded ? sv.parts.FirstOrDefault(p => p.persistentId == s.Part.persistentId) : null;
                Consider(s.Name, s.Display, s.Editor == "SPH" ? EditorFacility.SPH : EditorFacility.VAB,
                    part != null ? (Vector3d)part.transform.position : sv.GetWorldPos3D());
            }
            return best;
        }

        internal static void Go(Target t)
        {
            var v = FlightGlobals.ActiveVessel;
            if (t == null || v == null) return;
            if (FlightGlobals.ClearToSave() != ClearToSaveStatus.CLEAR || !HighLogic.CurrentGame.Parameters.Flight.CanLeaveToSpaceCenter)
            {
                Log("not clear to save: " + FlightGlobals.ClearToSave());
                ScreenMessages.PostScreenMessage(FlightGlobals.GetNotClearToSaveStatusReason(FlightGlobals.ClearToSave(), v.vesselName), 5f);
                return;
            }
            Log($"'{v.vesselName}' to {t.Site} ({t.Facility}, {t.Distance:F0} m)");
            Pending = t;
            PendingPid = v.persistentId;
            // The editor opens on its default site (EditorDriver.setDefaultLaunchSite reads these).
            if (t.Facility == EditorFacility.SPH) HighLogic.CurrentGame.defaultSPHLaunchSite = t.Site;
            else HighLogic.CurrentGame.defaultVABLaunchSite = t.Site;
            GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            EditorDriver.StartupBehaviour = EditorDriver.StartupBehaviours.START_CLEAN;
            EditorDriver.StartEditor(t.Facility);
        }
    }

    /// <summary>Adds the entry to the altimeter's sliding tab and keeps it in step with the stock states.</summary>
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    internal class NearestRefitButton : MonoBehaviour
    {
        private static readonly FieldInfo stateField = AccessTools.Field(typeof(AltimeterSliderButtons), "state");
        private AltimeterSliderButtons asb;
        private Button button;
        private Vector2[] orig;
        private NearestRefit.Target target;
        private float nextCheck;
        private bool shown, hidRecover;

        private IEnumerator Start()
        {
            while ((asb = FindObjectOfType<AltimeterSliderButtons>()) == null) yield return null;
            var sc = asb.spaceCenterButton;
            var go = Instantiate(sc.gameObject, sc.transform.parent, false);
            go.name = "KSPShipyardNearestRefit";
            button = go.GetComponent<Button>();
            button.onClick = new Button.ButtonClickedEvent();
            button.onClick.AddListener(() => NearestRefit.Go(target));
            foreach (var t in go.GetComponentsInChildren<TextMeshProUGUI>(true)) t.text = Loc.T("#KSPShipyard_NearestRefit");
            foreach (var t in go.GetComponentsInChildren<Text>(true)) t.text = Loc.T("#KSPShipyard_NearestRefit");
            orig = asb.slidingTab.states.Select(s => s.position).ToArray();
            go.SetActive(false);
            var rt = (RectTransform)go.transform;
            NearestRefit.Log($"altimeter entry added; states {string.Join(" ", orig.Select(p => p.ToString()).ToArray())}; sc {sc.transform.localPosition} rec {asb.vesselRecoveryButton.transform.localPosition} size {rt.rect.size}");
        }

        private void Update()
        {
            if (button == null || asb == null || Time.unscaledTime < nextCheck) return;
            nextCheck = Time.unscaledTime + 0.5f;
            int state = (int)stateField.GetValue(asb);
            target = state > 0 ? NearestRefit.Find(FlightGlobals.ActiveVessel) : null;
            bool show = target != null;
            var states = asb.slidingTab.states;
            // localPosition, not anchoredPosition: the stock buttons have different anchors, so their anchored positions
            // are not one row apart.
            Vector2 scPos = asb.spaceCenterButton.transform.localPosition;
            Vector2 recPos = asb.vesselRecoveryButton.transform.localPosition;
            // One row further down the tab than the last stock button shown (state 1: Space Center only, state 2: both).
            Vector2 row = recPos - scPos, step = orig.Length > 2 ? orig[2] - orig[1] : Vector2.zero;
            for (int i = 1; i < states.Length && i < orig.Length; i++) states[i].position = orig[i] + (show ? step : Vector2.zero);
            if (show)
            {
                button.transform.localPosition = state >= 2 ? recPos + row : recPos;
                var tip = button.GetComponent<TooltipController_Text>();
                if (tip != null) tip.textString = Loc.T("#KSPShipyard_NearestRefitTip", target.Display, target.Distance.ToString("F0"));
            }
            bool hideRec = show && state == 1;
            if (hideRec != hidRecover) { asb.vesselRecoveryButton.gameObject.SetActive(!hideRec); hidRecover = hideRec; }
            if (show != shown)
            {
                button.gameObject.SetActive(show);
                shown = show;
                NearestRefit.Log(show ? $"offered: {target.Site} at {target.Distance:F0} m" : "withdrawn: no pad in range");
                if (asb.slidingTab.StateIndex > 0) asb.slidingTab.Transition(asb.slidingTab.StateIndex);
            }
            if (show) button.interactable = true;
        }

        private void OnDestroy()
        {
            if (asb != null && orig != null) for (int i = 0; i < orig.Length && i < asb.slidingTab.states.Length; i++) asb.slidingTab.states[i].position = orig[i];
        }
    }

    /// <summary>In the editor opened by the entry: once it is ready, the vessel loads as the site's refit.</summary>
    [KSPAddon(KSPAddon.Startup.EditorAny, false)]
    internal class NearestRefitEditor : MonoBehaviour
    {
        private IEnumerator Start()
        {
            var t = NearestRefit.Pending;
            uint pid = NearestRefit.PendingPid;
            NearestRefit.Pending = null;
            if (t == null) yield break;
            float until = Time.realtimeSinceStartup + 60f;
            while ((EditorLogic.fetch == null || EditorLogic.fetch.ship == null || EditorLogic.fetch.launchSiteName != t.Site
                    || (ImmersiveEditor.Enabled && ImmersiveEditor.SiteName != t.Site)) && Time.realtimeSinceStartup < until)
                yield return null;
            for (int i = 0; i < 10; i++) yield return null;
            var ed = EditorLogic.fetch;
            if (ed == null || ed.launchSiteName != t.Site) { NearestRefit.Log($"editor did not open at {t.Site} (at {ed?.launchSiteName})"); yield break; }
            var pv = HighLogic.CurrentGame.flightState.protoVessels.FirstOrDefault(v => v.persistentId == pid);
            if (pv == null) { NearestRefit.Log("vessel " + pid + " not in the save"); yield break; }
            if (SiteRefit.Open(ed, pv, t.Site, nearest: true)) NearestRefit.Log($"'{pv.vesselName}' open at {t.Site}");
        }
    }
}
