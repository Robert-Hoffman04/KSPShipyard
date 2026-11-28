using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using KSP.UI.Screens;
using KSPShipyard;
using KSPShipyard.Geometry;
using UnityEngine;

// 0.1.15 (BF16): 1) the hosted editor shows every editor toolbar control and launcher button the stock VAB shows, and each
// launcher button opens with a real click as it does in the VAB; 2) the flight build area is hidden while the design view
// is open and back after; 3) a build area with many faces fills every face turned to the camera.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        /// <summary>A launcher button's app, the same in the stock VAB and the hosted editor.</summary>
        static string AppKey(ApplicationLauncherButton b)
        {
            var o = HostedLauncher.Owner(b);
            if (o != null)
            {
                var app = o.GetComponent<UIApp>();
                if (app != null) return app.GetType().Name;
                return o.name.Replace("(Clone)", "");
            }
            foreach (var f in typeof(ApplicationLauncherButton).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public))
                if (typeof(Delegate).IsAssignableFrom(f.FieldType) && f.GetValue(b) is Delegate dd)
                    foreach (var d in dd.GetInvocationList())
                    {
                        var t = d.Method.DeclaringType;
                        while (t != null && t.Name.StartsWith("<")) t = t.DeclaringType;
                        if (t == null || t == typeof(ApplicationLauncherButton)) continue;
                        return t.FullName + "." + f.Name;
                    }
            return HostedLauncher.IconName(b) ?? b.name;
        }

        /// <summary>The editor's top bar (the panel holding Exit, Launch, Save...): its shown controls by name.</summary>
        static List<string> TopBarControls()
        {
            var r = new List<string>();
            var al = ApplicationLauncher.Instance;
            foreach (var sel in FindObjectsOfType<UnityEngine.UI.Selectable>())
            {
                if (!sel.gameObject.activeInHierarchy || !sel.IsInteractable()) continue;
                if (sel.GetComponentInParent<EditorPartIcon>() != null || sel.GetComponentInParent<KSP.UI.Screens.EditorPartList>() != null) continue;
                if (al != null && sel.transform.IsChildOf(al.transform)) continue;
                if (sel.GetComponentInParent<UIPartActionWindow>() != null) continue;
                var par = sel.transform.parent;
                string k = (par != null ? par.name + "/" : "") + sel.name;
                k = k.Replace("(Clone)", "");
                if (!r.Contains(k)) r.Add(k);
            }
            r.Sort();
            return r;
        }

        static Dictionary<string, ApplicationLauncherButton> LauncherApps()
        {
            var d = new Dictionary<string, ApplicationLauncherButton>();
            // The launcher's shown lists (stock and mod), scrolled out of view or not.
            var shown = new List<ApplicationLauncherButton>();
            foreach (var f in new[] { "appList", "appListMod" })
                if (HarmonyLib.AccessTools.Field(typeof(ApplicationLauncher), f)?.GetValue(ApplicationLauncher.Instance) is List<ApplicationLauncherButton> l)
                    foreach (var b in l) if (b != null && b.gameObject.activeSelf && !shown.Contains(b)) shown.Add(b);
            foreach (var b in shown) { var k = AppKey(b); if (!d.ContainsKey(k)) d[k] = b; else d[k + " (2nd)"] = b; }
            return d;
        }

        static bool ButtonOn(ApplicationLauncherButton b) =>
            b != null && b.toggleButton != null && b.toggleButton.CurrentState == KSP.UI.UIRadioButton.State.True;

        /// <summary>Each launcher button: a real click turns it on (and its app shows), a second real click turns it off.</summary>
        IEnumerator ClickApps(string tag, Dictionary<string, ApplicationLauncherButton> apps, Dictionary<string, bool> works)
        {
            foreach (var kv in apps.OrderBy(k => k.Key))
            {
                var b = kv.Value;
                if (b == null || !b.gameObject.activeInHierarchy || kv.Key == "ShipyardApp") continue;
                yield return OsClick(ScreenCenter(b.toggleButton.gameObject), false);
                yield return Wait(1.2f, "app " + kv.Key);
                var app = HostedLauncher.Owner(b)?.GetComponent<UIApp>();
                bool on = ButtonOn(b) || (app != null && app.IsShowing);
                works[kv.Key] = on;
                L(tag + ": real click on " + kv.Key + ": on " + on + (app != null ? " showing " + app.IsShowing : ""));
                Shot("bf16-" + tag.Replace(' ', '-') + "-" + new string(kv.Key.Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray()));
                yield return Wait(0.8f, "shot");
                if (ButtonOn(b) || (app != null && app.IsShowing)) { yield return OsClick(ScreenCenter(b.toggleButton.gameObject), false); yield return Wait(0.8f, "app off"); }
                if (ButtonOn(b)) b.SetFalse(true);
            }
        }

        IEnumerator Bugfix16(string yardCraft)
        {
            const string M = "BF16";
            yield return NewSandbox("shipyard-dev-bf16");

            // ---------------- 1a: the stock VAB, for comparison
            Step(M + " stock VAB toolbars");
            stockEditorVisit = true;
            EditorDriver.StartEditor(EditorFacility.VAB);
            yield return WaitScene(GameScenes.EDITOR);
            yield return Wait(8, "editor");
            yield return FocusKsp();
            var gotIt = FindText(t => t.Contains("Got it"));
            if (gotIt != null) { var btn = gotIt.GetComponentInParent<UnityEngine.UI.Button>(); ClickUi(btn != null ? btn.gameObject : gotIt.gameObject); yield return Wait(2, "dialog"); }
            // The same craft as the hosted editor shows, so controls that need a ship (Save, Actions, Cargo, mod overlays) compare.
            EditorLogic.LoadShipFromFile(yardCraft);
            yield return Wait(4, "craft loaded");
            var stockBar = TopBarControls();
            var stockApps = LauncherApps();
            L(M + " stock VAB top bar: [" + string.Join(", ", stockBar.ToArray()) + "]");
            L(M + " stock VAB launcher: [" + string.Join(", ", stockApps.Keys.OrderBy(k => k).ToArray()) + "]");
            Shot("bf16-stock-vab");
            yield return Wait(1, "shot");
            var stockWorks = new Dictionary<string, bool>();
            yield return ClickApps("stock VAB", stockApps, stockWorks);
            stockEditorVisit = false;

            // ---------------- 1b, 2: flight with the build area shown, then the hosted editor
            yield return NewSandbox("shipyard-dev-bf16");
            Step(M + " construction craft");
            yield return LaunchYard(yardCraft);
            yield return WarpToDay(FlightGlobals.ActiveVessel);
            yield return Wait(4, "settle");
            yield return FocusKsp();
            var port = Port();
            FlightCamera.fetch.SetTargetPart(port.part);
            Cam(22, 0.35f, 1.2f);
            yield return Wait(3, "camera on the port");
            var got = new List<string>();
            yield return PawButton(WorldToScreen, port.part, t => t.StartsWith("Show build area"), M + " show", got);
            yield return Wait(2, "area");
            var flightArea = GameObject.Find("KSPShipyard BuildArea");
            Check(port.AreaShown && flightArea != null && flightArea.activeInHierarchy, M + " 2: a real click on Show build area draws the flight build area");
            Shot("bf16-flight-area");
            yield return Wait(1, "shot");

            Step(M + " hosted editor");
            yield return OpenByMenu(M);
            yield return Wait(6, "editor apps");
            // 2: only the design view's build area is drawn.
            var designArea = GameObject.Find("KSPShipyard design build area");
            bool flightHidden = flightArea == null || !flightArea.activeInHierarchy;
            Check(flightHidden && designArea != null && designArea.activeInHierarchy && ShipyardFlight.Instance.HiddenForEditor,
                M + " 2: with the editor open only the design view's build area is drawn (flight's hidden " + flightHidden + ", design's " + (designArea != null) + ")");
            int flightHl = port.vessel.parts.Count(p => p.HighlightActive && p.FindModuleImplementing<ModuleBuildMarker>() != null);
            Check(flightHl == 0 || designArea != null, M + " 2: flight's marker highlights are off while the editor is open (" + flightHl + ")");
            Shot("bf16-hosted-area");
            yield return Wait(1, "shot");

            // 1: the same toolbars as the stock VAB.
            var hostBar = TopBarControls();
            var hostApps = LauncherApps();
            L(M + " hosted top bar: [" + string.Join(", ", hostBar.ToArray()) + "]");
            L(M + " hosted launcher: [" + string.Join(", ", hostApps.Keys.OrderBy(k => k).ToArray()) + "]");
            // Off by design in the design view (PLAN §8): New (would drop the port root), Crew (placeholder parts carry no
            // crew), the launch site (the craft is built at the port); Launch is Begin, off while Begin is blocked.
            var byDesign = new[] { "Top Bar/ButtonNew", "Top Bar/ButtonPanelCrew", "LaunchSitePrefab/ButtonSelect", "LaunchSitePrefab/selectIcon" }.ToList();
            if (DesignSession.Instance != null && !DesignSession.Instance.CanBegin) byDesign.Add("Top Bar/ButtonLaunch");
            var missingBar = stockBar.Except(hostBar).Except(byDesign).ToList();
            L(M + " top bar controls off by design: [" + string.Join(", ", stockBar.Except(hostBar).Intersect(byDesign).ToArray()) + "]");
            Check(missingBar.Count == 0, M + " 1: the hosted editor's top bar has every control the stock VAB has (missing: " + string.Join(", ", missingBar.ToArray()) + ")");
            var missingApps = stockApps.Keys.Except(hostApps.Keys).ToList();
            Check(missingApps.Count == 0, M + " 1: the hosted editor's launcher shows every button the stock VAB shows (missing: " + string.Join(", ", missingApps.ToArray()) + ")");
            var extra = hostApps.Keys.Except(stockApps.Keys).Where(k => k != "ShipyardApp").ToList();
            Check(extra.Count == 0, M + " 1: and no button the stock VAB doesn't show, the Shipyard app aside (extra: " + string.Join(", ", extra.ToArray()) + ")");
            Shot("bf16-hosted-toolbars");
            yield return Wait(1, "shot");
            var hostWorks = new Dictionary<string, bool>();
            yield return ClickApps("hosted", hostApps, hostWorks);
            var broken = stockWorks.Where(kv => kv.Value && (!hostWorks.TryGetValue(kv.Key, out var w) || !w)).Select(kv => kv.Key).ToList();
            Check(broken.Count == 0, M + " 1: every launcher button that opens with a real click in the stock VAB opens in the hosted editor too (not: " + string.Join(", ", broken.ToArray()) + ")");

            yield return ClickExit(M);
            yield return Wait(3, "closed");
            flightArea = GameObject.Find("KSPShipyard BuildArea");
            Check(!EditorHost.Hosting && port.AreaShown && flightArea != null && flightArea.activeInHierarchy && !ShipyardFlight.Instance.HiddenForEditor,
                M + " 2: after Exit the flight build area is drawn again");
            Shot("bf16-flight-area-after");
            yield return Wait(1, "shot");

            // ---------------- 3: a build area with many faces (a 12-sided ground prism: 44 triangles; a 40-point hull)
            Step(M + " many faces");
            var cam = FlightCamera.fetch.mainCamera;
            var volumes = new List<KeyValuePair<string, BuildVolume>>();
            var ring = new List<Vec3>();
            for (int i = 0; i < 12; i++) { double a = i * Math.PI * 2 / 12; ring.Add(new Vec3(6 * Math.Cos(a), 0, 6 * Math.Sin(a))); }
            volumes.Add(new KeyValuePair<string, BuildVolume>("ground", GroundPrism.Build(ring, new Vec3(0, 1, 0), 0.5, 30).Volume));
            var sph = new List<Vec3>();
            for (int i = 0; i < 40; i++)
            {
                double y = 1 - 2 * (i + 0.5) / 40, rr = Math.Sqrt(1 - y * y), a = i * Math.PI * (3 - Math.Sqrt(5));
                sph.Add(new Vec3(7 * rr * Math.Cos(a), 7 * y, 7 * rr * Math.Sin(a)));
            }
            volumes.Add(new KeyValuePair<string, BuildVolume>("orbital", OrbitalHull.Build(sph).Volume));
            foreach (var kv in volumes)
            {
                var mode = kv.Key == "ground" ? BuildMode.Ground : BuildMode.Orbital;
                var pts = kv.Key == "ground" ? ring : sph;
                var go = BuildAreaVisual.Create("KSPShipyard BF16 " + kv.Key, mode, pts, kv.Value, 12, 0.3f);
                var hider = go.GetComponentInChildren<BuildAreaVisual.InsideHider>();
                int faces = hider.FaceCount, wrong = 0, steps = 0;
                for (int s = 0; s < 120; s++)
                {
                    go.transform.position = cam.transform.position + cam.transform.forward * 30f;
                    go.transform.rotation = Quaternion.Euler(s * 7.3f, s * 13.1f, s * 3.7f);
                    yield return null;
                    var lc = hider.transform.InverseTransformPoint(cam.transform.position);
                    float margin = cam.nearClipPlane * 2f / Mathf.Max(1e-4f, hider.transform.lossyScale.x);
                    var want = hider.FacingFrom(lc, margin);
                    var drawn = hider.GetComponent<MeshFilter>().sharedMesh.triangles;
                    steps++;
                    if (!want.SequenceEqual(drawn)) wrong++;
                    if (s == 60) { Shot("bf16-many-faces-" + kv.Key); yield return Wait(1, "shot"); }
                }
                L(M + " 3 " + kv.Key + ": " + faces + " triangles; " + wrong + " of " + steps + " views drew a set other than the faces turned to the camera");
                Check(faces >= 31 && wrong == 0, M + " 3: " + kv.Key + " area with " + faces + " triangles fills exactly the faces turned to the camera in every one of " + steps + " views (" + wrong + " wrong)");
                BuildAreaVisual.Destroy(go);
            }
        }
    }
}
