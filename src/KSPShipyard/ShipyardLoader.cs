using HarmonyLib;
using UnityEngine;

namespace KSPShipyard
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class ShipyardLoader : MonoBehaviour
    {
        public const string HarmonyId = "KSPShipyard";
        private static bool loaded;

        private void Awake()
        {
            if (loaded)
                return;
            loaded = true;
            var version = typeof(ShipyardLoader).Assembly.GetName().Version;
            Debug.Log($"[{Geometry.ShipyardVersion.Name}] loaded v{version}");
            new Harmony(HarmonyId).PatchAll(typeof(ShipyardLoader).Assembly);
        }
    }
}
