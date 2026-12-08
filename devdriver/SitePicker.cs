using System.Collections;
using System.IO;
using System.Linq;
using System.Text;
using KSP.UI;
using KSPShipyard;
using UnityEngine;
using UnityEngine.UI;

// Flag "shipyard-dev-sp": the stock launch-site selector's size. A copy of saves/ManualTest (never the original) gets extra
// copies of the Kerbin Ship Yard site with long names, so the list is long. In the immersive VAB the selector's UI hierarchy
// is dumped (sizes, anchors, image types, layout and scroll components), then it is opened with the real mouse, scrolled with
// the real wheel, a site picked with a real click and closed by moving the mouse away; screenshots.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        const string SpSave = "shipyard-dev-sp";

        static string SpPath(Transform t, Transform root) { var s = t.name; while (t != root && t.parent != null) { t = t.parent; s = t.name + "/" + s; } return s; }

        static void SpDump(Transform t, Transform root, Transform grid, StringBuilder sb, int depth)
        {
            var rt = t as RectTransform;
            sb.Append(new string(' ', depth * 2)).Append(t.name).Append(t.gameObject.activeSelf ? "" : " (inactive)");
            if (rt != null) sb.Append(" aMin " + rt.anchorMin + " aMax " + rt.anchorMax + " pivot " + rt.pivot + " size " + rt.sizeDelta + " pos " + rt.anchoredPosition + " rect " + rt.rect.size + " scale " + rt.localScale);
            foreach (var c in t.GetComponents<Component>())
            {
                if (c == null || c is Transform) continue;
                sb.Append(" | " + c.GetType().Name);
                if (c is Image im) sb.Append("(" + im.type + " sprite " + (im.sprite != null ? im.sprite.name + " border " + im.sprite.border + " rect " + im.sprite.rect.size : "none") + " fillCenter " + im.fillCenter + ")");
                else if (c is LayoutElement le) sb.Append("(min " + le.minWidth + "x" + le.minHeight + " pref " + le.preferredWidth + "x" + le.preferredHeight + " flex " + le.flexibleWidth + "x" + le.flexibleHeight + " ignore " + le.ignoreLayout + ")");
                else if (c is ContentSizeFitter f) sb.Append("(h " + f.horizontalFit + " v " + f.verticalFit + ")");
                else if (c is ScrollRect sr) sb.Append("(content " + (sr.content ? sr.content.name : "-") + " viewport " + (sr.viewport ? sr.viewport.name : "-") + " h " + sr.horizontal + " v " + sr.vertical + " vbar " + (sr.verticalScrollbar ? sr.verticalScrollbar.name : "-") + " sens " + sr.scrollSensitivity + ")");
                else if (c is GridLayoutGroup g) sb.Append("(cell " + g.cellSize + " spacing " + g.spacing + " constraint " + g.constraint + " " + g.constraintCount + " pad " + g.padding + ")");
                else if (c is HorizontalOrVerticalLayoutGroup lg) sb.Append("(spacing " + lg.spacing + " pad " + lg.padding + " ctrl " + lg.childControlWidth + "/" + lg.childControlHeight + " expand " + lg.childForceExpandWidth + "/" + lg.childForceExpandHeight + ")");
                else if (c is TMPro.TextMeshProUGUI tx) sb.Append("('" + tx.text + "' size " + tx.fontSize + " auto " + tx.enableAutoSizing + " wrap " + tx.enableWordWrapping + " overflow " + tx.overflowMode + ")");
            }
            sb.Append("\n");
            for (int i = 0; i < t.childCount; i++)
            {
                if (t == grid && i >= 2) { sb.Append(new string(' ', depth * 2 + 2) + "... " + (t.childCount - 2) + " more items\n"); break; }
                SpDump(t.GetChild(i), root, grid, sb, depth + 1);
            }
        }

        static UnityEngine.Rect SpScreenRect(RectTransform rt)
        {
            var canvas = rt.GetComponentInParent<Canvas>();
            var cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            var w = new Vector3[4]; rt.GetWorldCorners(w);
            Vector2 a = RectTransformUtility.WorldToScreenPoint(cam, w[0]), b = RectTransformUtility.WorldToScreenPoint(cam, w[2]);
            return UnityEngine.Rect.MinMaxRect(a.x, a.y, b.x, b.y);
        }

        /// <summary>Copies the ship yard's VESSEL node n times with new ids and long names.</summary>
        static void SpAddSites(string sfs, int n)
        {
            var root = ConfigNode.Load(sfs);
            var fs = root.GetNode("GAME").GetNode("FLIGHTSTATE");
            var src = fs.GetNodes("VESSEL").First(v => v.GetValue("name").StartsWith("Kerbin Ship Yard"));
            var names = new[] { "Mun Orbital Construction Yard - Extended Name", "Duna Surface Assembly Complex Number Two", "Eve High Orbit Refit Station Bravo",
                "Laythe Island Shipyard and Drydock Facility", "Kerbin Equatorial Heavy Lift Yard", "Minmus Flats Fuel Depot and Builder", "Ike Station" };
            for (int i = 0; i < n; i++)
            {
                var v = src.CreateCopy();
                v.SetValue("pid", System.Guid.NewGuid().ToString("N"));
                v.SetValue("persistentId", (3000000000u + (uint)i * 1000).ToString());
                v.SetValue("name", names[i % names.Length]);
                int k = 0;
                foreach (var p in v.GetNodes("PART")) p.SetValue("persistentId", (3000000000u + (uint)i * 1000 + (uint)(++k)).ToString());
                fs.AddNode(v);
            }
            root.Save(sfs);
        }

        IEnumerator SitePicker()
        {
            const string M = "SP";
            yield return new WaitForSeconds(5);
            string root = KSPUtil.ApplicationRootPath, src = Path.Combine(root, "saves/ManualTest"), dst = Path.Combine(root, "saves/" + SpSave);
            if (Directory.Exists(dst)) Directory.Delete(dst, true);
            foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories)) { var d = Path.Combine(dst, f.Substring(src.Length + 1)); Directory.CreateDirectory(Path.GetDirectoryName(d)); File.Copy(f, d); }
            SpAddSites(Path.Combine(dst, "persistent.sfs"), 7);
            var g = GamePersistence.LoadGame("persistent", SpSave, true, false);
            HighLogic.SaveFolder = SpSave;
            HighLogic.CurrentGame = g;
            var ctbType = System.AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("ClickThroughFix.CTB")).FirstOrDefault(t => t != null);
            if (ctbType != null)
            {
                var node = typeof(GameParameters).GetMethods().First(m => m.Name == "CustomParams" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0).MakeGenericMethod(ctbType).Invoke(g.Parameters, null);
                ctbType.GetField("showPopup").SetValue(node, false);
            }
            g.Start();
            yield return StWaitScene(GameScenes.SPACECENTER, "start");
            if (aiTimedOut) yield break;
            ImmersiveEditor.Enabled = true;
            yield return Wait(3, "ksc");
            yield return OsClick(new Vector2(Screen.width * 1830f / 2560f, Screen.height * (1600f - 1383f) / 1600f), false);
            yield return Wait(2, "intro closed");
            var sites = CraftSites.All();
            L(M + ": craft sites " + sites.Count + ": " + string.Join(", ", sites.Select(s => s.Display + "/" + s.Editor).ToArray()));

            Step(M + " VAB");
            yield return StOpen(Object.FindObjectOfType<VehicleAssemblyBuilding>(), M + " VAB");
            if (aiTimedOut) yield break;
            var c = Resources.FindObjectsOfTypeAll<UILaunchsiteController>().FirstOrDefault(x => x.gameObject.scene.IsValid());
            Check(c != null, M + ": launch-site panel exists");
            if (c == null) yield break;
            var sb = new StringBuilder();
            SpDump(c.transform, c.transform, c.launchsiteGrid, sb, 0);
            L(M + ": controller '" + c.name + "' panel '" + (c.panel ? SpPath(c.panel, c.transform) : "null") + "' grid '" + SpPath(c.launchsiteGrid, c.transform) + "' normal " + c.positionNormal + " hovered " + c.positionHovered + " screen " + Screen.width + "x" + Screen.height + "\n" + sb);

            Step(M + " open");
            yield return StSlideOut(c, M);
            var pr = SpScreenRect(c.panel);
            var lr = SpScreenRect((RectTransform)c.launchsiteGrid.GetComponentInParent<ScrollRect>().transform.parent); var bgr = SpScreenRect((RectTransform)c.launchsiteGrid.GetComponentInParent<ScrollRect>().transform.parent.parent.Find("bg"));
            L(M + ": open list box screen rect " + lr + ", backing " + bgr + ", item widths " + string.Join(",", c.launchsiteGrid.Cast<Transform>().Select(t => ((RectTransform)t).rect.width.ToString("F0")).Distinct().ToArray()));
            Check(lr.xMin >= 0 && lr.yMin >= 0 && bgr.yMax <= Screen.height + 1 && bgr.xMax <= Screen.width, M + ": open list and backing fully on screen");
            L(M + ": open panel screen rect " + pr + " (unity coords, y up)");
            Check(pr.xMin >= 0 && pr.xMax <= Screen.width && pr.yMin >= 0 && pr.yMax <= Screen.height + 1, M + ": open panel fully on screen");
            foreach (Transform it in c.launchsiteGrid) { var tm = it.GetComponentInChildren<TMPro.TextMeshProUGUI>(); if (tm != null) L(M + ": entry text '" + tm.text.Replace("\n", " / ") + "' height " + ((RectTransform)it).rect.height); }
            var vpr = SpScreenRect(c.launchsiteGrid.GetComponentInParent<ScrollRect>().viewport);
            L(M + ": viewport screen rect " + vpr);
            Check(vpr.yMin >= bgr.yMin + 7 && vpr.yMax <= bgr.yMax, M + ": viewport inside the backing's border");
            Shot("sp-open");
            yield return Wait(1, "shot");

            Step(M + " scroll");
            var sr = c.launchsiteGrid.GetComponentInParent<ScrollRect>();
            float before = sr != null ? sr.verticalNormalizedPosition : -1;
            var over = SpScreenRect((RectTransform)c.launchsiteGrid.parent);
            MoveCursor(new Vector2(over.center.x, Mathf.Clamp(over.center.y, pr.yMin + 20, Screen.height - 40)));
            yield return Wait(0.5f, "hover list");
            for (int i = 0; i < 80 && sr != null && sr.verticalNormalizedPosition > 0.5f; i++) { MouseWheel(0x0800, 0, 0, -120, System.UIntPtr.Zero); yield return new WaitForSeconds(0.15f); }
            yield return Wait(1, "scroll settles");
            float after = sr != null ? sr.verticalNormalizedPosition : -1;
            L(M + ": scroll position " + before + " -> " + after + "; content " + c.launchsiteGrid.rect.size + " viewport " + (sr != null && sr.viewport ? sr.viewport.rect.size.ToString() : "-"));
            Check(sr != null && after <= 0.5f && after > 0.3f, M + ": real wheel scrolls the list");
            Check((c.panel.anchoredPosition - c.positionHovered).sqrMagnitude <= 1, M + ": panel stays open while scrolling");
            MoveCursor(new Vector2(over.xMax - 30, Mathf.Clamp(over.center.y, pr.yMin + 20, Screen.height - 40)));
            yield return Wait(0.5f, "cursor off text");
            Shot("sp-scrolled");
            yield return Wait(1, "shot");

            Step(M + " pick");
            var last = sites.LastOrDefault(s => s.Editor == "VAB");
            if (last != null) yield return StPick(M, last.Name, "sp-pick");

            Step(M + " close");
            yield return StSlideOut(c, M + " reopen");
            MoveCursor(new Vector2(Screen.width * 0.5f, Screen.height * 0.4f));
            for (float t = Time.realtimeSinceStartup; (c.panel.anchoredPosition - c.positionNormal).sqrMagnitude > 1 && Time.realtimeSinceStartup - t < 5;) yield return null;
            Check((c.panel.anchoredPosition - c.positionNormal).sqrMagnitude <= 1, M + ": panel slides closed when the mouse leaves (at " + c.panel.anchoredPosition + ")");
            yield return Wait(0.5f, "closed");
            var bk = c.launchsiteGrid.GetComponentInParent<ScrollRect>();
            var cr = SpScreenRect(bk != null ? (RectTransform)bk.transform : c.panel);
            L(M + ": closed list screen rect " + cr + ", panel " + SpScreenRect(c.panel));
            Check(cr.yMin >= Screen.height - 24, M + ": the closed list is hidden under the top bar (stock: bottom at 1577 of 1600)");
            Shot("sp-closed");
            yield return Wait(1, "shot");

            Step(M + " SPH");
            yield return WdSwitchEditor(M, EditorFacility.SPH);
            yield return Wait(3, "sph");
            var c2 = Resources.FindObjectsOfTypeAll<UILaunchsiteController>().FirstOrDefault(x => x.gameObject.scene.IsValid() && x.gameObject.activeInHierarchy) ?? Resources.FindObjectsOfTypeAll<UILaunchsiteController>().FirstOrDefault(x => x.gameObject.scene.IsValid());
            yield return StSlideOut(c2, M + " SPH");
            foreach (Transform it in c2.launchsiteGrid) { var tm = it.GetComponentInChildren<TMPro.TextMeshProUGUI>(); if (tm != null) L(M + ": SPH entry text '" + tm.text.Replace("\n", " / ") + "'"); }
            Shot("sp-sph-open");
            yield return Wait(1, "shot");
        }
    }
}
