using System.Collections.Generic;
using System.Linq;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>Flight-scene controller. M2: draws the build area of one port and lists its problems.</summary>
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class ShipyardFlight : MonoBehaviour
    {
        /// <summary>Height (m) the ground prism is drawn to; the real top is groundBuildHeight.</summary>
        public const double GroundDisplayHeight = BuildAreaVisual.GroundDisplayHeight;
        private const float RefreshInterval = 0.5f;

        public static Color OrbitalColor => BuildAreaVisual.OrbitalColor;
        public static Color GroundColor => BuildAreaVisual.GroundColor;

        public static ShipyardFlight Instance { get; private set; }

        public ModuleShipyardPort ShownPort { get; private set; }
        public BuildAreaReport Report { get; private set; }

        private float nextRefresh;
        private string lastLogged;
        private string lastGeometryKey;
        private GameObject root;
        private readonly List<Part> highlighted = new List<Part>();

        private void Awake() { Instance = this; }

        /// <summary>A game saved with the design view open (PLAN §3): freeze as soon as the vessel is there, then reopen it with the design.</summary>
        private System.Collections.IEnumerator Start()
        {
            var o = ShipyardScenario.Instance?.PendingReopen;
            if (o == null) yield break;
            float t0 = Time.realtimeSinceStartup;
            ModuleShipyardPort port = null;
            while (Time.realtimeSinceStartup - t0 < 120)
            {
                var v = FlightGlobals.ActiveVessel;
                if (v != null && !v.packed && v.persistentId == o.VesselPersistentId)
                {
                    port = v.FindPartModulesImplementing<ModuleShipyardPort>().FirstOrDefault(m => m.part.persistentId == o.PortPartPersistentId);
                    break;
                }
                yield return null;
            }
            if (ShipyardScenario.Instance != null) ShipyardScenario.Instance.PendingReopen = null;
            if (port == null)
            {
                Debug.LogWarning($"[{ShipyardVersion.Name}] reopen: build port {o.PortPartPersistentId} not found on the active vessel; design view not reopened");
                yield break;
            }
            if (!FlightDriver.Pause) { FlightDriver.SetPause(true, false); EditorHost.PausedForReopen = true; }
            port.designInSPH = o.Sph;
            port.UpdateEvents();
            Debug.Log($"[{ShipyardVersion.Name}] reopen: re-frozen after {Time.realtimeSinceStartup - t0:F1} s; reopening the design view with {(o.Design != null ? o.Design.GetNodes("PART").Length : 0)} part(s)");
            if (!DesignSession.Enter(port, o.Design))
                Debug.LogWarning($"[{ShipyardVersion.Name}] reopen: the design view could not be reopened");
        }

        private void OnDestroy()
        {
            Hide();
            if (Instance == this) Instance = null;
        }

        public void Show(ModuleShipyardPort port)
        {
            if (ShownPort != null && ShownPort != port) Hide();
            ShownPort = port;
            lastLogged = null;
            lastGeometryKey = null;
            nextRefresh = 0;
            Refresh();
        }

        public void Hide()
        {
            var old = ShownPort;
            ShownPort = null;
            Report = null;
            ClearVisuals();
            if (old != null)
            {
                old.UpdateEvents();
                Debug.Log($"[{ShipyardVersion.Name}] build area hidden");
            }
        }

        private void Update()
        {
            if (ShownPort == null) return;
            if (ShownPort.vessel == null || ShownPort.part == null || !ShownPort.vessel.loaded) { Hide(); return; }
            if (Time.unscaledTime >= nextRefresh) Refresh();
        }

        public void Refresh()
        {
            nextRefresh = Time.unscaledTime + RefreshInterval;
            Report = BuildAreaCollector.Collect(ShownPort, ShipyardConfig.Settings);
            var summary = Report.Summary();
            if (summary != lastLogged)
            {
                lastLogged = summary;
                Debug.Log($"[{ShipyardVersion.Name}] build area of {ShownPort.part.partInfo.name} on '{ShownPort.vessel.vesselName}': {summary}");
            }
            UpdateVisuals();
        }

        // ---- drawing ----

        private string GeometryKey()
        {
            var r = Report;
            if (!r.Ok) return "fail" + r.Markers.Count;
            return r.Mode + ":" + string.Join(";", r.Points.Select(p => $"{p.X:F2},{p.Y:F2},{p.Z:F2}"));
        }

        private void UpdateVisuals()
        {
            UpdateHighlights();
            var key = GeometryKey();
            if (key != lastGeometryKey)
            {
                lastGeometryKey = key;
                RebuildMeshes();
            }
            if (root != null)
            {
                // Parented to the port part so it follows the vessel between refreshes.
                root.transform.SetPositionAndRotation(Report.FramePosition, Report.FrameRotation);
            }
        }

        private void RebuildMeshes()
        {
            ClearMeshes();
            var r = Report;
            root = BuildAreaVisual.Create("KSPShipyard BuildArea", r.Mode, r.Points, r.Ok ? r.Result.Volume : null);
            root.transform.SetParent(ShownPort.part.transform, false);
            root.transform.SetPositionAndRotation(r.FramePosition, r.FrameRotation);
        }

        private void UpdateHighlights()
        {
            var want = new HashSet<Part>(Report.Markers.Select(m => m.part));
            foreach (var p in highlighted.ToList())
                if (p == null || !want.Contains(p)) { Unhighlight(p); highlighted.Remove(p); }
            Color c = Report.Mode == BuildMode.Ground ? GroundColor : OrbitalColor;
            foreach (var p in want)
            {
                if (highlighted.Contains(p)) continue;
                p.SetHighlightColor(c);
                p.SetHighlightType(Part.HighlightType.AlwaysOn);
                p.SetHighlight(true, false);
                highlighted.Add(p);
            }
        }

        private static void Unhighlight(Part p)
        {
            if (p == null) return;
            p.SetHighlightType(Part.HighlightType.OnMouseOver);
            p.SetHighlight(false, false);
            p.SetHighlightDefault();
        }

        private void ClearMeshes()
        {
            BuildAreaVisual.Destroy(root);
            root = null;
        }

        private void ClearVisuals()
        {
            ClearMeshes();
            foreach (var p in highlighted) Unhighlight(p);
            highlighted.Clear();
            lastGeometryKey = null;
        }

        // ---- problem list ----

        private GUIStyle boxStyle, labelStyle, problemStyle, noteStyle;

        private void OnGUI()
        {
            if (EditorHost.Hosting) return;
            var r = Report;
            if (ShownPort == null || r == null) return;
            if (boxStyle == null)
            {
                boxStyle = new GUIStyle(GUI.skin.box) { padding = new RectOffset(10, 10, 8, 8) };
                labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 14, wordWrap = true };
                labelStyle.normal.textColor = Color.white;
                problemStyle = new GUIStyle(labelStyle);
                problemStyle.normal.textColor = new Color(1f, 0.45f, 0.35f);
                noteStyle = new GUIStyle(labelStyle);
                noteStyle.normal.textColor = new Color(0.8f, 0.8f, 0.8f);
            }
            GUILayout.BeginArea(new Rect(20, 90, 460, 400));
            GUILayout.BeginVertical(boxStyle);
            string title = r.Mode == BuildMode.Orbital ? "Orbital build area" : r.Mode == BuildMode.Ground ? "Ground build area" : "Build area";
            GUILayout.Label($"<b>{title}</b>  ({ShownPort.part.partInfo.title})", labelStyle);
            if (r.Mode == BuildMode.Ground)
                GUILayout.Label($"Markers: {r.Markers.Count} ({r.CraftMarkers} on craft, {r.PlacedMarkers} placed)", labelStyle);
            else if (r.Mode == BuildMode.Orbital)
                GUILayout.Label($"Markers: {r.Markers.Count} on craft", labelStyle);
            if (r.Ok)
            {
                if (r.Result.Volume is OrbitalHull oh)
                    GUILayout.Label($"Hull: {oh.Hull.FaceCount} faces", labelStyle);
                else if (r.Result.Volume is GroundPrism gp)
                    GUILayout.Label($"Area: {Area(gp.Polygon):F0} m², up to {gp.TopHeight - gp.LowestMarkerHeight:F0} m (drawn to {GroundDisplayHeight:F0} m)", labelStyle);
            }
            foreach (var p in r.Problems) GUILayout.Label("• " + p, problemStyle);
            foreach (var n in r.Notes) GUILayout.Label(n, noteStyle);
            if (r.Ok && r.Problems.Count == 0) GUILayout.Label("No problems.", labelStyle);
            GUILayout.EndVertical();
            GUILayout.EndArea();
        }

        private static double Area(IReadOnlyList<Vec2> poly)
        {
            double a = 0;
            for (int i = 0; i < poly.Count; i++)
            {
                var p = poly[i]; var q = poly[(i + 1) % poly.Count];
                a += p.X * q.Y - q.X * p.Y;
            }
            return System.Math.Abs(a) / 2;
        }
    }
}
