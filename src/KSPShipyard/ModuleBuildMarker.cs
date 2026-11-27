using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using KSPShipyard.Geometry;
using KSP.Localization;
using UnityEngine;

namespace KSPShipyard
{
    public enum MarkerType { None, Orbital, Ground, Flood }

    /// <summary>A build-area marker, added by ModuleManager to the stock EVA work lamps (groundLight1, groundLight2) and
    /// to the hidden legacy marker parts. Its type is a part-menu setting (None: a plain lamp). Its point is the
    /// <c>markerPoint</c> transform, or the part position.</summary>
    public class ModuleBuildMarker : PartModule
    {
        /// <summary>The marker type (None, Ground, Orbital or Flood), saved with the part and set from the part menu.
        /// guiActiveUnfocused: a lamp placed from EVA is its own vessel, never the active one, and the part menu of a
        /// part on an unfocused vessel shows only unfocused fields.</summary>
        [KSPField(isPersistant = true, guiActive = true, guiActiveEditor = true, guiActiveUnfocused = true, guiName = "#KSPShipyard_MarkerType")]
        [UI_ChooseOption(scene = UI_Scene.All, options = new[] { "None", "Ground", "Orbital", "Flood" })]
        public string markerType = "None";

        [KSPField]
        public string markerTransformName = "markerPoint";

        private Transform markerTransform;

        public MarkerType Type => Parse(markerType);

        static MarkerType Parse(string s) =>
            string.Equals(s, "Ground", StringComparison.OrdinalIgnoreCase) ? MarkerType.Ground
            : string.Equals(s, "Orbital", StringComparison.OrdinalIgnoreCase) ? MarkerType.Orbital
            : string.Equals(s, "Flood", StringComparison.OrdinalIgnoreCase) ? MarkerType.Flood : MarkerType.None;

        /// <summary>Marker point in world space.</summary>
        public Vector3 WorldPoint => markerTransform != null ? markerTransform.position : part.transform.position;

        /// <summary>Flood marker: the stored result of its last Scan Volume, in this part's frame (saved with the part).</summary>
        public FloodResult Scan { get; private set; }
        /// <summary>Changes with every stored scan.</summary>
        public int ScanId { get; private set; }
        public bool Scanning { get; private set; }
        private volatile FloodResult scanFinished;

        /// <summary>Flood marker: fills the space around it once and stores it; the build area uses it until the next scan.</summary>
        [KSPEvent(guiActive = true, guiActiveEditor = true, guiName = "#KSPShipyard_ScanVolume")]
        public void ScanVolume()
        {
            if (Scanning || Type != MarkerType.Flood) return;
            IList<Part> parts = HighLogic.LoadedSceneIsEditor ? (EditorLogic.fetch != null && EditorLogic.fetch.ship != null ? EditorLogic.fetch.ship.parts : null) : vessel != null ? vessel.parts : null;
            if (parts == null) return;
            Scanning = true;
            FloodArea.Scan(this, parts, ShipyardConfig.Settings, r => scanFinished = r);
        }

        private void PickUpScan()
        {
            var r = scanFinished;
            if (r == null) return;
            scanFinished = null;
            Scanning = false;
            Scan = r;
            ScanId = FloodArea.NextId();
            Debug.Log($"[{ShipyardVersion.Name}] flood scan of {part.partInfo.name}: {r.Problem}{(r.Region != null ? $", {r.Region.Count} voxels ({r.Region.Volume:F1} m3)" : "")}{(r.Problem != FloodProblem.None ? " at " + r.LeakPoint : "")}; {r.Milliseconds:F0} ms on a worker thread");
            string msg = r.Ok ? Localizer.Format("#KSPShipyard_ScanDone", r.Region.Volume.ToString("F1"))
                : r.Problem == FloodProblem.Leak ? Localizer.Format("#KSPShipyard_FloodLeak", ShipyardConfig.Settings.FloodMaxSize.ToString("F0"))
                : Localizer.Format("#KSPShipyard_FloodBlocked");
            ScreenMessages.PostScreenMessage(msg, 4f, ScreenMessageStyle.UPPER_CENTER);
        }

        private static string Fmt(Vec3 v) => string.Format(CultureInfo.InvariantCulture, "{0:R},{1:R},{2:R}", v.X, v.Y, v.Z);
        private static Vec3 ParseVec(string s)
        {
            var a = s.Split(',');
            return new Vec3(double.Parse(a[0], CultureInfo.InvariantCulture), double.Parse(a[1], CultureInfo.InvariantCulture), double.Parse(a[2], CultureInfo.InvariantCulture));
        }

        public override void OnSave(ConfigNode node)
        {
            var sc = Scan;
            if (sc == null) return;
            var n = node.AddNode("FLOOD_SCAN");
            n.AddValue("problem", sc.Problem.ToString());
            n.AddValue("leakPoint", Fmt(sc.LeakPoint));
            if (sc.LeakPath != null && sc.LeakPath.Count > 0) n.AddValue("leakPath", string.Join(";", sc.LeakPath.Select(Fmt).ToArray()));
            if (sc.Region != null) n.AddValue("region", sc.Region.Serialize());
        }

        public override void OnLoad(ConfigNode node)
        {
            var n = node.GetNode("FLOOD_SCAN");
            if (n == null) return;
            try
            {
                var sc = new FloodResult { Problem = (FloodProblem)Enum.Parse(typeof(FloodProblem), n.GetValue("problem")), LeakPoint = ParseVec(n.GetValue("leakPoint")) };
                var lp = n.GetValue("leakPath");
                if (!string.IsNullOrEmpty(lp)) sc.LeakPath = lp.Split(';').Select(ParseVec).ToList();
                var rg = n.GetValue("region");
                if (!string.IsNullOrEmpty(rg)) sc.Region = FloodRegion.Deserialize(rg);
                if (sc.Problem == FloodProblem.None && sc.Region == null) return;
                Scan = sc;
                ScanId = FloodArea.NextId();
            }
            catch (Exception e) { Debug.LogWarning($"[{ShipyardVersion.Name}] flood scan of {part.partInfo?.name} not loaded: {e.Message}"); }
        }

        public override void OnStart(StartState state)
        {
            markerTransform = part.FindModelTransform(markerTransformName);
            markerType = Type.ToString();   // normalise saved values
            var f = Fields[nameof(markerType)];
            var names = new[] { MarkerType.None, MarkerType.Ground, MarkerType.Orbital, MarkerType.Flood }.Select(TypeName).ToArray();
            if (f.uiControlEditor is UI_ChooseOption ce) ce.display = names;
            if (f.uiControlFlight is UI_ChooseOption cf) cf.display = names;
        }

        public void Update()
        {
            PickUpScan();
            var ev = Events[nameof(ScanVolume)];
            bool show = Type == MarkerType.Flood && !EditorHost.Hosting && !Scanning;
            if (ev != null && (ev.guiActive != show || ev.guiActiveEditor != show)) { ev.guiActive = show; ev.guiActiveEditor = show; }
        }

        public static string TypeName(MarkerType t) =>
            Localizer.Format(t == MarkerType.Ground ? "#KSPShipyard_MarkerType_Ground" : t == MarkerType.Flood ? "#KSPShipyard_MarkerType_Flood"
                : t == MarkerType.Orbital ? "#KSPShipyard_MarkerType_Orbital" : "#KSPShipyard_MarkerType_None");

        public override string GetInfo() => Localizer.Format("#KSPShipyard_MarkerInfo");
    }
}
