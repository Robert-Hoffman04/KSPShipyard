using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>
    /// Keeps visual mods' resources alive while the design view shows copies made from them (PLAN §6.2 steps 4 and 6).
    ///
    /// ParallaxContinued disposes the current body's terrain textures as soon as FlightGlobals.currentMainBody changes,
    /// which happens when flight is left for the design view; the copied Parallax terrain quads would then render black.
    /// While a construction context is active, ParallaxTerrainBody.Unload is deferred. Leaving the design view for flight
    /// keeps them loaded (Parallax reuses or unloads them itself there); leaving for any other scene runs the deferred unload.
    /// Every patch here is optional: if the mod or the method isn't there, nothing is patched.
    /// </summary>
    internal static class ModCompat
    {
        private static readonly List<object> deferredParallaxUnloads = new List<object>();
        private static MethodInfo parallaxUnload;
        private static bool running;
        public static bool ParallaxPatched { get; private set; }

        public static void Apply(Harmony harmony)
        {
            try
            {
                var t = AccessTools.TypeByName("Parallax.ParallaxTerrainBody");
                parallaxUnload = t != null ? AccessTools.Method(t, "Unload") : null;
                if (parallaxUnload != null)
                {
                    harmony.Patch(parallaxUnload, prefix: new HarmonyMethod(typeof(ModCompat), nameof(ParallaxUnloadPrefix)));
                    ParallaxPatched = true;
                    Debug.Log($"[{ShipyardVersion.Name}] mod compat: ParallaxTerrainBody.Unload is deferred while a design view is open");
                }
            }
            catch (Exception e) { Debug.LogWarning($"[{ShipyardVersion.Name}] mod compat: Parallax patch not applied: {e.Message}"); }
        }

        private static bool ParallaxUnloadPrefix(object __instance)
        {
            if (running || ConstructionContext.Current == null) return true;
            if (!deferredParallaxUnloads.Contains(__instance)) deferredParallaxUnloads.Add(__instance);
            Debug.Log($"[{ShipyardVersion.Name}] mod compat: Parallax terrain texture unload deferred (the design view's terrain copies use them)");
            return false;
        }

        /// <summary>Called when the design view closes, with the scene it goes to.</summary>
        public static void DesignViewClosed(GameScenes next)
        {
            if (deferredParallaxUnloads.Count == 0) return;
            if (next == GameScenes.FLIGHT)
            {
                Debug.Log($"[{ShipyardVersion.Name}] mod compat: back to flight; {deferredParallaxUnloads.Count} deferred Parallax unload(s) dropped (Parallax manages them in flight)");
                deferredParallaxUnloads.Clear();
                return;
            }
            running = true;
            try
            {
                foreach (var b in deferredParallaxUnloads)
                {
                    var loaded = AccessTools.Property(b.GetType(), "Loaded")?.GetValue(b, null) as bool?;
                    if (loaded == false) continue;
                    parallaxUnload.Invoke(b, null);
                }
                Debug.Log($"[{ShipyardVersion.Name}] mod compat: ran {deferredParallaxUnloads.Count} deferred Parallax unload(s) (leaving for {next})");
            }
            catch (Exception e) { Debug.LogError($"[{ShipyardVersion.Name}] mod compat: deferred Parallax unload failed: {e}"); }
            finally { running = false; deferredParallaxUnloads.Clear(); }
        }
    }
}
