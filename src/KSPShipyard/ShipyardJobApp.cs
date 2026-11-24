using KSPShipyard.Geometry;
using KSP.UI;
using KSP.UI.Screens;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KSPShipyard
{
    /// <summary>
    /// The construction job window (PLAN §9.2) as a flight launcher app, built from the same stock app frame and
    /// cascading list as Engineer's Report: status, work, engineers, parts, charged resources, and Cancel / Close rows.
    /// Created when the port's "Construction status" event opens it and removed when it is closed, so its button is only
    /// in the launcher while the window is in use. Follows the launcher's exclusive app toggles like the stock apps.
    /// </summary>
    public class ShipyardJobApp : UIApp
    {
        public static ShipyardJobApp Instance { get; private set; }
        public ShipyardJob Job { get; private set; }

        private GenericAppFrame appFrame;
        private GenericCascadingList list;
        private readonly Dictionary<string, TextMeshProUGUI[]> rows = new Dictionary<string, TextMeshProUGUI[]>();
        private float nextRefresh;
        private bool closing;

        public string Text { get; private set; } = "";
        public bool PanelShown => appFrame != null && appFrame.gameObject.activeInHierarchy;
        public Button CancelButton { get; private set; }
        public Button CloseButton { get; private set; }

        private static void Log(string s) => Debug.Log($"[{ShipyardVersion.Name}] job app: {s}");

        /// <summary>Opens the window for a job (replacing any open one).</summary>
        public static void Open(ShipyardJob job)
        {
            if (Instance != null)
            {
                if (Instance.Job == job && !Instance.closing) { if (!Instance.IsShowing) StockAppUI.Click(Instance.appLauncherButton); return; }
                Instance.Close();
            }
            var go = new GameObject("KSPShipyard job app");
            var app = go.AddComponent<ShipyardJobApp>();
            app.Job = job;
            app.appLauncherIcon = ShipyardApp.MakeIcon();
            app.ForceAddToAppLauncher();
        }

        /// <summary>Closes the window and removes its launcher button.</summary>
        public void Close()
        {
            if (closing) return;
            closing = true;
            if (Instance == this) Instance = null;
            Destroy(gameObject);
        }

        public override void Awake()
        {
            Instance = this;
            base.Awake();
        }

        protected override ApplicationLauncher.AppScenes GetAppScenes() => ApplicationLauncher.AppScenes.FLIGHT | ApplicationLauncher.AppScenes.MAPVIEW;
        protected override Vector3 GetAppScreenPos(Vector3 defaultAnchorPos) => defaultAnchorPos;
        protected override bool OnAppAboutToStart() => !closing;

        protected override void OnAppInitialized()
        {
            Build();
            if (appFrame == null) { Note("the stock app panel is not available"); Close(); return; }
            StockAppUI.Click(appLauncherButton);   // open it the way a click does (closes other stock app panels)
        }

        private static void Note(string s) => Debug.LogWarning($"[{ShipyardVersion.Name}] job app: {s}");

        private void Build()
        {
            if (appFrame != null) return;
            if (!StockAppUI.TryGet(out var framePrefab, out var listPrefab)) return;
            appFrame = Instantiate(framePrefab).GetComponent<GenericAppFrame>();
            appFrame.Setup(appLauncherButton, "KSPShipyardJob", "Shipyard", ShipyardApp.Width, ShipyardApp.Height);
            appFrame.AddGlobalInputDelegate(MouseInput_PointerEnter, MouseInput_PointerExit);
            ApplicationLauncher.Instance.AddOnRepositionCallback(appFrame.Reposition);
            list = Instantiate(listPrefab).GetComponent<GenericCascadingList>();
            list.Setup(appFrame.scrollList);
            list.transform.SetParent(ApplicationLauncher.Instance.appSpace, false);

            var header = list.CreateHeader(StockAppUI.Header("Construction: " + Job.ShipName), out var button, scaleBg: true);
            var bodies = new List<UIListItem>();
            foreach (var key in new[] { "status", "work", "engineers", "parts", "charged", "cancel", "close" })
            {
                var li = list.CreateBodyKeyValueAutofit("", "");
                rows[key] = new[] { li.GetTextElement("keyRich"), li.GetTextElement("valueRich") };
                bodies.Add(li);
                if (key == "cancel" || key == "close")
                {
                    var b = li.gameObject.GetComponent<Button>() ?? li.gameObject.AddComponent<Button>();
                    if (key == "cancel") { CancelButton = b; b.onClick.AddListener(() => { var sc = ShipyardScenario.Instance; if (sc != null && sc.CanCancel(Job, out _)) sc.RequestCancel(Job); }); }
                    else { CloseButton = b; b.onClick.AddListener(Close); }
                }
            }
            list.ruiList.AddCascadingItem(header, list.CreateFooter(), bodies, button);
            appFrame.gameObject.SetActive(IsShowing);
            Refresh();
            Log("window for '" + Job.ShipName + "' built from the stock app frame");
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
            var sc = ShipyardScenario.Instance;
            // Gone with its job, outside flight, and never while the design view hosts the editor.
            if (sc == null || !sc.Jobs.Contains(Job) || !HighLogic.LoadedSceneIsFlight || EditorHost.Hosting) { Close(); return; }
            if (!PanelShown || Time.unscaledTime < nextRefresh) return;
            nextRefresh = Time.unscaledTime + 0.25f;
            Refresh();
        }

        private void Set(string key, string k, string v)
        {
            if (!rows.TryGetValue(key, out var t)) return;
            if (t[0] != null) t[0].text = k;
            if (t[1] != null) t[1].text = v;
        }

        private static string Grey(string s) => "<color=" + XKCDColors.HexFormat.KSPNeutralUIGrey + ">" + s + "</color>";

        public void Refresh()
        {
            var j = Job;
            if (j == null || rows.Count == 0) return;
            string F(double v, string f) => v.ToString(f, CultureInfo.InvariantCulture);
            Set("status", "Status:", ShipyardScenario.StatusText(j));
            Set("work", "Work:", F(j.WorkDone, "F1") + " / " + F(j.WorkRequired, "F1") + " engineer-h");
            Set("engineers", "Engineers aboard:", j.Engineers + " (" + F(j.Rate, "F1") + " work-h/h)");
            Set("parts", "Parts:", j.PartCount + ", dry mass " + F(j.DryMass, "F3") + " t");
            Set("charged", "Charged:", j.Ledger.Count > 0 ? string.Join("\n", j.Ledger.OrderBy(k => k.Key).Select(k => k.Key + " " + F(k.Value, "F1")).ToArray()) : "nothing yet");
            string why = "";
            bool can = ShipyardScenario.Instance != null && ShipyardScenario.Instance.CanCancel(j, out why);
            Set("cancel", can ? "<color=#FF7359>Cancel construction</color>" : Grey("Cancel construction"), can ? Grey("(click)") : Grey(why));
            Set("close", "Close", Grey("(click)"));
            var sb = new System.Text.StringBuilder();
            foreach (var kv in rows) sb.Append(kv.Value[0]?.text).Append(" = ").Append(kv.Value[1]?.text).Append('\n');
            Text = sb.ToString();
        }
    }
}
