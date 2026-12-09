using System;
using HarmonyLib;
using KSP.UI.Screens;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KSPShipyard
{
    /// <summary>
    /// The craft site vessel model is made of real Parts (CraftSites.BuildVesselModel). They are never in the editor ship
    /// (EditorLogic.ship), so part count, mass/cost, the engineer report, action groups and the stock delta-V simulation
    /// (VesselDeltaV reads ship.parts) never see them, and their colliders are off so they are no attach or symmetry target.
    /// The one path left was staging: Part.Start (and Part.UpdateStageability) call stackIcon.CreateIcon() for every
    /// stageable part, which registers the icon with StageManager whatever ship the part is in. So engines, decouplers etc.
    /// of the site vessel showed in the editor's staging stack. Site model parts never create a stage icon.
    /// </summary>
    [HarmonyPatch(typeof(ProtoStageIcon), nameof(ProtoStageIcon.CreateIcon))]
    internal static class SiteModelNoStageIcon
    {
        internal static int Skipped;
        private static bool Prefix(ProtoStageIcon __instance, ref StageIcon __result)
        {
            var p = __instance.Part;
            if (p == null || !CraftSites.modelParts.Contains(p)) return true;
            __result = null;
            Skipped++;
            return false;
        }

        /// <summary>Removes a stage icon a site model part may already have (made before it joined modelParts).</summary>
        internal static void Strip(Part p)
        {
            if (p == null) return;
            p.stagingOn = false;
            if (p.stackIcon != null && p.stackIcon.StageIcon != null) p.stackIcon.RemoveIcon();
        }
    }

    /// <summary>
    /// The stock delta-V app's situation (DeltaVGlobals.DeltaVAppValues: body, situation, altitude; read by the editor's
    /// VesselDeltaV) defaults to the home body and DeltaVAppSituation.Start always reselects the home body. At a craft site
    /// or any non-KSC launch site the situation is set to the site: its body, at the site's altitude (in the atmosphere) or
    /// vacuum (above it, or in orbit). Applied when the editor opens at a site, when the site changes and when the app's
    /// situation panel starts.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.EditorAny, false)]
    public class SiteDeltaVSituation : MonoBehaviour
    {
        private string applied;

        private void Update()
        {
            var el = EditorLogic.fetch;
            if (el == null || DeltaVGlobals.DeltaVAppValues == null) return;
            var site = el.launchSiteName;
            if (string.IsNullOrEmpty(site) || site == applied) return;
            applied = site;
            Apply(site);
        }

        /// <summary>The site's body, situation and altitude (m); false for the KSC's own facilities or an unknown site.</summary>
        internal static bool For(string site, out CelestialBody body, out DeltaVSituationOptions sit, out double alt)
        {
            body = null; sit = DeltaVSituationOptions.Vaccum; alt = 0;
            if (string.IsNullOrEmpty(site)) return false;
            bool landed;
            if (CraftSites.IsSite(site))
            {
                body = CraftSites.Body(site);
                var pv = CraftSites.Find(site)?.Vessel;
                if (body == null || pv == null) return false;
                landed = CraftSites.Landed(site);
                alt = landed ? pv.altitude : 0;
            }
            else
            {
                if (PSystemSetup.Instance == null || PSystemSetup.Instance.GetSpaceCenterFacility(site) != null) return false;
                var ls = PSystemSetup.Instance.GetLaunchSite(site);
                if (ls == null || ls.Body == null) return false;
                body = ls.Body;
                landed = true;
                var sp = ls.spawnPoints != null && ls.spawnPoints.Length > 0 ? ls.spawnPoints[0] : null;
                var t = sp?.GetSpawnPointTransform();
                if (t != null) alt = body.GetAltitude(t.position);
                else if (sp != null && sp.latlonaltSet) alt = sp.altitude;
            }
            alt = Math.Max(0, alt);
            bool air = body.atmosphere && body != Planetarium.fetch?.Sun;
            if (landed && air && alt < body.atmosphereDepth) sit = alt < 1 ? DeltaVSituationOptions.SeaLevel : DeltaVSituationOptions.Altitude;
            else { sit = DeltaVSituationOptions.Vaccum; if (!landed) alt = 0; }
            if (sit == DeltaVSituationOptions.SeaLevel) alt = 0;
            return true;
        }

        internal static void Apply(string site)
        {
            if (!For(site, out var body, out var sit, out var alt)) return;
            var v = DeltaVGlobals.DeltaVAppValues;
            v.body = body; v.situation = sit; v.altitude = alt;
            foreach (var app in Resources.FindObjectsOfTypeAll<DeltaVAppSituation>())
                if (app != null && app.gameObject.scene.IsValid()) SetApp(app, body, sit, alt);
            EditorLogic.fetch?.ship?.vesselDeltaV?.SetCalcsDirty(false);
            ImmersiveEditor.Log($"delta-V situation for site '{site}': {body.bodyName}, {sit}, {alt:F0} m");
        }

        /// <summary>Puts the open situation panel's body dropdown, altitude and toggle on the site (its own handlers update
        /// the delta-V values); private fields set directly too, as they are read before the handlers run.</summary>
        internal static void SetApp(DeltaVAppSituation app, CelestialBody body, DeltaVSituationOptions sit, double alt)
        {
            try
            {
                var tr = Traverse.Create(app);
                int idx = FlightGlobals.Bodies.IndexOf(body);
                var dd = tr.Field("bodySelector").GetValue<TMP_Dropdown>();
                if (dd != null && idx >= 0 && idx < dd.options.Count) { dd.value = idx; dd.RefreshShownValue(); }
                tr.Field("selectedBody").SetValue(body);
                double km = alt / 1000.0;
                var slider = tr.Field("altitudeSlider").GetValue<Slider>();
                if (slider != null && body.atmosphere) slider.maxValue = (float)body.atmosphereDepth / 1000f;
                if (slider != null) slider.value = (float)km;
                var txt = tr.Field("altitudeText").GetValue<TMP_InputField>();
                if (txt != null) txt.text = km.ToString();
                tr.Field("altitudeKM").SetValue(km);
                var tog = tr.Field(sit == DeltaVSituationOptions.SeaLevel ? "atmosphereSeaLevel" : sit == DeltaVSituationOptions.Altitude ? "atmosphereAltitude" : "atmosphereVacuum").GetValue<Toggle>();
                if (tog != null) tog.isOn = true;
                app.SetAtmosphereSituation(sit);
                var v = DeltaVGlobals.DeltaVAppValues;
                if (v != null) { v.body = body; v.situation = sit; v.altitude = alt; }
            }
            catch (Exception e) { Debug.LogException(e); }
        }
    }

    /// <summary>DeltaVAppSituation.Start reselects the home body (RefreshBodyList): put the site back after it.</summary>
    [HarmonyPatch(typeof(DeltaVAppSituation), "Start")]
    internal static class SiteDeltaVAppStart
    {
        private static void Postfix(DeltaVAppSituation __instance)
        {
            var el = EditorLogic.fetch;
            if (el == null || !SiteDeltaVSituation.For(el.launchSiteName, out var b, out var s, out var a)) return;
            SiteDeltaVSituation.SetApp(__instance, b, s, a);
        }
    }
}
