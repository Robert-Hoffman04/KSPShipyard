using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using KSP.UI.Screens;
using KSPShipyard;
using UnityEngine;

// Bug-fix pass 3 (user's hand-play list): the cargo panel closed from the first frame, part orientation and WASDQE axes
// relative to the port like the VAB, part icons lit like stock, picking up dropped loose parts, SolidFuel costing 2x its units in Ore. Each is measured in the stock VAB first, then in the hosted editor,
// with real OS mouse and keyboard input.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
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

        sealed class EditorRef
        {
            public Quaternion defaultRot;
            public readonly Dictionary<string, Vector3> axes = new Dictionary<string, Vector3>();
            public readonly Dictionary<string, float> angles = new Dictionary<string, float>();
            public float opacity = -1;
            public Color icons;
            public Vector2 cargoPos;
            public string cargoState;
            public bool repick;
        }

        static readonly int OpacityId = Shader.PropertyToID("_Opacity");

        static float HeldOpacity(Part p)
        {
            var mpb = new MaterialPropertyBlock();
            foreach (var r in p.GetComponentsInChildren<MeshRenderer>())
            {
                if (!r.enabled) continue;
                r.GetPropertyBlock(mpb);
                if (!mpb.isEmpty) return mpb.GetFloat(OpacityId);
            }
            return -1;
        }

        static Color iconMean;

        /// <summary>Mean colour of the visible part icons' screen rects.</summary>
        IEnumerator IconMean()
        {
            yield return new WaitForEndOfFrame();
            var tex = ScreenCapture.CaptureScreenshotAsTexture();
            var px = tex.GetPixels32();
            long r = 0, g = 0, b = 0; int n = 0;
            foreach (var icon in FindObjectsOfType<EditorPartIcon>().Where(i => i.gameObject.activeInHierarchy).Take(12))
            {
                var rt = icon.transform as RectTransform;
                var canvas = icon.GetComponentInParent<Canvas>();
                var cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
                var c = new Vector3[4];
                rt.GetWorldCorners(c);
                Vector2 a = RectTransformUtility.WorldToScreenPoint(cam, c[0]), z = RectTransformUtility.WorldToScreenPoint(cam, c[2]);
                for (int y = Mathf.Max(0, (int)a.y); y < Mathf.Min(tex.height, (int)z.y); y += 2)
                    for (int x = Mathf.Max(0, (int)a.x); x < Mathf.Min(tex.width, (int)z.x); x += 2)
                    { var p = px[y * tex.width + x]; r += p.r; g += p.g; b += p.b; n++; }
            }
            Destroy(tex);
            iconMean = n == 0 ? Color.black : new Color(r / (255f * n), g / (255f * n), b / (255f * n));
        }

        static float Lum(Color c) => 0.3f * c.r + 0.59f * c.g + 0.11f * c.b;

        /// <summary>The measurements shared by the stock VAB and the hosted editor (tag "stock" or "hosted").</summary>
        IEnumerator EditorMeasure(string M, string tag, EditorRef res)
        {
            var el = EditorLogic.fetch;
            var panels = EditorPanels.Instance;
            if (panels != null && panels.cargo != null) { res.cargoPos = panels.cargo.panelTransform.anchoredPosition; res.cargoState = panels.cargo.State; }
            L(M + " " + tag + ": cargo panel " + res.cargoState + " at " + res.cargoPos + "; vesselRotation " + el.vesselRotation.eulerAngles);

            // part icons
            yield return IconMean();
            res.icons = iconMean;
            L(M + " " + tag + ": part icons mean colour " + C(iconMean) + " lum " + Lum(iconMean).ToString("F3"));
            Shot("bf3-" + tag + "-partlist");
            yield return Wait(1, "screenshot");

            // pick a tank with a real click on its icon, held over empty space
            var icon = FindObjectsOfType<EditorPartIcon>().FirstOrDefault(i => i.gameObject.activeInHierarchy && !i.isGrey && i.partInfo != null);
            Vector2 empty = new Vector2(Screen.width * 0.8f, Screen.height * 0.55f);
            if (icon == null) { Check(false, M + " " + tag + ": no part icon"); yield break; }
            yield return OsClick(ScreenCenter(icon.gameObject), false);
            MoveCursor(empty);
            for (int i = 0; i < 15; i++) yield return null;
            var held = EditorLogic.SelectedPart;
            if (held == null) { Check(false, M + " " + tag + ": the icon click held nothing"); yield break; }
            Quaternion inv = Quaternion.Inverse(el.vesselRotation);
            res.defaultRot = inv * held.transform.rotation;
            res.opacity = HeldOpacity(held);
            L(M + " " + tag + ": held " + held.partInfo.name + " default rotation (editor frame) " + res.defaultRot.eulerAngles + ", opacity " + res.opacity
                + ", shaders " + string.Join(",", held.GetComponentsInChildren<MeshRenderer>().Select(r => r.sharedMaterial != null ? r.sharedMaterial.shader.name : "-").Distinct().ToArray()));
            Shot("bf3-" + tag + "-held");
            yield return Wait(1, "screenshot");

            // WASDQE: real key presses, rotation about each axis in the editor frame
            var keys = new[] { ("W", GameSettings.Editor_pitchDown), ("S", GameSettings.Editor_pitchUp), ("A", GameSettings.Editor_yawLeft),
                ("D", GameSettings.Editor_yawRight), ("Q", GameSettings.Editor_rollLeft), ("E", GameSettings.Editor_rollRight) };
            foreach (var (name, kb) in keys)
            {
                Quaternion r0 = inv * held.transform.rotation;
                yield return OsKey(kb.primary.code);
                for (int i = 0; i < 4; i++) yield return null;
                Quaternion r1 = inv * held.transform.rotation;
                (r1 * Quaternion.Inverse(r0)).ToAngleAxis(out float ang, out Vector3 axis);
                if (ang > 180) { ang = 360 - ang; axis = -axis; }
                res.axes[name] = axis; res.angles[name] = ang;
                L(M + " " + tag + ": key " + name + " (" + kb.primary.code + ") rotates " + ang.ToString("F1") + " deg about " + axis.ToString("F2"));
            }
            Shot("bf3-" + tag + "-rotated");
            yield return Wait(1, "screenshot");
        }

        /// <summary>A screen point whose camera ray hits the part's own collider (a ring part's centre is empty), else its centre.</summary>
        static Vector2 PointOnPart(Part p)
        {
            var cam = EditorHost.Hosting && FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : EditorLogic.fetch.editorCamera;
            Vector2 c = cam.WorldToScreenPoint(p.transform.position);
            var cols = p.GetComponentsInChildren<Collider>().Where(x => x.enabled && !x.isTrigger).ToArray();
            for (int r = 0; r <= 300; r += 10)
                for (int a = 0; a < 360; a += r == 0 ? 360 : 30)
                {
                    var dir = new Vector2(Mathf.Cos(a * Mathf.Deg2Rad), Mathf.Sin(a * Mathf.Deg2Rad));
                    bool Hits(Vector2 q) => Physics.Raycast(cam.ScreenPointToRay(q), out var hit, 5000f, ~0, QueryTriggerInteraction.Ignore) && cols.Contains(hit.collider);
                    // Well inside the part, not on its edge: the next point out along the same line must hit it too.
                    if (Hits(c + dir * r) && Hits(c + dir * (r + 20))) return c + dir * (r + 10);
                }
            return c;
        }

        /// <summary>Drop the held part unattached (real click on empty space), then a real click on it picks it up again.</summary>
        IEnumerator DropAndRepick(string M, string tag, EditorRef res)
        {
            var held = EditorLogic.SelectedPart;
            if (held == null) { res.repick = false; yield break; }
            Vector2 empty = new Vector2(Screen.width * 0.8f, Screen.height * 0.55f);
            MoveCursor(empty);
            for (int i = 0; i < 10; i++) yield return null;
            yield return OsClick(empty, false);
            yield return Wait(1, "dropped");
            bool dropped = EditorLogic.SelectedPart == null && held != null && held.gameObject.activeInHierarchy && held.parent == null;
            float dropOpacity = held != null ? HeldOpacity(held) : -1;
            L(M + " " + tag + ": dropped " + dropped + " (loose part opacity " + dropOpacity + ")");
            Shot("bf3-" + tag + "-dropped-loose");
            yield return Wait(1, "screenshot");
            if (held != null) yield return OsClick(PointOnPart(held), false);
            for (int i = 0; i < 10; i++) yield return null;
            res.repick = dropped && EditorLogic.SelectedPart == held;
            L(M + " " + tag + ": loose part at screen " + PointOnPart(held)
                + ", selected now " + (EditorLogic.SelectedPart != null ? EditorLogic.SelectedPart.partInfo.name : "none") + ", state " + EditorLogic.fetch.EditorConstructionMode);
            L(M + " " + tag + ": real click on the loose part picks it up again: " + res.repick);
            if (EditorLogic.SelectedPart != null) { EditorPartList.Instance.TapBackground(); for (int i = 0; i < 10; i++) yield return null; }
        }

        IEnumerator Bugfix3(string yardCraft)
        {
            const string M = "BF3";
            // ---------------- the stock VAB: reference measurements
            Step(M + " stock VAB");
            stockEditorVisit = true;
            EditorDriver.StartEditor(EditorFacility.VAB);
            yield return WaitScene(GameScenes.EDITOR);
            yield return Wait(6, "editor");
            var stock = new EditorRef();
            L(M + " stock: render state " + EditorHost.RenderDump());
            // Wernher's first-visit welcome dialog takes the clicks: dismiss it with a real click on "Got it!".
            var kspWin = FindWindow(null, "Kerbal Space Program");
            if (kspWin != IntPtr.Zero) { window = kspWin; SetForegroundWindow(kspWin); }
            L(M + " window " + kspWin + " active " + GetActiveWindow());
            yield return Wait(1, "focus");
            var gotIt = FindObjectsOfType<TMPro.TextMeshProUGUI>().FirstOrDefault(t => t.isActiveAndEnabled && t.text != null && t.text.Contains("Got it"));
            if (gotIt != null) { yield return OsClick(ScreenCenter(gotIt.gameObject), false); yield return Wait(2, "dialog");
                if (gotIt != null && gotIt.isActiveAndEnabled)
                {
                    L(M + " stock: the real click missed the dialog; clicking its button through the UI pointer path");
                    var btn = gotIt.GetComponentInParent<UnityEngine.UI.Button>();
                    ClickUi(btn != null ? btn.gameObject : gotIt.gameObject);
                    yield return Wait(2, "dialog");
                }
            }
            L(M + " stock: welcome dialog " + (gotIt != null ? "dismissed" : "not shown"));
            // A root first (the first part placed is the root in stock), so the next part can be dropped loose.
            yield return OsClick(ScreenCenter(FindObjectsOfType<EditorPartIcon>().First(i => i.gameObject.activeInHierarchy && !i.isGrey).gameObject), false);
            MoveCursor(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f));
            for (int i = 0; i < 20; i++) yield return null;
            yield return OsClick(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f), false);
            yield return Wait(1, "root placed");
            if (EditorLogic.SelectedPart != null) { yield return OsClick(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f), false); yield return Wait(1, "root placed"); }
            L(M + " stock: root held after placing: " + (EditorLogic.SelectedPart != null));
            L(M + " stock: locks " + string.Join(", ", InputLockManager.lockStack.Keys.ToArray()) + "; root " + (EditorLogic.RootPart != null ? EditorLogic.RootPart.partInfo.name : "none"));
            yield return EditorMeasure(M, "stock", stock);
            yield return DropAndRepick(M, "stock", stock);
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            stockEditorVisit = false;
            yield return Wait(3, "space center");

            // ---------------- hosted
            Step(M + " hosted open");
            yield return LaunchYard(yardCraft);
            var port = Port();
            yield return Wait(2, "port refresh");
            Cam(14, 0.3f, 2.2f);
            yield return Wait(3, "flight camera");
            port.DesignCraftHere();
            // Frame by frame (end of frame = what was drawn): the cargo panel from the first frame the editor UI exists.
            int frames = 0, edFrames = 0, off = 0;
            var seq = new System.Text.StringBuilder();
            float t0 = Time.realtimeSinceStartup;
            int readyAt = -1;
            while (Time.realtimeSinceStartup - t0 < 80)
            {
                yield return new WaitForEndOfFrame();
                frames++;
                var panels = EditorPanels.Instance;
                if (panels != null && panels.cargo != null && panels.cargo.gameObject.activeInHierarchy)
                {
                    edFrames++;
                    var pos = panels.cargo.panelTransform.anchoredPosition;
                    bool atClosed = (pos - stock.cargoPos).magnitude < 1f;
                    if (!atClosed) off++;
                    if (seq.Length < 2500) seq.Append(pos.x.ToString("F0")).Append(',').Append(pos.y.ToString("F0")).Append(' ');
                    if (edFrames <= 3) Shot("bf3-hosted-open-frame-" + edFrames.ToString("00"));
                }
                if (EditorHost.Ready && readyAt < 0) readyAt = frames;
                if (readyAt > 0 && frames - readyAt > 60) break;
                yield return null;
            }
            L(M + " cargo panel position per drawn frame: " + seq + "; panel moves while opening: " + string.Join(", ", EditorHost.OpeningPanelMoves.ToArray()));
            yield return WaitReady(M + " open");
            Check(edFrames > 0 && off == 0, M + " cargo panel: closed (stock's " + stock.cargoState + " at " + stock.cargoPos + ") in every drawn frame from the first ("
                + off + " of " + edFrames + " frames elsewhere)");
            var hosted = new EditorRef();
            yield return EditorMeasure(M, "hosted", hosted);

            // ---------------- checks against stock
            Check(Lum(hosted.icons) > 0.6f * Lum(stock.icons) && Lum(hosted.icons) < 1.4f * Lum(stock.icons)
                && Mathf.Abs(hosted.icons.b / Mathf.Max(0.01f, hosted.icons.r) - stock.icons.b / Mathf.Max(0.01f, stock.icons.r)) < 0.25f,
                M + " part icons: lit like stock (hosted " + C(hosted.icons) + " vs stock " + C(stock.icons) + "; cameras " + string.Join(",", EditorHost.IconLighting.Cameras.ToArray()) + ")");
            float rotDiff = Quaternion.Angle(hosted.defaultRot, stock.defaultRot);
            Check(rotDiff < 2f, M + " default orientation: a part from the list faces as in the VAB relative to the port (" + rotDiff.ToString("F1") + " deg from stock)");
            bool axesOk = stock.axes.Count == 6 && hosted.axes.Count == 6;
            var axisText = new List<string>();
            foreach (var k in stock.axes.Keys)
            {
                if (!hosted.axes.ContainsKey(k)) { axesOk = false; continue; }
                float d = Vector3.Angle(stock.axes[k], hosted.axes[k]);
                bool ok = stock.angles[k] > 1 && Mathf.Abs(stock.angles[k] - hosted.angles[k]) < 1f && d < 2f;
                axesOk &= ok;
                axisText.Add(k + " " + hosted.angles[k].ToString("F0") + "@" + hosted.axes[k].ToString("F1") + (ok ? "" : " (stock " + stock.angles[k].ToString("F0") + "@" + stock.axes[k].ToString("F1") + ")"));
            }
            Check(axesOk, M + " WASDQE: real key presses rotate about the VAB's axes in the port frame like stock (" + string.Join("; ", axisText.ToArray()) + ")");
            yield return DropAndRepick(M, "hosted", hosted);
            Check(stock.repick && hosted.repick, M + " loose parts: a part dropped unattached is picked up again by a real click, as in stock (" + hosted.repick + ", stock " + stock.repick + ")");

            // ---------------- SolidFuel → Ore ×2
            Step(M + " SRB cost");
            string srb = new[] { "solidBooster.sm.v2", "solidBooster.sm", "solidBooster.v2", "solidBooster" }.FirstOrDefault(n => PartLoader.getPartInfoByName(n) != null);
            var made = new List<Part>();
            yield return PickAndAttach(srb, h => StackOn(h, EditorLogic.RootPart, port.DockingNode.referenceNode.id), 0, made);
            yield return Wait(1.5f, "cost");
            var s = DesignSession.Instance;
            double sf = s.Cost.Contained.TryGetValue("SolidFuel", out var v) ? v : 0;
            double mat = s.Cost.Materials.TryGetValue("Ore", out var mo) ? mo : 0;
            double ore = s.Cost.Total.TryGetValue("Ore", out var to) ? to : 0;
            var app = ShipyardApp.Instance;
            if (app != null && !app.IsShowing && app.appLauncherButton != null) { ClickLauncher(app.appLauncherButton); yield return Wait(1.5f, "app"); }
            app?.Refresh();
            string text = app != null ? app.Text : "";
            L(M + " app text: " + text.Replace("\n", " | "));
            Check(sf > 0 && !s.Cost.Total.ContainsKey("SolidFuel") && Math.Abs(ore - (mat + 2 * sf)) < 1e-3 && !s.BlockReasons.Any(r => r.Contains(ShipyardApp.ResName("SolidFuel")))
                && text.Contains(ShipyardApp.ResName("SolidFuel") + " → Ore (2×)"),
                M + " SolidFuel: the " + srb + "'s " + sf.ToString("F1") + " SolidFuel isn't taken; it costs " + (2 * sf).ToString("F1") + " Ore on top of " + mat.ToString("F1")
                + " Ore material (total Ore " + ore.ToString("F1") + "), shown as 'SolidFuel → Ore (2×)'");
            Shot("bf3-hosted-srb-cost");
            yield return Wait(1.5f, "screenshot");

            EditorHost.Close("bug-fix 3 check");
            yield return WaitClosed(M + " close");
            yield return Wait(2, "flight");
            L(M + " results:\n  " + string.Join("\n  ", m4Results.ToArray()));
        }
    }
}
