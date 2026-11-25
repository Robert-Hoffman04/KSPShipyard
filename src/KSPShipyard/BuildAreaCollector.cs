using System.Collections.Generic;
using System.Linq;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    public enum BuildMode { None, Orbital, Ground }

    /// <summary>The build area of one port right now: markers that count, the volume, and any problems.</summary>
    public sealed class BuildAreaReport
    {
        public BuildMode Mode;
        public Vector3 FramePosition;
        public Quaternion FrameRotation;
        /// <summary>Markers that form the area, and their points in the port frame (same order).</summary>
        public readonly List<ModuleBuildMarker> Markers = new List<ModuleBuildMarker>();
        public readonly List<Vec3> Points = new List<Vec3>();
        public int CraftMarkers, PlacedMarkers, PlacedOutOfRange;
        /// <summary>Gravity up in the port frame (ground mode).</summary>
        public Vec3 Up;
        public BuildVolumeResult Result;
        public readonly List<string> Problems = new List<string>();
        public readonly List<string> Notes = new List<string>();

        public bool Ok => Result != null && Result.Ok;

        public string Summary()
        {
            string vol = Result == null ? "none"
                : !Result.Ok ? Result.Problem.ToString()
                : Result.Volume is OrbitalHull oh ? $"hull {oh.Hull.Vertices.Count} vertices {oh.Hull.FaceCount} faces"
                : Result.Volume is GroundPrism gp ? $"prism {gp.Polygon.Count}-gon base {gp.BaseHeight:F2} m top {gp.TopHeight:F0} m"
                : "?";
            return $"mode={Mode} markers={Markers.Count} (craft {CraftMarkers}, placed {PlacedMarkers}, placed out of range {PlacedOutOfRange}) "
                + $"volume={vol} problems=[{string.Join(" | ", Problems)}] notes=[{string.Join(" | ", Notes)}]";
        }
    }

    public static class BuildAreaCollector
    {
        public static BuildMode ModeFor(Vessel v)
        {
            switch (v.situation)
            {
                case Vessel.Situations.LANDED:
                case Vessel.Situations.SPLASHED:
                case Vessel.Situations.PRELAUNCH:
                    return BuildMode.Ground;
                case Vessel.Situations.ORBITING:
                case Vessel.Situations.SUB_ORBITAL:
                case Vessel.Situations.ESCAPING:
                    return BuildMode.Orbital;
                default:
                    return BuildMode.None;
            }
        }

        public static Vec3 ToVec3(Vector3 v) => new Vec3(v.x, v.y, v.z);
        public static Vector3 ToVector3(Vec3 v) => new Vector3((float)v.X, (float)v.Y, (float)v.Z);

        /// <summary>A loaded landed vessel made only of ground marker parts (a marker placed on EVA).</summary>
        public static bool IsPlacedGroundMarker(Vessel v) =>
            v.loaded && v.LandedOrSplashed && v.parts.Count > 0
            && v.parts.All(p => p.FindModulesImplementing<ModuleBuildMarker>().Any(m => m.Type == MarkerType.Ground));

        /// <summary>
        /// The build area as it would be in flight, for a port on the craft open in the stock VAB/SPH (PLAN §7.1): the markers
        /// of the given type on the craft (placed ground markers don't exist there), up being the editor's up (the craft stands
        /// on the ground as it stands in the editor).
        /// </summary>
        public static BuildAreaReport CollectEditor(ModuleShipyardPort port, IEnumerable<Part> craft, BuildMode mode, ShipyardSettings s)
        {
            var r = new BuildAreaReport { Mode = mode };
            port.GetFrame(out r.FramePosition, out r.FrameRotation);
            var toLocal = Matrix4x4.TRS(r.FramePosition, r.FrameRotation, Vector3.one).inverse;
            var type = mode == BuildMode.Ground ? MarkerType.Ground : MarkerType.Orbital;
            foreach (var m in craft.Where(p => p != null).SelectMany(p => p.FindModulesImplementing<ModuleBuildMarker>()))
                if (m.Type == type)
                {
                    r.Markers.Add(m);
                    r.Points.Add(ToVec3(toLocal.MultiplyPoint3x4(m.WorldPoint)));
                }
            r.CraftMarkers = r.Markers.Count;
            if (mode == BuildMode.Ground)
            {
                r.Up = ToVec3(toLocal.MultiplyVector(Vector3.up).normalized);
                r.Result = GroundPrism.Build(r.Points, r.Up, s.GroundTolerance, s.GroundBuildHeight);
            }
            else r.Result = OrbitalHull.Build(r.Points);
            return r;
        }

        public static BuildAreaReport Collect(ModuleShipyardPort port, ShipyardSettings s)
        {
            var r = new BuildAreaReport();
            var vessel = port.vessel;
            port.GetFrame(out r.FramePosition, out r.FrameRotation);
            var toLocal = Matrix4x4.TRS(r.FramePosition, r.FrameRotation, Vector3.one).inverse;
            r.Mode = ModeFor(vessel);

            var onCraft = vessel.parts.SelectMany(p => p.FindModulesImplementing<ModuleBuildMarker>()).ToList();
            int orbitalOnCraft = onCraft.Count(m => m.Type == MarkerType.Orbital);
            int groundOnCraft = onCraft.Count - orbitalOnCraft;

            if (!port.IsPortFree(out var why))
                r.Problems.Add(Loc.T("#KSPShipyard_PortNotFree", why));

            void Add(ModuleBuildMarker m)
            {
                r.Markers.Add(m);
                r.Points.Add(ToVec3(toLocal.MultiplyPoint3x4(m.WorldPoint)));
            }

            switch (r.Mode)
            {
                case BuildMode.None:
                    r.Problems.Add(Loc.T("#KSPShipyard_NoAreaSituation", Vessel.GetSituationString(vessel)));
                    return r;

                case BuildMode.Orbital:
                    foreach (var m in onCraft.Where(m => m.Type == MarkerType.Orbital)) Add(m);
                    r.CraftMarkers = r.Markers.Count;
                    if (groundOnCraft > 0)
                        r.Problems.Add(Loc.T("#KSPShipyard_GroundIgnored", groundOnCraft));
                    if (orbitalOnCraft == 0 && groundOnCraft > 0)
                        r.Problems.Add(Loc.T("#KSPShipyard_OnlyGround"));
                    r.Result = OrbitalHull.Build(r.Points);
                    break;

                case BuildMode.Ground:
                    foreach (var m in onCraft.Where(m => m.Type == MarkerType.Ground)) Add(m);
                    r.CraftMarkers = r.Markers.Count;
                    if (orbitalOnCraft > 0)
                        r.Problems.Add(Loc.T("#KSPShipyard_OrbitalIgnored", orbitalOnCraft));
                    foreach (var v in FlightGlobals.VesselsLoaded)
                    {
                        if (v == vessel || !IsPlacedGroundMarker(v)) continue;
                        foreach (var p in v.parts)
                        {
                            var m = p.FindModuleImplementing<ModuleBuildMarker>();
                            double d = Vector3.Distance(m.WorldPoint, r.FramePosition);
                            if (d <= s.GroundMarkerRange) { Add(m); r.PlacedMarkers++; }
                            else
                            {
                                r.PlacedOutOfRange++;
                                r.Notes.Add(Loc.T("#KSPShipyard_PlacedOutOfRange", d.ToString("F0"), s.GroundMarkerRange.ToString("F0")));
                            }
                        }
                    }
                    var g = FlightGlobals.getGeeForceAtPosition(r.FramePosition);
                    r.Up = ToVec3(toLocal.MultiplyVector(-(Vector3)g).normalized);
                    r.Result = GroundPrism.Build(r.Points, r.Up, s.GroundTolerance, s.GroundBuildHeight);
                    break;
            }

            if (!r.Result.Ok)
            {
                string kind = Loc.T(r.Mode == BuildMode.Orbital ? "#KSPShipyard_KindOrbital" : "#KSPShipyard_KindGround");
                string need = Loc.T(r.Mode == BuildMode.Orbital ? "#KSPShipyard_NeedOrbital" : "#KSPShipyard_NeedGround");
                switch (r.Result.Problem)
                {
                    case BuildAreaProblem.TooFewPoints:
                        r.Problems.Add(Loc.T("#KSPShipyard_TooFew", kind, r.Markers.Count, need));
                        break;
                    case BuildAreaProblem.Degenerate:
                        r.Problems.Add(Loc.T("#KSPShipyard_Degenerate", kind, r.Result.Message, need));
                        break;
                    default:
                        r.Problems.Add(r.Result.Message);
                        break;
                }
            }
            return r;
        }
    }
}
