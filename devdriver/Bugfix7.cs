using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using KSPShipyard;
using UnityEngine;

// Bug-fix pass 7: the offset/rotate gizmos sit on the point of the part stock puts them on (as seen through the camera that
// renders the world), and stay there while the camera orbits and zooms. Checked in the stock VAB too, for reference.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        const uint MIDDLEDOWN = 0x20, MIDDLEUP = 0x40;

        /// <summary>The point stock attaches the gizmo to (EditorLogic st_offset_tweak / st_rotate_tweak OnEnter).</summary>
        static Vector3 StockGizmoPivot(Part p, string kind)
        {
            var rt = p.GetReferenceTransform();
            if (kind == "gizmoOffset") return rt.position;
            var node = p.parent != null ? p.FindAttachNodeByPart(p.parent) : null;
            return node != null ? rt.TransformPoint(node.position) : rt.position;
        }

        /// <summary>
        /// Screen distance (px) between the gizmo's centre as drawn by its camera (markerCam) and the stock pivot as drawn by the
        /// camera that renders the world. Call at the end of a frame: both cameras' state is what they rendered with.
        /// </summary>
        static float GizmoScreenError(Component g, Part p, string kind, Camera world, out string detail)
        {
            detail = "";
            if (g == null || world == null) { detail = "no gizmo or world camera"; return float.MaxValue; }
            var mc = Camera.allCameras.FirstOrDefault(c => c.enabled && c.name == "markerCam" && ((c.cullingMask >> g.gameObject.layer) & 1) == 1);
            if (mc == null) { detail = "no camera renders the gizmo layer"; return float.MaxValue; }
            Vector3 pivot = StockGizmoPivot(p, kind);
            Vector3 a = mc.WorldToScreenPoint(g.transform.position), b = world.WorldToScreenPoint(pivot);
            Vector3 aw = world.WorldToScreenPoint(g.transform.position);
            float err = ((Vector2)a - (Vector2)b).magnitude;
            detail = "gizmo drawn at " + ((Vector2)a).ToString("F1") + " by " + mc.name + ", stock pivot at " + ((Vector2)b).ToString("F1") + " by " + world.name
                + " (gizmo centre vs pivot " + (g.transform.position - pivot).magnitude.ToString("F3") + " m; gizmo through the world camera " + (((Vector2)aw) - (Vector2)b).magnitude.ToString("F1") + " px)";
            return err;
        }

        /// <summary>Real mouse drag with a button (orbit: right, zoom: middle), measuring the gizmo error every frame.</summary>
        IEnumerator OsButtonDragMeasure(uint down, uint up, Vector2 from, Vector2 to, Component g, Part p, string kind, Func<Camera> world, float[] worst)
        {
            MoveCursor(from);
            for (int i = 0; i < 5; i++) yield return null;
            Button(down);
            for (int i = 0; i < 5; i++) yield return null;
            // Relative moves (raw mouse motion: Unity's Mouse X/Y axes, which VABCamera orbits and zooms with).
            var step = (to - from) / 40f;
            for (int i = 1; i <= 40; i++)
            {
                mouse_event(0x1, (uint)Mathf.RoundToInt(step.x), (uint)Mathf.RoundToInt(-step.y), 0, UIntPtr.Zero);
                yield return new WaitForEndOfFrame();
                worst[0] = Mathf.Max(worst[0], GizmoScreenError(g, p, kind, world(), out _));
            }
            Button(up);
            for (int i = 0; i < 30; i++) { yield return new WaitForEndOfFrame(); worst[0] = Mathf.Max(worst[0], GizmoScreenError(g, p, kind, world(), out _)); }
        }

        IEnumerator GizmoPivotTest(string tag, Part p, Func<Camera> world)
        {
            const string M = "BF7";
            var el = EditorLogic.fetch;
            foreach (var kind in new[] { "gizmoOffset", "gizmoRotate" })
            {
                yield return OsKey(kind == "gizmoOffset" ? KeyCode.Alpha2 : KeyCode.Alpha3);
                yield return Wait(0.5f, "mode");
                yield return OsClick((Vector2)world().WorldToScreenPoint(PartPoint(p)), false);
                yield return Wait(1, "gizmo");
                var g = Traverse.Create(el).Field(kind).GetValue<Component>();
                var sel = EditorLogic.SelectedPart;
                L(M + " " + tag + " " + kind + ": selected " + (sel != null ? sel.partInfo.name + (sel == p ? " (the clicked part)" : "") : "nothing") + ", root " + (EditorLogic.RootPart != null ? EditorLogic.RootPart.partInfo.name : "-"));
                if (g == null) { Check(false, M + " " + tag + " " + kind + ": a real click on " + p.partInfo.name + " attaches the gizmo"); continue; }
                yield return new WaitForEndOfFrame();
                float e0 = GizmoScreenError(g, p, kind, world(), out var d0);
                L(M + " " + tag + " " + kind + " initial: " + e0.ToString("F2") + " px; " + d0);
                Shot("bf7-" + tag + "-" + kind + "-initial");
                yield return Wait(0.5f, "shot");
                Check(e0 < 3f, M + " " + tag + " " + kind + " sits on the stock pivot of " + p.partInfo.name + " (" + e0.ToString("F2") + " px; " + d0 + ")");

                // Real orbit (right drag), measured every frame.
                var worst = new float[1];
                var cp0 = world().transform.position; var cr0 = world().transform.rotation;
                var a = new Vector2(Screen.width * 0.72f, Screen.height * 0.78f);
                yield return OsButtonDragMeasure(RIGHTDOWN, RIGHTUP, a, a + new Vector2(-Screen.width * 0.12f, -Screen.height * 0.06f), g, p, kind, world, worst);
                yield return Wait(1, "orbit settles");
                yield return new WaitForEndOfFrame();
                float e1 = GizmoScreenError(g, p, kind, world(), out var d1);
                L(M + " " + tag + " " + kind + " after orbit: " + e1.ToString("F2") + " px (worst frame during it " + worst[0].ToString("F2") + " px); " + d1);
                Shot("bf7-" + tag + "-" + kind + "-orbit");
                yield return Wait(0.5f, "shot");
                float turned = Quaternion.Angle(cr0, world().transform.rotation);
                L(M + " " + tag + " " + kind + " orbit turned the camera " + turned.ToString("F1") + " deg");
                Check(turned > 5f, M + " " + tag + " " + kind + " the real right-drag orbited the camera (" + turned.ToString("F1") + " deg)");
                cp0 = world().transform.position;
                Check(e1 < 3f && worst[0] < 3f, M + " " + tag + " " + kind + " stays on its pivot through a real orbit (after " + e1.ToString("F2") + " px, worst frame " + worst[0].ToString("F2") + " px)");

                // Real zoom (middle drag), measured every frame.
                worst[0] = 0;
                yield return OsButtonDragMeasure(MIDDLEDOWN, MIDDLEUP, a, a + new Vector2(0, Screen.height * 0.08f), g, p, kind, world, worst);
                yield return Wait(1, "zoom settles");
                yield return new WaitForEndOfFrame();
                float e2 = GizmoScreenError(g, p, kind, world(), out var d2);
                L(M + " " + tag + " " + kind + " after zoom: " + e2.ToString("F2") + " px (worst frame during it " + worst[0].ToString("F2") + " px); " + d2);
                Shot("bf7-" + tag + "-" + kind + "-zoom");
                yield return Wait(0.5f, "shot");
                float moved = (world().transform.position - cp0).magnitude;
                L(M + " " + tag + " " + kind + " zoom moved the camera " + moved.ToString("F2") + " m");
                Check(moved > 0.3f, M + " " + tag + " " + kind + " the real middle-drag zoomed the camera (" + moved.ToString("F2") + " m)");
                Check(e2 < 3f && worst[0] < 3f, M + " " + tag + " " + kind + " stays on its pivot through a real zoom (after " + e2.ToString("F2") + " px, worst frame " + worst[0].ToString("F2") + " px)");
            }
            yield return OsKey(KeyCode.Alpha1);
            yield return Wait(0.5f, "place mode");
        }

        IEnumerator Bugfix7(string yardCraft)
        {
            const string M = "BF7";
            const string Tank = "fuelTank";

            // ---------------- stock VAB reference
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
                el.OnPartListIconTap(PartLoader.getPartInfoByName(Tank));
                yield return Wait(1, "held");
                MoveCursor(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f));
                for (int i = 0; i < 20; i++) yield return null;
                yield return OsClick(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f), false);
                yield return Wait(1, "root placed");
            }
            var made = new List<Part>();
            var sroot = EditorLogic.RootPart;
            yield return PickAndAttach(Tank, h => StackNodes(h, "top", sroot, "bottom"), 0, made);
            var sPart = made[0];
            yield return Wait(2, "settled");
            var off = el.editorCamera != null ? el.editorCamera.GetComponent<CameraOffCenter>() : null;
            L(M + " stock VAB world camera " + (el.editorCamera != null ? el.editorCamera.name : "-") + (off != null ? " off-centre x " + off.x.ToString("F3") + " y " + off.y.ToString("F3") : ""));
            yield return GizmoPivotTest("stock", sPart, () => EditorLogic.fetch.editorCamera);
            stockEditorVisit = false;
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(3, "space center");

            // ---------------- hosted
            Step(M + " hosted");
            yield return LaunchYard(yardCraft);
            yield return FocusKsp();
            yield return OpenByMenu(M + " open");
            yield return Wait(2, "hosted");
            var port = Port();
            var made2 = new List<Part>();
            yield return PickAndAttach(Tank, h => StackOn(h, EditorLogic.RootPart, port.DockingNode.referenceNode.id), 0, made2);
            var hPart = made2[0];
            yield return Wait(2, "settled");
            yield return GizmoPivotTest("hosted", hPart, () => FlightCamera.fetch.mainCamera);

            var el2 = EditorLogic.fetch;
            yield return OsClick(ScreenCenter(el2.exitBtn.gameObject), false);
            float t0 = Time.realtimeSinceStartup;
            while (EditorHost.Hosting && Time.realtimeSinceStartup - t0 < 30) yield return null;
            yield return Wait(2, "closed");
        }
    }
}
