using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>
    /// What the design view needs from flight (docs/PLAN.md §5), captured at "Design craft here" and carried across the
    /// scene switch in <see cref="Current"/> (mirrored in <see cref="ShipyardScenario"/>). The scene snapshot is not persisted.
    /// </summary>
    public sealed class ConstructionContext
    {
        public const string NodeName = "CONTEXT";

        /// <summary>The active context; non-null only between "Design craft here" and leaving the design view.</summary>
        public static ConstructionContext Current { get; private set; }

        public static void Set(ConstructionContext c)
        {
            if (Current != null && Current != c) Current.DisposeSnapshot();
            Current = c;
            Debug.Log($"[{ShipyardVersion.Name}] construction context set: {c.Describe()}");
        }

        public static void Clear(string why)
        {
            if (Current == null) return;
            Debug.Log($"[{ShipyardVersion.Name}] construction context cleared ({why})");
            Current.DisposeSnapshot();
            Current = null;
        }

        public uint VesselPersistentId;
        public string VesselName = "";
        public uint PortPartPersistentId;
        public string PortNodeId = "";
        public string PortPartName = "";
        public string PortPartTitle = "";
        public string PortVariant = "";
        public BuildMode Mode;
        public EditorFacility Facility = EditorFacility.VAB;
        /// <summary>Marker points in the port frame.</summary>
        public List<Vec3> Points = new List<Vec3>();
        /// <summary>Gravity up in the port frame (ground mode).</summary>
        public Vec3 Up = Vec3.UnitY;
        public double OrbitalTolerance, GroundTolerance, GroundBuildHeight;
        /// <summary>The port frame relative to the port part's transform (so the proxy root can be placed by it).</summary>
        public Vector3 FrameLocalPosition;
        public Quaternion FrameLocalRotation = Quaternion.identity;
        /// <summary>Vessel-wide resource amounts on the construction craft.</summary>
        public Dictionary<string, double> Available = new Dictionary<string, double>();
        /// <summary>Experience level of each engineer aboard.</summary>
        public List<int> EngineerLevels = new List<int>();
        public double CapturedUT;
        /// <summary>The static scene (PLAN §6.2); in memory only, so a context restored from the save has none.</summary>
        public SceneSnapshot Snapshot;

        public void DisposeSnapshot()
        {
            Snapshot?.Dispose();
            Snapshot = null;
        }

        public int Engineers => EngineerLevels.Count;

        public double Tolerance => Mode == BuildMode.Ground ? GroundTolerance : OrbitalTolerance;

        /// <summary>The build volume from the stored inputs (same as the flight build area at capture time).</summary>
        public BuildVolumeResult BuildVolume() =>
            Mode == BuildMode.Ground
                ? GroundPrism.Build(Points, Up, GroundTolerance, GroundBuildHeight)
                : OrbitalHull.Build(Points);

        public static ConstructionContext Capture(ModuleShipyardPort port, BuildAreaReport report, ShipyardSettings s, EditorFacility facility)
        {
            var v = port.vessel;
            var p = port.part;
            var c = new ConstructionContext
            {
                VesselPersistentId = v.persistentId,
                VesselName = v.vesselName,
                PortPartPersistentId = p.persistentId,
                PortNodeId = port.DockingNode?.referenceNode?.id ?? "",
                PortPartName = p.partInfo.name,
                PortPartTitle = p.partInfo.title,
                PortVariant = p.variants != null && p.variants.SelectedVariant != null ? p.variants.SelectedVariant.Name : "",
                Mode = report.Mode,
                Facility = facility,
                Points = report.Points.ToList(),
                Up = report.Mode == BuildMode.Ground ? report.Up : Vec3.UnitY,
                OrbitalTolerance = s.OrbitalTolerance,
                GroundTolerance = s.GroundTolerance,
                GroundBuildHeight = s.GroundBuildHeight,
                FrameLocalPosition = p.transform.InverseTransformPoint(report.FramePosition),
                FrameLocalRotation = Quaternion.Inverse(p.transform.rotation) * report.FrameRotation,
                CapturedUT = Planetarium.GetUniversalTime(),
            };
            foreach (var part in v.parts)
                foreach (var r in part.Resources)
                {
                    c.Available.TryGetValue(r.resourceName, out double prev);
                    c.Available[r.resourceName] = prev + r.amount;
                }
            foreach (var crew in v.GetVesselCrew())
                if (IsEngineer(crew)) c.EngineerLevels.Add(crew.experienceLevel);
            return c;
        }

        public static bool IsEngineer(ProtoCrewMember crew) =>
            (crew.experienceTrait != null ? crew.experienceTrait.TypeName : crew.trait) == "Engineer";

        public string Describe() =>
            $"vessel '{VesselName}' id {VesselPersistentId}, port {PortPartName} ('{PortPartTitle}') id {PortPartPersistentId} node '{PortNodeId}' "
            + $"variant '{PortVariant}', mode {Mode}, facility {Facility}, {Points.Count} markers, up {Up}, engineers {Engineers}, "
            + $"resources [{string.Join(", ", Available.Select(kv => kv.Key + " " + kv.Value.ToString("F1", CultureInfo.InvariantCulture)))}]";

        // ---- editor layout (PLAN §6.3) ----

        /// <summary>Rotation from the port frame to editor world: ground gravity up → +Y; orbital outward → +Y (VAB) / +Z (SPH).</summary>
        public Quaternion FrameToEditorRotation()
        {
            if (Mode == BuildMode.Ground)
                return Quaternion.FromToRotation(BuildAreaCollector.ToVector3(Up).normalized, Vector3.up);
            return Facility == EditorFacility.SPH ? Quaternion.Euler(90f, 0f, 0f) : Quaternion.identity;
        }

        /// <summary>Where the port frame and the proxy root sit in the editor, and the build area's editor-space bounds.</summary>
        public sealed class EditorLayout
        {
            public Vector3 FramePosition;
            public Quaternion FrameRotation;
            public Vector3 RootPosition;
            public Quaternion RootRotation;
            /// <summary>Displayed build area (ground prism to the display height) plus the frame origin, in editor world.</summary>
            public Bounds AreaBounds;
        }

        public EditorLayout ComputeLayout()
        {
            var rot = FrameToEditorRotation();
            var pts = new List<Vector3> { Vector3.zero };
            var vr = BuildVolume();
            if (vr.Ok)
                pts.AddRange(vr.Volume.GetMesh(BuildAreaVisual.EditorGroundDisplayHeight).Vertices.Select(BuildAreaCollector.ToVector3));
            else
                pts.AddRange(Points.Select(BuildAreaCollector.ToVector3));
            var rotated = pts.Select(p => rot * p).ToList();
            // Frame on the vertical axis (EditorBounds clamps the camera around x = z = 0), area bottom at y = 0.
            float minY = rotated.Min(p => p.y);
            var framePos = new Vector3(0, Mathf.Max(0f, -minY), 0);
            var b = new Bounds(framePos + rotated[0], Vector3.zero);
            foreach (var p in rotated) b.Encapsulate(framePos + p);
            var l = new EditorLayout
            {
                FramePosition = framePos,
                FrameRotation = rot,
                RootRotation = rot * Quaternion.Inverse(FrameLocalRotation),
                AreaBounds = b,
            };
            l.RootPosition = framePos - l.RootRotation * FrameLocalPosition;
            return l;
        }

        // ---- persistence ----

        private static string F(double d) => d.ToString("R", CultureInfo.InvariantCulture);
        private static string V(Vec3 v) => F(v.X) + "," + F(v.Y) + "," + F(v.Z);
        private static Vec3 ParseVec3(string s)
        {
            var a = s.Split(',');
            return new Vec3(D(a[0]), D(a[1]), D(a[2]));
        }
        private static double D(string s) => double.Parse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture);

        public void Save(ConfigNode n)
        {
            n.AddValue("vesselPersistentId", VesselPersistentId);
            n.AddValue("vesselName", VesselName);
            n.AddValue("portPartPersistentId", PortPartPersistentId);
            n.AddValue("portNodeId", PortNodeId);
            n.AddValue("portPartName", PortPartName);
            n.AddValue("portPartTitle", PortPartTitle);
            n.AddValue("portVariant", PortVariant);
            n.AddValue("mode", Mode.ToString());
            n.AddValue("facility", Facility.ToString());
            n.AddValue("up", V(Up));
            n.AddValue("orbitalTolerance", F(OrbitalTolerance));
            n.AddValue("groundTolerance", F(GroundTolerance));
            n.AddValue("groundBuildHeight", F(GroundBuildHeight));
            n.AddValue("frameLocalPosition", KSPUtil.WriteVector(FrameLocalPosition));
            n.AddValue("frameLocalRotation", KSPUtil.WriteQuaternion(FrameLocalRotation));
            n.AddValue("capturedUT", F(CapturedUT));
            foreach (var p in Points) n.AddValue("point", V(p));
            foreach (var lvl in EngineerLevels) n.AddValue("engineerLevel", lvl);
            var res = n.AddNode("AVAILABLE");
            foreach (var kv in Available) res.AddValue(kv.Key, F(kv.Value));
        }

        public static ConstructionContext Load(ConfigNode n)
        {
            var c = new ConstructionContext();
            uint.TryParse(n.GetValue("vesselPersistentId"), out c.VesselPersistentId);
            uint.TryParse(n.GetValue("portPartPersistentId"), out c.PortPartPersistentId);
            c.VesselName = n.GetValue("vesselName") ?? "";
            c.PortNodeId = n.GetValue("portNodeId") ?? "";
            c.PortPartName = n.GetValue("portPartName") ?? "";
            c.PortPartTitle = n.GetValue("portPartTitle") ?? "";
            c.PortVariant = n.GetValue("portVariant") ?? "";
            System.Enum.TryParse(n.GetValue("mode") ?? "", out c.Mode);
            System.Enum.TryParse(n.GetValue("facility") ?? "VAB", out c.Facility);
            if (n.HasValue("up")) c.Up = ParseVec3(n.GetValue("up"));
            if (n.HasValue("orbitalTolerance")) c.OrbitalTolerance = D(n.GetValue("orbitalTolerance"));
            if (n.HasValue("groundTolerance")) c.GroundTolerance = D(n.GetValue("groundTolerance"));
            if (n.HasValue("groundBuildHeight")) c.GroundBuildHeight = D(n.GetValue("groundBuildHeight"));
            if (n.HasValue("frameLocalPosition")) c.FrameLocalPosition = KSPUtil.ParseVector3(n.GetValue("frameLocalPosition"));
            if (n.HasValue("frameLocalRotation")) c.FrameLocalRotation = KSPUtil.ParseQuaternion(n.GetValue("frameLocalRotation"));
            if (n.HasValue("capturedUT")) c.CapturedUT = D(n.GetValue("capturedUT"));
            foreach (var p in n.GetValues("point")) c.Points.Add(ParseVec3(p));
            foreach (var l in n.GetValues("engineerLevel")) if (int.TryParse(l, out int lvl)) c.EngineerLevels.Add(lvl);
            var res = n.GetNode("AVAILABLE");
            if (res != null)
                foreach (ConfigNode.Value v in res.values) c.Available[v.name] = D(v.value);
            return c;
        }
    }
}
