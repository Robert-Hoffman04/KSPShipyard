using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using KSP.UI.Screens;
using HarmonyLib;
using KSPShipyard;
using UnityEngine;
using UnityEngine.EventSystems;

// Bug-fix pass between M6 and M7: the open/close UI swap, the camera on open, no part menus on flight parts, picking from
// the part list with real pointer input, and the Shipyard app's build-volume toggle. Interaction is driven by real input:
// UI pointer events on the actual controls, and OS-level cursor moves and clicks (user32 through Wine) where Unity reads Input.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        // ---------------------------------------------------------------- real input

        [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public MOUSEINPUT mi; public int pad0, pad1; }
        [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] static extern IntPtr GetActiveWindow();
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref POINT p);
        [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] inputs, int size);
        const uint LEFTDOWN = 0x2, LEFTUP = 0x4, RIGHTDOWN = 0x8, RIGHTUP = 0x10;

        static IntPtr window;

        /// <summary>Puts the OS cursor on a Unity screen point (origin bottom left).</summary>
        static void MoveCursor(Vector2 unity)
        {
            if (window == IntPtr.Zero) window = GetActiveWindow();
            var p = new POINT { x = 0, y = 0 };
            ClientToScreen(window, ref p);
            SetCursorPos(p.x + Mathf.RoundToInt(unity.x), p.y + Mathf.RoundToInt(Screen.height - unity.y));
        }

        [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
        static void Button(uint flag) => mouse_event(flag, 0, 0, 0, UIntPtr.Zero);

        /// <summary>A real click (OS mouse button down, a few frames, up) at a Unity screen point.</summary>
        IEnumerator OsClick(Vector2 at, bool right)
        {
            MoveCursor(at);
            for (int i = 0; i < 3; i++) yield return null;
            Button(right ? RIGHTDOWN : LEFTDOWN);
            for (int i = 0; i < 3; i++) yield return null;
            Button(right ? RIGHTUP : LEFTUP);
            for (int i = 0; i < 5; i++) yield return null;
        }

        static Vector2 ScreenCenter(GameObject g)
        {
            var rt = g.transform as RectTransform;
            var canvas = g.GetComponentInParent<Canvas>();
            var cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            var corners = new Vector3[4];
            rt.GetWorldCorners(corners);
            return RectTransformUtility.WorldToScreenPoint(cam, (corners[0] + corners[2]) / 2);
        }

        /// <summary>A left click through the EventSystem's pointer path on a UI control (down, up, click at its centre).</summary>
        static void ClickUi(GameObject g)
        {
            var es = EventSystem.current;
            var ev = new PointerEventData(es) { button = PointerEventData.InputButton.Left, position = ScreenCenter(g), clickCount = 1 };
            ev.pointerPressRaycast = ev.pointerCurrentRaycast = new RaycastResult { gameObject = g };
            ev.pressPosition = ev.position;
            ev.eligibleForClick = true;
            var down = ExecuteEvents.ExecuteHierarchy(g, ev, ExecuteEvents.pointerDownHandler) ?? g;
            ev.pointerPress = down;
            ev.rawPointerPress = g;
            ExecuteEvents.Execute(down, ev, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(down, ev, ExecuteEvents.pointerClickHandler);
        }

        static Vector2 WorldToScreen(Vector3 w) => FlightCamera.fetch.mainCamera.WorldToScreenPoint(w);

        // ---------------------------------------------------------------- the checks

        IEnumerator Bugfix(string yardCraft)
        {
            const string M = "BF";
            Step(M + " construction craft");
            string yardName = System.IO.Path.GetFileNameWithoutExtension(yardCraft);
            if (FlightGlobals.ActiveVessel == null || FlightGlobals.ActiveVessel.vesselName != yardName)
                yield return LaunchYard(yardCraft, "LaunchPad");
            var port = Port();
            yield return Wait(2, "port refresh");
            Cam(14, 0.3f, 2.2f);
            yield return Wait(3, "flight camera");

            // ---------------- bug 0: no flight panels; the port's Show/Hide build area only toggles the outline
            Step(M + " flight panels");
            Check(AccessTools.TypeByName("KSPShipyard.ShipyardAreaApp") == null && AccessTools.TypeByName("KSPShipyard.ShipyardJobApp") == null,
                M + " no panels: the flight build-area panel and job window don't exist any more");
            port.ShowBuildArea();
            yield return Wait(1.5f, "outline");
            bool outline = GameObject.Find("KSPShipyard BuildArea") != null;
            bool panel = FindObjectsOfType<KSP.UI.GenericAppFrame>().Any(f => f.name.Contains("KSPShipyard"));
            port.HideBuildArea();
            yield return Wait(1, "hide");
            Check(outline && !panel && GameObject.Find("KSPShipyard BuildArea") == null && NoShipyardButton(),
                M + " port: Show build area draws only the outline (no panel, no launcher button) and Hide removes it (" + outline + "/" + panel + ")");

            // ---------------- bugs 1 and 2: open (UI swap frame by frame, camera)
            Step(M + " open");
            RecordUi();
            var fc = FlightCamera.fetch;
            Vector3 camPos = fc.transform.position;
            Quaternion camRot = fc.transform.rotation;
            float camDist = (camPos - port.part.transform.position).magnitude;
            port.DesignCraftHere();
            int blank = 0, frames = 0, both = 0, firstEditor = -1, readyFrame = -1;
            var partsX = new List<float>();
            var shotFrames = new HashSet<int> { 1, 3, 6, 12, 25 };
            float t0 = Time.realtimeSinceStartup;
            var seq = new System.Text.StringBuilder();
            while (Time.realtimeSinceStartup - t0 < 80)
            {
                yield return null;
                frames++;
                bool ed = false, fl = false;
                foreach (var t in EditorHost.UiParents())
                    foreach (Transform c in t)
                    {
                        if (!Visible(c.gameObject)) continue;
                        bool flight = uiBefore.Contains(c.gameObject) && !HostedLauncher.IsLauncherUi(c.gameObject);
                        if (flight) fl = true; else if (!uiBefore.Contains(c.gameObject)) ed = true;
                    }
                if (!ed && !fl) blank++;
                if (ed && fl) both++;
                if (ed && firstEditor < 0) firstEditor = frames;
                if (firstEditor > 0 && partsX.Count < 120)
                {
                    float sum = 0;
                    foreach (var pt in FindObjectsOfType<KSP.UI.UIPanelTransition>())
                        if (pt.panelTransform != null) sum += pt.panelTransform.anchoredPosition.x * 3 + pt.panelTransform.anchoredPosition.y + pt.panelTransform.sizeDelta.x;
                    partsX.Add(sum);
                }
                if (firstEditor > 0 && shotFrames.Contains(frames - firstEditor + 1)) Shot("bf-open-frame-" + (frames - firstEditor + 1).ToString("00"));
                if (seq.Length < 3000) seq.Append(frames).Append(ed ? "E" : "-").Append(fl ? "F" : "-").Append(' ');
                if (EditorHost.Ready && readyFrame < 0) readyFrame = frames;
                if (readyFrame > 0 && frames - readyFrame > 90) break;
            }
            L(M + " open frames (E editor UI, F flight UI): " + seq);
            L(M + " parts list x over the first editor frames: " + string.Join(" ", partsX.Select(x => x.ToString("F0")).ToArray()));
            yield return WaitReady(M + " open");
            Check(blank == 0, M + " open: no frame without UI (" + blank + " blank of " + frames + "; first editor UI frame " + firstEditor + ", ready " + readyFrame + ")");
            Check(both <= 1, M + " open: flight UI goes in the frame the editor UI appears (" + both + " frame(s) with both)");
            int distinct = partsX.Distinct().Count();
            // Bug-fix pass 3: panels show their end state from the first frame (stock does its opening slides behind the loading
            // screen); BF3 checks the cargo panel frame by frame against the stock VAB.
            L(M + " open: panel positions took " + distinct + " distinct value(s)");
            UiCheck(M + " open");
            float moved = (EditorHost.OpenCamAfter - camPos).magnitude, turned = Quaternion.Angle(camRot, EditorHost.OpenCamRotAfter);
            Vector3 nowPos = fc.transform.position;
            Check(moved < 0.3f * camDist && turned < 25f && (nowPos - camPos).magnitude < 0.3f * camDist + 1f,
                M + " camera: opening keeps the flight view (moved " + moved.ToString("F1") + " m of " + camDist.ToString("F1") + " m, turned " + turned.ToString("F1") + " deg; now "
                + (nowPos - camPos).magnitude.ToString("F1") + " m)");
            Shot("bf-open-settled");
            yield return Wait(1.5f, "screenshot");

            // ---------------- bug 4: pick a part from the list with real clicks
            Step(M + " part list");
            var el = EditorLogic.fetch;
            var icon = FindObjectsOfType<EditorPartIcon>().FirstOrDefault(i => i.gameObject.activeInHierarchy && !i.isGrey && i.partInfo != null
                && i.partInfo.name == "fuelTank") ?? FindObjectsOfType<EditorPartIcon>().FirstOrDefault(i => i.gameObject.activeInHierarchy && !i.isGrey && i.partInfo != null);
            if (icon == null)
            {
                // The FL-T400 is in Fuel Tanks; the default filter shows pods. Pick from whatever the list shows.
                Check(false, M + " part list: no part icon shown");
            }
            else
            {
                L(M + " part list: icon " + icon.partInfo.name + " at " + ScreenCenter(icon.gameObject));
                Vector2 scene = new Vector2(Screen.width * 0.55f, Screen.height * 0.55f);
                MoveCursor(scene);
                yield return null;
                ClickUi(icon.btnSpawnPart != null ? icon.btnSpawnPart.gameObject : icon.gameObject);
                for (int i = 0; i < 10; i++) yield return null;
                var sel = EditorLogic.SelectedPart;
                Check(sel != null && sel.partInfo == icon.partInfo, M + " part list: a pointer click on the " + icon.partInfo.name + " icon picks it up ("
                    + (sel != null ? sel.partInfo.name : "nothing") + ", locks holding EDITOR_ICON_PICK: " + string.Join(", ", InputLockManager.lockStack.Where(k => (k.Value & (ulong)ControlTypes.EDITOR_ICON_PICK) != 0).Select(k => k.Key).ToArray()) + ")");
                if (sel != null)
                {
                    Vector2 s1 = WorldToScreen(sel.transform.position);
                    MoveCursor(scene + new Vector2(Screen.width * 0.12f, -Screen.height * 0.08f));
                    for (int i = 0; i < 20; i++) yield return null;
                    Vector2 s2 = WorldToScreen(sel.transform.position);
                    Shot("bf-pick-following-mouse");
                    yield return Wait(1, "screenshot");
                    Check((s2 - s1).magnitude > Screen.width * 0.05f && EditorLogic.SelectedPart == sel, M + " part list: the picked part follows the mouse ("
                        + s1.ToString("F0") + " -> " + s2.ToString("F0") + ")");
                    EditorPartList.Instance.TapBackground();   // a click on the part list drops a held part, as stock
                    for (int i = 0; i < 10; i++) yield return null;
                }
                // The same with the real mouse: press and release on the icon.
                Vector2 at = ScreenCenter(icon.gameObject);
                yield return OsClick(at, false);
                MoveCursor(scene);
                for (int i = 0; i < 10; i++) yield return null;
                sel = EditorLogic.SelectedPart;
                Check(sel != null && sel.partInfo == icon.partInfo, M + " part list: a real mouse click on the icon picks the part up (" + (sel != null ? sel.partInfo.name : "nothing") + ")");
                Shot("bf-pick-real-click");
                yield return Wait(1, "screenshot");
                if (sel != null) { EditorPartList.Instance.TapBackground(); for (int i = 0; i < 10; i++) yield return null; }
                // Drag on the list: stock's icon is a plain Button (EditorPartIcon.btnSpawnPart.onClick, no drag handler), so a press
                // that drags over the icon and releases on it picks the part up; one released over the scene picks nothing, as in stock.
                MoveCursor(at);
                for (int i = 0; i < 3; i++) yield return null;
                Button(LEFTDOWN);
                for (int i = 0; i < 3; i++) yield return null;
                int thr = Mathf.Max(1, EventSystem.current.pixelDragThreshold - 1);   // a drag past the threshold scrolls the list, as in stock
                for (int k = 1; k <= 3; k++) { MoveCursor(at + new Vector2(k * thr / 3f, 0)); yield return null; }
                Button(LEFTUP);
                for (int i = 0; i < 3; i++) yield return null;
                MoveCursor(scene);
                for (int i = 0; i < 10; i++) yield return null;
                var dragged = EditorLogic.SelectedPart;
                Check(dragged != null && dragged.partInfo == icon.partInfo, M + " part list: a real press-drag-release on the icon picks the part up like stock's button ("
                    + (dragged != null ? dragged.partInfo.name : "nothing") + ")");
                if (dragged != null) { EditorPartList.Instance.TapBackground(); for (int i = 0; i < 10; i++) yield return null; }
                MoveCursor(at);
                for (int i = 0; i < 3; i++) yield return null;
                Button(LEFTDOWN);
                for (int i = 0; i < 3; i++) yield return null;
                for (int k = 1; k <= 10; k++) { MoveCursor(Vector2.Lerp(at, scene, k / 10f)); yield return null; }
                Button(LEFTUP);
                for (int i = 0; i < 10; i++) yield return null;
                L(M + " part list: drag from the icon released over the scene -> held " + (EditorLogic.SelectedPart != null ? EditorLogic.SelectedPart.partInfo.name : "nothing")
                    + " (stock's Button: a release off the icon is no click)");
                Shot("bf-pick-drag");
                yield return Wait(1, "screenshot");
                if (EditorLogic.SelectedPart != null) { EditorPartList.Instance.TapBackground(); for (int i = 0; i < 10; i++) yield return null; }
            }

            // ---------------- bug 3: right-clicking flight parts opens nothing; design parts open as in the editor
            Step(M + " flight part menus");
            var ctl = UIPartActionController.Instance;
            ctl.Deselect(true);
            yield return PickAndAttach("fuelTank", h => StackOn(h, EditorLogic.RootPart, port.DockingNode.referenceNode.id), 0, new List<Part>());
            var tank = el.ship.parts.FirstOrDefault(p => p != EditorLogic.RootPart);
            yield return Wait(1, "attach");
            var pod = port.vessel.parts.FirstOrDefault(p => p.CrewCapacity > 0) ?? port.vessel.rootPart;
            yield return OsClick(WorldToScreen(port.part.transform.position), true);
            yield return Wait(1, "menu");
            int afterPort = ctl.windows.Count(w => w != null && w.gameObject.activeInHierarchy);
            yield return OsClick(WorldToScreen(pod.transform.position), true);
            yield return Wait(1, "menu");
            int afterPod = ctl.windows.Count(w => w != null && w.gameObject.activeInHierarchy);
            ctl.SpawnPartActionWindow(EditorLogic.RootPart);
            ctl.SpawnPartActionWindow(port.part);
            yield return Wait(0.5f, "menu");
            int afterCode = ctl.windows.Count(w => w != null && w.gameObject.activeInHierarchy);
            Check(afterPort == 0 && afterPod == 0 && afterCode == 0, M + " flight parts: right-clicking the build port and the construction craft opens no part menu ("
                + afterPort + "/" + afterPod + "/" + afterCode + ")");
            Shot("bf-right-click-port-nothing");
            yield return Wait(1, "screenshot");
            bool tankMenu = false;
            if (tank != null)
            {
                yield return OsClick(WorldToScreen(tank.transform.position), true);
                yield return Wait(1, "menu");
                tankMenu = ctl.windows.Any(w => w != null && w.part == tank && w.gameObject.activeInHierarchy);
                Shot("bf-right-click-design-part");
                yield return Wait(1, "screenshot");
            }
            Check(tankMenu, M + " design parts: right-clicking a design part opens its editor part menu");
            ctl.Deselect(true);

            // ---------------- bug 5: the Shipyard app's build-volume toggle (real clicks)
            Step(M + " app toggle");
            var app = ShipyardApp.Instance;
            if (app != null && !app.IsShowing && app.appLauncherButton != null) { ClickLauncher(app.appLauncherButton); yield return Wait(1.5f, "app"); }
            var tg = app != null ? app.OutlineToggle : null;
            var area = GameObject.Find("KSPShipyard design build area");
            bool isToggle = tg is UnityEngine.UI.Toggle && tg.gameObject.activeInHierarchy && tg.graphic != null;
            bool b0 = area != null && area.activeSelf && tg != null && tg.isOn;
            if (tg != null) ClickUi(tg.gameObject);
            yield return Wait(0.5f, "toggle");
            bool b1 = area != null && !area.activeSelf && tg != null && !tg.isOn;
            Shot("bf-app-toggle-off");
            yield return Wait(1, "screenshot");
            if (tg != null) ClickUi(tg.gameObject);
            yield return Wait(0.5f, "toggle");
            bool b2 = area != null && area.activeSelf && tg != null && tg.isOn && ShipyardScenario.Instance.ShowAreaInEditor;
            Shot("bf-app-toggle-on");
            yield return Wait(1, "screenshot");
            Check(isToggle && b0 && b1 && b2, M + " app: a stock checkbox Toggle hides and shows the build volume (" + isToggle + "/" + b0 + "/" + b1 + "/" + b2 + ")");

            // ---------------- bug 1: close (flight UI back cleanly)
            Step(M + " close");
            EditorHost.Close("bug-fix check");
            blank = 0; frames = 0;
            seq.Length = 0;
            while (EditorHost.Hosting && frames < 3000)
            {
                yield return null;
                frames++;
                bool ed = false, fl = false;
                foreach (var t in EditorHost.UiParents())
                    foreach (Transform c in t)
                    {
                        if (!Visible(c.gameObject)) continue;
                        if (uiBefore.Contains(c.gameObject)) fl = true; else ed = true;
                    }
                if (!ed && !fl) blank++;
                if (seq.Length < 2000) seq.Append(ed ? "E" : "-").Append(fl ? "F" : "-").Append(' ');
                if (frames == 2) Shot("bf-close-frame-02");
            }
            L(M + " close frames: " + seq);
            yield return WaitClosed(M + " close");
            Check(blank == 0, M + " close: no frame without UI while closing (" + blank + " of " + frames + ")");
            Check((fc.transform.position - camPos).magnitude < 0.5f, M + " close: the flight camera is back where it was ("
                + (fc.transform.position - camPos).magnitude.ToString("F2") + " m)");
            yield return Wait(2, "flight");
            Shot("bf-closed");
            yield return Wait(1, "screenshot");
        }
    }
}
