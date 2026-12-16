using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using KSP.UI;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>
    /// PLAN §16: a craft launch site. On the Construction Flag part, and added by ModuleManager to every part with built-in
    /// build areas (ModuleBuildPad). The editor floor origin and orientation: on a pad part its build area's frame
    /// (ModuleBuildPad.SiteFrame: floor of the area, up = the build direction); on the flag the part itself (part up = editor
    /// up, part +Z = the SPH's forward, editor +Z). Whenever its vessel is loaded it records whether the vessel's build area is valid; that
    /// result is saved with the part, and the stock editor launch-site list offers the site while it is valid.
    /// </summary>
    public class ModuleConstructionSite : PartModule
    {
        // The chooser in the editor; in flight the ToggleEditor button below (a flag has no control, and stock locks every
        // part menu field (TWEAKABLES) of an uncontrolled active vessel, even with requireFullControl off).
        [KSPField(isPersistant = true, guiActive = false, guiActiveEditor = true, guiName = "#KSPShipyard_SiteEditor")]
        [UI_ChooseOption(scene = UI_Scene.All, requireFullControl = false, options = new[] { "VAB", "SPH" })]
        public string siteEditor = "VAB";

        /// <summary>The vessel's build area was valid the last time it was loaded (PLAN §16).</summary>
        [KSPField(isPersistant = true)]
        public bool siteValid;

        [KSPField(isPersistant = true, guiActive = true, guiName = "#KSPShipyard_SiteState")]
        public string siteState = "";

        /// <summary>The player's on/off switch for this site (default on). Off: not offered in the editor launch-site list,
        /// not a REFIT VESSEL target, no Edit Here. Read from the saved module values for unloaded vessels.</summary>
        [KSPField(isPersistant = true)]
        public bool siteEnabled = true;

        private GameObject arrow;
        private float nextCheck, nextLabel;

        // ---------------------------------------------------------------- Show build area (flight and VAB/SPH)

        private readonly List<GameObject> areaVisuals = new List<GameObject>();
        private readonly List<Part> highlighted = new List<Part>();
        private string areaKey;
        private List<KSPShipyard.Geometry.Vec3> areaPoints;
        private float nextArea;
        public bool AreaShown { get; private set; }

        [KSPEvent(guiActive = true, guiActiveEditor = true, guiActiveUncommand = true, guiActiveUnfocused = true, externalToEVAOnly = false, unfocusedRange = 200f, guiName = "#KSPShipyard_ShowBuildArea")]
        public void ShowBuildArea()
        {
            AreaShown = true;
            areaKey = null; areaPoints = null;
            var reports = AreaReports();
            DrawArea(reports);
            string msg = reports.Count == 0 ? KSP.Localization.Localizer.Format("#KSPShipyard_EditorNoMarkers")
                : reports.Any(r => !r.Ok) ? string.Join("\n", reports.Where(r => !r.Ok).Select(r => r.Problems.Count > 0 ? string.Join("\n", r.Problems) : KSP.Localization.Localizer.Format("#KSPShipyard_AreaInvalid")).ToArray())
                : null;
            if (msg != null) ScreenMessages.PostScreenMessage(msg, 5f, ScreenMessageStyle.UPPER_CENTER);
            UpdateAreaEvents();
        }

        [KSPEvent(guiActive = true, guiActiveEditor = true, guiActiveUncommand = true, guiActiveUnfocused = true, externalToEVAOnly = false, unfocusedRange = 200f, guiName = "#KSPShipyard_HideBuildArea", active = false)]
        public void HideBuildArea()
        {
            AreaShown = false;
            ClearArea();
            UpdateAreaEvents();
        }

        private void UpdateAreaEvents()
        {
            Events[nameof(ShowBuildArea)].active = !AreaShown;
            Events[nameof(HideBuildArea)].active = AreaShown;
        }

        /// <summary>The build area in this part's frame: in flight the vessel's (as <see cref="Check"/> sees it), in the
        /// VAB/SPH one per marker type on the craft, up being the editor's up.</summary>
        private List<BuildAreaReport> AreaReports()
        {
            var s = ShipyardConfig.Settings;
            var list = new List<BuildAreaReport>();
            if (HighLogic.LoadedSceneIsFlight)
            {
                if (vessel != null && vessel.loaded) list.Add(BuildAreaCollector.Collect(vessel, part.transform.position, part.transform.rotation, s));
                return list;
            }
            var el = EditorLogic.fetch;
            if (el == null || el.ship == null) return list;
            foreach (var mode in new[] { BuildMode.Orbital, BuildMode.Ground, BuildMode.Flood })
            {
                var r = BuildAreaCollector.CollectParts(part.transform.position, part.transform.rotation, Vector3.up, el.ship.parts, mode, s);
                if (r.Markers.Count == 0) continue;
                if (!r.Ok) r.Problems.Add(BuildAreaCollector.ProblemText(r, s));
                list.Add(r);
            }
            return list;
        }

        private void DrawArea(List<BuildAreaReport> reports)
        {
            // Rebuilt only when the area really changes: a flexing station moves its markers by centimetres every frame.
            string key = string.Join("|", reports.Select(r => r.Summary() + ":" + r.Points.Count).ToArray());
            var pts = reports.SelectMany(r => r.Points).ToList();
            bool moved = areaPoints == null || areaPoints.Count != pts.Count || pts.Where((q, i) => System.Math.Abs(q.X - areaPoints[i].X) + System.Math.Abs(q.Y - areaPoints[i].Y) + System.Math.Abs(q.Z - areaPoints[i].Z) > 0.25).Any();
            if (key != areaKey || moved)
            {
                areaKey = key; areaPoints = pts;
                foreach (var g in areaVisuals) BuildAreaVisual.Destroy(g);
                areaVisuals.Clear();
                foreach (var r in reports)
                {
                    if (r.Mode == BuildMode.None) continue;
                    var go = BuildAreaVisual.Create("KSPShipyard site build area " + r.Mode, r.Mode, r.LampPoints, r.Ok ? r.Result.Volume : r.Flood?.Volume, flood: r.Flood);
                    go.transform.SetParent(part.transform, false);
                    go.transform.SetPositionAndRotation(r.FramePosition, r.FrameRotation);
                    areaVisuals.Add(go);
                }
                Debug.Log($"[{Geometry.ShipyardVersion.Name}] site {part.partInfo.name}: build area shown ({(reports.Count == 0 ? "no markers" : string.Join(" / ", reports.Select(r => r.Summary()).ToArray()))})");
            }
            // The markers that make the area glow in its colour.
            var want = new Dictionary<Part, Color>();
            foreach (var r in reports) foreach (var m in r.Markers) if (m != null && m.part != null) want[m.part] = BuildAreaVisual.ColorFor(r.Mode);
            foreach (var p in highlighted.ToList())
                if (p == null || !want.ContainsKey(p)) { if (p != null) { p.SetHighlightDefault(); } highlighted.Remove(p); }
            foreach (var kv in want)
            {
                if (highlighted.Contains(kv.Key)) continue;
                kv.Key.SetHighlightColor(kv.Value);
                kv.Key.SetHighlightType(Part.HighlightType.AlwaysOn);
                kv.Key.SetHighlight(true, false);
                highlighted.Add(kv.Key);
            }
        }

        private void ClearArea()
        {
            foreach (var g in areaVisuals) BuildAreaVisual.Destroy(g);
            areaVisuals.Clear();
            foreach (var p in highlighted) if (p != null) p.SetHighlightDefault();
            highlighted.Clear();
            areaKey = null; areaPoints = null;
        }

        /// <summary>PLAN §20.1: a craft-site launch under construction here: its status, and Cancel (refunds as §9.2).</summary>
        [KSPField(guiActive = false, guiActiveUnfocused = true, unfocusedRange = 200f, guiName = "#KSPShipyard_Construction")]
        public string jobStatus = "";

        public ShipyardJob Job => ShipyardScenario.Instance?.Jobs.FirstOrDefault(j => j.SiteJob && j.PortPartPersistentId == part.persistentId);

        [KSPEvent(guiActive = true, guiActiveUncommand = true, guiActiveUnfocused = true, externalToEVAOnly = false, unfocusedRange = 200f, guiName = "#KSPShipyard_CancelConstruction", active = false)]
        public void CancelConstruction()
        {
            var j = Job;
            if (j != null) ShipyardScenario.Instance.RequestCancel(j);
        }

        private void UpdateJob()
        {
            var j = HighLogic.LoadedSceneIsFlight ? Job : null;
            Fields[nameof(jobStatus)].guiActive = j != null;
            if (j != null) jobStatus = j.ShipName + ": " + ShipyardScenario.ProgressText(j) + ", " + ShipyardScenario.TimeLeftText(j);
            Events[nameof(CancelConstruction)].active = j != null && j.State != JobState.Ready;
        }

        public string SiteName => CraftSites.Prefix + vessel.persistentId + ":" + part.persistentId;

        [KSPEvent(guiActive = true, guiActiveUncommand = true, guiActiveUnfocused = true, externalToEVAOnly = false, unfocusedRange = 200f, guiActiveEditor = true, guiName = "#KSPShipyard_SiteEnabled")]
        public void ToggleEnabled()
        {
            siteEnabled = !siteEnabled;
            UpdateEditorLabel();
            // Unloaded and not-yet-saved readers (the site list, REFIT VESSEL) read the ProtoVessel's module values.
            if (HighLogic.LoadedSceneIsFlight && vessel != null)
            {
                var pvs = new List<ProtoVessel>();
                if (vessel.protoVessel != null) pvs.Add(vessel.protoVessel);
                var fs = HighLogic.CurrentGame?.flightState?.protoVessels;
                if (fs != null) pvs.AddRange(fs.Where(x => x.persistentId == vessel.persistentId));
                foreach (var pv in pvs.Distinct())
                    foreach (var pp in pv.protoPartSnapshots.Where(x => x.persistentId == part.persistentId))
                        foreach (var m in pp.modules.Where(x => x.moduleName == nameof(ModuleConstructionSite)))
                            m.moduleValues?.SetValue("siteEnabled", siteEnabled, true);
            }
            Debug.Log($"[{Geometry.ShipyardVersion.Name}] site '{vessel?.vesselName}' / {part.partInfo.name}: {(siteEnabled ? "enabled" : "disabled")}");
        }

        /// <summary>Why Edit Here can't open the editor now (null: it can): the stock Space Center button's conditions.</summary>
        private string EditHereBlocker()
        {
            if (!siteEnabled) return KSP.Localization.Localizer.Format("#KSPShipyard_SiteDisabled");
            if (!siteValid) return siteState;
            var cts = FlightGlobals.ClearToSave();
            if (cts != ClearToSaveStatus.CLEAR) return FlightGlobals.GetNotClearToSaveStatusReason(cts, FlightGlobals.ActiveVessel?.vesselName ?? "");
            if (!HighLogic.CurrentGame.Parameters.Flight.CanLeaveToSpaceCenter) return "not allowed in this game";
            return null;
        }

        [KSPEvent(guiActive = true, guiActiveUncommand = true, guiActiveUnfocused = true, externalToEVAOnly = false, unfocusedRange = 200f, guiActiveEditor = false, guiName = "#KSPShipyard_EditHere")]
        public void EditHere()
        {
            if (vessel == null || !vessel.loaded) return;
            Check();
            string why = EditHereBlocker();
            if (why != null) { ScreenMessages.PostScreenMessage(why, 5f); Debug.Log($"[{Geometry.ShipyardVersion.Name}] edit here refused: {why}"); return; }
            Debug.Log($"[{Geometry.ShipyardVersion.Name}] edit here: '{vessel.vesselName}' -> {SiteName} ({siteEditor})");
            NearestRefit.OpenEditor(SiteName, IsSph ? EditorFacility.SPH : EditorFacility.VAB);
        }

        public bool IsSph => siteEditor == "SPH";

        [KSPEvent(guiActive = true, guiActiveUncommand = true, guiActiveUnfocused = true, externalToEVAOnly = false, unfocusedRange = 200f, guiActiveEditor = false, guiName = "#KSPShipyard_SiteEditor")]
        public void ToggleEditor()
        {
            siteEditor = IsSph ? "VAB" : "SPH";
            UpdateEditorLabel();
        }

        private void UpdateEditorLabel()
        {
            var e = Events[nameof(ToggleEditor)];
            if (e != null) e.guiName = KSP.Localization.Localizer.Format("#KSPShipyard_SiteEditor") + ": " + siteEditor;
            var t = Events[nameof(ToggleEnabled)];
            if (t != null) t.guiName = KSP.Localization.Localizer.Format("#KSPShipyard_SiteEnabled") + ": "
                + KSP.Localization.Localizer.Format(siteEnabled ? "#KSPShipyard_On" : "#KSPShipyard_Off");
            var h = Events[nameof(EditHere)];
            if (h != null)
            {
                h.guiActive = h.guiActiveUnfocused = siteEnabled;
                if (HighLogic.LoadedSceneIsFlight)
                {
                    string why = siteEnabled ? EditHereBlocker() : null;
                    h.guiName = KSP.Localization.Localizer.Format("#KSPShipyard_EditHere") + (why != null ? " (" + why + ")" : "");
                }
            }
        }

        public override void OnStart(StartState state)
        {
            UpdateAreaEvents();
            UpdateEditorLabel();
            UpdateArrow();
        }

        private void UpdateArrow()
        {
            bool want = IsSph && (HighLogic.LoadedSceneIsFlight || HighLogic.LoadedSceneIsEditor);
            if (want && arrow == null)
            {
                // The SPH's forward: the site frame's +Z, along the floor 0.6 m up (BuildAreaVisual's sideways arrow).
                arrow = BuildAreaVisual.CreateUpArrow(true);
                arrow.name = "KSPShipyard site forward arrow";
                arrow.transform.SetParent(part.transform, false);
                ModuleBuildPad.SiteFrameOf(part, out var fp, out var fr);
                arrow.transform.localPosition = fp;
                arrow.transform.localRotation = fr;
            }
            else if (!want && arrow != null) { BuildAreaVisual.Destroy(arrow); arrow = null; }
        }

        private void Update()
        {
            UpdateArrow();
            if (AreaShown && Time.unscaledTime >= nextArea) { nextArea = Time.unscaledTime + 1f; DrawArea(AreaReports()); }
            if (HighLogic.LoadedSceneIsFlight && Time.time >= nextLabel) { nextLabel = Time.time + 0.5f; UpdateEditorLabel(); UpdateJob(); }
            if (!HighLogic.LoadedSceneIsFlight || vessel == null || !vessel.loaded || Time.time < nextCheck) return;
            nextCheck = Time.time + 3f;
            Check();
        }

        /// <summary>The vessel's build area for its situation, in this part's frame (PLAN §7). A construction flag on a craft
        /// without any markers or pads counts on its own (landed, splashed or in orbit).</summary>
        public void Check()
        {
            bool was = siteValid;
            try
            {
                var s = ShipyardConfig.Settings;
                var r = BuildAreaCollector.Collect(vessel, part.transform.position, part.transform.rotation, s);
                bool anyMarker = vessel.parts.Any(p => p.FindModulesImplementing<ModuleBuildMarker>().Any(m => m.Type != MarkerType.None));
                if (r.Mode == BuildMode.None) { siteValid = false; siteState = Vessel.GetSituationString(vessel); }
                else if (!anyMarker && part.FindModuleImplementing<ModuleBuildPad>() == null) { siteValid = true; siteState = "flag only"; }
                else
                {
                    siteValid = r.Result != null && r.Result.Ok;
                    siteState = siteValid ? r.Mode + " area valid" : (r.Problems.LastOrDefault() ?? "not valid");
                }
            }
            catch (Exception e) { siteValid = false; siteState = "error"; Debug.LogException(e); }
            if (was != siteValid || !logged) { logged = true; Debug.Log($"[{Geometry.ShipyardVersion.Name}] site '{vessel.vesselName}' / {part.partInfo.name}: valid {siteValid} ({siteState}), editor {siteEditor}"); }
        }
        private bool logged;

        public override void OnSave(ConfigNode node)
        {
            if (HighLogic.LoadedSceneIsFlight && vessel != null && vessel.loaded) { Check(); node.SetValue("siteValid", siteValid); node.SetValue("siteState", siteState); }
        }

        private void OnDestroy() { if (arrow != null) BuildAreaVisual.Destroy(arrow); ClearArea(); }
    }

    /// <summary>PLAN §16: the craft launch sites in the current save, from the saved vessels.</summary>
    public static class CraftSites
    {
        public const string Prefix = "KSPShipyardSite:";

        public class Site
        {
            public string Name, Display, Editor;
            public ProtoVessel Vessel;
            public ProtoPartSnapshot Part;
        }

        public static bool IsSite(string name) => name != null && name.StartsWith(Prefix, StringComparison.Ordinal);

        public static List<Site> All()
        {
            var list = new List<Site>();
            var fs = HighLogic.CurrentGame?.flightState;
            if (fs == null) return list;
            foreach (var pv in fs.protoVessels)
            {
                var mine = new List<Site>();
                foreach (var pp in pv.protoPartSnapshots)
                {
                    var m = pp.modules.FirstOrDefault(x => x.moduleName == nameof(ModuleConstructionSite));
                    var cfg = m?.moduleValues;
                    bool isPad = pp.modules.Any(x => x.moduleName == nameof(ModuleBuildPad));
                    bool isSitePart = m != null || isPad || (pp.partInfo?.partPrefab != null && pp.partInfo.partPrefab.FindModuleImplementing<ModuleConstructionSite>() != null);
                    if (!isSitePart) continue;
                    if (cfg != null && bool.TryParse(cfg.GetValue("siteEnabled"), out bool on) && !on) continue;
                    bool valid;
                    // Checked while loaded in flight (siteState written): that result. Never checked (no node: saved before the
                    // module existed, or a node with no state: never loaded since): evaluated from the ProtoVessel.
                    if (cfg != null && !string.IsNullOrEmpty(cfg.GetValue("siteState"))) bool.TryParse(cfg.GetValue("siteValid"), out valid);
                    else valid = UnloadedValid(pv, pp, out _);
                    if (!valid) continue;
                    string ed = cfg?.GetValue("siteEditor") ?? "VAB";
                    mine.Add(new Site { Name = Prefix + pv.persistentId + ":" + pp.persistentId, Display = pv.vesselName, Editor = ed, Vessel = pv, Part = pp });
                }
                if (mine.Count > 1) foreach (var s in mine) s.Display += " (" + (s.Part.partInfo != null ? s.Part.partInfo.title : s.Part.partName) + ")";
                list.AddRange(mine);
            }
            return list;
        }

        private static readonly HashSet<string> logged = new HashSet<string>();

        /// <summary>The flight check's rules as far as a saved, unloaded vessel allows (PLAN §16, spike doc notes): the build mode
        /// from its situation (landed/splashed/prelaunch: Ground, orbit/sub-orbital/escaping: Orbital, else none; any Flood marker
        /// makes it Flood); a site part without pads or markers on the vessel counts on its own (a flag); otherwise some build pad
        /// on the vessel must be set to the mode's marker type and, if it unfolds, be saved fully unfolded. The pads' own areas
        /// are taken as valid (each pad is one authored surface); placed markers, ground lamps nearby and part-switched area
        /// transforms need the loaded vessel and are judged at the next flight visit.</summary>
        public static bool UnloadedValid(ProtoVessel pv, ProtoPartSnapshot site, out string why)
        {
            BuildMode mode;
            switch (pv.situation)
            {
                case Vessel.Situations.LANDED: case Vessel.Situations.SPLASHED: case Vessel.Situations.PRELAUNCH: mode = BuildMode.Ground; break;
                case Vessel.Situations.ORBITING: case Vessel.Situations.SUB_ORBITAL: case Vessel.Situations.ESCAPING: mode = BuildMode.Orbital; break;
                default: mode = BuildMode.None; break;
            }
            bool anyMarker = false, flood = false, padOk = false;
            foreach (var pp in pv.protoPartSnapshots)
                foreach (var m in pp.modules)
                {
                    var t = m.moduleValues?.GetValue("markerType");
                    var prefabModule = pp.partInfo?.partPrefab?.Modules?.GetModule(m.moduleName) as ModuleBuildMarker;
                    bool pad = m.moduleName == nameof(ModuleBuildPad) || prefabModule is ModuleBuildPad;
                    if (!pad && prefabModule == null && m.moduleName != nameof(ModuleBuildMarker)) continue;
                    if (string.IsNullOrEmpty(t) || t == "None") continue;
                    anyMarker = true;
                    if (t == "Flood") flood = true;
                    if (!pad || t != mode.ToString()) continue;
                    string anim = (prefabModule as ModuleBuildPad)?.deployAnimation ?? "";
                    if (anim != "")
                    {
                        var a = pp.modules.FirstOrDefault(x => x.moduleName == "ModuleAnimateGeneric" && x.moduleValues?.GetValue("animationName") == anim)
                                ?? pp.modules.FirstOrDefault(x => x.moduleName == "ModuleAnimateGeneric");
                        float.TryParse(a?.moduleValues?.GetValue("animTime"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float at);
                        if (a != null && at < 0.99f) continue;
                    }
                    padOk = true;
                }
            bool siteIsPad = site.modules.Any(x => x.moduleName == nameof(ModuleBuildPad));
            bool ok;
            if (mode == BuildMode.None) { ok = false; why = pv.situation.ToString(); }
            else if (!anyMarker && !siteIsPad) { ok = true; why = "flag only"; }
            else if (flood) { ok = true; why = "Flood (unloaded: default valid)"; }
            else { ok = padOk; why = ok ? mode + " pad (unloaded)" : "no " + mode + " pad set and unfolded (unloaded)"; }
            string key = pv.persistentId + ":" + site.persistentId + ":" + ok;
            if (logged.Add(key)) Debug.Log($"[{Geometry.ShipyardVersion.Name}] site '{pv.vesselName}' / {site.partName} (unloaded): valid {ok} ({why})");
            return ok;
        }

        public static Site Find(string name) => All().FirstOrDefault(s => s.Name == name);

        private static GameObject anchor, vesselModel;
        private static string modelFor;
        /// <summary>Each drawn part's saved pose under the vessel model, put back once after the parts have started (see
        /// VesselModelSettle).</summary>
        private static readonly List<KeyValuePair<Transform, Pose>> modelPoses = new List<KeyValuePair<Transform, Pose>>();
        /// <summary>The drawn vessel's parts, whose disabled modules get their Unity Start() from VesselModelModuleStart.</summary>
        internal static readonly HashSet<Part> modelParts = new HashSet<Part>();
        /// <summary>The site vessel model's parts (read-only view, for tests).</summary>
        public static IEnumerable<Part> ModelParts => modelParts;

        /// <summary>The body the site's vessel was saved at.</summary>
        public static CelestialBody Body(string name)
        {
            var pv = Find(name)?.Vessel;
            return pv?.orbitSnapShot != null ? FlightGlobals.Bodies[pv.orbitSnapShot.ReferenceBodyIndex] : null;
        }

        public static bool Landed(string name)
        {
            var pv = Find(name)?.Vessel;
            return pv != null && (pv.situation == Vessel.Situations.LANDED || pv.situation == Vessel.Situations.SPLASHED || pv.situation == Vessel.Situations.PRELAUNCH);
        }

        /// <summary>A transform at the site part's saved pose, parented to its body (so it follows the floating origin): the
        /// vessel as ProtoVessel.Load places it (landed: surface position; else its orbit now), the part as
        /// ProtoPartSnapshot.Load (localPosition under the vessel, rotation vessel * part). The site's own vessel is drawn
        /// there as part of the world (its parts' models, scenery layer 15): the player builds at it.</summary>
        /// <summary>The site's build-area offset in its site frame (CraftSiteArea), once computed for the drawn site; else zero.</summary>
        public static Vector3 AreaOffset;
        public static string AreaOffsetSite;
        public static Vector3 AreaOffsetFor(string name) => name != null && name == AreaOffsetSite ? AreaOffset : Vector3.zero;

        public static Transform SpawnTransform(string name, bool quiet = false)
        {
            var s = Find(name);
            if (s == null) { ImmersiveEditor.Log("craft site '" + name + "' not found or not valid"); return null; }
            var pv = s.Vessel;
            var body = Body(name);
            if (body == null) return null;
            Vector3d vpos;
            if (Landed(name)) vpos = body.GetWorldSurfacePosition(pv.latitude, pv.longitude, pv.altitude);
            else
            {
                var o = pv.orbitSnapShot.Load();
                vpos = o.getPositionAtUT(Planetarium.GetUniversalTime());
            }
            var vrot = body.bodyTransform.rotation * pv.rotation;
            if (anchor == null)
            {
                anchor = new GameObject("KSPShipyard craft site anchor");
                // The site's floor point and forward (editor +Z), drawn in the world (layer 15, which the flight cameras draw).
                var a = BuildAreaVisual.CreateUpArrow(true);
                a.transform.SetParent(anchor.transform, false);
                a.transform.localScale = Vector3.one * 2f;
                foreach (var tr in a.GetComponentsInChildren<Transform>(true)) tr.gameObject.layer = 15;
            }
            var t = anchor.transform;
            t.SetParent(body.bodyTransform, true);
            ModuleBuildPad.AreaFrameOf(s.Part.partInfo?.partPrefab, AreaOffsetFor(name), out var fp, out var fr);
            var prot = vrot * s.Part.rotation;
            t.position = (Vector3)vpos + vrot * s.Part.position + prot * fp;
            t.rotation = prot * fr;
            if (modelFor != name || vesselModel == null) BuildVesselModel(s);
            vesselModel.transform.SetParent(body.bodyTransform, true);
            vesselModel.transform.position = vpos;
            vesselModel.transform.rotation = vrot;
            if (!quiet) ImmersiveEditor.Log($"craft site '{s.Display}' ({pv.situation} at {body.bodyName}): part {s.Part.partName} at {t.position}, up {t.up}, fwd {t.forward}");
            return t;
        }

        /// <summary>The saved vessel's parts at their saved positions in the vessel frame, built through the same stock craft
        /// load the refit uses (SiteRefit.ToCraft, ShipConstruct.LoadShip): every part is a real Part whose saved MODULE nodes
        /// are loaded and whose modules start in the editor, so per-part state (TweakScale size, the selected ModulePartVariants
        /// variant, B9PartSwitch subtypes, texture switches...) is applied the way the refit and flight show it. Cloning the
        /// prefab's "model" skipped all of that (every variant's GameObjects shown at once, stock size). Colliders are disabled
        /// and the parts stay out of the editor ship, so they are scenery (layer 15) the player builds at. Module Update/FixedUpdate
        /// are disabled (OnLoad, OnStart, their Unity Start and OnStartFinished still run, as stock), so nothing treats them as
        /// a live craft.</summary>
        private static void BuildVesselModel(Site s)
        {
            if (vesselModel != null) { SiteModelGuard.Clearing = true; UnityEngine.Object.DestroyImmediate(vesselModel); SiteModelGuard.Clearing = false; }
            vesselModel = new GameObject("KSPShipyard craft site vessel");
            modelFor = s.Name;
            modelPoses.Clear();
            modelParts.Clear();
            var parts = s.Vessel.protoPartSnapshots;
            ShipConstruct ship = null;
            try
            {
                var fac = EditorDriver.editorFacility == EditorFacility.SPH ? EditorFacility.SPH : EditorFacility.VAB;
                var craft = SiteRefit.ToCraft(s.Vessel, fac, out _);
                ship = new ShipConstruct();
                if (!ship.LoadShip(craft)) ship = null;
            }
            catch (Exception e) { Debug.LogException(e); ship = null; }
            if (ship == null || ship.parts.Count != parts.Count)
            {
                ImmersiveEditor.Log($"craft site '{s.Display}': vessel did not load as a craft ({ship?.parts.Count ?? -1} of {parts.Count} parts); not drawn");
                if (ship != null) foreach (var q in ship.parts) if (q != null) UnityEngine.Object.Destroy(q.gameObject);
                return;
            }
            for (int i = 0; i < parts.Count; i++)
            {
                var q = ship.parts[i];
                q.transform.SetParent(vesselModel.transform, false);
            }
            for (int i = 0; i < parts.Count; i++)
            {
                var q = ship.parts[i];
                // ProtoPartSnapshot.Load: part localPosition/rotation under the vessel.
                q.transform.localPosition = parts[i].position;
                q.transform.localRotation = parts[i].rotation;
                modelPoses.Add(new KeyValuePair<Transform, Pose>(q.transform, new Pose(parts[i].position, parts[i].rotation)));
                // The modules' per-frame logic is off: they assume a vessel or the editor ship (Kerbalism's Emitter threw
                // every FixedUpdate). Part.Start still calls each module's OnStart, and VesselModelModuleStart gives them the
                // Unity Start() that Unity skips on a disabled behaviour (B9PartSwitch applies its subtype there: without it
                // every subtype's meshes stayed shown and the NFC trusses drew solid).
                foreach (var m in q.Modules) if (m != null) m.enabled = false;
                modelParts.Add(q);
                q.gameObject.AddComponent<SiteModelGuard>();
                MakeScenery(q);
            }
            vesselModel.AddComponent<VesselModelSettle>();
            ImmersiveEditor.Log($"craft site '{s.Display}': {parts.Count} part(s) drawn in the world (loaded with their module state)");
        }

        /// <summary>No picking, collisions or physics: colliders off, scenery layer (re-applied once the modules have started,
        /// as variants and switchers may enable GameObjects then: VesselModelSettle).</summary>
        private static void MakeScenery(Part q)
        {
            foreach (var c in q.GetComponentsInChildren<Collider>(true)) c.enabled = false;
            foreach (var rb in q.GetComponentsInChildren<Rigidbody>(true)) rb.isKinematic = true;
            foreach (var tr in q.GetComponentsInChildren<Transform>(true)) tr.gameObject.layer = 15;
        }

        /// <summary>Runs once, after every drawn part has run Part.Start (which calls the modules' OnStart in the editor). In the
        /// editor some OnStarts move parts: ModulePartVariants and TweakScale re-apply their attach-node offsets and shift the
        /// attached parts (seen: trusses 0.6 m off on the Dry-Dock), and robotic servos reparent their attached part under the
        /// servo's moving transform. The vessel is drawn as flight has it, so the saved poses (ProtoPartSnapshot) are put back
        /// and the scenery set-up re-applied, since variants and switchers enable their GameObjects in their start too. Nothing
        /// moves parts afterwards: the modules are disabled, so there is no Update/FixedUpdate.</summary>
        private class VesselModelSettle : MonoBehaviour
        {
            private System.Collections.IEnumerator Start()
            {
                // Part.Start runs once in the first frame after the load (Unity starts every new active behaviour before the
                // next Update) and, in the editor, calls ModulesOnStart without yielding first; Part.started is set only in
                // flight. So by the end of the next frame every part's OnStarts have run.
                yield return null;
                // Then wait for every part's Part.Start to finish (editorStarted is set right before ModulesOnStartFinished):
                // by then the modules' Unity Start() has run too, as Unity starts a behaviour before its first Update.
                for (int f = 0; f < 120; f++)
                {
                    bool all = true;
                    foreach (var kv in modelPoses) { var p = kv.Key != null ? kv.Key.GetComponent<Part>() : null; if (p != null && !p.editorStarted) { all = false; break; } }
                    if (all) break;
                    yield return null;
                }
                yield return new WaitForEndOfFrame();
                int moved = 0;
                foreach (var kv in modelPoses)
                {
                    if (kv.Key == null) continue;
                    if (kv.Key.parent != transform || (kv.Key.localPosition - kv.Value.position).sqrMagnitude > 1e-6f) moved++;
                    kv.Key.SetParent(transform, false);
                    kv.Key.localPosition = kv.Value.position;
                    kv.Key.localRotation = kv.Value.rotation;
                    var q = kv.Key.GetComponent<Part>();
                    if (q != null) { MakeScenery(q); SiteModelNoStageIcon.Strip(q); }
                }
                ImmersiveEditor.Log($"craft site vessel: parts started; {VesselModelModuleStart.Started} module Start() call(s); {moved} part pose(s) moved by their modules' start put back; {SiteModelNoStageIcon.Skipped} stage icon(s) kept out of staging");
                CraftSiteArea.Apply(modelFor, anchor != null ? anchor.transform : null, modelParts);
            }
        }

        public static void ClearVesselModel() { EditorStockFloor.ClearSiteLimits(); WasdCompat.Clear(); if (vesselModel != null) { SiteModelGuard.Clearing = true; UnityEngine.Object.DestroyImmediate(vesselModel); SiteModelGuard.Clearing = false; } modelParts.Clear(); vesselModel = null; modelFor = null; if (anchor != null) UnityEngine.Object.Destroy(anchor); anchor = null; AreaOffsetSite = null; AreaOffset = Vector3.zero; }

        public static string DisplayName(string name) => Find(name)?.Display ?? name;
    }

    /// <summary>The drawn craft-site vessel's modules are disabled (no Update/FixedUpdate), and Unity calls a behaviour's
    /// Start() only once it is enabled. Some modules apply their loaded state there (B9PartSwitch activates the current
    /// subtype's transforms in Start, between OnStart and OnStartFinished), so right after the stock ModulesOnStart the
    /// modules' own Start() is called once, in the order and frame Unity would have, for any module type.</summary>
    [HarmonyPatch(typeof(Part), nameof(Part.ModulesOnStart))]
    internal static class VesselModelModuleStart
    {
        internal static int Started;
        private static readonly Dictionary<Type, System.Reflection.MethodInfo[]> starts = new Dictionary<Type, System.Reflection.MethodInfo[]>();

        private static System.Reflection.MethodInfo[] StartsOf(Type t)
        {
            if (starts.TryGetValue(t, out var r)) return r;
            // Unity looks the message up from the most derived class down and calls the first Start() it finds.
            var list = new List<System.Reflection.MethodInfo>();
            for (var c = t; c != null && c != typeof(PartModule); c = c.BaseType)
            {
                var m = c.GetMethod("Start", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                if (m != null) { list.Add(m); break; }
            }
            return starts[t] = list.ToArray();
        }

        private static void Postfix(Part __instance)
        {
            if (!CraftSites.modelParts.Contains(__instance)) return;
            foreach (var pm in __instance.Modules.Cast<PartModule>().ToArray())
            {
                if (pm == null || pm.enabled) continue;
                foreach (var m in StartsOf(pm.GetType()))
                {
                    try
                    {
                        var ret = m.Invoke(pm, null);
                        if (ret is System.Collections.IEnumerator co) __instance.StartCoroutine(co);
                        Started++;
                    }
                    catch (Exception e) { Debug.LogException(e.InnerException ?? e); }
                }
            }
        }
    }

    /// <summary>PLAN §16: valid craft sites matching the open editor join the stock valid launch sites.</summary>
    [HarmonyPatch(typeof(EditorDriver), "setupValidLaunchSites")]
    internal static class EditorDriverCraftSites
    {
        private static void Postfix()
        {
            if (!ImmersiveEditor.Enabled) return;
            string fac = EditorDriver.editorFacility == EditorFacility.SPH ? "SPH" : "VAB";
            var v = EditorDriver.ValidLaunchSites;
            foreach (var s in CraftSites.All())
                if (s.Editor == fac && !v.Contains(s.Name)) v.Add(s.Name);
            ImmersiveEditor.Log("valid launch sites: " + string.Join(", ", v.ToArray()));
        }
    }

    /// <summary>Stock hides the launch-site tab while the editor is empty (EditorLogic_rootPartMode locks EDITOR_LAUNCH). In
    /// the always-immersive editor the site is where the player builds, so it is chosen before the first part: the tab stays
    /// shown when that is the only lock on EDITOR_LAUNCH (PLAN §16).
    /// The selector's SetActive call is replaced (a postfix re-showing it would disable it on every UpdateUI first, which stops
    /// the panel's slide coroutine half-way and leaves the panel stuck).</summary>
    [HarmonyPatch(typeof(EditorLogic), nameof(EditorLogic.UpdateUI))]
    internal static class EditorSiteTabWhileEmpty
    {
        private static readonly System.Reflection.FieldInfo selector = AccessTools.Field(typeof(EditorLogic), "launchSiteSelector");
        private static readonly System.Reflection.MethodInfo setActive = AccessTools.Method(typeof(GameObject), nameof(GameObject.SetActive));

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            var list = code.ToList();
            for (int i = 0; i < list.Count; i++)
            {
                if (!list[i].Calls(setActive)) continue;
                // Only the call whose receiver was loaded from launchSiteSelector.
                for (int j = i - 1; j >= 0 && j >= i - 6; j--)
                    if (list[j].LoadsField(selector)) { list[i] = new CodeInstruction(System.Reflection.Emit.OpCodes.Call, AccessTools.Method(typeof(EditorSiteTabWhileEmpty), nameof(SetSelector))); break; }
            }
            return list;
        }

        private static void SetSelector(GameObject go, bool active)
        {
            if (!active && ImmersiveEditor.Enabled)
            {
                active = true;
                foreach (var kv in InputLockManager.lockStack)
                    if (kv.Key != "EditorLogic_rootPartMode" && (kv.Value & (ulong)ControlTypes.EDITOR_LAUNCH) != 0) { active = false; break; }
            }
            if (go.activeSelf != active) go.SetActive(active);
        }
    }

    /// <summary>The stock launch-site list adds an item only for stock facilities and launch sites: add ours.</summary>
    [HarmonyPatch(typeof(UILaunchsiteController), "setupItems")]
    internal static class LaunchsiteControllerCraftSites
    {
        private static readonly System.Reflection.MethodInfo add = AccessTools.Method(typeof(UILaunchsiteController), "addlaunchPadItem");
        private static void Postfix(UILaunchsiteController __instance)
        {
            foreach (var n in EditorDriver.ValidLaunchSites)
                if (CraftSites.IsSite(n)) add.Invoke(__instance, new object[] { n, CraftSites.DisplayName(n) });
        }
    }

    /// <summary>The immersive editor at a craft site (PLAN §15/§16): the editor's part placement and camera limits are the
    /// site's real build area (its pads' and docks' own areas, or the markers on the site vessel), computed by the same
    /// collector and volumes as the flight validity check (§7.2), in the site frame; the floor/origin stays the site spawn.</summary>
    public static class CraftSiteArea
    {
        public static Vector3 Lo, Hi;
        public static bool Has;

        public static void Apply(string site, Transform frame, ICollection<Part> parts)
        {
            Has = false;
            // The area is measured in the marker frame, then the site frame's origin moves to the area (AreaFrameOf).
            CraftSites.AreaOffsetSite = null; CraftSites.AreaOffset = Vector3.zero;
            if (frame != null) frame = CraftSites.SpawnTransform(site, true) ?? frame;
            if (frame == null || parts == null || parts.Count == 0 || EditorBounds.Instance == null) return;
            var s = ShipyardConfig.Settings;
            bool landed = CraftSites.Landed(site);
            var body = CraftSites.Body(site);
            var markers = parts.SelectMany(p => p.FindModulesImplementing<ModuleBuildMarker>()).ToList();
            var mode = markers.Any(m => m.Type == MarkerType.Flood) ? BuildMode.Flood : landed ? BuildMode.Ground : BuildMode.Orbital;
            Vector3 up = body != null ? (frame.position - body.position).normalized : frame.up;
            var r = BuildAreaCollector.CollectParts(frame.position, frame.rotation, up, parts, mode, s);
            if (!r.Ok) { ImmersiveEditor.Log($"craft site area: none ({r.Summary()}); editor keeps the building's limits"); return; }
            float floorY = EditorStockFloor.Y;
            bool any = false; Vector3 lo = Vector3.zero, hi = Vector3.zero;
            foreach (var v in r.Result.Volume.GetMesh(BuildAreaVisual.GroundDisplayHeight).Vertices)
            {
                // Site frame point -> editor space: the immersive mapping world = spawn + rot * (p - floor).
                var c = BuildAreaCollector.ToVector3(v) + new Vector3(0, floorY, 0);
                if (!any) { lo = hi = c; any = true; }
                lo = Vector3.Min(lo, c); hi = Vector3.Max(hi, c);
            }
            if (!any) return;
            var off = (lo + hi) * 0.5f - new Vector3(0, floorY, 0);
            if (mode == BuildMode.Ground) off.y = lo.y - floorY;
            CraftSites.AreaOffset = off; CraftSites.AreaOffsetSite = site;
            CraftSites.SpawnTransform(site, true);
            lo -= off; hi -= off;
            ImmersiveEditor.Log($"craft site area: frame origin moved to the area by {off:F2} (site frame)");
            lo.y = Mathf.Min(lo.y, floorY);
            Lo = lo; Hi = hi; Has = true;
            var size = hi - lo; var center = (lo + hi) * 0.5f;
            const float margin = 5f;
            var ec = EditorCamera.Instance;
            var cam = ec != null ? ec.GetComponent<Camera>() : null;
            float fov = cam != null ? cam.fieldOfView : 60f;
            // Distance that shows the whole area (its bounding sphere) in the view, plus room to zoom out past it.
            float radius = size.magnitude * 0.5f;
            float fit = radius / Mathf.Sin(fov * 0.5f * Mathf.Deg2Rad) ;
            float maxD = fit * 1.5f + margin;
            var camBox = new Bounds(center, size + Vector3.one * 2f * margin);
            EditorStockFloor.SetSiteLimits(new Bounds(center, size), camBox, maxD);
            var vab = ec != null ? ec.GetComponent<VABCamera>() : null;
            var sph = ec != null ? ec.GetComponent<SPHCamera>() : null;
            float minH = lo.y - margin, maxH = hi.y + margin;
            if (vab != null)
            {
                vab.maxDistance = maxD; vab.minHeight = Mathf.Min(vab.minHeight, minH); vab.maxHeight = maxH;
                vab.scrollHeight = center.y; vabDistance?.SetValue(vab, fit);
            }
            if (sph != null)
            {
                sph.maxDistance = maxD; sph.minHeight = Mathf.Min(sph.minHeight, minH); sph.maxHeight = maxH;
                sph.scrollHeight = center.y; sphDistance?.SetValue(sph, fit); sphOffset?.SetValue(sph, new Vector3(center.x, 0, center.z));
            }
            // The camera itself on the framing pose too: a free camera (WasdEditorCameraContinued) moves from the camera's own
            // transform, not from VABCamera/SPHCamera's state. Looking at the area's centre from its current direction.
            if (ec != null)
            {
                var dir = ec.transform.forward; if (Vector3.Angle(dir, Vector3.down) < 5f || Vector3.Angle(dir, Vector3.up) < 5f) dir = new Vector3(0.6f, -0.3f, 0.75f).normalized;
                ec.transform.position = center - dir * fit;
                ec.transform.rotation = Quaternion.LookRotation(dir, Vector3.up);
                // WasdEditorCameraContinued (soft dependency) drives the camera from its own pose and movement box, clamped every
                // frame and reset from its config on start/root attach: set those to the framing pose and a box reaching max distance.
                var move = new Bounds(center, size + Vector3.one * 2f * (maxD + margin));
                WasdCompat.Frame(center - dir * fit, dir, move);
            }
            ImmersiveEditor.Log($"craft site area applied to EditorBounds: {r.Mode} {r.Summary()}; construction {lo:F2}..{hi:F2} extents {(size * 0.5f):F2}, camera centre {center:F2} start distance {fit:F1} m max {maxD:F1} m");
        }
        private static readonly System.Reflection.FieldInfo vabDistance = HarmonyLib.AccessTools.Field(typeof(VABCamera), "distance");
        private static readonly System.Reflection.FieldInfo sphDistance = HarmonyLib.AccessTools.Field(typeof(SPHCamera), "distance");
        private static readonly System.Reflection.FieldInfo sphOffset = HarmonyLib.AccessTools.Field(typeof(SPHCamera), "offset");
    }

    /// <summary>Soft compatibility with WasdEditorCameraContinued: with its camera on (its default) VABCamera/SPHCamera are
    /// disabled and the editor camera follows its private pose (pos/pitch/yaw), clamped to its static movement box, which
    /// it takes from its static config (per building) on start, on a facility change and on root attach. A craft site sets
    /// all of these through reflection, again for a few frames (its Start re-reads the config file), and puts the config
    /// back when the site is left. Does nothing when the mod is absent.</summary>
    public static class WasdCompat
    {
        private static System.Type type;
        private static bool looked;
        private static object savedVab, savedSph;
        private const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance;

        public static System.Type Type
        {
            get
            {
                if (!looked) { looked = true; foreach (var a in AssemblyLoader.loadedAssemblies) { var t = a.assembly.GetType("WasdEditorCamera.WasdEditorCameraBehaviour"); if (t != null) { type = t; break; } } }
                return type;
            }
        }
        public static UnityEngine.Object Instance => Type != null ? UnityEngine.Object.FindObjectOfType(Type) : null;
        public static bool CameraOn { get { var i = Instance; return i != null && (bool)Type.GetField("cameraEnabled", F).GetValue(i); } }

        public static void Frame(Vector3 pos, Vector3 dir, Bounds move)
        {
            if (Type == null) return;
            Set(pos, dir, move);
            if (EditorLogic.fetch != null) EditorLogic.fetch.StartCoroutine(Again(pos, dir, move));
        }
        private static System.Collections.IEnumerator Again(Vector3 pos, Vector3 dir, Bounds move)
        {
            for (int i = 0; i < 10; i++) { yield return null; Set(pos, dir, move); }
        }
        private static void Set(Vector3 pos, Vector3 dir, Bounds move)
        {
            try
            {
                float yaw = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg, pitch = -Mathf.Asin(Mathf.Clamp(dir.y, -1f, 1f)) * Mathf.Rad2Deg;
                var cfg = Type.GetField("config", F).GetValue(null);
                foreach (var n in new[] { "vab", "sph" })
                {
                    var fi = cfg.GetType().GetField(n, F); var ed = fi.GetValue(cfg);
                    if (n == "vab" && savedVab == null) savedVab = Copy(ed); if (n == "sph" && savedSph == null) savedSph = Copy(ed);
                    var et = ed.GetType();
                    et.GetField("bounds", F).SetValue(ed, move); et.GetField("initialPosition", F).SetValue(ed, pos);
                    et.GetField("initialPitch", F).SetValue(ed, pitch); et.GetField("initialYaw", F).SetValue(ed, yaw);
                }
                if ((bool)cfg.GetType().GetField("enforceBounds", F).GetValue(cfg)) Type.GetField("movementBounds", F).SetValue(null, move);
                var inst = Instance;
                if (inst == null) return;
                Type.GetField("pos", F).SetValue(inst, pos); Type.GetField("pitch", F).SetValue(inst, pitch);
                Type.GetField("yaw", F).SetValue(inst, yaw); Type.GetField("vel", F).SetValue(inst, Vector3.zero);
                if (CameraOn && EditorCamera.Instance != null) { EditorCamera.Instance.transform.position = pos; EditorCamera.Instance.transform.rotation = Quaternion.LookRotation(dir, Vector3.up); }
            }
            catch (System.Exception e) { ImmersiveEditor.Log("WasdEditorCamera framing failed: " + e.Message); }
        }
        /// <summary>WASD camera pulled back along its view from the area centre (dev driver: fully zoomed out).</summary>
        public static void PullBack(Vector3 center, float distance)
        {
            var inst = Instance; if (inst == null || EditorCamera.Instance == null) return;
            var dir = EditorCamera.Instance.transform.forward;
            var p = center - dir * distance;
            Type.GetField("pos", F).SetValue(inst, p); Type.GetField("vel", F).SetValue(inst, Vector3.zero);
            EditorCamera.Instance.transform.position = p;
        }
        private static object Copy(object ed)
        {
            var c = System.Activator.CreateInstance(ed.GetType());
            foreach (var f in ed.GetType().GetFields(F)) if (!f.IsStatic) f.SetValue(c, f.GetValue(ed));
            return c;
        }
        public static void Clear()
        {
            if (Type == null || (savedVab == null && savedSph == null)) return;
            try
            {
                var cfg = Type.GetField("config", F).GetValue(null);
                if (savedVab != null) cfg.GetType().GetField("vab", F).SetValue(cfg, savedVab);
                if (savedSph != null) cfg.GetType().GetField("sph", F).SetValue(cfg, savedSph);
                Type.GetMethod("checkMovementBounds", F).Invoke(null, null);
            }
            catch (System.Exception e) { ImmersiveEditor.Log("WasdEditorCamera config restore failed: " + e.Message); }
            savedVab = savedSph = null;
        }
    }

    /// <summary>A craft loaded into a craft-site editor keeps the position it was saved at in its stock building, which is
    /// nowhere in particular relative to the site's build area (the editor origin is the area's centre, CraftSiteArea): the
    /// Dry Dock's Discovery Drive came in 10 m up and 12.5 m forward, so its scaffold and spawn hugged the dock's side. On a
    /// normal load the craft is moved to the area: centred horizontally; in orbital/flood areas also vertically (on the
    /// ground the floor keeps it).</summary>
    [KSPAddon(KSPAddon.Startup.EditorAny, false)]
    public class CraftSiteLoadCentre : MonoBehaviour
    {
        private void Start() => GameEvents.onEditorLoad.Add(OnLoad);
        private void OnDestroy() => GameEvents.onEditorLoad.Remove(OnLoad);

        private void OnLoad(ShipConstruct ship, KSP.UI.Screens.CraftBrowserDialog.LoadType type)
        {
            if (type != KSP.UI.Screens.CraftBrowserDialog.LoadType.Normal) return;
            StopAllCoroutines(); StartCoroutine(Centre());
        }

        private System.Collections.IEnumerator Centre()
        {
            // A normal load restarts the editor; the site's area is applied once its vessel's parts have started.
            for (int f = 0; f < 600 && !(CraftSiteArea.Has && EditorLogic.RootPart != null); f++) yield return null;
            yield return null;
            var el = EditorLogic.fetch;
            if (!CraftSiteArea.Has || el == null || EditorLogic.RootPart == null || !CraftSites.IsSite(el.launchSiteName)) yield break;
            bool any = false; var b = new Bounds();
            foreach (var p in el.ship.parts)
                foreach (var c in p.GetComponentsInChildren<Collider>())
                {
                    if (!c.enabled || c.isTrigger) continue;
                    if (!any) { b = c.bounds; any = true; } else b.Encapsulate(c.bounds);
                }
            if (!any) yield break;
            var d = -b.center;
            if (CraftSites.Landed(el.launchSiteName)) d.y = 0;
            if (d.sqrMagnitude < 1e-4f) yield break;
            EditorLogic.RootPart.transform.position += d;
            GameEvents.onEditorShipModified.Fire(el.ship);
            ImmersiveEditor.Log($"craft site load: '{el.ship.shipName}' centred in the build area (moved by {d:F2}; bounds centre was {b.center:F2})");
        }
    }
}
