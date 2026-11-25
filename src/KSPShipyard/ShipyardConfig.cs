using System.Collections.Generic;
using System.Globalization;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>Reads KSPSHIPYARD_SETTINGS (KSPShipyard.cfg, after Module Manager) into <see cref="ShipyardSettings"/>.</summary>
    public static class ShipyardConfig
    {
        public const string NodeName = "KSPSHIPYARD_SETTINGS";
        private static ShipyardSettings settings;

        /// <summary>Settings from the game database, loaded on first use; defaults if the node is missing.</summary>
        public static ShipyardSettings Settings => settings ?? (settings = Load());

        public static ShipyardSettings Load()
        {
            var s = new ShipyardSettings();
            var nodes = GameDatabase.Instance?.GetConfigNodes(NodeName);
            if (nodes == null || nodes.Length == 0)
            {
                Debug.LogWarning($"[{ShipyardVersion.Name}] no {NodeName} node found; using defaults");
                return s;
            }
            if (nodes.Length > 1)
                Debug.LogWarning($"[{ShipyardVersion.Name}] {nodes.Length} {NodeName} nodes found; using the first");
            Apply(nodes[0], s);
            Debug.Log($"[{ShipyardVersion.Name}] settings: groundBuildHeight={s.GroundBuildHeight} groundTolerance={s.GroundTolerance} "
                + $"orbitalTolerance={s.OrbitalTolerance} groundMarkerRange={s.GroundMarkerRange} materials={s.Materials.Count} "
                + $"ignoreHiddenResources={s.IgnoreHiddenResources} ignored=[{string.Join(", ", s.IgnoredResources.ToArray())}]");
            return s;
        }

        public static void Apply(ConfigNode n, ShipyardSettings s)
        {
            Read(n, "groundBuildHeight", ref s.GroundBuildHeight);
            Read(n, "groundTolerance", ref s.GroundTolerance);
            Read(n, "orbitalTolerance", ref s.OrbitalTolerance);
            Read(n, "groundMarkerRange", ref s.GroundMarkerRange);
            Read(n, "workBaseHours", ref s.WorkBaseHours);
            Read(n, "workHoursPerTonne", ref s.WorkHoursPerTonne);
            Read(n, "workHoursPerPart", ref s.WorkHoursPerPart);
            Read(n, "engineerRate", ref s.EngineerRate);

            var mats = n.GetNodes("MATERIAL");
            if (mats.Length > 0)
            {
                s.Materials = new List<MaterialSpec>();
                foreach (var m in mats)
                {
                    var spec = new MaterialSpec { Resource = m.GetValue("resource") };
                    double v = 0;
                    if (Read(m, "tonnesPerTonne", ref v)) spec.TonnesPerTonne = v;
                    if (Read(m, "unitsPerTonne", ref v)) spec.UnitsPerTonne = v;
                    if (string.IsNullOrEmpty(spec.Resource))
                        Debug.LogWarning($"[{ShipyardVersion.Name}] MATERIAL without resource ignored");
                    else
                        s.Materials.Add(spec);
                }
            }

            var hidden = n.GetValue("ignoreHiddenResources");
            if (hidden != null)
            {
                if (bool.TryParse(hidden.Trim(), out bool b)) s.IgnoreHiddenResources = b;
                else Debug.LogWarning($"[{ShipyardVersion.Name}] {NodeName}: bad bool '{hidden}' for ignoreHiddenResources");
            }
            foreach (var ig in n.GetNodes("IGNORE_RESOURCE"))
            {
                var name = ig.GetValue("name");
                if (string.IsNullOrEmpty(name)) Debug.LogWarning($"[{ShipyardVersion.Name}] IGNORE_RESOURCE without name ignored");
                else if (!s.IgnoredResources.Contains(name)) s.IgnoredResources.Add(name);
            }

            var subs = n.GetNodes("SUBSTITUTE");
            if (subs.Length > 0)
            {
                s.Substitutes = new List<SubstituteSpec>();
                foreach (var m in subs)
                {
                    var spec = new SubstituteSpec { Resource = m.GetValue("resource"), PayWith = m.GetValue("payWith") };
                    double f = -1;
                    Read(m, "factor", ref f);
                    spec.Factor = f;
                    if (string.IsNullOrEmpty(spec.Resource) || string.IsNullOrEmpty(spec.PayWith) || f < 0)
                        Debug.LogWarning($"[{ShipyardVersion.Name}] SUBSTITUTE needs resource, payWith and factor >= 0; ignored");
                    else
                        s.Substitutes.Add(spec);
                }
            }
        }

        /// <summary>A resource that is not a construction material (PLAN §9.1): hidden by its definition (Kerbalism processes)
        /// or listed in IGNORE_RESOURCE.</summary>
        public static bool Ignored(string resource) =>
            JobRules.IsIgnoredResource(Settings, resource, PartResourceLibrary.Instance?.GetDefinition(resource) is PartResourceDefinition d && !d.isVisible);

        private static bool Read(ConfigNode n, string key, ref double field)
        {
            var text = n.GetValue(key);
            if (text == null) return false;
            if (double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            {
                field = v;
                return true;
            }
            Debug.LogWarning($"[{ShipyardVersion.Name}] {NodeName}: bad number '{text}' for {key}");
            return false;
        }
    }
}
