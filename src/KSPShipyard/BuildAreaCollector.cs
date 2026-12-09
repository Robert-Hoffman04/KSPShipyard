using System.Collections.Generic;
using System.Linq;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    public enum BuildMode { None, Orbital, Ground, Flood }

    /// <summary>The build area of one port right now: markers that count, the volume, and any problems.</summary>
    public sealed class BuildAreaReport
    {
        public BuildMode Mode;
        public Vector3 FramePosition;
        public Quaternion FrameRotation;
        /// <summary>Markers that form the area, and their points in the port frame (same order).</summary>
        public readonly List<ModuleBuildMarker> Markers = new List<ModuleBuildMarker>();
        public readonly List<Vec3> Points = new List<Vec3>();
        /// <summary>The points drawn as balls: lamps, not the built-in areas of pads and docks.</summary>
        public readonly List<Vec3> LampPoints = new List<Vec3>();
        public int CraftMarkers, PlacedMarkers, PlacedOutOfRange;
        /// <summary>Gravity up in the port frame (ground mode).</summary>
        public Vec3 Up;
        public BuildVolumeResult Result;
        /// <summary>Flood mode: the filled space and where it leaks.</summary>
        public FloodOutcome Flood;

        /// <summary>Changes when what is drawn changes (marker points, or a new flood result).</summary>
        public string VisualKey => Mode + ":" + string.Join(";", Points.Select(p => $"{p.X:F2},{p.Y:F2},{p.Z:F2}").ToArray())
            + (Flood != null ? ":flood" + Flood.Version : "") + ":" + (Ok ? "ok" : "no");
        public readonly List<string> Problems = new List<string>();
        public readonly List<string> Notes = new List<string>();

        internal void AddPoints(ModuleBuildMarker m, Matrix4x4 toLocal)
        {
            foreach (var p in m.WorldPoints)
            {
                var l = BuildAreaCollector.ToVec3(toLocal.MultiplyPoint3x4(p));
                Points.Add(l);
                if (!(m is ModuleBuildPad)) LampPoints.Add(l);
            }
        }

        public bool Ok => Result != null && Result.Ok;

        public string Summary()
        {
            string vol = Result == null ? "none"
                : !Result.Ok ? Result.Problem.ToString()
                : Result.Volume is OrbitalHull oh ? $"hull {oh.Hull.Vertices.Count} vertices {oh.Hull.FaceCount} faces"
                : Result.Volume is GroundPrism gp ? $"prism {gp.Polygon.Count}-gon base {gp.BaseHeight:F2} m top {gp.TopHeight:F0} m"
                : Result.Volume is FloodVolume ? "flood " + Flood?.Describe()
                : "?";
            if (Result != null && !Result.Ok && Flood != null) vol = "flood " + Flood.Describe();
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
            port.GetFrame(out var fp, out var fr);
            return CollectParts(fp, fr, Vector3.up, craft, mode, s);
        }

        /// <summary>The area the given parts' markers make in the given frame, up being <paramref name="worldUp"/> (ground mode):
        /// the editor port's check above, and the craft-site vessel drawn in the immersive editor (CraftSiteArea).</summary>
        public static BuildAreaReport CollectParts(Vector3 framePosition, Quaternion frameRotation, Vector3 worldUp, IEnumerable<Part> craft, BuildMode mode, ShipyardSettings s)
        {
            var r = new BuildAreaReport { Mode = mode, FramePosition = framePosition, FrameRotation = frameRotation };
            var toLocal = Matrix4x4.TRS(r.FramePosition, r.FrameRotation, Vector3.one).inverse;
            var type = mode == BuildMode.Ground ? MarkerType.Ground : mode == BuildMode.Flood ? MarkerType.Flood : MarkerType.Orbital;
            foreach (var m in craft.Where(p => p != null).SelectMany(p => p.FindModulesImplementing<ModuleBuildMarker>()))
                if (m.Type == type)
                {
                    r.Markers.Add(m);
                    r.AddPoints(m, toLocal);
                }
            r.CraftMarkers = r.Markers.Count;
            if (mode == BuildMode.Flood)
            {
                if (r.Markers.Count == 0) { r.Result = BuildVolumeResult.Failure(BuildAreaProblem.TooFewPoints, "no flood marker"); return r; }
                r.Flood = FloodArea.Outcome(r.Markers, toLocal, s);
                r.Result = r.Flood.Result;
            }
            else if (mode == BuildMode.Ground)
            {
                r.Up = ToVec3(toLocal.MultiplyVector(worldUp).normalized);
                r.Result = GroundPrism.Build(r.Points, r.Up, s.GroundTolerance, s.GroundBuildHeight);
            }
            else r.Result = OrbitalHull.Build(r.Points, OrbitalHull.GameEps);
            return r;
        }

        /// <summary>Why the report's area is not valid, for the player.</summary>
        public static string ProblemText(BuildAreaReport r, ShipyardSettings s)
        {
            switch (r.Result.Problem)
            {
                case BuildAreaProblem.Leak: return Loc.T("#KSPShipyard_FloodLeak");
                case BuildAreaProblem.TooLarge: return Loc.T("#KSPShipyard_FloodTooLarge", s.FloodMaxSize.ToString("F0"));
                case BuildAreaProblem.Blocked: return Loc.T("#KSPShipyard_FloodBlocked");
                case BuildAreaProblem.Pending: return Loc.T("#KSPShipyard_FloodPending");
                case BuildAreaProblem.PortOutside: return Loc.T("#KSPShipyard_FloodPortOutside");
                case BuildAreaProblem.NotScanned: return Loc.T("#KSPShipyard_FloodNotScanned");
            }
            if (r.Mode == BuildMode.Flood) return r.Result.Message;
            string kind = Loc.T(r.Mode == BuildMode.Orbital ? "#KSPShipyard_KindOrbital" : "#KSPShipyard_KindGround");
            string need = Loc.T(r.Mode == BuildMode.Orbital ? "#KSPShipyard_NeedOrbital" : "#KSPShipyard_NeedGround");
            switch (r.Result.Problem)
            {
                case BuildAreaProblem.TooFewPoints: return Loc.T("#KSPShipyard_TooFew", kind, r.Points.Count, need);
                case BuildAreaProblem.Degenerate: return Loc.T("#KSPShipyard_Degenerate", kind, r.Result.Message, need);
                default: return r.Result.Message;
            }
        }

        public static BuildAreaReport Collect(ModuleShipyardPort port, ShipyardSettings s)
        {
            port.GetFrame(out var pos, out var rot);
            return Collect(port.vessel, pos, rot, port, s);
        }

        /// <summary>The build area of a vessel in the given frame; <paramref name="port"/> may be null (a construction site, PLAN §16).</summary>
        public static BuildAreaReport Collect(Vessel vessel, Vector3 framePosition, Quaternion frameRotation, ModuleShipyardPort port, ShipyardSettings s)
        {
            var r = new BuildAreaReport();
            r.FramePosition = framePosition; r.FrameRotation = frameRotation;
            var toLocal = Matrix4x4.TRS(r.FramePosition, r.FrameRotation, Vector3.one).inverse;
            r.Mode = ModeFor(vessel);

            var onCraft = vessel.parts.SelectMany(p => p.FindModulesImplementing<ModuleBuildMarker>()).ToList();
            int orbitalOnCraft = onCraft.Count(m => m.Type == MarkerType.Orbital && !(m is ModuleBuildPad));
            int floodOnCraft = onCraft.Count(m => m.Type == MarkerType.Flood);
            // For the notes on ignored markers: a launch pad or dock aboard is not one the player placed as a marker.
            int groundOnCraft = onCraft.Count(m => m.Type == MarkerType.Ground && !(m is ModuleBuildPad));
            // Flood markers on the craft make the area wherever there is one (landed or in space); other markers are ignored.
            if (r.Mode != BuildMode.None && floodOnCraft > 0) r.Mode = BuildMode.Flood;

            if (port != null && !port.IsPortFree(out var why))
                r.Problems.Add(Loc.T("#KSPShipyard_PortNotFree", why));

            void Add(ModuleBuildMarker m)
            {
                r.Markers.Add(m);
                r.AddPoints(m, toLocal);
            }

            switch (r.Mode)
            {
                case BuildMode.None:
                    r.Problems.Add(Loc.T("#KSPShipyard_NoAreaSituation", Vessel.GetSituationString(vessel)));
                    return r;

                case BuildMode.Flood:
                    foreach (var m in onCraft.Where(m => m.Type == MarkerType.Flood)) Add(m);
                    r.CraftMarkers = r.Markers.Count;
                    if (orbitalOnCraft + groundOnCraft > 0)
                        r.Notes.Add(Loc.T("#KSPShipyard_FloodOthersIgnored", orbitalOnCraft + groundOnCraft));
                    r.Flood = FloodArea.Outcome(r.Markers, toLocal, s);
                    r.Result = r.Flood.Result;
                    break;

                case BuildMode.Orbital:
                    foreach (var m in onCraft.Where(m => m.Type == MarkerType.Orbital)) Add(m);
                    r.CraftMarkers = r.Markers.Count;
                    if (groundOnCraft > 0)
                        r.Problems.Add(Loc.T("#KSPShipyard_GroundIgnored", groundOnCraft));
                    if (r.Markers.Count == 0 && groundOnCraft > 0)
                        r.Problems.Add(Loc.T("#KSPShipyard_OnlyGround"));
                    r.Result = OrbitalHull.Build(r.Points, OrbitalHull.GameEps);
                    break;

                case BuildMode.Ground:
                    foreach (var m in onCraft.Where(m => m.Type == MarkerType.Ground)) Add(m);
                    r.CraftMarkers = r.Markers.Count;
                    if (orbitalOnCraft > 0)
                        r.Problems.Add(Loc.T("#KSPShipyard_OrbitalIgnored", orbitalOnCraft));
                    foreach (var v in FlightGlobals.VesselsLoaded)
                    {
                        if (v == vessel || !v.LandedOrSplashed) continue;
                        bool lamps = IsPlacedGroundMarker(v);
                        foreach (var m in v.parts.SelectMany(p => p.FindModulesImplementing<ModuleBuildMarker>()))
                        {
                            // A launch pad counts on any landed craft, a lamp only planted on its own.
                            if (m.Type != MarkerType.Ground || !(lamps || m is ModuleBuildPad)) continue;
                            var ds = m.WorldPoints.Select(p => (double)Vector3.Distance(p, r.FramePosition)).ToList();
                            if (ds.Count == 0) continue;
                            double d = ds.Min();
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

            if (!r.Result.Ok) r.Problems.Add(ProblemText(r, ShipyardConfig.Settings));
            return r;
        }
    }
}
