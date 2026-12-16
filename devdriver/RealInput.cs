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

// Real OS input helpers (user32 through Wine) shared by the in-game suites.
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

        [DllImport("user32.dll")] static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

        /// <summary>A real key press (OS key down, a few frames, up) for a letter KeyCode.</summary>
        IEnumerator OsKey(KeyCode k)
        {
            byte vk = (byte)(k >= KeyCode.A && k <= KeyCode.Z ? 'A' + (k - KeyCode.A) : (int)k);
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            for (int i = 0; i < 3; i++) yield return null;
            keybd_event(vk, 0, 2, UIntPtr.Zero);
            for (int i = 0; i < 4; i++) yield return null;
        }

        IEnumerator PawButton(Func<Vector3, Vector2> toScreen, Part p, Func<string, bool> match, string tag, List<string> result, bool keepOpen = false)
        {
            result.Clear();
            var ctl = UIPartActionController.Instance;
            UIPartActionWindow w = null;
            // The cursor on the part: points over its colliders, found the way the mouse picks parts (a ray from the camera).
            var cam3 = HighLogic.LoadedSceneIsEditor ? EditorLogic.fetch.editorCamera : FlightCamera.fetch.mainCamera;
            Vector2? at = null;
            Physics.SyncTransforms();
            foreach (var col in p.GetComponentsInChildren<Collider>().Where(c => c.enabled && c.GetComponentInParent<Part>() == p))
            {
                // Points across the collider's bounds (a thin leg strut can be missed at its bounds' centre, which may lie in
                // the tank behind it), each kept only if the mouse's ray there really hits this part first.
                var bb = col.bounds;
                for (int k = 0; k < 125 && at == null; k++)
                {
                    var wp = bb.center + Vector3.Scale(bb.extents, new Vector3((k % 5 - 2) / 2.5f, (k / 5 % 5 - 2) / 2.5f, (k / 25 - 2) / 2.5f));
                    var sp = (Vector2)cam3.WorldToScreenPoint(wp);
                    if (sp.x < 0 || sp.y < 0 || sp.x >= Screen.width || sp.y >= Screen.height) continue;
                    if (Solid(cam3, sp, p)) at = sp;
                }
                if (at != null) break;
            }
            if (at == null)
            {
                // No collider-centred point: scan the part's on-screen rectangle (its meshes' bounds) for a pixel whose ray hits it.
                var rs = p.GetComponentsInChildren<Renderer>().Where(r => r.enabled && r.GetComponentInParent<Part>() == p && !(r is ParticleSystemRenderer)).ToList();
                if (rs.Count > 0)
                {
                    var bb = rs[0].bounds; foreach (var r in rs) bb.Encapsulate(r.bounds);
                    Vector2 mn = new Vector2(float.MaxValue, float.MaxValue), mx = new Vector2(float.MinValue, float.MinValue);
                    for (int k = 0; k < 8; k++)
                    {
                        var sp = (Vector2)cam3.WorldToScreenPoint(bb.center + Vector3.Scale(bb.extents, new Vector3((k & 1) * 2 - 1, (k >> 1 & 1) * 2 - 1, (k >> 2 & 1) * 2 - 1)));
                        mn = Vector2.Min(mn, sp); mx = Vector2.Max(mx, sp);
                    }
                    for (int k = 0; k < 400 && at == null; k++)
                    {
                        var sp = new Vector2(Mathf.Lerp(mn.x, mx.x, (k % 20 + 0.5f) / 20f), Mathf.Lerp(mn.y, mx.y, (k / 20 + 0.5f) / 20f));
                        if (Solid(cam3, sp, p)) at = sp;
                    }
                }
                {
                    var c0 = (Vector2)cam3.WorldToScreenPoint(PartPoint(p));
                    var hits = Physics.RaycastAll(cam3.ScreenPointToRay(c0), 5000f, ~0).OrderBy(h => h.distance).Select(h => h.collider.name + "@" + (h.collider.GetComponentInParent<Part>() != null ? h.collider.GetComponentInParent<Part>().partInfo.name : "-") + ":" + h.distance.ToString("F1")).ToArray();
                    L("BF5 " + tag + ": ray at the part's centre " + c0 + " hits [" + string.Join(", ", hits) + "]; camera " + cam3.name + " at " + cam3.transform.position);
                }
                L("BF5 " + tag + ": " + p.partInfo.name + " colliders [" + string.Join(",", p.GetComponentsInChildren<Collider>(true).Select(c => c.name + (c.enabled && c.gameObject.activeInHierarchy ? "" : "(off)") + ":" + c.gameObject.layer).ToArray()) + "]; screen-rect scan hit " + (at != null));
            }
            for (int attempt = 0; attempt < 2 && w == null; attempt++)
            {
                if (attempt > 0) { ctl.Deselect(true); yield return Wait(0.5f, "menu closed"); }
                yield return OsClick(at ?? toScreen(PartPoint(p)), true);
                yield return Wait(1f, "part menu");
                w = ctl != null ? ctl.windows.Find(x => x != null && x.part == p) : null;
            }
            if (w == null) { L("BF5 " + tag + ": no part menu for " + p.partInfo.name + " after a right-click at " + (at != null ? at.Value.ToString() : "the part's centre (no ray hit it)") + "; menus open [" + string.Join(",", ctl.windows.Where(x => x != null && x.part != null).Select(x => x.part.partInfo.name).ToArray()) + "]"); yield break; }
            for (int i = 0; i < 30 && w.ListItems.Count == 0; i++) yield return null;
            UIPartActionButton hit = null;
            var seen = new List<string>();
            foreach (var it in w.ListItems)
            {
                if (it == null || !it.gameObject.activeInHierarchy) continue;
                var t = Texts(it).Trim();
                seen.Add(t);
                if (hit == null && it is UIPartActionButton b && match(t)) hit = b;
            }
            L("BF5 " + tag + ": part menu of " + p.partInfo.name + " [" + string.Join(" || ", seen.ToArray()) + "]; button " + (hit != null ? Texts(hit).Trim() : "none"));
            if (hit != null) { result.Add(Texts(hit).Trim()); yield return OsClick(ScreenCenter(hit.button.gameObject), false); }
            yield return Wait(0.5f, "menu click");
            if (keepOpen) yield break;
            ctl.Deselect(true);
            yield return null;
        }

        /// <summary>The mouse's ray at this pixel and at pixels 8 px around it all hit the part first (a point well inside it on
        /// screen, not on an edge where a slightly different picking ray would miss).</summary>
        static bool Solid(Camera cam, Vector2 sp, Part p)
        {
            for (int k = 0; k < 9; k++)
            {
                var q = sp + new Vector2((k % 3 - 1) * 8, (k / 3 - 1) * 8);
                if (!Physics.Raycast(cam.ScreenPointToRay(q), out var rh, 5000f, ~0) || rh.collider.GetComponentInParent<Part>() != p) return false;
            }
            return true;
        }

        /// <summary>The middle of the part's own meshes (its transform can sit inside the parent's collider).</summary>
        static Vector3 PartPoint(Part p)
        {
            var rs = p.GetComponentsInChildren<Renderer>().Where(r => r.enabled && r.GetComponentInParent<Part>() == p && !(r is ParticleSystemRenderer)).ToList();
            if (rs.Count == 0) return p.transform.position;
            var b = rs[0].bounds; foreach (var r in rs) b.Encapsulate(r.bounds);
            return b.center;
        }
    }
}
