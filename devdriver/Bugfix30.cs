using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KSPShipyard;
using UnityEngine;

// Bug-fix pass 30 (0.1.29), run on a copy of a real save (flag file "shipyard-dev-bf30" in the KSP root holding
// "saveFolder|saveName"): "Refit docked ship" on a port whose other side holds a grappled asteroid must not leave the
// refit stuck ("The design view is already open" on the next click).
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        static string Bf30Spec() { var f = Path.Combine(KSPUtil.ApplicationRootPath, "shipyard-dev-bf30"); return File.Exists(f) ? File.ReadAllText(f).Trim() : null; }

        IEnumerator Bugfix30(string spec)
        {
            const string M = "BF30";
            var a = spec.Split('|');
            Step(M + " load " + a[0] + "/" + a[1]);
            yield return new WaitForSeconds(5);
            HighLogic.SaveFolder = a[0];
            var game = GamePersistence.LoadGame(a[1], a[0], true, false);
            if (game == null) throw new Exception("could not load " + a[0] + "/" + a[1]);
            HighLogic.CurrentGame = game;
            FlightDriver.StartAndFocusVessel(game, game.flightState.activeVesselIdx);
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
            yield return Wait(10, "settle");
            var v = FlightGlobals.ActiveVessel;
            L(M + " vessel '" + v.vesselName + "' " + v.parts.Count + " parts");
            var port = v.rootPart.FindModuleImplementing<ModuleShipyardPort>();
            if (port == null) throw new Exception("root part is not a shipyard port");
            var other = RefitState.FindOther(port);
            L(M + " FindOther: " + (other == null ? "null" : other.partInfo.name + " " + other.persistentId) + ", node state " + port.DockingNode?.state);
            // Which part breaks a ShipConstruct.SaveShip in flight (diagnostic only).
            if (other != null)
                foreach (var p in RefitState.DockedParts(port, other))
                {
                    var saved = p.craftID;
                    try { var sc = new ShipConstruct(EditorFacility.VAB) { shipName = "t", shipDescription = "" }; sc.Parts.Add(p); sc.SaveShip(); }
                    catch (Exception e) { L(M + " SaveShip of " + p.partInfo.name + " throws " + e.GetType().Name + ": srfAttachNode " + (p.srfAttachNode == null ? "null" : "ok") + ", nullAttachNodes " + p.attachNodes.Count(n => n == null) + ", nullModules " + p.Modules.Cast<PartModule>().Count(m => m == null) + ", partPrefab " + (p.partInfo.partPrefab == null ? "null" : "ok") + ", children null partInfo " + p.children.Count(c => c.partInfo == null) + "\n" + e); }
                    finally { p.craftID = saved; }
                }
            yield return FocusKsp();
            FlightCamera.fetch.SetTargetPart(port.part);
            Cam(20, 0.3f, 1.2f);
            yield return Wait(3, "camera");
            var crew0 = v.GetVesselCrew().Count;
            int hidden0 = v.parts.Sum(p => p.GetComponentsInChildren<Renderer>(true).Count(r => !r.enabled));
            // Since PLAN §14's asteroid support: the refit opens, the asteroid frozen and drawn in the design view.
            Step(M + " click");
            var got = new List<string>();
            yield return PawButton(WorldToScreen, port.part, t => t.StartsWith("Refit docked ship"), M + " refit", got);
            if (got.Count == 0) { L(M + " entry not clicked; calling directly"); port.RefitDockedShip(); }
            float t0 = Time.realtimeSinceStartup;
            while ((!EditorHost.Ready || DesignSession.Instance == null) && Time.realtimeSinceStartup - t0 < 90) yield return new WaitForSecondsRealtime(0.5f);
            yield return Wait(4, "editor settle");
            var st = DesignSession.Instance?.Refit;
            var rock = EditorHost.Hosting && EditorLogic.fetch != null ? EditorLogic.fetch.ship.parts.FirstOrDefault(p => p.FindModuleImplementing<ModuleAsteroid>() != null || p.partInfo.name == "PotatoRoid") : null;
            int rends = rock != null ? rock.GetComponentsInChildren<Renderer>(true).Count(r => r.enabled && r.gameObject.activeInHierarchy) : 0;
            float size = rock != null && rends > 0 ? rock.GetComponentsInChildren<Renderer>(true).Where(r => r.enabled).Max(r => r.bounds.size.magnitude) : 0;
            L(M + ": hosting " + EditorHost.Hosting + ", refit " + (st != null) + ", design parts " + (EditorLogic.fetch != null ? EditorLogic.fetch.ship.parts.Count : 0) + ", rock " + (rock != null) + " renderers " + rends + " size " + size.ToString("F1") + ", frozen " + (st != null && rock != null && st.IsFrozen(rock)) + " (" + (st?.Frozen.Count ?? 0) + ")");
            Check(st != null && rock != null && rends > 0 && size > 10 && st.IsFrozen(rock), M + ": the refit opens with the asteroid drawn and frozen");
            var vabC = EditorCamera.Instance != null ? EditorCamera.Instance.GetComponent<VABCamera>() : null;
            float maxD = vabC != null ? vabC.maxDistance : 0, bMax = EditorBounds.Instance != null ? EditorBounds.Instance.cameraMaxDistance : 0;
            L(M + ": camera max distance " + maxD.ToString("F0") + " m, bounds " + bMax.ToString("F0") + " m, rock size " + size.ToString("F0") + " m");
            Check(maxD > size && bMax > size, M + ": the editor camera can get outside the asteroid (max distance above its size)");
            if (vabC != null && rock != null)
            {
                // Pull the camera out past the rock so the shot shows the whole design.
                vabC.scrollHeight = EditorHost.Frame.InverseTransformPoint(rock.transform.position).y;
                HarmonyLib.AccessTools.Field(typeof(VABCamera), "distance").SetValue(vabC, Mathf.Min(maxD, size * 1.5f));
                yield return Wait(2, "camera out");
                L(M + ": camera at " + (EditorLogic.fetch.editorCamera.transform.position - rock.transform.position).magnitude.ToString("F0") + " m from the rock");
            }
            Shot("bf30-design");
            yield return Wait(2, "shot");
            if (EditorHost.Hosting) { EditorHost.Close(M + " close", RefitState.AfterExit); t0 = Time.realtimeSinceStartup; while (EditorHost.Hosting && Time.realtimeSinceStartup - t0 < 60) yield return null; }
            yield return Wait(5, "closed");
            Check(RefitState.Current == null && !EditorHost.Hosting, M + ": closing without Begin leaves no refit state");
            Shot("bf30-after");
            yield return Wait(2, "shot");
        }
    }
}
