using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>Cost and requirement summary of the current design (PLAN §8, §9.1).</summary>
    public sealed class DesignCost
    {
        public int PartCount;
        public double DryMass;
        public Dictionary<string, double> Materials = new Dictionary<string, double>();
        public Dictionary<string, double> Contained = new Dictionary<string, double>();
        public Dictionary<string, double> Total = new Dictionary<string, double>();
        public string MaterialError;
        public double WorkHours;
        public double Rate;
        public double EstimatedHours;
    }

    /// <summary>An oriented box (centre plus three half-axis vectors), for the overlap warning (PLAN §7.2).</summary>
    public struct Obb
    {
        public Vector3 Center, A0, A1, A2;

        public static Obb From(Matrix4x4 m, Bounds local) => new Obb
        {
            Center = m.MultiplyPoint3x4(local.center),
            A0 = m.MultiplyVector(new Vector3(local.extents.x, 0, 0)),
            A1 = m.MultiplyVector(new Vector3(0, local.extents.y, 0)),
            A2 = m.MultiplyVector(new Vector3(0, 0, local.extents.z)),
        };

        private float Project(Vector3 l) => Mathf.Abs(Vector3.Dot(A0, l)) + Mathf.Abs(Vector3.Dot(A1, l)) + Mathf.Abs(Vector3.Dot(A2, l));

        /// <summary>Separating-axis test; boxes overlap only if they interpenetrate by more than <paramref name="tolerance"/> on every axis.</summary>
        public static bool Overlap(Obb a, Obb b, float tolerance)
        {
            var d = b.Center - a.Center;
            var aa = new[] { a.A0, a.A1, a.A2 };
            var bb = new[] { b.A0, b.A1, b.A2 };
            bool Separated(Vector3 l)
            {
                float m = l.magnitude;
                if (m < 1e-6f) return false;
                l /= m;
                return Mathf.Abs(Vector3.Dot(d, l)) >= a.Project(l) + b.Project(l) - tolerance;
            }
            foreach (var x in aa) if (Separated(x)) return false;
            foreach (var y in bb) if (Separated(y)) return false;
            foreach (var x in aa)
                foreach (var y in bb)
                    if (Separated(Vector3.Cross(x, y))) return false;
            return true;
        }
    }

    /// <summary>
    /// The design on the real build port while KSP's editor is hosted in flight (PLAN §3, §7.2, §8): the proxy root sits exactly
    /// on the real port part (same part, same pose, its meshes hidden so the real port shows), the build area is drawn and
    /// checked, the cost panel is shown, and Launch/Exit become Begin construction/Exit, both closing in place.
    /// </summary>
    public class DesignSession : MonoBehaviour
    {
        public const string BackupSave = "shipyard-before-design";
        public const string LockId = "KSPShipyard_design";
        private const float CheckInterval = 0.25f;
        public static readonly Color OutsideColor = new Color(1f, 0.1f, 0.05f);
        public static readonly Color OverlapColor = new Color(1f, 0.85f, 0.1f);
        public const float OverlapTolerance = 0.05f;

        public static DesignSession Instance { get; private set; }

        public ModuleShipyardPort Port { get; private set; }
        public ConstructionContext Context { get; private set; }
        public BuildVolume Volume { get; private set; }
        public DesignCost Cost { get; private set; }
        public readonly List<Part> OutsideParts = new List<Part>();
        public readonly List<Part> OverlapParts = new List<Part>();
        public readonly List<string> BlockReasons = new List<string>();
        public bool CanBegin => BlockReasons.Count == 0 && !leaving;
        /// <summary>The job Begin created (for the dev driver), until the next session.</summary>
        public static ShipyardJob LastBegun { get; private set; }

        private GameObject areaVisual;
        private readonly List<Obb> worldBoxes = new List<Obb>();
        private readonly List<string> worldBoxNames = new List<string>();
        private readonly HashSet<Part> redParts = new HashSet<Part>();
        private float nextCheck;
        private string lastLogged;
        private bool leaving;
        private bool uiHidden;

        private static void Log(string s) => Debug.Log($"[{ShipyardVersion.Name}] design: {s}");

        // ---------------------------------------------------------------- entry

        /// <summary>Reasons the design view can't be opened for this port now; empty when it can.</summary>
        public static List<string> PreChecks(ModuleShipyardPort port, out BuildAreaReport report)
        {
            var problems = new List<string>();
            report = null;
            if (!HighLogic.LoadedSceneIsFlight) { problems.Add("Only available in flight."); return problems; }
            var v = port.vessel;
            if (v == null || v != FlightGlobals.ActiveVessel) problems.Add("The construction craft must be the active vessel.");
            if (!port.IsPortFree(out var why)) problems.Add("The build port is not free: " + why + ".");
            var job = ShipyardScenario.Instance?.JobForPort(port.part.persistentId);
            if (job != null) problems.Add($"This port already has a {job.State.ToString().ToLowerInvariant()} construction job.");
            if (v != null)
            {
                report = BuildAreaCollector.Collect(port, ShipyardConfig.Settings);
                if (!report.Ok)
                    problems.Add("The build area is not valid" + (report.Problems.Count > 0 ? ": " + report.Problems[0] : "."));
            }
            if (TimeWarp.CurrentRate > 1f) problems.Add("Stop time warp first.");
            if (EditorHost.Hosting) problems.Add("The design view is already open.");
            return problems;
        }

        /// <summary>"Design craft here": backup save (PLAN §8), then KSP's editor hosted in place (§3).</summary>
        public static bool Enter(ModuleShipyardPort port, ConfigNode design = null)
        {
            var problems = PreChecks(port, out _);
            if (problems.Count > 0)
            {
                foreach (var p in problems)
                    ScreenMessages.PostScreenMessage("<color=orange>Can't design here: " + p + "</color>", 6f, ScreenMessageStyle.UPPER_CENTER);
                Log("Design craft here refused: " + string.Join(" | ", problems));
                return false;
            }
            if (design == null && FlightGlobals.ClearToSave() == ClearToSaveStatus.CLEAR)
            {
                GamePersistence.SaveGame(BackupSave, HighLogic.SaveFolder, SaveMode.OVERWRITE);
                Log("saved " + BackupSave);
            }
            return EditorHost.Open(port, design);
        }

        /// <summary>The craft file the hosted editor starts from: the given design, or a one-part craft (a copy of the port part, same variant).</summary>
        internal static string WriteStartCraft(ModuleShipyardPort port, ConfigNode design)
        {
            var path = Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, "KSPShipyard", "design-start.craft");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (design != null)
            {
                design.Save(path);
                return path;
            }
            var p = port.part;
            string variant = p.variants != null && p.variants.SelectedVariant != null ? p.variants.SelectedVariant.Name : "";
            var sb = new StringBuilder();
            sb.Append("ship = ").Append(port.vessel.vesselName).Append(" addition\n")
              .Append("version = ").Append(Versioning.version_major).Append('.').Append(Versioning.version_minor).Append('.').Append(Versioning.Revision).Append('\n')
              .Append("description = KSPShipyard design for ").Append(port.vessel.vesselName).Append('\n')
              .Append("type = ").Append(port.DesignInSPH ? "SPH" : "VAB").Append('\n')
              .Append("size = 1,1,1\nsteamPublishedFileId = 0\npersistentId = 0\nrot = 0,0,0,1\nmissionFlag = Squad/Flags/default\nvesselType = Ship\n");
            sb.Append("PART\n{\n\tpart = ").Append(p.partInfo.name).Append("_4294967295\n\tpartName = Part\n\tpersistentId = 0\n")
              .Append("\tpos = 0,0,0\n\tattPos = 0,0,0\n\tattPos0 = 0,0,0\n\trot = 0,0,0,1\n\tattRot = 0,0,0,1\n\tattRot0 = 0,0,0,1\n")
              .Append("\tmir = 1,1,1\n\tsymMethod = Radial\n\tautostrutMode = Off\n\trigidAttachment = False\n\tistg = 0\n\tresPri = 0\n\tdstg = 0\n\tsidx = -1\n\tsqor = -1\n\tsepI = 0\n\tattm = 0\n\tmodCost = 0\n\tmodMass = 0\n\tmodSize = 0,0,0\n")
              .Append("\tEVENTS\n\t{\n\t}\n\tACTIONS\n\t{\n\t}\n\tPARTDATA\n\t{\n\t}\n");
            if (!string.IsNullOrEmpty(variant))
                sb.Append("\tMODULE\n\t{\n\t\tname = ModulePartVariants\n\t\tisEnabled = True\n\t\tselectedVariant = ").Append(variant).Append("\n\t}\n");
            sb.Append("}\n");
            File.WriteAllText(path, sb.ToString());
            return path;
        }

        // ---------------------------------------------------------------- lifecycle

        internal void Init(ModuleShipyardPort port)
        {
            Instance = this;
            Port = port;
            LastBegun = null;
            var report = BuildAreaCollector.Collect(port, ShipyardConfig.Settings);
            Context = ConstructionContext.Capture(port, report, ShipyardConfig.Settings, EditorHost.Facility);
            ConstructionContext.Set(Context);
            var vr = Context.BuildVolume();
            Volume = vr.Ok ? vr.Volume : null;

            // The real world's vessels, for the overlap warning; they don't move while frozen.
            // The build port itself is excluded: the design is attached to it.
            foreach (var v in FlightGlobals.VesselsLoaded)
                foreach (var p in v.parts)
                    if (p != port.part)
                        foreach (var b in PartBoxes(p))
                        {
                            worldBoxes.Add(b); worldBoxNames.Add(v.vesselName + "/" + p.partInfo.name);
                            Log($"world box {p.partInfo.name}: half extents {b.A0.magnitude:F2} {b.A1.magnitude:F2} {b.A2.magnitude:F2}");
                        }

            var el = EditorLogic.fetch;
            el.launchBtn.onClick.RemoveAllListeners();
            el.launchBtn.onClick.AddListener(BeginConstruction);
            el.exitBtn.onClick.RemoveAllListeners();
            el.exitBtn.onClick.AddListener(Exit);
            el.switchEditorBtn.onClick.RemoveAllListeners();
            el.switchEditorBtn.onClick.AddListener(SwitchStyle);
            var tip = el.launchBtn.GetComponent<KSP.UI.TooltipTypes.TooltipController_Text>();
            if (tip != null) tip.textString = "Begin construction";
            var stip = el.switchEditorBtn.GetComponent<KSP.UI.TooltipTypes.TooltipController_Text>();
            if (stip != null) stip.textString = EditorHost.Facility == EditorFacility.VAB ? "Design in SPH style (keeps the design)" : "Design in VAB style (keeps the design)";
            // Placeholder parts carry no crew (PLAN §8); New would drop the port root.
            InputLockManager.SetControlLock(ControlTypes.EDITOR_NEW | ControlTypes.EDITOR_CREW, LockId);
            if (el.editorScreen == EditorScreen.Crew) el.SelectPanelParts();

            areaVisual = BuildAreaVisual.Create("KSPShipyard design build area", Context.Mode, Context.Points, Volume,
                BuildAreaVisual.GroundDisplayHeight, 0.07f);
            PlaceArea();
            GameEvents.onHideUI.Add(OnHideUI);
            GameEvents.onShowUI.Add(OnShowUI);
            Log("session on " + Context.Describe() + "; build volume " + (Volume != null ? "ok" : vr.Message) + "; " + worldBoxes.Count + " world part boxes");
            Check();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            ClearRefusal();
            GameEvents.onHideUI.Remove(OnHideUI);
            GameEvents.onShowUI.Remove(OnShowUI);
            InputLockManager.RemoveControlLock(LockId);
            BuildAreaVisual.Destroy(areaVisual);
            foreach (var p in redParts) if (p != null) { p.SetHighlightDefault(); }
            ConstructionContext.Clear("design view closed");
        }

        private void OnHideUI() => uiHidden = true;
        private void OnShowUI() => uiHidden = false;

        private void PlaceArea()
        {
            if (areaVisual == null || Port == null) return;
            Port.GetFrame(out var fp, out var fr);
            areaVisual.transform.SetPositionAndRotation(fp, fr);
        }

        public void SetAreaVisible(bool on) { if (areaVisual != null) areaVisual.SetActive(on); }

        private void Update()
        {
            if (leaving || !EditorHost.Ready) return;
            KeepRootOnPort();
            if (Time.unscaledTime >= nextCheck) Check();
        }

        /// <summary>The proxy root stays exactly on the real port, with its meshes hidden (the real port renders there). Undo
        /// and load rebuild the root part, so this is re-applied.</summary>
        private void KeepRootOnPort()
        {
            var root = EditorLogic.RootPart;
            if (root == null || Port == null) return;
            var t = Port.part.transform;
            if ((root.transform.position - t.position).sqrMagnitude > 1e-8f || Quaternion.Angle(root.transform.rotation, t.rotation) > 0.001f)
            {
                root.transform.SetPositionAndRotation(t.position, t.rotation);
                EditorLogic.fetch.SetBackup();
            }
            EditorHost.HideProxyMeshes(root);
        }

        // ---------------------------------------------------------------- area check and cost (PLAN §7.2, §8, §9)

        /// <summary>The "Can't begin construction" message shown for a refused Begin, and the reasons it named.</summary>
        public ScreenMessage RefusalMessage { get; private set; }
        private string refusalReasons;

        /// <summary>Design parts are editor parts: their modules answer in the editor context (variant mass, TweakScale...).</summary>
        public void Check()
        {
            EditorHostPatches.EditorScope.Enter();
            try { CheckInScope(); }
            finally { EditorHostPatches.EditorScope.Exit(); }
            // A refusal message goes as soon as what it said no longer holds.
            if (RefusalMessage != null && string.Join(" ", BlockReasons.ToArray()) != refusalReasons) ClearRefusal();
        }

        private void ClearRefusal()
        {
            if (RefusalMessage != null) ScreenMessages.RemoveMessage(RefusalMessage);
            RefusalMessage = null;
            refusalReasons = null;
        }

        private void CheckInScope()
        {
            nextCheck = Time.unscaledTime + CheckInterval;
            var el = EditorLogic.fetch;
            var root = EditorLogic.RootPart;
            if (el == null || el.ship == null || root == null || Port == null) return;
            var parts = el.ship.parts.Where(p => p != null && p != root).ToList();

            OutsideParts.Clear();
            Port.GetFrame(out var fp, out var fr);
            PlaceArea();
            if (Volume != null)
            {
                var toFrame = Matrix4x4.TRS(fp, fr, Vector3.one).inverse;
                double tol = Context.Tolerance;
                foreach (var p in parts)
                    foreach (var w in TestPoints(p))
                        if (!Volume.Contains(BuildAreaCollector.ToVec3(toFrame.MultiplyPoint3x4(w)), tol)) { OutsideParts.Add(p); break; }
            }
            OverlapParts.Clear();
            var hitNames = new HashSet<string>();
            foreach (var p in parts)
            {
                bool hit = false;
                foreach (var pb in PartBoxes(p))
                    for (int i = 0; i < worldBoxes.Count; i++)
                        if (Obb.Overlap(pb, worldBoxes[i], OverlapTolerance)) { hit = true; hitNames.Add(p.partInfo.name + "~" + worldBoxNames[i]); }
                if (hit) OverlapParts.Add(p);
            }
            UpdateRed();

            Cost = ComputeCost(parts, Context);
            BlockReasons.Clear();
            if (Volume == null) BlockReasons.Add("The build area is not valid.");
            if (parts.Count == 0) BlockReasons.Add("Attach at least one part to the build port.");
            if (OutsideParts.Count > 0) BlockReasons.Add($"{OutsideParts.Count} part(s) outside the build area (red).");
            if (Context.Engineers == 0) BlockReasons.Add("No engineer aboard the construction craft.");
            if (Cost.MaterialError != null) BlockReasons.Add("Material settings: " + Cost.MaterialError);
            foreach (var kv in Cost.Total)
            {
                Context.Available.TryGetValue(kv.Key, out double have);
                if (kv.Value > have + JobRules.AmountEpsilon)
                    BlockReasons.Add($"Not enough {kv.Key}: need {kv.Value:F1}, have {have:F1}.");
            }
            el.launchBtn.interactable = CanBegin;

            var summary = $"parts {parts.Count} outside [{string.Join(", ", OutsideParts.Select(p => p.partInfo.name))}] overlap [{string.Join(", ", hitNames.ToArray())}] dry {Cost.DryMass:F3} t "
                + $"work {Cost.WorkHours:F1} h cost [{string.Join(", ", Cost.Total.Select(kv => kv.Key + " " + kv.Value.ToString("F2", CultureInfo.InvariantCulture)))}] "
                + $"canBegin {CanBegin} reasons [{string.Join(" | ", BlockReasons)}]";
            if (summary != lastLogged) { lastLogged = summary; Log("check: " + summary); }
        }

        /// <summary>A part's physical boxes from its own (non-trigger) colliders, read from their local geometry so disabled
        /// flight colliders still count. Render-mesh bounds are not used: with them every design part on the port was flagged
        /// as overlapping the yard's Rockomax32.BW tank under it.</summary>
        public static IEnumerable<Obb> PartBoxes(Part p)
        {
            foreach (var c in p.GetComponentsInChildren<Collider>(true))
            {
                if (c == null || c.isTrigger || c.GetComponentInParent<Part>() != p) continue;
                var m = c.transform.localToWorldMatrix;
                Bounds b;
                switch (c)
                {
                    case BoxCollider bc: b = new Bounds(bc.center, bc.size); break;
                    case SphereCollider sc: b = new Bounds(sc.center, Vector3.one * (2f * sc.radius)); break;
                    case CapsuleCollider cc:
                        var sz = Vector3.one * (2f * cc.radius); sz[cc.direction] = Mathf.Max(cc.height, 2f * cc.radius);
                        b = new Bounds(cc.center, sz); break;
                    case MeshCollider mc when mc.sharedMesh != null: b = mc.sharedMesh.bounds; break;
                    default: continue;
                }
                yield return Obb.From(m, b);
            }
        }

        /// <summary>8 corners of each (non-trigger) collider's local bounds in world space (PLAN §7.2); the part position if it has none.</summary>
        public static IEnumerable<Vector3> TestPoints(Part p)
        {
            bool any = false;
            foreach (var c in p.GetComponentsInChildren<Collider>(true))
            {
                if (c == null || c.isTrigger || c.GetComponentInParent<Part>() != p) continue;
                Bounds lb;
                switch (c)
                {
                    case BoxCollider b: lb = new Bounds(b.center, b.size); break;
                    case SphereCollider s: lb = new Bounds(s.center, Vector3.one * 2 * s.radius); break;
                    case CapsuleCollider cc:
                        var size = Vector3.one * 2 * cc.radius;
                        size[Mathf.Clamp(cc.direction, 0, 2)] = Mathf.Max(cc.height, 2 * cc.radius);
                        lb = new Bounds(cc.center, size);
                        break;
                    case MeshCollider m when m.sharedMesh != null: lb = m.sharedMesh.bounds; break;
                    default: continue;
                }
                any = true;
                var t = c.transform;
                for (int i = 0; i < 8; i++)
                    yield return t.TransformPoint(new Vector3((i & 1) == 0 ? lb.min.x : lb.max.x, (i & 2) == 0 ? lb.min.y : lb.max.y, (i & 4) == 0 ? lb.min.z : lb.max.z));
            }
            if (!any) yield return p.transform.position;
        }

        private void UpdateRed()
        {
            var want = new HashSet<Part>(OutsideParts);
            want.UnionWith(OverlapParts);
            foreach (var p in redParts.ToList())
            {
                if (p != null && want.Contains(p)) continue;
                if (p != null) { p.SetHighlightType(Part.HighlightType.OnMouseOver); p.SetHighlight(false, false); p.SetHighlightDefault(); }
                redParts.Remove(p);
            }
            foreach (var p in want)
            {
                if (p == EditorLogic.SelectedPart) continue;
                p.SetHighlightColor(OutsideParts.Contains(p) ? OutsideColor : OverlapColor);
                p.SetHighlightType(Part.HighlightType.AlwaysOn);
                p.SetHighlight(true, false);
                redParts.Add(p);
            }
        }

        public static DesignCost ComputeCost(List<Part> parts, ConstructionContext ctx)
        {
            var s = ShipyardConfig.Settings;
            var c = new DesignCost { PartCount = parts.Count };
            foreach (var p in parts)
            {
                // As the editor does it (ShipConstruct.GetShipMass): Part.UpdateMass, then the part's mass (prefab plus what the
                // modules add: variants, B9, TweakScale).
                p.UpdateMass();
                c.DryMass += p.mass;
                foreach (var r in p.Resources)
                {
                    if (r.amount <= 0) continue;
                    c.Contained.TryGetValue(r.resourceName, out double prev);
                    c.Contained[r.resourceName] = prev + r.amount;
                }
            }
            var mat = JobRules.MaterialCost(s, c.DryMass, name => PartResourceLibrary.Instance?.GetDefinition(name)?.density ?? 0);
            c.MaterialError = mat.Error;
            c.Materials = mat.Amounts;
            c.Total = JobRules.TotalCost(c.Materials, c.Contained);
            c.WorkHours = parts.Count == 0 ? 0 : JobRules.WorkHours(s, c.DryMass, c.PartCount);
            c.Rate = JobRules.Rate(s, ctx.EngineerLevels);
            c.EstimatedHours = JobRules.EstimatedHours(c.WorkHours, 0, c.Rate);
            return c;
        }

        // ---------------------------------------------------------------- the design as a node

        /// <summary>The design (PLAN §8): the editor's craft node with every part pose relative to the proxy root (the build port).</summary>
        public static ConfigNode SaveDesign()
        {
            var el = EditorLogic.fetch;
            var root = EditorLogic.RootPart;
            if (el == null || el.ship == null || root == null) return null;
            var node = el.ship.SaveShip();
            var inv = root.transform.worldToLocalMatrix;
            var invRot = Quaternion.Inverse(root.transform.rotation);
            foreach (var pn in node.GetNodes("PART"))
            {
                if (pn.HasValue("pos")) pn.SetValue("pos", KSPUtil.WriteVector(inv.MultiplyPoint3x4(KSPUtil.ParseVector3(pn.GetValue("pos")))));
                if (pn.HasValue("rot")) pn.SetValue("rot", KSPUtil.WriteQuaternion(invRot * KSPUtil.ParseQuaternion(pn.GetValue("rot"))));
            }
            return node;
        }

        // ---------------------------------------------------------------- buttons

        public void Exit()
        {
            if (leaving) return;
            leaving = true;
            Log("Exit: closing without a job");
            EditorHost.Close("Exit");
        }

        /// <summary>VAB/SPH style is per port (PLAN §6): the switch sets the port's style and reopens the hosted editor in it with the design kept.</summary>
        public void SwitchStyle()
        {
            if (leaving) return;
            leaving = true;
            var design = SaveDesign();
            var port = Port;
            port.designInSPH = !port.designInSPH;
            port.UpdateEvents();
            Log("design style switched to " + (port.designInSPH ? "SPH" : "VAB") + "; reopening with the design (" + (design?.GetNodes("PART").Length ?? 0) + " part(s))");
            EditorHost.KeepPausedOnClose = true;
            EditorHost.Close("switch style", () => EditorHost.Open(port, design));
        }

        public void BeginConstruction()
        {
            if (leaving) return;
            Check();
            if (!CanBegin)
            {
                ClearRefusal();
                refusalReasons = string.Join(" ", BlockReasons.ToArray());
                RefusalMessage = ScreenMessages.PostScreenMessage("<color=orange>Can't begin construction: " + refusalReasons + "</color>", 6f, ScreenMessageStyle.UPPER_CENTER);
                return;
            }
            var scenario = ShipyardScenario.Instance;
            if (scenario == null) { Debug.LogError($"[{ShipyardVersion.Name}] Begin construction: no ShipyardScenario"); return; }
            leaving = true;
            var ship = EditorLogic.fetch.ship;
            double ut = Planetarium.GetUniversalTime();
            var job = new ShipyardJob
            {
                State = JobState.Pending,
                VesselPersistentId = Context.VesselPersistentId,
                PortPartPersistentId = Context.PortPartPersistentId,
                PortNodeId = Context.PortNodeId,
                ShipName = ship.shipName,
                Design = SaveDesign(),
                Cost = new Dictionary<string, double>(Cost.Total),
                WorkRequired = Cost.WorkHours,
                DryMass = Cost.DryMass,
                PartCount = Cost.PartCount,
                CreatedUT = ut,
                LastUT = ut,
            };
            scenario.AddJob(job);
            LastBegun = job;
            var vesselId = Context.VesselPersistentId;
            Log("Begin construction: job stored as Pending; closing, then charging the construction craft");
            // The construction vessel is loaded right here, so the Pending job is charged as soon as flight is back (PLAN §9.2).
            EditorHost.Close("Begin construction", () => scenario.Charge(job));
        }

        // ---------------------------------------------------------------- cost panel (PLAN §8)

        private GUIStyle boxStyle, labelStyle, badStyle, goodStyle, headStyle, warnStyle;

        private static string Hours(double h) => double.IsInfinity(h) ? "never (no engineers)" : KSPUtil.PrintTimeCompact(h * 3600, false);

        private void OnGUI()
        {
            if (!EditorHost.Ready || Cost == null || leaving || uiHidden) return;
            if (boxStyle == null)
            {
                boxStyle = new GUIStyle(GUI.skin.box) { padding = new RectOffset(10, 10, 8, 8) };
                labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true, richText = true };
                labelStyle.normal.textColor = Color.white;
                headStyle = new GUIStyle(labelStyle) { fontSize = 15 };
                badStyle = new GUIStyle(labelStyle); badStyle.normal.textColor = new Color(1f, 0.45f, 0.35f);
                goodStyle = new GUIStyle(labelStyle); goodStyle.normal.textColor = new Color(0.55f, 1f, 0.55f);
                warnStyle = new GUIStyle(labelStyle); warnStyle.normal.textColor = OverlapColor;
            }
            float w = 330;
            // Left of the editor's staging column.
            GUILayout.BeginArea(new Rect(Screen.width - w - 260, 70, w, Screen.height - 160));
            GUILayout.BeginVertical(boxStyle);
            GUILayout.Label("<b>Shipyard design</b>", headStyle);
            GUILayout.Label($"On <b>{Context.VesselName}</b>, {(Context.Mode == BuildMode.Ground ? "ground" : "orbital")} build area", labelStyle);
            GUILayout.Label($"Parts: {Cost.PartCount}    Dry mass: {Cost.DryMass:F3} t", labelStyle);
            GUILayout.Label($"Work: {Cost.WorkHours:F1} engineer-hours", labelStyle);
            GUILayout.Label($"Engineers aboard: {Context.Engineers}" + (Context.Engineers > 0 ? $" ({Cost.Rate:F1} work-h per hour)" : ""), Context.Engineers > 0 ? labelStyle : badStyle);
            GUILayout.Label($"Estimated time: {(Cost.PartCount == 0 ? "-" : Hours(Cost.EstimatedHours))}", labelStyle);
            GUILayout.Space(4);
            GUILayout.Label("<b>Resources</b>  (required / available)", labelStyle);
            if (Cost.Total.Count == 0) GUILayout.Label("  none", labelStyle);
            foreach (var kv in Cost.Total.OrderBy(k => k.Key))
            {
                Context.Available.TryGetValue(kv.Key, out double have);
                bool ok = kv.Value <= have + JobRules.AmountEpsilon;
                string why = Cost.Materials.ContainsKey(kv.Key) ? (Cost.Contained.ContainsKey(kv.Key) ? " (material + contained)" : " (material)") : " (contained)";
                GUILayout.Label($"  {kv.Key}: {kv.Value:F1} / {have:F1}{why}", ok ? labelStyle : badStyle);
            }
            GUILayout.Space(4);
            if (Volume == null) GUILayout.Label("Build area: not valid", badStyle);
            else if (OutsideParts.Count == 0) GUILayout.Label("Build area: all parts inside", goodStyle);
            else GUILayout.Label($"Build area: {OutsideParts.Count} part(s) outside (red)", badStyle);
            if (OverlapParts.Count > 0)
                GUILayout.Label($"Warning: {OverlapParts.Count} part(s) overlap the construction craft or another vessel (yellow). This does not block construction.", warnStyle);
            GUILayout.Space(4);
            if (CanBegin) GUILayout.Label("Ready: the Launch button <b>begins construction</b> (all resources are taken now).", goodStyle);
            else
            {
                GUILayout.Label("<b>Begin construction is disabled:</b>", badStyle);
                foreach (var r in BlockReasons) GUILayout.Label("• " + r, badStyle);
            }
            GUILayout.Label("Exit closes the design view without a job.", labelStyle);
            GUILayout.EndVertical();
            GUILayout.EndArea();
        }
    }
}
