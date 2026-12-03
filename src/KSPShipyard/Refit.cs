using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>A kerbal moved off the docked ship when its refit opened (PLAN §14), and where they sat.</summary>
    public struct RefitCrewMove
    {
        public string Name;
        public uint FromPart;
        public int Seat;
        public uint ToPart;
    }

    /// <summary>
    /// Refit of a ship docked to a build port (PLAN §14, GitHub issue #4). The docked ship is saved as a design rooted on the
    /// port (KSP's own ShipConstruct.SaveShip of its parts, poses relative to the port, as the design view saves a design) and
    /// opened in the design view the same way a design is reopened. While designing the real ship stays where it is, hidden;
    /// its crew sit in free seats on the construction craft. Each of its parts gets a craft id for the session, so the editor
    /// (which keeps craft ids through undo and reloads) tells kept parts from added ones: added parts and more contents are
    /// charged like a normal job, removed parts and less contents are refunded (Cancel refund rules), netted per resource.
    /// At Begin the ship is removed into the job; on completion the new design spawns on the port (§10); Cancel spawns the
    /// original back the same way.
    /// </summary>
    public sealed class RefitState
    {
        /// <summary>The refit being designed (from "Refit docked ship" until Exit or Begin); null otherwise.</summary>
        public static RefitState Current { get; private set; }

        /// <summary>Craft id of the design root (the port copy), as for a new design.</summary>
        public const uint ProxyId = 4294967295u;
        /// <summary>First craft id given to the docked ship's parts for the session.</summary>
        public const uint FirstId = 0x2F000000u;
        public const string NodeName = "REFIT";

        public ModuleShipyardPort Port;
        public Part Other;
        public readonly List<Part> Docked = new List<Part>();
        public readonly HashSet<Part> DockedSet = new HashSet<Part>();
        /// <summary>Session craft id → the real part of the docked ship.</summary>
        public readonly Dictionary<uint, Part> ById = new Dictionary<uint, Part>();
        /// <summary>Session craft id → that part's own cost as it is now (dry mass, contents, its KSPSHIPYARD_COST).</summary>
        public readonly Dictionary<uint, DesignCost> Original = new Dictionary<uint, DesignCost>();
        public readonly Dictionary<uint, string> OriginalPartName = new Dictionary<uint, string>();
        /// <summary>Session craft ids of the frozen parts (PLAN §14): outside the build area, on the attachment path from the port to
        /// one of those, or attached directly to one. They can't be changed in the design view and cost nothing.</summary>
        public readonly HashSet<uint> Frozen = new HashSet<uint>();
        /// <summary>The docked ship as a design (proxy root first), with its crew's seats: what Cancel puts back.</summary>
        public ConfigNode Design;
        public string ShipName = "";
        public readonly List<RefitCrewMove> Moves = new List<RefitCrewMove>();
        private readonly List<Renderer> hidden = new List<Renderer>();
        private float notHostedSince = -1;
        /// <summary>Begin was confirmed through the "Not enough storage" dialog: the excess may be lost.</summary>
        internal bool LossAccepted;

        private static void Log(string s) => Debug.Log($"[{ShipyardVersion.Name}] refit: {s}");

        public bool IsDocked(Part p) => p != null && DockedSet.Contains(p);

        /// <summary>A design part in the editor that is frozen (a kept part with a frozen session id and the same part).</summary>
        public bool IsFrozen(Part p) => p != null && p.partInfo != null && Frozen.Contains(p.craftID)
            && OriginalPartName.TryGetValue(p.craftID, out var n) && n == p.partInfo.name;

        /// <summary>The frozen part of the current refit, if any (for the editor patches and the area check).</summary>
        public static bool FrozenNow(Part p) => Current != null && EditorHost.Hosting && Current.IsFrozen(p);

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

        private RefitState(ModuleShipyardPort port, Part other)
        {
            Port = port;
            Other = other;
            Docked.AddRange(DockedParts(port, other));
            DockedSet.UnionWith(Docked);
        }

        /// <summary>The docked ship's name: the design it was built from, the docked vessel's own name, or the vessel's.</summary>
        private static string NameOf(ModuleShipyardPort port, Part other)
        {
            var sc = ShipyardScenario.Instance;
            if (sc != null && sc.Attached.TryGetValue(other.persistentId, out var a) && !string.IsNullOrEmpty(a.Key)) return a.Key;
            var odn = other.FindModulesImplementing<ModuleDockingNode>().FirstOrDefault(m => m.otherNode == port.DockingNode);
            if (odn?.vesselInfo != null && !string.IsNullOrEmpty(odn.vesselInfo.name)) return odn.vesselInfo.name;
            return other.vessel.vesselName;
        }

        // ---------------------------------------------------------------- entry

        /// <summary>"Refit docked ship" (PLAN §14): checks, crew to the construction craft, then the design view with the ship.</summary>
        public static bool Enter(ModuleShipyardPort port)
        {
            var problems = new List<string>();
            var other = FindOther(port);
            if (Current != null || EditorHost.Hosting) problems.Add(Loc.T("#KSPShipyard_AlreadyOpen"));
            else if (other == null) problems.Add(Loc.T("#KSPShipyard_RefitNothingDocked"));
            RefitState st = null;
            if (problems.Count == 0)
            {
                st = new RefitState(port, other);
                Current = st;
                // A grabbed asteroid or comet on the docked side is carried along frozen (PLAN §14, RockParts).
                BuildAreaReport report = null;
                if (problems.Count == 0) problems.AddRange(DesignSession.PreChecks(port, out report));
                if (problems.Count == 0)
                {
                    st.FrozenOutside = st.FindOutside(report);
                    int crew = st.Docked.Sum(p => p.protoModuleCrew.Count), free = st.FreeSeats();
                    if (crew > free) problems.Add(Loc.T("#KSPShipyard_RefitNoSeats", crew, free));
                }
            }
            if (problems.Count > 0)
            {
                Current = null;
                foreach (var p in problems)
                    ScreenMessages.PostScreenMessage("<color=orange>" + Loc.T("#KSPShipyard_CantRefit", p) + "</color>", 6f, ScreenMessageStyle.UPPER_CENTER);
                Log("Refit docked ship refused: " + string.Join(" | ", problems.ToArray()));
                return false;
            }
            if (FlightGlobals.ClearToSave() == ClearToSaveStatus.CLEAR)
            {
                GamePersistence.SaveGame(DesignSession.BackupSave, HighLogic.SaveFolder, SaveMode.OVERWRITE);
                Log("saved " + DesignSession.BackupSave);
            }
            try
            {
                st.ShipName = NameOf(port, other);
                st.Capture();
                st.Freeze();
                st.MoveCrewOut();
                st.Hide();
                Log($"'{st.ShipName}': {st.Docked.Count} part(s) on port {port.part.partInfo.name} ({port.part.persistentId}), {st.Moves.Count} kerbal(s) moved to the construction craft; opening the design view");
                if (!EditorHost.Open(port, st.Design)) { st.Failed("the design view did not open", null); return false; }
                return true;
            }
            catch (System.Exception e)
            {
                st.Failed(e.GetType().Name + ": " + e.Message, e);
                return false;
            }
        }

        /// <summary>Enter failed part way: nothing stays changed (ship shown, crew back, no refit state) and the player is told.</summary>
        private void Failed(string why, System.Exception e)
        {
            if (e != null) Debug.LogException(e);
            try { Abandon("failed: " + why); }
            catch (System.Exception e2) { Debug.LogException(e2); }
            finally { if (Current == this) Current = null; }
            ScreenMessages.PostScreenMessage("<color=orange>" + Loc.T("#KSPShipyard_CantRefit", Loc.T("#KSPShipyard_RefitFailed")) + "</color>", 6f, ScreenMessageStyle.UPPER_CENTER);
            Log("Refit docked ship failed: " + why);
        }

        /// <summary>A game saved with a refit open: the refit as it was (crew already moved, which the save kept).</summary>
        public static bool Resume(ModuleShipyardPort port, ConfigNode n)
        {
            var other = FindOther(port);
            if (other == null || n == null) { Log("resume: no docked ship on the port any more; the design view reopens as a new design"); return false; }
            var st = new RefitState(port, other) { ShipName = n.GetValue("shipName") ?? "", Design = n.GetNode("DESIGN") };
            foreach (var v in n.GetValues("part"))
            {
                var f = v.Split(',');
                if (f.Length < 2 || !uint.TryParse(f[0], out uint id) || !uint.TryParse(f[1], out uint pid)) continue;
                var p = st.Docked.FirstOrDefault(x => x.persistentId == pid);
                if (p != null) st.ById[id] = p;
            }
            foreach (var v in n.GetValues("frozen"))
                if (uint.TryParse(v, out uint fid)) st.Frozen.Add(fid);
            foreach (var v in n.GetValues("crew"))
            {
                var f = v.Split(',');
                if (f.Length == 4 && uint.TryParse(f[1], out uint from) && int.TryParse(f[2], out int seat) && uint.TryParse(f[3], out uint to))
                    st.Moves.Add(new RefitCrewMove { Name = f[0], FromPart = from, Seat = seat, ToPart = to });
            }
            if (st.Design == null || st.ById.Count == 0) { Log("resume: the saved refit is incomplete; not resumed"); return false; }
            st.CaptureCosts();
            st.Hide();
            Current = st;
            Log($"resume: '{st.ShipName}', {st.ById.Count} part(s), {st.Moves.Count} crew move(s)");
            return true;
        }

        public void Save(ConfigNode n)
        {
            n.AddValue("shipName", ShipName);
            foreach (var kv in ById) if (kv.Value != null) n.AddValue("part", kv.Key + "," + kv.Value.persistentId);
            foreach (var f in Frozen) n.AddValue("frozen", f);
            foreach (var m in Moves) n.AddValue("crew", m.Name + "," + m.FromPart + "," + m.Seat + "," + m.ToPart);
            if (Design != null) Design.CopyTo(n.AddNode("DESIGN"));
        }

        /// <summary>Docked parts outside the build area at entry (frozen, with what holds them: <see cref="Freeze"/>).</summary>
        private List<Part> FrozenOutside = new List<Part>();

        private List<Part> FindOutside(BuildAreaReport report)
        {
            var list = new List<Part>();
            if (report == null || !report.Ok) return list;
            var vol = report.Result.Volume;
            var ctx = ConstructionContext.Capture(Port, report, ShipyardConfig.Settings, EditorFacility.VAB);
            Port.GetFrame(out var fp, out var fr);
            var toFrame = Matrix4x4.TRS(fp, fr, Vector3.one).inverse;
            var pts = new List<Vector3>();
            foreach (var p in Docked)
            {
                DesignSession.TestPoints(p, pts);
                foreach (var w in pts)
                    if (!vol.Contains(BuildAreaCollector.ToVec3(toFrame.MultiplyPoint3x4(w)), ctx.Tolerance)) { list.Add(p); Log($"{p.partInfo.name} is outside the build area"); break; }
            }
            return list;
        }

        /// <summary>
        /// The frozen set (PLAN §14): the parts outside the area, every part on the attachment path from the port to one of them
        /// (in the design's tree, rooted at the port), every part attached directly to one of them, and their symmetry
        /// counterparts (a symmetry edit moves the whole set).
        /// </summary>
        private void Freeze()
        {
            Frozen.Clear();
            // Asteroids and comets are always frozen (PLAN §14).
            var rocks = Docked.Where(RockParts.IsRock).ToList();
            var outside = FrozenOutside.Union(rocks).ToList();
            if (outside.Count == 0) return;
            var parent = new Dictionary<Part, Part>();
            var seen = new HashSet<Part> { Port.part };
            var q = new Queue<Part>();
            q.Enqueue(Port.part);
            while (q.Count > 0)
            {
                var p = q.Dequeue();
                var ns = p == Port.part ? new List<Part> { Other } : p.children.Concat(new[] { p.parent }).ToList();
                foreach (var n in ns)
                    if (n != null && DockedSet.Contains(n) && seen.Add(n)) { parent[n] = p; q.Enqueue(n); }
            }
            var set = new HashSet<Part>();
            foreach (var o in outside)
            {
                for (var p = o; p != null && p != Port.part; p = parent.TryGetValue(p, out var pp) ? pp : null) set.Add(p);
                foreach (var n in o.children.Concat(new[] { o.parent }))
                {
                    if (n == null || !DockedSet.Contains(n)) continue;
                    // Parts surface-attached to a rock stay editable: its surface is a normal place to build.
                    if (rocks.Contains(o) && n.parent == o && n.attachMode == AttachModes.SRF_ATTACH && !FrozenOutside.Contains(n)) continue;
                    set.Add(n);
                }
            }
            foreach (var p in set.ToList())
                foreach (var c in p.symmetryCounterparts) if (c != null && DockedSet.Contains(c)) set.Add(c);
            foreach (var kv in ById) if (set.Contains(kv.Value)) Frozen.Add(kv.Key);
            Log($"frozen: {Frozen.Count} part(s) ({FrozenOutside.Count} outside the build area, {rocks.Count} asteroid/comet): "
                + string.Join(", ", ById.Where(kv => Frozen.Contains(kv.Key)).Select(kv => kv.Value.partInfo.name + "_" + kv.Key).ToArray()));
        }

        /// <summary>Begin: the frozen parts' nodes in the new design are the original's (state and pose exactly as captured);
        /// only their links to other parts (new parts may sit on their free nodes) come from the editor.</summary>
        public ConfigNode WithFrozen(ConfigNode design)
        {
            if (design == null || Design == null || Frozen.Count == 0) return design;
            var orig = new Dictionary<string, ConfigNode>();
            foreach (var pn in Design.GetNodes("PART")) { var k = pn.GetValue("part"); if (k != null) orig[k] = pn; }
            int n = 0;
            foreach (var pn in design.GetNodes("PART"))
            {
                var k = pn.GetValue("part");
                if (k == null || !orig.TryGetValue(k, out var o)) continue;
                int us = k.LastIndexOf('_');
                if (us < 0 || !uint.TryParse(k.Substring(us + 1), out uint id) || !Frozen.Contains(id)) continue;
                var keep = new[] { "link", "attN", "srfN", "sym" }.ToDictionary(x => x, x => pn.GetValues(x));
                pn.ClearData();
                o.CopyTo(pn);
                foreach (var kv in keep) { pn.RemoveValues(kv.Key); foreach (var v in kv.Value) pn.AddValue(kv.Key, v); }
                n++;
            }
            Log($"Begin: {n} frozen part node(s) restored from the original");
            return design;
        }

        private IEnumerable<Part> YardParts => Port.vessel.parts.Where(p => p != null && !DockedSet.Contains(p));

        private int FreeSeats() => YardParts.Sum(p => System.Math.Max(0, p.CrewCapacity - p.protoModuleCrew.Count));

        /// <summary>The docked ship as a design rooted on the port (PLAN §8's design form: the proxy root first, every pose
        /// relative to the port), written by KSP's ShipConstruct.SaveShip with session craft ids; then its costs.</summary>
        private void Capture()
        {
            var parts = new List<Part> { Port.part };
            parts.AddRange(Docked);
            var saved = parts.ToDictionary(p => p, p => p.craftID);
            uint next = FirstId;
            ConfigNode node;
            try
            {
                Port.part.craftID = ProxyId;
                foreach (var d in Docked) { d.craftID = next++; ById[d.craftID] = d; }
                var sc = new ShipConstruct(Port.DesignInSPH ? EditorFacility.SPH : EditorFacility.VAB) { shipName = ShipName, shipDescription = "" };
                sc.Parts.AddRange(parts);
                node = sc.SaveShip();
                Design = Shape(node, parts);
            }
            finally { foreach (var kv in saved) kv.Key.craftID = kv.Value; }
            // The crew's seats, so they go back where they sat unless the player changes them (the design view's Crew tab).
            var seats = new ConfigNode(DesignCrew.NodeName);
            foreach (var kv in ById)
                for (int i = 0; i < kv.Value.protoModuleCrew.Count; i++)
                {
                    var c = kv.Value.protoModuleCrew[i];
                    seats.AddValue("seat", kv.Key + "," + (c.seatIdx >= 0 ? c.seatIdx : i) + "," + c.name);
                }
            if (seats.values.Count > 0) Design.AddNode(seats);
            CaptureCosts();
            Log($"design of '{ShipName}': {Design.GetNodes("PART").Length} part node(s) (root + {Docked.Count}); original cost "
                + string.Join(", ", Original.Values.SelectMany(c => c.Total).GroupBy(kv => kv.Key).Select(g => g.Key + " " + g.Sum(kv => kv.Value).ToString("F2", CultureInfo.InvariantCulture)).ToArray()));
        }

        private void CaptureCosts()
        {
            Original.Clear();
            OriginalPartName.Clear();
            var none = new ConstructionContext();
            foreach (var kv in ById)
            {
                // An asteroid or comet is neither charged nor refunded (it is always frozen).
                Original[kv.Key] = RockParts.IsRock(kv.Value) ? new DesignCost() : DesignSession.ComputeCost(new List<Part> { kv.Value }, none);
                OriginalPartName[kv.Key] = kv.Value.partInfo.name;
            }
        }

        /// <summary>
        /// Makes SaveShip's output a design: only the port and the ship, the tree re-rooted at the port, the port's docking node
        /// and every docked pair joined node to node (docked ports are not on each other's attach nodes), docking states
        /// Ready as in a saved craft, the root a bare copy of the port, poses relative to the port.
        /// </summary>
        private ConfigNode Shape(ConfigNode node, List<Part> parts)
        {
            var pns = node.GetNodes("PART");
            var id = new Dictionary<Part, string>();
            for (int i = 0; i < parts.Count; i++) id[parts[i]] = pns[i].GetValue("part");
            var ids = new HashSet<string>(id.Values);
            // The tree as rooted at the port.
            var children = parts.ToDictionary(p => p, p => new List<Part>());
            var seen = new HashSet<Part> { Port.part };
            var q = new Queue<Part>();
            q.Enqueue(Port.part);
            int flipped = 0;
            while (q.Count > 0)
            {
                var p = q.Dequeue();
                var ns = p == Port.part ? new List<Part> { Other } : p.children.Concat(new[] { p.parent }).ToList();
                foreach (var n in ns)
                    if (n != null && id.ContainsKey(n) && seen.Add(n)) { children[p].Add(n); q.Enqueue(n); if (n.parent != p) flipped++; }
            }
            if (flipped > 1) Log(flipped + " part link(s) reversed: the vessel's root was on the docked ship");
            var inv = Port.part.transform.worldToLocalMatrix;
            var invRot = Quaternion.Inverse(Port.part.transform.rotation);
            for (int i = 0; i < parts.Count; i++)
            {
                var p = parts[i];
                var pn = pns[i];
                pn.RemoveValues("link");
                foreach (var c in children[p]) pn.AddValue("link", id[c]);
                pn.SetValue("persistentId", "0");
                if (pn.HasValue("pos")) pn.SetValue("pos", KSPUtil.WriteVector(inv.MultiplyPoint3x4(KSPUtil.ParseVector3(pn.GetValue("pos")))));
                if (pn.HasValue("rot")) pn.SetValue("rot", KSPUtil.WriteQuaternion(invRot * KSPUtil.ParseQuaternion(pn.GetValue("rot"))));
                var att = pn.GetValues("attN");
                pn.RemoveValues("attN");
                foreach (var a in att) pn.AddValue("attN", ids.Contains(AttRef(a)) ? a : WithRef(a, "Null_0"));
                var sym = pn.GetValues("sym");
                pn.RemoveValues("sym");
                foreach (var s in sym) if (ids.Contains(s)) pn.AddValue("sym", s);
                var srf = pn.GetValue("srfN");
                if (srf != null && !ids.Contains(AttRef(srf))) pn.RemoveValue("srfN");
            }
            // Docked pairs on each other's nodes.
            void Join(Part a, string nodeId, Part b)
            {
                if (a == null || b == null || string.IsNullOrEmpty(nodeId) || !id.ContainsKey(a) || !id.ContainsKey(b)) return;
                var pn = pns[parts.IndexOf(a)];
                var att = pn.GetValues("attN");
                pn.RemoveValues("attN");
                foreach (var v in att) pn.AddValue("attN", NodeOf(v) == nodeId ? WithRef(v, id[b]) : v);
            }
            var pdn = Port.DockingNode;
            Join(Port.part, pdn.referenceNode?.id, Other);
            foreach (var p in parts)
                foreach (var m in p.FindModulesImplementing<ModuleDockingNode>())
                {
                    var o = m == pdn ? null : m.otherNode;
                    if (o == pdn) Join(p, m.referenceNode?.id, Port.part);
                    else if (o != null) Join(p, m.referenceNode?.id, o.part);
                }
            // Ready docking states, as in any saved craft (the spawn puts the port's pair in PreAttached).
            for (int i = 1; i < parts.Count; i++)
                foreach (var mn in pns[i].GetNodes("MODULE").Where(x => x.GetValue("name") == "ModuleDockingNode"))
                {
                    var st = mn.GetValue("state") ?? "";
                    if (st.StartsWith("Docked") || st.StartsWith("PreAttached") || st.StartsWith("Acquire") || st.StartsWith("Disengage"))
                    {
                        mn.SetValue("state", "Ready");
                        mn.SetValue("dockUId", "0");
                        mn.RemoveNodes("DOCKEDVESSEL");
                        mn.RemoveNodes("DOCKEDVESSEL_Other");
                    }
                }
            // The root: a bare copy of the port (its variant only), at the origin.
            var root = pns[0];
            var variants = root.GetNodes("MODULE").FirstOrDefault(m => m.GetValue("name") == "ModulePartVariants");
            root.ClearNodes();
            root.AddNode("EVENTS"); root.AddNode("ACTIONS"); root.AddNode("PARTDATA");
            if (variants != null) root.AddNode(variants);
            root.SetValue("pos", "0,0,0"); root.SetValue("rot", "0,0,0,1");
            root.RemoveValue("srfN");
            node.SetValue("ship", ShipName, true);
            node.SetValue("description", "", true);
            return node;
        }

        private static string NodeOf(string v) { int c = v.IndexOf(','); return c < 0 ? "" : v.Substring(0, c).Trim(); }

        /// <summary>The "name_craftid" an attN/srfN value refers to.</summary>
        private static string AttRef(string v)
        {
            int c = v.IndexOf(',');
            var r = c < 0 ? v : v.Substring(c + 1);
            var t = r.Split('_');
            return t.Length >= 2 ? t[0].Trim() + "_" + t[1].Split(',')[0].Trim() : r.Trim();
        }

        private static string WithRef(string v, string newRef)
        {
            int c = v.IndexOf(',');
            var r = v.Substring(c + 1);
            var t = r.Split('_');
            return v.Substring(0, c + 1) + newRef + (t.Length > 2 ? "_" + string.Join("_", t.Skip(2).ToArray()) : "");
        }

        // ---------------------------------------------------------------- crew and visibility

        private void MoveCrewOut()
        {
            var v = Port.vessel;
            var yard = YardParts.ToList();
            foreach (var from in Docked)
                foreach (var c in from.protoModuleCrew.ToList())
                {
                    var to = yard.FirstOrDefault(p => p.CrewCapacity > p.protoModuleCrew.Count);
                    if (to == null) break;
                    int seat = c.seatIdx;
                    from.RemoveCrewmember(c);
                    if (!to.AddCrewmember(c)) { from.AddCrewmemberAt(c, seat); Log($"{c.name}: no seat on {to.partInfo.title}; stays aboard"); continue; }
                    GameEvents.onCrewTransferred.Fire(new GameEvents.HostedFromToAction<ProtoCrewMember, Part>(c, from, to));
                    Moves.Add(new RefitCrewMove { Name = c.name, FromPart = from.persistentId, Seat = seat, ToPart = to.persistentId });
                    Log($"{c.name} moved from {from.partInfo.title} (seat {seat}) to {to.partInfo.title} on the construction craft");
                }
            if (Moves.Count > 0) { Refresh(v); ScreenMessages.PostScreenMessage(Loc.T("#KSPShipyard_RefitCrewMoved", Moves.Count), 5f, ScreenMessageStyle.UPPER_CENTER); }
        }

        /// <summary>Exit: each kerbal moved off goes back to the seat they had.</summary>
        private void MoveCrewBack()
        {
            if (Moves.Count == 0 || Port == null || Port.vessel == null) return;
            var roster = HighLogic.CurrentGame.CrewRoster;
            foreach (var m in Moves)
            {
                var c = roster[m.Name];
                var target = Docked.FirstOrDefault(p => p != null && p.persistentId == m.FromPart);
                var source = c == null ? null : Port.vessel.parts.FirstOrDefault(p => p != null && !DockedSet.Contains(p) && p.protoModuleCrew.Contains(c));
                if (target == null || source == null) { Log($"{m.Name}: not moved back (no longer aboard, or the seat part is gone)"); continue; }
                source.RemoveCrewmember(c);
                bool ok = m.Seat >= 0 && m.Seat < target.CrewCapacity && target.protoModuleCrew.All(x => x.seatIdx != m.Seat) ? target.AddCrewmemberAt(c, m.Seat) : target.AddCrewmember(c);
                if (!ok) { source.AddCrewmember(c); continue; }
                GameEvents.onCrewTransferred.Fire(new GameEvents.HostedFromToAction<ProtoCrewMember, Part>(c, source, target));
                Log($"{m.Name} moved back to {target.partInfo.title} seat {c.seatIdx}");
            }
            Moves.Clear();
            Refresh(Port.vessel);
        }

        private static readonly System.Reflection.MethodInfo checkControllable = HarmonyLib.AccessTools.Method(typeof(Vessel), "CheckControllable");

        private static readonly System.Reflection.FieldInfo controlLockSet = HarmonyLib.AccessTools.Field(typeof(Vessel), "controlLockSet");

        private static void Refresh(Vessel v)
        {
            Vessel.CrewWasModified(v);
            // The vessel's control state (and its no-control input lock, which also blocks the editor's buttons) as with the
            // crew now, before the design view freezes the vessel's updates: a yard crewed only from the docked ship gains control.
            try { checkControllable?.Invoke(v, null); } catch (System.Exception e) { Debug.LogWarning($"[{ShipyardVersion.Name}] refit: control check failed: {e.Message}"); }
            // Still set (the check waits for the vessel's own update, frozen while designing): cleared, and the vessel sets it
            // again on its next update after the design view if it still has no control.
            string lockId = "vessel_noControl_" + v.id;
            if (InputLockManager.lockStack.ContainsKey(lockId))
            {
                InputLockManager.RemoveControlLock(lockId);
                controlLockSet?.SetValue(v, false);
                Log("the construction craft's no-control lock cleared (crew moved)");
            }
            if (v == FlightGlobals.ActiveVessel && ShipyardScenario.Instance != null)
            {
                v.DespawnCrew();
                ShipyardScenario.Instance.StartCoroutine(SpawnNext(v));
            }
        }

        private static System.Collections.IEnumerator SpawnNext(Vessel v)
        {
            yield return null;
            if (v == null) yield break;
            v.SpawnCrew();
            // The portraits (bottom right) are only rebuilt by the gallery on a vessel change; the crew respawned above
            // left it empty after the design view (its refresh waits for the IVA kerbals, which exist now).
            yield return null;
            var g = KSP.UI.Screens.Flight.KerbalPortraitGallery.Instance;
            if (g != null && v == FlightGlobals.ActiveVessel) { g.StartReset(v); Log($"crew portraits reset for '{v.vesselName}' ({v.GetCrewCount()} crew)"); }
        }

        /// <summary>The real ship is hidden while its design is edited in its place (the live world otherwise renders as is).</summary>
        private void Hide()
        {
            foreach (var p in Docked)
                foreach (var r in p.GetComponentsInChildren<Renderer>(true))
                    if (r.enabled) { r.enabled = false; hidden.Add(r); }
            Log($"{hidden.Count} renderer(s) of the docked ship hidden while designing");
        }

        private void Show()
        {
            foreach (var r in hidden) if (r != null) r.enabled = true;
            hidden.Clear();
        }

        // ---------------------------------------------------------------- design view

        /// <summary>The construction craft without the docked ship: what can pay and take refunds.</summary>
        public void AdjustContext(ConstructionContext ctx)
        {
            ctx.Available.Clear();
            foreach (var p in YardParts)
                foreach (var r in p.Resources)
                {
                    ctx.Available.TryGetValue(r.resourceName, out double prev);
                    ctx.Available[r.resourceName] = prev + r.amount;
                }
            ctx.AvailableParts = CargoStore.Count(Port.vessel, DockedSet);
        }

        /// <summary>
        /// The refit's cost (PLAN §14, pay the difference). Kept parts (same session craft id and part) cost only what changed:
        /// more dry mass (a variant, TweakScale) is material, more contents are charged and less refunded. Added parts cost as in
        /// a normal job; removed parts give back their material, contents and ingredient parts. Netted per resource:
        /// <see cref="DesignCost.Total"/> is charged, <see cref="DesignCost.Refund"/> returned.
        /// </summary>
        public DesignCost Cost(List<Part> parts, ConstructionContext ctx)
        {
            var s = ShipyardConfig.Settings;
            var used = new HashSet<uint>();
            var added = new List<Part>();
            var kept = new List<KeyValuePair<Part, DesignCost>>();
            int frozen = 0;
            foreach (var p in parts)
            {
                if (IsFrozen(p) && used.Add(p.craftID)) { frozen++; continue; }
                if (Original.TryGetValue(p.craftID, out var o) && OriginalPartName[p.craftID] == p.partInfo.name && used.Add(p.craftID)) kept.Add(new KeyValuePair<Part, DesignCost>(p, o));
                else added.Add(p);
            }
            var a = DesignSession.ComputeCost(added, ctx);
            double chargeMass = System.Math.Max(0, a.DryMass - a.ReplacedMass), refundMass = 0, changed = 0, dry = a.DryMass;
            var chargeRes = new Dictionary<string, double>(a.Contained);
            var refundRes = new Dictionary<string, double>();
            var refundPartRes = new Dictionary<string, double>();
            var refundParts = new Dictionary<string, int>();
            void Add<T>(Dictionary<string, T> d, string k, T v, System.Func<T, T, T> plus) { d[k] = d.TryGetValue(k, out var x) ? plus(x, v) : v; }
            foreach (var kv in kept)
            {
                var p = kv.Key; var o = kv.Value;
                p.UpdateMass();
                dry += p.mass;
                double dm = p.mass - o.DryMass;
                if (System.Math.Abs(dm) < 1e-4) dm = 0;
                changed += System.Math.Abs(dm);
                if (o.ReplacedMass <= 0) { if (dm > 0) chargeMass += dm; else refundMass -= dm; }
                var now = new Dictionary<string, double>();
                foreach (var r in p.Resources)
                    if (!ShipyardConfig.Ignored(r.resourceName)) Add(now, r.resourceName, r.amount, (x, y) => x + y);
                foreach (var k in now.Keys.Union(o.Contained.Keys))
                {
                    now.TryGetValue(k, out double n); o.Contained.TryGetValue(k, out double was);
                    double d = n - was;
                    if (d > JobRules.AmountEpsilon) Add(chargeRes, k, d, (x, y) => x + y);
                    else if (d < -JobRules.AmountEpsilon) Add(refundRes, k, -d, (x, y) => x + y);
                }
            }
            int removed = 0;
            foreach (var kv in Original)
            {
                if (used.Contains(kv.Key) || Frozen.Contains(kv.Key)) continue;
                removed++;
                var o = kv.Value;
                refundMass += System.Math.Max(0, o.DryMass - o.ReplacedMass);
                foreach (var r in o.Contained) Add(refundRes, r.Key, r.Value, (x, y) => x + y);
                foreach (var r in o.PartResources) Add(refundPartRes, r.Key, r.Value, (x, y) => x + y);
                foreach (var r in o.Parts) Add(refundParts, r.Key, r.Value, (x, y) => x + y);
            }
            double Dens(string name) => PartResourceLibrary.Instance?.GetDefinition(name)?.density ?? 0;
            var matC = JobRules.MaterialCost(s, chargeMass, Dens);
            var matR = JobRules.MaterialCost(s, refundMass, Dens);
            var subC = JobRules.ApplySubstitutes(s, chargeRes);
            var subR = JobRules.ApplySubstitutes(s, refundRes);
            var totalC = JobRules.TotalCost(JobRules.TotalCost(matC.Amounts, subC), a.PartResources);
            var totalR = JobRules.TotalCost(JobRules.TotalCost(matR.Amounts, subR), refundPartRes);
            JobRules.NetDifference(totalC, totalR, out var net, out var refund);
            JobRules.NetDifference(a.Parts, refundParts, out var netParts, out var refundNetParts);
            var c = new DesignCost
            {
                PartCount = parts.Count,
                DryMass = dry,
                Materials = matC.Amounts.Where(kv => kv.Value > JobRules.AmountEpsilon).ToDictionary(kv => kv.Key, kv => kv.Value),
                Contained = chargeRes,
                Substitutes = subC,
                PartResources = a.PartResources,
                Parts = netParts,
                PartWorkHours = a.PartWorkHours,
                ReplacedMass = a.ReplacedMass,
                Total = net,
                MaterialError = a.MaterialError ?? matC.Error,
                IsRefit = true,
                Refund = refund,
                RefundParts = refundNetParts,
                Kept = kept.Count,
                Added = added.Count,
                Removed = removed,
                Frozen = frozen,
            };
            c.WorkHours = JobRules.WorkHours(s, a.DryMass + changed, added.Count + removed) + a.PartWorkHours;
            c.Rate = JobRules.Rate(s, ctx.EngineerLevels);
            c.EstimatedHours = JobRules.EstimatedHours(c.WorkHours, 0, c.Rate);
            return c;
        }

        /// <summary>What of the refund would not fit into the construction craft now (the Cancel refund rules, PLAN §9.2).</summary>
        public RefundPlan PlanRefund(DesignCost c)
        {
            var free = new Dictionary<string, double>();
            foreach (var p in YardParts)
                foreach (var r in p.Resources)
                {
                    free.TryGetValue(r.resourceName, out double f);
                    free[r.resourceName] = f + System.Math.Max(0, r.maxAmount - r.amount);
                }
            var plan = JobRules.RefundSplit(c.Refund, free);
            if (c.RefundParts.Count > 0)
                foreach (var kv in CargoStore.WouldLose(Port.vessel, PartList(c.RefundParts), DockedSet)) plan.PartsLost[kv.Key] = kv.Value;
            return plan;
        }

        internal static List<TakenPart> PartList(IEnumerable<KeyValuePair<string, int>> parts) =>
            parts.Where(kv => kv.Value > 0).Select(kv => new TakenPart { Name = kv.Key, Quantity = kv.Value }).ToList();

        /// <summary>Called every frame by the scenario: a refit whose design view is gone without Exit or Begin (the open
        /// failed) puts the crew back and shows the ship again.</summary>
        internal static void Watch()
        {
            var st = Current;
            if (st == null) return;
            if (EditorHost.Hosting || ShipyardScenario.Instance?.PendingReopen != null) { st.notHostedSince = -1; return; }
            if (st.notHostedSince < 0) { st.notHostedSince = Time.unscaledTime; return; }
            if (Time.unscaledTime - st.notHostedSince > 10f) st.Abandon("the design view is not open");
        }

        private void Abandon(string why)
        {
            Log("ended without a job (" + why + "): the ship is shown again and its crew goes back");
            Show();
            MoveCrewBack();
            if (Current == this) Current = null;
        }

        /// <summary>Exit (no job): everything as before the refit.</summary>
        public static void AfterExit() => Current?.Abandon("Exit");

        // ---------------------------------------------------------------- Begin: the ship goes into the job

        /// <summary>After Begin's close: the original ship leaves the port (it is stored in the job), then the job is charged and
        /// the refund paid. If the charge fails, the job turns into putting the original back.</summary>
        public static void AfterBegin(ShipyardJob job)
        {
            var st = Current;
            Current = null;
            if (st == null) { Debug.LogError($"[{ShipyardVersion.Name}] refit: Begin without a refit state"); return; }
            st.Show();
            if (!st.RemoveShip()) { Debug.LogError($"[{ShipyardVersion.Name}] refit: the docked ship could not be removed; the job is dropped"); ShipyardScenario.Instance?.Jobs.Remove(job); st.MoveCrewBack(); return; }
            ShipyardScenario.Instance?.Charge(job);
        }

        /// <summary>Releases the docked ship from the port with the stock Undock (or the node decouple for a PreAttached port), no
        /// ejection force, and removes it: its parts are saved in the job.</summary>
        private bool RemoveShip()
        {
            var dn = Port.DockingNode;
            var odn = Other.FindModulesImplementing<ModuleDockingNode>().FirstOrDefault(m => m.otherNode == dn);
            float f1 = dn.undockEjectionForce, f2 = odn != null ? odn.undockEjectionForce : 0;
            dn.undockEjectionForce = 0;
            if (odn != null) odn.undockEjectionForce = 0;
            var yard = Port.vessel;
            try
            {
                string st = dn.state ?? "";
                if (dn.otherNode != null && st.StartsWith("Docked")) { Log("undocking (" + st + ")"); dn.Undock(); }
                else if (dn.referenceNode?.attachedPart != null) { Log("decoupling the port's node (" + st + ")"); dn.Decouple(); }
            }
            catch (System.Exception e) { Debug.LogError($"[{ShipyardVersion.Name}] refit: undock failed: {e}"); }
            finally { dn.undockEjectionForce = f1; if (odn != null) odn.undockEjectionForce = f2; }
            if (Other.vessel == Port.vessel)
            {
                Log("still one vessel after the undock; decoupling the part link");
                if (Other.parent == Port.part) Other.decouple(); else if (Port.part.parent == Other) Port.part.decouple();
            }
            var ship = Other.vessel;
            if (ship == null || ship == Port.vessel) return false;
            if (FlightGlobals.ActiveVessel == ship) FlightGlobals.SetActiveVessel(Port.vessel);
            ShipyardScenario.Instance?.Attached.Remove(Other.persistentId);
            Log($"'{ship.vesselName}' ({ship.parts.Count} part(s)) released and removed into the job; the construction craft is '{Port.vessel.vesselName}' ({Port.vessel.parts.Count} part(s))");
            ship.Die();
            if (dn.fsm != null && dn.st_ready != null) { dn.otherNode = null; dn.dockedPartUId = 0; dn.fsm.StartFSM(dn.st_ready); dn.state = dn.st_ready.name; }
            if (yard != Port.vessel) Log("the build port is now on vessel " + Port.vessel.persistentId);
            return true;
        }
    }
}
