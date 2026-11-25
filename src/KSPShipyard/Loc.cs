using KSP.Localization;

namespace KSPShipyard
{
    /// <summary>
    /// Every player-facing string goes through KSP's Localizer (keys in GameData/KSPShipyard/Localization/en-us.cfg).
    /// </summary>
    internal static class Loc
    {
        public static string T(string key) => Localizer.Format(key);
        public static string T(string key, params object[] args) => Localizer.Format(key, args);
    }
}
