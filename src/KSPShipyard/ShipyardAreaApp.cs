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
    /// The flight build-area panel ("Show build area"): the area's mode, markers, size, problems and notes, in the same stock
    /// app frame and cascading list as Engineer's Report and the job window, shown where stock app panels open with no
    /// launcher button. It exists while the build area is shown; its Hide row hides the build area.
    /// </summary>
    public class ShipyardAreaApp : MonoBehaviour
    {
        public static ShipyardAreaApp Instance { get; private set; }

        private GenericAppFrame appFrame;
        private GenericCascadingList list;
        private readonly Dictionary<string, TextMeshProUGUI[]> rows = new Dictionary<string, TextMeshProUGUI[]>();
        private float nextRefresh;
        private bool closing;

        public string Text { get; private set; } = "";
        public bool PanelShown => appFrame != null && appFrame.gameObject.activeInHierarchy;
        public GenericAppFrame Frame => appFrame;
        public Button CloseButton { get; private set; }

        public static void Open()
        {
            if (Instance != null && !Instance.closing) return;
            ShipyardJobApp.Instance?.Close();
            var go = new GameObject("KSPShipyard area panel");
            var app = go.AddComponent<ShipyardAreaApp>();
            app.Build();
            if (app.appFrame == null) { Debug.LogWarning($"[{ShipyardVersion.Name}] area app: the stock app panel is not available"); app.Close(); }
        }

        public void Close()
        {
            if (closing) return;
            closing = true;
            if (Instance == this) Instance = null;
            Destroy(gameObject);
        }

        private void Awake() { Instance = this; }

        private void Build()
        {
            if (appFrame != null) return;
            if (!StockAppUI.CreatePanel("KSPShipyardArea", "Shipyard", ShipyardApp.Width, ShipyardApp.Height, out appFrame, out list)) return;
            StockAppUI.HoverLock(appFrame);
            var header = list.CreateHeader(StockAppUI.Header("Build area"), out var button, scaleBg: true);
            var bodies = new List<UIListItem>();
            foreach (var key in new[] { "port", "mode", "markers", "size", "problems", "notes", "close" })
            {
                var li = list.CreateBodyKeyValueAutofit("", "");
                rows[key] = new[] { li.GetTextElement("keyRich"), li.GetTextElement("valueRich") };
                bodies.Add(li);
                if (key == "close")
                {
                    CloseButton = li.gameObject.GetComponent<Button>() ?? li.gameObject.AddComponent<Button>();
                    CloseButton.onClick.AddListener(() => ShipyardFlight.Instance?.Hide());
                }
            }
            list.ruiList.AddCascadingItem(header, list.CreateFooter(), bodies, button);
            appFrame.gameObject.SetActive(true);
            Refresh();
            Debug.Log($"[{ShipyardVersion.Name}] area app: built from the stock app frame ({StockAppUI.Source}), no launcher button");
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            StockAppUI.HoverUnlock();
            if (appFrame != null) Destroy(appFrame.gameObject);
            if (list != null) Destroy(list.gameObject);
        }

        private void Update()
        {
            var f = ShipyardFlight.Instance;
            if (f == null || f.ShownPort == null || !HighLogic.LoadedSceneIsFlight || EditorHost.Hosting) { Close(); return; }
            if (!PanelShown || Time.unscaledTime < nextRefresh) return;
            nextRefresh = Time.unscaledTime + 0.5f;
            Refresh();
        }

        private void Set(string key, string k, string v)
        {
            if (!rows.TryGetValue(key, out var t)) return;
            if (t[0] != null) t[0].text = k;
            if (t[1] != null) t[1].text = v;
        }

        private static string Grey(string s) => "<color=" + XKCDColors.HexFormat.KSPNeutralUIGrey + ">" + s + "</color>";
        private const string ProblemColor = "#FF7359";

        public void Refresh()
        {
            var f = ShipyardFlight.Instance;
            var r = f?.Report;
            if (r == null || f.ShownPort == null || rows.Count == 0) return;
            Set("port", "Port:", f.ShownPort.part.partInfo.title);
            Set("mode", "Mode:", r.Mode == BuildMode.Orbital ? "Orbital" : r.Mode == BuildMode.Ground ? "Ground" : "None");
            Set("markers", "Markers:", r.Mode == BuildMode.Ground ? $"{r.Markers.Count} ({r.CraftMarkers} on craft, {r.PlacedMarkers} placed)" : r.Markers.Count + " on craft");
            string size = "-";
            if (r.Ok && r.Result.Volume is OrbitalHull oh) size = "hull, " + oh.Hull.FaceCount + " faces";
            else if (r.Ok && r.Result.Volume is GroundPrism gp)
                size = ShipyardFlight.Area(gp.Polygon).ToString("F0", CultureInfo.InvariantCulture) + " m², up to "
                    + (gp.TopHeight - gp.LowestMarkerHeight).ToString("F0", CultureInfo.InvariantCulture) + " m";
            Set("size", "Area:", size);
            Set("problems", "Problems:", r.Problems.Count > 0
                ? "<color=" + ProblemColor + ">" + string.Join("\n", r.Problems.Select(p => "• " + p).ToArray()) + "</color>"
                : (r.Ok ? "none" : "<color=" + ProblemColor + ">no build area</color>"));
            Set("notes", "Notes:", r.Notes.Count > 0 ? Grey(string.Join("\n", r.Notes.ToArray())) : Grey("-"));
            Set("close", "Hide build area", Grey("(click)"));
            var sb = new System.Text.StringBuilder();
            foreach (var kv in rows) sb.Append(kv.Value[0]?.text).Append(" = ").Append(kv.Value[1]?.text).Append('\n');
            Text = sb.ToString();
        }
    }
}
