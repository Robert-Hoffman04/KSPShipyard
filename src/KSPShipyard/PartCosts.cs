using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>The KSPSHIPYARD_COST nodes of the loaded parts (PLAN §9.4), and the parts' areas and volumes.</summary>
    public static class PartCosts
    {
        public const string NodeName = "KSPSHIPYARD_COST";

        private static Dictionary<string, PartCostSpec> specs;
        private static readonly Dictionary<string, double> areas = new Dictionary<string, double>();
        private static readonly Dictionary<string, double> volumes = new Dictionary<string, double>();

        /// <summary>The part's cost; null when its config has none.</summary>
        public static PartCostSpec Get(AvailablePart ap) =>
            ap?.name != null && All().TryGetValue(ap.name, out var s) ? s : null;

        /// <summary>Part name → cost, read once after the parts are loaded.</summary>
        public static Dictionary<string, PartCostSpec> All()
        {
            if (specs != null) return specs;
            var r = new Dictionary<string, PartCostSpec>();
            var parts = PartLoader.LoadedPartsList;
            if (parts == null || parts.Count == 0) return r;   // not loaded yet: not cached
            foreach (var ap in parts)
            {
                var nodes = ap?.partConfig?.GetNodes(NodeName);
                if (nodes == null || nodes.Length == 0 || string.IsNullOrEmpty(ap.name)) continue;
                var spec = new PartCostSpec();
                foreach (var n in nodes) Read(ap, n, spec);
                r[ap.name] = spec;
                foreach (var e in spec.Errors) Debug.LogWarning($"[{ShipyardVersion.Name}] {NodeName}: {e}");
            }
            foreach (var s in r.Values) foreach (var res in s.Resources) ShipyardConfig.Settings.PartCostResources.Add(res.Name);
            specs = r;
            if (r.Count > 0) Debug.Log($"[{ShipyardVersion.Name}] {r.Count} part(s) with their own construction cost: [{string.Join(", ", r.Keys.ToArray())}]");
            return specs;
        }

        public static string PartTitle(string name)
        {
            var ap = PartLoader.getPartInfoByName(name);
            return ap != null && !string.IsNullOrEmpty(ap.title) ? ap.title : name;
        }

        private static string Label(AvailablePart ap) => ap.title + " (" + ap.name + ")";

        private static void Read(AvailablePart ap, ConfigNode n, PartCostSpec s)
        {
            double v;
            var rep = n.GetValue("replaceDefault");
            if (rep != null)
            {
                if (bool.TryParse(rep.Trim(), out bool b)) s.ReplaceDefault |= b;
                else s.Errors.Add(Loc.T("#KSPShipyard_PartCost_BadValue", Label(ap), rep, "replaceDefault"));
            }
            if (Number(ap, n, "workHours", s, out v)) s.WorkHours += v;
            if (Number(ap, n, "area", s, out v)) s.Area = v;
            if (Number(ap, n, "volume", s, out v)) s.Volume = v;
            foreach (var rn in n.GetNodes("RESOURCE"))
            {
                var res = new PartCostResource { Name = rn.GetValue("name")?.Trim() };
                if (string.IsNullOrEmpty(res.Name)) { s.Errors.Add(Loc.T("#KSPShipyard_PartCost_NoName", Label(ap), "RESOURCE")); continue; }
                bool any = false, bad = false;
                foreach (var key in new[] { "perTonne", "perVolume", "perArea", "perPart" })
                {
                    if (!rn.HasValue(key)) continue;
                    if (!Number(ap, rn, key, s, out v)) { bad = true; continue; }
                    any = true;
                    if (key == "perTonne") res.PerTonne = v;
                    else if (key == "perVolume") res.PerVolume = v;
                    else if (key == "perArea") res.PerArea = v;
                    else res.PerPart = v;
                }
                if (bad) continue;
                if (!any) { s.Errors.Add(Loc.T("#KSPShipyard_PartCost_NoAmount", Label(ap), res.Name)); continue; }
                if (PartResourceLibrary.Instance?.GetDefinition(res.Name) == null) { s.Errors.Add(Loc.T("#KSPShipyard_PartCost_UnknownResource", Label(ap), res.Name)); continue; }
                s.Resources.Add(res);
            }
            foreach (var pn in n.GetNodes("PART"))
            {
                var name = pn.GetValue("name");
                if (string.IsNullOrEmpty(name?.Trim())) { s.Errors.Add(Loc.T("#KSPShipyard_PartCost_NoName", Label(ap), "PART")); continue; }
                int count = 1;
                var text = pn.GetValue("count");
                if (text != null && (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out count) || count < 1))
                { s.Errors.Add(Loc.T("#KSPShipyard_PartCost_BadValue", Label(ap), text, "count")); continue; }
                var ing = PartLoader.getPartInfoByName(PartCostRules.NormalizePartName(name));
                if (ing == null || ing.partPrefab == null) { s.Errors.Add(Loc.T("#KSPShipyard_PartCost_UnknownPart", Label(ap), name.Trim())); continue; }
                var cargo = ing.partPrefab.FindModuleImplementing<ModuleCargoPart>();
                if (cargo == null || cargo.packedVolume < 0) { s.Errors.Add(Loc.T("#KSPShipyard_PartCost_NotCargo", Label(ap), name.Trim())); continue; }
                s.Parts.Add(new PartCostIngredient { Name = ing.name, Count = count });
            }
        }

        /// <summary>A number of zero or more; false when the key is absent or (with an error) when it isn't one.</summary>
        private static bool Number(AvailablePart ap, ConfigNode n, string key, PartCostSpec s, out double v)
        {
            v = 0;
            var text = n.GetValue(key);
            if (text == null) return false;
            if (double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= 0 && !double.IsInfinity(v)) return true;
            s.Errors.Add(Loc.T("#KSPShipyard_PartCost_BadValue", Label(ap), text, key));
            return false;
        }

        /// <summary>Adds the design part's own cost to the design's. Returns true when its dry mass is left out of the MATERIAL cost.</summary>
        public static bool Add(Part p, DesignCost c, List<string> errors)
        {
            var spec = Get(p.partInfo);
            if (spec == null) return false;
            foreach (var e in spec.Errors) if (!errors.Contains(e)) errors.Add(e);
            // Rescaled parts (TweakScale sets Part.rescaleFactor): the measured size grows with them.
            var prefab = p.partInfo.partPrefab;
            double k = prefab != null && prefab.rescaleFactor > 0 ? p.rescaleFactor / prefab.rescaleFactor : 1;
            double area = 0, volume = 0;
            if (spec.NeedsArea)
            {
                area = (spec.Area ?? Area(p.partInfo)) * k * k;
                if (spec.Area == null && !(area > 0)) Once(errors, Loc.T("#KSPShipyard_PartCost_NoArea", Label(p.partInfo)));
            }
            if (spec.NeedsVolume)
            {
                volume = (spec.Volume ?? Volume(p.partInfo)) * k * k * k;
                if (spec.Volume == null && !(volume > 0)) Once(errors, Loc.T("#KSPShipyard_PartCost_NoVolume", Label(p.partInfo)));
            }
            foreach (var kv in PartCostRules.Resources(spec, p.mass, area, volume))
            {
                c.PartResources.TryGetValue(kv.Key, out double prev);
                c.PartResources[kv.Key] = prev + kv.Value;
            }
            foreach (var i in spec.Parts)
            {
                c.Parts.TryGetValue(i.Name, out int prev);
                c.Parts[i.Name] = prev + i.Count;
            }
            c.PartWorkHours += spec.WorkHours;
            return spec.ReplaceDefault;
        }

        private static void Once(List<string> errors, string e) { if (!errors.Contains(e)) errors.Add(e); }

        // ---------------------------------------------------------------- size

        /// <summary>Surface area (m²) of the part as configured: the six sides of its drag cube (the mean when it has several,
        /// e.g. for a deployable part); without a drag cube, the surface of the hull of its colliders.</summary>
        public static double Area(AvailablePart ap)
        {
            if (areas.TryGetValue(ap.name, out double a)) return a;
            var cubes = ap.partPrefab.DragCubes?.Cubes;
            int n = 0;
            if (cubes != null)
                foreach (var cube in cubes)
                {
                    if (cube?.Area == null) continue;
                    double sum = 0;
                    foreach (float f in cube.Area) sum += f;
                    if (sum > 0 && !double.IsNaN(sum) && !double.IsInfinity(sum)) { a += sum; n++; }
                }
            string from = n + " drag cube(s)";
            if (n > 0) a /= n;
            else { Measure(ap.partPrefab, out a, out _); from = "collider hull"; }
            areas[ap.name] = a;
            Debug.Log($"[{ShipyardVersion.Name}] {ap.name}: area {a.ToString("F3", CultureInfo.InvariantCulture)} m2 ({from})");
            return a;
        }

        /// <summary>Volume (m³) of the part as configured: the sum of its colliders' volumes (a mesh collider as its convex hull),
        /// at most that of the hull around all of them; without usable colliders, the hull of its render meshes. Approximate: hollow parts count as solid.</summary>
        public static double Volume(AvailablePart ap)
        {
            if (volumes.TryGetValue(ap.name, out double v)) return v;
            Measure(ap.partPrefab, out _, out v);
            volumes[ap.name] = v;
            Debug.Log($"[{ShipyardVersion.Name}] {ap.name}: volume {v.ToString("F3", CultureInfo.InvariantCulture)} m3");
            return v;
        }

        private static void Measure(Part prefab, out double area, out double volume)
        {
            var all = new List<Vec3>();
            var own = new List<Vec3>();
            double sum = 0;
            var toPart = prefab.transform.worldToLocalMatrix;
            foreach (var col in prefab.GetComponentsInChildren<Collider>(true))
            {
                if (col == null || col.isTrigger || !Shown(col.transform, prefab.transform)) continue;
                var m = toPart * col.transform.localToWorldMatrix;
                own.Clear();
                double exact = 0;
                switch (col)
                {
                    case BoxCollider b: Corners(m, new Bounds(b.center, b.size), own); break;
                    case SphereCollider s:
                        Corners(m, new Bounds(s.center, Vector3.one * (2f * s.radius)), own);
                        exact = 4.0 / 3.0 * Mathf.PI * s.radius * s.radius * s.radius * Mathf.Abs(m.determinant);
                        break;
                    case CapsuleCollider c:
                        var size = Vector3.one * (2f * c.radius);
                        size[Mathf.Clamp(c.direction, 0, 2)] = Mathf.Max(c.height, 2f * c.radius);
                        Corners(m, new Bounds(c.center, size), own);
                        exact = (Mathf.PI * c.radius * c.radius * Mathf.Max(0, c.height - 2f * c.radius) + 4.0 / 3.0 * Mathf.PI * c.radius * c.radius * c.radius) * Mathf.Abs(m.determinant);
                        break;
                    case MeshCollider mc when mc.sharedMesh != null: Vertices(m, mc.sharedMesh, own); break;
                    default: continue;
                }
                if (exact > 0) sum += exact;
                else { PartCostRules.HullMeasure(own, out _, out double v); sum += v; }
                all.AddRange(own);
            }
            if (!(sum > 0))
            {
                all.Clear();
                foreach (var f in prefab.GetComponentsInChildren<MeshFilter>(true))
                    if (f != null && f.sharedMesh != null && Shown(f.transform, prefab.transform)) Vertices(toPart * f.transform.localToWorldMatrix, f.sharedMesh, all);
            }
            PartCostRules.HullMeasure(all, out area, out volume);
            if (sum > 0 && sum < volume) volume = sum;
        }

        /// <summary>Not switched off below the prefab root (the prefab itself is inactive).</summary>
        private static bool Shown(Transform t, Transform root)
        {
            for (; t != null && t != root; t = t.parent) if (!t.gameObject.activeSelf) return false;
            return true;
        }

        private static void Vertices(Matrix4x4 m, Mesh mesh, List<Vec3> into)
        {
            // A mesh not kept readable only gives its box.
            if (!mesh.isReadable) { Corners(m, mesh.bounds, into); return; }
            foreach (var v in mesh.vertices) { var w = m.MultiplyPoint3x4(v); into.Add(new Vec3(w.x, w.y, w.z)); }
        }

        private static void Corners(Matrix4x4 m, Bounds b, List<Vec3> into)
        {
            for (int i = 0; i < 8; i++)
            {
                var w = m.MultiplyPoint3x4(new Vector3((i & 1) == 0 ? b.min.x : b.max.x, (i & 2) == 0 ? b.min.y : b.max.y, (i & 4) == 0 ? b.min.z : b.max.z));
                into.Add(new Vec3(w.x, w.y, w.z));
            }
        }
    }
}
