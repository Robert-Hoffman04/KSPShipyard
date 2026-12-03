using KSP.Localization;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>Added by Module Manager to every part with ModuleDockingNode: makes it usable as a build port.</summary>
    public class ModuleShipyardPort : PartModule
    {
        private ModuleDockingNode dock;

        public ModuleDockingNode DockingNode => dock != null ? dock : (dock = part.FindModuleImplementing<ModuleDockingNode>());

        public bool AreaShown => (ShipyardFlight.Instance != null && ShipyardFlight.Instance.ShownPort == this)
            || (ShipyardEditorArea.Instance != null && ShipyardEditorArea.Instance.ShownPort == this);

        /// <summary>The stock VAB/SPH (not the hosted design view, whose parts also see the editor scene).</summary>
        private static bool StockEditor => HighLogic.LoadedSceneIsEditor && !EditorHost.Hosting;

        /// <summary>Editor style for this port's design view (PLAN §6.1): VAB (default) or SPH.</summary>
        [KSPField(isPersistant = true)]
        public bool designInSPH;

        public bool DesignInSPH => designInSPH;

        /// <summary>Build orientation (PLAN §6.3): false builds along the port's axis (the editor's up is the port's axis), true
        /// sideways, the design frame turned 90° so the port's axis lies horizontal in the design view.</summary>
        [KSPField(isPersistant = true)]
        public bool buildSideways;

        /// <summary>The construction job on this port, shown as stock part-menu status lines (PLAN §9): progress, time left, charged.</summary>
        [KSPField(guiActive = false, guiName = "#KSPShipyard_Construction")]
        public string jobStatus = "";

        [KSPField(guiActive = false, guiName = "#KSPShipyard_TimeLeft")]
        public string jobTimeLeft = "";

        [KSPField(guiActive = false, guiName = "#KSPShipyard_Charged")]
        public string jobCharged = "";

        public ShipyardJob Job => ShipyardScenario.Instance?.JobForPort(part.persistentId);

        [KSPEvent(guiActive = true, guiActiveUncommand = true, guiName = "#KSPShipyard_CancelConstruction", active = false)]
        public void CancelConstruction()
        {
            var j = Job;
            if (j != null) ShipyardScenario.Instance.RequestCancel(j);
            UpdateEvents();
        }

        private System.Collections.Generic.HashSet<string> savedNodeTypes;

        /// <summary>PLAN §9.3: the build port can't dock during a job. Its node types are swapped for one no port has.</summary>
        private void BlockDocking(bool block)
        {
            var d = DockingNode;
            if (d == null || d.nodeTypes == null) return;
            if (block && savedNodeTypes == null)
            {
                savedNodeTypes = new System.Collections.Generic.HashSet<string>(d.nodeTypes);
                d.nodeTypes.Clear();
                d.nodeTypes.Add("KSPShipyardBusy");
                Debug.Log($"[KSPShipyard] port {part.persistentId}: docking blocked during construction");
            }
            else if (block && !(d.nodeTypes.Count == 1 && d.nodeTypes.Contains("KSPShipyardBusy")))
            {
                d.nodeTypes.Clear();
                d.nodeTypes.Add("KSPShipyardBusy");
            }
            else if (!block && savedNodeTypes != null)
            {
                d.nodeTypes.Clear();
                // The saved set can be empty (the block can come before the node's OnStart fills its types), so the
                // types come back from the node's own nodeType setting, the way ModuleDockingNode.OnStart reads it.
                foreach (var t in d.nodeType.Split(new[] { ',', ' ' }, System.StringSplitOptions.RemoveEmptyEntries)) d.nodeTypes.Add(t);
                if (d.nodeTypes.Count == 0) foreach (var t in savedNodeTypes) d.nodeTypes.Add(t);
                savedNodeTypes = null;
                Debug.Log($"[KSPShipyard] port {part.persistentId}: docking allowed again (node types {string.Join(",", d.nodeTypes)})");
            }
        }

        public bool DockingBlocked => savedNodeTypes != null;

        private float nextDesignCheck;
        private bool designAvailable;
        private bool refitAvailable;

        // Every event sets guiActiveUncommand: KSPEvent.requireFullControl defaults to true, so without it the PAW hides
        // our entries on a craft that has no crew or probe core (a construction craft parked with nobody aboard), and
        // a docking port with no visible entries opens no menu at all.
        public override void OnStart(StartState state)
        {
            UpdateEvents();
        }

        [KSPEvent(guiActive = true, guiActiveUncommand = true, guiName = "#KSPShipyard_DesignCraftHere", active = false)]
        public void DesignCraftHere()
        {
            DesignSession.Enter(this);
        }

        /// <summary>PLAN §14: the ship docked (or PreAttached) here back into the design view, to be changed and rebuilt.</summary>
        [KSPEvent(guiActive = true, guiActiveUncommand = true, guiName = "#KSPShipyard_RefitDockedShip", active = false)]
        public void RefitDockedShip()
        {
            RefitState.Enter(this);
        }

        [KSPEvent(guiActive = true, guiActiveUncommand = true, guiActiveEditor = true, guiName = "#KSPShipyard_DesignStyleVAB")]
        public void ToggleDesignStyle()
        {
            designInSPH = !designInSPH;
            UpdateEvents();
        }

        [KSPEvent(guiActive = true, guiActiveUncommand = true, guiActiveEditor = true, guiName = "#KSPShipyard_BuildAxial")]
        public void ToggleBuildOrientation()
        {
            buildSideways = !buildSideways;
            Debug.Log($"[{ShipyardVersion.Name}] port {part.partInfo.name}: build direction {(buildSideways ? "sideways" : "along the port")}");
            // The shown build area's up arrow follows the setting.
            if (ShipyardFlight.Instance != null && ShipyardFlight.Instance.ShownPort == this) ShipyardFlight.Instance.Refresh();
            if (ShipyardEditorArea.Instance != null && ShipyardEditorArea.Instance.ShownPort == this) ShipyardEditorArea.Instance.RefreshSoon();
            UpdateEvents();
        }

        // "Design craft here" is shown only when the port is free and its build area is valid (checked once a second).
        private Part attachedCraft;

        /// <summary>
        /// Staging of a craft on the port: while attached, the vessel's next stage covers the craft's stages (as stock docking
        /// merges them); once released, the craft's next stage is the top of the staging list the editor showed, as for a craft
        /// launched from the VAB. (Couple and Undock leave a stage number taken from the construction craft, which made the
        /// first spacebar press skip the craft's first stage.)
        /// </summary>
        private void WatchStaging()
        {
            var ap = DockingNode != null && DockingNode.referenceNode != null ? DockingNode.referenceNode.attachedPart : null;
            if (ap != null && ap.vessel == vessel) { if (ap != attachedCraft) { attachedCraft = ap; FixNextStage(vessel); } return; }
            if (attachedCraft == null) return;
            var released = attachedCraft.vessel;
            attachedCraft = null;
            if (released != null && released != vessel) FixNextStage(released);
        }

        private static void FixNextStage(Vessel v)
        {
            if (v.parts.Count == 0) return;
            int top = -1;
            foreach (var p in v.parts) if (p.inverseStage > top) top = p.inverseStage;
            if (v.currentStage > top) return;
            Debug.Log($"[{ShipyardVersion.Name}] staging: '{v.vesselName}' next stage {v.currentStage} -> {top + 1} (the top of its staging list)");
            v.currentStage = top + 1;
        }

        public void Update()
        {
            if (!HighLogic.LoadedSceneIsFlight || vessel == null) return;
            WatchStaging();
            if (Time.unscaledTime < nextDesignCheck) return;
            nextDesignCheck = Time.unscaledTime + 1f;
            var job = Job;
            BlockDocking(job != null);
            string st = job != null ? ShipyardScenario.ProgressText(job) : "";
            bool jobChanged = st != jobStatus || (job != null) != Fields[nameof(jobStatus)].guiActive;
            jobStatus = st;
            jobTimeLeft = job != null ? ShipyardScenario.TimeLeftText(job) : "";
            jobCharged = job != null ? ShipyardScenario.ChargedText(job) : "";
            if (vessel != FlightGlobals.ActiveVessel) { if (jobChanged) UpdateEvents(); return; }
            bool free = IsPortFree(out _);
            bool area = job == null && (free || RefitState.FindOther(this) != null) && BuildAreaCollector.Collect(this, ShipyardConfig.Settings).Ok;
            bool ok = area && free, refit = area && !free;
            if (ok != designAvailable || refit != refitAvailable || jobChanged)
            {
                designAvailable = ok;
                refitAvailable = refit;
                UpdateEvents();
            }
        }

        // Also in the stock VAB/SPH: a preview of the area the craft's markers make, as it would look in flight (PLAN §7.1).
        [KSPEvent(guiActive = true, guiActiveEditor = true, guiActiveUncommand = true, guiActiveUnfocused = true, unfocusedRange = 20f, guiName = "#KSPShipyard_ShowBuildArea")]
        public void ShowBuildArea()
        {
            if (HighLogic.LoadedSceneIsFlight && ShipyardFlight.Instance != null)
                ShipyardFlight.Instance.Show(this);
            else if (StockEditor && ShipyardEditorArea.Instance != null)
                ShipyardEditorArea.Instance.Show(this);
            UpdateEvents();
        }

        [KSPEvent(guiActive = true, guiActiveEditor = true, guiActiveUncommand = true, guiActiveUnfocused = true, unfocusedRange = 20f, guiName = "#KSPShipyard_HideBuildArea", active = false)]
        public void HideBuildArea()
        {
            if (ShipyardFlight.Instance != null && ShipyardFlight.Instance.ShownPort == this)
                ShipyardFlight.Instance.Hide();
            if (ShipyardEditorArea.Instance != null && ShipyardEditorArea.Instance.ShownPort == this)
                ShipyardEditorArea.Instance.Hide();
            UpdateEvents();
        }

        public void UpdateEvents()
        {
            bool shown = AreaShown;
            bool where = HighLogic.LoadedSceneIsFlight || StockEditor;
            Events[nameof(ShowBuildArea)].active = where && !shown;
            Events[nameof(HideBuildArea)].active = where && shown;
            Events[nameof(DesignCraftHere)].active = HighLogic.LoadedSceneIsFlight && designAvailable;
            Events[nameof(RefitDockedShip)].active = HighLogic.LoadedSceneIsFlight && refitAvailable && !EditorHost.Hosting;
            var job = HighLogic.LoadedSceneIsFlight ? Job : null;
            Fields[nameof(jobStatus)].guiActive = job != null;
            Fields[nameof(jobTimeLeft)].guiActive = job != null;
            Fields[nameof(jobCharged)].guiActive = job != null;
            Events[nameof(CancelConstruction)].active = job != null && job.State != JobState.Ready;
            Events[nameof(ToggleBuildOrientation)].guiName = Localizer.Format(buildSideways ? "#KSPShipyard_BuildSideways" : "#KSPShipyard_BuildAxial");
            Events[nameof(ToggleDesignStyle)].guiName = Localizer.Format(designInSPH ? "#KSPShipyard_DesignStyleSPH" : "#KSPShipyard_DesignStyleVAB");
        }

        /// <summary>True when nothing is docked or attached to the port's outward node.</summary>
        public bool IsPortFree(out string reason)
        {
            var d = DockingNode;
            if (d == null) { reason = Loc.T("#KSPShipyard_WhyNoNode"); return false; }
            if (d.otherNode != null || d.dockedPartUId != 0) { reason = Loc.T("#KSPShipyard_WhyDocked"); return false; }
            if (d.referenceNode != null && d.referenceNode.attachedPart != null) { reason = Loc.T("#KSPShipyard_WhyAttached"); return false; }
            var st = d.state ?? "";
            if (st.StartsWith("Docked") || st.StartsWith("PreAttached")) { reason = Loc.T("#KSPShipyard_WhyState", st); return false; }
            reason = null;
            return true;
        }

        /// <summary>
        /// Build port frame (docs/PLAN.md 6.2): origin at the port's attach node, +Y along the node's outward direction.
        /// </summary>
        public void GetFrame(out Vector3 position, out Quaternion rotation)
        {
            var d = DockingNode;
            Vector3 up;
            if (d != null && d.referenceNode != null)
            {
                position = part.transform.TransformPoint(d.referenceNode.position);
                up = part.transform.TransformDirection(d.referenceNode.orientation);
            }
            else if (d != null && d.nodeTransform != null)
            {
                position = d.nodeTransform.position;
                up = d.nodeTransform.forward;
            }
            else
            {
                position = part.transform.position;
                up = part.transform.up;
            }
            up.Normalize();
            var fwd = Vector3.ProjectOnPlane(part.transform.forward, up);
            if (fwd.sqrMagnitude < 1e-6f) fwd = Vector3.ProjectOnPlane(part.transform.right, up);
            rotation = Quaternion.LookRotation(fwd.normalized, up);
        }

        /// <summary>The design view's frame: the port frame, turned 90° about its X axis when building sideways (the editor's up is
        /// then the port frame's +Z, and the port's axis points along the editor's -Z).</summary>
        public void GetDesignFrame(out Vector3 position, out Quaternion rotation)
        {
            GetFrame(out position, out rotation);
            if (buildSideways) rotation = rotation * SidewaysTurn;
        }

        public static readonly Quaternion SidewaysTurn = Quaternion.AngleAxis(90f, Vector3.right);

        public override string GetInfo() => Localizer.Format("#KSPShipyard_PortInfo");

        private void OnDestroy()
        {
            BlockDocking(false);
            if (ShipyardFlight.Instance != null && ShipyardFlight.Instance.ShownPort == this) ShipyardFlight.Instance.Hide();
            if (ShipyardEditorArea.Instance != null && ShipyardEditorArea.Instance.ShownPort == this) ShipyardEditorArea.Instance.Hide();
        }
    }
}

namespace KSPShipyard
{
    /// <summary>
    /// A craft released by the port (or any vessel) resting on a landed construction craft counts as landed. Stock only counts
    /// contact with the ground (layer 15), so a released craft standing on the yard reads FLYING; a FLYING vessel is loaded
    /// without the landed placement (it unpacks at once while the yard still waits for ground contact) and is crushed on the
    /// yard. Landed, it is saved and loaded like a craft standing on the pad. Only contacts with a vessel that has a build port
    /// count, so stock stacking elsewhere is unchanged.
    /// </summary>
    [HarmonyLib.HarmonyPatch(typeof(Vessel), nameof(Vessel.checkLanded))]
    internal static class RestingOnYardLanded
    {
        private static void Postfix(Vessel __instance, ref bool __result)
        {
            var v = __instance;
            if (v == null || v.Landed || !v.loaded || v.packed || v.precalc == null || v.precalc.isEasingGravity || v.srfSpeed > 0.5) return;
            foreach (var p in v.parts)
            {
                var cc = p?.currentCollisions;
                if (cc == null) continue;
                for (int i = cc.Count - 1; i >= 0; i--)
                {
                    var col = cc.KeyAt(i);
                    if (col == null) continue;
                    var other = FlightGlobals.GetPartUpwardsCached(col.gameObject);
                    var ov = other?.vessel;
                    if (ov == null || ov == v || !ov.LandedOrSplashed || ov.FindPartModuleImplementing<ModuleShipyardPort>() == null) continue;
                    v.Landed = true;
                    v.SetLandedAt(ov.landedAt);
                    __result = true;
                    return;
                }
            }
        }
    }
}

namespace KSPShipyard
{
    /// <summary>
    /// Loading a landed vessel, stock places it by a raycast from 500 m above; if that ray first hits a part, stock takes it
    /// for ground contact with a part and moves the vessel up 0.5 m. For a construction craft with a released craft standing
    /// on it, the ray hits the released craft, so stock lifts the yard 0.5 m into it and the craft is crushed when both
    /// unpack. While a vessel with a build port places itself, other vessels' colliders are left out of that ray, so the
    /// yard finds its own ground as it would alone; the released craft keeps its saved place on top of it.
    /// </summary>
    [HarmonyLib.HarmonyPatch(typeof(Vessel), nameof(Vessel.CheckGroundCollision))]
    internal static class YardGroundPlacement
    {
        private static void Prefix(Vessel __instance, out System.Collections.Generic.List<Collider> __state)
        {
            __state = null;
            var v = __instance;
            if (v == null || v.skipGroundPositioning || v.FindPartModuleImplementing<ModuleShipyardPort>() == null) return;
            foreach (var o in FlightGlobals.VesselsLoaded)
            {
                if (o == null || o == v || Vector3d.Distance(o.GetWorldPos3D(), v.GetWorldPos3D()) > 2000) continue;
                foreach (var p in o.parts)
                    if (p != null)
                        foreach (var c in p.GetComponentsInChildren<Collider>())
                            if (c.enabled) { (__state ??= new System.Collections.Generic.List<Collider>()).Add(c); c.enabled = false; }
            }
            if (__state != null) Debug.Log($"[{Geometry.ShipyardVersion.Name}] '{v.vesselName}' ground placement: {__state.Count} collider(s) of other vessels left out of the ground ray");
        }

        private static void Finalizer(System.Collections.Generic.List<Collider> __state)
        {
            if (__state != null) foreach (var c in __state) if (c != null) c.enabled = true;
        }
    }
}
