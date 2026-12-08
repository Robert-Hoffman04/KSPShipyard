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
        /// <summary>Contained resources split by the SUBSTITUTE rules (SolidFuel → Ore ×2, Ablator → Ore ×1 by default).</summary>
        public SubstituteResult Substitutes = new SubstituteResult();
        /// <summary>The parts' own costs (KSPSHIPYARD_COST, PLAN §9.4): resources, ingredient parts by name, work, and the dry
        /// mass that replaceDefault leaves out of <see cref="Materials"/>.</summary>
        public Dictionary<string, double> PartResources = new Dictionary<string, double>();
        public Dictionary<string, int> Parts = new Dictionary<string, int>();
        public double PartWorkHours;
        public double ReplacedMass;
        public Dictionary<string, double> Total = new Dictionary<string, double>();
        public string MaterialError;
        public double WorkHours;
        public double Rate;
        public double EstimatedHours;
        /// <summary>Refit (PLAN §14): <see cref="Total"/> is the net charge; this is the net refund into the construction craft.</summary>
        public bool IsRefit;
        public Dictionary<string, double> Refund = new Dictionary<string, double>();
        public Dictionary<string, int> RefundParts = new Dictionary<string, int>();
        public int Kept, Added, Removed, Frozen;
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

        /// <summary>Radius of a sphere around the centre that holds the whole box (cheap rejection before the SAT test).</summary>
        public float Radius => A0.magnitude + A1.magnitude + A2.magnitude;

        private float Project(Vector3 l) => Mathf.Abs(Vector3.Dot(A0, l)) + Mathf.Abs(Vector3.Dot(A1, l)) + Mathf.Abs(Vector3.Dot(A2, l));

        private static bool Separated(Obb a, Obb b, Vector3 d, Vector3 l, float tolerance)
        {
            float m = l.magnitude;
            if (m < 1e-6f) return false;
            l /= m;
            return Mathf.Abs(Vector3.Dot(d, l)) >= a.Project(l) + b.Project(l) - tolerance;
        }

        private static Vector3 Axis(Obb o, int i) => i == 0 ? o.A0 : i == 1 ? o.A1 : o.A2;

        /// <summary>Separating-axis test; boxes overlap only if they interpenetrate by more than <paramref name="tolerance"/> on every axis.</summary>
        public static bool Overlap(Obb a, Obb b, float tolerance)
        {
            var d = b.Center - a.Center;
            for (int i = 0; i < 3; i++) if (Separated(a, b, d, Axis(a, i), tolerance)) return false;
            for (int i = 0; i < 3; i++) if (Separated(a, b, d, Axis(b, i), tolerance)) return false;
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    if (Separated(a, b, d, Vector3.Cross(Axis(a, i), Axis(b, j)), tolerance)) return false;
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
        public const string BeginLockId = "KSPShipyard_beginBlocked";
        public const string LockId = "KSPShipyard_design";
        private const float CheckInterval = 0.25f;
        private const float PeriodicCheck = 1f;
        public static readonly Color OutsideColor = new Color(1f, 0.1f, 0.05f);
        public static readonly Color OverlapColor = new Color(1f, 0.85f, 0.1f);
        /// <summary>Frozen refit parts (PLAN §14): locked, a saturated ice cyan, distinct from the out-of-area red and the
        /// editor's green/yellow hover highlight.</summary>
        public static readonly Color FrozenColor = new Color(0f, 0.85f, 1f);
        public const float OverlapTolerance = 0.05f;

        public static DesignSession Instance { get; private set; }

        public ModuleShipyardPort Port { get; private set; }
        /// <summary>The refit this session edits (PLAN §14), or null for a new design.</summary>
        public RefitState Refit { get; private set; }
        public ConstructionContext Context { get; private set; }
        public BuildVolume Volume { get; private set; }
        public DesignCost Cost { get; private set; }
        public readonly List<Part> OutsideParts = new List<Part>();
        public readonly List<Part> OverlapParts = new List<Part>();
        public readonly List<string> BlockReasons = new List<string>();
        public bool CanBegin => BlockReasons.Count == 0 && !leaving;
        /// <summary>The job Begin created (for the dev driver), until the next session.</summary>
        public static ShipyardJob LastBegun { get; private set; }
        /// <summary>The refit's "Not enough storage" dialog at Begin, while open.</summary>
        public static PopupDialog RefitDialog { get; private set; }

        private GameObject areaVisual;
        private readonly List<Obb> worldBoxes = new List<Obb>();
        private readonly List<string> worldBoxNames = new List<string>();
        private readonly List<float> worldBoxRadii = new List<float>();
        private readonly List<Obb> partBoxes = new List<Obb>();
        private readonly List<Vector3> testPoints = new List<Vector3>();
        private static readonly List<Collider> colliders = new List<Collider>();
        /// <summary>The design changed (a part attached, moved, deleted, a part menu edit): checked on the next frame.</summary>
        private bool dirty = true;
        private int lastPartCount = -1;
        private Vector3 lastPoseSum;
        private readonly HashSet<Part> redParts = new HashSet<Part>();
        private readonly Dictionary<Part, Color> redColor = new Dictionary<Part, Color>();
        private readonly HashSet<string> overlapNames = new HashSet<string>();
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
            if (!HighLogic.LoadedSceneIsFlight) { problems.Add(Loc.T("#KSPShipyard_OnlyInFlight")); return problems; }
            var v = port.vessel;
            if (v == null || v != FlightGlobals.ActiveVessel) problems.Add(Loc.T("#KSPShipyard_MustBeActive"));
            bool refit = RefitState.Current != null && RefitState.Current.Port == port;
            if (!refit && !port.IsPortFree(out var why)) problems.Add(Loc.T("#KSPShipyard_PortNotFree", why));
            var job = ShipyardScenario.Instance?.JobForPort(port.part.persistentId);
            if (job != null) problems.Add(Loc.T("#KSPShipyard_PortHasJob", ShipyardScenario.ProgressText(job)));
            if (v != null)
            {
                report = BuildAreaCollector.Collect(port, ShipyardConfig.Settings);
                if (!report.Ok)
                    problems.Add(report.Problems.Count > 0 ? Loc.T("#KSPShipyard_AreaInvalidBecause", report.Problems[0]) : Loc.T("#KSPShipyard_AreaInvalid"));
            }
            if (TimeWarp.CurrentRate > 1f) problems.Add(Loc.T("#KSPShipyard_StopWarp"));
            if (EditorHost.Hosting) problems.Add(Loc.T("#KSPShipyard_AlreadyOpen"));
            return problems;
        }

        /// <summary>"Design craft here": backup save (PLAN §8), then KSP's editor hosted in place (§3).</summary>
        public static bool Enter(ModuleShipyardPort port, ConfigNode design = null)
        {
            var problems = PreChecks(port, out _);
            if (problems.Count > 0)
            {
                foreach (var p in problems)
                    ScreenMessages.PostScreenMessage("<color=orange>" + Loc.T("#KSPShipyard_CantDesign", p) + "</color>", 6f, ScreenMessageStyle.UPPER_CENTER);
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
                var copy = design.CreateCopy();
                copy.RemoveNodes(DesignCrew.NodeName);
                copy.Save(path);
                return path;
            }
            var p = port.part;
            string variant = p.variants != null && p.variants.SelectedVariant != null ? p.variants.SelectedVariant.Name : "";
            var sb = new StringBuilder();
            string shipName = Loc.T("#KSPShipyard_DefaultName", port.vessel.vesselName);
            sb.Append("ship = ").Append(shipName).Append('\n')
              .Append("version = ").Append(Versioning.version_major).Append('.').Append(Versioning.version_minor).Append('.').Append(Versioning.Revision).Append('\n')
              .Append("description = ").Append(Loc.T("#KSPShipyard_DefaultDescription", port.vessel.vesselName)).Append('\n')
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
            Refit = RefitState.Current != null && RefitState.Current.Port == port ? RefitState.Current : null;
            Refit?.AdjustContext(Context);
            ConstructionContext.Set(Context);
            var vr = Context.BuildVolume();
            Volume = vr.Ok ? vr.Volume : null;

            // The real world's vessels, for the overlap warning; they don't move while frozen.
            // The build port itself is excluded: the design is attached to it. So is a refitted ship (PLAN §14): it is the design.
            foreach (var v in FlightGlobals.VesselsLoaded)
                foreach (var p in v.parts)
                    if (p != port.part && (Refit == null || !Refit.IsDocked(p)))
                        foreach (var b in PartBoxes(p))
                        {
                            worldBoxes.Add(b); worldBoxNames.Add(v.vesselName + "/" + p.partInfo.name); worldBoxRadii.Add(b.Radius);
                        }

            var el = EditorLogic.fetch;
            el.launchBtn.onClick.RemoveAllListeners();
            el.launchBtn.onClick.AddListener(BeginConstruction);
            el.exitBtn.onClick.RemoveAllListeners();
            el.exitBtn.onClick.AddListener(Exit);
            el.switchEditorBtn.onClick.RemoveAllListeners();
            el.switchEditorBtn.onClick.AddListener(SwitchStyle);
            var tip = el.launchBtn.GetComponent<KSP.UI.TooltipTypes.TooltipController_Text>();
            if (tip != null) tip.textString = Loc.T("#KSPShipyard_BeginConstruction");
            var stip = el.switchEditorBtn.GetComponent<KSP.UI.TooltipTypes.TooltipController_Text>();
            if (stip != null) stip.textString = Loc.T(EditorHost.Facility == EditorFacility.VAB ? "#KSPShipyard_SwitchToSPH" : "#KSPShipyard_SwitchToVAB");
            // New would drop the port root. The Crew tab seats the construction vessel's kerbals (DesignCrew; user request 2026-11-28).
            InputLockManager.SetControlLock(ControlTypes.EDITOR_NEW, LockId);
            DesignCrew.Start(EditorHost.StartDesign);

            areaVisual = BuildAreaVisual.Create("KSPShipyard design build area", Context.Mode, Context.LampPoints, Volume,
                BuildAreaVisual.GroundDisplayHeight, 0.07f, report.Flood);
            PlaceArea();
            SetAreaVisible(ShipyardScenario.Instance == null || ShipyardScenario.Instance.ShowAreaInEditor);
            GameEvents.onHideUI.Add(OnHideUI);
            GameEvents.onShowUI.Add(OnShowUI);
            GameEvents.onEditorShipModified.Add(OnShipModified);
            GameEvents.onEditorPartEvent.Add(OnPartEvent);
            Log("session on " + Context.Describe() + "; build volume " + (Volume != null ? "ok" : vr.Message) + "; " + worldBoxes.Count + " world part boxes");
            Check();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            ClearRefusal();
            GameEvents.onHideUI.Remove(OnHideUI);
            GameEvents.onShowUI.Remove(OnShowUI);
            GameEvents.onEditorShipModified.Remove(OnShipModified);
            GameEvents.onEditorPartEvent.Remove(OnPartEvent);
            InputLockManager.RemoveControlLock(LockId);
            InputLockManager.RemoveControlLock(BeginLockId);
            BuildAreaVisual.Destroy(areaVisual);
            foreach (var p in redParts) if (p != null) { p.SetHighlightDefault(); }
            ConstructionContext.Clear("design view closed");
        }

        private void OnShipModified(ShipConstruct _) => dirty = true;
        private void OnPartEvent(ConstructionEventType _, Part __) => dirty = true;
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
            // On a design change (at most every CheckInterval), otherwise once a second (a part menu slider, a gizmo drag).
            if (Time.unscaledTime >= nextCheck && (dirty || Time.unscaledTime >= nextCheck + PeriodicCheck - CheckInterval)) Check();
        }

        /// <summary>The editor's hover highlight (Part.OnMouseEnter/Exit, SetHighlightDefault) replaces a part's colour and
        /// type; after it ran, the tints of frozen parts are put back so they stay visible (PLAN §14). Only parts whose highlight
        /// was changed are re-set (each set rebuilds the part's highlight renderers).</summary>
        private void LateUpdate()
        {
            if (leaving || !EditorHost.Ready || Refit == null || redParts.Count == 0) return;
            foreach (var p in redParts)
            {
                if (p == null || p == EditorLogic.SelectedPart || !redColor.TryGetValue(p, out var col) || col != FrozenColor) continue;
                if (p.HighlightActive && p.highlightType == Part.HighlightType.AlwaysOn && p.highlightColor == col) continue;
                p.SetHighlightColor(col);
                p.SetHighlightType(Part.HighlightType.AlwaysOn);
                p.SetHighlight(true, false);
            }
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
            if (root != hiddenRoot || Time.unscaledTime >= nextHide)
            {
                EditorHost.HideProxyMeshes(root);
                EditorHost.RestrictProxyNodes(root, Context?.PortNodeId, root != hiddenRoot);
                hiddenRoot = root; nextHide = Time.unscaledTime + 1f;
            }
        }

        private Part hiddenRoot;
        private float nextHide;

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

            dirty = false;
            // The area and overlap tests only when a design part moved or the part count changed.
            var poseSum = Vector3.zero;
            foreach (var p in parts) { var t = p.transform; poseSum += t.position + t.rotation * new Vector3(1.1f, 2.3f, 3.7f); }
            bool moved = parts.Count != lastPartCount || (poseSum - lastPoseSum).sqrMagnitude > 1e-10f;
            lastPartCount = parts.Count; lastPoseSum = poseSum;
            Port.GetFrame(out var fp, out var fr);
            PlaceArea();
            if (moved)
            {
                OutsideParts.Clear();
                if (Volume != null)
                {
                    var toFrame = Matrix4x4.TRS(fp, fr, Vector3.one).inverse;
                    double tol = Context.Tolerance;
                    foreach (var p in parts)
                    {
                        if (Refit != null && Refit.IsFrozen(p)) continue;  // frozen parts are left out of the area check (PLAN §14)
                        TestPoints(p, testPoints);
                        foreach (var w in testPoints)
                            if (!Volume.Contains(BuildAreaCollector.ToVec3(toFrame.MultiplyPoint3x4(w)), tol)) { OutsideParts.Add(p); break; }
                    }
                }
                OverlapParts.Clear();
                overlapNames.Clear();
                foreach (var p in parts)
                {
                    if (Refit != null && Refit.IsFrozen(p)) continue;
                    bool hit = false;
                    PartBoxes(p, partBoxes);
                    foreach (var pb in partBoxes)
                    {
                        float pr = pb.Radius;
                        for (int i = 0; i < worldBoxes.Count; i++)
                        {
                            float reach = pr + worldBoxRadii[i];
                            if ((worldBoxes[i].Center - pb.Center).sqrMagnitude > reach * reach) continue;
                            if (Obb.Overlap(pb, worldBoxes[i], OverlapTolerance)) { hit = true; overlapNames.Add(p.partInfo.name + "~" + worldBoxNames[i]); }
                        }
                    }
                    if (hit) OverlapParts.Add(p);
                }
            }
            var hitNames = overlapNames;
            UpdateRed();

            Cost = Refit != null ? Refit.Cost(parts, Context) : ComputeCost(parts, Context);
            BlockReasons.Clear();
            if (Volume == null) BlockReasons.Add(Loc.T("#KSPShipyard_AreaInvalid"));
            if (parts.Count == 0) BlockReasons.Add(Loc.T("#KSPShipyard_AttachAPart"));
            if (OutsideParts.Count > 0) BlockReasons.Add(Loc.T("#KSPShipyard_PartsOutside", OutsideParts.Count));
            bool cheat = ShipyardCheats.NoBuildingRequirements;
            if (Context.Engineers == 0 && !cheat) BlockReasons.Add(Loc.T("#KSPShipyard_NoEngineer"));
            if (Cost.MaterialError != null) BlockReasons.Add(Loc.T("#KSPShipyard_MaterialError", Cost.MaterialError));
            if (!cheat) foreach (var kv in Cost.Total)
            {
                Context.Available.TryGetValue(kv.Key, out double have);
                if (kv.Value > have + JobRules.AmountEpsilon)
                    BlockReasons.Add(Loc.T("#KSPShipyard_NotEnough", ShipyardApp.ResName(kv.Key), kv.Value.ToString("F1"), have.ToString("F1")));
            }
            if (!cheat) foreach (var kv in Cost.Parts)
            {
                Context.AvailableParts.TryGetValue(kv.Key, out int have);
                if (kv.Value > have)
                    BlockReasons.Add(Loc.T("#KSPShipyard_NotEnoughParts", PartCosts.PartTitle(kv.Key), kv.Value.ToString(), have.ToString()));
            }
            // Disabled the stock way: an EDITOR_LAUNCH input lock, which EditorLogic.OnInputLocksModified turns into
            // launchBtn.interactable = false. Setting interactable directly fought that handler (it re-enables the button on
            // every lock change, e.g. when hovering raises a tooltip), so the button flickered.
            bool locked = InputLockManager.lockStack.ContainsKey(BeginLockId);
            if (!CanBegin && !locked) InputLockManager.SetControlLock(ControlTypes.EDITOR_LAUNCH, BeginLockId);
            else if (CanBegin && locked) InputLockManager.RemoveControlLock(BeginLockId);

            var summary = $"parts {parts.Count} outside [{string.Join(", ", OutsideParts.Select(p => p.partInfo.name))}] overlap [{string.Join(", ", hitNames.ToArray())}] dry {Cost.DryMass:F3} t "
                + $"work {Cost.WorkHours:F1} h cost [{string.Join(", ", Cost.Total.Select(kv => kv.Key + " " + kv.Value.ToString("F2", CultureInfo.InvariantCulture)))}] "
                + (Cost.Parts.Count > 0 ? $"parts [{ShipyardScenario.FormatParts(Cost.Parts)}] " : "")
                + $"canBegin {CanBegin} reasons [{string.Join(" | ", BlockReasons)}]";
            if (summary != lastLogged) { lastLogged = summary; Log("check: " + summary); }
        }

        /// <summary><see cref="PartBoxes(Part)"/> into a reused list (no allocation).</summary>
        public static void PartBoxes(Part p, List<Obb> into)
        {
            into.Clear();
            p.GetComponentsInChildren(true, colliders);
            foreach (var c in colliders)
            {
                if (c == null || c.isTrigger || c.GetComponentInParent<Part>() != p) continue;
                if (LocalBounds(c, out var b)) into.Add(Obb.From(c.transform.localToWorldMatrix, b));
            }
            colliders.Clear();
        }

        /// <summary><see cref="TestPoints(Part)"/> into a reused list (no allocation).</summary>
        public static void TestPoints(Part p, List<Vector3> into)
        {
            into.Clear();
            p.GetComponentsInChildren(true, colliders);
            foreach (var c in colliders)
            {
                if (c == null || c.isTrigger || c.GetComponentInParent<Part>() != p || !LocalBounds(c, out var lb)) continue;
                var t = c.transform;
                for (int i = 0; i < 8; i++)
                    into.Add(t.TransformPoint(new Vector3((i & 1) == 0 ? lb.min.x : lb.max.x, (i & 2) == 0 ? lb.min.y : lb.max.y, (i & 4) == 0 ? lb.min.z : lb.max.z)));
            }
            colliders.Clear();
            if (into.Count == 0) into.Add(p.transform.position);
        }

        private static bool LocalBounds(Collider c, out Bounds b)
        {
            switch (c)
            {
                case BoxCollider bc: b = new Bounds(bc.center, bc.size); return true;
                case SphereCollider sc: b = new Bounds(sc.center, Vector3.one * (2f * sc.radius)); return true;
                case CapsuleCollider cc:
                    var sz = Vector3.one * (2f * cc.radius); sz[Mathf.Clamp(cc.direction, 0, 2)] = Mathf.Max(cc.height, 2f * cc.radius);
                    b = new Bounds(cc.center, sz); return true;
                case MeshCollider mc when mc.sharedMesh != null: b = mc.sharedMesh.bounds; return true;
                default: b = default; return false;
            }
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
            var want = new Dictionary<Part, Color>();
            if (Refit != null && EditorLogic.fetch?.ship != null)
                foreach (var p in EditorLogic.fetch.ship.parts) if (Refit.IsFrozen(p)) want[p] = FrozenColor;
            foreach (var p in OverlapParts) want[p] = OverlapColor;
            foreach (var p in OutsideParts) want[p] = OutsideColor;
            foreach (var p in redParts.ToList())
            {
                if (p != null && want.ContainsKey(p) && p != EditorLogic.SelectedPart) continue;
                if (p != null) { p.SetHighlightType(Part.HighlightType.OnMouseOver); p.SetHighlight(false, false); p.SetHighlightDefault(); }
                redParts.Remove(p);
                redColor.Remove(p);
            }
            // Highlights are set when a part turns red or changes colour, not on every check (each call rebuilds the part's
            // highlight renderers).
            foreach (var kv in want)
            {
                var p = kv.Key;
                if (p == EditorLogic.SelectedPart) continue;
                if (redParts.Contains(p) && redColor.TryGetValue(p, out var was) && was == kv.Value && p.HighlightActive) continue;
                p.SetHighlightColor(kv.Value);
                p.SetHighlightType(Part.HighlightType.AlwaysOn);
                p.SetHighlight(true, false);
                redParts.Add(p);
                redColor[p] = kv.Value;
            }
        }

        private static readonly System.Reflection.FieldInfo[] crewMassFields = new[] { "kerbalMass", "kerbalInventoryMass", "kerbalResourceMass" }
            .Select(n => HarmonyLib.AccessTools.Field(typeof(Part), n)).Where(f => f != null).ToArray();

        /// <summary>What a part's mass holds for its crew (kerbals, their inventories and EVA resources), in t.</summary>
        public static float CrewMass(Part p)
        {
            float m = 0f;
            foreach (var f in crewMassFields) m += (float)f.GetValue(p);
            return System.Math.Max(0f, System.Math.Min(m, p.mass));
        }

        public static DesignCost ComputeCost(List<Part> parts, ConstructionContext ctx)
        {
            var s = ShipyardConfig.Settings;
            var c = new DesignCost { PartCount = parts.Count };
            var partErrors = new List<string>();
            foreach (var p in parts)
            {
                // As the editor does it (ShipConstruct.GetShipMass): Part.UpdateMass, then the part's mass (prefab plus what the
                // modules add: variants, B9, TweakScale).
                p.UpdateMass();
                // Crew are not built: Part.UpdateMass adds the seated kerbals, their inventories and EVA resources to the
                // part's mass (internal kerbal*Mass fields), and when that happens differs (the editor applies it late), so an
                // unchanged refit looked heavier. Only the hardware counts.
                float m = p.mass - CrewMass(p);
                c.DryMass += m;
                if (PartCosts.Add(p, c, partErrors)) c.ReplacedMass += m;
                foreach (var r in p.Resources)
                {
                    // Not materials: hidden pseudo-resources (Kerbalism processes) and IGNORE_RESOURCE (PLAN §9.1).
                    if (r.amount <= 0 || ShipyardConfig.Ignored(r.resourceName)) continue;
                    c.Contained.TryGetValue(r.resourceName, out double prev);
                    c.Contained[r.resourceName] = prev + r.amount;
                }
            }
            var mat = JobRules.MaterialCost(s, System.Math.Max(0, c.DryMass - c.ReplacedMass), name => PartResourceLibrary.Instance?.GetDefinition(name)?.density ?? 0,
                (code, res) => Loc.T(code == "NoResource" ? "#KSPShipyard_MaterialError_NoResource"
                    : code == "OneOf" ? "#KSPShipyard_MaterialError_OneOf" : "#KSPShipyard_MaterialError_Massless", res));
            c.MaterialError = partErrors.Count == 0 ? mat.Error : string.Join("; ", (mat.Error != null ? new[] { mat.Error } : new string[0]).Concat(partErrors).ToArray());
            c.Materials = mat.Amounts;
            if (c.ReplacedMass > 0)
                foreach (var k in c.Materials.Where(kv => kv.Value <= JobRules.AmountEpsilon).Select(kv => kv.Key).ToList()) c.Materials.Remove(k);
            c.Substitutes = JobRules.ApplySubstitutes(s, c.Contained);
            c.Total = JobRules.TotalCost(JobRules.TotalCost(c.Materials, c.Substitutes), c.PartResources);
            c.WorkHours = parts.Count == 0 ? 0 : JobRules.WorkHours(s, c.DryMass, c.PartCount) + c.PartWorkHours;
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
            DesignCrew.Save(node, DesignCrew.Current());
            return node;
        }

        // ---------------------------------------------------------------- buttons

        public void Exit()
        {
            if (leaving) return;
            leaving = true;
            Log("Exit: closing without a job");
            if (Refit != null) EditorHost.Close("Exit", RefitState.AfterExit);
            else EditorHost.Close("Exit");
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
                RefusalMessage = ScreenMessages.PostScreenMessage("<color=orange>" + Loc.T("#KSPShipyard_CantBegin", refusalReasons) + "</color>", 6f, ScreenMessageStyle.UPPER_CENTER);
                return;
            }
            var scenario = ShipyardScenario.Instance;
            if (scenario == null) { Debug.LogError($"[{ShipyardVersion.Name}] Begin construction: no ShipyardScenario"); return; }
            // Refit: the removed parts' refund must fit into the construction craft, or the player accepts the loss first (PLAN §14, §9.2).
            if (Refit != null && !Refit.LossAccepted)
            {
                var plan = Refit.PlanRefund(Cost);
                ShipyardScenario.SetLastRefundPlan(plan);
                if (plan.NeedsConfirmation)
                {
                    string lost = ShipyardScenario.FormatLoss(plan);
                    Log("Begin (refit): the refund does not fit; would lose " + lost);
                    if (RefitDialog != null) RefitDialog.Dismiss();
                    RefitDialog = PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                        new MultiOptionDialog("KSPShipyardRefitRefund", Loc.T("#KSPShipyard_RefundLostBody") + "\n" + lost, Loc.T("#KSPShipyard_RefundLostTitle"), HighLogic.UISkin,
                            new DialogGUIButton(Loc.T("#KSPShipyard_KeepDesigning"), () => { RefitDialog = null; Log("Begin (refit): kept designing"); }, true),
                            new DialogGUIButton(Loc.T("#KSPShipyard_BeginLoseExcess"), () => { RefitDialog = null; if (Refit != null) { Refit.LossAccepted = true; BeginConstruction(); } }, true)),
                        false, HighLogic.UISkin);
                    return;
                }
            }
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
                Design = Refit != null ? Refit.WithFrozen(SaveDesign()) : SaveDesign(),
                Cost = new Dictionary<string, double>(Cost.Total),
                CostParts = new Dictionary<string, int>(Cost.Parts),
                PartCostResources = new HashSet<string>(Cost.PartResources.Keys),
                WorkRequired = Cost.WorkHours,
                DryMass = Cost.DryMass,
                PartCount = Cost.PartCount,
                CreatedUT = ut,
                LastUT = ut,
            };
            if (Refit != null)
            {
                job.Refit = true;
                job.Original = Refit.Design.CreateCopy();
                job.OriginalName = Refit.ShipName;
                job.Refund = new Dictionary<string, double>(Cost.Refund);
                job.RefundParts = new Dictionary<string, int>(Cost.RefundParts);
                Log($"Begin (refit of '{Refit.ShipName}'): kept {Cost.Kept}, frozen {Cost.Frozen}, added {Cost.Added}, removed {Cost.Removed} part(s); refund [{string.Join(", ", Cost.Refund.Select(kv => kv.Key + " " + kv.Value.ToString("F2", CultureInfo.InvariantCulture)).ToArray())}]"
                    + (Cost.RefundParts.Count > 0 ? " parts [" + ShipyardScenario.FormatParts(Cost.RefundParts) + "]" : ""));
            }
            scenario.AddJob(job);
            LastBegun = job;
            var vesselId = Context.VesselPersistentId;
            Log("Begin construction: job stored as Pending; closing, then charging the construction craft");
            if (job.Refit) { EditorHost.Close("Begin construction", () => RefitState.AfterBegin(job)); return; }
            // The construction vessel is loaded right here, so the Pending job is charged as soon as flight is back (PLAN §9.2).
            EditorHost.Close("Begin construction", () => scenario.Charge(job));
        }
    }
}
