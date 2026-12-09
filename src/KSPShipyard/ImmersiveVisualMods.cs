using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>
    /// PLAN §15 (always-immersive): the visual mods (Parallax, Scatterer, EVE, Deferred ...) start only in the scenes that show the
    /// world (FLIGHT, SPACECENTER, TRACKSTATION) and destroy or idle themselves elsewhere, so in the editor scene the world we turn
    /// on is drawn without them (black Parallax terrain, no Scatterer sky). While the world is shown around the editor:
    /// <list type="bullet">
    /// <item>their code reads SPACECENTER from HighLogic.LoadedScene (a transpiler on the listed assemblies only; KSP's and every
    /// other mod's code keep reading EDITOR), and Camera.main is the flight camera that draws the world;</item>
    /// <item>their KSPAddons that AddonLoader starts for the Space Center are started as it would start them there (the editor
    /// scene's own instances of every-scene addons, initialised for the editor, are replaced); they live in the editor scene and
    /// go with it.</item>
    /// </list>
    /// Assemblies: KSPSHIPYARD_SETTINGS immersiveVisualMod (assembly names), default <see cref="DefaultAssemblies"/>.
    /// </summary>
    public static class ImmersiveVisualMods
    {
        public static Harmony Harmony;
        internal static readonly string[] DefaultAssemblies =
        {
            "Scatterer", "ParallaxContinued", "Deferred",
            "Atmosphere", "CelestialShadows", "CityLights", "EVEManager", "PartFX", "PQSManager", "Terrain", "TextureConfig", "Utils",
        };

        /// <summary>The visual mods see the Space Center scene.</summary>
        public static bool Presenting { get; private set; }

        private static bool patched;
        private static readonly HashSet<Assembly> running = new HashSet<Assembly>();
        /// <summary>While presenting, AddonLoader must not start the visual mods again: a VAB <-> SPH switch loads the building
        /// scenes additively and each load runs StartAddons(EDITOR). Their Awake reads SPACECENTER (transpiler), so a second
        /// Scatterer (its "duplicate instance" path still runs the full set-up and its OnDestroy cleanup) and a second EVE manager
        /// would set up the sky, ocean and clouds again on top of the running ones.</summary>
        internal static bool Blocks(Type t) => Presenting && t != null && running.Contains(t.Assembly);
        private static readonly List<GameObject> started = new List<GameObject>();
        private static readonly FieldInfo loadedScene = AccessTools.Field(typeof(HighLogic), nameof(HighLogic.LoadedScene));
        private static readonly MethodInfo cameraMain = AccessTools.PropertyGetter(typeof(Camera), nameof(Camera.main));

        public static GameScenes SceneCopy;
        private static readonly FieldInfo sceneCopy = AccessTools.Field(typeof(ImmersiveVisualMods), nameof(SceneCopy));
        public static GameScenes Scene() => Presenting ? GameScenes.SPACECENTER : HighLogic.LoadedScene;
        public static Camera MainCamera()
        {
            if (Presenting && FlightCamera.fetch != null && FlightCamera.fetch.mainCamera != null) return FlightCamera.fetch.mainCamera;
            return Camera.main;
        }

        private static HashSet<string> Names()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var nodes = GameDatabase.Instance?.GetConfigNodes(ShipyardConfig.NodeName);
            if (nodes != null && nodes.Length > 0) foreach (var v in nodes[0].GetValues("immersiveVisualMod")) if (!string.IsNullOrEmpty(v)) names.Add(v.Trim());
            if (names.Count == 0) foreach (var n in DefaultAssemblies) names.Add(n);
            return names;
        }

        private static List<Assembly> Assemblies()
        {
            var names = Names();
            return AssemblyLoader.loadedAssemblies.Where(a => a.assembly != null && names.Contains(a.assembly.GetName().Name)).Select(a => a.assembly).Distinct().ToList();
        }

        private static IEnumerable<Type> Types(Assembly a)
        {
            try { return a.GetTypes(); } catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null); }
        }

        /// <summary>Once: every method of the visual mods that reads HighLogic.LoadedScene or Camera.main gets the redirect.</summary>
        private static void Patch(List<Assembly> asms)
        {
            if (patched || Harmony == null) return;
            patched = true;
            int n = 0, failed = 0;
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (var a in asms)
                foreach (var t in Types(a))
                {
                    if (t.IsGenericTypeDefinition) continue;
                    IEnumerable<MethodBase> methods;
                    try { methods = t.GetMethods(all).Where(m => !m.IsAbstract && !m.IsGenericMethodDefinition).Cast<MethodBase>().Concat(t.GetConstructors(all).Where(c => !c.IsStatic)); }
                    catch { continue; }
                    foreach (var m in methods)
                    {
                        try
                        {
                            if (m.GetMethodBody() == null || !Reads(m)) continue;
                            Harmony.Patch(m, transpiler: new HarmonyMethod(typeof(ImmersiveVisualMods), nameof(Transpiler)));
                            n++;
                        }
                        catch (Exception e) { failed++; Debug.LogWarning($"[{ShipyardVersion.Name}] immersive: {t.FullName}.{m.Name} not patched: {e.Message}"); }
                    }
                }
            // Stock KSC night lights (DayNightGameObjectSwitch, e.g. the LaunchPad water tower's flare billboard) switch by local
            // time only in FLIGHT/SPACECENTER; in the editor they keep the prefab state (on), a flare by day. They read SPACECENTER too.
            try { Harmony.Patch(AccessTools.Method(typeof(DayNightGameObjectSwitch), "Update"), transpiler: new HarmonyMethod(typeof(ImmersiveVisualMods), nameof(Transpiler))); n++; }
            catch (Exception e) { failed++; Debug.LogWarning($"[{ShipyardVersion.Name}] immersive: DayNightGameObjectSwitch.Update not patched: {e.Message}"); }
            PatchParallaxBody(asms);
            ImmersiveEditor.Log($"visual mods: {n} method(s) in [{string.Join(", ", asms.Select(a => a.GetName().Name).ToArray())}] read the Space Center scene while immersive ({failed} failed)");
        }

        /// <summary>The body the immersive editor's site is on (null: the Space Center's, i.e. FlightGlobals.currentMainBody).</summary>
        public static CelestialBody SiteBody;
        private static readonly FieldInfo currentMainBody = AccessTools.Field(typeof(FlightGlobals), nameof(FlightGlobals.currentMainBody));
        /// <summary>What Parallax reads as FlightGlobals.currentMainBody: in the editor scene, while a site on a body is shown,
        /// that body. KSP keeps currentMainBody at the home body in the editor, so Parallax's EventHandler.Update would unload the
        /// site body's terrain textures (and its scatter manager and structure-ground terrain properties would follow the home body).</summary>
        public static CelestialBody ParallaxMainBody() =>
            Presenting && SiteBody != null && HighLogic.LoadedScene == GameScenes.EDITOR ? SiteBody : FlightGlobals.currentMainBody;

        /// <summary>Soft dependency: every method of ParallaxContinued that reads FlightGlobals.currentMainBody reads
        /// <see cref="ParallaxMainBody"/> instead. Without Parallax nothing is patched.</summary>
        private static void PatchParallaxBody(List<Assembly> asms)
        {
            var px = AccessTools.TypeByName("Parallax.EventHandler")?.Assembly;
            if (px == null || !asms.Contains(px)) return;
            int n = 0, failed = 0;
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (var t in Types(px))
            {
                if (t.IsGenericTypeDefinition) continue;
                IEnumerable<MethodBase> methods;
                try { methods = t.GetMethods(all).Where(m => !m.IsAbstract && !m.IsGenericMethodDefinition).Cast<MethodBase>().Concat(t.GetConstructors(all).Where(c => !c.IsStatic)); }
                catch { continue; }
                foreach (var m in methods)
                {
                    try
                    {
                        if (m.GetMethodBody() == null || !PatchProcessor.ReadMethodBody(m).Any(i => i.Key == OpCodes.Ldsfld && Equals(i.Value, currentMainBody))) continue;
                        Harmony.Patch(m, transpiler: new HarmonyMethod(typeof(ImmersiveVisualMods), nameof(BodyTranspiler)));
                        n++;
                    }
                    catch (Exception e) { failed++; Debug.LogWarning($"[{ShipyardVersion.Name}] immersive: {t.FullName}.{m.Name} not patched for the site body: {e.Message}"); }
                }
            }
            ImmersiveEditor.Log($"visual mods: {n} Parallax method(s) read the site's body as the main body while immersive ({failed} failed)");
        }

        private static IEnumerable<CodeInstruction> BodyTranspiler(IEnumerable<CodeInstruction> code)
        {
            var body = AccessTools.Method(typeof(ImmersiveVisualMods), nameof(ParallaxMainBody));
            foreach (var ins in code)
            {
                if (ins.opcode == OpCodes.Ldsfld && Equals(ins.operand, currentMainBody)) { ins.opcode = OpCodes.Call; ins.operand = body; }
                yield return ins;
            }
        }

        private static bool Reads(MethodBase m)
        {
            foreach (var ins in PatchProcessor.ReadMethodBody(m))
                if (((ins.Key == OpCodes.Ldsfld || ins.Key == OpCodes.Ldsflda) && Equals(ins.Value, loadedScene)) || ((ins.Key == OpCodes.Call || ins.Key == OpCodes.Callvirt) && Equals(ins.Value, cameraMain)))
                    return true;
            return false;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            var scene = AccessTools.Method(typeof(ImmersiveVisualMods), nameof(Scene));
            var cam = AccessTools.Method(typeof(ImmersiveVisualMods), nameof(MainCamera));
            foreach (var ins in code)
            {
                if (ins.opcode == OpCodes.Ldsfld && Equals(ins.operand, loadedScene)) { ins.opcode = OpCodes.Call; ins.operand = scene; }
                else if (ins.opcode == OpCodes.Ldsflda && Equals(ins.operand, loadedScene))
                {
                    // By reference (e.g. LoadedScene.ToString()): a copy of the presented scene.
                    ins.opcode = OpCodes.Call; ins.operand = scene;
                    yield return ins;
                    yield return new CodeInstruction(OpCodes.Stsfld, sceneCopy);
                    yield return new CodeInstruction(OpCodes.Ldsflda, sceneCopy);
                    continue;
                }
                else if ((ins.opcode == OpCodes.Call || ins.opcode == OpCodes.Callvirt) && Equals(ins.operand, cameraMain)) { ins.opcode = OpCodes.Call; ins.operand = cam; }
                yield return ins;
            }
        }

        private static KSPAddon Addon(Type t)
        {
            try { return t.GetCustomAttributes(typeof(KSPAddon), true).FirstOrDefault() as KSPAddon; } catch { return null; }
        }

        private static bool InSpaceCentre(KSPAddon.Startup s) =>
            s == KSPAddon.Startup.SpaceCentre || s == KSPAddon.Startup.FlightAndKSC || s == KSPAddon.Startup.FlightEditorAndKSC
            || s == KSPAddon.Startup.AllGameScenes || s == KSPAddon.Startup.EveryScene;
        private static bool InEditor(KSPAddon.Startup s) =>
            s == KSPAddon.Startup.EditorAny || s == KSPAddon.Startup.FlightAndEditor || s == KSPAddon.Startup.FlightEditorAndKSC
            || s == KSPAddon.Startup.AllGameScenes || s == KSPAddon.Startup.EveryScene;

        /// <summary>Called once the planet system is on: the visual mods start for the Space Center around the editor.</summary>
        public static void Start(UnityEngine.SceneManagement.Scene editorScene)
        {
            var asms = Assemblies();
            if (asms.Count == 0) { ImmersiveEditor.Log("visual mods: none installed"); return; }
            Patch(asms);
            running.Clear();
            foreach (var a in asms) running.Add(a);
            Presenting = true;
            started.Clear();
            var replaced = new List<string>();
            var added = new List<string>();
            // AddonLoader's order: assemblies in load order, then their types.
            foreach (var la in AssemblyLoader.loadedAssemblies)
            {
                if (!asms.Contains(la.assembly)) continue;
                foreach (var t in Types(la.assembly))
                {
                    if (!typeof(MonoBehaviour).IsAssignableFrom(t) || t.IsAbstract) continue;
                    var a = Addon(t);
                    if (a == null || a.once || !InSpaceCentre(a.startup)) continue;
                    if (InEditor(a.startup))
                    {
                        // The editor scene's instance was set up for EDITOR (idle or destroyed itself); the Space Center gets a fresh one.
                        foreach (var o in UnityEngine.Object.FindObjectsOfType(t))
                            if (o is Component c && c.gameObject.scene == editorScene) UnityEngine.Object.DestroyImmediate(c.gameObject.GetComponents<Component>().Length <= 2 ? (UnityEngine.Object)c.gameObject : c);
                        // Singletons keep a static reference to the destroyed instance (Scatterer: 'Destroying duplicate instance').
                        foreach (var f in t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                            if (typeof(UnityEngine.Object).IsAssignableFrom(f.FieldType) && f.FieldType.IsAssignableFrom(t) && !f.IsInitOnly)
                                if (f.GetValue(null) is UnityEngine.Object v && v == null) f.SetValue(null, null);
                        replaced.Add(t.FullName);
                    }
                    else added.Add(t.FullName);
                    try
                    {
                        var go = new GameObject(t.Name);
                        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, editorScene);
                        started.Add(go);
                        go.AddComponent(t);
                    }
                    catch (Exception e) { Debug.LogError($"[{ShipyardVersion.Name}] immersive: starting {t.FullName} for the Space Center failed: {e}"); }
                }
            }
            // EVE's cloud layers (Atmosphere.CloudsPQS, on the planet, not addons) switched themselves off on the request for the
            // editor scene (their onGameSceneLoadRequested handler): they get the Space Center's request instead.
            int clouds = 0;
            var cpqs = AccessTools.TypeByName("Atmosphere.CloudsPQS");
            var cload = cpqs != null ? AccessTools.Method(cpqs, "SceneLoaded", new[] { typeof(GameScenes) }) : null;
            if (cload != null)
                foreach (var o in Resources.FindObjectsOfTypeAll(cpqs))
                    if (o is MonoBehaviour mb && mb != null && mb.gameObject.scene.IsValid())
                    {
                        try { cload.Invoke(mb, new object[] { GameScenes.SPACECENTER }); clouds++; }
                        catch (Exception e) { Debug.LogWarning($"[{ShipyardVersion.Name}] immersive: EVE clouds on '{mb.name}': {e.InnerException?.Message ?? e.Message}"); }
                    }
            ImmersiveEditor.Log($"visual mods: {clouds} EVE cloud layer(s) set up for the Space Center");
            ImmersiveEditor.Log($"visual mods started for the Space Center: new [{string.Join(", ", added.ToArray())}], replaced [{string.Join(", ", replaced.ToArray())}]");
        }

        /// <summary>Scatterer and Parallax, if installed, report they are ready to draw the current body (their own state):
        /// Scatterer's core set up (coreInitiated) and the body's atmosphere loaded (its ScattererCelestialBody.active, when it
        /// has one); Parallax's RuntimeOperations running with its current body set (EventHandler.currentParallaxBody, when the
        /// body has Parallax terrain). <paramref name="state"/> says what is still waited for.</summary>
        public static bool ModsReady(out string state)
        {
            var parts = new List<string>();
            bool ok = true;
            var body = FlightGlobals.currentMainBody;
            var sc = AccessTools.TypeByName("Scatterer.Scatterer");
            if (sc != null)
            {
                var inst = AccessTools.Property(sc, "Instance")?.GetValue(null, null) as UnityEngine.Object;
                bool core = inst != null && (AccessTools.Field(sc, "coreInitiated")?.GetValue(inst) as bool? ?? false);
                bool atmo = core;
                if (core && body != null)
                {
                    var reader = AccessTools.Field(sc, "planetsConfigsReader")?.GetValue(inst);
                    var list = reader != null ? AccessTools.Field(reader.GetType(), "scattererCelestialBodies")?.GetValue(reader) as System.Collections.IEnumerable : null;
                    if (list != null)
                        foreach (var b in list)
                            if ((AccessTools.Field(b.GetType(), "celestialBodyName")?.GetValue(b) as string) == body.bodyName)
                                atmo = AccessTools.Field(b.GetType(), "active")?.GetValue(b) as bool? ?? true;
                }
                parts.Add($"Scatterer core {core} atmosphere {atmo}");
                ok &= core && atmo;
            }
            var rt = AccessTools.TypeByName("Parallax.RuntimeOperations");
            if (rt != null)
            {
                bool running = UnityEngine.Object.FindObjectOfType(rt) != null;
                var eh = AccessTools.TypeByName("Parallax.EventHandler");
                var pb = eh != null ? AccessTools.Field(eh, "currentParallaxBody")?.GetValue(null) : null;
                parts.Add($"Parallax running {running} body {(pb != null)}");
                ok &= running && pb != null;
            }
            state = parts.Count > 0 ? string.Join(", ", parts.ToArray()) : "no Scatterer/Parallax";
            return ok;
        }

        /// <summary>Leaving the editor: the started addons go (the scene change takes them anyway) and the mods see the real scene again.</summary>
        public static void Stop()
        {
            if (!Presenting) return;
            foreach (var go in started) if (go != null) UnityEngine.Object.DestroyImmediate(go);
            started.Clear();
            Presenting = false;
            SiteBody = null;
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(AddonLoader), "StartAddon")]
    internal static class AddonLoaderSkipVisualModsWhilePresenting
    {
        private static bool Prefix(Type type)
        {
            if (!ImmersiveVisualMods.Blocks(type)) return true;
            ImmersiveEditor.Log($"visual mods: AddonLoader start of {type.FullName} skipped (already running for the Space Center)");
            return false;
        }
    }
}
