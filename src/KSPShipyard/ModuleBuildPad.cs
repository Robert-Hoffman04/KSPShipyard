using System;
using System.Collections.Generic;
using System.Globalization;
using KSPShipyard.Geometry;
using KSP.Localization;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>A launch pad part that acts as a set of markers around its surface or space (Marker type None or <see cref="padType"/>).
    /// Ground: on the construction craft, or any landed craft near it. Orbital: on the construction craft. Added by ModuleManager.</summary>
    public class ModuleBuildPad : ModuleBuildMarker
    {
        /// <summary>The surfaces, separated by ';', each "circle, radius, height", "ellipse, x radius, z radius, height",
        /// "rect, x size, z size, height" (m, centred on the model's origin, its +Y up) or "points, x, y, z, x, y, z, ..." (its corners), optionally followed by the model transform it belongs to: it only counts while that
        /// transform is shown (part switches).</summary>
        [KSPField]
        public string areas = "";

        /// <summary>The Marker type the part offers besides None: Ground or Orbital.</summary>
        [KSPField]
        public string padType = "Ground";

        /// <summary>The ModuleAnimateGeneric animation that unfolds the part: its area only exists when fully unfolded.</summary>
        [KSPField]
        public string deployAnimation = "";

        private const int CircleSides = 24, EllipseSides = 8;

        private struct Area { public string Transform; public List<Vector3> Points; }
        private List<Area> parsed;
        private Transform model;
        private ModuleAnimateGeneric deploy;

        private bool Deployed
        {
            get
            {
                if (deployAnimation == "") return true;
                if (deploy == null) deploy = part.FindModulesImplementing<ModuleAnimateGeneric>().Find(m => m.animationName == deployAnimation);
                return deploy == null || deploy.animTime > 0.99f;
            }
        }

        protected override MarkerType[] Types => new[] { MarkerType.None, padType == "Orbital" ? MarkerType.Orbital : MarkerType.Ground };

        public override IEnumerable<Vector3> WorldPoints
        {
            get
            {
                if (!Deployed) yield break;
                if (parsed == null) ParseAreas();
                if (model == null) model = part.transform.Find("model") ?? part.transform;
                foreach (var a in parsed)
                {
                    if (a.Transform != null)
                    {
                        var t = part.FindModelTransform(a.Transform);
                        if (t == null || !t.gameObject.activeInHierarchy) continue;
                    }
                    foreach (var p in a.Points) yield return model.TransformPoint(p);
                }
            }
        }

        private void ParseAreas()
        {
            parsed = new List<Area>();
            foreach (var s in areas.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var f = s.Split(',');
                for (int i = 0; i < f.Length; i++) f[i] = f[i].Trim();
                int n = f[0] == "circle" ? 2 : f[0] == "rect" || f[0] == "ellipse" ? 3 : f[0] == "points" ? (f.Length - 1) / 3 * 3 : 0;
                var v = new float[n];
                bool ok = n > 0 && (f.Length == n + 1 || f.Length == n + 2);
                for (int i = 0; ok && i < n; i++) ok = float.TryParse(f[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]);
                if (!ok) { Debug.LogWarning($"[{ShipyardVersion.Name}] {part.partInfo?.name}: build pad area '{s.Trim()}' not understood"); continue; }
                var pts = new List<Vector3>();
                if (f[0] == "points")
                    for (int i = 0; i < n; i += 3) pts.Add(new Vector3(v[i], v[i + 1], v[i + 2]));
                else if (f[0] != "rect")
                    for (int i = 0, sides = n == 2 ? CircleSides : EllipseSides; i < sides; i++)
                    {
                        float a = 2 * Mathf.PI * i / sides;
                        pts.Add(new Vector3(v[0] * Mathf.Cos(a), v[n - 1], v[n - 2] * Mathf.Sin(a)));
                    }
                else
                    foreach (int x in new[] { -1, 1 })
                        foreach (int z in new[] { -1, 1 }) pts.Add(new Vector3(x * v[0] / 2, v[2], z * v[1] / 2));
                parsed.Add(new Area { Transform = f.Length == n + 2 ? f[n + 1] : null, Points = pts });
            }
        }

        public override string GetInfo() => Localizer.Format(padType == "Orbital" ? "#KSPShipyard_DockInfo" : "#KSPShipyard_PadInfo");
    }
}
