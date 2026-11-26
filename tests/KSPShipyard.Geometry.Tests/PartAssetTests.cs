using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace KSPShipyard.Geometry.Tests
{
    /// <summary>The markers are the stock work lamps patched by ModuleManager: the mod ships no models or textures and
    /// names no asset path, so the parts render with whatever the game has (stock, or ReStock's restyled lamps).</summary>
    public class PartAssetTests
    {
        static string Repo()
        {
            var d = new DirectoryInfo(System.AppContext.BaseDirectory);
            while (d != null && !Directory.Exists(Path.Combine(d.FullName, "GameData/KSPShipyard"))) d = d.Parent;
            return d.FullName;
        }

        static readonly Regex Key = new Regex(@"^\s*[%@]?(model|texture|mesh)\s*=\s*(\S+)", RegexOptions.Multiline | RegexOptions.IgnoreCase);

        [Fact]
        public void TheModShipsNoModelsOrTexturesAndNamesNoAssetPaths()
        {
            string gd = Path.Combine(Repo(), "GameData/KSPShipyard");
            var assets = Directory.GetFiles(gd, "*", SearchOption.AllDirectories)
                .Where(f => new[] { ".mu", ".dds", ".png", ".tga", ".mbm" }.Contains(Path.GetExtension(f).ToLowerInvariant())).ToList();
            Assert.True(assets.Count == 0, "asset files in the mod: " + string.Join("; ", assets));
            var bad = Directory.GetFiles(gd, "*.cfg", SearchOption.AllDirectories)
                .SelectMany(f => Key.Matches(File.ReadAllText(f)).Cast<Match>().Select(m => Path.GetFileName(f) + ": " + m.Value.Trim())).ToList();
            Assert.True(bad.Count == 0, "asset paths in configs: " + string.Join("; ", bad));
        }

        [Fact]
        public void BothWorkLampsArePatchedAndTheOldNamesAreClonedFromTheStand()
        {
            string cfg = File.ReadAllText(Path.Combine(Repo(), "GameData/KSPShipyard/Parts/Marker/WorkLampMarkers.cfg"));
            Assert.Contains("@PART[groundLight1|groundLight2]", cfg);
            foreach (var old in new[] { "KSPShipyard_Marker", "KSPShipyard_GroundMarker", "KSPShipyard_OrbitalMarker" })
                Assert.Matches(@"\+PART\[groundLight2\][^\n]*:FOR\[KSPShipyard\]\s*\{\s*@name = " + old + @"\s", cfg);
        }
    }
}
