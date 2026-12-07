using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using KSP.UI;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>
    /// The stock Crew tab in the design view (user request 2026-11-28): the available list is the kerbals aboard the
    /// construction vessel, never the KSC roster, and the editor never fills seats on its own. The seats chosen are kept in
    /// the design (a CREW node: craft id, seat, name) through reopening, saving the game and the job, and the kerbals move
    /// from the construction vessel into those seats only when the craft spawns. Nothing moves while designing.
    /// </summary>
    internal static class DesignCrew
    {
        public const string NodeName = "KSPSHIPYARD_CREW";

        private static void Log(string s) => Debug.Log($"[{ShipyardVersion.Name}] crew: {s}");

        /// <summary>The kerbals aboard the construction vessel of the open design view.</summary>
        internal static List<ProtoCrewMember> YardCrew()
        {
            if (CraftSiteLaunch.AtCraftSite) return CraftSiteLaunch.SiteCrew();
            var v = DesignSession.Instance?.Port?.vessel ?? EditorHost.Port?.vessel;
            return v != null ? v.GetVesselCrew().Where(c => c != null).ToList() : new List<ProtoCrewMember>();
        }

        /// <summary>Writes the manifest's assigned seats into the design node.</summary>
        internal static void Save(ConfigNode design, VesselCrewManifest m)
        {
            if (design == null) return;
            design.RemoveNodes(NodeName);
            if (m == null) return;
            var n = new ConfigNode(NodeName);
            foreach (var pcm in m.PartManifests)
                for (int i = 0; i < pcm.partCrew.Length; i++)
                    if (!string.IsNullOrEmpty(pcm.partCrew[i])) n.AddValue("seat", pcm.PartID + "," + i + "," + pcm.partCrew[i]);
            if (n.values.Count > 0) design.AddNode(n);
        }

        internal struct Seat { public uint CraftId; public int Index; public string Name; }

        internal static List<Seat> Read(ConfigNode design)
        {
            var list = new List<Seat>();
            var n = design?.GetNode(NodeName);
            if (n == null) return list;
            foreach (var v in n.GetValues("seat"))
            {
                var f = v.Split(new[] { ',' }, 3);
                if (f.Length == 3 && uint.TryParse(f[0], out uint id) && int.TryParse(f[1], out int idx))
                    list.Add(new Seat { CraftId = id, Index = idx, Name = f[2] });
            }
            return list;
        }

        /// <summary>Session start: an empty manifest for the design, with the design's saved seats for kerbals still aboard.</summary>
        internal static void Start(ConfigNode startDesign)
        {
            var m = VesselCrewManifest.FromConfigNode(ShipConstruction.ShipConfig ?? EditorLogic.fetch.ship.SaveShip());
            var aboard = YardCrew();
            int kept = 0;
            foreach (var s in Read(startDesign))
            {
                var pcm = m.GetPartCrewManifest(s.CraftId);
                var crew = aboard.FirstOrDefault(c => c.name == s.Name);
                if (pcm == null || crew == null || s.Index < 0 || s.Index >= pcm.partCrew.Length) { Log("seat for " + s.Name + " not restored (part or kerbal gone)"); continue; }
                pcm.AddCrewToSeat(crew, s.Index);
                kept++;
            }
            ShipConstruction.ShipManifest = m;
            var d = CrewAssignmentDialog.Instance;
            if (d != null)
            {
                d.RefreshCrewLists(m, setAsDefault: false, updateUI: false);
                d.SetDefaultManifest(VesselCrewManifest.FromConfigNode(ShipConstruction.ShipConfig ?? EditorLogic.fetch.ship.SaveShip()));
            }
            GameEvents.onEditorShipCrewModified.Fire(m);
            Log($"design view crew: {aboard.Count} kerbal(s) aboard '{DesignSession.Instance?.Port?.vessel?.vesselName}' ({string.Join(", ", aboard.Select(c => c.name).ToArray())}); {kept} seat(s) restored");
        }

        /// <summary>The seats as they are now (the dialog's list when it's valid, else the editor's manifest).</summary>
        internal static VesselCrewManifest Current()
        {
            var d = CrewAssignmentDialog.Instance;
            var m = d != null ? d.GetManifest() : null;
            return m ?? ShipConstruction.ShipManifest;
        }

        // ---------------------------------------------------------------- the dialog while hosted

        /// <summary>No auto-crew from the roster while hosted: every caller merges this into the manifest it has.</summary>
        [HarmonyPatch(typeof(KerbalRoster), nameof(KerbalRoster.DefaultCrewForVessel))]
        private static class NoDefaultCrew
        {
            private static bool Prefix(ConfigNode vesselNode, ref VesselCrewManifest __result)
            {
                if (!(EditorHost.Hosting || CraftSiteLaunch.AtCraftSite) || vesselNode == null) return true;
                __result = VesselCrewManifest.FromConfigNode(vesselNode);
                return false;
            }
        }

        private static readonly System.Reflection.MethodInfo addAvail = AccessTools.Method(typeof(BaseCrewAssignmentDialog), "AddAvailItem",
            new[] { typeof(ProtoCrewMember), typeof(UIList), typeof(CrewListItem.ButtonTypes) });

        /// <summary>The available list: the construction vessel's kerbals not seated in the design.</summary>
        [HarmonyPatch(typeof(BaseCrewAssignmentDialog), "CreateAvailList")]
        private static class YardAvailList
        {
            private static bool Prefix(BaseCrewAssignmentDialog __instance, VesselCrewManifest manifest)
            {
                if (!(EditorHost.Hosting || CraftSiteLaunch.AtCraftSite) || manifest == null) return true;
                __instance.scrollListAvail.Clear(true);
                foreach (var c in YardCrew())
                    if (!manifest.Contains(c)) addAvail.Invoke(__instance, new object[] { c, null, CrewListItem.ButtonTypes.V });
                return false;
            }
        }

        /// <summary>The roster isn't the source while hosted, and the Astronaut Complex can't open in flight.</summary>
        [HarmonyPatch(typeof(CrewAssignmentDialog), nameof(CrewAssignmentDialog.ButtonAstronautComplex))]
        private static class NoAstronautComplex
        {
            private static bool Prefix() => !EditorHost.Hosting;
        }

        // ---------------------------------------------------------------- the spawn

        /// <summary>
        /// After the spawn: each saved seat's kerbal moves from the construction vessel's part into the new part (stock
        /// CrewTransfer's steps). A kerbal no longer aboard leaves the seat empty, with a message. Returns the moves made.
        /// </summary>
        internal static int MoveIn(List<Seat> seats, Vessel vessel, List<Part> newParts, string shipName)
        {
            if (seats.Count == 0 || vessel == null) return 0;
            var roster = HighLogic.CurrentGame.CrewRoster;
            int moved = 0;
            var skipped = new List<string>();
            foreach (var s in seats)
            {
                var target = newParts.FirstOrDefault(p => p != null && p.craftID == s.CraftId);
                var crew = roster[s.Name];
                var source = crew == null ? null : vessel.parts.FirstOrDefault(p => p != null && !newParts.Contains(p) && p.protoModuleCrew.Contains(crew));
                if (target == null) { Log($"{s.Name}: seat part {s.CraftId} is not in the craft; skipped"); continue; }
                if (source == null) { skipped.Add(s.Name); Log($"{s.Name}: no longer aboard '{vessel.vesselName}'; the seat on {target.partInfo.title} stays empty"); continue; }
                source.RemoveCrewmember(crew);
                bool ok = s.Index >= 0 && s.Index < target.CrewCapacity && target.protoModuleCrew.All(c => c.seatIdx != s.Index) ? target.AddCrewmemberAt(crew, s.Index) : target.AddCrewmember(crew);
                if (!ok) { source.AddCrewmember(crew); Log($"{s.Name}: {target.partInfo.title} has no free seat; stays in {source.partInfo.title}"); continue; }
                GameEvents.onCrewTransferred.Fire(new GameEvents.HostedFromToAction<ProtoCrewMember, Part>(crew, source, target));
                Log($"{s.Name} moved from {source.partInfo.title} to {target.partInfo.title} seat {crew.seatIdx}");
                moved++;
            }
            if (moved > 0 || skipped.Count > 0)
            {
                Vessel.CrewWasModified(vessel);
                if (vessel == FlightGlobals.ActiveVessel) { vessel.DespawnCrew(); ShipyardScenario.Instance.StartCoroutine(SpawnNext(vessel)); }
            }
            if (moved > 0) ScreenMessages.PostScreenMessage(Loc.T("#KSPShipyard_CrewMovedIn", moved, shipName), 6f, ScreenMessageStyle.UPPER_CENTER);
            foreach (var n in skipped)
                ScreenMessages.PostScreenMessage("<color=orange>" + Loc.T("#KSPShipyard_CrewNotAboard", n, vessel.vesselName, shipName) + "</color>", 8f, ScreenMessageStyle.UPPER_CENTER);
            return moved;
        }

        private static System.Collections.IEnumerator SpawnNext(Vessel v)
        {
            yield return null;
            if (v != null) v.SpawnCrew();
        }
    }
}
