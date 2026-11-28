using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using KSPShipyard;
using UnityEngine;

// M4b: designing on the real port in the hosted editor (PLAN §3, §7.2, §8, §9, §13). Builds a design with KSP's own
// attach and symmetry code onto the build port, checks the area (inside and outside), the cost of a full tank, the
// editor's staging list and part menus, saves while open, exits, loads the save (the design view reopens with the design),
// and begins construction (resources taken, job stored).
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        // ---------------------------------------------------------------- UI ownership (flight UI must not show over the editor)

        readonly List<GameObject> uiBefore = new List<GameObject>();
        readonly List<Canvas> rootCanvasesBefore = new List<Canvas>();

        void RecordUi()
        {
            uiBefore.Clear(); rootCanvasesBefore.Clear();
            foreach (var t in EditorHost.UiParents()) foreach (Transform c in t) uiBefore.Add(c.gameObject);
            foreach (var c in FindObjectsOfType<Canvas>()) if (c.isRootCanvas && !EditorHost.IsUiMasterCanvas(c)) rootCanvasesBefore.Add(c);
        }

        /// <summary>Whether anything of this UI object can be seen: active, with a non-zero effective CanvasGroup alpha and an
        /// enabled graphic, or any enabled renderer (the navball ball).</summary>
        static bool Visible(GameObject g)
        {
            if (g == null || !g.activeInHierarchy) return false;
            if (g.GetComponentsInChildren<Renderer>().Any(r => r.enabled)) return true;
            float alpha = 1;
            for (var t = g.transform; t != null; t = t.parent)
            {
                var cg = t.GetComponent<CanvasGroup>();
                if (cg != null && cg.enabled) { alpha *= cg.alpha; if (cg.ignoreParentGroups) break; }
            }
            return alpha > 0.01f && g.GetComponentsInChildren<UnityEngine.UI.Graphic>().Any(x => x.enabled && x.color.a > 0.01f);
        }

        /// <summary>Lists every visible UI object under the UI layers while the editor is open; fails on any that flight had.</summary>
        /// <summary>The editor's side panels finish their slides as in stock: parts list in, the cargo panel out (closed).</summary>
        IEnumerator PanelCheck(string tag)
        {
            var ep = KSP.UI.Screens.EditorPanels.Instance;
            bool Done(KSP.UI.UIPanelTransition t, string st)
            {
                var want = t.states.FirstOrDefault(x => x.name == st);
                return t.State == st && !t.Transitioning && want != null && (((RectTransform)t.transform).anchoredPosition - want.position).magnitude < 0.5f;
            }
            float t0 = Time.realtimeSinceStartup;
            while (ep != null && !(Done(ep.cargo, "Out") && Done(ep.partsEditor, "In")) && Time.realtimeSinceStartup - t0 < 6)
                yield return null;
            var c = ep?.cargo;
            var r = c != null ? (RectTransform)c.transform : null;
            var corners = new Vector3[4];
            r?.GetWorldCorners(corners);
            L("  " + tag + " panels: cargo state " + c?.State + " transitioning " + c?.Transitioning + " pos " + r?.anchoredPosition + " width " + r?.rect.width
                + " left edge " + corners[0].x.ToString("F0") + "; parts state " + ep?.partsEditor.State + " pos " + ((RectTransform)ep?.partsEditor.transform)?.anchoredPosition);
            Check(ep != null && Done(ep.cargo, "Out") && Done(ep.partsEditor, "In"), tag + ": the cargo side panel is closed and the parts list fully in (stock layout)");
        }

        void UiCheck(string tag)
        {
            var active = new List<string>();
            var leaks = new List<string>();
            foreach (var t in EditorHost.UiParents())
                foreach (Transform c in t)
                    if (Visible(c.gameObject))
                    {
                        // The app launcher shows its editor layout and buttons while hosted: editor UI then.
                        bool flight = uiBefore.Contains(c.gameObject) && !(HostedLauncher.InEditorMode && HostedLauncher.IsLauncherUi(c.gameObject));
                        active.Add(t.name + "/" + c.name + (flight ? " [FLIGHT]" : ""));
                        if (flight) leaks.Add(t.name + "/" + c.name);
                    }
            foreach (var c in FindObjectsOfType<Canvas>())
                if (c.isRootCanvas && c.enabled && !EditorHost.IsUiMasterCanvas(c))
                {
                    bool flight = rootCanvasesBefore.Contains(c);
                    active.Add("root canvas " + c.name + (flight ? " [FLIGHT]" : ""));
                    if (flight) leaks.Add("root canvas " + c.name);
                }
            // Flight apps' panels (UIApp frames, e.g. the Maneuver Tool) are parented under the launcher, so the walk above
            // passes them as launcher UI: every UIApp owned by a scene other than the editor's must have no frame showing.
            foreach (var a in Resources.FindObjectsOfTypeAll<KSP.UI.Screens.UIApp>())
            {
                if (a == null || !a.gameObject.scene.IsValid() || a.gameObject.scene == EditorHost.Scene || a.gameObject.scene.name == "DontDestroyOnLoad") continue;
                foreach (var f in AppFrameFields(a.GetType()))
                {
                    var v = f.GetValue(a);
                    var go = v is Component vc && vc != null ? vc.gameObject : v as GameObject;
                    if (go != null && go.activeInHierarchy)
                    {
                        active.Add("flight app panel " + a.name + "." + f.Name + " [FLIGHT]");
                        leaks.Add("flight app panel " + a.GetType().Name + " (" + go.name + ")");
                    }
                }
            }
            L(tag + ": visible UI while open: " + string.Join(", ", active.ToArray()));
            LauncherButtonsCheck(tag);
            Check(leaks.Count == 0, tag + ": no flight UI visible over the editor (" + leaks.Count + " leak(s)" + (leaks.Count > 0 ? ": " + string.Join(", ", leaks.ToArray()) : "") + ")");
        }

        static IEnumerable<System.Reflection.FieldInfo> AppFrameFields(Type t)
        {
            for (; t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                foreach (var f in t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
                    if ((typeof(Component).IsAssignableFrom(f.FieldType) || f.FieldType == typeof(GameObject))
                        && (f.FieldType.Name.EndsWith("AppFrame") || f.Name.IndexOf("frame", StringComparison.OrdinalIgnoreCase) >= 0 || f.Name.IndexOf("window", StringComparison.OrdinalIgnoreCase) >= 0))
                        yield return f;
        }

        /// <summary>The launcher shows each app once (stock VAB/SPH set plus Shipyard), none owned by flight or flight-only.</summary>
        void LauncherButtonsCheck(string tag)
        {
            var vis = HostedLauncher.VisibleButtons();
            var listed = HostedLauncher.AllButtons();
            var keys = new Dictionary<string, int>();
            var icons = new Dictionary<string, int>();
            var bad = new List<string>();
            foreach (var b in vis)
            {
                // By icon too: a leftover button whose app is gone has no owner, only its icon (DeltaVAppIcon next to DeltaVApp).
                string ic = HostedLauncher.IconName(b);
                if (ic != null) icons[ic] = icons.TryGetValue(ic, out var ni) ? ni + 1 : 1;
                if (!listed.Contains(b)) bad.Add((ic ?? b.name) + " (drawn but not in the launcher's lists: orphan)");
                var o = HostedLauncher.Owner(b);
                string icon = (b.sprite as UnityEngine.UI.RawImage)?.texture?.name;
                string key = o != null ? o.name : icon ?? b.name;
                keys[key] = keys.TryGetValue(key, out var n) ? n + 1 : 1;
                if (o != null && o.scene.IsValid() && o.scene != EditorHost.Scene && o.scene.name != "DontDestroyOnLoad") bad.Add(key + " (owned by flight scene " + o.scene.name + ")");
                if ((b.VisibleInScenes & (KSP.UI.Screens.ApplicationLauncher.AppScenes.VAB | KSP.UI.Screens.ApplicationLauncher.AppScenes.SPH)) == 0) bad.Add(key + " (not a VAB/SPH app: " + b.VisibleInScenes + ")");
            }
            // An unnamed key or icon (a mod's runtime texture with no name and no owner found) is not one app: two different
            // mods' buttons (also shown twice so in the stock VAB) come out the same.
            foreach (var kv in keys) if (kv.Value > 1 && kv.Key != "") bad.Add(kv.Key + " x" + kv.Value);
            // A shared icon name counts when one of those buttons has an owner (a leftover next to its app's button); ownerless
            // buttons of different mods can use the same generic texture name (app-launcher-icon), in the stock VAB too.
            foreach (var kv in icons)
                if (kv.Value > 1 && kv.Key != "" && vis.Any(b => HostedLauncher.IconName(b) == kv.Key && HostedLauncher.Owner(b) != null))
                    bad.Add("icon " + kv.Key + " x" + kv.Value + " [" + string.Join(" | ", vis.Where(b => HostedLauncher.IconName(b) == kv.Key).Select(HostedLauncher.Describe).ToArray()) + "]");
            L(tag + ": launcher buttons: " + string.Join(", ", keys.Select(kv => kv.Key + (kv.Value > 1 ? " x" + kv.Value : "")).ToArray()));
            Check(bad.Count == 0 && keys.ContainsKey("KSPShipyard app"), tag + ": launcher shows each editor app once, Shipyard included, no flight apps (" + (bad.Count > 0 ? string.Join("; ", bad.ToArray()) : "ok") + ")");
        }

        // ---------------------------------------------------------------- driving KSP's own attach code like a click

        static readonly Type AttachmentType = typeof(EditorLogic).Assembly.GetType("Attachment");

        static object MakeAttachment(Part caller, Part parent, AttachModes mode, AttachNode callerNode, AttachNode otherNode, Vector3 pos, Quaternion rot)
        {
            var att = Activator.CreateInstance(AttachmentType, true);
            var tr = Traverse.Create(att);
            tr.Field("possible").SetValue(true);
            tr.Field("mode").SetValue(mode);
            tr.Field("potentialParent").SetValue(parent);
            tr.Field("caller").SetValue(caller);
            tr.Field("callerPartNode").SetValue(callerNode);
            tr.Field("otherPartNode").SetValue(otherNode);
            tr.Field("position").SetValue(pos);
            tr.Field("rotation").SetValue(rot);
            return att;
        }

        /// <summary>Picks a part from the part list (as a click on its icon), then drops it as the editor does on a valid attach
        /// point: the attachment is set, KSP's createSymmetry makes the counterparts, and the FSM's on_partAttached event attaches all.</summary>
        IEnumerator PickAndAttach(string partName, Func<Part, object> attachmentFor, int symMode, List<Part> result)
        {
            var el = EditorLogic.fetch;
            el.OnPartListIconTap(PartLoader.getPartInfoByName(partName));
            yield return Wait(1, "part held");
            var held = EditorLogic.SelectedPart;
            if (held == null) throw new Exception("picking " + partName + " held nothing");
            var att = attachmentFor(held);
            var tr = Traverse.Create(att);
            held.transform.SetPositionAndRotation(tr.Field("position").GetValue<Vector3>(), tr.Field("rotation").GetValue<Quaternion>());
            held.potentialParent = tr.Field("potentialParent").GetValue<Part>();
            held.attachMode = tr.Field("mode").GetValue<AttachModes>();
            Traverse.Create(el).Field("attachment").SetValue(att);
            el.symmetryMode = symMode;
            if (symMode > 0)
            {
                AccessTools.Method(typeof(EditorLogic), "createSymmetry").Invoke(el, new[] { (object)symMode, att });
                // As the place state does each frame: the counterparts' own attachments.
                Traverse.Create(el).Field("cPartAttachments").SetValue(AccessTools.Method(typeof(EditorLogic), "CheckSymPartsAttach").Invoke(el, new[] { att }));
            }
            else Traverse.Create(el).Field("cPartAttachments").SetValue(Array.CreateInstance(AttachmentType, 0));
            // Same frame: the place state recomputes the attachment from the mouse every frame.
            var fsm = Traverse.Create(el).Field("fsm").GetValue<KerbalFSM>();
            var evt = Traverse.Create(el).Field("on_partAttached").GetValue<KFSMEvent>();
            fsm.RunEvent(evt);
            yield return Wait(1, "attached");
            result.Clear();
            result.Add(held);
            result.AddRange(held.symmetryCounterparts);
            L("attached " + partName + " x" + result.Count + " to " + (held.parent != null ? held.parent.partInfo.name : "nothing") + "; ship parts " + el.ship.parts.Count + ", selected " + (EditorLogic.SelectedPart != null));
            el.symmetryMode = 0;
        }

        static object StackOn(Part held, Part parent, string parentNode)
        {
            var pn = parent.FindAttachNode(parentNode);
            var cn = held.FindAttachNode("bottom");
            var rot = parent.transform.rotation;
            var pos = parent.transform.TransformPoint(pn.position) - rot * cn.position;
            return MakeAttachment(held, parent, AttachModes.STACK, cn, pn, pos, rot);
        }

        /// <summary>Surface attachment found the editor's way: a ray onto the parent's collider, rotation and position as EditorLogic computes them.</summary>
        static object SurfaceOn(Part held, Part parent, Vector3 dir)
        {
            var origin = parent.transform.position + dir * 6f;
            var hits = Physics.RaycastAll(origin, -dir, 12f, global::Part.layerMask.value | 1);
            var hit = hits.Where(h => h.collider.GetComponentInParent<Part>() == parent).OrderBy(h => h.distance).FirstOrDefault();
            if (hit.collider == null) throw new Exception("no surface on " + parent.partInfo.name);
            var rot = Quaternion.LookRotation(hit.normal, parent.transform.rotation * Vector3.up) * Quaternion.LookRotation(held.srfAttachNode.orientation, Vector3.up);
            var pos = hit.point - rot * held.attRotation * held.srfAttachNode.position;
            return MakeAttachment(held, parent, AttachModes.SRF_ATTACH, held.srfAttachNode, null, pos, rot);
        }

        // ---------------------------------------------------------------- the test

        static Dictionary<string, double> VesselResources(Vessel v)
        {
            var d = new Dictionary<string, double>();
            foreach (var p in v.parts) foreach (var r in p.Resources) { d.TryGetValue(r.resourceName, out double h); d[r.resourceName] = h + r.amount; }
            return d;
        }

        static string Fmt(Dictionary<string, double> d) => string.Join(", ", d.OrderBy(k => k.Key).Select(k => k.Key + " " + k.Value.ToString("F2")).ToArray());

        IEnumerator WaitReady(string what)
        {
            float t = Time.realtimeSinceStartup;
            while (!EditorHost.Ready || DesignSession.Instance == null)
            {
                if (Time.realtimeSinceStartup - t > 80) throw new TimeoutException(what + ": the hosted editor never became ready");
                yield return new WaitForSecondsRealtime(0.5f);
                L("  waiting for " + what);
            }
            yield return Wait(3, "editor settle");
        }

        IEnumerator WaitClosed(string what)
        {
            float t = Time.realtimeSinceStartup;
            while (EditorHost.Hosting || LoadingCover.Up)
            {
                if (Time.realtimeSinceStartup - t > 60) throw new TimeoutException(what + ": the hosted editor did not close");
                yield return new WaitForSecondsRealtime(0.25f);
                L("  waiting for " + what + " to close");
            }
            yield return null; yield return null;
        }

        void RootCheck(string tag, ModuleShipyardPort port)
        {
            var root = EditorLogic.RootPart;
            var pt = port.part.transform;
            float d = (root.transform.position - pt.position).magnitude, a = Quaternion.Angle(root.transform.rotation, pt.rotation);
            var rn = root.FindAttachNode(port.DockingNode.referenceNode.id);
            port.GetFrame(out var fp, out _);
            float nd = (root.transform.TransformPoint(rn.position) - fp).magnitude;
            L(tag + ": design root " + root.partInfo.name + " at " + root.transform.position + " real port at " + pt.position + " (offset " + d.ToString("F4") + " m, " + a.ToString("F3") + " deg); root node to port node " + nd.ToString("F4") + " m");
            Check(root.partInfo.name == port.part.partInfo.name && d < 0.001f && a < 0.05f && nd < 0.001f, tag + ": the design is rooted on the real build port (same part, same position and orientation)");
            bool hidden = root.GetComponentsInChildren<Renderer>(true).Where(r => r.GetComponentInParent<global::Part>() == root).All(r => !r.enabled);
            Check(hidden, tag + ": the design root's own meshes are hidden (the real port renders there)");
        }

        IEnumerator M4b(string yardCraft, bool orbital)
        {
            string M = orbital ? "M4b orbit" : "M4b", sp = orbital ? "m4b-orbit-" : "m4b-";
            Step(M + " construction craft");
            string yardName = Path.GetFileNameWithoutExtension(yardCraft);
            if (FlightGlobals.ActiveVessel == null || FlightGlobals.ActiveVessel.vesselName != yardName)
                yield return LaunchYard(yardCraft, orbital ? "Runway" : "LaunchPad");   // the runway: the ground yard may still stand on the pad
            if (orbital)
            {
                var home = FlightGlobals.GetHomeBody();
                L("setting orbit: 100 km around " + home.bodyName);
                FlightGlobals.fetch.SetShipOrbit(FlightGlobals.Bodies.IndexOf(home), 0, home.Radius + 100000, 0, 0, 0, 0, 0);
                yield return Wait(12, "orbit settle");
                yield return WarpToDay(FlightGlobals.ActiveVessel);
                yield return Wait(4, "after warp");
                var av = FlightGlobals.ActiveVessel;
                L(M + ": situation " + av.situation + " altitude " + av.altitude.ToString("F0") + " loaded vessels " + FlightGlobals.VesselsLoaded.Count);
                Check(av.situation == Vessel.Situations.ORBITING, M + ": the construction craft is in orbit (" + av.situation + ")");
            }
            var port = Port();
            var vessel = port.vessel;
            yield return Wait(2, "port event refresh");
            var resBefore = VesselResources(vessel);
            L(M + ": construction craft resources " + Fmt(resBefore));
            string globalBefore = FlightGlobalState(), renderBefore = FlightRenderState();
            float tsBefore = Time.timeScale;
            hostLog.Clear();
            Application.logMessageReceived += HostLogHook;

            // ---------------- open, root on the real port
            Step(M + " open");
            RecordUi();
            port.DesignCraftHere();
            yield return WaitReady(M + " open");
            var el = EditorLogic.fetch;
            Check(EditorHost.WorldFrozen, M + ": frozen while open");
            RootCheck(M, port);
            Check(el.ship.parts.Count == 1, M + ": the design starts with the root only (" + el.ship.parts.Count + ")");
            UiCheck(M + " open");
            yield return AreaTintCheck(M, false);
            yield return PanelCheck(M + " open");
            var rootPart = EditorLogic.RootPart;

            // ---------------- build: tank on the port, 3 radial decouplers (symmetry), probe core on top
            Step(M + " build");
            var got = new List<Part>();
            string rootNode = port.DockingNode.referenceNode.id;
            yield return PickAndAttach("fuelTank", h => StackOn(h, EditorLogic.RootPart, rootNode), 0, got);
            var tank = got[0];
            Check(tank.parent == EditorLogic.RootPart && el.ship.parts.Contains(tank), M + ": FL-T400 attached to the port root by KSP's attach code");
            yield return PickAndAttach("radialDecoupler", h => SurfaceOn(h, tank, tank.transform.right), 2, got);
            var decouplers = new List<Part>(got);
            Check(decouplers.Count == 3 && decouplers.All(p => p.parent == tank && el.ship.parts.Contains(p)) && decouplers[0].symmetryCounterparts.Count == 2,
                M + ": 3 radial decouplers attached with KSP's radial symmetry (" + decouplers.Count + " part(s), counterparts " + decouplers[0].symmetryCounterparts.Count + ")");
            yield return PickAndAttach("probeCoreOcto", h => StackOn(h, tank, "top"), 0, got);
            var probe = got[0];
            Check(probe.parent == tank, M + ": probe core stacked on the tank");
            Check(el.ship.parts.Count == 6, M + ": design has 6 parts with the root (" + el.ship.parts.Count + ")");
            // Positions in the live world, relative to the real port.
            port.GetFrame(out var fp, out var fr);
            foreach (var p in el.ship.parts)
                L("  design part " + p.partInfo.name + " at port-frame " + (Quaternion.Inverse(fr) * (p.transform.position - fp)).ToString("F3") + " visible renderers " + p.GetComponentsInChildren<Renderer>().Count(r => r.enabled));
            var tankLocal = Quaternion.Inverse(fr) * (tank.transform.position - fp);
            Check(Mathf.Abs(tankLocal.x) < 0.05f && Mathf.Abs(tankLocal.z) < 0.05f && tankLocal.y > 0.3f && tankLocal.y < 3f, M + ": the tank sits on the real port, along its outward axis (" + tankLocal.ToString("F3") + ")");
            Check(tank.GetComponentsInChildren<Renderer>().Any(r => r.enabled) && tank.gameObject.activeInHierarchy, M + ": design parts are visible in the world");
            DesignSession.Instance.Check();
            yield return Wait(2, "check");
            var vab = EditorCamera.Instance.GetComponent<VABCamera>();
            if (vab != null && vab.enabled) { vab.camHdg += 0.9f; vab.camPitch = 0.35f; }
            yield return Wait(3, "camera");
            Shot(sp + "1-design-on-port");
            yield return Wait(1.5f, "screenshot");

            // ---------------- area check: inside, then outside (the offset gizmo's move), then inside again
            Step(M + " area");
            var s = DesignSession.Instance;
            Check(s.OutsideParts.Count == 0, M + ": all design parts inside the build area (" + s.OutsideParts.Count + " outside)");
            Check(s.CanBegin && el.launchBtn.interactable, M + ": Begin enabled with everything inside (reasons: " + string.Join(" | ", s.BlockReasons.ToArray()) + ")");
            var probePos = probe.transform.position;
            probe.transform.position = probePos + fr * new Vector3(9f, 0, 0);   // as the offset gizmo moves a part
            GameEvents.onEditorShipModified.Fire(el.ship);
            s.Check();
            yield return Wait(1.5f, "check");
            Check(s.OutsideParts.Contains(probe), M + ": a part moved 9 m sideways is outside the build area (" + string.Join(", ", s.OutsideParts.Select(p => p.partInfo.name).ToArray()) + ")");
            Check(!s.CanBegin && !el.launchBtn.interactable && s.BlockReasons.Any(r => r.Contains("outside")), M + ": Begin is disabled with the reason shown (" + string.Join(" | ", s.BlockReasons.ToArray()) + ")");
            int jobsBefore = ShipyardScenario.Instance.Jobs.Count;
            s.BeginConstruction();
            yield return Wait(1, "begin refused");
            Check(EditorHost.Ready && ShipyardScenario.Instance.Jobs.Count == jobsBefore, M + ": Begin with a part outside creates no job and keeps the editor open");
            Shot(sp + "2-area-outside");
            yield return Wait(1.5f, "screenshot");
            probe.transform.position = probePos;
            GameEvents.onEditorShipModified.Fire(el.ship);
            s.Check();
            yield return Wait(1, "check");
            Check(s.OutsideParts.Count == 0 && s.CanBegin, M + ": moved back inside, Begin enabled again");
            Check(s.OverlapParts.Count == 0, M + " overlap: no false overlap warning for parts on the port (" + string.Join(", ", s.OverlapParts.Select(p => p.partInfo.name).ToArray()) + ")");
            var yardTank = vessel.parts.FirstOrDefault(p => p.partInfo.name.StartsWith("Rockomax32")) ?? vessel.rootPart;
            probe.transform.position = yardTank.transform.position;   // into the yard's main tank
            GameEvents.onEditorShipModified.Fire(el.ship);
            s.Check();
            yield return Wait(1, "check");
            Check(s.OverlapParts.Contains(probe) && s.CanBegin == (s.OutsideParts.Count == 0), M + " overlap: a part moved into the yard's " + yardTank.partInfo.name + " is flagged (warning only)");
            probe.transform.position = probePos;
            GameEvents.onEditorShipModified.Fire(el.ship);
            s.Check();
            yield return Wait(1, "check");
            Check(s.OverlapParts.Count == 0 && s.CanBegin, M + " overlap: moved back, no overlap warning");

            // ---------------- cost (full tank)
            Step(M + " cost");
            var c = s.Cost;
            double lf = tank.Resources["LiquidFuel"].maxAmount, ox = tank.Resources["Oxidizer"].maxAmount;
            double ore = c.DryMass / PartResourceLibrary.Instance.GetDefinition("Ore").density;
            L(M + " cost: dry " + c.DryMass.ToString("F4") + " t parts " + c.PartCount + " work " + c.WorkHours.ToString("F2") + " h rate " + c.Rate + " est " + c.EstimatedHours.ToString("F2")
                + " h; materials " + Fmt(c.Materials) + "; contained " + Fmt(c.Contained) + "; total " + Fmt(c.Total));
            Check(c.PartCount == 5, M + " cost: 5 design parts (root excluded) (" + c.PartCount + ")");
            Check(c.Total.TryGetValue("LiquidFuel", out var tlf) & c.Total.TryGetValue("Oxidizer", out var tox) && Math.Abs(tlf - lf) < 1e-3 && Math.Abs(tox - ox) < 1e-3,
                M + " cost: the full tank costs its full contents (LiquidFuel " + tlf + "/" + lf + ", Oxidizer " + tox + "/" + ox + ")");
            Check(c.Total.TryGetValue("Ore", out var tore) && Math.Abs(tore - ore) < 1e-3, M + " cost: Ore = dry mass x tonnesPerTonne 1 / Ore density (" + tore.ToString("F3") + " vs " + ore.ToString("F3") + ")");
            Check(c.Contained.ContainsKey("ElectricCharge"), M + " cost: the probe core's ElectricCharge is a contained cost");
            double expectWork = 10 + 5 * c.DryMass + 0.5 * c.PartCount;
            Check(Math.Abs(c.WorkHours - expectWork) < 1e-6 && c.Rate > 0 && c.EstimatedHours > 0, M + " cost: work " + c.WorkHours.ToString("F3") + " engineer-hours (expected " + expectWork.ToString("F3") + "), time " + c.EstimatedHours.ToString("F2") + " h with the engineer aboard");
            // Half-empty tank costs half (the editor's own resource slider sets the amount).
            tank.Resources["LiquidFuel"].amount = lf / 2;
            GameEvents.onEditorShipModified.Fire(el.ship);
            s.Check();
            Check(Math.Abs(s.Cost.Total["LiquidFuel"] - lf / 2) < 1e-3, M + " cost: a half-full tank costs half its LiquidFuel (" + s.Cost.Total["LiquidFuel"] + ")");
            tank.Resources["LiquidFuel"].amount = lf;
            GameEvents.onEditorShipModified.Fire(el.ship);
            s.Check();
            Shot(sp + "3-cost-panel");
            yield return Wait(1.5f, "screenshot");

            // ---------------- the editor's staging list and part menu
            Step(M + " staging and part menu");
            var sm = KSP.UI.Screens.StageManager.Instance;
            Check(sm != null && EditorHost.FlightStageManager != null && sm != EditorHost.FlightStageManager, M + " staging: the editor's own StageManager is active while hosted (flight's set aside)");
            Check(sm != null && sm.gameObject.activeInHierarchy && !uiBefore.Any(g => sm.transform.IsChildOf(g.transform)), M + " staging: the editor staging list is visible and is the editor's UI");
            int stages = KSP.UI.Screens.StageManager.StageCount;
            var stagedParts = sm.Stages.SelectMany(g => g.Icons).Select(i => i.Part).Where(p => p != null).ToList();
            bool decInStage = decouplers.Any(p => stagedParts.Contains(p));
            L(M + " staging: staged parts [" + string.Join(", ", stagedParts.Select(p => p.partInfo.name).ToArray()) + "]");
            L(M + " staging: " + stages + " stage(s); decoupler inverseStage " + string.Join(",", decouplers.Select(p => p.inverseStage.ToString()).ToArray()));
            Check(stages >= 1 && decInStage, M + " staging: the radial decouplers appear in the editor's staging list (" + stages + " stage(s))");
            var entries = new List<string>();
            yield return OpenPaw(tank, entries);
            var w = UIPartActionController.Instance.windows.Find(x => x != null && x.part == tank);
            bool editorSliders = w != null && w.GetComponentsInChildren<UIPartActionResourceEditor>(true).Length >= 2;
            Check(w != null && editorSliders, M + " part menu: the tank's menu opens in editor mode with resource amount sliders (" + (w != null ? w.GetComponentsInChildren<UIPartActionResourceEditor>(true).Length : 0) + " editor resource item(s))");
            Check(w != null && w.transform.IsChildOf(KSP.UI.UIMasterController.Instance.actionCanvas.transform) && w.gameObject.activeInHierarchy, M + " part menu: the window is visible over the editor");
            yield return Wait(1, "menu layout");
            Shot(sp + "4-staging-and-part-menu");
            yield return Wait(1.5f, "screenshot");
            UIPartActionController.Instance.Deselect(true);
            UiCheck(M + " staging");

            // ---------------- the root can't be deleted or picked
            Step(M + " root lock");
            AccessTools.Method(typeof(EditorLogic), "deletePart").Invoke(el, new object[] { EditorLogic.RootPart, false, false });
            yield return null;
            Check(EditorLogic.RootPart != null && el.ship.parts.Contains(EditorLogic.RootPart), M + ": deleting the root (build port) is refused");

            // ---------------- VAB/SPH switch: per port, keeps the design
            Step(M + " style switch");
            var namesBefore = el.ship.parts.Select(p => p.partInfo.name).OrderBy(n => n).ToList();
            var oldSession = DesignSession.Instance;
            el.switchEditorBtn.onClick.Invoke();
            float ts0 = Time.realtimeSinceStartup;
            bool sawUnfrozen = false;
            while (DesignSession.Instance == null || DesignSession.Instance == oldSession || !EditorHost.Ready)
            {
                if (!EditorHost.WorldFrozen) sawUnfrozen = true;
                if (Time.realtimeSinceStartup - ts0 > 60) throw new TimeoutException("the style switch did not reopen");
                yield return null;
            }
            L("style switch reopened after " + (Time.realtimeSinceStartup - ts0).ToString("F1") + " s");
            Check(!sawUnfrozen, M + ": the game stayed frozen through the style switch");
            yield return Wait(3, "editor settle");
            el = EditorLogic.fetch;
            var namesNow = el.ship.parts.Select(p => p.partInfo.name).OrderBy(n => n).ToList();
            Check(EditorHost.Facility == EditorFacility.SPH && port.designInSPH && EditorCamera.Instance.GetComponent<SPHCamera>().enabled,
                M + ": the VAB/SPH switch sets the port's style to SPH and reopens with SPH controls");
            Check(namesNow.SequenceEqual(namesBefore), M + ": the design is kept across the style switch (" + namesNow.Count + " parts)");
            Check(EditorHost.WorldFrozen, M + ": still frozen after the switch");
            RootCheck(M + " after switch", port);
            UiCheck(M + " after switch");
            yield return PanelCheck(M + " after switch");
            Shot(sp + "5-sph-style");
            yield return Wait(1.5f, "screenshot");

            // ---------------- save while open
            Step(M + " save while open");
            const string openSave = "shipyard-m4b-open";
            var game = HighLogic.CurrentGame;
            game.Updated();
            GamePersistence.SaveGame(game, openSave, HighLogic.SaveFolder, SaveMode.OVERWRITE);
            var saved = ConfigNode.Load(Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, openSave + ".sfs"));
            var scen = saved.GetNode("GAME").GetNodes("SCENARIO").FirstOrDefault(n => n.GetValue("name") == "ShipyardScenario");
            var open = scen?.GetNode("OPEN_DESIGN");
            var savedNames = open?.GetNode("DESIGN")?.GetNodes("PART").Select(n => { var v = n.GetValue("part"); return v.Substring(0, v.LastIndexOf('_')); }).OrderBy(n => n).ToList() ?? new List<string>();
            Check(open != null && savedNames.SequenceEqual(namesBefore),
                M + " save: the save holds the open design (" + savedNames.Count + " parts: " + string.Join(", ", savedNames.ToArray()) + ")");

            // ---------------- Exit: closes in place, no trace
            Step(M + " exit");
            el.exitBtn.onClick.Invoke();
            yield return WaitClosed("exit");
            Application.logMessageReceived -= HostLogHook;
            string globalAfter = FlightGlobalState();
            Check(Time.timeScale == tsBefore && !EditorHost.Hosting, M + " exit: closed in place, time as before (timeScale " + Time.timeScale + ")");
            Check(globalAfter == globalBefore, M + " exit: flight globals identical (camera, scenes, locks, ids, staging, UI)");
            if (globalAfter != globalBefore) L(M + " exit DIFF\n   before: " + globalBefore + "\n   after:  " + globalAfter);
            Check(FlightRenderState() == renderBefore, M + " exit: render state identical");
            Check(ShipyardScenario.Instance.Jobs.Count == jobsBefore && ConstructionContext.Current == null, M + " exit: no job, no context");
            var resExit = VesselResources(vessel);
            // 0.1 allows the crew's life support draw (Kerbalism EC, Oxygen) over the few seconds between the reads
            Check(resExit.All(kv => Math.Abs(kv.Value - resBefore[kv.Key]) < 0.1), M + " exit: nothing taken from the construction craft");
            Check(FindObjectsOfType<global::Part>().Count(p => p.vessel == null) == 0, M + " exit: no design parts left in the world");
            int hostLogBad = hostLog.Count(l => !StockEditorNoise(l));
            Check(hostLogBad == 0, M + ": log clean while designing (" + hostLogBad + ")");
            foreach (var l in hostLog) L("  log: " + l);
            yield return Wait(3, "flight after exit");
            Check(orbital ? vessel.situation == Vessel.Situations.ORBITING : vessel.srfSpeed < 0.1, M + " exit: flight carries on normally (" + (orbital ? "still in orbit" : "vessel at rest") + ")");
            yield return PortMenuCheck(true);   // flight's own part menus work again
            HideUI(true); yield return null; yield return null;
            Shot(sp + "6-after-exit");
            yield return Wait(1, "screenshot"); HideUI(false);

            // ---------------- load the save made while open: re-frozen, design view reopened with the design
            Step(M + " load the open save");
            var g2 = GamePersistence.LoadGame(openSave, HighLogic.SaveFolder, true, false);
            int idx = g2.flightState.protoVessels.FindIndex(pv => pv.persistentId == vessel.persistentId);
            L(M + ": loading " + openSave + ", vessel index " + idx);
            FlightDriver.StartAndFocusVessel(g2, idx);
            yield return WaitScene(GameScenes.FLIGHT);
            float t0 = Time.realtimeSinceStartup;
            while (!EditorHost.Ready || DesignSession.Instance == null)
            {
                if (Time.realtimeSinceStartup - t0 > 180) throw new TimeoutException("the design view did not reopen after loading");
                yield return new WaitForSecondsRealtime(1f);
                L("  waiting for the design view to reopen");
            }
            yield return Wait(3, "reopened");
            hostLog.Clear();
            Application.logMessageReceived += HostLogHook;
            port = Port(); vessel = port.vessel; el = EditorLogic.fetch;
            var namesLoaded = el.ship.parts.Select(p => p.partInfo.name).OrderBy(n => n).ToList();
            Check(EditorHost.WorldFrozen, M + " load: the game is frozen again after loading");
            Check(namesLoaded.SequenceEqual(namesBefore), M + " load: the design view reopened with the design (" + namesLoaded.Count + " parts: " + string.Join(", ", namesLoaded.ToArray()) + ")");
            Check(EditorHost.Facility == EditorFacility.SPH, M + " load: reopened in the saved style (SPH)");
            RootCheck(M + " load", port);
            var tank2 = el.ship.parts.First(p => p.partInfo.name == "fuelTank");
            port.GetFrame(out fp, out fr);
            var tankLocal2 = Quaternion.Inverse(fr) * (tank2.transform.position - fp);
            Check((tankLocal2 - tankLocal).magnitude < 0.01f, M + " load: design parts at the same place on the port (" + tankLocal2.ToString("F3") + ")");
            var dec2 = el.ship.parts.First(p => p.partInfo.name == "radialDecoupler");
            Check(dec2.symmetryCounterparts.Count == 2, M + " load: symmetry restored");
            UiCheck(M + " load");
            yield return PanelCheck(M + " load");
            yield return Wait(1, "settle");
            Shot(sp + "7-reopened-after-load");
            yield return Wait(1.5f, "screenshot");

            // ---------------- Begin: job stored, all resources taken, closes in place
            Step(M + " begin");
            resBefore = VesselResources(vessel);
            s = DesignSession.Instance;
            s.Check();
            var cost = new Dictionary<string, double>(s.Cost.Total);
            Check(s.CanBegin, M + " begin: allowed (" + string.Join(" | ", s.BlockReasons.ToArray()) + ")");
            jobsBefore = ShipyardScenario.Instance.Jobs.Count;
            el.launchBtn.onClick.Invoke();
            yield return WaitClosed("begin");
            yield return Wait(1, "charge");
            Application.logMessageReceived -= HostLogHook;
            var job = DesignSession.LastBegun;
            var resAfter = VesselResources(vessel);
            L(M + " begin: job " + (job != null ? job.Describe() : "none") + "; resources before " + Fmt(resBefore) + "; after " + Fmt(resAfter));
            Check(job != null && ShipyardScenario.Instance.Jobs.Contains(job) && ShipyardScenario.Instance.Jobs.Count == jobsBefore + 1, M + " begin: the job is stored in ShipyardScenario");
            Check(job != null && job.State == JobState.Running && job.PortPartPersistentId == port.part.persistentId && job.Design != null && job.Design.GetNodes("PART").Length == 6,
                M + " begin: job charged (Running) on this port with the 6-part design rooted on the port");
            bool taken = cost.All(kv => Math.Abs((resBefore[kv.Key] - resAfter[kv.Key]) - kv.Value) < 0.1) && job != null && cost.All(kv => Math.Abs(job.Ledger[kv.Key] - kv.Value) < 1e-6);
            Check(taken, M + " begin: all resources taken at Begin, and the ledger records exactly that (" + Fmt(cost) + ")");
            Check(!EditorHost.Hosting && Time.timeScale > 0f && !FlightDriver.Pause, M + " begin: closed in place and the game runs again (timeScale " + Time.timeScale + ")");
            Check(FindObjectsOfType<global::Part>().Count(p => p.vessel == null) == 0, M + " begin: placeholders removed");
            yield return Wait(2, "port events");
            Check(!port.Events["DesignCraftHere"].active, M + " begin: Design craft here is no longer offered on the busy port");
            Check(hostLog.Count == 0, M + ": log clean after reopening and Begin (" + hostLog.Count + ")");
            foreach (var l in hostLog) L("  log: " + l);
            GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            var p2 = ConfigNode.Load(Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, "persistent.sfs"));
            var sc2 = p2.GetNode("GAME").GetNodes("SCENARIO").FirstOrDefault(n => n.GetValue("name") == "ShipyardScenario");
            Check(sc2 != null && sc2.GetNodes("JOB").Length == jobsBefore + 1 && sc2.GetNode("JOB").GetNode("LEDGER") != null && sc2.GetNode("OPEN_DESIGN") == null, M + " begin: the job and its ledger are in the save; no open-design flag");
            HideUI(true); yield return null; yield return null;
            Shot(sp + "8-after-begin");
            yield return Wait(1, "screenshot"); HideUI(false);
            L(M + " results:\n  " + string.Join("\n  ", m4Results.ToArray()));
        }
    }
}
