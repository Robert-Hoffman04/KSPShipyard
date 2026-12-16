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
        /// <summary>The immersive editor's app (PLAN §20.1): shown only at a craft site, computed against the site's vessel.</summary>
        public bool SiteMode { get; private set; }
        public bool ButtonShown => appLauncherButton != null && appLauncherButton.container != null && appLauncherButton.container.gameObject.activeSelf;

        private static void Log(string s) => Debug.Log($"[{ShipyardVersion.Name}] shipyard app: {s}");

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
            if (rows.Count > 0 && CraftSiteLaunch.AtCraftSite) RefreshSite();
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
            if (!ImmersiveEditor.Enabled || ShipyardApp.Instance != null) return;
            ShipyardApp.CreateSite(gameObject);
        }
    }
}
