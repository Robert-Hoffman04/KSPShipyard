using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using KSPShipyard;
using UnityEngine;

// Frame times in flight, in the hosted editor, and in it with one thing turned off at a time. Run with shipyard-dev-perf.
public partial class ShipyardDevDriver
{
    sealed class FixedCounter : MonoBehaviour { public int n; void FixedUpdate() => n++; }

    partial class Runner
    {
        FixedCounter fixedCounter;

        IEnumerator PerfMeasure(string tag, Action each = null, float secs = 4)
        {
            for (int i = 0; i < 20; i++) { each?.Invoke(); yield return null; }
            var ms = new List<float>();
            float t0 = Time.realtimeSinceStartup; fixedCounter.n = 0; int gc = GC.CollectionCount(0);
            while (Time.realtimeSinceStartup - t0 < secs) { each?.Invoke(); yield return null; ms.Add(Time.unscaledDeltaTime * 1000); }
            var o = ms.OrderBy(x => x).ToList();
            L($"PERF {tag}: avg {ms.Average():F2} ms, median {o[o.Count / 2]:F2}, p99 {o[(int)(o.Count * .99f)]:F1}, frames {ms.Count}, fixed/frame {(float)fixedCounter.n / ms.Count:F2}, gc {GC.CollectionCount(0) - gc}");
        }

        IEnumerator Perf(string craft)
        {
            Step("PERF");
            yield return LaunchYard(craft);
            fixedCounter = gameObject.AddComponent<FixedCounter>();
            QualitySettings.vSyncCount = 0; Application.targetFrameRate = -1;
            yield return Wait(8, "settle");
            yield return PerfMeasure("flight");
            foreach (var c in Camera.allCameras.OrderBy(c => c.depth)) L($"PERF flight camera {c.name} mask 0x{c.cullingMask:X} depth {c.depth}");
            L("PERF autoSyncTransforms in flight " + Physics.autoSyncTransforms + ", ambient " + RenderSettings.ambientMode + ", reflection " + RenderSettings.defaultReflectionMode);
            yield return PerfLoop("flight");
            yield return OpenByMenu("PERF");
            yield return Wait(8, "settle");
            QualitySettings.vSyncCount = 0; Application.targetFrameRate = -1;
            foreach (var c in Camera.allCameras.OrderBy(c => c.depth)) L($"PERF hosted camera {c.name} mask 0x{c.cullingMask:X} depth {c.depth}");
            L("PERF icon lighting cameras: " + string.Join(", ", EditorHost.IconLighting.Cameras.ToArray()));
            yield return PerfMeasure("hosted");
            yield return PerfLoop("hosted");
            Physics.autoSimulation = true;
            yield return PerfMeasure("hosted, physics simulating", null, 2);
            Physics.autoSimulation = false;
            var hid = new List<GameObject>();
            foreach (var c in EditorHost.UiParents()) { c.gameObject.SetActive(false); hid.Add(c.gameObject); }
            yield return PerfMeasure("hosted, all UI canvases inactive", null, 2);
            foreach (var g in hid) g.SetActive(true);
            foreach (var c in FindObjectsOfType<Canvas>().Where(c => c.isRootCanvas && c.enabled).ToList())
            { c.enabled = false; yield return PerfMeasure("hosted, canvas off " + c.name, null, 0.7f); c.enabled = true; }
            var objs = EditorHost.Scene.GetRootGameObjects().Where(g => g.activeSelf && !g.name.Contains("EditorLogic") && !g.name.StartsWith("KSPShipyard")).ToList();
            foreach (var g in objs) { g.SetActive(false); yield return PerfMeasure("hosted, editor root off " + g.name, null, 0.7f); if (g != null) g.SetActive(true); }
        }

        static readonly Dictionary<MethodBase, long[]> prof = new Dictionary<MethodBase, long[]>();
        static void ProfPre(out long __state) => __state = System.Diagnostics.Stopwatch.GetTimestamp();
        static void ProfPost(MethodBase __originalMethod, long __state)
        {
            if (prof.TryGetValue(__originalMethod, out var a)) { a[0] += System.Diagnostics.Stopwatch.GetTimestamp() - __state; a[1]++; }
        }
        IEnumerator PerfProfile(string tag)
        {
            var h = new Harmony("perf");
            var pre = new HarmonyMethod(typeof(Runner).GetMethod(nameof(ProfPre), BindingFlags.NonPublic | BindingFlags.Static)) { priority = Priority.First };
            var post = new HarmonyMethod(typeof(Runner).GetMethod(nameof(ProfPost), BindingFlags.NonPublic | BindingFlags.Static)) { priority = Priority.Last };
            var names = new HashSet<string> { "Update", "LateUpdate", "FixedUpdate", "OnGUI", "OnPreCull", "OnPreRender", "OnPostRender", "OnWillRenderObject", "OnRenderObject", "OnRenderImage" };
            var counts = new Dictionary<Type, int>();
            foreach (var m in FindObjectsOfType<MonoBehaviour>()) { counts.TryGetValue(m.GetType(), out int c); counts[m.GetType()] = c + 1; }
            L("PERF behaviours by type: " + string.Join(", ", counts.OrderByDescending(k => k.Value).Take(25).Select(k => k.Key.Name + " " + k.Value).ToArray()));
            foreach (var t0 in counts.Keys)
                for (var t = t0; t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                    foreach (var m in AccessTools.GetDeclaredMethods(t))
                    {
                        if (!names.Contains(m.Name) || m.IsStatic || m.IsAbstract || m.ContainsGenericParameters || prof.ContainsKey(m)) continue;
                        if (m.GetParameters().Length > 0 && m.Name != "OnRenderImage") continue;
                        try { h.Patch(m, prefix: pre, postfix: post); prof[m] = new long[2]; } catch (Exception e) { L("PERF can't patch " + t.FullName + "." + m.Name + " " + e.Message); }
                    }
            // Canvas and camera work, and end of frame
            foreach (var a in prof.Values) { a[0] = 0; a[1] = 0; }
            int f0 = Time.frameCount;
            yield return PerfMeasure(tag + " profiled (" + prof.Count + " methods)", null, 5);
            int frames = Math.Max(1, Time.frameCount - f0);
            double per = 1000.0 / System.Diagnostics.Stopwatch.Frequency / frames;
            L($"PERF {tag} total in methods {prof.Values.Sum(a => a[0]) * per:F1} ms/frame");
            foreach (var kv in prof.OrderByDescending(k => k.Value[0]).Take(25))
                L($"PERF   {kv.Value[0] * per:F2} ms/frame, {(float)kv.Value[1] / frames:F1} calls: {kv.Key.DeclaringType.FullName}.{kv.Key.Name}");
            h.UnpatchAll("perf"); prof.Clear();
        }

        IEnumerator PerfLoop(string tag)
        {
            var orig = UnityEngine.LowLevel.PlayerLoop.GetCurrentPlayerLoop();
            var loop = orig; var times = new Dictionary<string, long>(); long last = 0;
            UnityEngine.LowLevel.PlayerLoopSystem Mark(string name) => new UnityEngine.LowLevel.PlayerLoopSystem
            {
                type = typeof(FixedCounter),
                updateDelegate = () => { long n = System.Diagnostics.Stopwatch.GetTimestamp(); if (last != 0) { times.TryGetValue(name, out long t); times[name] = t + n - last; } last = n; }
            };
            var phases = new List<UnityEngine.LowLevel.PlayerLoopSystem>();
            foreach (var ph0 in orig.subSystemList)
            {
                var ph = ph0;
                if (ph.subSystemList != null)
                {
                    var l = new List<UnityEngine.LowLevel.PlayerLoopSystem>();
                    foreach (var sub in ph.subSystemList) { l.Add(sub); l.Add(Mark(ph.type.Name + "." + (sub.type != null ? sub.type.Name : "?"))); }
                    ph.subSystemList = l.ToArray();
                }
                phases.Add(ph);
            }
            loop.subSystemList = phases.ToArray();
            UnityEngine.LowLevel.PlayerLoop.SetPlayerLoop(loop);
            for (int i = 0; i < 5; i++) yield return null;
            times.Clear(); int f0 = Time.frameCount; float t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < 4) yield return null;
            int frames = Math.Max(1, Time.frameCount - f0);
            UnityEngine.LowLevel.PlayerLoop.SetPlayerLoop(orig);
            foreach (var kv in times.OrderByDescending(k => k.Value).Take(14)) L($"PERF loop {tag}: {kv.Value * 1000.0 / System.Diagnostics.Stopwatch.Frequency / frames:F2} ms  {kv.Key}");
        }
    }
}
