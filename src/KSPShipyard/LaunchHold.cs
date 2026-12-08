using System;
using System.Collections.Generic;
using HarmonyLib;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>
    /// Vessels a stock-pad launch will consume (§17 refit original, §19 brought-in craft) are only taken out of the flight state
    /// while the stock pre-flight checks run (so the launch-site-clear check does not list them), and only recovered once every
    /// check has passed and the launch proceeds (EditorLogic.goForLaunch). If a check fails or is cancelled
    /// (EditorLogic.abortLaunch) or the scene changes first, they are put back untouched.
    /// </summary>
    internal static class LaunchHold
    {
        private static readonly List<ProtoVessel> held = new List<ProtoVessel>();
        private static readonly List<Action> onGo = new List<Action>();

        private static void Log(string s) => Debug.Log($"[{ShipyardVersion.Name}] launch hold: {s}");

        /// <summary>Holds the vessels out of the flight state; onProceed runs (after they are back) once the launch goes ahead.</summary>
        internal static void Hold(IEnumerable<ProtoVessel> vessels, Action onProceed)
        {
            var fs = HighLogic.CurrentGame?.flightState;
            if (fs == null) return;
            foreach (var pv in vessels)
                if (pv != null && fs.protoVessels.Remove(pv)) { held.Add(pv); Log($"holding '{pv.vesselName}' during the pre-flight checks"); }
            if (onProceed != null) onGo.Add(onProceed);
        }

        internal static void Restore(string why)
        {
            var fs = HighLogic.CurrentGame?.flightState;
            if (fs != null)
                foreach (var pv in held)
                    if (!fs.protoVessels.Contains(pv)) { fs.protoVessels.Add(pv); Log($"'{pv.vesselName}' back ({why})"); }
            held.Clear();
        }

        internal static void Abort(string why) { Restore(why); onGo.Clear(); }

        internal static void Proceed()
        {
            if (held.Count == 0 && onGo.Count == 0) return;
            Restore("launch proceeds");
            var go = new List<Action>(onGo);
            onGo.Clear();
            foreach (var a in go) a();
        }
    }

    [HarmonyPatch(typeof(EditorLogic), "goForLaunch")]
    internal static class LaunchHoldGo
    {
        private static void Prefix(System.Collections.ICollection ___missionDialogs)
        {
            if (___missionDialogs != null && ___missionDialogs.Count > 0) return;
            LaunchHold.Proceed();
        }
    }

    [HarmonyPatch(typeof(EditorLogic), "abortLaunch")]
    internal static class LaunchHoldAbort
    {
        private static void Prefix() => LaunchHold.Abort("pre-flight check failed or cancelled");
    }

    [HarmonyPatch(typeof(EditorLogic), nameof(EditorLogic.launchVessel), new[] { typeof(string) })]
    [HarmonyPriority(Priority.First)]
    internal static class LaunchHoldStart
    {
        // A new launch attempt starts clean (an earlier attempt that neither proceeded nor aborted gives its vessels back).
        private static void Prefix() => LaunchHold.Abort("new launch attempt");
    }

    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    internal class LaunchHoldEvents : MonoBehaviour
    {
        private void Awake() { DontDestroyOnLoad(this); GameEvents.onGameSceneLoadRequested.Add(OnScene); }
        private void OnScene(GameScenes s) => LaunchHold.Abort("scene change");
    }
}
