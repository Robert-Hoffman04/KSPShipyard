using System.Collections.Generic;
using System.Linq;
using KSPShipyard.Geometry;
using UnityEngine;
using UnityEngine.Rendering;

namespace KSPShipyard
{
    /// <summary>
    /// Shows a <see cref="SceneSnapshot"/> in the design view (PLAN §6.1, §6.3): the sky on its own background camera, the copied
    /// craft, vessels and terrain posed on the build port frame, the captured sun and ambient light, the sky as the reflection
    /// cubemap, and a camera work lamp (off by default).
    /// </summary>
    public class DesignScene : MonoBehaviour
    {
        public SceneSnapshot Snapshot { get; private set; }
        public Light Sun { get; private set; }
        public Light WorkLamp { get; private set; }
        public Camera SkyCamera { get; private set; }

        private Camera editorCam;
        private GameObject skyCube;
        private Cubemap reflection;
        private readonly List<Object> owned = new List<Object>();
        private readonly List<Camera> disabledCams = new List<Camera>();
        private Light planetShine;
        /// <summary>Everything global this changes, with how to put it back; run once, from OnDestroy, on every way out of the editor.</summary>
        private readonly List<KeyValuePair<string, System.Action>> restore = new List<KeyValuePair<string, System.Action>>();
        private bool restored;

        private void Remember(string what, System.Action undo) => restore.Add(new KeyValuePair<string, System.Action>(what, undo));

        private void RememberGlobals()
        {
            var amb = (RenderSettings.ambientMode, RenderSettings.ambientLight, RenderSettings.ambientSkyColor, RenderSettings.ambientEquatorColor,
                RenderSettings.ambientGroundColor, RenderSettings.ambientIntensity);
            Remember("RenderSettings ambient", () =>
            {
                RenderSettings.ambientMode = amb.Item1; RenderSettings.ambientLight = amb.Item2; RenderSettings.ambientSkyColor = amb.Item3;
                RenderSettings.ambientEquatorColor = amb.Item4; RenderSettings.ambientGroundColor = amb.Item5; RenderSettings.ambientIntensity = amb.Item6;
            });
            var fog = (RenderSettings.fog, RenderSettings.fogColor, RenderSettings.fogMode, RenderSettings.fogDensity, RenderSettings.fogStartDistance, RenderSettings.fogEndDistance);
            Remember("RenderSettings fog", () =>
            {
                RenderSettings.fog = fog.Item1; RenderSettings.fogColor = fog.Item2; RenderSettings.fogMode = fog.Item3;
                RenderSettings.fogDensity = fog.Item4; RenderSettings.fogStartDistance = fog.Item5; RenderSettings.fogEndDistance = fog.Item6;
            });
            float reflIntensity = RenderSettings.reflectionIntensity;
            Remember("RenderSettings reflection intensity", () => RenderSettings.reflectionIntensity = reflIntensity);
            var probe = RenderSettings.ambientProbe;
            Remember("RenderSettings ambient probe", () => RenderSettings.ambientProbe = probe);
            var refl = (RenderSettings.customReflection, RenderSettings.defaultReflectionMode);
            // The editor's own cubemap goes away with the editor scene, so it is never put back: flight uses the skybox mode.
            Remember("RenderSettings reflection", () =>
            {
                RenderSettings.customReflection = null;
                RenderSettings.defaultReflectionMode = refl.Item2 == DefaultReflectionMode.Custom ? DefaultReflectionMode.Skybox : refl.Item2;
            });
            var q = (QualitySettings.shadowDistance, QualitySettings.shadowCascades, QualitySettings.shadowCascade4Split);
            Remember("QualitySettings shadows", () =>
            {
                QualitySettings.shadowDistance = q.Item1; QualitySettings.shadowCascades = q.Item2; QualitySettings.shadowCascade4Split = q.Item3;
            });
            var floats = SceneSnapshot.GlobalFloats.ToDictionary(n => n, Shader.GetGlobalFloat);
            var vectors = SceneSnapshot.GlobalVectors.ToDictionary(n => n, Shader.GetGlobalVector);
            Remember("shader globals", () =>
            {
                foreach (var kv in floats) Shader.SetGlobalFloat(kv.Key, kv.Value);
                foreach (var kv in vectors) Shader.SetGlobalVector(kv.Key, kv.Value);
            });
        }

        private void RememberCamera(Camera c)
        {
            var st = (c.enabled, c.clearFlags, c.cullingMask, c.farClipPlane, c.backgroundColor);
            Remember("camera '" + c.name + "'", () =>
            {
                if (c == null) return;
                c.enabled = st.Item1; c.clearFlags = st.Item2; c.cullingMask = st.Item3; c.farClipPlane = st.Item4; c.backgroundColor = st.Item5;
            });
        }

        /// <summary>Puts back everything this changed (also called from OnDestroy).</summary>
        public void Restore()
        {
            if (restored) return;
            restored = true;
            var done = new List<string>();
            for (int i = restore.Count - 1; i >= 0; i--)
            {
                try { restore[i].Value(); done.Add(restore[i].Key); }
                catch (System.Exception e) { Debug.LogError($"[{ShipyardVersion.Name}] design view: restoring {restore[i].Key} failed: {e}"); }
            }
            foreach (var kv in probeIntensity) if (kv.Key != null) kv.Key.intensity = kv.Value;
            if (Snapshot != null && Snapshot.Root != null) Snapshot.Root.SetActive(false);
            Debug.Log($"[{ShipyardVersion.Name}] design view: restored {string.Join(", ", done)}");
        }
        private bool reflectionDone;

        public bool WorkLampOn
        {
            get => WorkLamp != null && WorkLamp.enabled;
            set
            {
                if (WorkLamp == null) return;
                WorkLamp.enabled = value;
                Debug.Log($"[{ShipyardVersion.Name}] work lamp {(value ? "on" : "off")}");
            }
        }

        public static DesignScene Create(SceneSnapshot snap, Camera editorCamera, Vector3 framePos, Quaternion frameRot, float lampRange)
        {
            var go = new GameObject("KSPShipyard design scene");
            var ds = go.AddComponent<DesignScene>();
            ds.Setup(snap, editorCamera, framePos, frameRot, lampRange);
            GameEvents.onGameSceneLoadRequested.Add(ds.OnSceneLoadRequested);
            return ds;
        }

        private void Setup(SceneSnapshot snap, Camera cam, Vector3 framePos, Quaternion frameRot, float lampRange)
        {
            Snapshot = snap;
            editorCam = cam;
            RememberGlobals();

            // The stand-in's placeholder light is replaced by the real sun.
            var standInLight = GameObject.Find("KSPShipyard design light");
            if (standInLight != null) standInLight.SetActive(false);

            snap.Root.transform.SetPositionAndRotation(framePos, frameRot);
            snap.Root.SetActive(true);

            Sun = NewLight("KSPShipyard sun", LightType.Directional);
            Sun.cullingMask |= 1 << ProbeLayer;
            Sun.transform.rotation = frameRot * snap.SunRotation;
            Sun.color = snap.SunColor;
            // Clouds shading the port in flight (measured by the snapshot's probe) shade the copies the same way.
            Sun.intensity = snap.SunIntensity * snap.SunVisibility;
            Sun.shadows = snap.SunShadows;
            Sun.shadowStrength = snap.SunShadowStrength;
            Sun.shadowBias = snap.SunShadowBias;
            Sun.shadowNormalBias = snap.SunShadowNormalBias;
            Sun.enabled = snap.SunEnabled;
            if (snap.PlanetShine)
            {
                planetShine = NewLight("KSPShipyard planet shine", LightType.Directional);
                planetShine.transform.rotation = frameRot * snap.PlanetShineRotation;
                planetShine.color = snap.PlanetShineColor;
                planetShine.intensity = snap.PlanetShineIntensity;
                planetShine.shadows = LightShadows.None;
            }

            foreach (var ll in snap.Lights)
            {
                var l = NewLight("KSPShipyard local light", ll.Type);
                l.transform.SetPositionAndRotation(framePos + frameRot * ll.Position, frameRot * ll.Rotation);
                l.color = ll.Color;
                l.intensity = ll.Intensity;
                l.range = ll.Range;
                l.spotAngle = ll.SpotAngle;
                l.shadows = ll.Shadows;
                l.cullingMask = ll.CullingMask & ~(1 << SceneSnapshot.SkyLayer) & ~(1 << ProbeLayer);
            }

            WorkLamp = NewLight("KSPShipyard work lamp", LightType.Spot);
            WorkLamp.transform.SetParent(cam.transform, false);
            WorkLamp.spotAngle = 85f;
            WorkLamp.range = lampRange;
            WorkLamp.intensity = 1.6f;
            WorkLamp.color = new Color(1f, 0.96f, 0.88f);
            WorkLamp.shadows = LightShadows.Soft;
            WorkLamp.enabled = false;

            BuildSky(snap);
            SetupCameras();
            ApplyRenderSettings();
            Debug.Log($"[{ShipyardVersion.Name}] design scene shown: frame at {framePos} rot {frameRot.eulerAngles}, sun {(Sun.enabled ? "on" : "off")} "
                + $"dir {Sun.transform.forward} intensity {Sun.intensity:F2} colour {Sun.color}, editor camera path {cam.actualRenderingPath} hdr {cam.allowHDR} components "
                + string.Join(", ", cam.GetComponents<Behaviour>().Where(b => b != null && !(b is Camera)).Select(b => b.GetType().Name + (b.enabled ? "" : " (off)"))) + $", sky {(skyCube != null ? "cube" : "none")}, editor camera far {cam.farClipPlane:F0} mask 0x{cam.cullingMask:X}");
        }

        private Light NewLight(string name, LightType type)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var l = go.AddComponent<Light>();
            l.type = type;
            l.cullingMask = ~(1 << SceneSnapshot.SkyLayer) & ~(1 << ProbeLayer);
            return l;
        }

        private static Shader UnlitShader(out string name)
        {
            foreach (var n in new[] { "Unlit/Texture", "KSP/Unlit", "Legacy Shaders/Self-Illumin/Diffuse" })
            {
                var s = Shader.Find(n);
                if (s != null) { name = n; return s; }
            }
            var g = GalaxyCubeControl.Instance != null ? GalaxyCubeControl.Instance.GetComponentInChildren<Renderer>() : null;
            name = g != null && g.sharedMaterial != null ? g.sharedMaterial.shader.name + " (galaxy cube)" : "none";
            return g != null && g.sharedMaterial != null ? g.sharedMaterial.shader : null;
        }

        /// <summary>Six inward-facing quads around the sky camera, each showing the face rendered along that direction.</summary>
        private void BuildSky(SceneSnapshot snap)
        {
            if (snap.SkyFaces.Any(f => f == null)) { Debug.LogWarning($"[{ShipyardVersion.Name}] design scene: no sky faces"); return; }
            var shader = UnlitShader(out var shaderName);
            Debug.Log($"[{ShipyardVersion.Name}] design scene: sky shader {shaderName}");
            if (shader == null) return;
            skyCube = new GameObject("KSPShipyard sky");
            skyCube.transform.SetParent(transform, false);
            for (int f = 0; f < 6; f++)
            {
                var rot = SceneSnapshot.FaceRotation(f);
                Vector3 d = rot * Vector3.forward, u = rot * Vector3.up, r = rot * Vector3.right;
                var mesh = new Mesh { name = "KSPShipyard sky face " + f };
                mesh.vertices = new[] { d - r - u, d + r - u, d + r + u, d - r + u };
                mesh.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) };
                // Both windings, so the face shows whichever way the shader culls.
                mesh.triangles = new[] { 0, 1, 2, 0, 2, 3, 0, 2, 1, 0, 3, 2 };
                mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 4);
                owned.Add(mesh);
                var go = new GameObject("face " + f) { layer = SceneSnapshot.SkyLayer };
                go.transform.SetParent(skyCube.transform, false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var mr = go.AddComponent<MeshRenderer>();
                var mat = new Material(shader) { mainTexture = snap.SkyFaces[f] };
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
                owned.Add(mat);
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }
        }

        private void SetupCameras()
        {
            float minDepth = editorCam.depth;
            foreach (var c in Camera.allCameras)
            {
                if (c == editorCam || c.targetTexture != null || c.name == SceneryStandIn.BackgroundCameraName) continue;
                if (c.depth < editorCam.depth)
                {
                    RememberCamera(c);
                    // Galaxy and scenery cameras would draw over the captured sky.
                    c.enabled = false;
                    disabledCams.Add(c);
                    Debug.Log($"[{ShipyardVersion.Name}] design scene: disabled camera '{c.name}' (depth {c.depth}, mask 0x{c.cullingMask:X})");
                }
                else if ((c.cullingMask & (1 << SceneSnapshot.SkyLayer)) != 0)
                {
                    RememberCamera(c);
                    c.cullingMask &= ~(1 << SceneSnapshot.SkyLayer);
                }
                else minDepth = Mathf.Min(minDepth, c.depth);
            }
            if (skyCube != null)
            {
                var go = new GameObject("KSPShipyard sky camera");
                go.transform.SetParent(transform, false);
                SkyCamera = go.AddComponent<Camera>();
                SkyCamera.clearFlags = CameraClearFlags.SolidColor;
                SkyCamera.backgroundColor = Color.black;
                SkyCamera.cullingMask = 1 << SceneSnapshot.SkyLayer;
                SkyCamera.nearClipPlane = 0.05f;
                SkyCamera.farClipPlane = 10f;
                SkyCamera.depth = minDepth - 1;
                SkyCamera.allowHDR = false;
                SkyCamera.allowMSAA = false;
                SkyCamera.useOcclusionCulling = false;
            }
            RememberCamera(editorCam);
            editorCam.clearFlags = skyCube != null ? CameraClearFlags.Depth : CameraClearFlags.SolidColor;
            editorCam.farClipPlane = Mathf.Max(editorCam.farClipPlane, (float)ShipyardConfig.Settings.SnapshotTerrainRadius * 3f);
        }

        private void ApplyRenderSettings()
        {
            var s = Snapshot;
            RenderSettings.ambientMode = s.AmbientMode;
            RenderSettings.ambientLight = s.AmbientLight;
            RenderSettings.ambientSkyColor = s.AmbientSky;
            RenderSettings.ambientEquatorColor = s.AmbientEquator;
            RenderSettings.ambientGroundColor = s.AmbientGround;
            RenderSettings.ambientIntensity = s.AmbientIntensity;
            RenderSettings.ambientProbe = s.AmbientProbe;
            RenderSettings.fog = s.Fog;
            RenderSettings.fogColor = s.FogColor;
            RenderSettings.fogMode = s.FogMode;
            RenderSettings.fogDensity = s.FogDensity;
            RenderSettings.fogStartDistance = s.FogStart;
            RenderSettings.fogEndDistance = s.FogEnd;
            QualitySettings.shadowDistance = s.ShadowDistance;
            QualitySettings.shadowCascades = s.ShadowCascades;
            QualitySettings.shadowCascade4Split = s.ShadowCascade4Split;
            ApplyGlobals();
        }

        private void ApplyGlobals()
        {
            foreach (var kv in Snapshot.Floats) Shader.SetGlobalFloat(kv.Key, kv.Value);
            foreach (var kv in Snapshot.Vectors) Shader.SetGlobalVector(kv.Key, kv.Value);
            if (Snapshot.HasPlanet && Snapshot.Root != null)
            {
                var root = Snapshot.Root.transform;
                Shader.SetGlobalVector("_PlanetOrigin", root.TransformPoint(Snapshot.PlanetOriginLocal));
                Shader.SetGlobalVector("_TerrainShaderOffset", Snapshot.TerrainOffsetAtPort - root.position);
            }
        }

        private void LateUpdate()
        {
            if (editorCam == null || restored) return;
            if (SkyCamera != null)
            {
                SkyCamera.transform.rotation = editorCam.transform.rotation;
                SkyCamera.fieldOfView = editorCam.fieldOfView;
                // The editor lens-shifts its camera (CameraOffCenter, the view centred right of the part list): same shift for the sky.
                SkyCamera.ResetProjectionMatrix();
                var m = SkyCamera.projectionMatrix;
                var e = editorCam.projectionMatrix;
                m.m02 = e.m02;
                m.m12 = e.m12;
                SkyCamera.projectionMatrix = m;
            }
            // The editor's ambient controller may rewrite these.
            if (RenderSettings.ambientLight != Snapshot.AmbientLight || RenderSettings.ambientMode != Snapshot.AmbientMode) ApplyRenderSettings();
            ApplyGlobals();   // the editor's DynamicAmbientLight sets its own ambient boost
            foreach (var c in disabledCams) if (c != null && c.enabled) c.enabled = false;
            if (!reflectionDone && SkyCamera != null)
            {
                reflectionDone = true;
                BuildReflection();
            }
            else if (reflectionDone && !calibrated)
            {
                calibrated = true;
                StartCoroutine(Calibrate());
            }
        }

        private bool calibrated;
        private float reflectionScale = 1f;
        private readonly Dictionary<ReflectionProbe, float> probeIntensity = new Dictionary<ReflectionProbe, float>();
        private const int ProbeLayer = 30;

        /// <summary>
        /// Matches the design view's lighting to flight with the same white probe the snapshot measured there: the ambient
        /// light (and ambient probe) is scaled so the probe's ambient-only brightness matches, and the sun so its unshadowed
        /// addition matches; the measured sun visibility (cloud shadows) is then applied. Visual mods change flight lighting in
        /// ways a copy of the light settings misses (Scatterer's extinction, Deferred's ambient handling), so it is measured.
        /// Each measurement is rendered in its own frame (light changes apply from the next frame) and repeated a few times,
        /// since the response is not exactly linear.
        /// </summary>
        private System.Collections.IEnumerator Calibrate()
        {
            var s = Snapshot;
            if (float.IsNaN(s.ProbeAmbient)) { Debug.Log($"[{ShipyardVersion.Name}] design scene: lighting not calibrated (no flight probe)"); yield break; }
            var quad = SkyCapture.MakeProbe(ProbeLayer, out var mat);
            if (quad == null) yield break;
            var cam = editorCam;
            var saved = SkyCapture.CamState.Save(cam);
            var rt = new RenderTexture(64, 64, 24, RenderTextureFormat.ARGB32) { antiAliasing = 1 };
            rt.Create();
            var root = s.Root.transform;
            SkyCapture.PoseProbe(quad, root.position, root.rotation * s.ProbeUpLocal, out var cp, out var cr);
            // The editor camera itself renders the probe (its rendering path and the mods' components on it light parts),
            // posed just before culling because the editor camera scripts move it in LateUpdate.
            Camera.CameraCallback onPreCull = c => { if (c == cam) cam.transform.SetPositionAndRotation(cp, cr); };
            int sunMask = Sun.cullingMask;
            var log = new System.Text.StringBuilder();
            float ambient = float.NaN, sunScale = 1f;
            bool sunOn = Sun.enabled;
            bool lampOn = WorkLamp != null && WorkLamp.enabled;
            if (WorkLamp != null) WorkLamp.enabled = false;
            var skyOn = SkyCamera != null && SkyCamera.enabled;
            if (SkyCamera != null) SkyCamera.enabled = false;
            System.Collections.IEnumerator Measure(System.Action<float> got)
            {
                yield return null;
                yield return null;
                yield return new WaitForEndOfFrame();
                got(SkyCapture.ReadProbe(rt));
            }
            var otherLights = new List<(Light l, int mask)>();
            foreach (var l in FindObjectsOfType<Light>())
                if (l != Sun && (l.cullingMask & (1 << ProbeLayer)) != 0) { otherLights.Add((l, l.cullingMask)); l.cullingMask &= ~(1 << ProbeLayer); }
            Camera.onPreCull += onPreCull;
            try
            {
                cam.targetTexture = rt;
                cam.rect = new Rect(0, 0, 1, 1);
                cam.fieldOfView = 25f;
                cam.aspect = 1f;
                cam.cullingMask = 1 << ProbeLayer;
                cam.clearFlags = CameraClearFlags.SolidColor;
                for (int it = 0; it < 8 && !restored; it++)
                {
                    Sun.cullingMask = sunMask & ~(1 << ProbeLayer);
                    yield return Measure(v => ambient = v);
                    if (restored) yield break;
                    float k = ambient > 0.005f ? Mathf.Clamp(s.ProbeAmbient / ambient, 0.25f, 4f) : 1f;
                    log.Append($" ambient {ambient:F3}->x{k:F2}");
                    if (Mathf.Abs(k - 1f) > 0.02f)
                    {
                        // Ambient also reaches surfaces as reflections (the sky reflection cubemap, Deferred's editor probe).
                        reflectionScale = Mathf.Clamp01(reflectionScale * k);
                        RenderSettings.reflectionIntensity = reflectionScale;
                        foreach (var rp in FindObjectsOfType<ReflectionProbe>())
                        {
                            if (!probeIntensity.ContainsKey(rp)) probeIntensity[rp] = rp.intensity;
                            rp.intensity = probeIntensity[rp] * reflectionScale;
                        }
                        s.AmbientLight *= k; s.AmbientSky *= k; s.AmbientEquator *= k; s.AmbientGround *= k;
                        var sh = s.AmbientProbe; sh *= k; s.AmbientProbe = sh;
                        ApplyRenderSettings();
                    }
                    if (!sunOn || float.IsNaN(s.ProbeSunDirect)) continue;
                    Sun.cullingMask = sunMask;
                    Sun.intensity = s.SunIntensity * sunScale;
                    float total = 0;
                    yield return Measure(v => total = v);
                    if (restored) yield break;
                    float direct = total - ambient;
                    float f = direct > 0.005f ? Mathf.Clamp(s.ProbeSunDirect / direct, 0.5f, 2f) : 1f;
                    sunScale = Mathf.Clamp(sunScale * f, 0.1f, 10f);
                    log.Append($" sun {direct:F3}->x{f:F2}");
                }
            }
            finally
            {
                Camera.onPreCull -= onPreCull;
                saved.Restore();
                foreach (var (l, m) in otherLights) if (l != null) l.cullingMask = m;
                if (SkyCamera != null) SkyCamera.enabled = skyOn;
                if (WorkLamp != null && lampOn) WorkLamp.enabled = true;
                if (Sun != null)
                {
                    Sun.cullingMask = sunMask;
                    Sun.intensity = s.SunIntensity * sunScale * s.SunVisibility;
                }
                Destroy(quad);
                Destroy(mat);
                rt.Release();
                Destroy(rt);
            }
            Debug.Log($"[{ShipyardVersion.Name}] design scene: lighting calibrated to flight (ambient target {s.ProbeAmbient:F3}, sun direct target {s.ProbeSunDirect:F3}):{log}; "
                + $"reflections x{reflectionScale:F2} ({probeIntensity.Count} probes), sun scale {sunScale:F2} times visibility {s.SunVisibility:F2}: intensity {(Sun != null ? Sun.intensity : 0):F2}, ambient {RenderSettings.ambientLight}");
        }

        /// <summary>RenderSettings.customReflection (normally the VAB/SPH cubemap) from the captured sky (PLAN §6.1).</summary>
        private void BuildReflection()
        {
            int size = Mathf.Clamp(Mathf.NextPowerOfTwo(Snapshot.CubemapSize / 4), 64, 512);
            reflection = new Cubemap(size, TextureFormat.RGBA32, true) { name = "KSPShipyard reflection" };
            owned.Add(reflection);
            var rot = SkyCamera.transform.rotation;
            SkyCamera.transform.rotation = Quaternion.identity;
            bool ok = SkyCamera.RenderToCubemap(reflection);
            SkyCamera.transform.rotation = rot;
            if (!ok) { Debug.LogWarning($"[{ShipyardVersion.Name}] design scene: reflection cubemap render failed"); return; }
            RenderSettings.customReflection = reflection;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
            Debug.Log($"[{ShipyardVersion.Name}] design scene: reflection cubemap {size}px from the captured sky");
        }

        /// <summary>Any way out of the editor (Exit, Begin, Space Center, main menu) restores before the next scene starts.</summary>
        private void OnSceneLoadRequested(GameScenes scene)
        {
            Restore();
            ModCompat.DesignViewClosed(scene);
        }

        private void OnDestroy()
        {
            GameEvents.onGameSceneLoadRequested.Remove(OnSceneLoadRequested);
            Restore();
            foreach (var o in owned) if (o != null) Destroy(o);
            owned.Clear();
        }
    }
}
