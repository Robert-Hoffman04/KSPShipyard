using KSP.Localization;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>Added by Module Manager to every part with ModuleDockingNode: makes it usable as a build port.</summary>
    public class ModuleShipyardPort : PartModule
    {
        private ModuleDockingNode dock;

        public ModuleDockingNode DockingNode => dock != null ? dock : (dock = part.FindModuleImplementing<ModuleDockingNode>());

        public bool AreaShown => ShipyardFlight.Instance != null && ShipyardFlight.Instance.ShownPort == this;

        /// <summary>Editor style for this port's design view (PLAN §6.1): VAB (default) or SPH.</summary>
        [KSPField(isPersistant = true)]
        public bool designInSPH;

        public bool DesignInSPH => designInSPH;

        private float nextDesignCheck;
        private bool designAvailable;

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

        [KSPEvent(guiActive = true, guiActiveUncommand = true, guiActiveEditor = true, guiName = "#KSPShipyard_DesignStyleVAB")]
        public void ToggleDesignStyle()
        {
            designInSPH = !designInSPH;
            UpdateEvents();
        }

        // "Design craft here" is shown only when the port is free and its build area is valid (checked once a second).
        public void Update()
        {
            if (!HighLogic.LoadedSceneIsFlight || vessel == null || vessel != FlightGlobals.ActiveVessel) return;
            if (Time.unscaledTime < nextDesignCheck) return;
            nextDesignCheck = Time.unscaledTime + 1f;
            bool ok = IsPortFree(out _) && ShipyardScenario.Instance?.JobForPort(part.persistentId) == null
                && BuildAreaCollector.Collect(this, ShipyardConfig.Settings).Ok;
            if (ok != designAvailable)
            {
                designAvailable = ok;
                UpdateEvents();
            }
        }

        [KSPEvent(guiActive = true, guiActiveUncommand = true, guiActiveUnfocused = true, unfocusedRange = 20f, guiName = "#KSPShipyard_ShowBuildArea")]
        public void ShowBuildArea()
        {
            if (ShipyardFlight.Instance != null)
                ShipyardFlight.Instance.Show(this);
            UpdateEvents();
        }

        [KSPEvent(guiActive = true, guiActiveUncommand = true, guiActiveUnfocused = true, unfocusedRange = 20f, guiName = "#KSPShipyard_HideBuildArea", active = false)]
        public void HideBuildArea()
        {
            if (AreaShown)
                ShipyardFlight.Instance.Hide();
            UpdateEvents();
        }

        public void UpdateEvents()
        {
            bool shown = AreaShown;
            Events[nameof(ShowBuildArea)].active = HighLogic.LoadedSceneIsFlight && !shown;
            Events[nameof(HideBuildArea)].active = HighLogic.LoadedSceneIsFlight && shown;
            Events[nameof(DesignCraftHere)].active = HighLogic.LoadedSceneIsFlight && designAvailable;
            Events[nameof(ToggleDesignStyle)].guiName = Localizer.Format(designInSPH ? "#KSPShipyard_DesignStyleSPH" : "#KSPShipyard_DesignStyleVAB");
        }

        /// <summary>True when nothing is docked or attached to the port's outward node.</summary>
        public bool IsPortFree(out string reason)
        {
            var d = DockingNode;
            if (d == null) { reason = "no docking node"; return false; }
            if (d.otherNode != null || d.dockedPartUId != 0) { reason = "something is docked to it"; return false; }
            if (d.referenceNode != null && d.referenceNode.attachedPart != null) { reason = "a part is attached to it"; return false; }
            var st = d.state ?? "";
            if (st.StartsWith("Docked") || st.StartsWith("PreAttached")) { reason = "it is " + st; return false; }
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

        public override string GetInfo() => Localizer.Format("#KSPShipyard_PortInfo");

        private void OnDestroy()
        {
            if (AreaShown) ShipyardFlight.Instance.Hide();
        }
    }
}
