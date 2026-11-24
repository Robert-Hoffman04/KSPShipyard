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
                r.Problems.Add("The build port is not free: " + why + ".");

            void Add(ModuleBuildMarker m)
            {
                r.Markers.Add(m);
                r.Points.Add(ToVec3(toLocal.MultiplyPoint3x4(m.WorldPoint)));
            }

            switch (r.Mode)
            {
                case BuildMode.None:
                    r.Problems.Add($"No build area while {vessel.situation.ToString().ToLowerInvariant().Replace('_', ' ')}: "
                        + "orbital markers work in space, ground markers while landed or splashed.");
                    return r;

                case BuildMode.Orbital:
                    foreach (var m in onCraft.Where(m => m.Type == MarkerType.Orbital)) Add(m);
                    r.CraftMarkers = r.Markers.Count;
                    if (groundOnCraft > 0)
                        r.Problems.Add($"{groundOnCraft} ground marker(s) ignored: ground markers only work while landed or splashed.");
                    if (orbitalOnCraft == 0 && groundOnCraft > 0)
                        r.Problems.Add("This craft has only ground markers; it needs orbital markers in space.");
                    r.Result = OrbitalHull.Build(r.Points);
                    break;

                case BuildMode.Ground:
                    foreach (var m in onCraft.Where(m => m.Type == MarkerType.Ground)) Add(m);
                    r.CraftMarkers = r.Markers.Count;
                    if (orbitalOnCraft > 0)
                        r.Problems.Add($"{orbitalOnCraft} orbital marker(s) ignored: orbital markers only work in space.");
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
                                r.Notes.Add($"Placed marker {d:F0} m away is out of range ({s.GroundMarkerRange:F0} m).");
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
                string kind = r.Mode == BuildMode.Orbital ? "orbital" : "ground";
                string need = r.Mode == BuildMode.Orbital ? "at least 4 not all in one plane" : "at least 3 not all in one line";
                switch (r.Result.Problem)
                {
                    case BuildAreaProblem.TooFewPoints:
                        r.Problems.Add($"Too few {kind} markers: {r.Markers.Count} found, need {need}.");
                        break;
                    case BuildAreaProblem.Degenerate:
                        r.Problems.Add($"Degenerate {kind} marker layout ({r.Result.Message}); need {need}.");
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
