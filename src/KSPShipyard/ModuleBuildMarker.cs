using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using KSPShipyard.Geometry;
using KSP.Localization;
using UnityEngine;

namespace KSPShipyard
{
    public enum MarkerType { Orbital, Ground, Flood }

    /// <summary>A build-area marker. Its point is the <c>markerPoint</c> transform, or the part position.</summary>
    public class ModuleBuildMarker : PartModule
    {
        /// <summary>The marker type. Saved with the part; a B9PartSwitch module named by
        /// <see cref="switchModuleID"/> overrides it with the name of its active subtype (Ground or Orbital).</summary>
        [KSPField(isPersistant = true)]
        public string markerType = "Orbital";

        /// <summary>moduleID of the ModuleB9PartSwitch whose active subtype is the marker type. Empty: fixed type.</summary>
        [KSPField]
        public string switchModuleID = "";

        [KSPField] public float groundR = 1f, groundG = 0.55f, groundB = 0.1f;
        [KSPField] public float orbitalR = 0.2f, orbitalG = 0.9f, orbitalB = 1f;
        [KSPField] public float floodR = 0.35f, floodG = 1f, floodB = 0.35f;

        [KSPField]
        public string markerTransformName = "markerPoint";

        [KSPField(guiActive = true, guiActiveEditor = true, guiName = "#KSPShipyard_MarkerType")]
        public string markerTypeDisplay = "";

        private Transform markerTransform;
        private PartModule switchModule;
        private MarkerType? appliedType;
        private bool modulesStarted;

        public MarkerType Type
        {
            get
            {
                var sub = SubtypeName();
                if (!string.IsNullOrEmpty(sub)) return Parse(sub);
                return Parse(markerType);
            }
        }

        static MarkerType Parse(string s) =>
            string.Equals(s, "Ground", StringComparison.OrdinalIgnoreCase) ? MarkerType.Ground
            : string.Equals(s, "Flood", StringComparison.OrdinalIgnoreCase) ? MarkerType.Flood : MarkerType.Orbital;

        /// <summary>Name of the active subtype of the switch module, read by reflection (B9PartSwitch is not referenced).</summary>
        string SubtypeName()
        {
            if (string.IsNullOrEmpty(switchModuleID) || part == null) return null;
            if (switchModule == null)
            {
                foreach (var m in part.Modules)
                    if (m != null && m.moduleName == "ModuleB9PartSwitch" && (m.GetType().GetField("moduleID")?.GetValue(m) as string) == switchModuleID)
                    { switchModule = m; break; }
                if (switchModule == null) return null;
            }
            try { return switchModule.GetType().GetProperty("CurrentSubtypeName")?.GetValue(switchModule, null) as string; }
            catch (Exception) { return null; }
        }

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
            Refresh();
        }

        public override void OnStartFinished(StartState state) { modulesStarted = true; }

        // The subtype can change at any time (editor switch, B9 start-up order), so follow it.
        public void Update()
        {
            Refresh();
            PickUpScan();
            var ev = Events[nameof(ScanVolume)];
            bool show = Type == MarkerType.Flood && !EditorHost.Hosting && !Scanning;
            if (ev != null && (ev.guiActive != show || ev.guiActiveEditor != show)) { ev.guiActive = show; ev.guiActiveEditor = show; }
        }

        void Refresh()
        {
            var t = Type;
            if (appliedType == t) return;
            markerType = t.ToString();
            markerTypeDisplay = TypeName(t);
            if (string.IsNullOrEmpty(switchModuleID)) { appliedType = t; return; }
            var light = part.FindModuleImplementing<ModuleLight>();
            if (light == null) { appliedType = t; return; }
            light.lightR = t == MarkerType.Ground ? groundR : t == MarkerType.Flood ? floodR : orbitalR;
            light.lightG = t == MarkerType.Ground ? groundG : t == MarkerType.Flood ? floodG : orbitalG;
            light.lightB = t == MarkerType.Ground ? groundB : t == MarkerType.Flood ? floodB : orbitalB;
            if (!modulesStarted) return; // ModuleLight reads the fields when it starts; retry next frame
            appliedType = t;
            // ModuleLight applies its colour fields to the lights and the lamp's emission in this handler.
            try { typeof(ModuleLight).GetMethod("LightVarsModified", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(light, new object[] { null }); }
            catch (Exception e) { Debug.LogWarning("[KSPShipyard] marker light colour: " + e.Message); }
        }

        public static string TypeName(MarkerType t) =>
            Localizer.Format(t == MarkerType.Ground ? "#KSPShipyard_MarkerType_Ground" : t == MarkerType.Flood ? "#KSPShipyard_MarkerType_Flood" : "#KSPShipyard_MarkerType_Orbital");

        public override string GetInfo() => Localizer.Format("#KSPShipyard_MarkerInfo", TypeName(Type));
    }
}
