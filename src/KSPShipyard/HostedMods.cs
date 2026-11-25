using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using KSP.UI.Screens;
using KSPShipyard.Geometry;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>
    /// Other mods in the hosted design view show what they show in the stock editor (PLAN §3): their editor windows, their
    /// editor launcher buttons and their editor part-menu fields, not their flight forms. Mods decide editor or flight from the
    /// scene they start in (KSPAddon startup) and from HighLogic's scene flags; the hosted editor lives in the flight scene, so:
    /// <list type="bullet">
    /// <item>Editor addons (KSPAddon EditorAny) start when the editor opens, as KSP's AddonLoader would start them for the
    /// editor scene, and go when it closes. Their Unity messages and IMGUI windows run in the editor scene context
    /// (<see cref="EditorHostPatches.EditorScope"/>). Addons that change how the world renders stay off (HOSTED_EDITOR
    /// skipAddon): the design view shows the live flight world.</item>
    /// <item>Mod scenario modules that also run in the editor (KSPScenario with EDITOR, e.g. Kerbalism's UI and planner) run
    /// their Update, LateUpdate and OnGUI in the editor context while the design view is up. Their FixedUpdate (simulation)
    /// stays with the frozen flight world.</item>
    /// <item>The flight-only addons (KSPAddon Flight, FlightAndKSC) of a mod whose editor addons run here pause while hosted,
    /// as on a real scene change their flight form would be gone (Kerbal Engineer's flight core no longer feeds the shared
    /// simulation with the flight vessel). Flight-scene IMGUI is skipped for every mod (<see cref="FlightGui"/>).</item>
    /// </list>
    /// Part modules on design parts and their part menus already run in the editor context (EditorHostPatches.EditorScope).
    /// Background threads a mod starts read HighLogic's flags directly and see flight (Kerbal Engineer's simulation thread:
    /// its editor results don't depend on it, except the RCS delta-v line it only fills in the editor).
    /// </summary>
    public static class HostedMods
    {
        internal static Harmony Harmony;
        private static void Log(string s) => Debug.Log($"[{ShipyardVersion.Name}] hosted editor: mods: {s}");

        /// <summary>Default for HOSTED_EDITOR skipAddon: editor addons that change rendering (lighting, materials, reflections).</summary>
        public static readonly string[] DefaultSkip =
        {
            "Deferred.EditorLighting",
            "Kopernicus.Components.EditorMaterialFixer",
            "KSPShaderTools.Addon.EditorReflectionUpdate",
        };

        private static readonly HashSet<GameObject> editorObjects = new HashSet<GameObject>();
        private static readonly HashSet<MethodBase> patched = new HashSet<MethodBase>();
        private static List<Type> editorAddons;
        private static HashSet<string> skip;
        private static readonly HashSet<Assembly> scopedAssemblies = new HashSet<Assembly>();
        public static readonly List<string> ScopedScenarios = new List<string>();
        public static readonly List<string> PausedFlightForms = new List<string>();
        public static readonly List<string> SkippedAddons = new List<string>();
        /// <summary>Calls run in the editor context (for checks): editor addon messages, scenario UI, IMGUI windows.</summary>
        public static int AddonCalls, ScenarioCalls, WindowCalls, FlightFormSkips;

        private static readonly HashSet<string> Messages = new HashSet<string> { "Awake", "Start", "OnEnable", "OnDisable", "Update", "LateUpdate", "FixedUpdate", "OnGUI", "OnDestroy" };
        private static readonly HashSet<string> ScenarioMessages = new HashSet<string> { "Update", "LateUpdate", "OnGUI" };
        private static readonly HashSet<string> FlightMessages = new HashSet<string> { "Update", "LateUpdate", "FixedUpdate" };

        private static bool Stock(Assembly a) =>
            a == typeof(Part).Assembly || a == typeof(MonoBehaviour).Assembly || a == typeof(HostedMods).Assembly || a.GetName().Name.StartsWith("UnityEngine")
            || a.GetName().Name == "KSPShipyardDev" || a.GetName().Name == "Assembly-CSharp-firstpass";

        private static IEnumerable<Type> ModTypes()
        {
            foreach (var la in AssemblyLoader.loadedAssemblies)
            {
                if (la?.assembly == null || Stock(la.assembly)) continue;
                Type[] ts;
                try { ts = la.assembly.GetTypes(); } catch (ReflectionTypeLoadException e) { ts = e.Types.Where(x => x != null).ToArray(); } catch { continue; }
                foreach (var t in ts) if (t != null && !t.ContainsGenericParameters) yield return t;
            }
        }

        private static KSPAddon Addon(Type t)
        {
            try { return t.GetCustomAttributes(typeof(KSPAddon), true).FirstOrDefault() as KSPAddon; }
            catch { return null; }
        }

        private static HashSet<string> Skip()
        {
            if (skip != null) return skip;
            skip = new HashSet<string>();
            var cfg = GameDatabase.Instance?.GetConfigNodes(ShipyardConfig.NodeName)?.FirstOrDefault()?.GetNode("HOSTED_EDITOR");
            if (cfg != null) { foreach (var v in cfg.GetValues("skipAddon")) if (!string.IsNullOrEmpty(v)) skip.Add(v.Trim()); }
            else foreach (var v in DefaultSkip) skip.Add(v);
            return skip;
        }

        /// <summary>The editor addons KSP would start for the editor scene (KSPAddon EditorAny), minus the skipped ones.</summary>
        public static List<Type> EditorAddons()
        {
            if (editorAddons != null) return editorAddons;
            editorAddons = new List<Type>();
            var sk = Skip();
            foreach (var t in ModTypes())
            {
                if (!typeof(MonoBehaviour).IsAssignableFrom(t)) continue;
                var a = Addon(t);
                if (a == null || a.startup != KSPAddon.Startup.EditorAny) continue;
                if (sk.Contains(t.FullName)) { SkippedAddons.Add(t.FullName); continue; }
                editorAddons.Add(t);
            }
            Log($"editor addons: [{string.Join(", ", editorAddons.Select(t => t.FullName).ToArray())}]; skipped (rendering): [{string.Join(", ", SkippedAddons.ToArray())}]");
            return editorAddons;
        }

        /// <summary>Assemblies whose editor form runs in the hosted editor (their flight-only addons pause while hosted).</summary>
        public static bool HasEditorForm(Assembly a) => EditorAddons().Any(t => t.Assembly == a);

        /// <summary>A component of an editor addon started for the hosted editor (or on its GameObject).</summary>
        public static bool IsEditorInstance(object o) => o is Component c && c != null && editorObjects.Contains(c.gameObject);
        public static bool IsEditorObject(GameObject g) => g != null && editorObjects.Contains(g);

        // ---------------------------------------------------------------- open and close

        /// <summary>Starts the editor addons (in the editor context, as AddonLoader would for the editor scene).</summary>
        public static void Start(List<string> started, List<string> already)
        {
            editorObjects.Clear();
            AddonCalls = ScenarioCalls = WindowCalls = FlightFormSkips = 0;
            foreach (var t in EditorAddons())
            {
                if (UnityEngine.Object.FindObjectOfType(t) != null) { already.Add(t.FullName); continue; }
                ScopeAddon(t);
                EditorHostPatches.EditorScope.Enter();
                try
                {
                    var go = new GameObject(t.Name);
                    // In the editor scene, as for a real scene load: unloaded with it, and not taken for a flight app's object.
                    if (EditorHost.Scene.IsValid() && EditorHost.Scene.isLoaded) UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, EditorHost.Scene);
                    editorObjects.Add(go);
                    go.AddComponent(t);
                    started.Add(t.FullName);
                }
                catch (Exception e) { Debug.LogError($"[{ShipyardVersion.Name}] hosted editor: starting editor addon {t.FullName} failed: {e}"); }
                finally { EditorHostPatches.EditorScope.Exit(); }
            }
        }

        /// <summary>
        /// Closing: the editor addons' launcher buttons go (a real scene change removes them through the launcher's unreadifying
        /// event, which would also reach flight's apps); the addons themselves go with the other objects the editor made.
        /// </summary>
        public static void Stop()
        {
            var al = ApplicationLauncher.Instance;
            var gone = new List<string>();
            if (al != null)
                foreach (var b in HostedLauncher.AllButtons())
                {
                    var owner = HostedLauncher.Owner(b);
                    if (owner == null || !editorObjects.Contains(owner)) continue;
                    gone.Add(HostedLauncher.Describe(b));
                    al.RemoveModApplication(b);
                    al.RemoveApplication(b);
                }
            Log($"editor addons' launcher buttons removed: [{string.Join(", ", gone.ToArray())}]; editor calls: {AddonCalls} addon, {ScenarioCalls} scenario UI, {WindowCalls} window; {FlightFormSkips} flight-form call(s) paused");
            foreach (var go in editorObjects) if (go != null) UnityEngine.Object.Destroy(go);
            editorObjects.Clear();
        }

        // ---------------------------------------------------------------- the editor context for mods' code

        private static void PatchMessages(Type t, HashSet<string> names, string prefix, bool baseTypes)
        {
            for (var c = t; c != null && c != typeof(MonoBehaviour) && c != typeof(ScenarioModule) && !Stock(c.Assembly); c = baseTypes ? c.BaseType : null)
                foreach (var m in AccessTools.GetDeclaredMethods(c))
                {
                    if (m.IsStatic || m.IsAbstract || m.GetParameters().Length != 0 || !names.Contains(m.Name) || m.GetMethodBody() == null || !patched.Add(m)) continue;
                    try
                    {
                        if (prefix == nameof(SkipFlightForm)) Harmony.Patch(m, prefix: new HarmonyMethod(typeof(HostedMods), prefix));
                        else Harmony.Patch(m, prefix: new HarmonyMethod(typeof(HostedMods), prefix), finalizer: new HarmonyMethod(typeof(HostedMods), nameof(ScopeFinalizer)));
                    }
                    catch (Exception e) { Debug.LogWarning($"[{ShipyardVersion.Name}] hosted editor: {c.Name}.{m.Name} not patched: {e.Message}"); }
                }
        }

        private static void ScopeAddon(Type t)
        {
            if (Harmony == null) return;
            PatchMessages(t, Messages, nameof(AddonPrefix), true);
            scopedAssemblies.Add(t.Assembly);
        }

        /// <summary>At load: mod scenario modules that also run in the editor get the editor context for their UI messages while hosted.</summary>
        public static void PatchScenarios()
        {
            if (Harmony == null) return;
            foreach (var t in ModTypes())
            {
                if (!typeof(ScenarioModule).IsAssignableFrom(t)) continue;
                KSPScenario a;
                try { a = t.GetCustomAttributes(typeof(KSPScenario), true).FirstOrDefault() as KSPScenario; } catch { continue; }
                if (a?.tgtScenes == null || !a.tgtScenes.Contains(GameScenes.EDITOR)) continue;
                PatchMessages(t, ScenarioMessages, nameof(ScenarioPrefix), true);
                scopedAssemblies.Add(t.Assembly);
                ScopedScenarios.Add(t.FullName);
            }
            Log($"scenario modules that also run in the editor (UI in the editor context while hosted): [{string.Join(", ", ScopedScenarios.ToArray())}]");
        }

        /// <summary>A flight-only addon (KSPAddon Flight / FlightAndKSC) of a mod whose editor addons run in the hosted editor.</summary>
        internal static bool IsFlightForm(Type t)
        {
            if (Stock(t.Assembly) || !HasEditorForm(t.Assembly)) return false;
            var a = Addon(t);
            return a != null && (a.startup == KSPAddon.Startup.Flight || a.startup == KSPAddon.Startup.FlightAndKSC);
        }

        /// <summary>Called by FlightGui.Scan for the flight scene's addons: pauses the flight form of a mod with an editor form.</summary>
        internal static void PauseFlightForm(Type t)
        {
            if (Harmony == null || !IsFlightForm(t) || PausedFlightForms.Contains(t.FullName)) return;
            PatchMessages(t, FlightMessages, nameof(SkipFlightForm), false);
            PausedFlightForms.Add(t.FullName);
            Log($"flight form paused while hosted: {t.FullName} (its mod's editor addons run in the design view)");
        }

        private static void AddonPrefix(object __instance, out bool __state)
        {
            __state = EditorHost.Hosting && IsEditorInstance(__instance);
            if (__state) { AddonCalls++; EditorHostPatches.EditorScope.Enter(); }
        }

        private static void ScenarioPrefix(out bool __state)
        {
            __state = EditorHost.Hosting && EditorHost.Ready && !EditorHost.Restoring;
            if (__state) { ScenarioCalls++; EditorHostPatches.EditorScope.Enter(); }
        }

        private static void ScopeFinalizer(bool __state) { if (__state) EditorHostPatches.EditorScope.Exit(); }

        private static bool SkipFlightForm(object __instance)
        {
            if (!EditorHost.Hosting || IsEditorInstance(__instance)) return true;
            FlightFormSkips++;
            return false;
        }

        /// <summary>
        /// IMGUI window functions run after the OnGUI that declared them returns (Unity calls them at the end of that OnGUI
        /// pass): a window of an editor addon or of a scoped mod (scenario UI) is drawn in the editor context too.
        /// </summary>
        /// <summary>Window ids last declared (GUI.Window / GUILayout.Window, which wraps the function) from the editor context.</summary>
        private static readonly Dictionary<int, bool> editorWindows = new Dictionary<int, bool>();

        [HarmonyPatch(typeof(GUI), "DoWindow")]
        private static class WindowDeclared
        {
            private static void Prefix(int id)
            {
                if (EditorHost.Hosting) editorWindows[id] = EditorHostPatches.EditorScope.Active;
                else if (editorWindows.Count > 0) editorWindows.Clear();
            }
        }

        [HarmonyPatch(typeof(GUI), "CallWindowDelegate")]
        private static class WindowScope
        {
            private static void Prefix(GUI.WindowFunction func, int id, out bool __state)
            {
                __state = false;
                if (!EditorHost.Hosting || !EditorHost.Ready || EditorHost.Restoring || func == null) return;
                if (editorWindows.TryGetValue(id, out bool ed)) __state = ed;
                else if (func.Target is Component c) __state = c != null && IsEditorInstance(c);
                else __state = func.Method.DeclaringType != null && scopedAssemblies.Contains(func.Method.DeclaringType.Assembly);
                if (__state) { WindowCalls++; EditorHostPatches.EditorScope.Enter(); }
            }

            private static void Finalizer(bool __state) { if (__state) EditorHostPatches.EditorScope.Exit(); }
        }
    }
}
