using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using KSPShipyard.Geometry;
using Debug = UnityEngine.Debug;

namespace KSPShipyard
{
    /// <summary>
    /// Renders the environment faces (PLAN §6.2 step 1) through the real flight cameras, so the components and command buffers
    /// that visual mods attach to those cameras (Scatterer, EVE, Deferred, Parallax) take part.
    ///
    /// The faces are rendered by Unity's own frame loop, not by Camera.Render(): Scatterer's sky and EVE's clouds are missing
    /// from manual renders even at the camera's own pose (seen in M4 phase 2). For a few frames per face the flight cameras
    /// render into the capture texture, posed at the port (set in Camera.onPreCull, after the flight camera scripts have moved
    /// them). Every camera property touched is saved first and put back in a finally block, so the flight cameras are left
    /// exactly as they were. EVE's raymarched clouds build up over frames (temporal reprojection), so each face gets several.
    ///
    /// Per-mod fallback: errors logged while capturing are attributed to a mod by their stack trace; that mod's camera
    /// components and renderers are then switched off for a retry (its layer is skipped, the stock render is used). If the
    /// flight cameras still fail, temporary copies of the cameras (stock only, Camera.Render) are used.
    /// </summary>
    public static class SkyCapture
    {
        /// <summary>A visual mod: how to recognise it in a stack trace, and what to switch off to skip its layer.</summary>
        public sealed class VisualMod
        {
            public string Name;
            public string[] Assemblies;      // component types from these assemblies belong to the mod
            public string[] Namespaces;      // stack trace prefixes
            public string[] ShaderPrefixes;  // renderers drawn with these shaders belong to the mod
        }

        public static readonly VisualMod[] Mods =
        {
            new VisualMod { Name = "Scatterer", Assemblies = new[] { "Scatterer" }, Namespaces = new[] { "Scatterer." }, ShaderPrefixes = new[] { "Scatterer" } },
            new VisualMod { Name = "EVE", Assemblies = new[] { "Atmosphere", "CelestialShadows", "CityLights", "PartFX", "Terrain", "EVEManager", "Utils", "ShaderLoader" },
                Namespaces = new[] { "Atmosphere.", "CelestialShadows.", "CityLights.", "PartFX.", "Terrain.", "EVEManager.", "ShaderLoader.", "Utils." }, ShaderPrefixes = new[] { "EVE/" } },
            new VisualMod { Name = "Deferred", Assemblies = new[] { "Deferred" }, Namespaces = new[] { "Deferred." }, ShaderPrefixes = new string[0] },
            new VisualMod { Name = "Parallax", Assemblies = new[] { "ParallaxContinued" }, Namespaces = new[] { "Parallax." }, ShaderPrefixes = new[] { "Custom/Parallax", "Parallax" } },
        };

        public static bool Installed(VisualMod m) =>
            AssemblyLoader.loadedAssemblies.Any(a => m.Assemblies.Contains(a.name) || m.Assemblies.Contains(a.assembly.GetName().Name));

        internal sealed class CamState
        {
            public Camera Cam;
            public bool Enabled;
            public RenderTexture Target;
            public float Fov, Aspect;
            public CameraClearFlags Clear;
            public int Mask;
            public Rect Rect;
            public Vector3 LocalPos;
            public Quaternion LocalRot;
            public RenderingPath Path;

            public static CamState Save(Camera c) => new CamState
            {
                Cam = c, Enabled = c.enabled, Target = c.targetTexture, Fov = c.fieldOfView, Aspect = c.aspect, Clear = c.clearFlags, Mask = c.cullingMask,
                Rect = c.rect, LocalPos = c.transform.localPosition, LocalRot = c.transform.localRotation, Path = c.renderingPath,
            };

            public void Restore()
            {
                var c = Cam;
                if (c == null) return;
                c.targetTexture = Target;
                c.rect = Rect;
                c.fieldOfView = Fov;
                c.clearFlags = Clear;
                c.cullingMask = Mask;
                c.renderingPath = Path;
                c.transform.localPosition = LocalPos;
                c.transform.localRotation = LocalRot;
                // Back to automatic aspect (from the screen); a fixed aspect is set again only if it was fixed before.
                c.ResetAspect();
                if (Mathf.Abs(c.aspect - Aspect) > 1e-4f) c.aspect = Aspect;
                c.enabled = Enabled;
            }
        }

        /// <summary>Switches off one mod's part of the render (its camera components and renderers) until undone.</summary>
        private static List<Action> SkipMod(VisualMod m, List<Camera> cams)
        {
            var undo = new List<Action>();
            foreach (var c in cams)
            {
                foreach (var b in c.GetComponents<Behaviour>())
                {
                    if (b == null || !b.enabled || b is Camera) continue;
                    if (!m.Assemblies.Contains(b.GetType().Assembly.GetName().Name)) continue;
                    b.enabled = false;
                    var bb = b;
                    undo.Add(() => { if (bb != null) bb.enabled = true; });
                }
                if (m.Name == "Deferred" && c.renderingPath == RenderingPath.DeferredShading)
                {
                    var cc = c; var p = c.renderingPath;
                    c.renderingPath = RenderingPath.Forward;
                    undo.Add(() => { if (cc != null) cc.renderingPath = p; });
                }
            }
            if (m.ShaderPrefixes.Length > 0)
                foreach (var r in UnityEngine.Object.FindObjectsOfType<Renderer>())
                {
                    if (!r.enabled) continue;
                    var mat = r.sharedMaterial;
                    if (mat == null || mat.shader == null || !m.ShaderPrefixes.Any(p => mat.shader.name.StartsWith(p, StringComparison.Ordinal))) continue;
                    r.enabled = false;
                    var rr = r;
                    undo.Add(() => { if (rr != null) rr.enabled = true; });
                }
            return undo;
        }

        public static VisualMod Attribute(string stack)
        {
            if (string.IsNullOrEmpty(stack)) return null;
            foreach (var m in Mods)
                foreach (var ns in m.Namespaces)
                    if (stack.IndexOf(ns, StringComparison.Ordinal) >= 0) return m;
            return null;
        }

        /// <summary>
        /// Frames per face. EVE's raymarched clouds reconstruct the image over several frames (temporal reprojection), and
        /// Scatterer's TAA accumulates too, so after moving the cameras a face needs a few frames before it is copied.
        /// </summary>
        private static int Frames(List<Camera> cams) =>
            cams.Any(c => c.GetComponents<Behaviour>().Any(b => b != null && b.enabled && b.GetType().Name.StartsWith("DeferredRaymarched", StringComparison.Ordinal))) ? 16 : 4;

        /// <summary>Dev diagnostics: when set, each face is written here as a PNG.</summary>
        public static string DumpDir;
        public static int DumpCounter;

        private static void Dump(Texture tex, string name)
        {
            if (DumpDir == null || tex == null) return;
            var prev = RenderTexture.active;
            var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32);
            try
            {
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                var t = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
                t.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
                System.IO.Directory.CreateDirectory(DumpDir);
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(DumpDir, name + ".png"), t.EncodeToPNG());
                UnityEngine.Object.Destroy(t);
            }
            catch (Exception e) { Debug.LogWarning($"[{ShipyardVersion.Name}] sky dump failed: {e.Message}"); }
            finally { RenderTexture.active = prev; RenderTexture.ReleaseTemporary(rt); }
        }

        public sealed class Result
        {
            public Texture[] Faces;
            public string Method = "none";
            public List<string> Skipped = new List<string>();
            public List<string> Errors = new List<string>();
            public int Frames;
        }

        /// <param name="place">For each camera: where it goes (asked every frame, since the world origin can shift).</param>
        /// <param name="mask">For each camera: the culling mask used for the capture.</param>
        /// <param name="preRender">Called for every camera render during the flight-camera capture (to read per-render state).</param>
        public static IEnumerator Capture(List<Camera> stack, Func<Camera, Vector3> place, Func<Camera, int> mask, Func<int, Quaternion> faceRotation, int size,
            List<UnityEngine.Object> owned, Result res, Camera.CameraCallback preRender = null)
        {
            DumpCounter++;
            var skipped = new List<VisualMod>();
            for (int attempt = 0; attempt <= Mods.Length; attempt++)
            {
                var errors = new List<(string msg, string stack)>();
                var faces = new Texture[6];
                yield return LoopFaces(stack, place, mask, faceRotation, size, skipped, errors, faces, preRender, n => res.Frames = n);
                if (faces.All(f => f != null) && errors.Count == 0)
                {
                    res.Faces = faces; res.Method = "flight cameras";
                    res.Skipped = skipped.Select(m => m.Name).ToList();
                    owned.AddRange(faces);
                    for (int f = 0; f < 6; f++) Dump(faces[f], $"sky{DumpCounter}-face{f}");
                    yield break;
                }
                Destroy(faces);
                var first = errors.Count > 0 ? errors[0] : ("no faces", "");
                res.Errors.Add(first.Item1);
                var mod = errors.Select(e => Attribute(e.stack) ?? Attribute(e.msg)).FirstOrDefault(m => m != null && !skipped.Contains(m));
                Debug.LogWarning($"[{ShipyardVersion.Name}] snapshot: sky through the flight cameras failed ({errors.Count} errors, first: {first.Item1} {first.Item2}); "
                    + (mod != null ? "skipping " + mod.Name + " and retrying" : "no mod to blame"));
                if (mod == null) break;
                skipped.Add(mod);
            }
            {
                var errors = new List<(string msg, string stack)>();
                var faces = CopyFaces(stack, place, mask, faceRotation, size, errors);
                res.Faces = faces; res.Method = "camera copies (stock)"; res.Frames = 1;
                res.Skipped = Mods.Where(Installed).Select(m => m.Name).ToList();
                if (faces != null) owned.AddRange(faces);
                foreach (var e in errors) res.Errors.Add("copies: " + e.msg);
            }
        }

        private static void Destroy(Texture[] faces)
        {
            if (faces == null) return;
            for (int i = 0; i < faces.Length; i++)
            {
                var f = faces[i];
                faces[i] = null;
                if (f == null) continue;
                if (f is RenderTexture rt) rt.Release();
                UnityEngine.Object.Destroy(f);
            }
        }

        private static Texture CopyOut(RenderTexture rt, int size, int f)
        {
            if ((SystemInfo.copyTextureSupport & UnityEngine.Rendering.CopyTextureSupport.RTToTexture) != 0)
            {
                var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { name = "KSPShipyard sky face " + f, wrapMode = TextureWrapMode.Clamp };
                Graphics.CopyTexture(rt, tex);
                return tex;
            }
            var keep = new RenderTexture(size, size, 0, RenderTextureFormat.ARGB32) { name = "KSPShipyard sky face " + f, wrapMode = TextureWrapMode.Clamp };
            Graphics.Blit(rt, keep);
            return keep;
        }

        /// <summary>The flight cameras, rendering in the normal frame loop into the capture texture, a few frames per face.</summary>
        private static IEnumerator LoopFaces(List<Camera> stack, Func<Camera, Vector3> place, Func<Camera, int> mask, Func<int, Quaternion> faceRotation, int size,
            List<VisualMod> skip, List<(string, string)> errors, Texture[] faces, Camera.CameraCallback preRender, Action<int> framesUsed)
        {
            var rt = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32) { name = "KSPShipyard sky capture", antiAliasing = 1 };
            rt.Create();
            var saved = stack.Select(CamState.Save).ToList();
            var undo = new List<Action>();
            var cams = new HashSet<Camera>(stack);
            var rot = Quaternion.identity;
            int face = -1;
            Camera.CameraCallback onPreCull = c =>
            {
                if (face < 0 || !cams.Contains(c)) return;
                // The flight camera scripts move their cameras in LateUpdate; pose them at the port just before culling.
                c.transform.SetPositionAndRotation(place(c), rot);
            };
            bool dumpFrame = false;
            Camera.CameraCallback onPostRender = c =>
            {
                if (dumpFrame && cams.Contains(c)) Dump(rt, $"sky{DumpCounter}-face{face}-after-{c.name}");
            };
            Application.LogCallback onLog = (msg, st, type) =>
            {
                if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) errors.Add((msg, st));
            };
            Application.logMessageReceived += onLog;
            Camera.onPreCull += onPreCull;
            if (DumpDir != null) Camera.onPostRender += onPostRender;
            if (preRender != null) Camera.onPreRender += preRender;
            bool ok = false;
            try
            {
                foreach (var m in skip) undo.AddRange(SkipMod(m, stack));
                int frames = Frames(stack);
                framesUsed(frames);
                for (int i = 0; i < stack.Count; i++)
                {
                    var c = stack[i];
                    c.targetTexture = rt;
                    c.rect = new Rect(0, 0, 1, 1);
                    c.fieldOfView = 90f;
                    c.aspect = 1f;
                    c.cullingMask = mask(c);
                    if (i > 0 && (c.clearFlags == CameraClearFlags.Skybox || c.clearFlags == CameraClearFlags.SolidColor)) c.clearFlags = CameraClearFlags.Depth;
                }
                if (stack[0].clearFlags == CameraClearFlags.Depth || stack[0].clearFlags == CameraClearFlags.Nothing) stack[0].clearFlags = CameraClearFlags.SolidColor;
                for (int f = 0; f < 6; f++)
                {
                    rot = faceRotation(f);
                    face = f;
                    for (int n = 0; n < frames; n++)
                    {
                        dumpFrame = DumpDir != null && n == frames - 1 && (f == 4 || f == 2);
                        yield return null;
                    }
                    dumpFrame = false;
                    yield return new WaitForEndOfFrame();
                    faces[f] = CopyOut(rt, size, f);
                }
                ok = true;
            }
            finally
            {
                face = -1;
                Camera.onPreCull -= onPreCull;
                Camera.onPostRender -= onPostRender;
                if (preRender != null) Camera.onPreRender -= preRender;
                Application.logMessageReceived -= onLog;
                for (int i = undo.Count - 1; i >= 0; i--)
                {
                    try { undo[i](); } catch (Exception e) { Debug.LogError($"[{ShipyardVersion.Name}] snapshot: undoing a mod skip failed: {e}"); }
                }
                foreach (var s in saved)
                {
                    try { s.Restore(); } catch (Exception e) { Debug.LogError($"[{ShipyardVersion.Name}] snapshot: restoring camera {s.Cam?.name} failed: {e}"); }
                }
                rt.Release();
                UnityEngine.Object.Destroy(rt);
                if (!ok) errors.Add(("capture interrupted", ""));
            }
        }

        /// <summary>
        /// How much of the direct sunlight reaches the port, as the flight view renders it (cloud shadows from EVE, Scatterer's
        /// shadow modulation, terrain shadows): a white probe quad at the port is rendered by the flight cameras with the sun as
        /// it is (L), with the sun's shadows off (Ln) and with the sun off (L0); visibility = (L - L0) / (Ln - L0).
        /// Craft and vessels are hidden (culling mask), so the construction craft's own shadow is not counted: the design view
        /// draws that itself. Result is NaN if it can't be measured (night, no sun, errors).
        /// </summary>
        public static IEnumerator ProbeSun(List<Camera> stack, Camera main, Func<Vector3> portPos, Func<Vector3> up, Light sun, int probeLayer, Action<float, string, float[]> result)
        {
            var values = new float[] { float.NaN, float.NaN, float.NaN };
            bool sunOk = sun != null && sun.enabled && sun.intensity > 0f;
            if (main == null) { result(float.NaN, "no main camera", values); yield break; }
            var quad = MakeProbe(probeLayer, out var mat);
            if (quad == null) { result(float.NaN, "no probe shader", values); yield break; }
            var saved = stack.Select(CamState.Save).ToList();
            var sunShadows = sun != null ? sun.shadows : LightShadows.None;
            int sunMask = sun != null ? sun.cullingMask : 0;
            var rt = new RenderTexture(64, 64, 24, RenderTextureFormat.ARGB32) { name = "KSPShipyard sun probe", antiAliasing = 1 };
            rt.Create();
            var cams = new HashSet<Camera>(stack);
            Camera.CameraCallback onPreCull = c =>
            {
                if (!cams.Contains(c) || quad == null) return;
                PoseProbe(quad, portPos(), up(), out var camPos, out var camRot);
                if (c == main) c.transform.SetPositionAndRotation(camPos, camRot);
                else c.transform.rotation = camRot;
            };
            string error = null;
            Application.LogCallback onLog = (msg, st, type) => { if (type == LogType.Exception || type == LogType.Error) error = error ?? msg; };
            Camera.onPreCull += onPreCull;
            Application.logMessageReceived += onLog;
            // Only the sun and the ambient light reach the probe (lamps and planet shine are left out on both sides).
            var otherLights = new List<(Light l, int mask)>();
            foreach (var l in UnityEngine.Object.FindObjectsOfType<Light>())
                if (l != sun && (l.cullingMask & (1 << probeLayer)) != 0) { otherLights.Add((l, l.cullingMask)); l.cullingMask &= ~(1 << probeLayer); }
            try
            {
                for (int i = 0; i < stack.Count; i++)
                {
                    var c = stack[i];
                    c.targetTexture = rt;
                    c.rect = new Rect(0, 0, 1, 1);
                    c.fieldOfView = 25f;
                    c.aspect = 1f;
                    c.cullingMask = c == main ? 1 << probeLayer : c.cullingMask;
                    if (i > 0 && (c.clearFlags == CameraClearFlags.Skybox || c.clearFlags == CameraClearFlags.SolidColor)) c.clearFlags = CameraClearFlags.Depth;
                }
                for (int v = sunOk ? 0 : 2; v < 3; v++)
                {
                    if (sun != null)
                    {
                        // "Sun off" leaves the probe's layer out of the sun's culling mask: the game re-enables the sun light
                        // every frame, so switching it off has no effect.
                        sun.shadows = v == 1 ? LightShadows.None : sunShadows;
                        sun.cullingMask = v == 2 ? sunMask & ~(1 << probeLayer) : sunMask;
                    }
                    for (int n = 0; n < 4; n++) yield return null;
                    yield return new WaitForEndOfFrame();
                    values[v] = ReadProbe(rt);
                    if (v == 0) Dump(rt, $"probe{DumpCounter}");
                }
            }
            finally
            {
                Camera.onPreCull -= onPreCull;
                Application.logMessageReceived -= onLog;
                if (sun != null) { sun.shadows = sunShadows; sun.cullingMask = sunMask; }
                foreach (var (l, m) in otherLights) if (l != null) l.cullingMask = m;
                foreach (var st in saved) { try { st.Restore(); } catch (Exception e) { Debug.LogError($"[{ShipyardVersion.Name}] sun probe: restoring camera failed: {e}"); } }
                UnityEngine.Object.Destroy(quad);
                UnityEngine.Object.Destroy(mat);
                rt.Release();
                UnityEngine.Object.Destroy(rt);
            }
            string desc = $"probe L {values[0]:F3}, no shadows {values[1]:F3}, sun off {values[2]:F3}";
            float range = values[1] - values[2];
            if (error != null) { values = new[] { float.NaN, float.NaN, float.NaN }; result(float.NaN, desc + "; error " + error, values); }
            else if (!sunOk || !(range >= 0.02f)) result(float.NaN, desc + "; too little direct light to measure", values);
            else result(Mathf.Clamp01((values[0] - values[2]) / range), desc, values);
        }

        /// <summary>A white, matte, upward-facing quad used to measure lighting (flight and design view).</summary>
        public static GameObject MakeProbe(int layer, out Material mat)
        {
            mat = null;
            // KSP/Diffuse, like the parts: Unity's Standard shader takes its ambient from the SH probe, KSP's shaders from the legacy ambient colour.
            var shader = Shader.Find("KSP/Diffuse") ?? Shader.Find("Standard");
            if (shader == null) return null;
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = "KSPShipyard light probe";
            UnityEngine.Object.Destroy(quad.GetComponent<Collider>());
            quad.layer = layer;
            mat = new Material(shader) { color = Color.white };
            if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0f);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);
            var mr = quad.GetComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = true;
            return quad;
        }

        /// <summary>The probe 0.5 m above <paramref name="at"/> facing <paramref name="up"/>, and a camera pose 3 m away looking at it.</summary>
        public static void PoseProbe(GameObject quad, Vector3 at, Vector3 up, out Vector3 camPos, out Quaternion camRot)
        {
            var side = Vector3.Cross(up, Vector3.right).sqrMagnitude > 1e-4f ? Vector3.Cross(up, Vector3.right).normalized : Vector3.Cross(up, Vector3.forward).normalized;
            var p = at + up * 0.5f;
            quad.transform.position = p;
            quad.transform.rotation = Quaternion.LookRotation(-up, side);
            quad.transform.localScale = Vector3.one * 2f;
            var tilt = Quaternion.AngleAxis(20f, Vector3.Cross(up, side));
            camPos = p + tilt * (up * 3f);
            camRot = Quaternion.LookRotation(p - camPos, side);
        }

        /// <summary>Mean grey of the 8x8 centre of a 64x64 probe render.</summary>
        public static float ReadProbe(RenderTexture rt)
        {
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var t = new Texture2D(8, 8, TextureFormat.RGBA32, false);
            t.ReadPixels(new Rect(28, 28, 8, 8), 0, 0);
            RenderTexture.active = prev;
            float sum = 0;
            foreach (var px in t.GetPixels()) sum += px.grayscale;
            UnityEngine.Object.Destroy(t);
            return sum / 64f;
        }

        /// <summary>Stock fallback: temporary copies of the cameras (Camera.CopyFrom), rendered with Camera.Render; no flight camera is touched.</summary>
        private static Texture[] CopyFaces(List<Camera> stack, Func<Camera, Vector3> place, Func<Camera, int> mask, Func<int, Quaternion> faceRotation, int size,
            List<(string, string)> errors)
        {
            var faces = new Texture[6];
            var rt = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32) { name = "KSPShipyard sky capture", antiAliasing = 1 };
            rt.Create();
            var go = new GameObject("KSPShipyard capture cameras");
            var cams = new List<Camera>();
            var prevActive = RenderTexture.active;
            try
            {
                for (int i = 0; i < stack.Count; i++)
                {
                    var src = stack[i];
                    var t = new GameObject("capture " + src.name);
                    t.transform.SetParent(go.transform, false);
                    var c = t.AddComponent<Camera>();
                    c.CopyFrom(src);
                    c.enabled = false;
                    c.targetTexture = rt;
                    c.fieldOfView = 90f;
                    c.aspect = 1f;
                    c.cullingMask = mask(src);
                    if (i > 0 && (c.clearFlags == CameraClearFlags.Skybox || c.clearFlags == CameraClearFlags.SolidColor)) c.clearFlags = CameraClearFlags.Depth;
                    cams.Add(c);
                }
                for (int f = 0; f < 6; f++)
                {
                    var rot = faceRotation(f);
                    RenderTexture.active = rt;
                    GL.Clear(true, true, Color.black);
                    for (int i = 0; i < cams.Count; i++)
                    {
                        cams[i].transform.SetPositionAndRotation(place(stack[i]), rot);
                        cams[i].Render();
                    }
                    faces[f] = CopyOut(rt, size, f);
                }
            }
            catch (Exception e) { errors.Add((e.Message, e.ToString())); }
            finally
            {
                RenderTexture.active = prevActive;
                foreach (var c in cams) if (c != null) c.targetTexture = null;
                UnityEngine.Object.Destroy(go);
                rt.Release();
                UnityEngine.Object.Destroy(rt);
            }
            if (faces.Any(x => x == null)) { Destroy(faces); return null; }
            return faces;
        }

        /// <summary>Mean colour of a face (16x16 readback), for the log.</summary>
        public static Color Mean(Texture face)
        {
            var small = RenderTexture.GetTemporary(16, 16, 0, RenderTextureFormat.ARGB32);
            var prev = RenderTexture.active;
            try
            {
                Graphics.Blit(face, small);
                RenderTexture.active = small;
                var t = new Texture2D(16, 16, TextureFormat.RGBA32, false);
                t.ReadPixels(new Rect(0, 0, 16, 16), 0, 0);
                var px = t.GetPixels();
                UnityEngine.Object.Destroy(t);
                var sum = Color.clear;
                foreach (var p in px) sum += p;
                return sum / px.Length;
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(small);
            }
        }
    }
}
