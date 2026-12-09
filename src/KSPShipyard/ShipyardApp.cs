using KSP.UI;
using KSP.UI.Screens;
using KSPShipyard.Geometry;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KSPShipyard
{
    /// <summary>
    /// The design view's information panel as a launcher app (bottom right), built from the same prefabs as stock
    /// Engineer's Report (its GenericAppFrame and GenericCascadingList): design stats, work and time, resources,
    /// build-area status, the reasons Begin is disabled, and the build-area outline toggle. Lives in the editor scene,
    /// so it goes with it when the design view closes.
    /// </summary>
    public class ShipyardApp : UIApp
    {
        public static ShipyardApp Instance { get; private set; }

        private GenericAppFrame appFrame;
        private GenericCascadingList list;
        private UICascadingList.CascadingListItem item;
        private readonly Dictionary<string, TextMeshProUGUI[]> rows = new Dictionary<string, TextMeshProUGUI[]>();
        private TextMeshProUGUI statusText;
        private float nextRefresh;
        public const int Width = 300, Height = 440;

        /// <summary>The panel's text (key: value lines), for checks.</summary>
        public string Text { get; private set; } = "";
        public bool PanelShown => appFrame != null && appFrame.gameObject.activeInHierarchy;
        public Toggle OutlineToggle { get; private set; }
        /// <summary>The immersive editor's app (PLAN §20.1): shown only at a craft site, computed against the site's vessel.</summary>
        public bool SiteMode { get; private set; }
        private GameObject outlineRow;
        public bool ButtonShown => appLauncherButton != null && appLauncherButton.container != null && appLauncherButton.container.gameObject.activeSelf;

        private static void Log(string s) => Debug.Log($"[{ShipyardVersion.Name}] shipyard app: {s}");

        public static ShipyardApp Create(UnityEngine.SceneManagement.Scene scene)
        {
            var go = new GameObject("KSPShipyard app");
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, scene);
            var app = go.AddComponent<ShipyardApp>();
            app.appLauncherIcon = MakeIcon();
            return app;
        }

        public static ShipyardApp CreateSite(GameObject host)
        {
            var app = host.AddComponent<ShipyardApp>();
            app.SiteMode = true;
            app.appLauncherIcon = MakeIcon();
            Log("site app created");
            return app;
        }

        public override void Awake()
        {
            Instance = this;
            base.Awake();
        }

        protected override ApplicationLauncher.AppScenes GetAppScenes() => ApplicationLauncher.AppScenes.VAB | ApplicationLauncher.AppScenes.SPH;
        protected override Vector3 GetAppScreenPos(Vector3 defaultAnchorPos) => defaultAnchorPos;
        protected override bool OnAppAboutToStart() => true;

        protected override void OnAppInitialized() => Build();

        /// <summary>Builds the panel from Engineer's Report's prefabs (the editor scene's instance; it may start after us).</summary>
        private void Build()
        {
            if (appFrame != null) return;
            if (!StockAppUI.TryGet(out var framePrefab, out var listPrefab)) { Debug.LogWarning($"[{ShipyardVersion.Name}] shipyard app: Engineer's Report prefabs not found yet"); return; }
            appFrame = Instantiate(framePrefab).GetComponent<GenericAppFrame>();
            // Stock's wider apps (Contracts) are 266 x 440; this panel's key/value rows need a little more to avoid wrapping.
            appFrame.Setup(appLauncherButton, "KSPShipyard", Loc.T("#KSPShipyard_App_Title"), Width, Height);
            appFrame.AddGlobalInputDelegate(MouseInput_PointerEnter, MouseInput_PointerExit);
            ApplicationLauncher.Instance.AddOnRepositionCallback(appFrame.Reposition);
            list = Instantiate(listPrefab).GetComponent<GenericCascadingList>();
            list.Setup(appFrame.scrollList);
            list.transform.SetParent(ApplicationLauncher.Instance.appSpace, false);

            var header = list.CreateHeader(StockAppUI.Header("Construction"), out var button, scaleBg: true);
            var bodies = new List<UIListItem>();
            foreach (var key in new[] { "craft", "parts", "mass", "work", "engineers", "time", "resources", "area" })
            {
                var li = list.CreateBodyKeyValueAutofit("", "");
                rows[key] = new[] { li.GetTextElement("keyRich"), li.GetTextElement("valueRich") };
                bodies.Add(li);
            }
            // The build-volume switch is not shown at a craft site (no build area there): the row is not created at all.
            if (!SiteMode)
            {
                var tr = list.CreateBody("");
                var trText = tr.GetComponentInChildren<TextMeshProUGUI>();
                if (trText != null) trText.text = "\u00a0\n\u00a0";   // the row keeps a line of height; the toggle fills it
                OutlineToggle = StockAppUI.CreateToggle(tr.transform, Loc.T("#KSPShipyard_ShowBuildArea"), ShipyardScenario.Instance == null || ShipyardScenario.Instance.ShowAreaInEditor, SetOutline);
                bodies.Add(tr);
                outlineRow = tr.gameObject;
            }
            var st = list.CreateBody("");
            statusText = st.GetComponentInChildren<TextMeshProUGUI>();
            bodies.Add(st);
            item = list.ruiList.AddCascadingItem(header, list.CreateFooter(), bodies, button);
            appFrame.gameObject.SetActive(IsShowing);
            Refresh();
            Log("panel built from Engineer's Report's app frame");
        }

        protected override void DisplayApp()
        {
            Build();
            if (appFrame == null) return;
            appFrame.gameObject.SetActive(true);
            Refresh();
            appFrame.Reposition();
        }

        protected override void HideApp()
        {
            if (appFrame != null) appFrame.gameObject.SetActive(false);
        }

        protected override void OnAppDestroy()
        {
            if (Instance == this) Instance = null;
            if (appFrame != null)
            {
                if (ApplicationLauncher.Instance != null) ApplicationLauncher.Instance.RemoveOnRepositionCallback(appFrame.Reposition);
                Destroy(appFrame.gameObject);
            }
            if (list != null) Destroy(list.gameObject);
            if (appLauncherIcon != null) Destroy(appLauncherIcon);
        }

        public void ToggleOutline() => SetOutline(!(ShipyardScenario.Instance == null || ShipyardScenario.Instance.ShowAreaInEditor));

        public void SetOutline(bool on)
        {
            var sc = ShipyardScenario.Instance;
            if (sc != null) sc.ShowAreaInEditor = on;
            DesignSession.Instance?.SetAreaVisible(on);
            Log("build-area outline " + (on ? "shown" : "hidden"));
            Refresh();
        }

        private void Update()
        {
            if (SiteMode && appLauncherButton != null && appLauncherButton.container != null)
            {
                bool show = CraftSiteLaunch.AtCraftSite;
                var go = appLauncherButton.container.gameObject;
                if (go.activeSelf != show)
                {
                    if (!show && IsShowing) appLauncherButton.SetFalse();
                    go.SetActive(show);
                    Log("launcher button " + (show ? "shown (craft site)" : "hidden (stock site)"));
                }
            }
            if (appFrame == null || !appFrame.gameObject.activeInHierarchy || Time.unscaledTime < nextRefresh) return;
            nextRefresh = Time.unscaledTime + 0.25f;
            Refresh();
        }

        private static string Grey(string s) => "<color=" + XKCDColors.HexFormat.KSPNeutralUIGrey + ">" + s + "</color>";
        private const string Bad = "#FF7359", Good = "#8CFF8C", Warn = "#FFD91A";
        private static string C(string col, string s) => "<color=" + col + ">" + s + "</color>";
        private static string N(double v, string f = "F1") => v.ToString(f, CultureInfo.InvariantCulture);

        private void Set(string key, string k, string v)
        {
            if (!rows.TryGetValue(key, out var t)) return;
            if (t[0] != null) t[0].text = k;
            if (t[1] != null) t[1].text = v;
        }

        /// <summary>A resource's display name as stock shows it (its localised displayName), else its name.</summary>
        public static string ResName(string resource)
        {
            var d = PartResourceLibrary.Instance?.GetDefinition(resource);
            return d != null && !string.IsNullOrEmpty(d.displayName) ? d.displayName : resource;
        }

        private void RefreshSite()
        {
            var el = EditorLogic.fetch;
            if (el == null) return;
            var e = CraftSiteLaunch.Evaluate(el);
            Set("craft", Loc.T("#KSPShipyard_App_Site"), e.Site != null ? e.Site.Display + "\n" + Grey(e.Landed ? Loc.T("#KSPShipyard_App_GroundArea") : Loc.T("#KSPShipyard_App_OrbitalArea")) : C(Bad, Loc.T("#KSPShipyard_App_NotValid")));
            var c = e.Cost;
            Set("parts", Loc.T("#KSPShipyard_App_Parts"), c == null ? "0" : c.PartCount + (e.Refit ? "\n" + Grey(Loc.T("#KSPShipyard_App_RefitParts", c.PartCount - e.Changed, e.Changed, "-")) : ""));
            Set("mass", Loc.T("#KSPShipyard_App_DryMass"), Loc.T("#KSPShipyard_App_Tonnes", N(c?.DryMass ?? 0, "F3")));
            Set("work", Loc.T(e.Refit ? "#KSPShipyard_App_SiteWork" : "#KSPShipyard_App_Work"), Loc.T("#KSPShipyard_App_EngineerHours", N(e.Work)));
            int eng = e.EngineerLevels.Count;
            Set("engineers", Loc.T("#KSPShipyard_App_Engineers"), eng > 0 ? Loc.T("#KSPShipyard_App_EngineerRate", eng, N(e.Rate)) : C(Bad, Loc.T("#KSPShipyard_App_None")));
            Set("time", Loc.T("#KSPShipyard_App_Time"), c == null || c.PartCount == 0 ? "-" : e.Work <= 0 ? "0" : double.IsInfinity(e.Hours) ? C(Bad, Loc.T("#KSPShipyard_App_Never")) : KSPUtil.PrintTimeCompact(e.Hours * 3600, false));
            var keys = new StringBuilder(Loc.T(e.Refit ? "#KSPShipyard_App_CostDiff" : "#KSPShipyard_App_Cost") + "\n" + Grey(Loc.T("#KSPShipyard_App_ReqAvail")));
            var vals = new StringBuilder("\n");
            var total = c?.Total ?? new Dictionary<string, double>();
            if (total.Count == 0) { keys.Append("\n  " + Loc.T("#KSPShipyard_App_None")); vals.Append("\n"); }
            foreach (var kv in total.OrderBy(k => k.Key))
            {
                e.Have.TryGetValue(kv.Key, out double have);
                string v = N(kv.Value) + "\u00a0/\u00a0" + N(have);
                keys.Append("\n  " + ResName(kv.Key));
                vals.Append("\n" + (kv.Value <= have + JobRules.AmountEpsilon ? v : C(Bad, v)));
            }
            if (e.Refund.Count > 0)
            {
                keys.Append("\n" + Loc.T("#KSPShipyard_App_Returned")); vals.Append("\n");
                foreach (var kv in e.Refund.OrderBy(k => k.Key)) { keys.Append("\n  " + ResName(kv.Key)); vals.Append("\n" + C(Good, "+" + N(kv.Value))); }
            }
            Set("resources", keys.ToString(), vals.ToString());
            Set("area", Loc.T("#KSPShipyard_App_Area"), e.Site != null ? C(Good, "valid") : C(Bad, Loc.T("#KSPShipyard_App_NotValid")));
            string status = e.Blockers.Count == 0 ? C(Good, Loc.T("#KSPShipyard_App_SiteReady"))
                : C(Bad, Loc.T("#KSPShipyard_App_SiteBlocked") + "\n" + string.Join("\n", e.Blockers.Select(r => "• " + r).ToArray()));
            if (statusText != null) statusText.text = status;
            var sb = new StringBuilder();
            foreach (var kv in rows) sb.Append(kv.Value[0]?.text).Append(" = ").Append(kv.Value[1]?.text).Append('\n');
            sb.Append(status);
            Text = sb.ToString();
        }

        public void Refresh()
        {
            if (SiteMode) { if (rows.Count > 0 && CraftSiteLaunch.AtCraftSite) RefreshSite(); return; }
            var s = DesignSession.Instance;
            if (s == null || s.Cost == null || s.Context == null || rows.Count == 0) return;
            var c = s.Cost; var ctx = s.Context;
            Set("craft", Loc.T("#KSPShipyard_App_Craft"), ctx.VesselName + "\n" + Grey(Loc.T(ctx.Mode == BuildMode.Ground ? "#KSPShipyard_App_GroundArea" : ctx.Mode == BuildMode.Flood ? "#KSPShipyard_App_FloodArea" : "#KSPShipyard_App_OrbitalArea")));
            Set("parts", Loc.T("#KSPShipyard_App_Parts"), c.PartCount + (c.IsRefit ? "\n" + Grey(Loc.T("#KSPShipyard_App_RefitParts", c.Kept, c.Added, c.Removed)) : ""));
            Set("mass", Loc.T("#KSPShipyard_App_DryMass"), Loc.T("#KSPShipyard_App_Tonnes", N(c.DryMass, "F3")));
            Set("work", Loc.T("#KSPShipyard_App_Work"), Loc.T("#KSPShipyard_App_EngineerHours", N(c.WorkHours)));
            Set("engineers", Loc.T("#KSPShipyard_App_Engineers"), ctx.Engineers > 0 ? Loc.T("#KSPShipyard_App_EngineerRate", ctx.Engineers, N(c.Rate)) : C(Bad, Loc.T("#KSPShipyard_App_None")));
            Set("time", Loc.T("#KSPShipyard_App_Time"), c.PartCount == 0 ? "-" : double.IsInfinity(c.EstimatedHours) ? C(Bad, Loc.T("#KSPShipyard_App_Never")) : KSPUtil.PrintTimeCompact(c.EstimatedHours * 3600, false));
            var keys = new StringBuilder(Loc.T("#KSPShipyard_App_Resources") + "\n" + Grey(Loc.T("#KSPShipyard_App_ReqAvail")));
            var vals = new StringBuilder("\n");
            if (c.Total.Count == 0) { keys.Append("\n  " + Loc.T("#KSPShipyard_App_None")); vals.Append("\n"); }
            foreach (var kv in c.Total.OrderBy(k => k.Key))
            {
                ctx.Available.TryGetValue(kv.Key, out double have);
                bool ok = kv.Value <= have + JobRules.AmountEpsilon;
                var parts = new List<string>();
                if (c.Materials.ContainsKey(kv.Key)) parts.Add(Loc.T("#KSPShipyard_App_Material"));
                if (c.Substitutes.Direct.ContainsKey(kv.Key)) parts.Add(Loc.T("#KSPShipyard_App_Contained"));
                if (c.PartResources.ContainsKey(kv.Key)) parts.Add(Loc.T("#KSPShipyard_App_PartCost"));
                foreach (var sub in c.Substitutes.Rules.Values.Where(r => r.PayWith == kv.Key)) parts.Add(Loc.T("#KSPShipyard_App_For", ResName(sub.Resource)));
                string why = string.Join(" + ", parts.ToArray());
                keys.Append("\n  " + ResName(kv.Key) + " " + Grey("(" + why + ")"));
                string v = N(kv.Value) + "\u00a0/\u00a0" + N(have);
                vals.Append("\n" + (ok ? v : C(Bad, v)));
            }
            foreach (var kv in c.Substitutes.Rules.OrderBy(k => k.Key))
            {
                c.Contained.TryGetValue(kv.Key, out double units);
                keys.Append("\n  " + ResName(kv.Key) + " \u2192 " + ResName(kv.Value.PayWith) + " (" + kv.Value.Factor.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "\u00d7) " + Grey(Loc.T("#KSPShipyard_App_NotTransferable")));
                vals.Append("\n" + N(units) + " \u2192 " + N(kv.Value.Factor * units) + " " + ResName(kv.Value.PayWith));
            }
            foreach (var kv in c.Parts.OrderBy(k => k.Key))
            {
                ctx.AvailableParts.TryGetValue(kv.Key, out int have);
                // Two lines each: part titles are long, and a wrapped line would put the numbers out of step.
                string title = PartCosts.PartTitle(kv.Key);
                keys.Append("\n  " + (title.Length > 30 ? title.Substring(0, 29) + "…" : title) + "\n      " + Grey("(" + Loc.T("#KSPShipyard_App_CargoPart") + ")"));
                string v = kv.Value + "\u00a0/\u00a0" + have;
                vals.Append("\n\n" + (kv.Value <= have ? v : C(Bad, v)));
            }
            // Refit (PLAN §14): what the removed parts (and emptied tanks) give back, netted against the charge above.
            if (c.IsRefit && c.Refund.Count + c.RefundParts.Count > 0)
            {
                keys.Append("\n" + Loc.T("#KSPShipyard_App_Returned")); vals.Append("\n");
                foreach (var kv in c.Refund.OrderBy(k => k.Key)) { keys.Append("\n  " + ResName(kv.Key)); vals.Append("\n" + C(Good, "+" + N(kv.Value))); }
                foreach (var kv in c.RefundParts.OrderBy(k => k.Key)) { keys.Append("\n  " + PartCosts.PartTitle(kv.Key)); vals.Append("\n" + C(Good, "+" + kv.Value)); }
            }
            Set("resources", keys.ToString(), vals.ToString());
            string area = s.Volume == null ? C(Bad, Loc.T("#KSPShipyard_App_NotValid"))
                : s.OutsideParts.Count == 0 ? C(Good, Loc.T("#KSPShipyard_App_AllInside")) : C(Bad, Loc.T("#KSPShipyard_App_Outside", s.OutsideParts.Count));
            if (s.OverlapParts.Count > 0) area += "\n" + C(Warn, Loc.T("#KSPShipyard_App_Overlapping", s.OverlapParts.Count));
            Set("area", Loc.T("#KSPShipyard_App_Area"), area);
            bool shown = ShipyardScenario.Instance == null || ShipyardScenario.Instance.ShowAreaInEditor;
            if (OutlineToggle != null && OutlineToggle.isOn != shown) OutlineToggle.SetIsOnWithoutNotify(shown);
            string status = s.CanBegin
                ? C(Good, Loc.T("#KSPShipyard_App_Ready"))
                : C(Bad, Loc.T("#KSPShipyard_App_Disabled") + "\n" + string.Join("\n", s.BlockReasons.Select(r => "• " + r).ToArray()));
            if (s.OverlapParts.Count > 0) status += "\n" + C(Warn, Loc.T("#KSPShipyard_App_OverlapNote"));
            status += "\n" + Grey(Loc.T("#KSPShipyard_App_ExitNote"));
            if (statusText != null) statusText.text = status;
            var sb = new StringBuilder();
            foreach (var kv in rows) sb.Append(kv.Value[0]?.text).Append(" = ").Append(kv.Value[1]?.text).Append('\n');
            sb.Append(status);
            Text = sb.ToString();
        }

        /// <summary>A 38 px launcher icon drawn in code: a port ring with a craft outline above it.</summary>
        internal static Texture2D MakeIcon()
        {
            const int n = 38;
            var t = new Texture2D(n, n, TextureFormat.ARGB32, false) { name = "KSPShipyard app icon" };
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = x - 18.5f, dy = y - 9f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy * 4f);
                    bool ring = r > 9f && r < 13f && y < 14;
                    bool body = Mathf.Abs(dx) < 4f && y > 13 && y < 31;
                    bool nose = y >= 31 && y < 36 && Mathf.Abs(dx) < 4f - (y - 31);
                    bool fins = y > 13 && y < 20 && Mathf.Abs(dx) < 8f - (y - 13) && Mathf.Abs(dx) >= 4f;
                    px[y * n + x] = ring || body || nose || fins ? new Color32(255, 255, 255, 255) : new Color32(0, 0, 0, 0);
                }
            t.SetPixels32(px);
            t.Apply();
            return t;
        }
    }

    /// <summary>PLAN §20.1: the immersive VAB/SPH gets the Shipyard app; it shows only while the editor is at a craft site.</summary>
    [KSPAddon(KSPAddon.Startup.EditorAny, false)]
    internal class ShipyardSiteApp : MonoBehaviour
    {
        private void Start()
        {
            if (!ImmersiveEditor.Enabled || EditorHost.Hosting || ShipyardApp.Instance != null) return;
            ShipyardApp.CreateSite(gameObject);
        }
    }
}
