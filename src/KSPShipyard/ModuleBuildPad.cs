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

        /// <summary>The model transform the part's own mod spawns built craft at (its Extraplanetary Launchpads / Sandcastle
        /// spawn transform, e.g. LaunchPos), set per part in our patches. When present it is the craft-site frame: the craft's
        /// bottom on its origin, built along its +Y, the editor's +Z along its +Z, as those mods place a craft.</summary>
        [KSPField]
        public string spawnTransform = "";

        /// <summary>Which axis of <see cref="spawnTransform"/> the craft is built along (its editor up): up, down, forward or
        /// back. Per part in our patches, where the transform's +Y does not point into the part's free volume.</summary>
        [KSPField]
        public string spawnUp = "up";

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

        /// <summary>PLAN §16: the craft-site frame of this pad's build area, in its part's frame: the editor floor origin and
        /// orientation (rotation * up = the build direction, rotation * forward = the editor's +Z). The areas are in the model
        /// frame: a flat area (a ground pad's surface) builds up along the model's +Y; a volume (a dock's space between its
        /// rings or arms) builds along its longest model axis, towards +. The floor is the area's centre across that axis at its
        /// lowest point along it, so the craft stands inside the area like on a stock pad. Works on the part prefab (unloaded
        /// sites): areas tied to a part-switch transform are used only when the part has no unconditional area.</summary>
        public bool SiteFrame(out Vector3 localPosition, out Quaternion localRotation)
        {
            localPosition = Vector3.zero; localRotation = Quaternion.identity;
            if (spawnTransform != "")
            {
                var st = part.FindModelTransform(spawnTransform);
                if (st != null)
                {
                    Vector3 sUp = st.up, sFwd = st.forward;
                    switch (spawnUp)
                    {
                        case "down": sUp = -st.up; sFwd = -st.forward; break;
                        case "forward": sUp = st.forward; sFwd = -st.up; break;
                        case "back": sUp = -st.forward; sFwd = st.up; break;
                    }
                    var origin = st.position;
                    // A ground pad's surface above the spawn origin (Sterling's LaunchPosVAB lies 0.3 m under the deck):
                    // the floor goes up to the surface, never into it.
                    if (padType != "Orbital")
                    {
                        if (parsed == null) ParseAreas();
                        var m0 = part.transform.Find("model") ?? part.transform;
                        float lift = 0;
                        foreach (var a in parsed) foreach (var q in a.Points) lift = Mathf.Max(lift, Vector3.Dot(m0.TransformPoint(q) - origin, sUp));
                        origin += sUp * lift;
                    }
                    localPosition = part.transform.InverseTransformPoint(origin);
                    localRotation = Quaternion.Inverse(part.transform.rotation) * Quaternion.LookRotation(sFwd, sUp);
                    return true;
                }
                Debug.LogWarning($"[{ShipyardVersion.Name}] {part.partInfo?.name}: spawn transform '{spawnTransform}' not found; using the build area");
            }
            if (parsed == null) ParseAreas();
            var src = parsed.FindAll(a => a.Transform == null);
            if (src.Count == 0) src = parsed;
            var pts = new List<Vector3>();
            foreach (var a in src) pts.AddRange(a.Points);
            if (pts.Count == 0) return false;
            Vector3 lo = pts[0], hi = pts[0];
            foreach (var p in pts) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
            var size = hi - lo;
            int axis = 1;
            if (size.y > 0.01f) { if (size.x > size[axis]) axis = 0; if (size.z > size[axis]) axis = 2; }
            var up = Vector3.zero; up[axis] = 1;
            var fwd = axis == 1 ? Vector3.forward : Vector3.up;
            var floor = (lo + hi) / 2; floor[axis] = lo[axis];
            var m = part.transform.Find("model") ?? part.transform;
            localPosition = part.transform.InverseTransformPoint(m.TransformPoint(floor));
            localRotation = Quaternion.Inverse(part.transform.rotation) * m.rotation * Quaternion.LookRotation(fwd, up);
            return true;
        }

        /// <summary>The craft-site frame of a part (prefab or live) in its part frame: its build pad's area frame, else the
        /// part itself (the Construction Flag: floor at the flag, up = its up, forward = its +Z arrow).</summary>
        public static void SiteFrameOf(Part p, out Vector3 localPosition, out Quaternion localRotation)
        {
            var pad = p != null ? p.FindModuleImplementing<ModuleBuildPad>() : null;
            if (pad == null || !pad.SiteFrame(out localPosition, out localRotation)) { localPosition = Vector3.zero; localRotation = Quaternion.identity; }
        }

        /// <summary>The craft-site build frame: the site frame (SiteFrameOf, orientation kept) moved by the build area's
        /// offset in that frame (CraftSiteArea: centre of the area horizontally; floor at its bottom on the ground, centred in
        /// orbital/flood volumes). The one frame the editor, scaffold and spawn all use. Zero offset: the marker frame.</summary>
        public static void AreaFrameOf(Part p, Vector3 areaOffset, out Vector3 localPosition, out Quaternion localRotation)
        {
            SiteFrameOf(p, out localPosition, out localRotation);
            localPosition += localRotation * areaOffset;
        }

        /// <summary>A job's stored area offset (SITE_LAUNCH areaOffset); old jobs without it: the marker frame.</summary>
        public static Vector3 AreaOffsetOf(ConfigNode siteData)
        {
            var v = siteData?.GetValue("areaOffset");
            return string.IsNullOrEmpty(v) ? Vector3.zero : ConfigNode.ParseVector3(v);
        }

        public override string GetInfo() => Localizer.Format(padType == "Orbital" ? "#KSPShipyard_DockInfo" : "#KSPShipyard_PadInfo");
    }
}
