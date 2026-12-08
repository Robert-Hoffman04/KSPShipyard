using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using KSP.UI;
using KSPShipyard.Geometry;
using KSP.UI.Screens;
using RUI.Icons.Selectable;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>
    /// PLAN §19: a "Nearby craft" category tab in the editor part list, right under Subassemblies and in its group. It lists the
    /// vessels within nearestPadRange (§18) of the editor's launch site (a stock site or a §16 craft site), leaving out the site's
    /// own vessel and debris. The list is the stock subassembly list (EditorPartList.RefreshSubassemblyList items); picking one
    /// goes through the stock subassembly pickup (EditorPartList.TapIcon, EditorLogic.SpawnTemplate) with the vessel converted by
    /// SiteRefit.ToCraft, so it attaches to the ship or stands free like a subassembly. Each picked-up group remembers its
    /// original vessel. At launch every original still part of the craft is consumed: at a stock pad recovered first (stock
    /// "recover and launch", so the funds work out as the difference, as in §17), at a craft site removed with its built parts
    /// counted as a baseline (§14 difference); either way its crew go into the same seats and its tanks keep their contents.
    /// </summary>
    public static class NearbyCraft
    {
        internal sealed class Origin
        {
            public uint Pid;
            public string Name;
            /// <summary>The spawned parts in snapshot order (index i is protoPartSnapshots[i]).</summary>
            public List<Part> Parts = new List<Part>();
            public Dictionary<int, List<ProtoCrewMember>> Crew = new Dictionary<int, List<ProtoCrewMember>>();
            public Dictionary<string, double> Baseline;
            public bool Seated;
        }

        internal static readonly List<Origin> Origins = new List<Origin>();
        /// <summary>The templates in the tab now, to their vessels.</summary>
        internal static readonly Dictionary<ShipTemplate, ProtoVessel> Listed = new Dictionary<ShipTemplate, ProtoVessel>();

        internal const string FilterKey = "KSPShipyard_NearbyCraft";
        internal static EditorPartListFilter<ShipTemplate> Filter;
        internal static PartCategorizer.Category Tab;

        internal static void Log(string s) => Debug.Log($"[{ShipyardVersion.Name}] nearby craft: {s}");

        // ---------------------------------------------------------------- positions

        private static CelestialBody BodyOf(ProtoVessel pv)
        {
            int i = pv.orbitSnapShot != null ? pv.orbitSnapShot.ReferenceBodyIndex : -1;
            return i >= 0 && i < FlightGlobals.Bodies.Count ? FlightGlobals.Bodies[i] : null;
        }

        /// <summary>A saved vessel's world position: on the surface from its latitude, longitude and altitude, else from its orbit.</summary>
        internal static bool PosOf(ProtoVessel pv, out CelestialBody body, out Vector3d pos)
        {
            body = BodyOf(pv);
            pos = Vector3d.zero;
            if (body == null) return false;
            switch (pv.situation)
            {
                case Vessel.Situations.LANDED: case Vessel.Situations.SPLASHED: case Vessel.Situations.PRELAUNCH:
                    pos = body.GetWorldSurfacePosition(pv.latitude, pv.longitude, pv.altitude);
                    return true;
                default:
                    var o = pv.orbitSnapShot.Load();
                    pos = o.getPositionAtUT(Planetarium.GetUniversalTime());
                    return true;
            }
        }

        /// <summary>The launch site's world position (stock sites: the spawn point NearestRefit uses; craft sites: the site vessel).</summary>
        internal static bool SitePos(string site, out CelestialBody body, out Vector3d pos, out uint siteVessel)
        {
            body = null; pos = Vector3d.zero; siteVessel = 0;
            if (string.IsNullOrEmpty(site)) return false;
            if (CraftSites.IsSite(site))
            {
                var s = CraftSites.Find(site);
                if (s == null) return false;
                siteVessel = s.Vessel.persistentId;
                return PosOf(s.Vessel, out body, out pos);
            }
            var ps = PSystemSetup.Instance;
            if (ps == null) return false;
            var ls = ps.LaunchSites?.FirstOrDefault(x => x != null && x.name == site);
            if (ls != null && ls.spawnPoints != null && ls.spawnPoints.Length > 0 && ls.Body != null)
            {
                ls.spawnPoints[0].GetSpawnPointLatLonAlt(out double lat, out double lon, out double alt);
                body = ls.Body; pos = body.GetWorldSurfacePosition(lat, lon, alt);
                return true;
            }
            var f = ps.SpaceCenterFacilityLaunchSites?.FirstOrDefault(x => x != null && x.facilityName == site);
            if (f != null && f.spawnPoints != null && f.spawnPoints.Length > 0 && f.hostBody != null)
            {
                f.spawnPoints[0].GetSpawnPointLatLonAlt(out double lat, out double lon, out double alt);
                body = f.hostBody; pos = body.GetWorldSurfacePosition(lat, lon, alt);
                return true;
            }
            return false;
        }

        internal static bool Alive(Part p) => p != null && p.gameObject != null;

        /// <summary>Some of its parts are in the editor (in the ship or held).</summary>
        private static bool InEditor(Origin o) => o.Parts.Any(Alive);

        /// <summary>Some of its parts are part of the ship that would launch.</summary>
        private static bool InShip(Origin o, EditorLogic ed) => ed?.ship != null && o.Parts.Any(p => Alive(p) && ed.ship.parts.Contains(p));

        internal static List<Origin> Consumed(EditorLogic ed) => Origins.Where(o => InShip(o, ed)).ToList();

        /// <summary>The vessels the tab lists for the editor's site, nearest first.</summary>
        internal static List<KeyValuePair<ProtoVessel, double>> Find(string site)
        {
            var list = new List<KeyValuePair<ProtoVessel, double>>();
            var fs = HighLogic.CurrentGame?.flightState;
            if (fs == null || !SitePos(site, out var body, out var at, out uint siteVessel)) return list;
            double range = ShipyardConfig.Settings.NearestPadRange;
            foreach (var pv in fs.protoVessels)
            {
                if (pv == null || pv.vesselType == VesselType.Debris || pv.persistentId == siteVessel) continue;
                if (SiteRefit.Site != null && pv.persistentId == SiteRefit.VesselPid) continue; // already the ship (refit)
                if (Origins.Any(o => o.Pid == pv.persistentId && InEditor(o))) continue;         // already brought in
                if (!PosOf(pv, out var b, out var p) || b != body) continue;
                double d = (p - at).magnitude;
                if (d <= range) list.Add(new KeyValuePair<ProtoVessel, double>(pv, d));
            }
            return list.OrderBy(kv => kv.Value).ToList();
        }

        // ---------------------------------------------------------------- the list

        private static readonly FieldInfo saListField = AccessTools.Field(typeof(EditorPartList), "saList");
        private static readonly FieldInfo saItemsField = AccessTools.Field(typeof(EditorPartList), "saItems");
        private static readonly FieldInfo subassemblyField = AccessTools.Field(typeof(EditorSubassemblyItem), "subassembly");
        private static readonly MethodInfo refreshList = AccessTools.Method(typeof(EditorPartList), "RefreshSubassemblyList");

        internal static bool Active(EditorPartList pl) =>
            pl != null && pl.ExcludeFiltersSubassembly != null && pl.ExcludeFiltersSubassembly.GetFilterKeySingleOrNothing() == FilterKey;

        internal static string ListedSite;

        /// <summary>Fills the stock subassembly list with the nearby vessels.</summary>
        internal static void Fill(EditorPartList pl)
        {
            var ed = EditorLogic.fetch;
            string site = ed != null ? ed.launchSiteName : null;
            ListedSite = site;
            Listed.Clear();
            var list = new List<ShipTemplate>();
            foreach (var kv in Find(site))
            {
                var st = new ShipTemplate
                {
                    shipName = kv.Key.vesselName,
                    shipDescription = Loc.T("#KSPShipyard_NearbyDistance", kv.Value.ToString("F0")),
                    partCount = kv.Key.protoPartSnapshots.Count,
                    filename = "",
                };
                Listed[st] = kv.Key;
                list.Add(st);
            }
            saListField.SetValue(pl, list);
            Log($"{list.Count} vessel(s) within {ShipyardConfig.Settings.NearestPadRange:F0} m of {site}: {string.Join(", ", list.Select(t => t.shipName).ToArray())}");
            if (Traverse.Create(pl).Field("state").GetValue<EditorPartList.State>() == EditorPartList.State.SubassemblyList) refreshList.Invoke(pl, null);
        }

        /// <summary>Our list items: no delete button (they are vessels, not files).</summary>
        internal static void AfterListBuilt(EditorPartList pl)
        {
            if (!(saItemsField.GetValue(pl) is List<EditorSubassemblyItem> items)) return;
            foreach (var it in items)
                if (it != null && subassemblyField.GetValue(it) is ShipTemplate st && Listed.ContainsKey(st) && it.btnDelete != null)
                    it.btnDelete.gameObject.SetActive(false);
        }

        internal static bool IsOurs(ShipTemplate st) => st != null && Listed.ContainsKey(st);

        // ---------------------------------------------------------------- picking one up

        internal static void Spawn(EditorLogic ed, ShipTemplate st)
        {
            var pv = Listed[st];
            var fs = HighLogic.CurrentGame?.flightState;
            if (fs == null || !fs.protoVessels.Contains(pv)) { Log($"'{st.shipName}' is gone"); return; }
            ConfigNode craft;
            try { craft = SiteRefit.ToCraft(pv, ed.ship.shipFacility, out _); }
            catch (System.Exception e)
            {
                Debug.LogException(e);
                ShipyardScenario.Notify("<color=orange>" + Loc.T("#KSPShipyard_NearbyFailed", pv.vesselName, e.Message) + "</color>");
                return;
            }
            var sc = new ShipConstruct();
            if (!sc.LoadShip(craft) || sc.parts.Count != pv.protoPartSnapshots.Count)
            {
                ShipyardScenario.Notify("<color=orange>" + Loc.T("#KSPShipyard_NearbyFailed", pv.vesselName, "load") + "</color>");
                foreach (var q in sc.parts) if (q != null) Object.Destroy(q.gameObject);
                return;
            }
            var o = new Origin { Pid = pv.persistentId, Name = pv.vesselName, Parts = new List<Part>(sc.parts) };
            for (int i = 0; i < pv.protoPartSnapshots.Count; i++)
            {
                var c = pv.protoPartSnapshots[i].protoModuleCrew;
                if (c != null && c.Count > 0) o.Crew[i] = new List<ProtoCrewMember>(c);
            }
            Origins.RemoveAll(x => x.Pid == o.Pid);
            Origins.Add(o);
            Log($"picked up '{pv.vesselName}' ({sc.parts.Count} parts, {o.Crew.Values.Sum(l => l.Count)} crew)");
            ed.SpawnConstruct(sc);
            NearbyCraftEvents.Instance.StartCoroutine(TakeBaseline(o));
            if (Active(EditorPartList.Instance)) EditorPartList.Instance.RefreshSubassemblies();
        }

        /// <summary>The §14 baseline of the vessel's built parts, once their modules have settled (as SiteRefit.TakeBaseline).</summary>
        private static IEnumerator TakeBaseline(Origin o)
        {
            for (float t0 = Time.realtimeSinceStartup; Time.realtimeSinceStartup - t0 < 1f; ) yield return null;
            for (int i = 0; i < 10; i++) yield return null;
            var parts = o.Parts.Where(Alive).ToList();
            if (parts.Count == 0) yield break;
            o.Baseline = DesignSession.ComputeCost(parts, new ConstructionContext()).Total;
            Log($"baseline '{o.Name}': {string.Join(", ", o.Baseline.Select(kv => kv.Key + " " + kv.Value.ToString("F2")).ToArray())}");
        }

        /// <summary>Seats each consumed vessel's crew in their own seats where those seats are free and they aren't seated already.</summary>
        internal static int SeatInto(VesselCrewManifest m, EditorLogic ed, bool launch = false)
        {
            if (m == null) return 0;
            int n = 0;
            // Stock auto-fills a default kerbal into a command pod that becomes the root of an empty ship. On a
            // brought-in vessel's first seating, its own crew outrank that: clear seats in its crewed parts held by
            // anyone not brought in. At launch again: the editor may have refilled a default kerbal since.
            var broughtIn = new HashSet<string>(Consumed(ed).SelectMany(o => o.Crew.Values.SelectMany(l => l)).Where(c => c != null).Select(c => c.name));
            foreach (var o in Consumed(ed))
            {
                if (o.Seated && !launch) continue;
                foreach (var kv in o.Crew)
                {
                    var part = kv.Key < o.Parts.Count ? o.Parts[kv.Key] : null;
                    if (!Alive(part) || !ed.ship.parts.Contains(part)) continue;
                    var pcm = m.GetPartCrewManifest(part.craftID);
                    if (pcm == null) continue;
                    for (int i = 0; i < pcm.partCrew.Length; i++)
                        if (!string.IsNullOrEmpty(pcm.partCrew[i]) && !broughtIn.Contains(pcm.partCrew[i]))
                        {
                            Log($"{pcm.partCrew[i]}: default crew cleared from {part.partInfo.title} seat {i} for the brought-in crew");
                            pcm.RemoveCrewFromSeat(i);
                        }
                }
            }
            var aboard = new HashSet<string>(m.GetAllCrew(false).Where(c => c != null).Select(c => c.name));
            foreach (var o in Consumed(ed))
                foreach (var kv in o.Crew)
                {
                    var part = kv.Key < o.Parts.Count ? o.Parts[kv.Key] : null;
                    if (!Alive(part) || !ed.ship.parts.Contains(part)) continue;
                    var pcm = m.GetPartCrewManifest(part.craftID);
                    if (pcm == null) continue;
                    foreach (var c in kv.Value)
                    {
                        if (aboard.Contains(c.name)) continue;
                        int seat = c.seatIdx >= 0 && c.seatIdx < pcm.partCrew.Length && string.IsNullOrEmpty(pcm.partCrew[c.seatIdx]) ? c.seatIdx : System.Array.IndexOf(pcm.partCrew, "");
                        if (seat < 0) seat = System.Array.FindIndex(pcm.partCrew, s => string.IsNullOrEmpty(s));
                        if (seat < 0) { Log($"{c.name}: no free seat in {part.partInfo.title}"); continue; }
                        pcm.AddCrewToSeat(c, seat);
                        aboard.Add(c.name);
                        n++;
                    }
                }
            return n;
        }

        /// <summary>Shows the brought-in crew in their seats once their parts are in the ship.</summary>
        internal static void OnShipModified(EditorLogic ed)
        {
            if (ed?.ship == null || !Origins.Any(o => !o.Seated && o.Crew.Count > 0 && InShip(o, ed))) return;
            var d = CrewAssignmentDialog.Instance;
            var m = d != null ? d.GetManifest(false) : ShipConstruction.ShipManifest;
            if (m == null) return;
            int n = SeatInto(m, ed);
            foreach (var o in Origins) if (InShip(o, ed)) o.Seated = true;
            if (n == 0) return;
            ShipConstruction.ShipManifest = m;
            if (d != null) d.RefreshCrewLists(m, setAsDefault: false, updateUI: true);
            GameEvents.onEditorShipCrewModified.Fire(m);
            Log($"{n} brought-in crew seated");
        }

        /// <summary>The names of the consumed vessels' crew (they stay with the craft; not taken from a site).</summary>
        internal static HashSet<string> ConsumedCrew(EditorLogic ed) =>
            new HashSet<string>(Consumed(ed).SelectMany(o => o.Crew.Values.SelectMany(l => l)).Select(c => c.name));

        /// <summary>The summed baselines of the consumed vessels (craft sites).</summary>
        internal static Dictionary<string, double> Baseline(EditorLogic ed)
        {
            var b = new Dictionary<string, double>();
            foreach (var o in Consumed(ed))
            {
                if (o.Baseline == null) { Log($"'{o.Name}': no baseline yet"); continue; }
                foreach (var kv in o.Baseline) { b.TryGetValue(kv.Key, out double v); b[kv.Key] = v + kv.Value; }
            }
            return b;
        }

        // ---------------------------------------------------------------- launch

        /// <summary>A stock pad: the consumed vessels' crew are seated, then the vessels are recovered (stock "recover and launch":
        /// their value back in funds, so the launch costs the difference; crew to the roster, from where the launch seats them).
        /// The recovery waits until every pre-flight check has passed (LaunchHold).</summary>
        internal static void BeforeLaunch(string siteName)
        {
            var ed = EditorLogic.fetch;
            if (ed == null || CraftSites.IsSite(siteName)) return;
            var consumed = Consumed(ed);
            if (consumed.Count == 0) return;
            var d = CrewAssignmentDialog.Instance;
            var m = d != null ? d.GetManifest(false) : ShipConstruction.ShipManifest;
            int n = SeatInto(m, ed);
            if (m != null) ShipConstruction.ShipManifest = m;
            Log($"launch at {siteName}: {consumed.Count} brought-in vessel(s), {n} more crew seated");
            // Held out of the flight state through the stock pre-flight checks; recovered only once they pass (LaunchHold).
            var fs = HighLogic.CurrentGame.flightState;
            var pvs = new List<ProtoVessel>();
            foreach (var o in consumed)
            {
                var pv = fs.protoVessels.FirstOrDefault(v => v.persistentId == o.Pid);
                if (pv == null) { Log($"'{o.Name}' already gone"); continue; }
                pvs.Add(pv);
            }
            LaunchHold.Hold(pvs, () =>
            {
                foreach (var pv in pvs)
                {
                    if (!fs.protoVessels.Contains(pv)) continue;
                    Log($"consuming '{pv.vesselName}' (recovered into the launch)");
                    ShipConstruction.RecoverVesselFromFlight(pv, fs, quick: true);
                }
                // Stock launchVessel rebuilt the manifest from the crew dialog while the crew were still assigned to the held
                // vessels; now they are back in the roster, seat them in the manifest goForLaunch hands to the flight.
                int seated = SeatInto(ShipConstruction.ShipManifest, ed, launch: true);
                Log($"{seated} brought-in crew seated for the flight: {string.Join(", ", ShipConstruction.ShipManifest?.GetAllCrew(false).Where(c => c != null).Select(c => c.name).ToArray() ?? new string[0])}");
                Origins.Clear();
            });
        }

        /// <summary>A craft site, once the site accepted the launch: the consumed vessels are removed (their built parts were
        /// counted as a baseline), their crew taken out first so CraftSiteLaunch.Spawn seats them in the new craft.</summary>
        internal static void BeforeCraftSiteLaunch(EditorLogic ed)
        {
            var fs = HighLogic.CurrentGame.flightState;
            foreach (var o in Consumed(ed))
            {
                var pv = fs.protoVessels.FirstOrDefault(v => v.persistentId == o.Pid);
                if (pv == null) { Log($"'{o.Name}' already gone"); continue; }
                foreach (var pp in pv.protoPartSnapshots)
                    foreach (var c in pp.protoModuleCrew.ToList())
                    {
                        pp.RemoveCrew(c);
                        c.rosterStatus = ProtoCrewMember.RosterStatus.Available;
                    }
                fs.protoVessels.Remove(pv);
                Log($"consumed '{pv.vesselName}' into the launch");
            }
            Origins.Clear();
        }

        internal static void Clear() { Origins.Clear(); Listed.Clear(); }

        /// <summary>Drops the brought-in vessels with no part left in the editor (all deleted), so the tab lists them again.</summary>
        internal static bool DropGone()
        {
            int n = Origins.RemoveAll(o => !InEditor(o));
            if (n > 0) Log($"{n} brought-in vessel(s) deleted from the editor: listed again");
            return n > 0;
        }

        // ---------------------------------------------------------------- the tab

        private static Icon icon;

        /// <summary>The tab's icon: a small rocket inside a range ring (white on transparent; the categorizer tints it).</summary>
        private static Icon MakeIcon()
        {
            if (icon != null) return icon;
            Texture2D Draw(float a)
            {
                const int S = 64;
                var t = new Texture2D(S, S, TextureFormat.ARGB32, false);
                var px = new Color[S * S];
                float c = (S - 1) / 2f;
                for (int y = 0; y < S; y++)
                    for (int x = 0; x < S; x++)
                    {
                        float dx = x - c, dy = y - c, r = Mathf.Sqrt(dx * dx + dy * dy);
                        bool on = false;
                        // dashed range ring
                        if (r > 26f && r < 30.5f) on = ((int)((Mathf.Atan2(dy, dx) + Mathf.PI) / (2 * Mathf.PI) * 16f)) % 2 == 0;
                        // rocket: body, nose cone, fins
                        float ax = Mathf.Abs(dx);
                        if (ax < 5.5f && dy > -12f && dy < 8f) on = true;
                        if (dy >= 8f && dy < 19f && ax < 5.5f * (19f - dy) / 11f) on = true;
                        if (dy > -16f && dy < -3f && ax < 11f && ax >= 5.5f && ax - 5.5f < (dy + 16f) * 0.45f) on = true;
                        px[y * S + x] = on ? new Color(1, 1, 1, a) : new Color(1, 1, 1, 0);
                    }
                t.SetPixels(px);
                t.Apply();
                return t;
            }
            icon = new Icon("KSPShipyard_NearbyCraft", Draw(1f), Draw(1f));
            return icon;
        }

        /// <summary>Adds the category (and its single subcategory, as stock does for Subassemblies) right after Subassemblies.</summary>
        internal static void AddTab(PartCategorizer pc)
        {
            Filter = new EditorPartListFilter<ShipTemplate>(FilterKey, st => IsOurs(st));
            var ic = MakeIcon();
            string title = Loc.T("#KSPShipyard_NearbyTab");
            Tab = new PartCategorizer.Category(PartCategorizer.ButtonType.CATEGORY, EditorPartList.State.SubassemblyList, "KSPShipyard Nearby craft",
                title, ic, pc.colorSubassembly, pc.colorIcons, Filter);
            var all = new PartCategorizer.Category(PartCategorizer.ButtonType.SUBCATEGORY, EditorPartList.State.SubassemblyList, "KSPShipyard All nearby craft",
                title, ic, pc.colorSubassembly, pc.colorIcons, Filter);
            Tab.AddSubcategory(all);
            // Stock groups the category column with per-button dividers (PartCategorizerButton): Subassemblies carries
            // the divider overlay that opens its group, VariantThemes the space under that closes one. A plain new button
            // keeps the prefab's own top divider, which put a gap between Subassemblies and this tab. Close the
            // Subassemblies group with this tab instead, so it sits directly under Subassemblies with the gap after it.
            Tab.button.EnableDividerSpaceUnder();
            // Stock gives every CATEGORY of SubassemblyList type a "+" (Add custom subcategory) button and always
            // inserts it into the subcategory column (Category.InsertSubcategoryButtons; UIList.InsertItem re-activates
            // the container). Keep stock's insert/remove bookkeeping intact but make our tab's "+" inert and invisible.
            if (Tab.buttonPlus != null)
            {
                Tab.buttonPlus.OnBtnTap = null;
                var le = Tab.buttonPlus.container.gameObject.GetComponent<UnityEngine.UI.LayoutElement>()
                    ?? Tab.buttonPlus.container.gameObject.AddComponent<UnityEngine.UI.LayoutElement>();
                le.ignoreLayout = true;
                foreach (Transform child in Tab.buttonPlus.container.transform) child.gameObject.SetActive(false);
                foreach (var g in Tab.buttonPlus.container.GetComponents<UnityEngine.UI.Graphic>()) g.enabled = false;
            }
            var subs = AccessTools.Field(typeof(PartCategorizer), "subassemblies").GetValue(pc) as PartCategorizer.Category;
            var list = pc.scrollListMain;
            if (subs != null && list.Contains(subs.button.container))
            {
                // Subassemblies' divider overlay (EnableDividerOverlay: 70 px, button 17 px down) also leaves the
                // closing space under it. That space now comes from this tab (EnableDividerSpaceUnder), so trim it
                // from Subassemblies: the two buttons then touch, as one group.
                var sle = subs.button.container.GetComponent<UnityEngine.UI.LayoutElement>();
                if (sle != null) sle.preferredHeight = 70f - (53f - 35f);
                list.RemoveItem(Tab.button.container, deleteItem: false);
                list.InsertItem(Tab.button.container, list.GetIndex(subs.button.container) + 1);
            }
            Log("tab added");
        }
    }

    [KSPAddon(KSPAddon.Startup.EditorAny, false)]
    internal class NearbyCraftEvents : MonoBehaviour
    {
        internal static NearbyCraftEvents Instance;
        private float next;

        private void Awake()
        {
            Instance = this;
            NearbyCraft.Clear();
            GameEvents.onEditorShipModified.Add(OnShipModified);
            GameEvents.onEditorPartEvent.Add(OnPartEvent);
            GameEvents.onEditorLoad.Add(OnEditorLoad);
        }

        private void OnDestroy()
        {
            GameEvents.onEditorShipModified.Remove(OnShipModified);
            GameEvents.onEditorPartEvent.Remove(OnPartEvent);
            GameEvents.onEditorLoad.Remove(OnEditorLoad);
            NearbyCraft.Clear();
        }

        private void OnShipModified(ShipConstruct s)
        {
            NearbyCraft.OnShipModified(EditorLogic.fetch);
            DropGoneLater();
        }

        private void OnPartEvent(ConstructionEventType t, Part p)
        {
            if (t == ConstructionEventType.PartDeleted) DropGoneLater();
        }

        private bool dropPending;

        /// <summary>Deleted parts are destroyed at the end of the frame: look for emptied groups on the next one.</summary>
        private void DropGoneLater()
        {
            if (dropPending || NearbyCraft.Origins.Count == 0) return;
            dropPending = true;
            StartCoroutine(DropGone());
        }

        private IEnumerator DropGone()
        {
            yield return null;
            dropPending = false;
            if (NearbyCraft.DropGone() && NearbyCraft.Active(EditorPartList.Instance)) EditorPartList.Instance.RefreshSubassemblies();
        }

        private void OnEditorLoad(ShipConstruct s, CraftBrowserDialog.LoadType t)
        {
            if (t != CraftBrowserDialog.LoadType.Normal || NearbyCraft.Origins.Count == 0) return;
            NearbyCraft.Log("another craft loaded: brought-in vessels dropped");
            NearbyCraft.Origins.Clear();
        }

        /// <summary>The list follows the launch site.</summary>
        private void Update()
        {
            if (Time.realtimeSinceStartup < next) return;
            next = Time.realtimeSinceStartup + 0.5f;
            var ed = EditorLogic.fetch;
            var pl = EditorPartList.Instance;
            if (ed == null || !NearbyCraft.Active(pl) || ed.launchSiteName == NearbyCraft.ListedSite) return;
            pl.RefreshSubassemblies();
        }
    }

    [HarmonyPatch(typeof(PartCategorizer), "Setup")]
    internal static class NearbyCraftTab
    {
        private static void Postfix(PartCategorizer __instance)
        {
            try { NearbyCraft.AddTab(__instance); } catch (System.Exception e) { Debug.LogException(e); }
        }
    }

    [HarmonyPatch(typeof(EditorPartList), nameof(EditorPartList.RefreshSubassemblies))]
    internal static class NearbyCraftList
    {
        private static bool Prefix(EditorPartList __instance)
        {
            if (!NearbyCraft.Active(__instance)) return true;
            NearbyCraft.Fill(__instance);
            return false;
        }
    }

    [HarmonyPatch(typeof(EditorPartList), "RefreshSubassemblyList")]
    internal static class NearbyCraftListItems
    {
        private static void Postfix(EditorPartList __instance) => NearbyCraft.AfterListBuilt(__instance);
    }

    [HarmonyPatch(typeof(EditorLogic), nameof(EditorLogic.SpawnTemplate))]
    internal static class NearbyCraftSpawn
    {
        private static bool Prefix(EditorLogic __instance, ShipTemplate st)
        {
            if (!NearbyCraft.IsOurs(st)) return true;
            NearbyCraft.Spawn(__instance, st);
            return false;
        }
    }

    /// <summary>Holding a part over our list item would save it over a subassembly file named after the vessel: ignored.</summary>
    [HarmonyPatch(typeof(EditorSubassemblyItem), nameof(EditorSubassemblyItem.MouseInput_Spawn))]
    internal static class NearbyCraftNoOverwrite
    {
        private static readonly FieldInfo sub = AccessTools.Field(typeof(EditorSubassemblyItem), "subassembly");
        private static bool Prefix(EditorSubassemblyItem __instance) =>
            !(EditorLogic.SelectedPart != null && NearbyCraft.IsOurs(sub.GetValue(__instance) as ShipTemplate));
    }

    [HarmonyPatch(typeof(EditorLogic), nameof(EditorLogic.launchVessel), new[] { typeof(string) })]
    internal static class NearbyCraftLaunch
    {
        private static void Prefix(string siteName) => NearbyCraft.BeforeLaunch(siteName);
    }
}
