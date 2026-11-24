using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using KSPShipyard.Geometry;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace KSPShipyard
{
    /// <summary>An oriented box (centre plus three half-axis vectors) in the build port frame, for the overlap warning (PLAN §7.2).</summary>
    public struct Obb
    {
        public Vector3 Center, A0, A1, A2;

        public static Obb From(Matrix4x4 m, Bounds local) => new Obb
        {
            Center = m.MultiplyPoint3x4(local.center),
            A0 = m.MultiplyVector(new Vector3(local.extents.x, 0, 0)),
            A1 = m.MultiplyVector(new Vector3(0, local.extents.y, 0)),
            A2 = m.MultiplyVector(new Vector3(0, 0, local.extents.z)),
        };

        public Obb Transformed(Matrix4x4 m) => new Obb
        {
            Center = m.MultiplyPoint3x4(Center), A0 = m.MultiplyVector(A0), A1 = m.MultiplyVector(A1), A2 = m.MultiplyVector(A2),
        };

        private float Project(Vector3 l) => Mathf.Abs(Vector3.Dot(A0, l)) + Mathf.Abs(Vector3.Dot(A1, l)) + Mathf.Abs(Vector3.Dot(A2, l));

        /// <summary>Separating-axis test; boxes overlap only if they interpenetrate by more than <paramref name="tolerance"/> on every axis.</summary>
        public static bool Overlap(Obb a, Obb b, float tolerance)
        {
            var d = b.Center - a.Center;
            var aa = new[] { a.A0, a.A1, a.A2 };
            var bb = new[] { b.A0, b.A1, b.A2 };
            bool Separated(Vector3 l)
            {
                float m = l.magnitude;
                if (m < 1e-6f) return false;
                l /= m;
                return Mathf.Abs(Vector3.Dot(d, l)) >= a.Project(l) + b.Project(l) - tolerance;
            }
            foreach (var x in aa) if (Separated(x)) return false;
            foreach (var y in bb) if (Separated(y)) return false;
            foreach (var x in aa)
                foreach (var y in bb)
                    if (Separated(Vector3.Cross(x, y))) return false;
            return true;
        }
    }

    /// <summary>
    /// The static scene of the construction craft's real location (PLAN §6.2), taken in flight at "Design craft here" and shown
    /// by <see cref="DesignScene"/>. Everything is stored in the build port frame: <see cref="Root"/>'s children are posed
    /// relative to it, the sky faces are rendered along the design view's world axes, and lights are port-frame rotations.
    /// </summary>
    public sealed class SceneSnapshot
    {
        public const int SkyLayer = 18;
        public const int SceneryLayer = 15;
        /// <summary>Layers of vessels, kerbals, IVA and effects, hidden from the environment capture (vessels are copied separately).</summary>
        private const int VesselLayers = (1 << 0) | (1 << 1) | (1 << 16) | (1 << 17) | (1 << 20) | (1 << 21) | (1 << 24) | (1 << 31);

        /// <summary>Holds every copied renderer, posed in the port frame. DontDestroyOnLoad; inactive until the design view arranges it.</summary>
        public GameObject Root;
        /// <summary>Sky faces along the design view's +X, -X, +Y, -Y, +Z, -Z (camera up: +Y, except -Z/+Z for the ±Y faces).</summary>
        public Texture[] SkyFaces = new Texture[6];
        public int CubemapSize;

        // Lighting (PLAN §6.2 step 5); rotations in the port frame.
        public bool SunEnabled;
        public Quaternion SunRotation = Quaternion.identity;
        public Color SunColor = Color.white;
        public float SunIntensity = 1f;
        public LightShadows SunShadows = LightShadows.Soft;
        public float SunShadowStrength = 1f, SunShadowBias = 0.05f, SunShadowNormalBias = 0.4f;
        public AmbientMode AmbientMode;
        public Color AmbientLight, AmbientSky, AmbientEquator, AmbientGround;
        public float AmbientIntensity;
        public bool Fog;
        public Color FogColor;
        public FogMode FogMode;
        public float FogDensity, FogStart, FogEnd;
        public float ShadowDistance;
        public int ShadowCascades;
        public Vector3 ShadowCascade4Split;
        public bool PlanetShine;
        public Quaternion PlanetShineRotation = Quaternion.identity;
        public Color PlanetShineColor;
        public float PlanetShineIntensity;
        public float FlightFov = 60f;

        /// <summary>A point or spot light near the port (KSC lamps, vessel lights), port frame.</summary>
        public struct LocalLight
        {
            public LightType Type;
            public Vector3 Position;
            public Quaternion Rotation;
            public Color Color;
            public float Intensity, Range, SpotAngle;
            public LightShadows Shadows;
            public int CullingMask;
        }
        public readonly List<LocalLight> Lights = new List<LocalLight>();

        /// <summary>Shader globals that KSP sets per scene (ambient boost, underwater fog); the flight values are reapplied.</summary>
        public static readonly string[] GlobalFloats = { "_SpecularAmbientBoostDiffuse", "_SpecularAmbientBoostEmissive", "_UnderwaterMinAlphaFogDistance",
            "_UnderwaterMaxAlbedoFog", "_UnderwaterMaxAlphaFog", "_UnderwaterAlbedoDistanceScalar", "_UnderwaterAlphaDistanceScalar" };
        public static readonly string[] GlobalVectors = { "_UnderwaterFogColor", "_LocalCameraPos", "_LocalCameraDir" };
        public readonly Dictionary<string, float> Floats = new Dictionary<string, float>();
        public readonly Dictionary<string, Vector4> Vectors = new Dictionary<string, Vector4>();

        /// <summary>Collider boxes of the construction craft (build port excluded), port frame.</summary>
        public readonly List<Obb> CraftBoxes = new List<Obb>();

        // Statistics for the log and the dev driver.
        public int CraftRenderers, VesselCount, VesselRenderers, TerrainQuads, SceneryRenderers, CopiedMeshes, SharedMeshes, Materials;
        public long CopiedVertices;
        public double MsSky, MsCraft, MsVessels, MsTerrain, MsTotal;
        public readonly List<string> Fallbacks = new List<string>();
        public readonly List<string> Notes = new List<string>();

        private readonly List<UnityEngine.Object> owned = new List<UnityEngine.Object>();
        private readonly Dictionary<Material, Material> materialCopies = new Dictionary<Material, Material>();
        private Transform craftRoot, vesselRoot, terrainRoot;
        private readonly List<Renderer> copiedScenery = new List<Renderer>();
        public string FlightReflection = "";

        public string Describe() =>
            $"cubemap {CubemapSize}px/face, craft renderers {CraftRenderers}, vessels {VesselCount} ({VesselRenderers} renderers), terrain quads {TerrainQuads}, "
            + $"other scenery {SceneryRenderers}, local lights {Lights.Count}, meshes copied {CopiedMeshes} ({CopiedVertices} verts) shared {SharedMeshes}, materials {Materials}, craft boxes {CraftBoxes.Count}; "
            + $"sun {(SunEnabled ? "on" : "off")} intensity {SunIntensity:F2} colour {SunColor}, ambient {AmbientMode} {AmbientLight}; "
            + $"times sky {MsSky:F0} ms craft {MsCraft:F0} ms vessels {MsVessels:F0} ms terrain {MsTerrain:F0} ms total {MsTotal:F0} ms; "
            + $"flight reflection {FlightReflection}; fallbacks [{string.Join(", ", Fallbacks)}]";

        public void Dispose()
        {
            if (Root != null) UnityEngine.Object.Destroy(Root);
            Root = null;
            foreach (var o in owned)
            {
                if (o == null) continue;
                if (o is RenderTexture rt) rt.Release();
                UnityEngine.Object.Destroy(o);
            }
            owned.Clear();
            materialCopies.Clear();
            SkyFaces = new Texture[6];
            Debug.Log($"[{ShipyardVersion.Name}] scene snapshot disposed");
        }

        // ---------------- capture (flight) ----------------

        public static SceneSnapshot Capture(ModuleShipyardPort port, ConstructionContext ctx, ShipyardSettings s)
        {
            var total = Stopwatch.StartNew();
            var snap = new SceneSnapshot();
            port.GetFrame(out var framePos, out var frameRot);
            snap.Root = new GameObject("KSPShipyard snapshot");
            UnityEngine.Object.DontDestroyOnLoad(snap.Root);
            snap.Root.transform.SetPositionAndRotation(framePos, frameRot);
            snap.craftRoot = Child(snap.Root.transform, "construction craft");
            snap.vesselRoot = Child(snap.Root.transform, "vessels");
            snap.terrainRoot = Child(snap.Root.transform, "terrain");
            // Flight world rotation of the design view's axes (the design view puts the port frame at FrameToEditorRotation).
            var editorToWorld = frameRot * Quaternion.Inverse(ctx.FrameToEditorRotation());

            Run(snap, "lighting", () => snap.CaptureLighting(frameRot));
            var sw = Stopwatch.StartNew();
            Run(snap, "construction craft", () => snap.CaptureCraft(port.vessel, port.part));
            snap.MsCraft = sw.Elapsed.TotalMilliseconds;
            sw = Stopwatch.StartNew();
            Run(snap, "vessels", () => snap.CaptureVessels(port.vessel, framePos, (float)s.SnapshotVesselRadius));
            snap.MsVessels = sw.Elapsed.TotalMilliseconds;
            sw = Stopwatch.StartNew();
            Run(snap, "terrain", () => snap.CaptureTerrain(port.vessel, framePos, (float)s.SnapshotTerrainRadius));
            snap.MsTerrain = sw.Elapsed.TotalMilliseconds;
            // After the terrain copy: what was copied is hidden from the sky capture, so it isn't drawn twice (the cubemap
            // is seen from the port, the copies from the design camera, which would show near objects in two places).
            sw = Stopwatch.StartNew();
            foreach (var r in snap.copiedScenery) if (r != null) r.enabled = false;
            try { Run(snap, "sky", () => snap.CaptureSky(framePos, editorToWorld, Mathf.Clamp(s.SnapshotCubemapSize, 64, 4096))); }
            finally { foreach (var r in snap.copiedScenery) if (r != null) r.enabled = true; }
            snap.copiedScenery.Clear();
            snap.MsSky = sw.Elapsed.TotalMilliseconds;
            snap.Materials = snap.materialCopies.Count;
            snap.Root.SetActive(false);
            snap.MsTotal = total.Elapsed.TotalMilliseconds;
            Debug.Log($"[{ShipyardVersion.Name}] scene snapshot taken: {snap.Describe()}");
            foreach (var n in snap.Notes) Debug.Log($"[{ShipyardVersion.Name}] snapshot note: {n}");
            return snap;
        }

        private static void Run(SceneSnapshot snap, string what, Action a)
        {
            try { a(); }
            catch (Exception e)
            {
                snap.Notes.Add(what + " failed: " + e.Message);
                Debug.LogError($"[{ShipyardVersion.Name}] snapshot: {what} failed: {e}");
            }
        }

        private static Transform Child(Transform parent, string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            return go.transform;
        }

        private Quaternion ToFrame(Quaternion world) => Quaternion.Inverse(Root.transform.rotation) * world;

        private void CaptureLighting(Quaternion frameRot)
        {
            var sun = Sun.Instance != null ? Sun.Instance.sunLight : null;
            if (sun != null)
            {
                SunEnabled = sun.enabled && sun.gameObject.activeInHierarchy && sun.intensity > 0f;
                SunRotation = ToFrame(sun.transform.rotation);
                SunColor = sun.color;
                SunIntensity = sun.intensity;
                SunShadows = sun.shadows;
                SunShadowStrength = sun.shadowStrength;
                SunShadowBias = sun.shadowBias;
                SunShadowNormalBias = sun.shadowNormalBias;
            }
            else Notes.Add("no Sun.Instance.sunLight");
            AmbientMode = RenderSettings.ambientMode;
            AmbientLight = RenderSettings.ambientLight;
            AmbientSky = RenderSettings.ambientSkyColor;
            AmbientEquator = RenderSettings.ambientEquatorColor;
            AmbientGround = RenderSettings.ambientGroundColor;
            AmbientIntensity = RenderSettings.ambientIntensity;
            Fog = RenderSettings.fog;
            FogColor = RenderSettings.fogColor;
            FogMode = RenderSettings.fogMode;
            FogDensity = RenderSettings.fogDensity;
            FogStart = RenderSettings.fogStartDistance;
            FogEnd = RenderSettings.fogEndDistance;
            ShadowDistance = QualitySettings.shadowDistance;
            ShadowCascades = QualitySettings.shadowCascades;
            ShadowCascade4Split = QualitySettings.shadowCascade4Split;
            foreach (var n in GlobalFloats) Floats[n] = Shader.GetGlobalFloat(n);
            foreach (var n in GlobalVectors) Vectors[n] = Shader.GetGlobalVector(n);
            FlightReflection = $"{RenderSettings.defaultReflectionMode} {(RenderSettings.customReflection != null ? RenderSettings.customReflection.name : "none")}";
            if (FlightCamera.fetch != null && FlightCamera.fetch.mainCamera != null) FlightFov = FlightCamera.fetch.mainCamera.fieldOfView;

            // Planet shine (a mod feature, e.g. Scatterer/PlanetShine): another directional light that lights local space.
            foreach (var l in UnityEngine.Object.FindObjectsOfType<Light>())
            {
                if (l == sun || l.type != LightType.Directional || !l.enabled || l.intensity <= 0f || (l.cullingMask & 1) == 0) continue;
                if (l.name.IndexOf("shine", StringComparison.OrdinalIgnoreCase) < 0) continue;
                PlanetShine = true;
                PlanetShineRotation = ToFrame(l.transform.rotation);
                PlanetShineColor = l.color;
                PlanetShineIntensity = l.intensity;
                Notes.Add("planet-shine light '" + l.name + "'");
                break;
            }
        }

        // ---- environment (PLAN §6.2 step 1) ----

        private static readonly Vector3[] FaceDir = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
        private static readonly Vector3[] FaceUp = { Vector3.up, Vector3.up, Vector3.back, Vector3.forward, Vector3.up, Vector3.up };

        public static Quaternion FaceRotation(int face) => Quaternion.LookRotation(FaceDir[face], FaceUp[face]);

        /// <summary>The flight camera stack in render order: galaxy, scaled space, local (far to near).</summary>
        private static List<Camera> FlightStack(out string describe)
        {
            var list = new List<Camera>();
            var sc = ScaledCamera.Instance;
            if (sc != null && sc.galaxyCamera != null) list.Add(sc.galaxyCamera);
            if (sc != null && sc.cam != null) list.Add(sc.cam);
            if (FlightCamera.fetch != null && FlightCamera.fetch.cameras != null)
                list.AddRange(FlightCamera.fetch.cameras.Where(c => c != null));
            list = list.Distinct().OrderBy(c => c.depth).ToList();
            describe = string.Join("; ", list.Select(c => $"{c.name} d{c.depth} {c.clearFlags} mask 0x{c.cullingMask:X} clip {c.nearClipPlane:G3}..{c.farClipPlane:G3} hdr {c.allowHDR} en {c.enabled}"));
            return list;
        }

        /// <summary>
        /// Renders the flight camera stack into six faces with temporary copies of the cameras (Camera.CopyFrom), so no flight
        /// camera is ever modified. The copies sit at the port, each layer clears depth only, and vessels are hidden.
        /// </summary>
        private void CaptureSky(Vector3 framePos, Quaternion editorToWorld, int size)
        {
            CubemapSize = size;
            var stack = FlightStack(out var desc).Where(c => c.enabled && c.gameObject.activeInHierarchy).ToList();
            Debug.Log($"[{ShipyardVersion.Name}] snapshot: camera stack {desc}");
            if (stack.Count == 0) { Notes.Add("no flight cameras"); return; }
            var scaledCam = ScaledCamera.Instance != null ? ScaledCamera.Instance.cam : null;
            var galaxyCam = ScaledCamera.Instance != null ? ScaledCamera.Instance.galaxyCamera : null;
            var rt = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32) { name = "KSPShipyard sky capture", antiAliasing = 1 };
            rt.Create();
            bool copy = (SystemInfo.copyTextureSupport & CopyTextureSupport.RTToTexture) != 0;
            var temps = new List<(Camera cam, Vector3 pos)>();
            var go = new GameObject("KSPShipyard capture cameras");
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
                    if (i > 0 && (c.clearFlags == CameraClearFlags.Skybox || c.clearFlags == CameraClearFlags.SolidColor)) c.clearFlags = CameraClearFlags.Depth;
                    Vector3 pos;
                    if (src == galaxyCam) pos = src.transform.position;
                    else if (src == scaledCam) pos = ScaledSpace.LocalToScaledSpace(framePos);
                    else { pos = framePos; c.cullingMask = src.cullingMask & ~VesselLayers; }
                    temps.Add((c, pos));
                }
                for (int f = 0; f < 6; f++)
                {
                    var rot = editorToWorld * FaceRotation(f);
                    RenderTexture.active = rt;
                    GL.Clear(true, true, Color.black);
                    foreach (var (c, pos) in temps)
                    {
                        c.transform.SetPositionAndRotation(pos, rot);
                        c.Render();
                    }
                    Texture face;
                    if (copy)
                    {
                        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { name = "KSPShipyard sky face " + f, wrapMode = TextureWrapMode.Clamp };
                        Graphics.CopyTexture(rt, tex);
                        face = tex;
                    }
                    else
                    {
                        var keep = new RenderTexture(size, size, 0, RenderTextureFormat.ARGB32) { name = "KSPShipyard sky face " + f, wrapMode = TextureWrapMode.Clamp };
                        Graphics.Blit(rt, keep);
                        face = keep;
                    }
                    SkyFaces[f] = face;
                    owned.Add(face);
                }
            }
            finally
            {
                RenderTexture.active = prevActive;
                foreach (var (c, _) in temps) if (c != null) c.targetTexture = null;
                UnityEngine.Object.Destroy(go);
                rt.Release();
                UnityEngine.Object.Destroy(rt);
            }
        }

        // ---- vessels (PLAN §6.2 steps 2, 3) ----

        private static int VisibleMask()
        {
            var cam = FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null;
            return cam != null ? cam.cullingMask : ~0;
        }

        private void CaptureCraft(Vessel v, Part port)
        {
            int mask = VisibleMask();
            var toFrame = Root.transform.worldToLocalMatrix;
            foreach (var p in v.parts)
            {
                if (p == port) continue;   // the proxy root stands in its place
                CraftRenderers += CopyPart(p, craftRoot, mask, null);
                foreach (var c in p.GetComponentsInChildren<Collider>(false))
                {
                    if (c == null || !c.enabled || c.isTrigger) continue;
                    if (!ColliderBounds(c, out var lb)) continue;
                    CraftBoxes.Add(Obb.From(toFrame * c.transform.localToWorldMatrix, lb));
                }
            }
        }

        public static bool ColliderBounds(Collider c, out Bounds lb)
        {
            switch (c)
            {
                case BoxCollider b: lb = new Bounds(b.center, b.size); return true;
                case SphereCollider s: lb = new Bounds(s.center, Vector3.one * 2 * s.radius); return true;
                case CapsuleCollider cc:
                    var size = Vector3.one * 2 * cc.radius;
                    size[Mathf.Clamp(cc.direction, 0, 2)] = Mathf.Max(cc.height, 2 * cc.radius);
                    lb = new Bounds(cc.center, size);
                    return true;
                case MeshCollider m when m.sharedMesh != null: lb = m.sharedMesh.bounds; return true;
                default: lb = default; return false;
            }
        }

        private void CaptureVessels(Vessel own, Vector3 framePos, float radius)
        {
            int mask = VisibleMask();
            foreach (var v in FlightGlobals.VesselsLoaded)
            {
                if (v == null || v == own || v.parts == null || v.parts.Count == 0) continue;
                float d = float.MaxValue;
                foreach (var p in v.parts) if (p != null) d = Mathf.Min(d, Vector3.Distance(p.transform.position, framePos));
                if (d > radius) continue;
                bool marker = BuildAreaCollector.IsPlacedGroundMarker(v);
                var root = Child(vesselRoot, v.vesselName);
                int n = 0;
                foreach (var p in v.parts) n += CopyPart(p, root, mask, marker ? (Color?)BuildAreaVisual.GroundColor : null);
                if (n == 0)
                    Notes.Add($"vessel '{v.vesselName}' has no copyable renderers: " + string.Join("; ", v.parts.SelectMany(p => p.GetComponentsInChildren<Renderer>(true))
                        .Select(r => $"{r.GetType().Name} {r.name} L{r.gameObject.layer} en {r.enabled} act {r.gameObject.activeInHierarchy}")));
                VesselCount++;
                VesselRenderers += n;
                Notes.Add($"vessel '{v.vesselName}' at {d:F0} m: {n} renderers{(marker ? " (placed ground marker, highlighted)" : "")}");
            }
        }

        private int CopyPart(Part p, Transform parent, int mask, Color? rim)
        {
            if (p == null) return 0;
            HashSet<Mesh> prefabMeshes = null;
            if (p.partInfo != null && p.partInfo.partPrefab != null)
                prefabMeshes = new HashSet<Mesh>(p.partInfo.partPrefab.GetComponentsInChildren<MeshFilter>(true).Select(f => f.sharedMesh).Where(m => m != null));
            int n = 0;
            if (Diagnose)
                Notes.Add("renderers of " + p.partInfo?.name + ": " + string.Join("; ", p.GetComponentsInChildren<Renderer>(true).Select(r =>
                    $"{r.name} L{r.gameObject.layer} en {r.enabled} act {r.gameObject.activeInHierarchy} {(r.sharedMaterial != null && r.sharedMaterial.mainTexture != null ? r.sharedMaterial.mainTexture.name : "-")}")));
            foreach (var r in p.GetComponentsInChildren<Renderer>(false))
            {
                if (!r.enabled || !r.gameObject.activeInHierarchy || ((1 << r.gameObject.layer) & mask) == 0) continue;
                if (r.transform.root.GetComponent<Part>() == null && r.transform.root.name.StartsWith("KSPShipyard")) continue;   // our drawings
                if (CopyRenderer(r, parent, 0, m => prefabMeshes != null && prefabMeshes.Contains(m), rim) != null)
                {
                    if (n == 0 && Diagnose) Notes.Add("material " + p.partInfo.name + "/" + r.name + ": " + DescribeMaterial(r));
                    n++;
                }
            }
            return n;
        }

        /// <summary>A static copy of one renderer under <paramref name="parent"/>, same world pose. Returns null if it has no mesh.</summary>
        private GameObject CopyRenderer(Renderer r, Transform parent, int layer, Func<Mesh, bool> shareMesh, Color? rim = null)
        {
            Mesh mesh;
            bool baked = false;
            if (r is SkinnedMeshRenderer smr)
            {
                if (smr.sharedMesh == null) return null;
                mesh = new Mesh { name = smr.sharedMesh.name + " (baked)" };
                smr.BakeMesh(mesh);
                owned.Add(mesh);
                baked = true;
                CopiedMeshes++;
                CopiedVertices += mesh.vertexCount;
            }
            else if (r is MeshRenderer)
            {
                var mf = r.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) return null;
                mesh = mf.sharedMesh;
                if (shareMesh(mesh) || !mesh.isReadable) SharedMeshes++;
                else
                {
                    mesh = UnityEngine.Object.Instantiate(mesh);
                    mesh.name = mf.sharedMesh.name + " (snapshot)";
                    owned.Add(mesh);
                    CopiedMeshes++;
                    CopiedVertices += mesh.vertexCount;
                }
            }
            else return null;

            var go = new GameObject(r.name);
            go.layer = layer;
            var t = go.transform;
            t.SetParent(parent, false);
            t.position = r.transform.position;
            t.rotation = r.transform.rotation;
            // BakeMesh already applies the renderer's scale.
            t.localScale = baked ? Vector3.one : DivideScale(r.transform.lossyScale, parent.lossyScale);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = r.sharedMaterials.Select(m => CopyMaterial(m, rim)).ToArray();
            mr.shadowCastingMode = r.shadowCastingMode;
            mr.receiveShadows = r.receiveShadows;
            if (r.HasPropertyBlock())
            {
                var mpb = new MaterialPropertyBlock();
                r.GetPropertyBlock(mpb);
                mr.SetPropertyBlock(mpb);
            }
            return go;
        }

        /// <summary>Log the first renderer of each part's material details (dev diagnostics).</summary>
        public static bool Diagnose = true;

        public static string DescribeMaterial(Renderer r)
        {
            var m = r.sharedMaterial;
            if (m == null) return "no material";
            string s = $"shader {m.shader.name} tex {(m.mainTexture != null ? m.mainTexture.name : "-")} color {(m.HasProperty("_Color") ? m.GetColor("_Color").ToString() : "-")}";
            if (r.HasPropertyBlock())
            {
                var mpb = new MaterialPropertyBlock();
                r.GetPropertyBlock(mpb);
                foreach (var k in new[] { "_Color", "_RimColor", "_TemperatureColor", "_BurnColor", "_Opacity", "_MainTex_ST" })
                    s += $" mpb{k}={mpb.GetVector(k)}";
                var t = mpb.GetTexture("_MainTex");
                if (t != null) s += " mpb_MainTex=" + t.name;
            }
            return s;
        }

        private static Vector3 DivideScale(Vector3 a, Vector3 b) => new Vector3(a.x / b.x, a.y / b.y, a.z / b.z);

        private Material CopyMaterial(Material m, Color? rim)
        {
            if (m == null) return null;
            if (rim == null && materialCopies.TryGetValue(m, out var c)) return c;
            c = new Material(m) { name = m.name + " (snapshot)" };
            if (rim != null)
            {
                if (c.HasProperty("_RimColor")) c.SetColor("_RimColor", rim.Value);
                if (c.HasProperty("_RimFalloff")) c.SetFloat("_RimFalloff", 1.5f);
            }
            else materialCopies[m] = c;
            owned.Add(c);
            return c;
        }

        // ---- terrain (PLAN §6.2 step 4) ----

        private static bool IsScatter(Transform t)
        {
            for (; t != null; t = t.parent)
                foreach (var mb in t.GetComponents<MonoBehaviour>())
                    if (mb != null && mb.GetType().Name.IndexOf("Scatter", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private void CaptureTerrain(Vessel v, Vector3 framePos, float radius)
        {
            float r2 = radius * radius;
            int quadsSeen = 0;
            foreach (var r in UnityEngine.Object.FindObjectsOfType<Renderer>())
            {
                if (!(r is MeshRenderer) && !(r is SkinnedMeshRenderer)) continue;   // flags are skinned cloth
                int layer = r.gameObject.layer;
                if (layer != SceneryLayer && layer != 4) continue;
                if (!r.enabled || !r.gameObject.activeInHierarchy) continue;
                if (r.bounds.SqrDistance(framePos) > r2) continue;
                bool quad = r.GetComponent<PQ>() != null;
                if (quad) quadsSeen++;
                if (!quad && IsScatter(r.transform)) continue;
                // Layer 0: the design view's camera draws it with the parts (the editor keeps the planet's real local
                // scenery on layer 15, which must stay hidden).
                var go = CopyRenderer(r, terrainRoot, 0, m => false);
                if (go == null) continue;
                copiedScenery.Add(r);
                if (quad) TerrainQuads++;
                else SceneryRenderers++;
            }
            foreach (var l in UnityEngine.Object.FindObjectsOfType<Light>())
            {
                if ((l.type != LightType.Point && l.type != LightType.Spot) || !l.enabled || !l.gameObject.activeInHierarchy || l.intensity <= 0f) continue;
                if (l.gameObject.layer == 20 || (l.cullingMask & ((1 << 0) | (1 << SceneryLayer))) == 0) continue;   // IVA / scaled-space lights
                if (l.range > 2 * radius || (l.transform.position - framePos).magnitude > radius + l.range) continue;
                Notes.Add($"local light '{l.name}' {l.type} range {l.range:F0} intensity {l.intensity:F2} layer {l.gameObject.layer} mask 0x{l.cullingMask:X}");
                Lights.Add(new LocalLight
                {
                    Type = l.type, Position = Root.transform.InverseTransformPoint(l.transform.position), Rotation = ToFrame(l.transform.rotation),
                    Color = l.color, Intensity = l.intensity, Range = l.range, SpotAngle = l.spotAngle, Shadows = l.shadows, CullingMask = l.cullingMask,
                });
            }
            if (quadsSeen == 0) Notes.Add("no terrain quads within " + radius + " m");
        }
    }
}
