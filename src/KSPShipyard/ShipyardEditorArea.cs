using System.Collections.Generic;
using System.Linq;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>
    /// The stock VAB/SPH (not the hosted design view): a build port's *Show build area* previews the build area its craft's
    /// markers make, as it would look in flight (PLAN §7.1). Orbital markers make the orbital hull; ground markers on the craft
    /// make the ground prism (placed ground markers only exist in flight), up being the editor's up. A craft with both kinds
    /// shows both. Outline only, no panels; a problem gets a brief stock screen message, as in flight.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.EditorAny, false)]
    public class ShipyardEditorArea : MonoBehaviour
    {
        private const float RefreshInterval = 0.25f;
        public static ShipyardEditorArea Instance { get; private set; }

        public ModuleShipyardPort ShownPort { get; private set; }
        /// <summary>The reports drawn (one per marker type on the craft), for checks.</summary>
        public readonly List<BuildAreaReport> Reports = new List<BuildAreaReport>();
        /// <summary>The drawn outlines (for checks): one per report.</summary>
        public readonly List<GameObject> Visuals = new List<GameObject>();

        private float nextRefresh;
        private string lastKey, lastLogged;
        private readonly List<Part> highlighted = new List<Part>();

        private void Awake()
        {
            if (EditorHost.Hosting) { Destroy(this); return; }   // the hosted design view draws its own area
            Instance = this;
            GameEvents.onEditorShipModified.Add(OnShipModified);
        }

        private void OnDestroy()
        {
            GameEvents.onEditorShipModified.Remove(OnShipModified);
            Hide();
            if (Instance == this) Instance = null;
        }

        private void OnShipModified(ShipConstruct _) => nextRefresh = 0;

        public static bool Usable => HighLogic.LoadedSceneIsEditor && !EditorHost.Hosting && Instance != null;

        public void Show(ModuleShipyardPort port)
        {
            if (ShownPort != null && ShownPort != port) Hide();
            ShownPort = port;
            lastKey = null; lastLogged = null;
            Refresh();
            var problems = Reports.Where(r => !r.Ok).SelectMany(r => r.Problems).ToList();
            if (Reports.Count == 0) problems.Add(Loc.T("#KSPShipyard_EditorNoMarkers"));
            if (problems.Count > 0) ScreenMessages.PostScreenMessage(string.Join("\n", problems.ToArray()), 5f, ScreenMessageStyle.UPPER_CENTER);
            port.UpdateEvents();
        }

        public void Hide()
        {
            var old = ShownPort;
            ShownPort = null;
            Clear();
            Reports.Clear();
            if (old != null)
            {
                old.UpdateEvents();
                Debug.Log($"[{ShipyardVersion.Name}] editor build area hidden");
            }
        }

        private void Update()
        {
            if (ShownPort == null) return;
            var el = EditorLogic.fetch;
            if (ShownPort.part == null || el == null || el.ship == null || !el.ship.parts.Contains(ShownPort.part)) { Hide(); return; }
            if (Time.unscaledTime >= nextRefresh) Refresh();
        }

        private void Refresh()
        {
            nextRefresh = Time.unscaledTime + RefreshInterval;
            var el = EditorLogic.fetch;
            var parts = el != null && el.ship != null ? el.ship.parts : new List<Part>();
            Reports.Clear();
            foreach (var mode in new[] { BuildMode.Orbital, BuildMode.Ground })
            {
                var r = BuildAreaCollector.CollectEditor(ShownPort, parts, mode, ShipyardConfig.Settings);
                if (r.Markers.Count == 0) continue;
                if (!r.Ok)
                {
                    string kind = Loc.T(mode == BuildMode.Orbital ? "#KSPShipyard_KindOrbital" : "#KSPShipyard_KindGround");
                    string need = Loc.T(mode == BuildMode.Orbital ? "#KSPShipyard_NeedOrbital" : "#KSPShipyard_NeedGround");
                    r.Problems.Add(r.Result.Problem == BuildAreaProblem.TooFewPoints ? Loc.T("#KSPShipyard_TooFew", kind, r.Markers.Count, need)
                        : r.Result.Problem == BuildAreaProblem.Degenerate ? Loc.T("#KSPShipyard_Degenerate", kind, r.Result.Message, need) : r.Result.Message);
                }
                Reports.Add(r);
            }
            var summary = string.Join(" / ", Reports.Select(r => r.Summary()).ToArray());
            if (summary != lastLogged)
            {
                lastLogged = summary;
                Debug.Log($"[{ShipyardVersion.Name}] editor build area of {ShownPort.part.partInfo.name}: {(Reports.Count == 0 ? "no markers on the craft" : summary)}");
            }
            var key = string.Join("|", Reports.Select(r => r.Mode + ":" + string.Join(";", r.Points.Select(p => $"{p.X:F2},{p.Y:F2},{p.Z:F2}").ToArray())).ToArray());
            if (key != lastKey)
            {
                lastKey = key;
                ClearVisuals();
                foreach (var r in Reports)
                {
                    var go = BuildAreaVisual.Create("KSPShipyard editor build area " + r.Mode, r.Mode, r.Points, r.Ok ? r.Result.Volume : null);
                    go.transform.SetParent(ShownPort.part.transform, false);
                    Visuals.Add(go);
                }
            }
            for (int i = 0; i < Visuals.Count && i < Reports.Count; i++)
                if (Visuals[i] != null) Visuals[i].transform.SetPositionAndRotation(Reports[i].FramePosition, Reports[i].FrameRotation);
            Highlight();
        }

        private void Highlight()
        {
            var want = new Dictionary<Part, Color>();
            foreach (var r in Reports)
                foreach (var m in r.Markers) if (m != null && m.part != null) want[m.part] = BuildAreaVisual.ColorFor(r.Mode);
            foreach (var p in highlighted.ToList())
                if (p == null || !want.ContainsKey(p)) { Unhighlight(p); highlighted.Remove(p); }
            foreach (var kv in want)
            {
                if (highlighted.Contains(kv.Key) || kv.Key == EditorLogic.SelectedPart) continue;
                kv.Key.SetHighlightColor(kv.Value);
                kv.Key.SetHighlightType(Part.HighlightType.AlwaysOn);
                kv.Key.SetHighlight(true, false);
                highlighted.Add(kv.Key);
            }
        }

        private static void Unhighlight(Part p)
        {
            if (p == null) return;
            p.SetHighlightType(Part.HighlightType.OnMouseOver);
            p.SetHighlight(false, false);
            p.SetHighlightDefault();
        }

        private void ClearVisuals()
        {
            foreach (var v in Visuals) BuildAreaVisual.Destroy(v);
            Visuals.Clear();
        }

        private void Clear()
        {
            ClearVisuals();
            foreach (var p in highlighted) Unhighlight(p);
            highlighted.Clear();
            lastKey = null;
        }
    }
}
