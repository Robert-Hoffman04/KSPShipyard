using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace KSPShipyard.Geometry.Tests
{
    /// <summary>M8: every localisation key used by the plugin and the part configs is defined in en-us.cfg.</summary>
    public class LocalizationTests
    {
        private static string Repo()
        {
            var d = new DirectoryInfo(System.AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "KSPShipyard.sln"))) d = d.Parent;
            Assert.NotNull(d);
            return d!.FullName;
        }

        [Fact]
        public void EveryUsedKeyIsDefined()
        {
            string repo = Repo();
            string loc = File.ReadAllText(Path.Combine(repo, "GameData/KSPShipyard/Localization/en-us.cfg"));
            var defined = Regex.Matches(loc, @"^\s*(#KSPShipyard_\w+)\s*=", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToHashSet();
            var files = Directory.GetFiles(Path.Combine(repo, "src/KSPShipyard"), "*.cs")
                .Concat(Directory.GetFiles(Path.Combine(repo, "GameData/KSPShipyard"), "*.cfg", SearchOption.AllDirectories));
            var used = files.SelectMany(f => Regex.Matches(File.ReadAllText(f), @"#KSPShipyard_\w+").Select(m => (f, k: m.Value)))
                .Where(u => !u.f.EndsWith("en-us.cfg")).ToList();
            Assert.NotEmpty(used);
            var missing = used.Where(u => !defined.Contains(u.k)).Select(u => Path.GetFileName(u.f) + ": " + u.k).Distinct().ToList();
            Assert.True(missing.Count == 0, "undefined keys: " + string.Join(", ", missing));
        }

        /// <summary>A contributed translation may leave keys out (KSP shows the English), but has no unknown keys and the same
        /// placeholders as the English text.</summary>
        [Fact]
        public void TranslationsMatchEnglish()
        {
            string dir = Path.Combine(Repo(), "GameData/KSPShipyard/Localization");
            System.Collections.Generic.Dictionary<string, string> Keys(string f) =>
                Regex.Matches(File.ReadAllText(f), @"^\s*(#KSPShipyard_\w+)\s*=(.*)$", RegexOptions.Multiline).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
            string Args(string v) => string.Join(",", Regex.Matches(v, @"<<[^>]*?(\d+)[^>]*>>").Select(m => m.Groups[1].Value).Distinct().OrderBy(x => x));
            var en = Keys(Path.Combine(dir, "en-us.cfg"));
            foreach (var f in Directory.GetFiles(dir, "*.cfg").Where(f => !f.EndsWith("en-us.cfg")))
                foreach (var kv in Keys(f))
                {
                    Assert.True(en.ContainsKey(kv.Key), Path.GetFileName(f) + ": unknown key " + kv.Key);
                    Assert.True(Args(kv.Value) == Args(en[kv.Key]), Path.GetFileName(f) + ": placeholders differ in " + kv.Key);
                }
        }

        [Fact]
        public void NoDuplicateKeys()
        {
            string loc = File.ReadAllText(Path.Combine(Repo(), "GameData/KSPShipyard/Localization/en-us.cfg"));
            var dup = Regex.Matches(loc, @"^\s*(#KSPShipyard_\w+)\s*=", RegexOptions.Multiline).GroupBy(m => m.Groups[1].Value).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            Assert.True(dup.Count == 0, "duplicate keys: " + string.Join(", ", dup));
        }
    }
}
