using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>Cost and requirement summary of the current design (PLAN §8, §9).</summary>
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

    /// <summary>
    /// The design view (PLAN §5, §6.1, §6.3, §7.2, §8): active only while a construction context exists. The scenery is skipped by
    /// <see cref="EditorPatches"/>; this places and locks the proxy root, replaces Launch/Exit, runs the area check and shows the cost panel.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.EditorAny, false)]
    public class ShipyardEditor : MonoBehaviour
    {
        public const string LockId = "KSPShipyard_DesignView";
        private const float CheckInterval = 0.25f;
        public static readonly Color OutsideColor = new Color(1f, 0.1f, 0.05f);
        public static readonly Color OverlapColor = new Color(1f, 0.85f, 0.1f);
        /// <summary>Boxes must interpenetrate by more than this (m) to count as an overlap, so parts touching the craft don't warn.</summary>
        public const float OverlapTolerance = 0.05f;

        public static ShipyardEditor Instance { get; private set; }

        public ConstructionContext Context { get; private set; }
        public bool Ready { get; private set; }
        public BuildVolume Volume { get; private set; }
        public DesignCost Cost { get; private set; }
        public readonly List<Part> OutsideParts = new List<Part>();
        /// <summary>Parts overlapping the snapshot of the construction craft (PLAN §7.2): a warning only.</summary>
        public readonly List<Part> OverlapParts = new List<Part>();
        public DesignScene Scene { get; private set; }
        private bool uiHidden;
        /// <summary>Why Begin is disabled; empty when it can be pressed.</summary>
        public readonly List<string> BlockReasons = new List<string>();
        public bool CanBegin => Ready && BlockReasons.Count == 0;

        private ConstructionContext.EditorLayout layout;
        private GameObject areaVisual;
        private float nextCheck;
        private string lastLogged;
        private readonly HashSet<Part> redParts = new HashSet<Part>();
        private bool leaving;

        private void Awake()
        {
            Context = ConstructionContext.Current;
            if (Context == null)
            {
                Destroy(this);
                return;
            }
            Instance = this;
            layout = Context.ComputeLayout();
            var vr = Context.BuildVolume();
            Volume = vr.Ok ? vr.Volume : null;
            Debug.Log($"[{ShipyardVersion.Name}] design view starting for {Context.Describe()}");
        }

        private IEnumerator Start()
        {
            if (Context == null) yield break;
            float t0 = Time.realtimeSinceStartup;
            while (EditorLogic.fetch == null || EditorLogic.RootPart == null || EditorLogic.fetch.ship == null)
            {
                if (Time.realtimeSinceStartup - t0 > 60f)
                {
                    Debug.LogError($"[{ShipyardVersion.Name}] design view: the proxy root never loaded");
                    yield break;
                }
                yield return null;
            }
            yield return null;   // EditorLogic.Start has wired its own listeners by now
            var el = EditorLogic.fetch;
            var root = EditorLogic.RootPart;

            // Proxy root exactly on the build port frame (PLAN §6.3).
            bool moved = (root.transform.position - layout.RootPosition).sqrMagnitude > 1e-6f
                || Quaternion.Angle(root.transform.rotation, layout.RootRotation) > 0.01f;
            root.transform.SetPositionAndRotation(layout.RootPosition, layout.RootRotation);
            if (moved) el.SetBackup();
            Debug.Log($"[{ShipyardVersion.Name}] proxy root {root.partInfo.name} variant '{(root.variants?.SelectedVariant?.Name ?? "")}' at {root.transform.position} "
                + $"rot {root.transform.rotation.eulerAngles} (moved {moved}); frame at {layout.FramePosition} rot {layout.FrameRotation.eulerAngles}; ship parts {el.ship.parts.Count}");

            // Buttons: Launch → Begin construction, Exit → back to flight; New disabled, Load only merges, crew locked.
            el.launchBtn.onClick.RemoveAllListeners();
            el.launchBtn.onClick.AddListener(BeginConstruction);
            el.exitBtn.onClick.RemoveAllListeners();
            el.exitBtn.onClick.AddListener(ExitToFlight);
            var tip = el.launchBtn.GetComponent<KSP.UI.TooltipTypes.TooltipController_Text>();
            if (tip != null) tip.textString = "Begin construction";
            InputLockManager.SetControlLock(ControlTypes.EDITOR_NEW | ControlTypes.EDITOR_CREW, LockId);
            if (el.editorScreen == EditorScreen.Crew) el.SelectPanelParts();

            foreach (var cam in Camera.allCameras)
                Debug.Log($"[{ShipyardVersion.Name}] camera '{cam.name}' depth {cam.depth} clear {cam.clearFlags} mask 0x{cam.cullingMask:X} pos {cam.transform.position} fwd {cam.transform.forward}");
            if (Context.Snapshot != null && Context.Snapshot.Root != null && el.editorCamera != null)
            {
                // The static scene of the real location (PLAN §6), on the build port frame.
                float lampRange = EditorBounds.Instance != null ? EditorBounds.Instance.cameraMaxDistance * 2.5f : 120f;
                Scene = DesignScene.Create(Context.Snapshot, el.editorCamera, FrameWorldPosition, FrameWorldRotation, lampRange);
            }
            else if (el.editorCamera != null)
            {
                // No snapshot (e.g. the context came back from the save): an empty background.
                Debug.LogWarning($"[{ShipyardVersion.Name}] design view without a scene snapshot");
                el.editorCamera.clearFlags = CameraClearFlags.SolidColor;
                el.editorCamera.backgroundColor = new Color(0.09f, 0.11f, 0.15f);
            }
            GameEvents.onHideUI.Add(OnHideUI);
            GameEvents.onShowUI.Add(OnShowUI);

            areaVisual = BuildAreaVisual.Create("KSPShipyard design build area", Context.Mode, Context.Points, Volume,
                BuildAreaVisual.EditorGroundDisplayHeight, 0.07f);
            PlaceCamera(el);
            areaVisual.transform.SetPositionAndRotation(FrameWorldPosition, FrameWorldRotation);

            Ready = true;
            el.UpdateUI();
            Check();
            var rends = root.GetComponentsInChildren<Renderer>(true);
            Debug.Log($"[{ShipyardVersion.Name}] design view ready; root layer {root.gameObject.layer} renderers {rends.Length} enabled {rends.Count(r => r.enabled && r.gameObject.activeInHierarchy)}");
        }

        /// <summary>Camera framed on the build area around the port, limited to the area's bounds (PLAN §6.3).</summary>
        private void PlaceCamera(EditorLogic el)
        {
            var b = EditorBounds.Instance;
            var area = layout.AreaBounds;
            float horiz = new Vector2(area.size.x, area.size.z).magnitude;
            float dist = Mathf.Clamp(Mathf.Max(horiz, Mathf.Min(area.size.y, 10f)) * 1.6f, 8f, b != null ? b.cameraMaxDistance : 60f);
            float minH = Mathf.Max(0.5f, area.min.y), maxH = Mathf.Max(minH + 1f, area.max.y);
            var focus = new Vector3(0, Mathf.Clamp(area.center.y * 0.6f + layout.FramePosition.y * 0.4f, minH, maxH), 0);
            var vab = el.editorCamera != null ? el.editorCamera.GetComponent<VABCamera>() : null;
            var sph = el.editorCamera != null ? el.editorCamera.GetComponent<SPHCamera>() : null;
            if (vab != null && vab.enabled)
            {
                vab.minHeight = minH; vab.maxHeight = maxH;
                vab.maxDistance = b != null ? b.cameraMaxDistance : vab.maxDistance;
                vab.PlaceCamera(focus, dist);
            }
            if (sph != null && sph.enabled)
            {
                sph.minHeight = minH; sph.maxHeight = maxH;
                sph.maxDistance = b != null ? b.cameraMaxDistance : sph.maxDistance;
                sph.PlaceCamera(focus, dist);
            }
            Debug.Log($"[{ShipyardVersion.Name}] design camera: focus {focus} distance {dist:F1} height {minH:F1}..{maxH:F1} ({(vab != null && vab.enabled ? "VAB" : "SPH")} style)");
        }

        private void OnDestroy()
        {
            if (Instance != this) return;
            Instance = null;
            GameEvents.onHideUI.Remove(OnHideUI);
            GameEvents.onShowUI.Remove(OnShowUI);
            if (Scene != null) Destroy(Scene.gameObject);
            InputLockManager.RemoveControlLock(LockId);
            BuildAreaVisual.Destroy(areaVisual);
            // Leaving the editor any way at all ends the context, so the next normal VAB/SPH visit loads the building.
            ConstructionContext.Clear("left the design view");
        }

        /// <summary>The port frame in editor world, from the (locked) proxy root.</summary>
        public Vector3 FrameWorldPosition => EditorLogic.RootPart != null
            ? EditorLogic.RootPart.transform.TransformPoint(Context.FrameLocalPosition) : layout.FramePosition;
        public Quaternion FrameWorldRotation => EditorLogic.RootPart != null
            ? EditorLogic.RootPart.transform.rotation * Context.FrameLocalRotation : layout.FrameRotation;

        /// <summary>Shows or hides the build area drawing (the dev driver hides it for flight/design comparison shots).</summary>
        public void SetAreaVisible(bool visible)
        {
            if (areaVisual != null) areaVisual.SetActive(visible);
        }

        private void OnHideUI() => uiHidden = true;
        private void OnShowUI() => uiHidden = false;

        public void ApplyButtons()
        {
            var el = EditorLogic.fetch;
            if (el == null || !Ready) return;
            el.launchBtn.interactable = CanBegin && !leaving && InputLockManager.IsUnlocked(ControlTypes.EDITOR_LAUNCH);
            var sel = HarmonyLib.Traverse.Create(el).Field("launchSiteSelector").GetValue<GameObject>();
            if (sel != null && sel.activeSelf) sel.SetActive(false);
            el.newBtn.interactable = false;
            el.crewPanelBtn.interactable = false;
        }

        private void Update()
        {
            if (!Ready || leaving) return;
            if (EditorLogic.RootPart != null && areaVisual != null)
                areaVisual.transform.SetPositionAndRotation(FrameWorldPosition, FrameWorldRotation);
            if (Time.unscaledTime >= nextCheck) Check();
        }

        // ---- area check and cost (PLAN §7.2, §8) ----

        public void Check()
        {
            nextCheck = Time.unscaledTime + CheckInterval;
            var el = EditorLogic.fetch;
            var root = EditorLogic.RootPart;
            if (el == null || el.ship == null || root == null) return;
            var parts = el.ship.parts.Where(p => p != null && p != root).ToList();

            OutsideParts.Clear();
            if (Volume != null)
            {
                var toFrame = Matrix4x4.TRS(FrameWorldPosition, FrameWorldRotation, Vector3.one).inverse;
                double tol = Context.Tolerance;
                foreach (var p in parts)
                {
                    foreach (var w in TestPoints(p))
                        if (!Volume.Contains(BuildAreaCollector.ToVec3(toFrame.MultiplyPoint3x4(w)), tol))
                        {
                            OutsideParts.Add(p);
                            break;
                        }
                }
            }
            OverlapParts.Clear();
            var boxes = Context.Snapshot?.CraftBoxes;
            if (boxes != null && boxes.Count > 0)
            {
                var toWorld = Matrix4x4.TRS(FrameWorldPosition, FrameWorldRotation, Vector3.one);
                var craft = boxes.Select(b => b.Transformed(toWorld)).ToList();
                foreach (var p in parts)
                    if (PartBoxes(p).Any(pb => craft.Any(cb => Obb.Overlap(pb, cb, OverlapTolerance))))
                        OverlapParts.Add(p);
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
            ApplyButtons();

            var summary = $"parts {parts.Count} outside [{string.Join(", ", OutsideParts.Select(p => p.partInfo.name))}] overlap [{string.Join(", ", OverlapParts.Select(p => p.partInfo.name))}] dry {Cost.DryMass:F3} t "
                + $"work {Cost.WorkHours:F1} h cost [{string.Join(", ", Cost.Total.Select(kv => kv.Key + " " + kv.Value.ToString("F2", CultureInfo.InvariantCulture)))}] "
                + $"canBegin {CanBegin} reasons [{string.Join(" | ", BlockReasons)}]";
            if (summary != lastLogged)
            {
                lastLogged = summary;
                Debug.Log($"[{ShipyardVersion.Name}] design check: {summary}");
            }
        }

        /// <summary>World-space boxes of a part's visible meshes (tighter than colliders, and editor parts don't always have theirs on).</summary>
        public static IEnumerable<Obb> PartBoxes(Part p)
        {
            foreach (var mf in p.GetComponentsInChildren<MeshFilter>(false))
            {
                var r = mf.GetComponent<MeshRenderer>();
                if (mf.sharedMesh == null || r == null || !r.enabled || mf.GetComponentInParent<Part>() != p) continue;   // not child parts
                yield return Obb.From(mf.transform.localToWorldMatrix, mf.sharedMesh.bounds);
            }
        }

        /// <summary>8 corners of each (non-trigger) collider's local bounds in world space; the part position if it has none.</summary>
        public static IEnumerable<Vector3> TestPoints(Part p)
        {
            bool any = false;
            foreach (var c in p.GetComponentsInChildren<Collider>(false))
            {
                if (c == null || !c.enabled || c.isTrigger) continue;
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
                {
                    var corner = new Vector3(
                        (i & 1) == 0 ? lb.min.x : lb.max.x,
                        (i & 2) == 0 ? lb.min.y : lb.max.y,
                        (i & 4) == 0 ? lb.min.z : lb.max.z);
                    yield return t.TransformPoint(corner);
                }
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
                if (p != null)
                {
                    p.SetHighlightType(Part.HighlightType.OnMouseOver);
                    p.SetHighlight(false, false);
                    p.SetHighlightDefault();
                }
                redParts.Remove(p);
            }
            foreach (var p in want)
            {
                // Re-applied every check: the editor resets highlights on hover and selection.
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
                c.DryMass += p.mass + p.GetModuleMass(p.mass);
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

        // ---- Begin / Exit ----

        public void ExitToFlight()
        {
            if (leaving) return;
            leaving = true;
            Debug.Log($"[{ShipyardVersion.Name}] Exit pressed: back to flight without a job");
            DesignView.ReturnToFlight(Context, "exit");
        }

        public void BeginConstruction()
        {
            if (leaving) return;
            Check();
            if (!CanBegin)
            {
                ScreenMessages.PostScreenMessage("<color=orange>Can't begin construction: " + string.Join(" ", BlockReasons) + "</color>", 6f, ScreenMessageStyle.UPPER_CENTER);
                return;
            }
            var scenario = ShipyardScenario.Instance;
            if (scenario == null)
            {
                Debug.LogError($"[{ShipyardVersion.Name}] Begin construction: no ShipyardScenario in the editor");
                return;
            }
            leaving = true;
            var ship = EditorLogic.fetch.ship;
            var design = ship.SaveShip();
            var job = new ShipyardJob
            {
                State = JobState.Pending,
                VesselPersistentId = Context.VesselPersistentId,
                PortPartPersistentId = Context.PortPartPersistentId,
                PortNodeId = Context.PortNodeId,
                ShipName = ship.shipName,
                Design = design,
                Cost = new Dictionary<string, double>(Cost.Total),
                WorkRequired = Cost.WorkHours,
                DryMass = Cost.DryMass,
                PartCount = Cost.PartCount,
                CreatedUT = Planetarium.GetUniversalTime(),
                LastUT = Planetarium.GetUniversalTime(),
            };
            scenario.AddJob(job);
            var ctx = Context;
            ConstructionContext.Clear("begin construction");
            GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            Debug.Log($"[{ShipyardVersion.Name}] Begin construction: job stored as Pending, persistent saved");
            DesignView.ReturnToFlight(ctx, "begin construction");
        }

        // ---- cost panel ----

        private GUIStyle boxStyle, labelStyle, badStyle, goodStyle, headStyle, warnStyle, buttonStyle;
        private Rect panelRect = new Rect(0, 0, 0, 0);

        private static string Hours(double h)
        {
            if (double.IsInfinity(h)) return "never (no engineers)";
            return KSPUtil.PrintTimeCompact(h * 3600, false);
        }

        private void OnGUI()
        {
            if (!Ready || Cost == null || leaving || uiHidden) return;
            if (boxStyle == null)
            {
                boxStyle = new GUIStyle(GUI.skin.box) { padding = new RectOffset(10, 10, 8, 8) };
                labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true, richText = true };
                labelStyle.normal.textColor = Color.white;
                headStyle = new GUIStyle(labelStyle) { fontSize = 15 };
                badStyle = new GUIStyle(labelStyle);
                badStyle.normal.textColor = new Color(1f, 0.45f, 0.35f);
                goodStyle = new GUIStyle(labelStyle);
                goodStyle.normal.textColor = new Color(0.55f, 1f, 0.55f);
                warnStyle = new GUIStyle(labelStyle);
                warnStyle.normal.textColor = OverlapColor;
                buttonStyle = new GUIStyle(GUI.skin.toggle) { fontSize = 13 };
            }
            float w = 340;
            GUILayout.BeginArea(new Rect(Screen.width - w - 12, 64, w, Screen.height - 150));
            GUILayout.BeginVertical(boxStyle);
            GUILayout.Label("<b>Shipyard design</b>", headStyle);
            GUILayout.Label($"On <b>{Context.VesselName}</b>, {(Context.Mode == BuildMode.Ground ? "ground" : "orbital")} build area", labelStyle);
            GUILayout.Label($"Parts: {Cost.PartCount}    Dry mass: {Cost.DryMass:F3} t", labelStyle);
            GUILayout.Label($"Work: {Cost.WorkHours:F1} engineer-hours", labelStyle);
            GUILayout.Label($"Engineers aboard: {Context.Engineers}" + (Context.Engineers > 0 ? $" ({Cost.Rate:F1} work-h per hour)" : ""),
                Context.Engineers > 0 ? labelStyle : badStyle);
            GUILayout.Label($"Estimated time: {(Cost.PartCount == 0 ? "-" : Hours(Cost.EstimatedHours))}", labelStyle);
            GUILayout.Space(4);
            GUILayout.Label("<b>Resources</b>  (required / available)", labelStyle);
            if (Cost.Total.Count == 0) GUILayout.Label("  none", labelStyle);
            foreach (var kv in Cost.Total.OrderBy(k => k.Key))
            {
                Context.Available.TryGetValue(kv.Key, out double have);
                bool ok = kv.Value <= have + JobRules.AmountEpsilon;
                GUILayout.Label($"  {kv.Key}: {kv.Value:F1} / {have:F1}", ok ? labelStyle : badStyle);
            }
            GUILayout.Space(4);
            if (Volume == null) GUILayout.Label("Build area: not valid", badStyle);
            else if (OutsideParts.Count == 0) GUILayout.Label("Build area: all parts inside", goodStyle);
            else GUILayout.Label($"Build area: {OutsideParts.Count} part(s) outside (red)", badStyle);
            if (OverlapParts.Count > 0)
                GUILayout.Label($"Warning: {OverlapParts.Count} part(s) overlap the construction craft (yellow). This does not block construction.", warnStyle);
            if (Scene != null && Scene.WorkLamp != null)
            {
                bool on = GUILayout.Toggle(Scene.WorkLampOn, " Work lamp", buttonStyle);
                if (on != Scene.WorkLampOn) Scene.WorkLampOn = on;
            }
            GUILayout.Space(4);
            if (CanBegin) GUILayout.Label("Ready: press Launch to <b>Begin construction</b>.", goodStyle);
            else
            {
                GUILayout.Label("<b>Begin construction is disabled:</b>", badStyle);
                foreach (var r in BlockReasons) GUILayout.Label("• " + r, badStyle);
            }
            GUILayout.Label("Exit returns to flight without a job.", labelStyle);
            GUILayout.EndVertical();
            GUILayout.EndArea();
        }
    }
}
