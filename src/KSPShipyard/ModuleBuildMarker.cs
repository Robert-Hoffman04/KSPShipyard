using System;
using System.Reflection;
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

        public override void OnStart(StartState state)
        {
            markerTransform = part.FindModelTransform(markerTransformName);
            Refresh();
        }

        public override void OnStartFinished(StartState state) { modulesStarted = true; }

        // The subtype can change at any time (editor switch, B9 start-up order), so follow it.
        public void Update() => Refresh();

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
