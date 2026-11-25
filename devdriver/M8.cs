using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using HarmonyLib;
using KSP.Localization;
using KSP.UI.Screens;
using KSPShipyard;
using KSPShipyard.Geometry;
using UnityEngine;

// M8 (polish): marker models in the stock VAB and in flight, localisation (every key resolves, no "#" key shown anywhere in our
// UI), the default material and the MM material examples, released-name pruning and the terrain-only ground check. The career
// part-list sweep (all categories, greyed unpurchased parts) runs inside the M7 career game (M8CareerSweep).
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        const string M8Save = "shipyard-dev-m8";

        static string GameDataDir => Path.Combine(KSPUtil.ApplicationRootPath, "GameData/KSPShipyard");

        /// <summary>Every visible TMP text and PAW entry: none may show an unresolved localisation key.</summary>
        static List<string> UnresolvedTexts()
        {
            var bad = new List<string>();
            foreach (var t in FindObjectsOfType<TMPro.TMP_Text>())
                if (t != null && t.isActiveAndEnabled && t.text != null && Unresolved(t.text)) bad.Add(t.name + ": " + t.text);
            foreach (var t in FindObjectsOfType<UnityEngine.UI.Text>())
                if (t != null && t.isActiveAndEnabled && t.text != null && Unresolved(t.text)) bad.Add(t.name + ": " + t.text);
            return bad;
        }
        // Only our own keys: stock UI templates (colour picker, variants label) carry stock keys of their own while hidden.
        static bool Unresolved(string s) => s.Contains("#KSPShipyard");

        void LocSweep(string tag)
        {
            var bad = UnresolvedTexts();
            var events = ShipyardScenario.Events.Where(Unresolved).ToList();
            Check(bad.Count == 0 && events.Count == 0, tag + ": no unresolved localisation key on screen (" + bad.Count + " texts, " + events.Count + " messages"
                + (bad.Count + events.Count > 0 ? ": " + string.Join(" | ", bad.Concat(events).Take(5).ToArray()) : "") + ")");
        }

        /// <summary>
        /// A close-up of one part: a temporary copy of the scene's main camera placed near the part, drawn over it for one
        /// screenshot (the game window only), then removed. The game's own cameras are not touched.
        /// </summary>
        IEnumerator CloseShot(string name, Part target, Camera baseCam, Vector3 up, float dist)
        {
            if (target == null || baseCam == null) { L("close shot " + name + ": no target or camera"); yield break; }
            var go = new GameObject("KSPShipyardDev close-up");
            var cam = go.AddComponent<Camera>();
            cam.CopyFrom(baseCam);
            cam.depth = baseCam.depth + 50;
            cam.nearClipPlane = 0.05f;
            cam.fieldOfView = 40;
            var t = target.transform;
            var centre = t.position + t.forward * 0.25f;
            var dir = (t.forward * 0.7f + up.normalized * 0.45f + Vector3.Cross(up, t.forward).normalized * 0.55f).normalized;
            go.transform.position = centre + dir * dist;
            go.transform.LookAt(centre, up);
            for (int i = 0; i < 30; i++) yield return null;
            Shot(name);
            yield return Wait(1, "shot");
            Destroy(go);
        }

        IEnumerator M8(string yardCraft, string orbitalYardCraft)
        {
            const string M = "M8";
            yield return NewSandbox(M8Save);

            // ---------------- localisation: every key in en-us.cfg is loaded and resolves; parts show resolved text
            Step(M + " localisation");
            string locFile = Path.Combine(GameDataDir, "Localization/en-us.cfg");
            var keys = Regex.Matches(File.ReadAllText(locFile), @"^\s*(#KSPShipyard_\w+)\s*=", RegexOptions.Multiline).Cast<Match>().Select(m => m.Groups[1].Value).ToList();
            var unresolved = keys.Where(k => { var v = Localizer.Format(k); return string.IsNullOrEmpty(v) || v == k || v.StartsWith("#"); }).ToList();
            Check(keys.Count > 100 && unresolved.Count == 0, M + ": all " + keys.Count + " KSPShipyard keys are loaded by the Localizer and resolve (unresolved: " + string.Join(", ", unresolved.ToArray()) + ")");
            var markerParts = new[] { MarkerPart }.Select(PartLoader.getPartInfoByName).ToList();
            Check(markerParts.All(p => p != null && !Unresolved(p.title) && !Unresolved(p.description) && !Unresolved(p.manufacturer) && !Unresolved(p.tags)
                    && p.moduleInfos.All(mi => !Unresolved(mi.info) && !Unresolved(mi.moduleName))),
                M + ": marker part titles, descriptions, manufacturer, tags and module info are localised (" + string.Join(" / ", markerParts.Select(p => p?.title).ToArray()) + ")");
            // The old part names still load, as hidden parts fixed to their type (no B9PartSwitch modules, nothing in the part list).
            foreach (var legacy in new[] { LegacyGroundMarker, LegacyOrbitalMarker })
            {
                var li = PartLoader.getPartInfoByName(legacy);
                var lm = li?.partPrefab?.FindModuleImplementing<ModuleBuildMarker>();
                var expect = legacy == LegacyGroundMarker ? MarkerType.Ground : MarkerType.Orbital;
                Check(li != null && li.TechHidden && li.category == PartCategories.none && lm != null && lm.Type == expect
                    && li.partPrefab.Modules.OfType<PartModule>().All(pm => pm.moduleName != "ModuleB9PartSwitch"),
                    M + ": old part name " + legacy + " loads hidden, fixed to " + expect + " (" + (li == null ? "missing" : "hidden " + li.TechHidden + " category " + li.category) + ")");
            }
            var portInfos = PartLoader.LoadedPartsList.Where(p => p.partPrefab != null && p.partPrefab.FindModuleImplementing<ModuleShipyardPort>() != null).ToList();
            Check(portInfos.Count > 0 && portInfos.All(p => p.moduleInfos.All(mi => !Unresolved(mi.info))), M + ": the build port module info is localised on " + portInfos.Count + " docking ports");

            // ---------------- materials: the default (Ore) applies; the MM examples are inactive, gated, and valid
            Step(M + " materials");
            var st = ShipyardConfig.Settings;
            Check(st.Materials.Count == 1 && st.Materials[0].Resource == "Ore" && Math.Abs((st.Materials[0].TonnesPerTonne ?? 0) - 1) < 1e-9,
                M + ": the default material applies in shipyard-dev (" + string.Join(", ", st.Materials.Select(m => m.Resource + " " + (m.TonnesPerTonne ?? 0).ToString(CultureInfo.InvariantCulture)).ToArray()) + ")");
            yield return MaterialExamples(M);

            // ---------------- the stock VAB: marker models next to stock parts
            Step(M + " VAB");
            stockEditorVisit = true;
            EditorDriver.StartEditor(EditorFacility.VAB);
            yield return WaitScene(GameScenes.EDITOR);
            yield return Wait(6, "editor");
            yield return FocusKsp();
            var gotIt = FindObjectsOfType<TMPro.TextMeshProUGUI>().FirstOrDefault(t => t.isActiveAndEnabled && t.text != null && t.text.Contains("Got it"));
            if (gotIt != null) { var btn = gotIt.GetComponentInParent<UnityEngine.UI.Button>(); ClickUi(btn != null ? btn.gameObject : gotIt.gameObject); yield return Wait(2, "dialog"); }
            yield return Search("marker");
            var icons = Icons().Select(i => i.partInfo.name).ToList();
            Check(icons.Contains(MarkerPart) && !icons.Contains(LegacyGroundMarker) && !icons.Contains(LegacyOrbitalMarker), M + " VAB: the marker is in the part list, the old names are not (search 'marker': " + string.Join(", ", icons.ToArray()) + ")");
            Check(markerParts.All(p => p.category == PartCategories.Utility), M + " VAB: the marker is in the Utility category");
            LocSweep(M + " VAB part list");
            foreach (var craft in new[] { orbitalYardCraft, yardCraft })
            {
                EditorLogic.LoadShipFromFile(craft);
                yield return Wait(3, "craft loaded");
                var ship = EditorLogic.fetch.ship;
                var markers = ship.parts.Where(p => p.FindModuleImplementing<ModuleBuildMarker>() != null).ToList();
                bool orbital = craft == orbitalYardCraft;
                string kind = orbital ? "orbital" : "ground";
                // Model: the Work Lamp (Stand) copy, colliders, the light lit in the marker colour; the stand follows the variant set B.
                var m0 = markers.FirstOrDefault();
                int renderers = m0 != null ? m0.GetComponentsInChildren<MeshRenderer>(false).Length : 0;
                int colliders = m0 != null ? m0.GetComponentsInChildren<Collider>(false).Count(c => !c.isTrigger) : 0;
                var light = m0 != null ? m0.GetComponentsInChildren<Light>(true).FirstOrDefault() : null;
                var b = m0 != null ? PartGeometryUtil.MergeBounds(m0.GetRendererBounds(), m0.transform) : new Bounds();
                var stand = m0 != null ? m0.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "stand_07") : null;
                var bm = m0 != null ? m0.FindModuleImplementing<ModuleBuildMarker>() : null;
                var wantCol = orbital ? new Color(0.2f, 0.9f, 1f) : new Color(1f, 0.55f, 0.1f);
                bool colOk = light != null && Mathf.Abs(light.color.r - wantCol.r) + Mathf.Abs(light.color.g - wantCol.g) + Mathf.Abs(light.color.b - wantCol.b) < 0.05f;
                Check(markers.Count >= 3 && renderers >= 1 && colliders >= 1 && light != null && b.size.magnitude > 0.1f && b.size.magnitude < 2f
                    && stand != null && stand.gameObject.activeSelf == !orbital && bm != null && bm.Type == (orbital ? MarkerType.Orbital : MarkerType.Ground) && colOk,
                    M + " VAB: " + markers.Count + " " + kind + " markers load from the saved variants (" + renderers + " meshes, " + colliders + " colliders, stand "
                    + (stand != null ? stand.gameObject.activeSelf.ToString() : "missing") + ", type " + (bm != null ? bm.Type.ToString() : "-") + ", light "
                    + (light != null ? light.color.ToString() : "none") + ", size " + b.size.ToString("F2") + " m)");
                Shot("m8-1-vab-" + kind + "-markers");
                yield return CloseShot("m8-1b-vab-" + kind + "-marker-close", m0, EditorLogic.fetch.editorCamera, Vector3.up, orbital ? 0.9f : 1.3f);
            }
            // Both variant sets switch independently (B9PartSwitch moduleIDs), the type and the light colour following the first set.
            {
                var sp = EditorLogic.fetch.ship.parts.FirstOrDefault(p => p.FindModuleImplementing<ModuleBuildMarker>() != null);
                var sw = sp.Modules.OfType<PartModule>().Where(pm => pm.moduleName == "ModuleB9PartSwitch").ToList();
                string Id(PartModule pm) => Traverse.Create(pm).Field("moduleID").GetValue<string>();
                var typeSw = sw.FirstOrDefault(pm => Id(pm) == "KSPShipyardMarkerType");
                var standSw = sw.FirstOrDefault(pm => Id(pm) == "KSPShipyardMarkerStand");
                Check(sw.Count == 2 && typeSw != null && standSw != null, M + " VAB: the marker has two B9PartSwitch modules with different moduleIDs (" + string.Join(", ", sw.Select(Id).ToArray()) + ")");
                if (typeSw != null && standSw != null)
                {
                    var mk = sp.FindModuleImplementing<ModuleBuildMarker>();
                    var lt = sp.GetComponentsInChildren<Light>(true).FirstOrDefault();
                    var standT = sp.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "stand_07");
                    foreach (var tr in sp.GetComponentsInChildren<Transform>(true)) L("  marker transform " + GoPath(tr) + " active " + tr.gameObject.activeSelf + " mesh " + (tr.GetComponent<MeshRenderer>() != null) + " collider " + (tr.GetComponent<Collider>() != null));
                    int combo = 0;
                    foreach (var tname in new[] { "Ground", "Orbital" })
                        foreach (var sname in new[] { "WithStand", "LampOnly" })
                        {
                            Traverse.Create(typeSw).Method("SwitchSubtype", new[] { typeof(string) }).GetValue(tname);
                            Traverse.Create(standSw).Method("SwitchSubtype", new[] { typeof(string) }).GetValue(sname);
                            yield return Wait(1, "variant");
                            bool og = tname == "Orbital";
                            var want = og ? new Color(0.2f, 0.9f, 1f) : new Color(1f, 0.55f, 0.1f);
                            bool ok = mk.Type == (og ? MarkerType.Orbital : MarkerType.Ground) && standT != null && standT.gameObject.activeSelf == (sname == "WithStand")
                                && Mathf.Abs(lt.color.r - want.r) + Mathf.Abs(lt.color.g - want.g) + Mathf.Abs(lt.color.b - want.b) < 0.05f;
                            Check(ok, M + " VAB variants: " + tname + " + " + sname + " (type " + mk.Type + ", stand " + (standT != null && standT.gameObject.activeSelf) + ", light " + lt.color + ")");
                            Shot("m8-1c-vab-variant-" + tname.ToLowerInvariant() + "-" + sname.ToLowerInvariant());
                            if (combo++ == 0) yield return CloseShot("m8-1d-vab-variant-close-" + tname.ToLowerInvariant() + "-" + sname.ToLowerInvariant(), sp, EditorLogic.fetch.editorCamera, Vector3.up, 1.3f);
                        }
                    Traverse.Create(typeSw).Method("SwitchSubtype", new[] { typeof(string) }).GetValue("Ground");
                    Traverse.Create(standSw).Method("SwitchSubtype", new[] { typeof(string) }).GetValue("WithStand");
                }
            }
            // The marker's part menu in the stock editor (resolved field names).
            var anyMarker = EditorLogic.fetch.ship.parts.FirstOrDefault(p => p.FindModuleImplementing<ModuleBuildMarker>() != null);
            if (anyMarker != null)
            {
                var ent = new List<string>();
                yield return OpenPaw(anyMarker, ent);
                Check(ent.Count > 0 && ent[0] != null && ent.Any(e => e.Contains(Localizer.Format("#KSPShipyard_MarkerType"))) && !ent.Any(e => e != null && Unresolved(e)),
                    M + " VAB: the marker's part menu shows resolved entries (" + string.Join(" || ", ent.ToArray()) + ")");
                Shot("m8-2-vab-marker-menu");
                UIPartActionController.Instance.Deselect(true);
            }
            stockEditorVisit = false;
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(4, "space center");

            // ---------------- flight, landed: markers on the craft and a placed stake; terrain-only ground check
            Step(M + " flight landed");
            yield return LaunchYard(yardCraft, "LaunchPad");
            var v = FlightGlobals.ActiveVessel;
            yield return WarpToDay(v);
            SpawnPlacedMarker(v, 9, 90);
            yield return Wait(8, "placed marker loads");
            var placed = FlightGlobals.VesselsLoaded.FirstOrDefault(x => x != v && BuildAreaCollector.IsPlacedGroundMarker(x));
            Check(placed != null && placed.parts.Count == 1, M + ": a placed ground marker loads as its own landed vessel (" + (placed != null ? placed.vesselName + " " + placed.situation : "none") + ")");
            FlightCamera.SetModeImmediate(FlightCamera.Modes.LOCKED);
            var gm = v.parts.First(p => p.FindModuleImplementing<ModuleBuildMarker>() != null);
            Cam(9f, 0.2f, 0.4f);
            yield return Wait(3, "camera");
            Shot("m8-3-flight-ground-markers-on-craft");
            var upv = (gm.transform.position - v.mainBody.position).normalized;
            yield return CloseShot("m8-3b-flight-ground-marker-close", gm, FlightCamera.fetch.mainCamera, (Vector3)upv, 1.3f);
            if (placed != null)
            {
                var pup = (placed.transform.position - placed.mainBody.position).normalized;
                yield return CloseShot("m8-4-flight-placed-ground-marker", placed.rootPart, FlightCamera.fetch.mainCamera, (Vector3)pup, 1.6f);
                // Stands upright: the pole (+Z of the part) points away from the ground.
                var up = (placed.transform.position - placed.mainBody.position).normalized;
                float dot = Vector3.Dot(placed.rootPart.transform.forward, up);
                Check(dot > 0.9f, M + ": the placed stake stands upright (pole along up: " + dot.ToString("F3") + ")");
            }
            // Terrain-only: on the launch pad the downward ray hits the pad (a building) before the terrain; only the terrain counts.
            {
                var c = v.rootPart.transform.position;
                var up = (c - (Vector3)v.mainBody.position).normalized;
                var hits = Physics.RaycastAll(c + up * 50, -up, 200, 1 << 15, QueryTriggerInteraction.Ignore).OrderBy(h => h.distance).ToList();
                var firstAny = hits.FirstOrDefault();
                var firstTerrain = hits.FirstOrDefault(h => ShipyardSpawner.IsTerrain(h.collider));
                bool below = ShipyardSpawner.BelowTerrain(v.parts, v.mainBody, out var worst, out double depth);
                Check(hits.Count > 0 && !ShipyardSpawner.IsTerrain(firstAny.collider) && firstTerrain.collider != null && firstTerrain.distance > firstAny.distance && !below,
                    M + ": the ground check ignores the launch pad above the terrain (first hit " + (firstAny.collider != null ? firstAny.collider.name : "none")
                    + " at " + firstAny.distance.ToString("F2") + " m, terrain " + (firstTerrain.collider != null ? firstTerrain.collider.name + " at " + firstTerrain.distance.ToString("F2") + " m" : "none")
                    + "; craft below terrain " + below + ")");
            }
            // Localisation in flight: the port's part menu and the Show build area messages.
            var port = Port();
            var entries = new List<string>();
            yield return OpenPaw(port.part, entries);
            Check(entries.Count > 0 && entries[0] != null && !entries.Any(e => e != null && Unresolved(e)), M + ": the port's part menu shows resolved entries (" + string.Join(" || ", entries.ToArray()) + ")");
            LocSweep(M + " flight port menu");
            UIPartActionController.Instance.Deselect(true);

            // Design view (hosted editor): the Shipyard panel, then the sweep.
            yield return FocusKsp();
            yield return OpenByMenu(M + " open");
            if (EditorHost.Hosting)
            {
                var app = ShipyardApp.Instance;
                if (app != null && app.appLauncherButton != null) { yield return OsClick(ScreenCenter(app.appLauncherButton.gameObject), false); yield return Wait(2, "app"); }
                LocSweep(M + " design view with the Shipyard panel");
                Shot("m8-5-design-view-panel");
                yield return OsClick(ScreenCenter(EditorLogic.fetch.exitBtn.gameObject), false);
                yield return WaitClosed(M + " exit");
            }
            else Check(false, M + ": the design view opened for the localisation sweep");

            // Released-name pruning: an entry whose root part exists nowhere is dropped; a live one is kept.
            {
                var sc = ShipyardScenario.Instance;
                uint ghost = 4000000001u, live = v.rootPart.persistentId;
                sc.Attached[ghost] = new KeyValuePair<string, uint>("M8 ghost", port.part.persistentId);
                sc.Attached[live] = new KeyValuePair<string, uint>("M8 live", port.part.persistentId);
                sc.PruneAttached();
                bool ok = !sc.Attached.ContainsKey(ghost) && sc.Attached.ContainsKey(live);
                sc.Attached.Remove(live);
                Check(ok, M + ": released-name entries of destroyed craft are pruned, live ones kept");
                // And through the game events: a destroyed placed marker vessel triggers the prune.
                if (placed != null)
                {
                    uint pid = placed.rootPart.persistentId;
                    sc.Attached[pid] = new KeyValuePair<string, uint>("M8 placed", port.part.persistentId);
                    placed.Die();
                    yield return Wait(2, "destroyed");
                    Check(!sc.Attached.ContainsKey(pid), M + ": destroying a craft prunes its released-name entry (onVesselWillDestroy)");
                }
            }

            // ---------------- flight, orbit: the orbital beacons
            Step(M + " flight orbit");
            yield return LaunchYard(orbitalYardCraft, "LaunchPad");
            var home = FlightGlobals.GetHomeBody();
            FlightGlobals.fetch.SetShipOrbit(FlightGlobals.Bodies.IndexOf(home), 0, home.Radius + 100000, 0, 0, 0, 0, 0);
            yield return Wait(12, "orbit");
            FlightCamera.SetModeImmediate(FlightCamera.Modes.LOCKED);
            var om = FlightGlobals.ActiveVessel.parts.First(p => p.FindModuleImplementing<ModuleBuildMarker>() != null);
            Cam(6f, 0.3f, 0.7f);
            yield return Wait(3, "camera");
            Shot("m8-6-flight-orbital-markers");
            yield return CloseShot("m8-6b-flight-orbital-marker-close", om, FlightCamera.fetch.mainCamera, FlightGlobals.ActiveVessel.transform.up, 0.9f);
            Cam(14f, -0.2f, 2.0f);
            yield return Wait(2, "camera");
            Shot("m8-7-flight-orbital-markers-wide");
            LocSweep(M + " orbit");
        }

        /// <summary>
        /// The example patches in Patches/Examples: none is active (they end in .cfg.example), each is gated with :NEEDS[...], and
        /// applying its edits to the shipped settings gives materials whose resources exist where the needed mod is installed
        /// (CRP is installed in shipyard-dev).
        /// </summary>
        IEnumerator MaterialExamples(string M)
        {
            string dir = Path.Combine(GameDataDir, "Patches/Examples");
            var files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.cfg.example") : new string[0];
            Check(files.Length >= 3 && !Directory.GetFiles(dir, "*.cfg").Any(), M + ": " + files.Length + " material example patches ship inactive (.cfg.example)");
            bool crp = Directory.Exists(Path.Combine(KSPUtil.ApplicationRootPath, "GameData/CommunityResourcePack"));
            var baseNode = GameDatabase.Instance.GetConfigNodes(ShipyardConfig.NodeName).FirstOrDefault();
            foreach (var f in files)
            {
                var root = ConfigNode.Load(f);
                var patch = root?.nodes.Cast<ConfigNode>().FirstOrDefault(n => n.name.StartsWith("@" + ShipyardConfig.NodeName));
                var needs = patch != null ? Regex.Match(patch.name, @":NEEDS\[([^\]]+)\]").Groups[1].Value : "";
                bool gated = needs.Length > 0;
                string name = Path.GetFileName(f);
                if (!gated || baseNode == null) { Check(false, M + ": " + name + " is a gated @" + ShipyardConfig.NodeName + " patch (" + (patch?.name ?? "none") + ")"); continue; }
                bool needsCrp = needs.Contains("CommunityResourcePack");
                var result = ApplyExample(baseNode.CreateCopy(), patch);
                var s = new ShipyardSettings();
                ShipyardConfig.Apply(result, s);
                var res = s.Materials.Select(m => m.Resource).Concat(s.Substitutes.Select(x => x.PayWith)).Distinct().ToList();
                if (needsCrp && crp)
                {
                    var missing = res.Where(r => PartResourceLibrary.Instance.GetDefinition(r) == null).ToList();
                    Check(missing.Count == 0 && !res.Contains("Ore") && s.Materials.Count > 0,
                        M + ": " + name + " (NEEDS[" + needs + "], installed) gives materials [" + string.Join(", ", s.Materials.Select(m => m.Resource + " " + (m.TonnesPerTonne ?? 0).ToString(CultureInfo.InvariantCulture)).ToArray())
                        + "], substitutes paid with [" + string.Join(", ", s.Substitutes.Select(x => x.PayWith).ToArray()) + "], all defined (missing: " + string.Join(", ", missing.ToArray()) + ")");
                }
                else Check(s.Materials.Count > 0, M + ": " + name + " (NEEDS[" + needs + "], not installed here: inactive) parses to [" + string.Join(", ", res.ToArray()) + "]");
            }
            yield break;
        }

        /// <summary>The subset of ModuleManager the examples use: @MATERIAL:HAS[#resource[X]] / @SUBSTITUTE:HAS[...] edits and new nodes.</summary>
        static ConfigNode ApplyExample(ConfigNode target, ConfigNode patch)
        {
            foreach (ConfigNode n in patch.nodes)
            {
                if (!n.name.StartsWith("@")) { target.AddNode(n.CreateCopy()); continue; }
                var m = Regex.Match(n.name, @"^@(\w+)(?::HAS\[#resource\[(\w+)\]\])?");
                var hit = target.GetNodes(m.Groups[1].Value).FirstOrDefault(x => !m.Groups[2].Success || x.GetValue("resource") == m.Groups[2].Value);
                if (hit == null) continue;
                foreach (ConfigNode.Value val in n.values)
                    if (val.name.StartsWith("@")) hit.SetValue(val.name.Substring(1), val.value, true);
                    else hit.AddValue(val.name, val.value);
            }
            return target;
        }

        /// <summary>
        /// Career part list (run in the M7 career game, design view open): every category of the stock "by function" filter is
        /// clicked with the real mouse and every part it shows is researched; with BypassEntryPurchaseAfterResearch off, a
        /// researched but unpurchased part is shown greyed out, as in the stock editor.
        /// </summary>
        IEnumerator M8CareerSweep(string M)
        {
            var pc = PartCategorizer.Instance;
            var func = pc != null ? pc.filters.FirstOrDefault() : null;
            if (func == null) { Check(false, M + " sweep: the part categorizer is there"); yield break; }
            int cats = 0, shownTotal = 0; var unresearched = new List<string>();
            foreach (var cat in func.subcategories)
            {
                var btn = cat.button != null ? cat.button.activeButton : null;
                if (btn == null || !btn.gameObject.activeInHierarchy) continue;
                yield return OsClick(ScreenCenter(btn.gameObject), false);
                yield return Wait(0.6f, "category");
                var shown = Icons().Select(i => i.partInfo).ToList();
                cats++; shownTotal += shown.Count;
                unresearched.AddRange(shown.Where(p => !ResearchAndDevelopment.PartTechAvailable(p)).Select(p => cats + "/" + p.name));
            }
            Check(cats >= 8 && shownTotal > 0 && unresearched.Count == 0,
                M + " sweep: " + cats + " categories clicked, " + shownTotal + " icons, every one researched (unresearched shown: " + string.Join(", ", unresearched.Take(8).ToArray()) + ")");

            // Greyed unpurchased parts: entry purchase required, one node researched without buying its parts.
            var dp = HighLogic.CurrentGame.Parameters.Difficulty;
            bool bypass = dp.BypassEntryPurchaseAfterResearch;
            dp.BypassEntryPurchaseAfterResearch = false;
            const string tech = "survivability";
            var nodeParts = PartLoader.LoadedPartsList.Where(p => p.TechRequired == tech && p.category != PartCategories.none && !p.TechHidden).ToList();
            ResearchAndDevelopment.Instance.SetTechState(tech, new ProtoTechNode { techID = tech, state = RDTech.State.Available, scienceCost = 0, partsPurchased = new List<AvailablePart>() });
            EditorPartList.Instance.Refresh();
            var probe = nodeParts.FirstOrDefault(p => p.entryCost > 0);
            if (probe == null) { Check(false, M + " greyed: a part with an entry cost in " + tech); dp.BypassEntryPurchaseAfterResearch = bypass; yield break; }
            yield return Search(Regex.Replace(probe.title.ToLowerInvariant(), "[^a-z]", "").Substring(0, Math.Min(8, Regex.Replace(probe.title.ToLowerInvariant(), "[^a-z]", "").Length)));
            var icon = Icons().FirstOrDefault(i => i.partInfo == probe);
            bool purchased = ResearchAndDevelopment.PartModelPurchased(probe);
            Check(icon != null && icon.isGrey && !purchased,
                M + " greyed: researched but unpurchased " + probe.name + " is shown greyed out (icon " + (icon != null ? "shown, grey " + icon.isGrey : "missing") + ", purchased " + purchased + ")");
            Shot("m8-8-career-greyed-unpurchased");
            yield return Search("");
            dp.BypassEntryPurchaseAfterResearch = bypass;
        }
    }
}
