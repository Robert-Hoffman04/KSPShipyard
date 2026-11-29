using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>
    /// KSP's own scene-transition loading screen (LoadingBufferMask: its camera, the loading picture and tip text, and the UI
    /// hidden) shown over the hosted editor's open and close, which hitch for a moment (the editor scene's load and first
    /// frames, its unload), without any scene change. Shown and hidden exactly as KSP shows it between scenes.
    /// </summary>
    public static class LoadingCover
    {
        private static void Log(string s) => Debug.Log($"[{ShipyardVersion.Name}] loading screen: {s}");

        private static readonly FieldInfo instanceF = AccessTools.Field(typeof(LoadingBufferMask), "Instance");
        private static readonly MethodInfo showM = AccessTools.Method(typeof(LoadingBufferMask), "Show");
        private static readonly MethodInfo hideM = AccessTools.Method(typeof(LoadingBufferMask), "Hide");

        private static LoadingBufferMask Mask => instanceF != null ? instanceF.GetValue(null) as LoadingBufferMask : null;

        /// <summary>The cover is up (shown by us and not hidden yet).</summary>
        public static bool Up { get; private set; }
        /// <summary>The stock loading screen is visible (its camera renders the loading picture).</summary>
        public static bool Visible { get { var m = Mask; return m != null && m.camera != null && m.camera.enabled && m.loadingObject != null && m.loadingObject.activeInHierarchy; } }
        /// <summary>Frames rendered with the cover up, and the longest of them (seconds), since the last Show.</summary>
        public static int Frames { get; private set; }
        public static float LongestFrame { get; private set; }
        /// <summary>Longest frame after the cover went (seconds), measured for a moment after Hide.</summary>
        public static float LongestAfter { get; private set; }
        public static readonly List<string> History = new List<string>();

        private static bool uiWasHidden;
        private static string why;
        private static Watcher watcher;

        /// <summary>Shows the stock loading screen now; it is drawn from this frame's render on.</summary>
        public static void Show(string reason)
        {
            var m = Mask;
            if (m == null || showM == null) { Log("no LoadingBufferMask; not shown (" + reason + ")"); return; }
            var ui = KSP.UI.UIMasterController.Instance;
            if (!Up) uiWasHidden = ui != null && ui.uiCamera != null && !ui.uiCamera.enabled;
            why = reason;
            showM.Invoke(m, null);
            Cover(m);
            Up = true;
            Frames = 0;
            LongestFrame = 0f;
            Watch();
            watcher.StopAllCoroutines();
            Log("shown (" + reason + "); " + State());
        }

        /// <summary>Hides it once frames are back to normal: a few short frames in a row (at least minFrames, at most maxSeconds).</summary>
        public static void HideWhenSettled(int minFrames = 10, float maxSeconds = 1.5f)
        {
            if (!Up) return;
            Watch();
            watcher.StopAllCoroutines();
            watcher.StartCoroutine(watcher.Settle(minFrames, maxSeconds));
        }

        public static string State()
        {
            var m = Mask;
            if (m == null) return "no LoadingBufferMask";
            var c = m.camera;
            return $"mask '{m.name}' active {m.gameObject.activeInHierarchy}; camera {(c != null ? c.name + " enabled " + c.enabled + " active " + c.gameObject.activeInHierarchy + " depth " + c.depth + " mask 0x" + c.cullingMask.ToString("X") + " clear " + c.clearFlags : "none")}; "
                + $"picture {(m.loadingObject != null ? m.loadingObject.name + " self " + m.loadingObject.activeSelf + " inHierarchy " + m.loadingObject.activeInHierarchy + " layer " + m.loadingObject.layer : "none")}";
        }

        public static void HideNow()
        {
            if (!Up) return;
            var m = Mask;
            Uncover(m);
            if (m != null && hideM != null) hideM.Invoke(m, null);
            // LoadingBufferMask.Hide shows the UI again: the player's hidden UI (F2) stays hidden.
            var ui = KSP.UI.UIMasterController.Instance;
            if (uiWasHidden && ui != null) ui.HideUI();
            Up = false;
            string line = $"hidden ({why}) after {Frames} frame(s), longest frame under it {LongestFrame * 1000f:F0} ms";
            History.Add(line);
            if (History.Count > 40) History.RemoveAt(0);
            Log(line);
            Watch();
            watcher.StartCoroutine(watcher.After());
        }

        // Stock draws the loading screen with its own camera, so other UI (overlay canvases, IMGUI windows from mods) is
        // drawn over it. While the cover is up its camera renders into a texture that is drawn last of all, in IMGUI at the
        // front-most depth, so nothing is drawn on top of it.
        private static RenderTexture rt;
        private static Texture2D black;

        private static void Cover(LoadingBufferMask m)
        {
            if (m == null || m.camera == null) return;
            if (rt == null || rt.width != Screen.width || rt.height != Screen.height)
            {
                if (rt != null) { m.camera.targetTexture = null; rt.Release(); Object.Destroy(rt); }
                rt = new RenderTexture(Screen.width, Screen.height, 24) { name = "KSPShipyard loading screen" };
            }
            m.camera.targetTexture = rt;
        }

        private static void Uncover(LoadingBufferMask m)
        {
            if (m != null && m.camera != null && m.camera.targetTexture == rt) m.camera.targetTexture = null;
        }

        private static void Watch()
        {
            if (watcher != null) return;
            var go = new GameObject("KSPShipyard loading screen");
            Object.DontDestroyOnLoad(go);
            watcher = go.AddComponent<Watcher>();
        }

        private class Watcher : MonoBehaviour
        {
            private void Update()
            {
                if (!Up) return;
                Frames++;
                if (Frames == 2) Log("drawn: " + State());
                if (Frames > 1) LongestFrame = Mathf.Max(LongestFrame, Time.unscaledDeltaTime);
                if (Frames > 1 && Time.unscaledDeltaTime > 0.05f) Log($"long frame under it: frame {Frames} took {Time.unscaledDeltaTime * 1000f:F0} ms ({why}{(EditorHost.Hosting ? (EditorHost.Ready ? ", editor ready" : ", editor not ready") : ", closed")})");
                // A real scene change takes the loading screen over (LoadingBufferMask's own handling).
                if (HighLogic.LoadedScene != GameScenes.FLIGHT) { Up = false; StopAllCoroutines(); Log("scene changed; stock handles the loading screen"); }
            }

            private void OnGUI()
            {
                GUI.depth = int.MinValue;
                if (!Up || rt == null || Event.current.type != EventType.Repaint) return;
                if (black == null) { black = new Texture2D(1, 1); black.SetPixel(0, 0, Color.black); black.Apply(); }
                var r = new Rect(0, 0, Screen.width, Screen.height);
                GUI.DrawTexture(r, black);
                GUI.DrawTexture(r, rt, ScaleMode.StretchToFill, false);
            }

            public IEnumerator Settle(int minFrames, float maxSeconds)
            {
                float t0 = Time.realtimeSinceStartup;
                int n = 0, calm = 0;
                while (Up)
                {
                    yield return null;
                    n++;
                    calm = Time.unscaledDeltaTime < 0.05f ? calm + 1 : 0;
                    if ((n >= minFrames && calm >= 5) || Time.realtimeSinceStartup - t0 > maxSeconds) break;
                }
                if (Up) HideNow();
            }

            public IEnumerator After()
            {
                LongestAfter = 0f;
                float t0 = Time.realtimeSinceStartup;
                yield return null;
                while (Time.realtimeSinceStartup - t0 < 2f && !Up)
                {
                    LongestAfter = Mathf.Max(LongestAfter, Time.unscaledDeltaTime);
                    if (Time.unscaledDeltaTime > 0.05f) Log($"long frame after it went: {Time.unscaledDeltaTime * 1000f:F0} ms, {Time.realtimeSinceStartup - t0:F2} s after");
                    yield return null;
                }
                if (!Up) Log($"longest frame in the 2 s after it went: {LongestAfter * 1000f:F0} ms");
            }
        }
    }
}
