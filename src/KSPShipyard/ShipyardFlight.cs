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
        private GameObject upArrow;
        private bool upArrowSideways;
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
            if (o.Refit != null) RefitState.Resume(port, o.Refit);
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
            // No panel in flight: the outline is the information. A real problem gets a brief stock screen message.
            if (Report != null && !Report.Ok) ScreenMessages.PostScreenMessage(Report.Problems.Count > 0 ? string.Join("\n", Report.Problems) : Loc.T("#KSPShipyard_AreaInvalid"), 5f, ScreenMessageStyle.UPPER_CENTER);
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
            // While the design view is open it draws its own build area; flight's stays shown (ShownPort kept) but hidden
            // until the editor closes.
            if (EditorHost.Hosting) { SetHiddenForEditor(true); return; }
            SetHiddenForEditor(false);
            if (Time.unscaledTime >= nextRefresh) Refresh();
        }

        public void Refresh()
        {
            nextRefresh = Time.unscaledTime + RefreshInterval;
            bool wasPending = Report != null && Report.Flood != null && Report.Flood.Pending;
            Report = BuildAreaCollector.Collect(ShownPort, ShipyardConfig.Settings);
            // A Flood area computed after Show: its problem gets the message Show would have posted.
            if (wasPending && !Report.Ok && !(Report.Flood != null && Report.Flood.Pending) && Report.Problems.Count > 0)
                ScreenMessages.PostScreenMessage(string.Join("\n", Report.Problems), 5f, ScreenMessageStyle.UPPER_CENTER);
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
            if (!r.Ok && r.Flood == null) return "fail" + r.Markers.Count;
            return r.VisualKey;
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
            // The design view's up for the port's Build direction.
            if (upArrow == null || upArrowSideways != ShownPort.buildSideways)
            {
                BuildAreaVisual.Destroy(upArrow);
                upArrowSideways = ShownPort.buildSideways;
                upArrow = BuildAreaVisual.CreateUpArrow(upArrowSideways);
                upArrow.transform.SetParent(ShownPort.part.transform, false);
            }
            upArrow.transform.SetPositionAndRotation(Report.FramePosition, Report.FrameRotation);
        }

        private void RebuildMeshes()
        {
            ClearMeshes();
            var r = Report;
            root = BuildAreaVisual.Create("KSPShipyard BuildArea", r.Mode, r.LampPoints, r.Ok ? r.Result.Volume : r.Flood?.Volume, flood: r.Flood);
            root.transform.SetParent(ShownPort.part.transform, false);
            root.transform.SetPositionAndRotation(r.FramePosition, r.FrameRotation);
        }

        private void UpdateHighlights()
        {
            var want = new HashSet<Part>(Report.Markers.Select(m => m.part));
            foreach (var p in highlighted.ToList())
                if (p == null || !want.Contains(p)) { Unhighlight(p); highlighted.Remove(p); }
            Color c = BuildAreaVisual.ColorFor(Report.Mode);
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

        /// <summary>True while the flight outline is hidden because the design view is open (for checks).</summary>
        public bool HiddenForEditor { get; private set; }

        private void SetHiddenForEditor(bool hide)
        {
            if (HiddenForEditor == hide) return;
            HiddenForEditor = hide;
            if (root != null) root.SetActive(!hide);
            if (upArrow != null) upArrow.SetActive(!hide);
            if (hide)
            {
                foreach (var p in highlighted) Unhighlight(p);
                highlighted.Clear();
            }
            else nextRefresh = 0;   // highlights come back with the next refresh
            Debug.Log($"[{ShipyardVersion.Name}] flight build area {(hide ? "hidden while the design view is open" : "shown again")}");
        }

        private void ClearMeshes()
        {
            BuildAreaVisual.Destroy(root);
            root = null;
        }

        private void ClearArrow()
        {
            BuildAreaVisual.Destroy(upArrow);
            upArrow = null;
        }

        private void ClearVisuals()
        {
            ClearMeshes();
            ClearArrow();
            foreach (var p in highlighted) Unhighlight(p);
            highlighted.Clear();
            lastGeometryKey = null;
        }

        internal static double Area(IReadOnlyList<Vec2> poly)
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
