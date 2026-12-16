using System.Collections.Generic;
using System.Linq;

namespace KSPShipyard
{
    /// <summary>The ship docked to a build port, and refund part lists.</summary>
    public static class PortDocking
    {

        /// <summary>The docked ship's part on the port: the other docking node's part, the part on the port's node, or the
        /// part with the docked flight id. Null when nothing (on this vessel) is there.</summary>
        public static Part FindOther(ModuleShipyardPort port)
        {
            var dn = port?.DockingNode;
            if (dn == null || port.vessel == null) return null;
            Part o = dn.otherNode != null ? dn.otherNode.part : null;
            if (o == null && dn.referenceNode != null) o = dn.referenceNode.attachedPart;
            if (o == null && dn.dockedPartUId != 0) o = port.vessel.parts.FirstOrDefault(p => p != null && p.flightID == dn.dockedPartUId);
            return o != null && o != port.part && o.vessel == port.vessel ? o : null;
        }

        /// <summary>Every part reachable from the docked ship's part without passing the port (the vessel's part tree).</summary>
        public static List<Part> DockedParts(ModuleShipyardPort port, Part other)
        {
            var set = new HashSet<Part> { other };
            var list = new List<Part> { other };
            var q = new Queue<Part>();
            q.Enqueue(other);
            while (q.Count > 0)
            {
                var p = q.Dequeue();
                foreach (var n in p.children.Concat(new[] { p.parent }))
                    if (n != null && n != port.part && set.Add(n)) { list.Add(n); q.Enqueue(n); }
            }
            return list;
        }

        internal static List<TakenPart> PartList(IEnumerable<KeyValuePair<string, int>> parts) =>
            parts.Where(kv => kv.Value > 0).Select(kv => new TakenPart { Name = kv.Key, Quantity = kv.Value }).ToList();
    }
}
