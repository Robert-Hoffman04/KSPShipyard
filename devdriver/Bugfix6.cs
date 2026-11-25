using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using KSPShipyard;
using UnityEngine;

// Bug-fix pass 6: no Waterfall plumes on design parts (as in the stock VAB), no flight IMGUI (Kerbal Engineer's flight windows)
// while hosted, and absolute-mode gizmos aligned to the port frame.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        const string OrcaName = "nflv-engine-stbe-kero-1";

        /// <summary>Waterfall state of the part: effects initialised (flight only) and Waterfall renderers alive under it.</summary>
        static string WaterfallInfo(Part p, out int effects, out int renderers, out int modules)
        {
            effects = 0; renderers = 0; modules = 0;
            foreach (var m in p.Modules)
            {
                if (m == null || m.GetType().Name != "ModuleWaterfallFX") continue;
                modules++;
                var all = Traverse.Create(m).Field("allFX").GetValue<System.Collections.IList>();
                var act = Traverse.Create(m).Field("activeFX").GetValue<System.Collections.IList>();
                effects += (all != null ? all.Count : 0) + (act != null ? act.Count : 0);
            }
            foreach (var r in p.GetComponentsInChildren<Renderer>(true))
                if (r != null && r.enabled && r.gameObject.activeInHierarchy && r.sharedMaterial != null && r.sharedMaterial.shader != null && r.sharedMaterial.shader.name.StartsWith("Waterfall"))
                    renderers++;
            return modules + " ModuleWaterfallFX, " + effects + " effect(s) built, " + renderers + " visible Waterfall renderer(s)";
        }

        static Vector3 NodeDir(Part p, string node) => p.FindAttachNode(node) != null ? p.FindAttachNode(node).position : Vector3.zero;

        string GizmoAxes(Component g, Quaternion frame, out float alignFrame, out float alignPart, Part host)
        {
            alignFrame = 0; alignPart = 0;
            var hs = Traverse.Create(g).Field("handles").GetValue<Array>().Cast<Component>().Where(h => h != null && h.gameObject.activeInHierarchy).ToList();
            // Offset handles sit on their axis; rotate handles are rings whose axis is their own (local, in the gizmo's frame).
            var dirs = g.GetType().Name == "GizmoRotate"
                ? hs.Select(h => g.transform.rotation * Traverse.Create(h).Field("axis").GetValue<Vector3>()).Where(d => d.sqrMagnitude > 0.5f).ToList()
                : hs.Select(h => (h.transform.position - g.transform.position).normalized).Where(d => d.sqrMagnitude > 0.5f).ToList();
            // How well the gizmo's own axes line up with an axis set: for each handle direction, the best |dot| with the three axes; the worst of them.
            float Align(Quaternion q) => dirs.Count == 0 ? 0 : dirs.Min(d => Mathf.Max(Mathf.Abs(Vector3.Dot(d, q * Vector3.right)), Mathf.Abs(Vector3.Dot(d, q * Vector3.up)), Mathf.Abs(Vector3.Dot(d, q * Vector3.forward))));
            alignFrame = Align(frame);
            alignPart = Align(host.transform.rotation);
            return hs.Count + " handles, aligned with port frame " + alignFrame.ToString("F3") + ", with the part " + alignPart.ToString("F3");
        }

        IEnumerator GizmoSpaceTest(string tag, Part p, Quaternion frame)
        {
            const string M = "BF6";
            var coordKey = GameSettings.Editor_coordSystem.primary.code;
            foreach (var kind in new[] { "gizmoOffset", "gizmoRotate" })
            {
                yield return OsKey(kind == "gizmoOffset" ? KeyCode.Alpha2 : KeyCode.Alpha3);
                yield return OsClick(WorldToScreen(PartPoint(p)), false);
                yield return Wait(1, "gizmo");
                var g = Traverse.Create(EditorLogic.fetch).Field(kind).GetValue<Component>();
                if (g == null) { Check(false, M + " " + tag + " " + kind + ": no gizmo"); continue; }
                var space = Traverse.Create(g).Property("CoordSpace").GetValue<Space>();
                string info = GizmoAxes(g, frame, out var af, out var ap, p);
                L(M + " " + tag + " " + kind + " initial space " + space + ": " + info + "; frame vs identity " + Quaternion.Angle(frame, Quaternion.identity).ToString("F1") + " deg");
                if (space == Space.Self) { yield return OsKey(coordKey); yield return Wait(1, "toggle"); }
                space = Traverse.Create(g).Property("CoordSpace").GetValue<Space>();
                info = GizmoAxes(g, frame, out af, out ap, p);
                L(M + " " + tag + " " + kind + " absolute: space " + space + ": " + info);
                Shot("bf6-" + tag + "-" + kind + "-absolute");
                yield return Wait(0.5f, "shot");
                Check(space == Space.World && af > 0.99f, M + " " + tag + " " + kind + " in absolute mode aligns to the " + (tag == "hosted" ? "port frame" : "editor world axes") + " (worst handle alignment " + af.ToString("F3") + ", " + info + ")");
                yield return OsKey(coordKey); yield return Wait(1, "toggle");
                space = Traverse.Create(g).Property("CoordSpace").GetValue<Space>();
                info = GizmoAxes(g, frame, out af, out ap, p);
                L(M + " " + tag + " " + kind + " local: space " + space + ": " + info);
                Shot("bf6-" + tag + "-" + kind + "-local");
                yield return Wait(0.5f, "shot");
                Check(space == Space.Self && ap > 0.99f, M + " " + tag + " " + kind + " in local mode aligns to the part (alignment " + ap.ToString("F3") + ")");
            }
            yield return OsKey(KeyCode.Alpha1);
            yield return Wait(0.5f, "place mode");
        }

        IEnumerator Bugfix6(string yardCraft)
        {
            const string M = "BF6";
            if (PartLoader.getPartInfoByName(OrcaName) == null) { Check(false, M + " the Orca part " + OrcaName + " isn't installed (Near Future Launch Vehicles)"); yield break; }
            int sEff = -1, sRend = -1, sMod = -1;

            // ---------------- stock VAB reference: the Orca on a tank
            Step(M + " stock VAB");
            if (HighLogic.LoadedScene != GameScenes.SPACECENTER)
            {
                HighLogic.LoadScene(GameScenes.SPACECENTER);
                yield return WaitScene(GameScenes.SPACECENTER);
                yield return Wait(3, "space center");
            }
            stockEditorVisit = true;
            EditorDriver.StartEditor(EditorFacility.VAB);
            yield return WaitScene(GameScenes.EDITOR);
            yield return Wait(6, "editor");
            yield return FocusKsp();
            var gotIt = FindObjectsOfType<TMPro.TextMeshProUGUI>().FirstOrDefault(t => t.isActiveAndEnabled && t.text != null && t.text.Contains("Got it"));
            if (gotIt != null) { var btn = gotIt.GetComponentInParent<UnityEngine.UI.Button>(); ClickUi(btn != null ? btn.gameObject : gotIt.gameObject); yield return Wait(2, "dialog"); }
            var el = EditorLogic.fetch;
            if (EditorLogic.RootPart == null)
            {
                el.OnPartListIconTap(PartLoader.getPartInfoByName(TankName));
                yield return Wait(1, "held");
                MoveCursor(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f));
                for (int i = 0; i < 20; i++) yield return null;
                yield return OsClick(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f), false);
                yield return Wait(1, "root placed");
            }
            var made = new List<Part>();
            var sroot = EditorLogic.RootPart;
            yield return PickAndAttach(OrcaName, h => StackNodes(h, "top", sroot, "bottom"), 0, made);
            var sOrca = made[0];
            yield return Wait(3, "orca settled");
            string sInfo = WaterfallInfo(sOrca, out sEff, out sRend, out sMod);
            L(M + " stock VAB Orca: " + sInfo);
            Shot("bf6-stock-orca");
            yield return Wait(0.5f, "shot");
            stockEditorVisit = false;
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(3, "space center");

            // ---------------- hosted
            Step(M + " hosted");
            yield return LaunchYard(yardCraft);
            yield return FocusKsp();
            Cam(14, 0.3f, 2.2f);
            yield return Wait(2, "flight camera");
            int skipped0 = FlightGui.Skipped, passed0 = FlightGui.Passed;
            yield return Wait(1, "flight gui running");
            int passedFlight = FlightGui.Passed - passed0;
            Shot("bf6-flight");
            yield return OpenByMenu(M + " open");
            yield return Wait(2, "hosted");
            L(M + " flight IMGUI suppressed while hosted: [" + string.Join(", ", FlightGui.Suppressed.ToArray()) + "]");
            int sk1 = FlightGui.Skipped;
            yield return Wait(1.5f, "hosted frames");
            int skippedWhileHosted = FlightGui.Skipped - sk1;
            Check(FlightGui.Suppressed.Count > 0 ? skippedWhileHosted > 0 : true, M + " flight-scene OnGUI is skipped while hosted (" + skippedWhileHosted + " call(s) skipped in 1.5 s; patched: [" + string.Join(", ", FlightGui.Suppressed.ToArray()) + "])");
            Check(FlightGui.Suppressed.Any(n => n == "DisplayStack" || n == "SectionWindow"), M + " Kerbal Engineer's flight windows are among them");
            Shot("bf6-hosted-no-ker");

            var port = Port();
            var made2 = new List<Part>();
            yield return PickAndAttach(TankName, h => StackOn(h, EditorLogic.RootPart, port.DockingNode.referenceNode.id), 0, made2);
            var tank = made2[0];
            yield return PickAndAttach(OrcaName, h => StackNodes(h, "top", tank, "bottom"), 0, made2);
            var orca = made2[0];
            yield return Wait(3, "orca settled");
            string hInfo = WaterfallInfo(orca, out int hEff, out int hRend, out int hMod);
            L(M + " hosted Orca: " + hInfo + "; stock VAB Orca: " + sInfo);
            Shot("bf6-hosted-orca");
            yield return Wait(0.5f, "shot");
            Check(hMod > 0 && hMod == sMod && hEff == sEff && hRend == sRend && hEff == 0 && hRend == 0,
                M + " the design Orca has no active Waterfall effects, as in the stock VAB (hosted: " + hInfo + "; stock: " + sInfo + ")");
            yield return GizmoSpaceTest("hosted", tank, EditorHost.Frame.rotation);

            // Close: flight's IMGUI draws again.
            var el2 = EditorLogic.fetch;
            yield return OsClick(ScreenCenter(el2.exitBtn.gameObject), false);
            float t0 = Time.realtimeSinceStartup;
            while (EditorHost.Hosting && Time.realtimeSinceStartup - t0 < 30) yield return null;
            yield return Wait(2, "closed");
            int p1 = FlightGui.Passed;
            yield return Wait(1.5f, "flight frames");
            Check(!EditorHost.Hosting && FlightGui.Passed - p1 > 0, M + " after closing, flight's OnGUI runs again (" + (FlightGui.Passed - p1) + " call(s) in 1.5 s; " + passedFlight + " before opening)");
            Shot("bf6-closed");
            yield return Wait(0.5f, "shot");
        }
    }
}
