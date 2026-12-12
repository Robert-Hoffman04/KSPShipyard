using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using KSP.UI.Screens;
using KSPShipyard;
using UnityEngine;

public partial class ShipyardDevDriver
{
    public partial class Runner
    {
        /// <summary>In-game verification for GitHub issues #9 (doubled gizmos), #6 (UT log spam),
        /// #5 (Hangar Extender bounds at stock VAB), and #8 (hosted editor Action Groups + FAR log spam).</summary>
        private IEnumerator GithubIssues(string yardCraft)
        {
            const string M = "GH";
            // ---- Part 1: Immersive VAB (#9 doubled gizmo, #5 Hangar Extender bounds, #6 UT log spam) ----
            Step(M + " load save -> Space Center -> VAB");
            HighLogic.SaveFolder = Save;
            HighLogic.CurrentGame = GamePersistence.LoadGame("persistent", Save, true, false);
            HighLogic.CurrentGame.startScene = GameScenes.SPACECENTER;
            HighLogic.CurrentGame.Start();
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(2, "KSC settle");

            // ---- Part 0: #5 immersiveEditorMode = AlwaysOff (stock VAB building) & OrbitalOnly ----
            Step(M + " #5 immersiveEditorMode AlwaysOff -> stock VAB");
            var settings = ShipyardConfig.Settings;
            var origMode = settings.ImmersiveEditorMode;
            Check(origMode == KSPShipyard.Geometry.ImmersiveEditorMode.AlwaysOn, M + " #5: default immersiveEditorMode is AlwaysOn");
            Check(ImmersiveEditor.ShouldShowWorld("LaunchPad"), M + " #5: AlwaysOn shows world at LaunchPad");
            settings.ImmersiveEditorMode = KSPShipyard.Geometry.ImmersiveEditorMode.OrbitalOnly;
            Check(!ImmersiveEditor.ShouldShowWorld("LaunchPad"), M + " #5: OrbitalOnly uses stock editor at LaunchPad");
            settings.ImmersiveEditorMode = KSPShipyard.Geometry.ImmersiveEditorMode.AlwaysOff;
            Check(!ImmersiveEditor.ShouldShowWorld("LaunchPad"), M + " #5: AlwaysOff uses stock editor at LaunchPad");

            EditorDriver.StartEditor(EditorFacility.VAB);
            yield return WaitScene(GameScenes.EDITOR);
            yield return Wait(3, "stock VAB settle");
            Check(!ImmersiveEditor.Active, M + " #5: AlwaysOff keeps ImmersiveEditor.Active == false");
            var vabScenery = GameObject.Find("VABscenery");
            bool anyEnabled = vabScenery != null && vabScenery.GetComponentsInChildren<Renderer>(true).Any(r => r != null && r.enabled);
            Check(anyEnabled, M + " #5: AlwaysOff keeps stock VAB building renderers enabled");
            Shot("gh-vab-always-off");
            yield return null;

            settings.ImmersiveEditorMode = origMode;
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(2, "KSC settle 2");

            EditorDriver.StartEditor(EditorFacility.VAB);
            yield return WaitScene(GameScenes.EDITOR);
            float t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < 45 && (!ImmersiveEditor.Active || ImmersiveEditor.HoldingLoadingScreen))
                yield return new WaitForSeconds(0.5f);
            Check(ImmersiveEditor.Active, M + ": immersive VAB is active");
            yield return Wait(2, "VAB settle");

            // #9: doubled offset / rotation gizmo in VAB
            Step(M + " #9 gizmos in immersive VAB");
            var el = EditorLogic.fetch;
            var podInfo = PartLoader.getPartInfoByName("mk1pod.v2");
            var pod = UnityEngine.Object.Instantiate(podInfo.partPrefab);
            pod.gameObject.SetActive(true);
            pod.partInfo = podInfo;
            el.ship.Add(pod);
            el.ship.parts[0].transform.position = EditorBounds.Instance.rootPartSpawnPoint;
            yield return Wait(1, "root part");

            var enabledMarkers = Resources.FindObjectsOfTypeAll<Camera>()
                .Where(c => c != null && c.enabled && c.name == "markerCam").ToList();
            L(M + " enabled markerCams in VAB: " + string.Join(", ", enabledMarkers.Select(c => c.name + "@" + c.gameObject.scene.name).ToArray()));
            Check(enabledMarkers.Count == 1, M + " #9: exactly one markerCam enabled in immersive VAB (got " + enabledMarkers.Count + ")");

            // Activate Offset gizmo on the root part
            var gizmoOffset = EditorGizmos.GizmoOffset.Attach(pod.transform, Quaternion.identity, _ => { }, _ => { }, EditorCamera.Instance.cam);
            yield return Wait(1, "offset gizmo");
            Shot("gh-vab-offset-gizmo");
            if (gizmoOffset != null) gizmoOffset.Detach();

            var gizmoRotate = EditorGizmos.GizmoRotate.Attach(pod.transform, pod.transform.position, Quaternion.identity, _ => { }, _ => { }, EditorCamera.Instance.cam);
            yield return Wait(1, "rotate gizmo");
            Shot("gh-vab-rotate-gizmo");
            if (gizmoRotate != null) gizmoRotate.Detach();

            // #5 comment: Hangar Extender camera bounds must not be reverted at stock VAB
            Step(M + " #5 Hangar Extender bounds in stock VAB");
            var eb = EditorBounds.Instance;
            eb.cameraMaxDistance = 250f;
            eb.cameraOffsetBounds = new Bounds(eb.cameraOffsetBounds.center, new Vector3(240f, 240f, 240f));
            for (int i = 0; i < 15; i++) yield return null;
            L(M + " #5 bounds after 15 frames: maxDist=" + eb.cameraMaxDistance + " extents=" + eb.cameraOffsetBounds.extents);
            Check(eb.cameraMaxDistance >= 249f, M + " #5: expanded cameraMaxDistance kept at stock VAB (" + eb.cameraMaxDistance + ")");
            Check(eb.cameraOffsetBounds.extents.x >= 119f, M + " #5: expanded cameraOffsetBounds kept at stock VAB (" + eb.cameraOffsetBounds.extents.x + ")");

            // #6: no 30-second UT log spam
            Step(M + " #6 wait 32 s for UT log spam");
            int utLogs = 0;
            Application.LogCallback utCb = (msg, _, __) =>
            {
                if (msg != null && msg.Contains("[KSPShipyard] immersive: UT ")) utLogs++;
            };
            Application.logMessageReceived += utCb;
            yield return Wait(32, "UT spam check");
            Application.logMessageReceived -= utCb;
            L(M + " #6 UT log count over 32 s: " + utLogs);
            Check(utLogs == 0, M + " #6: zero periodic UT logs over 32 s (got " + utLogs + ")");

            // #7: Kerbal Konstructs bases outside KSC load in immersive VAB/SPH
            var kkSd = AccessTools.TypeByName("KerbalKonstructs.Core.StaticDatabase");
            if (kkSd != null)
            {
                Step(M + " #7 Kerbal Konstructs distant base in immersive VAB");
                var getGroups = AccessTools.Method(kkSd, "GetGroupsForPlanet", new[] { typeof(string) });
                var groups = getGroups?.Invoke(null, new object[] { "Kerbin" }) as Array;
                string kkSite = null;
                object kkGroup = null;
                if (groups != null && PSystemSetup.Instance != null && PSystemSetup.Instance.LaunchSites != null)
                {
                    var groupNameField = AccessTools.Field(groups.GetType().GetElementType(), "Group");
                    var groupLaunchsitesField = AccessTools.Field(groups.GetType().GetElementType(), "launchsites");
                    var lsNameProp = AccessTools.Field(AccessTools.TypeByName("KerbalKonstructs.Core.KKLaunchSite"), "LaunchSiteName");
                    var groupChildField = AccessTools.Field(groups.GetType().GetElementType(), "childInstances");
                    foreach (var g in groups)
                    {
                        var gName = groupNameField?.GetValue(g) as string ?? "";
                        if (gName.IndexOf("KSC", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        var children = groupChildField?.GetValue(g) as IList;
                        if (children == null || children.Count == 0) continue;
                        var lss = groupLaunchsitesField?.GetValue(g) as IList;
                        if (lss == null || lss.Count == 0) continue;
                        foreach (var ls in lss)
                        {
                            var name = lsNameProp?.GetValue(ls) as string;
                            if (string.IsNullOrEmpty(name)) continue;
                            bool inFacs = PSystemSetup.Instance.SpaceCenterFacilities != null &&
                                PSystemSetup.Instance.SpaceCenterFacilities.Any(f => f != null && f.name == name);
                            bool inSites = PSystemSetup.Instance.LaunchSites != null &&
                                PSystemSetup.Instance.LaunchSites.Any(p => p != null && p.name == name);
                            if (inFacs || inSites)
                            {
                                kkSite = name;
                                kkGroup = g;
                                break;
                            }
                        }
                        if (kkSite != null) break;
                    }
                }
                L(M + " #7 picked distant KK launch site: " + (kkSite ?? "none"));
                Check(kkSite != null, M + " #7: found a non-KSC Kerbal Konstructs launch site");
                if (kkSite != null)
                {
                    el.launchSiteName = kkSite;
                    t0 = Time.realtimeSinceStartup;
                    while (Time.realtimeSinceStartup - t0 < 25 && (ImmersiveEditor.SiteName != kkSite || ImmersiveEditor.HoldingLoadingScreen))
                        yield return new WaitForSeconds(0.5f);
                    yield return Wait(2, "KK site settle");
                    Check(ImmersiveEditor.SiteName == kkSite, M + " #7: immersive editor switched to KK site '" + kkSite + "' (got '" + ImmersiveEditor.SiteName + "')");

                    var childField = AccessTools.Field(kkGroup.GetType(), "childInstances");
                    var children = childField?.GetValue(kkGroup) as IList;
                    var isActiveField = children != null && children.Count > 0 ? AccessTools.Field(children[0].GetType(), "isActive") : null;
                    var goField = children != null && children.Count > 0 ? AccessTools.Field(children[0].GetType(), "gameObject") : null;
                    int total = children != null ? children.Count : 0;
                    int activeFlag = 0;
                    int activeGo = 0;
                    if (children != null)
                    {
                        foreach (var ch in children)
                        {
                            if (isActiveField != null && (bool)isActiveField.GetValue(ch)) activeFlag++;
                            var go = goField?.GetValue(ch) as GameObject;
                            if (go != null && go.activeInHierarchy) activeGo++;
                        }
                    }
                    L(M + " #7 KK group statics at '" + kkSite + "': total=" + total + " isActive=" + activeFlag + " activeInHierarchy=" + activeGo);
                    Check(total > 0 && activeGo > 0, M + " #7: KK statics active at distant base '" + kkSite + "' (" + activeGo + "/" + total + ")");
                    Shot("gh-kk-distant-base");
                    yield return null;
                }
            }

            // ---- Part 2: Hosted Editor (#8 Action Groups + FAR log spam) ----
            Step(M + " launch yardCraft to LaunchPad for #8 (Action Groups + FAR)");
            var manifest = new VesselCrewManifest();
            FlightDriver.StartWithNewLaunch(yardCraft, HighLogic.CurrentGame.flagURL, "LaunchPad", manifest);
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
            yield return Wait(3, "flight settle");

            var flightAG = EditorActionGroups.Instance;
            L(M + " #8 flight EditorActionGroups.Instance = " + (flightAG != null ? flightAG.GetInstanceID().ToString() : "null"));
            var port = FlightGlobals.ActiveVessel.FindPartModulesImplementing<ModuleShipyardPort>().FirstOrDefault();
            Check(port != null, M + " #8: yard vessel has a build port");

            int farUpdates = 0;
            int farNres = 0;
            Application.LogCallback farCb = (msg, stack, type) =>
            {
                if (msg != null && msg.Contains("[FAR") && msg.Contains("Updating ")) farUpdates++;
                if (type == LogType.Exception && ((msg != null && msg.Contains("NullReferenceException")) || (stack != null && stack.Contains("GeometryPartModule"))))
                    if (stack != null && stack.Contains("GeometryPartModule")) farNres++;
            };
            Application.logMessageReceived += farCb;

            Step(M + " #8 open hosted editor on build port");
            bool opened = EditorHost.Open(port, null);
            Check(opened, M + " #8: hosted editor opens");
            t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < 20 && (!EditorHost.Hosting || EditorLogic.fetch == null || EditorLogic.fetch.ship == null || EditorLogic.fetch.ship.parts.Count == 0))
                yield return new WaitForSeconds(0.5f);
            yield return Wait(6, "FAR voxel settle");
            Application.logMessageReceived -= farCb;

            var farGeoType = AccessTools.TypeByName("FerramAerospaceResearch.FARPartGeometry.GeometryPartModule");
            L(M + " #8 FAR installed=" + (farGeoType != null) + " UpdatingLogs=" + farUpdates + " GeometryNREs=" + farNres);
            if (farGeoType != null)
            {
                Check(farNres == 0, M + " #8 FAR: zero GeometryPartModule NREs in hosted editor (got " + farNres + ")");
                Check(farUpdates <= 4, M + " #8 FAR: no Updating log spam in hosted editor (got " + farUpdates + " over 6 s)");
                var readyProp = AccessTools.Property(farGeoType, "Ready");
                int notReady = 0;
                foreach (var p in EditorLogic.SortedShipList)
                    foreach (var pm in p.Modules)
                        if (pm != null && farGeoType.IsInstanceOfType(pm) && !(bool)readyProp.GetValue(pm, null)) notReady++;
                L(M + " #8 FAR GeometryPartModule not-ready count: " + notReady);
                Check(notReady == 0, M + " #8 FAR: every design part GeometryPartModule is Ready (notReady=" + notReady + ")");
            }

            // #8 Action Groups in hosted editor (real SelectPanelActions / SelectPanelParts + vanilla app windows)
            Step(M + " #8 open Action Groups panel in hosted editor");
            var agEd = EditorActionGroups.Instance;
            Check(agEd != null && agEd != flightAG, M + " #8: hosted editor has its own EditorActionGroups instance");
            EditorLogic.fetch.SelectPanelActions();
            yield return Wait(1, "AG open");
            Check(agEd.interfaceActive, M + " #8: Action Groups interface activated");
            Shot("gh-hosted-ag-open");

            Step(M + " #8 switch back to Parts panel and open vanilla app windows");
            EditorLogic.fetch.SelectPanelParts();
            yield return Wait(1, "back to Parts");
            Check(!agEd.interfaceActive, M + " #8: Action Groups interface deactivated on return to Parts");
            Check(!InputLockManager.lockStack.ContainsKey("EditorActionGroups_CameraLock"), M + " #8: EditorActionGroups_CameraLock cleared on return to Parts");
            Check(!InputLockManager.IsLocked(ControlTypes.GUI), M + " #8: ControlTypes.GUI not locked in hosted editor after closing Action Groups");

            // Test that vanilla app windows actually open in the hosted editor after using Action Groups
            var appIsLiveProp = AccessTools.Property(typeof(UIApp), "appIsLive");
            var engRep = EngineersReport.Instance;
            if (engRep != null && engRep.appLauncherButton != null)
            {
                engRep.appLauncherButton.SetTrue(true);
                yield return Wait(1, "EngineersReport open");
                Check(appIsLiveProp != null && (bool)appIsLiveProp.GetValue(engRep, null), M + " #8: EngineersReport vanilla app window opens after Action Groups");
                Shot("gh-hosted-engrep-after-ag");
                yield return null;
                engRep.appLauncherButton.SetFalse(true);
                yield return Wait(0.5f, "EngineersReport close");
            }

            Step(M + " #8 re-open Action Groups and close hosted editor while it is open");
            EditorLogic.fetch.SelectPanelActions();
            yield return Wait(1, "AG open 2");
            Check(agEd.interfaceActive, M + " #8: Action Groups re-activated before close");

            EditorHost.Close("ghissues");
            t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < 20 && EditorHost.Hosting) yield return new WaitForSeconds(0.5f);
            yield return Wait(2, "flight after close");

            Check(EditorActionGroups.Instance == flightAG, M + " #8: flight EditorActionGroups.Instance restored after close");
            Check(!InputLockManager.lockStack.ContainsKey("EditorActionGroups_CameraLock"), M + " #8: EditorActionGroups_CameraLock cleared in flight after close");
            Check(!InputLockManager.lockStack.ContainsKey("ActionGroupPanelOpen"), M + " #8: ActionGroupPanelOpen cleared in flight after close");
            Check(!InputLockManager.IsLocked(ControlTypes.GUI), M + " #8: ControlTypes.GUI not locked in flight (vanilla app windows work)");

            // Test that vanilla app windows actually open in flight after closing hosted editor with Action Groups open
            var resApp = ResourceDisplay.Instance;
            if (resApp != null && resApp.appLauncherButton != null)
            {
                resApp.appLauncherButton.SetTrue(true);
                yield return Wait(1, "ResourceDisplay open in flight");
                Check(appIsLiveProp != null && (bool)appIsLiveProp.GetValue(resApp, null), M + " #8: ResourceDisplay vanilla app window opens in flight after hosted Action Groups");
                Shot("gh-flight-resapp-after-ag");
                yield return null;
                resApp.appLauncherButton.SetFalse(true);
            }
            var dvApp = DeltaVApp.Instance;
            if (dvApp != null && dvApp.appLauncherButton != null)
            {
                dvApp.appLauncherButton.SetTrue(true);
                yield return Wait(1, "DeltaVApp open in flight");
                Check(appIsLiveProp != null && (bool)appIsLiveProp.GetValue(dvApp, null), M + " #8: DeltaVApp vanilla app window opens in flight after hosted Action Groups");
                dvApp.appLauncherButton.SetFalse(true);
            }
            L(M + " all checks finished");
            L("done");
        }
    }
}
