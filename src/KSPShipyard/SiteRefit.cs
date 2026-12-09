using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using KSP.UI;
using KSP.UI.Screens;
using KSPShipyard.Geometry;
using PreFlightTests;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>
    /// PLAN §17: a Refit button in the stock "launch site not clear" pre-flight dialog. Refit converts the vessel occupying the
    /// site (its saved ProtoVessel: parts, modules, resources, staging) into a craft, opens it in the editor as the current
    /// ship and puts its crew back in their seats. The original stays on the site untouched until launch, so leaving the editor
    /// or loading something else keeps it. Launching the refit at the same site first recovers the original through the
    /// stock "recover and launch" path (ShipConstruction.RecoverVesselFromFlight: full value back at the site, crew to the
    /// roster), so the new craft replaces it and the player pays the difference (§14's rule in stock funds).
    /// </summary>
    public static class SiteRefit
    {
        /// <summary>The refit in the editor: site and the vessel it replaces; null when none.</summary>
        internal static string Site;
        internal static uint VesselPid;
        /// <summary>PLAN §18: the vessel came from flight ("Refit at nearest pad"): it is not on the site, so launching
        /// recovers just it (wherever it is) instead of the vessels landed at the site.</summary>
        internal static bool Nearest;
        /// <summary>PLAN §14 "pay the difference" for a §18 refit at a craft site: what the vessel as it came in would cost
        /// there. The launch charges only what the refitted craft costs beyond this.</summary>
        internal static Dictionary<string, double> Baseline;
        /// <summary>The refit vessel's own crew (§18 at a craft site: they stay with the refitted craft).</summary>
        internal static HashSet<string> OwnCrew = new HashSet<string>();
        /// <summary>Each part's mass when the baseline was taken (craft id to t), to log what changed at launch.</summary>
        internal static Dictionary<uint, float> BaselineMass = new Dictionary<uint, float>();
        private static bool loading;

        private static void Log(string s) => Debug.Log($"[{ShipyardVersion.Name}] site refit: {s}");

        internal static readonly FieldInfo SiteTestField = AccessTools.Field(typeof(EditorLogic), "launchSiteClearTest");
        private static readonly MethodInfo LoadNode = AccessTools.Method(typeof(EditorLogic), "ShipToLoadSelected",
            new[] { typeof(ConfigNode), typeof(CraftBrowserDialog.LoadType) });
        private static readonly MethodInfo AbortLaunch = AccessTools.Method(typeof(EditorLogic), "abortLaunch");

        internal static void Refit(EditorLogic ed, LaunchSiteClear test)
        {
            var site = ed.launchSiteName;
            var list = test.GetObstructingVessels();
            var pv = list.FirstOrDefault(v => v.vesselType != VesselType.Debris) ?? list.FirstOrDefault();
            AbortLaunch?.Invoke(ed, null);
            if (pv == null) { Log("no vessel at " + site); return; }
            Open(ed, pv, site, false);
        }

        /// <summary>Opens a saved vessel in the editor as the refit for a site. Loading needs the editor's state machine
        /// started (ShipToLoadSelected runs StartEditor, which switches states): EditorLogic.Start starts it, so until then
        /// the open waits. Returns false only when the vessel cannot be made into a craft.</summary>
        internal static bool Open(EditorLogic ed, ProtoVessel pv, string site, bool nearest)
        {
            if (ed.FSMStarted) return OpenNow(ed, pv, site, nearest);
            SiteRefitEvents.Instance.StartCoroutine(OpenWhenReady(ed, pv, site, nearest));
            return true;
        }

        private static readonly FieldInfo FsmField = AccessTools.Field(typeof(EditorLogic), "fsm");
        private static readonly FieldInfo PodSelectField = AccessTools.Field(typeof(EditorLogic), "st_podSelect");
        private static readonly FieldInfo FsmStartedField = AccessTools.Field(typeof(KerbalFSM), "fsmStarted");

        private static System.Collections.IEnumerator OpenWhenReady(EditorLogic ed, ProtoVessel pv, string site, bool nearest)
        {
            Log("waiting for the editor to start");
            float until = Time.realtimeSinceStartup + 20f;
            while (ed != null && !ed.FSMStarted && Time.realtimeSinceStartup < until) yield return null;
            if (ed == null || EditorLogic.fetch != ed) { Log("editor gone before it started"); yield break; }
            // EditorLogic.Start starts its state machine in the first state's OnEnter, which refreshes the part list; another
            // mod throwing there (seen: VABOrganizer's AssignIconToCategory) leaves the machine never started and every load,
            // stock's included, failing. Finish what that OnEnter had left and mark the machine started.
            if (!ed.FSMStarted) RecoverFsm(ed);
            if (ed.FSMStarted) OpenNow(ed, pv, site, nearest);
        }

        private static void RecoverFsm(EditorLogic ed)
        {
            try
            {
                var fsm = (KerbalFSM)FsmField.GetValue(ed);
                var st = (KFSMState)PodSelectField.GetValue(ed);
                if (fsm == null || st == null) { Log("editor state machine missing; cannot open"); return; }
                InputLockManager.SetControlLock(~(ControlTypes.UI | ControlTypes.EDITOR_ICON_HOVER | ControlTypes.EDITOR_ICON_PICK
                    | ControlTypes.EDITOR_TAB_SWITCH | ControlTypes.EDITOR_LOAD | ControlTypes.EDITOR_EXIT | ControlTypes.EDITOR_UNDO_REDO
                    | ControlTypes.GUI), "EditorLogic_rootPartMode");
                Traverse.Create(fsm).Field("currentState").SetValue(st);
                fsm.currentStateName = st.name;
                st.TimeAtStateEnter = Time.time;
                st.FrameCountAtStateEnter = Time.frameCount;
                FsmStartedField.SetValue(fsm, true);
                ed.editorCamera?.SendMessage("ResetCamera", SendMessageOptions.DontRequireReceiver);
                Log("editor state machine never started (its start threw); started it in " + st.name);
            }
            catch (System.Exception e) { Debug.LogException(e); }
        }

        private static bool OpenNow(EditorLogic ed, ProtoVessel pv, string site, bool nearest)
        {
            ConfigNode craft;
            Dictionary<uint, List<ProtoCrewMember>> crew;
            try { craft = ToCraft(pv, ed.ship.shipFacility, out crew); }
            catch (System.Exception e)
            {
                Debug.LogException(e);
                ShipyardScenario.Notify("<color=orange>" + Loc.T("#KSPShipyard_SiteRefitFailed", pv.vesselName, e.Message) + "</color>");
                return false;
            }
            Log($"refit '{pv.vesselName}' ({pv.protoPartSnapshots.Count} parts) at {site}");
            loading = true;
            try { LoadNode.Invoke(ed, new object[] { craft, CraftBrowserDialog.LoadType.Normal }); }
            finally { loading = false; }
            StandOnFloor(ed);
            SiteRefitEvents.Instance.StartCoroutine(RestorePoses(ed, pv));
            Site = site;
            VesselPid = pv.persistentId;
            Nearest = nearest;
            Baseline = null;
            OwnCrew = new HashSet<string>(crew.Values.SelectMany(l => l).Select(c => c.name));
            // Crew first: seated kerbals add their mass to their parts (Part.UpdateMass), and the launch's cost is computed with
            // them aboard, so a baseline without them made an unchanged refit cost Ore.
            SeatCrew(ed, crew);
            // The baseline waits until every part has started and settled (modules such as variants, inventories and
            // resource setups apply after the load), so it is taken from the same state the launch's cost is: an unchanged
            // refit taken straight after the load showed a false refund.
            if (nearest && CraftSites.IsSite(site)) SiteRefitEvents.Instance.StartCoroutine(TakeBaseline(ed, site));
            return true;
        }

        /// <summary>Puts every part back where the vessel has it (relative to the root) once the parts have started. The snapshot
        /// keeps no attach-node positions, so in the editor TweakScale and ModulePartVariants/B9PartSwitch re-apply their node
        /// offsets from the prefab's in OnStart and shift the attached parts (seen: J-10s on a scaled NFLV cluster mount 0.45 m
        /// off, a docking port 0.14 m, a scaled core's subtree 0.08 m). The craft site vessel model puts its poses back the
        /// same way (ConstructionSite.VesselModelSettle). Parents first, so a child is placed after the parent it rides on.</summary>
        private static System.Collections.IEnumerator RestorePoses(EditorLogic ed, ProtoVessel pv)
        {
            var parts = ed?.ship?.parts;
            var snaps = pv.protoPartSnapshots;
            if (parts == null || parts.Count != snaps.Count) { Log($"poses: {parts?.Count ?? -1} of {snaps.Count} parts loaded; not restored"); yield break; }
            yield return null;
            for (int f = 0; f < 120 && parts.Any(q => q != null && !q.editorStarted); f++) yield return null;
            yield return new WaitForEndOfFrame();
            if (ed == null || ed.ship == null || ed.ship.parts != parts && !ed.ship.parts.SequenceEqual(parts)) { Log("poses: refit gone before its parts started"); yield break; }
            var rootT = parts[0].transform;
            Quaternion frame = rootT.rotation * Quaternion.Inverse(snaps[0].rotation);
            Vector3 origin = rootT.position - frame * snaps[0].position;
            int Depth(Part q) { int d = 0; for (var x = q.parent; x != null; x = x.parent) d++; return d; }
            int moved = 0; float worst = 0;
            foreach (int i in Enumerable.Range(0, parts.Count).OrderBy(i => Depth(parts[i])))
            {
                var q = parts[i];
                if (q == null || i == 0) continue;
                Vector3 pos = origin + frame * snaps[i].position;
                Quaternion rot = frame * snaps[i].rotation;
                float d = (q.transform.position - pos).magnitude;
                if (d > 1e-3f || Quaternion.Angle(q.transform.rotation, rot) > 0.05f) { moved++; worst = Mathf.Max(worst, d); }
                q.transform.SetPositionAndRotation(pos, rot);
                if (q.parent != null)
                {
                    q.attPos = Vector3.zero;
                    q.attPos0 = q.transform.localPosition;
                    q.attRotation = Quaternion.identity;
                    q.attRotation0 = q.transform.localRotation;
                }
            }
            Log($"poses: {moved} part(s) moved by their modules' start put back (worst {worst:F3} m)");
            if (moved > 0) { StandOnFloor(ed); GameEvents.onEditorShipModified.Fire(ed.ship); }
        }

        private static System.Collections.IEnumerator TakeBaseline(EditorLogic ed, string site)
        {
            // Part.started is only set in flight; in the editor the parts' modules have run their Start after a few frames.
            for (float t0 = Time.realtimeSinceStartup; Time.realtimeSinceStartup - t0 < 1f; ) yield return null;
            for (int i = 0; i < 10; i++) yield return null;
            if (Site != site || ed == null || ed.ship == null) { Log("baseline: refit gone before it settled"); yield break; }
            var parts = ed.ship.parts;
            if (!CraftSites.Landed(site)) { var drop = CraftSiteLaunch.ClampSubtrees(parts); parts = parts.Where(q => !drop.Contains(q)).ToList(); }
            var c = DesignSession.ComputeCost(parts, new ConstructionContext());
            Baseline = c.Total;
            BaselineMass = parts.ToDictionary(q => q.craftID, q => q.mass - DesignSession.CrewMass(q));
            Log($"baseline (dry {c.DryMass:F4} t) {string.Join(", ", Baseline.Select(kv => kv.Key + " " + kv.Value.ToString("F2")).ToArray())}");
        }

        /// <summary>Stands the loaded refit with its lowest collider the stock ground clearance above the editor floor, measured
        /// as ShipConstruction's part height query does (collider bounds), so it gets the same pose as an editor-built craft
        /// (standing it by its lowest part origin put a craft from flight about 4 m lower, inside an orbital dock).</summary>
        private static void StandOnFloor(EditorLogic ed)
        {
            var parts = ed.ship?.parts;
            if (parts == null || parts.Count == 0) return;
            Physics.SyncTransforms();
            float lowest = float.MaxValue;
            foreach (var q in parts)
                foreach (var c in q.GetComponentsInChildren<Collider>())
                    if (c.enabled && !c.isTrigger && c.gameObject.layer != 21) lowest = Mathf.Min(lowest, c.bounds.min.y);
            if (lowest == float.MaxValue) return;
            float shift = EditorStockFloor.Y + CraftSiteLaunch.GroundClearance - lowest;
            parts[0].localRoot.transform.position += Vector3.up * shift;
            Log($"stood on the floor by its colliders: shifted {shift:F2} m (lowest {lowest:F2}, floor {EditorStockFloor.Y:F2})");
        }

        /// <summary>The original's crew in the same seats of the same parts (craft ids are kept from the vessel).</summary>
        private static void SeatCrew(EditorLogic ed, Dictionary<uint, List<ProtoCrewMember>> crew)
        {
            var m = VesselCrewManifest.FromConfigNode(ed.ship.SaveShip());
            foreach (var pcm in m.PartManifests) for (int s = 0; s < pcm.partCrew.Length; s++) pcm.RemoveCrewFromSeat(s);
            int kept = 0;
            foreach (var kv in crew)
            {
                var pcm = m.GetPartCrewManifest(kv.Key);
                if (pcm == null) continue;
                foreach (var c in kv.Value)
                {
                    int seat = c.seatIdx >= 0 && c.seatIdx < pcm.partCrew.Length ? c.seatIdx : System.Array.IndexOf(pcm.partCrew, "");
                    if (seat < 0) continue;
                    pcm.AddCrewToSeat(c, seat);
                    kept++;
                }
            }
            ShipConstruction.ShipManifest = m;
            var d = CrewAssignmentDialog.Instance;
            if (d != null) d.RefreshCrewLists(m, setAsDefault: false, updateUI: true);
            GameEvents.onEditorShipCrewModified.Fire(m);
            Log($"{kept} crew seated");
        }

        /// <summary>A ProtoVessel as a craft file node (the fields ShipConstruct.SaveShip writes that the snapshot holds).</summary>
        internal static ConfigNode ToCraft(ProtoVessel pv, EditorFacility facility, out Dictionary<uint, List<ProtoCrewMember>> crew)
        {
            var parts = pv.protoPartSnapshots;
            var ids = new uint[parts.Count];
            var used = new HashSet<uint>();
            for (int i = 0; i < parts.Count; i++)
            {
                uint id = parts[i].craftID;
                if (id == 0 || !used.Add(id)) { id = 0x2E000000u + (uint)i; used.Add(id); }
                ids[i] = id;
            }
            string Ref(int i) => i >= 0 && i < parts.Count ? parts[i].partName + "_" + ids[i] : null;

            var root = new ConfigNode();
            root.AddValue("ship", pv.vesselName);
            root.AddValue("version", Versioning.version_major + "." + Versioning.version_minor + "." + Versioning.Revision);
            root.AddValue("description", "");
            root.AddValue("type", facility.ToString());
            root.AddValue("size", "1,1,1");
            root.AddValue("rot", KSPUtil.WriteQuaternion(Quaternion.identity));
            root.AddValue("vesselType", pv.vesselType);
            crew = new Dictionary<uint, List<ProtoCrewMember>>();
            // The snapshot's positions are relative to the vessel's root part. This lift only keeps the load above the floor;
            // StandOnFloor then stands the loaded craft on its colliders (the editor keeps loaded positions as they are).
            float minY = parts.Count > 0 ? parts.Min(q => (float)q.position.y) : 0f;
            Vector3 lift = Vector3.up * (3f - minY);
            for (int i = 0; i < parts.Count; i++)
            {
                var p = parts[i];
                if (PartLoader.getPartInfoByName(p.partName) == null) throw new System.Exception("missing part " + p.partName);
                var n = root.AddNode("PART");
                n.AddValue("part", Ref(i));
                n.AddValue("partName", "Part");
                Vector3 pos = (Vector3)p.position;
                Vector3 attPos0 = pos; Quaternion attRot0 = p.rotation;
                if (p.parentIdx >= 0 && p.parentIdx < parts.Count && p.parentIdx != i)
                {
                    var par = parts[p.parentIdx];
                    var inv = Quaternion.Inverse(par.rotation);
                    attPos0 = inv * (pos - (Vector3)par.position);
                    attRot0 = inv * p.rotation;
                }
                n.AddValue("pos", KSPUtil.WriteVector(pos + lift));
                n.AddValue("attPos", KSPUtil.WriteVector(Vector3.zero));
                n.AddValue("attPos0", KSPUtil.WriteVector(attPos0));
                n.AddValue("rot", KSPUtil.WriteQuaternion(p.rotation));
                n.AddValue("attRot", KSPUtil.WriteQuaternion(Quaternion.identity));
                n.AddValue("attRot0", KSPUtil.WriteQuaternion(attRot0));
                n.AddValue("mir", KSPUtil.WriteVector(p.mirror));
                n.AddValue("symMethod", p.symMethod.ToString());
                n.AddValue("autostrutMode", p.autostrutMode.ToString());
                n.AddValue("rigidAttachment", p.rigidAttachment.ToString());
                n.AddValue("istg", p.inverseStageIndex);
                n.AddValue("resPri", p.resourcePriorityOffset);
                n.AddValue("dstg", p.defaultInverseStage);
                n.AddValue("sidx", p.inStageIndex);
                n.AddValue("sqor", p.seqOverride);
                n.AddValue("sepI", p.separationIndex);
                n.AddValue("attm", p.attachMode);
                n.AddValue("sameVesselCollision", p.sameVesselCollision);
                if (!string.IsNullOrEmpty(p.customPartData)) n.AddValue("cData", p.customPartData);
                for (int j = 0; j < parts.Count; j++)
                    if (j != i && parts[j].parentIdx == i) n.AddValue("link", Ref(j));
                if (p.symLinkIdxs != null)
                    foreach (int s in p.symLinkIdxs) if (Ref(s) != null) n.AddValue("sym", Ref(s));
                if (p.srfAttachNode != null && Ref(p.srfAttachNode.partIdx) != null)
                    n.AddValue("srfN", p.srfAttachNode.id + "," + Ref(p.srfAttachNode.partIdx));
                if (p.attachNodes != null)
                    foreach (var a in p.attachNodes)
                        if (Ref(a.partIdx) != null) n.AddValue("attN", a.id + "," + Ref(a.partIdx));
                n.AddNode(p.partEvents != null ? p.partEvents.CreateCopy() : new ConfigNode()).name = "EVENTS";
                n.AddNode(p.partActions != null ? p.partActions.CreateCopy() : new ConfigNode()).name = "ACTIONS";
                n.AddNode(p.partData != null ? p.partData.CreateCopy() : new ConfigNode()).name = "PARTDATA";
                foreach (var m in p.modules)
                {
                    var mn = m.moduleValues.CreateCopy();
                    mn.name = "MODULE";
                    n.AddNode(mn);
                }
                foreach (var r in p.resources) r.Save(n.AddNode("RESOURCE"));
                if (p.protoModuleCrew != null && p.protoModuleCrew.Count > 0) crew[ids[i]] = new List<ProtoCrewMember>(p.protoModuleCrew);
            }
            return root;
        }

        /// <summary>Launching the refit at its site: the original is held out while the pre-flight checks run, so the site check
        /// passes, and recovered (stock "recover and launch") only once they all pass; a failed check leaves it in place.</summary>
        internal static void BeforeLaunch(string siteName)
        {
            if (Site == null || CraftSites.IsSite(siteName)) return; // craft sites: CraftSiteLaunch calls BeforeCraftSiteLaunch
            if (siteName != Site) { Log("launch at another site: the original stays at " + Site); return; }
            var fs = HighLogic.CurrentGame?.flightState;
            var pv = fs?.protoVessels.FirstOrDefault(v => v.persistentId == VesselPid);
            if (pv == null) { Log("original already gone"); return; }
            // Held out of the flight state through the stock pre-flight checks; recovered only once they pass (LaunchHold).
            if (Nearest) { LaunchHold.Hold(new[] { pv }, () => { if (fs.protoVessels.Contains(pv)) RecoverOriginal(pv, fs); }); return; }
            // Every vessel on the site goes, as with the stock Recover option.
            var all = ShipConstruction.FindVesselsLandedAt(fs, Site);
            string site = Site;
            LaunchHold.Hold(all, () =>
            {
                foreach (var v in all)
                {
                    if (!fs.protoVessels.Contains(v)) continue;
                    Log($"replacing '{v.vesselName}' at {site}");
                    ShipConstruction.RecoverVesselFromFlight(v, fs, quick: true);
                }
            });
        }

        /// <summary>PLAN §18 at a craft site: called by CraftSiteLaunch once the site has accepted the launch (cost paid).</summary>
        internal static void BeforeCraftSiteLaunch(string siteName)
        {
            if (Site == null || !Nearest || siteName != Site) return;
            var fs = HighLogic.CurrentGame?.flightState;
            var pv = fs?.protoVessels.FirstOrDefault(v => v.persistentId == VesselPid);
            if (pv == null) { Log("original already gone"); return; }
            // The vessel's own crew stay with the refitted craft: taken out before the recovery so they are not sent to KSC;
            // CraftSiteLaunch.Spawn seats them in the new craft.
            foreach (var pp in pv.protoPartSnapshots)
                foreach (var c in pp.protoModuleCrew.ToList())
                {
                    pp.RemoveCrew(c);
                    Log($"{c.name} stays with the refit");
                }
            RecoverOriginal(pv, fs);
        }

        private static void RecoverOriginal(ProtoVessel pv, FlightState fs)
        {
            Log($"replacing '{pv.vesselName}' (refit from flight) at {Site}");
            ShipConstruction.RecoverVesselFromFlight(pv, fs, quick: true);
            Clear();
        }

        internal static void Clear() { Site = null; VesselPid = 0; Nearest = false; Baseline = null; OwnCrew = new HashSet<string>(); }

        internal static void OnEditorLoad(ShipConstruct s, CraftBrowserDialog.LoadType t)
        {
            if (!loading && t == CraftBrowserDialog.LoadType.Normal && Site != null) { Log("another craft loaded: refit dropped"); Clear(); }
        }
    }

    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    internal class SiteRefitEvents : MonoBehaviour
    {
        // KSP's EventData needs delegates with a target (its EvtDelegate reads evt.Target): instance methods, not static ones.
        internal static SiteRefitEvents Instance;
        private void Awake()
        {
            Instance = this;
            DontDestroyOnLoad(this);
            GameEvents.onEditorLoad.Add(OnEditorLoad);
            GameEvents.onGameSceneLoadRequested.Add(OnSceneLoad);
        }

        private void OnEditorLoad(ShipConstruct s, CraftBrowserDialog.LoadType t) => SiteRefit.OnEditorLoad(s, t);
        private void OnSceneLoad(GameScenes s) { if (SiteRefit.Site != null) Debug.Log("[KSPShipyard] site refit: scene change, refit dropped"); SiteRefit.Clear(); }
    }

    /// <summary>Adds the Refit button to the stock pre-flight "launch site not clear" dialog (PreFlightCheck's TestWarning).</summary>
    [HarmonyPatch(typeof(PopupDialog), nameof(PopupDialog.SpawnPopupDialog),
        new[] { typeof(Vector2), typeof(Vector2), typeof(MultiOptionDialog), typeof(bool), typeof(UISkinDef), typeof(bool), typeof(string) })]
    internal static class SiteRefitDialog
    {
        private static void Prefix(MultiOptionDialog dialog)
        {
            if (!HighLogic.LoadedSceneIsEditor || dialog == null || dialog.name != "TestWarning") return;
            var ed = EditorLogic.fetch;
            if (ed == null || !(SiteRefit.SiteTestField?.GetValue(ed) is LaunchSiteClear test)) return;
            if (dialog.title != test.GetWarningTitle()) return;
            if (CraftSites.IsSite(ed.launchSiteName)) return;
            var opts = dialog.Options.ToList();
            int at = System.Math.Max(0, opts.Count - 1); // before the stock abort option
            opts.Insert(at, new DialogGUIButton(Loc.T("#KSPShipyard_SiteRefit", test.GetObstructingVesselName()),
                () => SiteRefit.Refit(ed, test), dismissOnSelect: true));
            dialog.Options = opts.ToArray();
        }
    }

    /// <summary>PLAN §17: switching the editor to an occupied stock site in the launch-site list shows the same stock
    /// "launch site not clear" check (Refit included). Its proceed option does what it says, recover and launch; cancel stays.</summary>
    [HarmonyPatch]
    internal static class SiteRefitOnSwitch
    {
        private static MethodBase TargetMethod() =>
            AccessTools.Method(AccessTools.TypeByName("KSP.UI.Screens.EditorLaunchPadItem"), "MouseInput_SelectDefault");

        private static void Prefix(out string __state) => __state = EditorDriver.SelectedLaunchSiteName;

        private static void Postfix(object __instance, bool value, string __state)
        {
            // The list also calls this while it is rebuilt (editor start, craft load) for the site already selected.
            if (__state == EditorDriver.SelectedLaunchSiteName) return;
            var ed = EditorLogic.fetch;
            string site = Traverse.Create(__instance).Field("siteName").GetValue<string>();
            if (!value || ed == null || string.IsNullOrEmpty(site) || CraftSites.IsSite(site) || EditorDriver.SelectedLaunchSiteName != site) return;
            var test = new LaunchSiteClear(site, PSystemSetup.Instance.GetLaunchSiteDisplayName(site));
            if (test.Test()) return;
            Debug.Log($"[{ShipyardVersion.Name}] site refit: switched to occupied site {site} ('{test.GetObstructingVesselName()}')");
            SiteRefit.SiteTestField.SetValue(ed, test);
            var check = new PreFlightCheck(() =>
            {
                // Stock "clear the site and proceed": recover what is there (EditorLogic.proceedWithVesselLaunch), then launch.
                foreach (var v in test.GetObstructingVessels())
                    ShipConstruction.RecoverVesselFromFlight(v, HighLogic.CurrentGame.flightState);
                ed.launchVessel(site);
            }, () => { });
            check.AddTest(test);
            check.RunTests();
        }
    }

    [HarmonyPatch(typeof(EditorLogic), nameof(EditorLogic.launchVessel), new[] { typeof(string) })]
    internal static class SiteRefitLaunch
    {
        private static void Prefix(string siteName) => SiteRefit.BeforeLaunch(siteName);
    }
}

namespace KSPShipyard
{
    /// <summary>One part icon that another mod fails to sort must not break the whole part list. VABOrganizer's
    /// AssignIconToCategory (patched onto UpdatePartIcon) throws an index error in some installs; uncaught, it escapes
    /// EditorPartList.Refresh into the editor state machine's OnEnter/OnLeave, so EditorLogic.Start never starts the machine
    /// and every craft load (a site refit's included) fails with "Cannot switch states before starting".</summary>
    [HarmonyLib.HarmonyPatch(typeof(KSP.UI.Screens.EditorPartList), "UpdatePartIcon")]
    internal static class PartIconGuard
    {
        private static bool logged;
        private static System.Exception Finalizer(System.Exception __exception, AvailablePart availablePart)
        {
            if (__exception == null) return null;
            if (!logged) { logged = true; UnityEngine.Debug.LogWarning($"[{ShipyardVersion.Name}] part list: icon update for {availablePart?.name} threw (kept the list going): {__exception}"); }
            return null;
        }
    }
}
