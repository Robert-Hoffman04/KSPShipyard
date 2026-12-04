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
        /// part on an unfocused vessel shows only unfocused fields, and only within unfocusedRange of the active vessel
        /// (default 2 m; the yard's root is usually farther). requireFullControl = false: the yard or a kerbal need not
        /// control the lamp's vessel to change it.</summary>
        [KSPField(isPersistant = true, guiActive = true, guiActiveEditor = true, guiActiveUnfocused = true, unfocusedRange = 200f, guiName = "#KSPShipyard_MarkerType")]
        [UI_ChooseOption(scene = UI_Scene.All, requireFullControl = false, options = new[] { "None", "Ground", "Orbital", "Flood" })]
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

        /// <summary>The points the marker adds to a build area, in world space.</summary>
        public virtual IEnumerable<Vector3> WorldPoints { get { yield return WorldPoint; } }

        /// <summary>The Marker type settings offered in the part menu.</summary>
        protected virtual MarkerType[] Types => new[] { MarkerType.None, MarkerType.Ground, MarkerType.Orbital, MarkerType.Flood };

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
            // Ships docked to the craft's build ports aren't walls (PLAN §14: a docked ship is refitted inside the area).
            if (HighLogic.LoadedSceneIsFlight && vessel != null)
            {
                var skip = new HashSet<Part>();
                foreach (var port in vessel.FindPartModulesImplementing<ModuleShipyardPort>())
                {
                    var other = RefitState.FindOther(port);
                    if (other == null) continue;
                    var docked = RefitState.DockedParts(port, other);
                    if (!docked.Contains(part) && !docked.Contains(vessel.rootPart)) skip.UnionWith(docked);
                }
                if (skip.Count > 0) parts = parts.Where(p => !skip.Contains(p)).ToList();
            }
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
            Debug.Log($"[{ShipyardVersion.Name}] flood scan of {part.partInfo.name}: {r.Problem}{(r.Region != null ? $", {r.Region.Count} voxels ({r.Region.Volume:F1} m3)" : "")}{(r.Problem != FloodProblem.None ? " at " + r.LeakPoint : "")}; {r.Milliseconds:F0} ms on a worker thread ({r.Passes} pass(es), last voxel {r.VoxelSize:F2} m, cube {r.CubeSize:F0} m)");
            string msg = r.Ok ? Localizer.Format("#KSPShipyard_ScanDone", r.Region.Volume.ToString("F1"))
                : r.Problem == FloodProblem.Leak ? Localizer.Format("#KSPShipyard_FloodLeak")
                : r.Problem == FloodProblem.TooLarge ? Localizer.Format("#KSPShipyard_FloodTooLarge", ShipyardConfig.Settings.FloodMaxSize.ToString("F0"))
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
            markerType = (Types.Contains(Type) ? Type : MarkerType.None).ToString();   // normalise saved values
            var f = Fields[nameof(markerType)];
            var options = Types.Select(t => t.ToString()).ToArray();
            var names = Types.Select(TypeName).ToArray();
            if (f.uiControlEditor is UI_ChooseOption ce) { ce.options = options; ce.display = names; }
            if (f.uiControlFlight is UI_ChooseOption cf) { cf.options = options; cf.display = names; }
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

    /// <summary>The Marker type arrows on a lamp that is not part of the active vessel (a planted lamp, seen from the yard or
    /// another craft). Stock UIPartActionChooseOption ignores a tap while TWEAKABLES_ANYCONTROL is locked, and KSP locks it
    /// whenever the active vessel can't be controlled, e.g. a yard whose only crew is out on EVA setting out its lamps. The
    /// setting is a planning label on another vessel, so the tap goes through then (not while the game is paused).</summary>
    [HarmonyLib.HarmonyPatch]
    internal static class MarkerTypeUnfocusedTap
    {
        static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return HarmonyLib.AccessTools.Method(typeof(UIPartActionChooseOption), "OnTap_inc");
            yield return HarmonyLib.AccessTools.Method(typeof(UIPartActionChooseOption), "OnTap_dec");
        }

        static readonly System.Reflection.MethodInfo UpdateState = HarmonyLib.AccessTools.Method(typeof(UIPartActionChooseOption), "UpdateState");

        static bool Prefix(UIPartActionChooseOption __instance, System.Reflection.MethodBase __originalMethod)
        {
            if (!HighLogic.LoadedSceneIsFlight || FlightDriver.Pause || UpdateState == null) return true;
            if (!(__instance.PartModule is ModuleBuildMarker) || __instance.Field == null || __instance.Field.name != nameof(ModuleBuildMarker.markerType)) return true;
            var part = __instance.Part;
            if (part == null || part.vessel == null || part.vessel == FlightGlobals.ActiveVessel) return true;
            if (InputLockManager.IsUnlocked(ControlTypes.TWEAKABLES_ANYCONTROL)) return true;   // stock handles it
            bool inc = __originalMethod.Name == "OnTap_inc";
            UpdateState.Invoke(__instance, new object[] { inc ? 1 : -1, inc ? __instance.inc : __instance.dec });
            return false;
        }
    }
}
