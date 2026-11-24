using KSP.Localization;
using UnityEngine;

namespace KSPShipyard
{
    public enum MarkerType { Orbital, Ground }

    /// <summary>A build-area marker. Its point is the <c>markerPoint</c> transform, or the part position.</summary>
    public class ModuleBuildMarker : PartModule
    {
        [KSPField]
        public string markerType = "Orbital";

        [KSPField]
        public string markerTransformName = "markerPoint";

        [KSPField(guiActive = true, guiActiveEditor = true, guiName = "#KSPShipyard_MarkerType")]
        public string markerTypeDisplay = "";

        private Transform markerTransform;

        public MarkerType Type =>
            string.Equals(markerType, "Ground", System.StringComparison.OrdinalIgnoreCase) ? MarkerType.Ground : MarkerType.Orbital;

        /// <summary>Marker point in world space.</summary>
        public Vector3 WorldPoint => markerTransform != null ? markerTransform.position : part.transform.position;

        public override void OnStart(StartState state)
        {
            markerTransform = part.FindModelTransform(markerTransformName);
            markerTypeDisplay = TypeName(Type);
        }

        public static string TypeName(MarkerType t) =>
            Localizer.Format(t == MarkerType.Ground ? "#KSPShipyard_MarkerType_Ground" : "#KSPShipyard_MarkerType_Orbital");

        public override string GetInfo() => Localizer.Format("#KSPShipyard_MarkerInfo", TypeName(Type));
    }
}
