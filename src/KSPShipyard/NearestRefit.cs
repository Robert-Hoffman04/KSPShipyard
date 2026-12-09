using System.Collections;
using System.Collections.Generic;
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
            OpenEditor(t.Site, t.Facility);
        }

        /// <summary>Saves the flight as Space Center does and opens the facility's editor at the site.</summary>
        internal static void OpenEditor(string site, EditorFacility facility)
        {
            // The editor opens on its default site (EditorDriver.setDefaultLaunchSite reads these).
            if (facility == EditorFacility.SPH) HighLogic.CurrentGame.defaultSPHLaunchSite = site;
            else HighLogic.CurrentGame.defaultVABLaunchSite = site;
            GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            EditorReturn.Arm();
            EditorDriver.StartupBehaviour = EditorDriver.StartupBehaviours.START_CLEAN;
            EditorDriver.StartEditor(facility);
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
            Restyle(button);
            SetupBacking();
            orig = asb.slidingTab.states.Select(s => s.position).ToArray();
            go.SetActive(false);
            var rt = (RectTransform)go.transform;
            NearestRefit.Log($"altimeter entry added; states {string.Join(" ", orig.Select(p => p.ToString()).ToArray())}; sc {sc.transform.localPosition} rec {asb.vesselRecoveryButton.transform.localPosition} size {rt.rect.size}");
        }

        private RectTransform backing;
        private Vector2 backingOffsetMax;
        private bool backingTall;

        /// <summary>A readable copy of a (GPU-only) UI texture.</summary>
        private static Texture2D Readable(Texture src)
        {
            var rt = RenderTexture.GetTemporary(src.width, src.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var prev = RenderTexture.active;
            Graphics.Blit(src, rt);
            RenderTexture.active = rt;
            var t = new Texture2D(src.width, src.height, TextureFormat.ARGB32, false);
            t.ReadPixels(new Rect(0, 0, src.width, src.height), 0, 0);
            t.Apply();
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            return t;
        }

        /// <summary>
        /// The stock tab backing (Background, FlightTopBarExtended_*) is one Simple sprite with room for two button rows.
        /// For three rows a taller copy is built by inserting one row-high band of real plate pixels (the vent section)
        /// below the rounded top end; nothing is stretched, and the panel grows by exactly that band at stock pixel scale.
        /// </summary>
        private void SetupBacking()
        {
            var bgT = asb.slidingTab.transform.Find("Background");
            var img = bgT != null ? bgT.GetComponent<Image>() : null;
            if (img == null || img.sprite == null) { NearestRefit.Log("altimeter backing not found"); return; }
            backingImg = img;
            stockSprite = img.sprite;
            backing = (RectTransform)bgT;
            backingOffsetMax = backing.offsetMax;
        }

        private Image backingImg;
        private Sprite stockSprite, tallSprite;
        private float tallExtra;
        private bool tallFailed;

        /// <summary>
        /// Builds the three-row sprite. The vent slots' body (sprite rows VentTop..VentBottom from the top) has identical
        /// rows in every slot column, and the plate between the slots has a soft vertical gradient. One or two runs of
        /// those rows are repeated in place, picked so each seam joins two rows that match the natural neighbour step;
        /// the vents just get longer, at the stock pixel scale, and the top end and the altimeter stay pixel-identical.
        /// </summary>
        private void BuildTall(float panelExtra)
        {
            var sp = stockSprite;
            float scale = backing.rect.height / sp.rect.height;
            int band = Mathf.RoundToInt(panelExtra / scale);
            var src = Readable(sp.texture);
            int x0 = (int)sp.rect.x, y0 = (int)sp.rect.y, w = (int)sp.rect.width, h = (int)sp.rect.height;
            var px = src.GetPixels32(); int tw = src.width;
            Destroy(src);
            // Top-down row t of the sprite is texture row y0 + h - 1 - t.
            System.Func<int, int, int> diff = (ta, tb) =>
            {
                int ra = (y0 + h - 1 - ta) * tw + x0, rb = (y0 + h - 1 - tb) * tw + x0, m = 0;
                for (int x = 0; x < w; x++)
                {
                    Color32 p = px[ra + x], q = px[rb + x];
                    m = Mathf.Max(m, Mathf.Max(Mathf.Max(Mathf.Abs(p.r - q.r), Mathf.Abs(p.g - q.g)), Mathf.Max(Mathf.Abs(p.b - q.b), Mathf.Abs(p.a - q.a))));
                }
                return m;
            };
            // Repeating rows s..e-1 puts row s right after row e-1: that seam's cost is diff(e-1, s). Two runs may overlap;
            // each copy is inserted after original row e-1, the later one first, so their seams stay independent.
            var runs = new List<int[]>();
            for (int st = VentTop; st < VentBottom; st++)
                for (int e = st + 2; e <= VentBottom && e - st <= band; e++) runs.Add(new[] { st, e, diff(e - 1, st) });
            int[] bestA = null, bestB = null; int bestCost = int.MaxValue;
            foreach (var r in runs) if (r[1] - r[0] == band && r[2] < bestCost) { bestCost = r[2]; bestA = r; bestB = null; }
            foreach (var r in runs)
                foreach (var q in runs)
                {
                    if (q[1] <= r[1] || (r[1] - r[0]) + (q[1] - q[0]) != band) continue;
                    int c = Mathf.Max(r[2], q[2]);
                    if (c < bestCost) { bestCost = c; bestA = r; bestB = q; }
                }
            if (bestA == null) { NearestRefit.Log("backing: no band of " + band + " rows; keeping stock"); return; }
            var order = Enumerable.Range(0, h).ToList();
            if (bestB != null) order.InsertRange(bestB[1], Enumerable.Range(bestB[0], bestB[1] - bestB[0]));
            order.InsertRange(bestA[1], Enumerable.Range(bestA[0], bestA[1] - bestA[0]));
            int nh = order.Count;
            var o = new Color32[w * nh];
            for (int t = 0; t < nh; t++) System.Array.Copy(px, (y0 + h - 1 - order[t]) * tw + x0, o, (nh - 1 - t) * w, w);
            var tex = new Texture2D(w, nh, TextureFormat.ARGB32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = sp.texture.filterMode };
            tex.SetPixels32(o);
            tex.Apply(false, true);
            tex.name = sp.texture.name + "_KSPShipyard3";
            tallSprite = Sprite.Create(tex, new Rect(0, 0, w, nh), new Vector2(0.5f, 0.5f), sp.pixelsPerUnit, 0, SpriteMeshType.FullRect);
            tallSprite.name = sp.name + "_3rows";
            tallExtra = band * scale;
            NearestRefit.Log($"backing: sprite {w}x{h}, panel {backing.rect.size}, scale {scale}; repeated rows {bestA[0]}-{bestA[1] - 1}" +
                (bestB != null ? $" and {bestB[0]}-{bestB[1] - 1}" : "") + $" (seam step {bestCost}) -> +{tallExtra}");
        }

        /// <summary>Top-down sprite rows of the vent slots' straight body (below their top caps, above their bottom caps).</summary>
        private const int VentTop = 18, VentBottom = 59;

        private void SetBackingTall(bool tall, float extra)
        {
            if (backing == null || tall == backingTall) return;
            if (tall && tallSprite == null) { if (tallFailed) return; BuildTall(extra); if (tallSprite == null) { tallFailed = true; return; } }
            backingTall = tall;
            backingImg.sprite = tall ? tallSprite : stockSprite;
            // The altitude unit (TumblerMagnitude), the ASL/terrain toggle (TumblerMode) and the mode button are children
            // of the backing with centre anchors: growing it would lift them by half the band. Keep each where it was
            // relative to the sliding panel so the whole widget moves as one.
            var keep = new List<KeyValuePair<Transform, Vector3>>();
            foreach (Transform ch in backing) keep.Add(new KeyValuePair<Transform, Vector3>(ch, backing.parent.InverseTransformPoint(ch.position)));
            backing.offsetMax = backingOffsetMax + (tall ? new Vector2(0, tallExtra) : Vector2.zero);
            foreach (var kv in keep) kv.Key.position = backing.parent.TransformPoint(kv.Value);
        }

        private static readonly Color32 IconColor = new Color32(60, 60, 60, 255);

        /// <summary>Recolours the cloned Space Center button yellow (hue only, keeping its shading) and swaps its icon for a wrench.</summary>
        private static void Restyle(Button b)
        {
            var img = b.GetComponent<Image>();
            if (img == null || img.sprite == null) return;
            var src = img.sprite.texture;
            var tex = Readable(src);
            var px = tex.GetPixels32();
            int w = tex.width;
            for (int i = 0; i < px.Length; i++)
            {
                Color c = px[i];
                Color.RGBToHSV(c, out float hh, out float ss, out float vv);
                if (ss < 0.15f) continue;
                var y = Color.HSVToRGB(0.135f, Mathf.Min(1f, ss * 1.05f), Mathf.Min(1f, vv * 1.08f));
                px[i] = new Color(y.r, y.g, y.b, c.a);
            }
            var states = new[] { img.sprite, b.spriteState.highlightedSprite, b.spriteState.pressedSprite, b.spriteState.disabledSprite };
            foreach (var st in states)
                if (st != null) PaintIcon(px, w, st.rect);
            tex.SetPixels32(px);
            tex.Apply();
            tex.name = src.name + "_KSPShipyardRefit";
            Sprite Make(Sprite s) { if (s == null) return null; var n = Sprite.Create(tex, s.rect, s.pivot / s.rect.size, s.pixelsPerUnit, 0, SpriteMeshType.FullRect, s.border); n.name = s.name.Replace("SpaceCenter", "KSPShipyardRefit"); return n; }
            img.sprite = Make(states[0]);
            b.spriteState = new SpriteState { highlightedSprite = Make(states[1]), pressedSprite = Make(states[2]), disabledSprite = Make(states[3]) };
        }

        /// <summary>Clears the stock icon on the button's left end (copying a plain column over it) and draws a wrench.</summary>
        private static void PaintIcon(Color32[] px, int w, Rect r)
        {
            int x0 = (int)r.x, y0 = (int)r.y, rh = (int)r.height;
            int clear0 = IconClear0, clear1 = IconClear1, plain = IconPlainColumn;
            for (int y = 0; y < rh; y++)
            {
                var c = px[(y0 + y) * w + x0 + plain];
                for (int x = clear0; x < clear1; x++)
                {
                    int i = (y0 + y) * w + x0 + x;
                    if (px[i].a > 200) px[i] = c;
                }
            }
            // Wrench: a capsule handle running down-left from an open-jawed head (signed distances, anti-aliased).
            float cx = IconCenterX, cy = rh * 0.5f, s = rh / 36f;
            Vector2 head = new Vector2(cx + 5f * s, cy + 5f * s), tail = new Vector2(cx - 6f * s, cy - 6f * s);
            Vector2 jaw = head + new Vector2(2.6f, 2.6f) * s;
            for (int y = 0; y < rh; y++)
                for (int x = clear0; x < clear1; x++)
                {
                    var p = new Vector2(x + 0.5f, y + 0.5f);
                    float dHandle = SegDist(p, tail, head) - 1.9f * s;
                    float dHead = (p - head).magnitude - 5.2f * s;
                    float dJaw = (p - jaw).magnitude - 2.9f * s;
                    float dTail = (p - tail).magnitude - 2.6f * s;
                    float d = Mathf.Min(Mathf.Min(dHandle, Mathf.Max(dHead, -dJaw)), dTail);
                    float a = Mathf.Clamp01(0.5f - d);
                    if (a <= 0) continue;
                    int i = (y0 + y) * w + x0 + x;
                    var o = px[i];
                    px[i] = new Color32((byte)Mathf.Lerp(o.r, IconColor.r, a), (byte)Mathf.Lerp(o.g, IconColor.g, a), (byte)Mathf.Lerp(o.b, IconColor.b, a), o.a);
                }
        }

        private static float SegDist(Vector2 p, Vector2 a, Vector2 b)
        {
            var ab = b - a;
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
            return (p - (a + t * ab)).magnitude;
        }

        private const int IconClear0 = 6, IconClear1 = 54, IconPlainColumn = 70;
        private const float IconCenterX = 26f;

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
            Vector2 row = recPos - scPos, step = orig.Length > 2 ? orig[2] - orig[1] : Vector2.zero;
            // Three rows: the panel grows by one band and slides that much further, so the backing's top and the
            // REFIT VESSEL button's top land where stock puts the backing and RECOVER (its top row) with two rows.
            float hRec = ((RectTransform)asb.vesselRecoveryButton.transform).rect.height, hRef = ((RectTransform)button.transform).rect.height;
            float topRow = row.y + (hRef - hRec) * -0.5f;   // stock row step, measured top edge to top edge
            bool three = show && state >= 2;
            SetBackingTall(three, topRow);
            float extra = three && backingTall ? tallExtra : (three ? topRow : 0f);
            // One row further down the tab than the last stock button shown (state 1: Space Center only, state 2: both).
            for (int i = 1; i < states.Length && i < orig.Length; i++)
                states[i].position = orig[i] + (show ? (i >= 2 ? new Vector2(0, -extra) : step) : Vector2.zero);
            if (show)
            {
                button.transform.localPosition = state >= 2 ? recPos + new Vector2(0, (hRec - hRef) * 0.5f + extra) : recPos;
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

    /// <summary>
    /// Leaving flight for an editor (Edit Here, Refit at nearest pad) and exiting it without launching returns to the flight as
    /// it was, as if it was never left: the flight is saved before the editor opens (as Space Center does) and the editor's
    /// exit to the Space Center loads that save instead, focused on the same vessel, with the flight camera put back.
    /// </summary>
    internal static class EditorReturn
    {
        public const string Save = "shipyard-before-edit";
        private static bool armed;
        private static int vesselIdx;
        private static float pitch, hdg, dist;
        private static bool restoreCamera;

        internal static void Arm()
        {
            var v = FlightGlobals.ActiveVessel;
            vesselIdx = v != null ? HighLogic.CurrentGame.flightState.protoVessels.FindIndex(pv => pv.vesselID == v.id) : -1;
            if (vesselIdx < 0) { armed = false; return; }
            GamePersistence.SaveGame(Save, HighLogic.SaveFolder, SaveMode.OVERWRITE);
            var c = FlightCamera.fetch;
            if (c != null) { pitch = c.camPitch; hdg = c.camHdg; dist = c.Distance; }
            armed = true;
            NearestRefit.Log($"editor return armed: vessel {vesselIdx} '{v.vesselName}', camera pitch {pitch:F2} hdg {hdg:F2} dist {dist:F1}");
        }

        [HarmonyPatch(typeof(HighLogic), nameof(HighLogic.LoadScene))]
        private static class ExitToFlight
        {
            private static bool Prefix(GameScenes scene)
            {
                if (!armed) return true;
                if (HighLogic.LoadedScene != GameScenes.EDITOR) return true;
                armed = false;
                if (scene != GameScenes.SPACECENTER) return true; // launched, main menu, ...: no return
                NearestRefit.Log($"editor exit: back to the flight on vessel {vesselIdx} ({Save})");
                restoreCamera = true;
                FlightDriver.StartAndFocusVessel(Save, vesselIdx);
                return false;
            }
        }

        /// <summary>Any other way out of the editor (a launch) disarms the return.</summary>
        [KSPAddon(KSPAddon.Startup.Flight, false)]
        private class CameraBack : MonoBehaviour
        {
            private IEnumerator Start()
            {
                armed = false;
                if (!restoreCamera) yield break;
                restoreCamera = false;
                while (!FlightGlobals.ready || FlightCamera.fetch == null || FlightGlobals.ActiveVessel == null) yield return null;
                for (int i = 0; i < 5; i++) yield return null;
                var c = FlightCamera.fetch;
                c.camPitch = pitch; c.camHdg = hdg; c.SetDistanceImmediate(dist);
                NearestRefit.Log($"editor return: camera restored (pitch {pitch:F2} hdg {hdg:F2} dist {dist:F1}) on '{FlightGlobals.ActiveVessel.vesselName}'");
            }
        }
    }
}
