using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>
    /// The stock Save button in the hosted editor (EditorLogic.saveShip -> ShipConstruction.SaveShipToPath) writes
    /// ShipConstruction.ShipConfig, which holds the port proxy as its root. While hosted, the file gets the design only:
    /// the proxy is dropped and the first design part on it becomes the root (as a subassembly / merge expects), with its
    /// pose upright at the origin and the design lifted clear of the floor. Loading it in the stock VAB/SPH gives just the
    /// design; merging it back onto a build port in the hosted editor attaches it like any craft.
    /// </summary>
    internal static class DesignCraftSave
    {
        [HarmonyPatch(typeof(ShipConstruction), nameof(ShipConstruction.SaveShipToPath), new[] { typeof(string), typeof(string) })]
        private static class SavePath
        {
            private static bool Prefix(ref string __result, out ConfigNode __state) => Swap(ref __result, out __state);
            private static void Postfix(ConfigNode __state) => Unswap(__state);
        }

        [HarmonyPatch(typeof(ShipConstruction), nameof(ShipConstruction.SaveShipToPath), new[] { typeof(string), typeof(EditorFacility), typeof(string), typeof(string) })]
        private static class SavePathFacility
        {
            private static bool Prefix(ref string __result, out ConfigNode __state) => Swap(ref __result, out __state);
            private static void Postfix(ConfigNode __state) => Unswap(__state);
        }

        private static bool Swap(ref string result, out ConfigNode state)
        {
            state = null;
            if (!EditorHost.Hosting || ShipConstruction.ShipConfig == null) return true;
            var node = DesignOnly(ShipConstruction.ShipConfig, out var why);
            if (node == null)
            {
                ScreenMessages.PostScreenMessage(why, 5f, ScreenMessageStyle.UPPER_CENTER);
                Debug.Log($"[{Geometry.ShipyardVersion.Name}] design save skipped: {why}");
                result = "";
                return false;
            }
            state = ShipConstruction.ShipConfig;
            ShipConstruction.ShipConfig = node;
            return true;
        }

        private static void Unswap(ConfigNode state)
        {
            if (state != null) ShipConstruction.ShipConfig = state;
        }

        private static string Id(Part p) => p.partInfo.name + "_" + p.craftID;

        private static bool RefersTo(string value, string id)
        {
            var f = value.Split(',');
            if (f.Length < 2) return false;
            var r = f[1].Trim();
            return r == id || r.StartsWith(id + "_");
        }

        /// <summary>The craft node without the port proxy, re-rooted on the first design part attached to it.</summary>
        internal static ConfigNode DesignOnly(ConfigNode craft, out string why)
        {
            why = null;
            var proxy = EditorLogic.RootPart;
            if (proxy == null || proxy.children.Count == 0) { why = "Nothing to save: no parts are attached to the build port."; return null; }
            var newRoot = proxy.children[0];
            string proxyId = Id(proxy), rootId = Id(newRoot);
            var node = craft.CreateCopy();
            ConfigNode rootNode = null;
            var others = new List<string>();
            foreach (var c in proxy.children) if (c != newRoot) others.Add(Id(c));
            foreach (var pn in node.GetNodes("PART"))
            {
                var id = pn.GetValue("part");
                if (id == proxyId) { node.RemoveNode(pn); continue; }
                if (id == rootId) rootNode = pn;
                foreach (var key in new[] { "attN", "srfN" })
                {
                    var keep = new List<string>();
                    bool drop = false;
                    foreach (var v in pn.GetValues(key)) { if (RefersTo(v, proxyId)) drop = true; else keep.Add(v); }
                    if (!drop) continue;
                    pn.RemoveValues(key);
                    foreach (var v in keep) pn.AddValue(key, v);
                }
            }
            if (rootNode == null) { why = "Save failed: the design root was not found."; return null; }
            // Other parts on the port (surface-attached to it) stay with the design, linked to the new root.
            foreach (var o in others) rootNode.AddValue("link", o);
            // The root first (LoadShip roots the craft on the first PART).
            node.RemoveNode(rootNode);
            var parts = node.GetNodes("PART");
            foreach (var pn in parts) node.RemoveNode(pn);
            node.AddNode(rootNode);
            foreach (var pn in parts) node.AddNode(pn);

            // Poses relative to the new root, upright, lifted so the lowest point is above the floor.
            var t = newRoot.transform;
            var inv = t.worldToLocalMatrix;
            var invRot = Quaternion.Inverse(t.rotation);
            float minY = 0;
            foreach (var p in newRoot.GetComponentsInChildren<Part>())
                foreach (var r in p.GetComponentsInChildren<MeshRenderer>())
                {
                    if (!r.enabled) continue;
                    var b = r.bounds;
                    for (int i = 0; i < 8; i++)
                    {
                        var corner = new Vector3((i & 1) == 0 ? b.min.x : b.max.x, (i & 2) == 0 ? b.min.y : b.max.y, (i & 4) == 0 ? b.min.z : b.max.z);
                        minY = Mathf.Min(minY, inv.MultiplyPoint3x4(corner).y);
                    }
                }
            var lift = new Vector3(0, Mathf.Max(10f, 1f - minY), 0);
            foreach (var pn in node.GetNodes("PART"))
            {
                if (pn.HasValue("pos")) pn.SetValue("pos", KSPUtil.WriteVector(inv.MultiplyPoint3x4(KSPUtil.ParseVector3(pn.GetValue("pos"))) + lift));
                if (pn.HasValue("rot")) pn.SetValue("rot", KSPUtil.WriteQuaternion(invRot * KSPUtil.ParseQuaternion(pn.GetValue("rot"))));
            }
            Debug.Log($"[{Geometry.ShipyardVersion.Name}] design save: dropped the port proxy {proxyId}, root {rootId}, {node.GetNodes("PART").Length} part(s)"
                + (others.Count > 0 ? ", also on the port: " + string.Join(", ", others.ToArray()) : ""));
            return node;
        }
    }
}
