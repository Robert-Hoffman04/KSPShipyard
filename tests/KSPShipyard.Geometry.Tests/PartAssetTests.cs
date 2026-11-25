using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace KSPShipyard.Geometry.Tests
{
    /// <summary>The parts must not depend on any file outside GameData/KSPShipyard (stock Squad assets can be removed by
    /// visual mods such as ReStock, which makes the part fail to compile).</summary>
    public class PartAssetTests
    {
        static string Repo()
        {
            var d = new DirectoryInfo(System.AppContext.BaseDirectory);
            while (d != null && !Directory.Exists(Path.Combine(d.FullName, "GameData/KSPShipyard"))) d = d.Parent;
            return d.FullName;
        }

        static readonly Regex Key = new Regex(@"^\s*(model|texture|mesh|normal|emissive|specular|diffuse|bump)\s*=\s*(\S+)", RegexOptions.Multiline | RegexOptions.IgnoreCase);

        static System.Collections.Generic.IEnumerable<string> PartConfigs() =>
            Directory.GetFiles(Path.Combine(Repo(), "GameData/KSPShipyard"), "*.cfg", SearchOption.AllDirectories)
                .Where(f => Regex.IsMatch(File.ReadAllText(f), @"^\s*[+@]?PART\b", RegexOptions.Multiline));

        [Fact]
        public void PartConfigsReferenceOnlyFilesInsideKSPShipyard()
        {
            var bad = new System.Collections.Generic.List<string>();
            var configs = PartConfigs().ToList();
            Assert.NotEmpty(configs);
            foreach (var f in configs)
                foreach (Match m in Key.Matches(File.ReadAllText(f)))
                {
                    string path = m.Groups[2].Value.Replace('\\', '/');
                    if (!path.StartsWith("KSPShipyard/")) bad.Add(Path.GetFileName(f) + ": " + m.Groups[1].Value + " = " + path);
                }
            Assert.True(bad.Count == 0, "paths outside KSPShipyard/: " + string.Join("; ", bad));
        }

        [Fact]
        public void ModelFilesExistAndTheirTexturesAreCopiedNextToThem()
        {
            var problems = new System.Collections.Generic.List<string>();
            string gd = Path.Combine(Repo(), "GameData");
            foreach (var f in PartConfigs())
                foreach (Match m in Key.Matches(File.ReadAllText(f)))
                {
                    string path = m.Groups[2].Value;
                    if (!m.Groups[1].Value.Equals("model", System.StringComparison.OrdinalIgnoreCase)) continue;
                    string mu = Path.Combine(gd, path + ".mu");
                    if (!File.Exists(mu)) { problems.Add("missing model " + path); continue; }
                    // Texture names are stored in the .mu as strings (name.png etc.); KSP finds them by name in the GameDatabase.
                    var text = System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(mu));
                    foreach (Match t in Regex.Matches(text, @"[A-Za-z0-9_\-]+\.(png|dds|tga|jpg|mbm)"))
                    {
                        string stem = Path.GetFileNameWithoutExtension(t.Value);
                        bool found = Directory.GetFiles(Path.Combine(gd, "KSPShipyard"), stem + ".*", SearchOption.AllDirectories)
                            .Any(x => new[] { ".png", ".dds", ".tga", ".jpg", ".mbm" }.Contains(Path.GetExtension(x).ToLowerInvariant()));
                        if (!found) problems.Add(path + ".mu uses texture " + t.Value + " that is not in GameData/KSPShipyard");
                    }
                }
            Assert.True(problems.Count == 0, string.Join("; ", problems));
        }
    }
}
