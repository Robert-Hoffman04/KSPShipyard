using System;
using System.Collections;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

// PLAN §18 test setup only: flag file "shipyard-dev-nr" holds "fly|saveFolder|vesselName" (load the save's persistent and
// fly that vessel) or "launch|saveFolder|VAB/craft.craft" (launch the craft at the LaunchPad). The test itself is real input.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        static string NrSpec() { var f = Path.Combine(KSPUtil.ApplicationRootPath, "shipyard-dev-nr"); return File.Exists(f) ? File.ReadAllText(f).Trim() : null; }

        IEnumerator NearRefitSetup(string spec)
        {
            var a = spec.Split('|');
            Step("NR load " + a[1]);
            yield return new WaitForSeconds(5);
            HighLogic.SaveFolder = a[1];
            var game = GamePersistence.LoadGame("persistent", a[1], true, false);
            if (game == null) throw new Exception("could not load " + a[1]);
            HighLogic.CurrentGame = game;
            if (a[0] == "launch")
            {
                string path = Path.Combine(KSPUtil.ApplicationRootPath, "saves", a[1], "Ships", a[2]);
                var crew = KSP.UI.CrewAssignmentDialog.Instance == null ? VesselCrewManifest.FromConfigNode(ConfigNode.Load(path)) : null;
                GamePersistence.SaveGame(game, "persistent", a[1], SaveMode.OVERWRITE);
                FlightDriver.StartWithNewLaunch(path, "", "LaunchPad", crew ?? new VesselCrewManifest());
            }
            else
            {
                int idx = game.flightState.protoVessels.FindIndex(v => v.vesselName == a[2]);
                if (idx < 0) throw new Exception("no vessel " + a[2]);
                FlightDriver.StartAndFocusVessel(game, idx);
            }
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
            L("NR in flight: " + FlightGlobals.ActiveVessel.vesselName + " " + FlightGlobals.ActiveVessel.situation);
        }
    }
}
