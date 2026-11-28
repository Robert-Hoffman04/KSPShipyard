using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using KSPShipyard;
using UnityEngine;

// 0.1.14 (BF15): KSP's loading screen (LoadingBufferMask) covers the hosted editor's open and close, as between scenes,
// without a scene change. Three cycles with real input: open from the port's part menu, grab a part from the part list,
// Exit with a real click. Every long frame of the open and close must be under the loading screen, and flight must be
// back as it was (camera, UI, input) after it goes.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        struct FrameSample { public int frame; public float dt; public bool visible, hosting, ready; }
        readonly List<FrameSample> samples = new List<FrameSample>();
        bool sampling;
        string coverShot;

        IEnumerator SampleFrames()
        {
            while (sampling)
            {
                bool vis = LoadingCover.Visible;
                samples.Add(new FrameSample { frame = Time.frameCount, dt = Time.unscaledDeltaTime, visible = vis, hosting = EditorHost.Hosting, ready = EditorHost.Ready });
                if (vis && coverShot != null) { Shot(coverShot); coverShot = null; }
                yield return null;
            }
        }

        /// <summary>Every frame longer than 100 ms followed a frame drawn with the loading screen up.</summary>
        void CoverCheck(string tag)
        {
            int shown = samples.Count(s => s.visible);
            var longF = new List<string>();
            int uncovered = 0;
            for (int i = 1; i < samples.Count; i++)
            {
                if (samples[i].dt < 0.1f) continue;
                bool cov = samples[i - 1].visible;
                if (!cov) uncovered++;
                longF.Add($"{samples[i].dt * 1000f:F0} ms {(cov ? "covered" : "UNCOVERED")}{(samples[i].hosting ? (samples[i].ready ? " ready" : " loading") : " closed")}");
            }
            float worstOutside = samples.Where((s, i) => i > 0 && !samples[i - 1].visible).Select(s => s.dt).DefaultIfEmpty(0f).Max();
            L($"{tag}: {samples.Count} frame(s), {shown} under the loading screen; long frames [{string.Join(", ", longF.ToArray())}]; longest frame not under it {worstOutside * 1000f:F0} ms");
            Check(shown >= 3, tag + ": KSP's loading screen was shown (" + shown + " frame(s))");
            Check(uncovered == 0, tag + ": every hitch (frame over 100 ms) is under the loading screen (" + uncovered + " not)");
            Check(!LoadingCover.Visible && !LoadingCover.Up, tag + ": the loading screen is gone afterwards");
        }

        /// <summary>KSP's window-focus lock comes and goes with the OS window focus, not with the editor.</summary>
        static string NoFocusLock(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"flightDriver_ApplicationFocus=0x[0-9A-F]+(, )?", "");

        IEnumerator OsRightDrag(Vector2 from, Vector2 to)
        {
            MoveCursor(from);
            for (int i = 0; i < 5; i++) yield return null;
            Button(RIGHTDOWN);
            for (int i = 0; i < 5; i++) yield return null;
            // Relative moves (raw mouse motion: Unity's Mouse X/Y axes, which VABCamera orbits with).
            var step = (to - from) / 40f;
            for (int i = 1; i <= 40; i++) { mouse_event(0x1, (uint)Mathf.RoundToInt(step.x), (uint)Mathf.RoundToInt(-step.y), 0, UIntPtr.Zero); yield return null; }
            for (int i = 0; i < 5; i++) yield return null;
            Button(RIGHTUP);
            for (int i = 0; i < 10; i++) yield return null;
        }

        IEnumerator Bugfix15(string yardCraft)
        {
            const string M = "BF15";
            yield return NewSandbox("shipyard-dev-bf15");
            Step(M + " construction craft");
            yield return LaunchYard(yardCraft);
            yield return WarpToDay(FlightGlobals.ActiveVessel);
            yield return Wait(4, "settle");
            yield return FocusKsp();
            var ui = KSP.UI.UIMasterController.Instance;
            for (int n = 1; n <= 3; n++)
            {
                string tag = M + " cycle " + n;
                Step(tag + ": open");
                yield return FocusKsp();
                Cam(14, 0.3f, 2.2f);   // OpenByMenu's flight camera
                yield return Wait(2, "flight camera");
                string globalBefore = NoFocusLock(FlightGlobalState());
                samples.Clear(); sampling = true; coverShot = "bf15-" + n + "-open-loading";
                StartCoroutine(SampleFrames());
                yield return OpenByMenu(tag);
                sampling = false;
                yield return null;
                CoverCheck(tag + " open");
                Check(EditorHost.Ready && ui.mainCanvas.enabled && ui.uiCamera.enabled, tag + ": editor ready with its UI shown after the loading screen");
                Shot("bf15-" + n + "-editor");
                yield return Wait(1, "shot");
                var ok = new bool[1];
                yield return GrabFromList(tag, ok);
                Check(ok[0], tag + ": a real click on the part list grabs a part after the loading screen");
                var vab = EditorCamera.Instance != null ? EditorCamera.Instance.GetComponent<VABCamera>() : null;
                float hdg0 = vab != null ? vab.camHdg : 0f;
                yield return OsRightDrag(new Vector2(Screen.width * 0.6f, Screen.height * 0.5f), new Vector2(Screen.width * 0.7f, Screen.height * 0.5f));
                yield return Wait(1, "orbit");
                Check(vab != null && Mathf.Abs(vab.camHdg - hdg0) > 0.01f, tag + ": a real right-drag orbits the editor camera (heading " + hdg0.ToString("F2") + " -> " + (vab != null ? vab.camHdg.ToString("F2") : "-") + ")");

                Step(tag + ": close");
                samples.Clear(); sampling = true; coverShot = "bf15-" + n + "-close-loading";
                StartCoroutine(SampleFrames());
                yield return OsClick(ScreenCenter(EditorLogic.fetch.exitBtn.gameObject), false);
                float t = Time.realtimeSinceStartup;
                while ((EditorHost.Hosting || LoadingCover.Up) && Time.realtimeSinceStartup - t < 30) yield return null;
                yield return Wait(1, "after close");
                sampling = false;
                yield return null;
                Check(!EditorHost.Hosting, tag + ": a real click on Exit closes the editor");
                CoverCheck(tag + " close");
                yield return Wait(2, "flight");
                string globalAfter = NoFocusLock(FlightGlobalState());
                Check(globalAfter == globalBefore, tag + ": flight as before (camera, scenes, locks, cameras, UI)");
                if (globalAfter != globalBefore) L(tag + ": DIFF\n   before: " + globalBefore + "\n   after:  " + globalAfter);
                Check(FlightCamera.fetch.enabled && ui.mainCanvas.enabled && ui.uiCamera.enabled, tag + ": flight camera and UI back");
                Shot("bf15-" + n + "-flight");
                yield return Wait(1, "shot");
            }
            // Flight input after the last close: a real Escape opens and closes the pause menu.
            yield return OsKey(KeyCode.Escape);
            yield return Wait(1.5f, "pause menu");
            bool menu = PauseMenu.exists && PauseMenu.isOpen;
            yield return OsKey(KeyCode.Escape);
            yield return Wait(1.5f, "pause menu closed");
            Check(menu && !(PauseMenu.exists && PauseMenu.isOpen), M + ": flight input works after closing (real Escape opens and closes the pause menu)");
            L(M + " loading screen: " + string.Join(" | ", LoadingCover.History.ToArray()));
        }
    }
}
