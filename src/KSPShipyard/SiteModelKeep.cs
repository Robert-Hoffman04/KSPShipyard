using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>
    /// The craft site vessel model (CraftSites.BuildVesselModel) is made of real Parts, so they are in Part.allParts. Stock's
    /// New (on_newShip) destroys every Part in Part.allParts and its craft load (on_shipLoaded) every one not in the ship, which
    /// deleted the site model. Those two FSM events are wrapped so the site parts are out of Part.allParts only while stock
    /// runs them, and put back after: stock never sees them, and everything else that reads Part.allParts is unchanged.
    /// (Removing them from Part.allParts for good would not hold: Part.OnEnable re-adds a part every time it is enabled.)
    /// </summary>
    [HarmonyPatch(typeof(EditorLogic), "SetupFSM")]
    internal static class SiteModelKeep
    {
        private static void Postfix(EditorLogic __instance)
        {
            Wrap(Traverse.Create(__instance).Field("on_newShip").GetValue<KFSMEvent>());
            Wrap(Traverse.Create(__instance).Field("on_shipLoaded").GetValue<KFSMEvent>());
        }

        private static void Wrap(KFSMEvent ev)
        {
            if (ev == null || ev.OnEvent == null) return;
            var inner = ev.OnEvent;
            ev.OnEvent = () =>
            {
                var hidden = new List<Part>();
                foreach (var p in CraftSites.modelParts) if (p != null && Part.allParts.Remove(p)) hidden.Add(p);
                try { inner(); }
                finally { foreach (var p in hidden) if (p != null) Part.allParts.AddUnique(p); }
                if (hidden.Count > 0) ImmersiveEditor.Log($"{ev.name}: {hidden.Count} craft site part(s) kept out of stock's part clean-up");
            };
        }
    }

    /// <summary>Logs a craft site part destroyed by anything but ClearVesselModel / a rebuild (should never happen).</summary>
    internal class SiteModelGuard : MonoBehaviour
    {
        internal static bool Clearing;
        private void OnDestroy()
        {
            if (!Clearing) ImmersiveEditor.Log($"SITE PART DESTROYED unexpectedly: {name} id {GetInstanceID()}");
        }
    }
}
