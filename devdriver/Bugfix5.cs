using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using KSPShipyard;
using UnityEngine;

// Bug-fix pass 5 (user's hand-play list): the offset/rotate gizmos work on design parts, part animations (landing legs, solar
// panels) play in the hosted editor as in the VAB (the editor runs on normal time; the world is held by WorldFreeze), a
// released craft stages as the editor's staging list showed, and any number of design/Begin/complete/release/reopen cycles
// work. Real mouse/keyboard input on the real controls; the stock VAB is the reference in the same run.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        const string LegName = "landingLeg1", PanelName = "solarPanels4", TankName = "fuelTankSmallFlat", ProbeName = "probeCoreOcto", DecouplerName = "Decoupler.1", EngineName = "liquidEngine3.v2";

        sealed class AnimRef { public float legMid = -1, legEnd = -1, panelEnd = -1; public int legSteps, panelMids, legMoving = -1, panelMoving = -1; public float legSeconds = -1, panelSeconds = -1; public bool legClicked; public float offsetMove = -1, rotateTurn = -1; public bool offsetVisible, rotateVisible; }
        sealed class StageRef { public List<string> perPress = new List<string>(); public string editorStages = ""; }

        static object StackNodes(Part held, string heldNode, Part parent, string parentNode)
        {
            var pn = parent.FindAttachNode(parentNode);
            var cn = held.FindAttachNode(heldNode);
            var rot = parent.transform.rotation;
            var pos = parent.transform.TransformPoint(pn.position) - rot * cn.position;
            return MakeAttachment(held, parent, AttachModes.STACK, cn, pn, pos, rot);
        }

        IEnumerator OsDrag(Vector2 from, Vector2 to)
        {
            MoveCursor(from);
            for (int i = 0; i < 5; i++) yield return null;
            Button(LEFTDOWN);
            for (int i = 0; i < 5; i++) yield return null;
            for (int i = 1; i <= 20; i++) { MoveCursor(Vector2.Lerp(from, to, i / 20f)); yield return null; }
            for (int i = 0; i < 5; i++) yield return null;
            Button(LEFTUP);
            for (int i = 0; i < 10; i++) yield return null;
        }

        /// <summary>Right-click on the part (real), then a real click on the part menu button whose text matches.</summary>
        IEnumerator PawClickAgain(Part p, Func<string, bool> match, List<string> result)
        {
            result.Clear();
            var ctl = UIPartActionController.Instance;
            var w = ctl != null ? ctl.windows.Find(x => x != null && x.part == p) : null;
            var b = w == null ? null : w.ListItems.OfType<UIPartActionButton>().FirstOrDefault(x => x != null && x.gameObject.activeInHierarchy && match(Texts(x).Trim()));
            L("BF5 part menu of " + p.partInfo.name + " again: button " + (b != null ? Texts(b).Trim() : "none"));
            if (b != null) { result.Add(Texts(b).Trim()); yield return OsClick(ScreenCenter(b.button.gameObject), false); }
        }

        IEnumerator PawButton(Func<Vector3, Vector2> toScreen, Part p, Func<string, bool> match, string tag, List<string> result, bool keepOpen = false)
        {
            result.Clear();
            var ctl = UIPartActionController.Instance;
            UIPartActionWindow w = null;
            // The cursor on the part: points over its colliders, found the way the mouse picks parts (a ray from the camera).
            var cam3 = HighLogic.LoadedSceneIsEditor && !EditorHost.Hosting ? EditorLogic.fetch.editorCamera : FlightCamera.fetch.mainCamera;
            Vector2? at = null;
            Physics.SyncTransforms();
            foreach (var col in p.GetComponentsInChildren<Collider>().Where(c => c.enabled && c.GetComponentInParent<Part>() == p))
            {
                // Points across the collider's bounds (a thin leg strut can be missed at its bounds' centre, which may lie in
                // the tank behind it), each kept only if the mouse's ray there really hits this part first.
                var bb = col.bounds;
                for (int k = 0; k < 125 && at == null; k++)
                {
                    var wp = bb.center + Vector3.Scale(bb.extents, new Vector3((k % 5 - 2) / 2.5f, (k / 5 % 5 - 2) / 2.5f, (k / 25 - 2) / 2.5f));
                    var sp = (Vector2)cam3.WorldToScreenPoint(wp);
                    if (sp.x < 0 || sp.y < 0 || sp.x >= Screen.width || sp.y >= Screen.height) continue;
                    if (Solid(cam3, sp, p)) at = sp;
                }
                if (at != null) break;
            }
            if (at == null)
            {
                // No collider-centred point: scan the part's on-screen rectangle (its meshes' bounds) for a pixel whose ray hits it.
                var rs = p.GetComponentsInChildren<Renderer>().Where(r => r.enabled && r.GetComponentInParent<Part>() == p && !(r is ParticleSystemRenderer)).ToList();
                if (rs.Count > 0)
                {
                    var bb = rs[0].bounds; foreach (var r in rs) bb.Encapsulate(r.bounds);
                    Vector2 mn = new Vector2(float.MaxValue, float.MaxValue), mx = new Vector2(float.MinValue, float.MinValue);
                    for (int k = 0; k < 8; k++)
                    {
                        var sp = (Vector2)cam3.WorldToScreenPoint(bb.center + Vector3.Scale(bb.extents, new Vector3((k & 1) * 2 - 1, (k >> 1 & 1) * 2 - 1, (k >> 2 & 1) * 2 - 1)));
                        mn = Vector2.Min(mn, sp); mx = Vector2.Max(mx, sp);
                    }
                    for (int k = 0; k < 400 && at == null; k++)
                    {
                        var sp = new Vector2(Mathf.Lerp(mn.x, mx.x, (k % 20 + 0.5f) / 20f), Mathf.Lerp(mn.y, mx.y, (k / 20 + 0.5f) / 20f));
                        if (Solid(cam3, sp, p)) at = sp;
                    }
                }
                {
                    var c0 = (Vector2)cam3.WorldToScreenPoint(PartPoint(p));
                    var hits = Physics.RaycastAll(cam3.ScreenPointToRay(c0), 5000f, ~0).OrderBy(h => h.distance).Select(h => h.collider.name + "@" + (h.collider.GetComponentInParent<Part>() != null ? h.collider.GetComponentInParent<Part>().partInfo.name : "-") + ":" + h.distance.ToString("F1")).ToArray();
                    L("BF5 " + tag + ": ray at the part's centre " + c0 + " hits [" + string.Join(", ", hits) + "]; camera " + cam3.name + " at " + cam3.transform.position);
                }
                L("BF5 " + tag + ": " + p.partInfo.name + " colliders [" + string.Join(",", p.GetComponentsInChildren<Collider>(true).Select(c => c.name + (c.enabled && c.gameObject.activeInHierarchy ? "" : "(off)") + ":" + c.gameObject.layer).ToArray()) + "]; screen-rect scan hit " + (at != null));
            }
            for (int attempt = 0; attempt < 2 && w == null; attempt++)
            {
                if (attempt > 0) { ctl.Deselect(true); yield return Wait(0.5f, "menu closed"); }
                yield return OsClick(at ?? toScreen(PartPoint(p)), true);
                yield return Wait(1f, "part menu");
                w = ctl != null ? ctl.windows.Find(x => x != null && x.part == p) : null;
            }
            if (w == null) { L("BF5 " + tag + ": no part menu for " + p.partInfo.name + " after a right-click at " + (at != null ? at.Value.ToString() : "the part's centre (no ray hit it)") + "; menus open [" + string.Join(",", ctl.windows.Where(x => x != null && x.part != null).Select(x => x.part.partInfo.name).ToArray()) + "]"); yield break; }
            for (int i = 0; i < 30 && w.ListItems.Count == 0; i++) yield return null;
            UIPartActionButton hit = null;
            var seen = new List<string>();
            foreach (var it in w.ListItems)
            {
                if (it == null || !it.gameObject.activeInHierarchy) continue;
                var t = Texts(it).Trim();
                seen.Add(t);
                if (hit == null && it is UIPartActionButton b && match(t)) hit = b;
            }
            L("BF5 " + tag + ": part menu of " + p.partInfo.name + " [" + string.Join(" || ", seen.ToArray()) + "]; button " + (hit != null ? Texts(hit).Trim() : "none"));
            if (hit != null) { result.Add(Texts(hit).Trim()); yield return OsClick(ScreenCenter(hit.button.gameObject), false); }
            yield return Wait(0.5f, "menu click");
            if (keepOpen) yield break;
            ctl.Deselect(true);
            yield return null;
        }

        /// <summary>The mouse's ray at this pixel and at pixels 8 px around it all hit the part first (a point well inside it on
        /// screen, not on an edge where a slightly different picking ray would miss).</summary>
        static bool Solid(Camera cam, Vector2 sp, Part p)
        {
            for (int k = 0; k < 9; k++)
            {
                var q = sp + new Vector2((k % 3 - 1) * 8, (k / 3 - 1) * 8);
                if (!Physics.Raycast(cam.ScreenPointToRay(q), out var rh, 5000f, ~0) || rh.collider.GetComponentInParent<Part>() != p) return false;
            }
            return true;
        }

        /// <summary>The middle of the part's own meshes (its transform can sit inside the parent's collider).</summary>
        static Vector3 PartPoint(Part p)
        {
            var rs = p.GetComponentsInChildren<Renderer>().Where(r => r.enabled && r.GetComponentInParent<Part>() == p && !(r is ParticleSystemRenderer)).ToList();
            if (rs.Count == 0) return p.transform.position;
            var b = rs[0].bounds; foreach (var r in rs) b.Encapsulate(r.bounds);
            return b.center;
        }

        static float LegPos(Part p)
        {
            var m = p.Modules.Cast<PartModule>().FirstOrDefault(x => x.moduleName == "ModuleWheelDeployment");
            return m == null ? -1 : Traverse.Create(m).Field("position").GetValue<float>();
        }

        static string PanelState(Part p, out float t)
        {
            t = -1;
            var m = p.FindModuleImplementing<ModuleDeployablePart>();
            if (m == null) return "none";
            var a = m.GetComponentsInChildren<Animation>(true).FirstOrDefault();
            if (a != null && !string.IsNullOrEmpty(m.animationName) && a[m.animationName] != null) t = a[m.animationName].normalizedTime;
            return m.deployState.ToString();
        }

        /// <summary>What the eye sees: the part's mesh transforms (relative to the part) are sampled every frame for the given time;
        /// the result counts frames in which they visibly moved (the animation as drawn, whatever drives it).</summary>
        static int lastMoving; static float lastMovingSeconds;
        IEnumerator MovingFrames(Part p, float seconds)
        {
            var ts = p.GetComponentsInChildren<Renderer>(true).Where(r => r.GetComponentInParent<Part>() == p).Select(r => r.transform).Distinct().ToList();
            var prev = ts.Select(t => p.transform.InverseTransformPoint(t.TransformPoint(Vector3.forward * 0.5f))).ToList();
            var prev0 = ts.Select(t => p.transform.InverseTransformPoint(t.position)).ToList();
            int moving = 0; float first = -1, last = -1;
            float t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < seconds)
            {
                yield return null;
                float d = 0;
                for (int i = 0; i < ts.Count; i++)
                {
                    if (ts[i] == null) continue;
                    var a = p.transform.InverseTransformPoint(ts[i].TransformPoint(Vector3.forward * 0.5f)); var b = p.transform.InverseTransformPoint(ts[i].position);
                    d = Mathf.Max(d, Mathf.Max((a - prev[i]).magnitude, (b - prev0[i]).magnitude));
                    prev[i] = a; prev0[i] = b;
                }
                if (d > 0.0005f) { moving++; if (first < 0) first = Time.realtimeSinceStartup - Time.unscaledDeltaTime; last = Time.realtimeSinceStartup; }
            }
            lastMoving = moving;
            lastMovingSeconds = first < 0 ? 0 : last - first;
        }

        /// <summary>Extend a landing leg and a solar panel through their part menus; the leg's animation is sampled while it plays.</summary>
        IEnumerator AnimationTest(string tag, Func<Vector3, Vector2> toScreen, Part leg, Part panel, AnimRef r, string shotPrefix)
        {
            var got = new List<string>();
            // The editor starts a leg extended: retract it first, then extend it, both with the part menu's own button
            // (one menu open the whole time: a retracted leg folds against the tank).
            yield return PawButton(toScreen, leg, t => t.StartsWith("Start Retracted") || t.StartsWith("Start Extended"), tag + " leg first", got, keepOpen: true);
            if (got.Count > 0 && got[0].StartsWith("Start Extended"))   // it was retracted: extend, then retract again first
            { yield return Wait(4f, "leg"); yield return PawClickAgain(leg, t => t.StartsWith("Start Retracted"), got); }
            yield return Wait(4f, "leg retracts");
            float p0 = LegPos(leg);
            Shot(shotPrefix + "anim-before");
            // The visible motion of the leg's meshes is sampled from before the click (nothing moves until it lands).
            StartCoroutine(MovingFrames(leg, 5f));
            float t0 = Time.realtimeSinceStartup;
            yield return PawClickAgain(leg, t => t.StartsWith("Start Extended"), got);
            r.legClicked = got.Count > 0;
            var samples = new List<float>();
            bool midShot = false;
            while (Time.realtimeSinceStartup - t0 < 5.2f)
            {
                float v = LegPos(leg);
                if (samples.Count == 0 || Math.Abs(samples[samples.Count - 1] - v) > 1e-4f) samples.Add(v);
                if (!midShot && v > 0.2f && v < 0.8f) { Shot(shotPrefix + "anim-leg-mid"); midShot = true; r.legMid = v; }
                yield return null;
            }
            r.legMoving = lastMoving; r.legSeconds = lastMovingSeconds;
            r.legEnd = LegPos(leg);
            UIPartActionController.Instance.Deselect(true);
            r.legSteps = samples.Count(v => v > 0.02f && v < 0.98f);
            L("BF5 " + tag + " leg: clicked [" + string.Join(",", got.ToArray()) + "], " + r.legMoving + " frame(s) with the leg's meshes moving over " + r.legSeconds.ToString("F2") + " s, position " + p0.ToString("F2") + " -> " + string.Join(" ", samples.Select(v => v.ToString("F2")).ToArray()));
            // Sampled from before the right-click: the menu opens and the button is clicked inside the window.
            StartCoroutine(MovingFrames(panel, 10f));
            t0 = Time.realtimeSinceStartup;
            int mids = 0; float nt;
            var pawRun = PawButton(toScreen, panel, t => t.Contains("Extend") || t.Contains("Deploy"), tag + " panel", got);
            while (true)
            {
                PanelState(panel, out nt); if (nt > 0.02f && nt < 0.98f) mids++;
                if (!pawRun.MoveNext()) break;
                yield return pawRun.Current;
            }
            while (Time.realtimeSinceStartup - t0 < 10.2f) { PanelState(panel, out nt); if (nt > 0.02f && nt < 0.98f) mids++; yield return null; }
            string st = PanelState(panel, out nt);
            r.panelMoving = lastMoving; r.panelSeconds = lastMovingSeconds;
            r.panelEnd = st == "EXTENDED" ? 1 : 0;
            r.panelMids = mids;
            L("BF5 " + tag + " panel: clicked [" + string.Join(",", got.ToArray()) + "], state " + st + ", " + mids + " in-between animation frames, " + r.panelMoving + " frame(s) with the panel's meshes moving over " + r.panelSeconds.ToString("F2") + " s, anim time now " + nt.ToString("F2"));
            Shot(shotPrefix + "anim-after");
            yield return Wait(1, "shot");
        }

        static Component Gizmo(string field) => Traverse.Create(EditorLogic.fetch).Field(field).GetValue<Component>();

        static string GizmoInfo(Component g)
        {
            if (g == null) return "none";
            var rs = g.GetComponentsInChildren<Renderer>(true);
            var cams = Camera.allCameras.Where(c => c.enabled && ((c.cullingMask >> g.gameObject.layer) & 1) == 1).Select(c => c.name).ToArray();
            return "active " + g.gameObject.activeInHierarchy + " layer " + g.gameObject.layer + " (" + LayerMask.LayerToName(g.gameObject.layer) + ") scale " + g.transform.lossyScale.x.ToString("F2")
                + " renderers " + rs.Length + " visible " + rs.Count(x => x.isVisible) + " layers [" + string.Join(",", rs.Select(x => x.gameObject.layer.ToString()).Distinct().ToArray()) + "] cameras seeing it [" + string.Join(",", cams) + "]";
        }

        /// <summary>Offset (key 2) and rotate (key 3) gizmos on a part: real keys, a real click on the part, a real drag on a handle.</summary>
        IEnumerator GizmoTest(string tag, Func<Vector3, Vector2> toScreen, Part p, AnimRef r, string shotPrefix)
        {
            var el = EditorLogic.fetch;
            // Offset.
            yield return OsKey(KeyCode.Alpha2);
            yield return OsClick(toScreen(PartPoint(p)), false);
            yield return Wait(1, "offset gizmo");
            var g = Gizmo("gizmoOffset");
            L("BF5 " + tag + " offset gizmo: " + GizmoInfo(g) + "; fsm " + el.EditorConstructionMode);
            r.offsetVisible = g != null && g.GetComponentsInChildren<Renderer>().Any(x => x.isVisible);
            Shot(shotPrefix + "gizmo-offset");
            yield return Wait(0.5f, "shot");
            if (g != null)
            {
                var hs = Traverse.Create(g).Field("handles").GetValue<Array>().Cast<Component>().Where(h => h != null && h.gameObject.activeInHierarchy).ToList();
                Vector2 c0 = toScreen(g.transform.position);
                var mc0 = Camera.allCameras.FirstOrDefault(c => c.name == "markerCam" && c.enabled);
                Vector2? grab0 = null; string hn0 = "-";
                if (mc0 != null)
                    for (float rad = 30; rad < 500 && grab0 == null; rad += 8)
                        for (int a = 0; a < 48 && grab0 == null; a++)
                        {
                            var sp = c0 + new Vector2(Mathf.Cos(a * Mathf.PI / 24), Mathf.Sin(a * Mathf.PI / 24)) * rad;
                            if (Physics.Raycast(mc0.ScreenPointToRay(sp), out var oh, 10000f, 1 << g.gameObject.layer) && oh.collider.transform.IsChildOf(g.transform)) { grab0 = sp; hn0 = oh.collider.name; }
                        }
                if (grab0.HasValue)
                {
                    var before = p.transform.position;
                    var dir = (grab0.Value - c0).normalized;
                    yield return OsDrag(grab0.Value, grab0.Value + dir * 80f);
                    r.offsetMove = (p.transform.position - before).magnitude;
                    L("BF5 " + tag + " offset drag on " + hn0 + " at " + grab0.Value + ": part moved " + r.offsetMove.ToString("F3") + " m");
                }
                else L("BF5 " + tag + " offset: no handle under any cursor point");
            }
            // Rotate.
            yield return OsKey(KeyCode.Alpha3);
            yield return OsClick(toScreen(PartPoint(p)), false);
            yield return Wait(1, "rotate gizmo");
            g = Gizmo("gizmoRotate");
            L("BF5 " + tag + " rotate gizmo: " + GizmoInfo(g) + "; fsm " + el.EditorConstructionMode);
            r.rotateVisible = g != null && g.GetComponentsInChildren<Renderer>().Any(x => x.isVisible);
            Shot(shotPrefix + "gizmo-rotate");
            yield return Wait(0.5f, "shot");
            if (g != null)
            {
                var hs = Traverse.Create(g).Field("handles").GetValue<Array>().Cast<Component>().Where(h => h != null && h.gameObject.activeInHierarchy).ToList();
                Vector2 c0 = toScreen(g.transform.position);
                // A ring handle: found the way the mouse finds it (a ray through the gizmo camera onto the gizmo layer), then dragged along the ring.
                var mc = Camera.allCameras.FirstOrDefault(c => c.name == "markerCam" && c.enabled);
                Vector2? grab = null;
                if (mc != null)
                    for (float rad = 20; rad < 500 && grab == null; rad += 8)
                        for (int a = 0; a < 48 && grab == null; a++)
                        {
                            var sp = c0 + new Vector2(Mathf.Cos(a * Mathf.PI / 24), Mathf.Sin(a * Mathf.PI / 24)) * rad;
                            if (Physics.Raycast(mc.ScreenPointToRay(sp), out var hit, 10000f, 1 << g.gameObject.layer) && hit.collider.transform.IsChildOf(g.transform)) grab = sp;
                        }
                L("BF5 " + tag + " rotate handle under the cursor at " + (grab.HasValue ? grab.Value.ToString() : "none") + " (centre " + c0 + ")");
                if (grab.HasValue)
                {
                    var before = p.transform.rotation;
                    var radial = (grab.Value - c0).normalized;
                    var tangent = new Vector2(-radial.y, radial.x);
                    yield return OsDrag(grab.Value, grab.Value + tangent * 150f);
                    r.rotateTurn = Quaternion.Angle(before, p.transform.rotation);
                    L("BF5 " + tag + " rotate drag: part turned " + r.rotateTurn.ToString("F1") + " deg");
                }
            }
            yield return OsKey(KeyCode.Alpha1);
            yield return Wait(0.5f, "place mode");
        }

        static string Stages(IEnumerable<Part> parts) =>
            string.Join(", ", parts.Where(p => p.partInfo.name == DecouplerName || p.partInfo.name == EngineName).OrderBy(p => p.partInfo.name)
                .Select(p => p.partInfo.name + "@" + p.inverseStage).ToArray());

        static string Activated(Vessel v, IEnumerable<Part> parts)
        {
            var a = new List<string>();
            foreach (var p in parts)
            {
                if (p == null) continue;
                var e = p.FindModuleImplementing<ModuleEngines>();
                if (e != null && e.EngineIgnited) a.Add(p.partInfo.name);
                var d = p.FindModuleImplementing<ModuleDecouple>();
                if (d != null && d.isDecoupled) a.Add(p.partInfo.name);
            }
            a.Sort();
            return string.Join("+", a.ToArray());
        }

        /// <summary>Real spacebar presses on the active vessel (throttle 0): which parts are active after each press.</summary>
        IEnumerator SpaceStaging(string tag, Vessel v, StageRef r)
        {
            FlightInputHandler.state.mainThrottle = 0;
            v.ctrlState.mainThrottle = 0;
            var parts = v.parts.ToList();
            L("BF5 " + tag + " staging before: currentStage " + v.currentStage + ", stages " + Stages(parts) + ", locks [" + string.Join(", ", InputLockManager.lockStack.Keys.ToArray()) + "]");
            yield return Wait(1.5f, "stage lock");
            // Compared per press: the parts that press newly activated (a decoupled part can be destroyed on the pad afterwards
            // and drop out of the active list, which says nothing about staging).
            var seen = new HashSet<string>();
            for (int i = 0; i < 3; i++)
            {
                yield return OsKey(KeyCode.Space);
                yield return Wait(1.5f, "stage");
                var a = Activated(v, parts);
                var now = a.Length == 0 ? new string[0] : a.Split('+');
                var fresh = now.Where(x => !seen.Contains(x)).ToArray();
                foreach (var x in now) seen.Add(x);
                r.perPress.Add(fresh.Length == 0 ? "-" : string.Join("+", fresh));
                L("BF5 " + tag + " space " + (i + 1) + ": active [" + a + "], currentStage " + (FlightGlobals.ActiveVessel != null ? FlightGlobals.ActiveVessel.currentStage : -1));
            }
        }

        static string CameraSet() => string.Join(",", Camera.allCameras.Where(c => c.enabled).Select(c => c.name).OrderBy(n => n).ToArray());
        /// <summary>Per rendering camera, the cloud/scatterer render components on it (EVE adds one per camera that draws clouds).</summary>
        static string CloudSet() => string.Join("; ", Camera.allCameras.Where(c => c.enabled).OrderBy(c => c.name).Select(c => c.name + ":" + string.Join("+",
            c.GetComponents<Behaviour>().Where(b => b.enabled).Select(b => b.GetType().Name).Where(n => n.IndexOf("Cloud", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Scatter", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Raymarch", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Shadow", StringComparison.OrdinalIgnoreCase) >= 0).OrderBy(n => n).ToArray())).ToArray());
        /// <summary>Diagnostics: every enabled behaviour on each rendering camera.</summary>
        static string CameraBehaviours() => string.Join("; ", Camera.allCameras.Where(c => c.enabled).OrderBy(c => c.name).Select(c => c.name + ":" + string.Join("+",
            c.GetComponents<Behaviour>().Where(b => b.enabled).Select(b => b.GetType().Name).OrderBy(n => n).ToArray())).ToArray());

        /// <summary>Diagnostics: EVE cloud layers' and scatterer sky nodes' per-frame state (by reflection; both mods optional).</summary>
        static string VisualModState()
        {
            var sb = new System.Text.StringBuilder();
            var fc = FlightCamera.fetch;
            sb.Append("scene ").Append(HighLogic.LoadedScene).Append(" camAlt ").Append(fc != null ? fc.cameraAlt.ToString("F1") : "-")
              .Append(" cam ").Append(fc != null ? fc.mainCamera.transform.position.ToString("F1") : "-").Append("; ");
            Func<object, string, object> get = (o, n) =>
            {
                if (o == null) return null;
                var t = o.GetType();
                var f = AccessTools.Field(t, n); if (f != null) return f.GetValue(o);
                var pr = AccessTools.Property(t, n); return pr != null ? pr.GetValue(o, null) : null;
            };
            sb.Append("quality shadowDist ").Append(QualitySettings.shadowDistance).Append(" cascades ").Append(QualitySettings.shadowCascades).Append(" pixelLights ").Append(QualitySettings.pixelLightCount)
              .Append(" shadows ").Append(QualitySettings.shadows).Append(" proj ").Append(QualitySettings.shadowProjection).Append("; ");
            foreach (var lt in UnityEngine.Object.FindObjectsOfType<Light>().Where(x => x.enabled && x.type == LightType.Directional))
                sb.Append("dirlight ").Append(lt.name).Append(" i ").Append(lt.intensity.ToString("F3")).Append(" col ").Append(lt.color).Append(" shadows ").Append(lt.shadows).Append(" str ").Append(lt.shadowStrength).Append(" mask 0x").Append(lt.cullingMask.ToString("X")).Append(" rot ").Append(lt.transform.rotation.eulerAngles).Append("; ");
            sb.Append("reflection ").Append(RenderSettings.defaultReflectionMode).Append(" custom ").Append(RenderSettings.customReflection != null ? RenderSettings.customReflection.name : "-")
              .Append(" int ").Append(RenderSettings.reflectionIntensity).Append(" ambient ").Append(RenderSettings.ambientMode).Append(" ").Append(RenderSettings.ambientLight).Append(" x").Append(RenderSettings.ambientIntensity).Append("; ");
            foreach (var rp in UnityEngine.Object.FindObjectsOfType<ReflectionProbe>())
                sb.Append("probe ").Append(rp.name).Append(" en ").Append(rp.enabled).Append(" ").Append(rp.mode).Append(" ").Append(rp.refreshMode).Append(" mask 0x").Append(rp.cullingMask.ToString("X")).Append(" imp ").Append(rp.importance).Append("; ");
            foreach (var fp in UnityEngine.Object.FindObjectsOfType<FlightReflectionProbe>())
                sb.Append("FlightReflectionProbe en ").Append(fp.enabled).Append(" rendering ").Append(get(fp, "rendering")).Append(" turnOff ").Append(get(fp, "turnOff")).Append("; ");
            foreach (var b in Resources.FindObjectsOfTypeAll<MonoBehaviour>())
            {
                if (b == null) continue;
                var n = b.GetType().Name;
                if (n == "CloudsPQS")
                {
                    var sphere = get(b, "sphere") as PQS;
                    var rv = get(b, "layerRaymarchedVolume"); var l2 = get(b, "layer2D");
                    sb.Append("CloudsPQS ").Append(b.name).Append(" en ").Append(b.isActiveAndEnabled).Append(" scaled ").Append(get(b, "scaled"))
                      .Append(" sphereActive ").Append(sphere != null ? sphere.isActive.ToString() : "-")
                      .Append(" rv ").Append(rv != null ? get(rv, "enabled") : "-").Append(" 2d ").Append(l2 != null ? get(l2, "enabled") : "-").Append("; ");
                }
                else if (n.Contains("RaymarchedVolumetricCloudsRenderer") || n == "SkyNode")
                    sb.Append(n).Append(" on ").Append(b.name).Append(" en ").Append(b.isActiveAndEnabled)
                      .Append(n == "SkyNode" ? " inScaled " + get(b, "inScaledSpace") : "").Append("; ");
            }
            return sb.ToString();
        }

        /// <summary>Mean colours of a sky band (top of the screen) and a ground/craft region (lower middle), from one capture.</summary>
        static Color[] lastRegions;
        IEnumerator RegionMeans()
        {
            yield return new WaitForEndOfFrame();
            var tex = ScreenCapture.CaptureScreenshotAsTexture();
            var px = tex.GetPixels32();
            int w = tex.width, h = tex.height;   // GetPixels rows start at the bottom
            Color Mean(int x0, int x1, int y0, int y1)
            {
                long r = 0, g = 0, b = 0; int n = 0;
                for (int y = y0; y < y1; y += 5) for (int x = x0; x < x1; x += 5) { var c = px[y * w + x]; r += c.r; g += c.g; b += c.b; n++; }
                return new Color(r / (255f * n), g / (255f * n), b / (255f * n));
            }
            lastRegions = new[] { Mean(w / 20, w * 19 / 20, h * 80 / 100, h * 97 / 100), Mean(w / 5, w * 4 / 5, h * 5 / 100, h * 45 / 100) };
            Destroy(tex);
        }
        static float ColDiff(Color a, Color b) => Mathf.Max(Mathf.Abs(a.r - b.r), Mathf.Max(Mathf.Abs(a.g - b.g), Mathf.Abs(a.b - b.b)));
        static string Rgb(Color c) => c.r.ToString("F3") + "," + c.g.ToString("F3") + "," + c.b.ToString("F3");

        IEnumerator FocusKsp()
        {
            var kspWin = FindWindow(null, "Kerbal Space Program");
            if (kspWin != IntPtr.Zero) { window = kspWin; SetForegroundWindow(kspWin); }
            yield return Wait(1, "focus");
        }

        /// <summary>Opens the hosted editor through the port's part menu (real right-click and click).</summary>
        IEnumerator OpenByMenu(string tag)
        {
            var port = Port();
            Cam(14, 0.3f, 2.2f);
            yield return Wait(2, "flight camera");
            var got = new List<string>();
            yield return PawButton(WorldToScreen, port.part, t => t.StartsWith("Design craft"), tag + " open", got);
            if (got.Count == 0 && !EditorHost.Hosting) { L("BF5 " + tag + ": no Design entry; opening directly"); port.DesignCraftHere(); }
            yield return WaitReady(tag);
        }

        /// <summary>Grab a part from the part list with a real click; then a real click on the list drops it (stock: deletes it).</summary>
        IEnumerator GrabFromList(string tag, bool[] ok)
        {
            var icon = FindObjectsOfType<KSP.UI.Screens.EditorPartIcon>().FirstOrDefault(i => i.gameObject.activeInHierarchy && !i.isGrey);
            ok[0] = false;
            if (icon == null) { L("BF5 " + tag + ": no part icon"); yield break; }
            var at = ScreenCenter(icon.gameObject);
            yield return OsClick(at, false);
            yield return Wait(1, "grab");
            ok[0] = EditorLogic.SelectedPart != null;
            L("BF5 " + tag + ": grabbed from the list: " + (EditorLogic.SelectedPart != null ? EditorLogic.SelectedPart.partInfo.name : "nothing") + "; locks [" + string.Join(", ", InputLockManager.lockStack.Keys.ToArray()) + "]");
            Shot("bf5-" + tag.Replace(' ', '-') + "-grabbed");
            yield return Wait(0.5f, "shot");
            if (EditorLogic.SelectedPart != null) { yield return OsClick(at, false); yield return Wait(1, "drop"); }
        }

        IEnumerator ExitAndEscape(string tag, bool[] ok)
        {
            var el = EditorLogic.fetch;
            // Escape menu inside the editor: real Escape opens it, real Escape closes it.
            yield return OsKey(KeyCode.Escape);
            yield return Wait(1.5f, "escape menu");
            bool open = PauseMenu.exists && PauseMenu.isOpen;
            Shot("bf5-" + tag.Replace(' ', '-') + "-escape");
            yield return Wait(0.5f, "shot");
            L("BF5 " + tag + ": escape menu open " + open + "; locks [" + string.Join(", ", InputLockManager.lockStack.Keys.ToArray()) + "]");
            yield return OsKey(KeyCode.Escape);
            yield return Wait(1.5f, "escape closed");
            bool closed = !(PauseMenu.exists && PauseMenu.isOpen);
            yield return OsClick(ScreenCenter(el.exitBtn.gameObject), false);
            float t = Time.realtimeSinceStartup;
            while (EditorHost.Hosting && Time.realtimeSinceStartup - t < 30) yield return null;
            ok[0] = open && closed; ok[1] = !EditorHost.Hosting;
            L("BF5 " + tag + ": escape closed again " + closed + "; Exit closed the editor " + ok[1]);
            yield return Wait(2, "closed");
        }

        IEnumerator Bugfix5(string yardCraft)
        {
            const string M = "BF5";
            var stockAnim = new AnimRef();
            var hostAnim = new AnimRef();
            var stockStage = new StageRef();

            // ---------------- stock VAB: animations, gizmos, and a 2-stage craft launched
            Step(M + " stock VAB");
            // Earlier suites can leave a craft on the pad: the launch would then stop at KSP's "launch site not clear" check.
            // Recover them first, the stock way (as the launch site dialog's Recover button does).
            // From flight, the craft on the pad are live vessels: leaving flight would save them back. Go to the Space Center first.
            if (HighLogic.LoadedScene != GameScenes.SPACECENTER)
            {
                HighLogic.LoadScene(GameScenes.SPACECENTER);
                yield return WaitScene(GameScenes.SPACECENTER);
                yield return Wait(3, "space center");
            }
            if (HighLogic.CurrentGame != null)
            {
                var fs = HighLogic.CurrentGame.flightState;
                // The same search KSP's launch-site check makes (ShipConstruction.FindVesselsLandedAt).
                var onPad = ShipConstruction.FindVesselsLandedAt(fs, "LaunchPad").ToList();
                L(M + " craft on the launch pad before the stock launch: [" + string.Join(", ", onPad.Select(x => x.vesselName).ToArray()) + "] (removed)");
                foreach (var pv in onPad) fs.protoVessels.Remove(pv);
                // Saved too: entering the editor from another scene reloads the game from the persistent save.
                if (onPad.Count > 0) GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            }
            stockEditorVisit = true;
            EditorDriver.StartEditor(EditorFacility.VAB);
            yield return WaitScene(GameScenes.EDITOR);
            yield return Wait(6, "editor");
            yield return FocusKsp();
            var gotIt = FindObjectsOfType<TMPro.TextMeshProUGUI>().FirstOrDefault(t => t.isActiveAndEnabled && t.text != null && t.text.Contains("Got it"));
            if (gotIt != null) { var btn = gotIt.GetComponentInParent<UnityEngine.UI.Button>(); ClickUi(btn != null ? btn.gameObject : gotIt.gameObject); yield return Wait(2, "dialog"); }
            var el = EditorLogic.fetch;
            if (EditorLogic.RootPart == null)
            {
                el.OnPartListIconTap(PartLoader.getPartInfoByName(TankName));
                yield return Wait(1, "held");
                MoveCursor(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f));
                for (int i = 0; i < 20; i++) yield return null;
                yield return OsClick(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f), false);
                yield return Wait(1, "root placed");
            }
            var root = EditorLogic.RootPart;
            var made = new List<Part>();
            yield return PickAndAttach(DecouplerName, h => StackNodes(h, "bottom", root, "top"), 0, made);
            var dec = made[0];
            yield return PickAndAttach(EngineName, h => StackNodes(h, "bottom", dec, "top"), 0, made);
            { var eng = made[0]; yield return PickAndAttach(ProbeName, h => StackNodes(h, "bottom", eng, "top"), 0, made); }
            // The leg on a side of the tank the camera sees (behind the tank, a right-click would hit the tank); the panel where the
            // gizmo drags reach it.
            var toCam = Vector3.ProjectOnPlane(EditorLogic.fetch.editorCamera.transform.position - root.transform.position, root.transform.up).normalized;
            yield return PickAndAttach(LegName, h => SurfaceOn(h, root, Vector3.Cross(root.transform.up, toCam)), 0, made);
            var leg = made[0];
            yield return PickAndAttach(PanelName, h => SurfaceOn(h, root, -root.transform.right), 0, made);
            var panel = made[0];
            yield return Wait(1, "staging list");
            stockStage.editorStages = Stages(el.ship.parts);
            L(M + " stock VAB ship " + EditorShip() + "; staging " + stockStage.editorStages);
            var cam = EditorLogic.fetch.editorCamera;
            Func<Vector3, Vector2> vab = w => cam.WorldToScreenPoint(w);
            yield return AnimationTest("stock", vab, leg, panel, stockAnim, "bf5-stock-");
            yield return GizmoTest("stock", vab, panel, stockAnim, "bf5-stock-");
            // Retract the leg and panel again (launched craft: the same parts as the hosted design's staging part).
            var tmp = new List<string>();
            yield return PawButton(vab, leg, t => t.Contains("Retract"), "stock leg retract", tmp);
            yield return PawButton(vab, panel, t => t.Contains("Retract"), "stock panel retract", tmp);
            el.ship.shipName = "BF5 stock stages";
            yield return OsClick(ScreenCenter(el.launchBtn.gameObject), false);
            // KSP's launch-site check can still find a craft on the pad (a save the editor reads): its dialog's own Recover
            // button clears it, as a player would, and Launch is clicked again.
            for (int retry = 0; retry < 3; retry++)
            {
                yield return Wait(5, "launch");
                if (HighLogic.LoadedScene != GameScenes.EDITOR) break;
                var pad = HighLogic.CurrentGame != null ? ShipConstruction.FindVesselsLandedAt(HighLogic.CurrentGame.flightState, "LaunchPad").Select(x => x.vesselName).ToArray() : new string[0];
                var buttons = FindObjectsOfType<TMPro.TextMeshProUGUI>().Where(t => t.isActiveAndEnabled && t.text != null).Select(t => t.text.Trim()).Where(t => t.Length > 0 && t.Length < 40).Distinct().ToArray();
                L(M + " still in the editor after Launch: pad craft [" + string.Join(", ", pad) + "]; texts [" + string.Join(" | ", buttons.Take(40).ToArray()) + "]");
                var rec = FindObjectsOfType<TMPro.TextMeshProUGUI>().FirstOrDefault(t => t.isActiveAndEnabled && t.text != null && t.text.IndexOf("Recover", StringComparison.OrdinalIgnoreCase) >= 0 && t.GetComponentInParent<UnityEngine.UI.Button>() != null);
                if (rec != null) { yield return OsClick(ScreenCenter(rec.GetComponentInParent<UnityEngine.UI.Button>().gameObject), false); yield return Wait(3, "recovered"); }
                // KSP launches right after its Recover button: nothing more to click then.
                if (HighLogic.LoadedScene != GameScenes.EDITOR || EditorLogic.fetch == null) break;
                // The recovery report that follows is closed with its own button.
                var done = FindObjectsOfType<TMPro.TextMeshProUGUI>().FirstOrDefault(t => t.isActiveAndEnabled && t.text != null && (t.text.Trim() == "Done" || t.text.Trim() == "OK") && t.GetComponentInParent<UnityEngine.UI.Button>() != null);
                if (done != null) { yield return OsClick(ScreenCenter(done.GetComponentInParent<UnityEngine.UI.Button>().gameObject), false); yield return Wait(2, "report closed"); }
                if (HighLogic.LoadedScene != GameScenes.EDITOR || EditorLogic.fetch == null) break;
                yield return OsClick(ScreenCenter(EditorLogic.fetch.launchBtn.gameObject), false);
            }
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
            yield return Wait(6, "settle");
            stockEditorVisit = false;
            yield return FocusKsp();
            var sv = FlightGlobals.ActiveVessel;
            yield return SpaceStaging("stock launch", sv, stockStage);
            Cam(12, 0.3f, 2.2f); yield return Wait(1, "cam");
            Shot("bf5-stock-launched-staged");
            yield return Wait(1, "shot");
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(3, "space center");

            // ---------------- hosted
            Step(M + " hosted");
            yield return LaunchYard(yardCraft);
            yield return FocusKsp();
            var yard = FlightGlobals.ActiveVessel;
            uint yardId = yard.persistentId;
            Cam(14, 0.3f, 2.2f);
            yield return Wait(2, "flight camera");
            string flightCams = CameraSet(), flightClouds = CloudSet();
            HideUI(true); yield return null; yield return null;
            for (int i = 0; i < 30; i++) yield return null;   // settled (the cloud renderer's temporal reprojection converges)
            yield return RegionMeans();
            var earlyRegions = lastRegions;
            // Flight keeps settling for a while after the launch (EVE's cloud shadows and light volume fade in, wet surfaces dry):
            // the reference is taken once flight itself no longer changes.
            for (int k = 0; k < 6; k++)
            {
                yield return new WaitForSecondsRealtime(3);
                yield return RegionMeans();
                L(M + " flight settling: ground " + Rgb(lastRegions[1]) + " (sky " + Rgb(lastRegions[0]) + ")");
                if (ColDiff(earlyRegions[1], lastRegions[1]) < 0.003f && k >= 1) break;
                earlyRegions = lastRegions;
            }
            var flightRegions = lastRegions;
            Shot("bf5-view-flight");
            L("BF5 visual mods (flight): " + VisualModState()); L("BF5 camera behaviours (flight): " + CameraBehaviours());
            yield return null; HideUI(false);
            yield return Wait(1, "shot");
            yield return OpenByMenu(M + " anim open");
            HideUI(true);
            // The same pose as the flight shot (the editor camera opens on the flight camera's pose), the build area hidden:
            // the hosted view must be pixel-for-pixel the flight view (sky, clouds, ground, craft), within a tolerance.
            DesignSession.Instance?.SetAreaVisible(false);
            for (int i = 0; i < 60; i++) yield return null;
            yield return RegionMeans();
            var hostRegions = lastRegions;
            EditorHost.IconLighting.Suspended = true;
            for (int i = 0; i < 30; i++) yield return null;
            yield return RegionMeans();
            EditorHost.IconLighting.Suspended = false;
            L(M + " view diag: icon lighting swap suspended: sky " + Rgb(lastRegions[0]) + " ground " + Rgb(lastRegions[1]));
            Shot("bf5-view-hosted-noarea");
            yield return null;
            DesignSession.Instance?.SetAreaVisible(true);
            yield return null; yield return null;
            {
                float sky = ColDiff(flightRegions[0], hostRegions[0]), ground = ColDiff(flightRegions[1], hostRegions[1]);
                L(M + " view diff: camera moved " + (EditorHost.OpenCamAfter - EditorHost.OpenCamBefore).magnitude.ToString("F2") + " m; sky flight " + Rgb(flightRegions[0]) + " hosted " + Rgb(hostRegions[0]) + "; ground flight " + Rgb(flightRegions[1]) + " hosted " + Rgb(hostRegions[1]));
                Check(sky < 0.015f && ground < 0.015f, M + " the hosted view looks like flight from the same pose (sky/clouds region diff " + sky.ToString("F3") + ", ground/craft region diff " + ground.ToString("F3") + ", tolerance 0.015)");
            }
            Shot("bf5-view-hosted");
            L("BF5 visual mods (hosted): " + VisualModState()); L("BF5 camera behaviours (hosted): " + CameraBehaviours());
            yield return Wait(1, "shot"); HideUI(false);
            string hostCams = CameraSet(), hostClouds = CloudSet();
            // Orbit the editor camera with a real right-drag and look again (a cloud pass left behind would show doubled).
            { var c = new Vector2(Screen.width * 0.6f, Screen.height * 0.5f); MoveCursor(c); for (int i = 0; i < 5; i++) yield return null; Button(RIGHTDOWN);
              for (int i = 1; i <= 30; i++) { MoveCursor(c + new Vector2(i * 8, 0)); yield return null; } Button(RIGHTUP); }
            yield return Wait(2, "orbit");
            HideUI(true); yield return null; yield return null;
            Shot("bf5-view-hosted-orbited");
            yield return Wait(1, "shot"); HideUI(false);
            Check(hostCams == flightCams && hostClouds == flightClouds,
                M + " the hosted view renders with flight's cameras and cloud renderers, once each (cameras flight [" + flightCams + "] hosted [" + hostCams + "]; clouds flight [" + flightClouds + "] hosted [" + hostClouds + "])");
            el = EditorLogic.fetch;
            var port = Port();
            yield return PickAndAttach(TankName, h => StackOn(h, EditorLogic.RootPart, port.DockingNode.referenceNode.id), 0, made);
            var tank = made[0];
            // The leg and the panel go on the two tank sides that face the camera best (a bigger docking port model, e.g.
            // ReStock's, or the tank itself can otherwise hide them from the mouse's ray).
            var toCamera = FlightCamera.fetch.mainCamera.transform.position - tank.transform.position;
            var sides = new[] { tank.transform.right, -tank.transform.right, tank.transform.forward, -tank.transform.forward }
                .OrderByDescending(d => Vector3.Dot(d, toCamera)).ToArray();
            yield return PickAndAttach(LegName, h => SurfaceOn(h, tank, sides[0]), 0, made);
            leg = made[0];
            yield return PickAndAttach(PanelName, h => SurfaceOn(h, tank, sides[1]), 0, made);
            panel = made[0];
            // The world stays frozen while the editor animates: UT, the yard's pose and resources.
            double ut0 = Planetarium.GetUniversalTime();
            var pos0 = yard.transform.position; var rot0 = yard.transform.rotation;
            var res0 = VesselResources(yard);
            yield return AnimationTest("hosted", WorldToScreen, leg, panel, hostAnim, "bf5-hosted-");
            yield return GizmoTest("hosted", WorldToScreen, panel, hostAnim, "bf5-hosted-");
            var res1 = VesselResources(yard);
            Check(EditorHost.WorldFrozen && Time.timeScale == 1f && Planetarium.GetUniversalTime() == ut0 && (yard.transform.position - pos0).magnitude < 1e-4f
                && Quaternion.Angle(rot0, yard.transform.rotation) < 1e-3f && res0.All(kv => Math.Abs(res1[kv.Key] - kv.Value) < 1e-9),
                M + " the world stays frozen while the editor runs on normal time (UT " + (Planetarium.GetUniversalTime() - ut0) + " s, yard moved " + (yard.transform.position - pos0).magnitude.ToString("F5")
                + " m, resources " + Fmt(res1) + ", timeScale " + Time.timeScale + ")");
            // The stock VAB is the reference: whatever it does when "Start Extended" is clicked (KSP's ModuleWheelDeployment snaps
            // a leg to its deployed pose in the editor), the hosted editor must do the same, measured the same way.
            // Compared by how long the meshes visibly move (frame counts depend on the frame rate, which differs between the
            // VAB and the hosted flight scene).
            Check(stockAnim.legClicked && hostAnim.legClicked && hostAnim.legEnd > 0.98f && stockAnim.legEnd > 0.98f
                    && Mathf.Abs(hostAnim.legSeconds - stockAnim.legSeconds) <= Mathf.Max(0.15f, stockAnim.legSeconds * 0.35f),
                M + " a landing leg set to 'Start Extended' moves exactly as in the stock VAB (meshes moving for hosted " + hostAnim.legSeconds.ToString("F2") + " s / " + hostAnim.legMoving
                + " frame(s), stock " + stockAnim.legSeconds.ToString("F2") + " s / " + stockAnim.legMoving + "; end hosted " + hostAnim.legEnd.ToString("F2") + ", stock " + stockAnim.legEnd.ToString("F2") + ")");
            Check(hostAnim.panelEnd > 0.5f && stockAnim.panelEnd > 0.5f && stockAnim.panelSeconds > 0.3f && Mathf.Abs(hostAnim.panelSeconds - stockAnim.panelSeconds) <= stockAnim.panelSeconds * 0.35f,
                M + " a solar panel set to extended plays its animation to Extended as in the VAB (meshes moving for hosted " + hostAnim.panelSeconds.ToString("F2") + " s / " + hostAnim.panelMoving
                + " frame(s), stock " + stockAnim.panelSeconds.ToString("F2") + " s / " + stockAnim.panelMoving + ")");
            Check(hostAnim.offsetVisible && stockAnim.offsetVisible && hostAnim.offsetMove > 0.05f && stockAnim.offsetMove > 0.05f,
                M + " key 2: the offset gizmo shows on the part and a real drag on a handle moves it, as in the VAB (hosted visible " + hostAnim.offsetVisible + " moved " + hostAnim.offsetMove.ToString("F3")
                + " m; stock visible " + stockAnim.offsetVisible + " moved " + stockAnim.offsetMove.ToString("F3") + " m)");
            Check(hostAnim.rotateVisible && stockAnim.rotateVisible && hostAnim.rotateTurn > 0.5f && stockAnim.rotateTurn > 0.5f,
                M + " key 3: the rotate gizmo shows on the part and a real drag on a ring turns it, as in the VAB (hosted visible " + hostAnim.rotateVisible + " turned " + hostAnim.rotateTurn.ToString("F1")
                + " deg; stock visible " + stockAnim.rotateVisible + " turned " + stockAnim.rotateTurn.ToString("F1") + " deg)");
            var ok = new bool[2];
            yield return ExitAndEscape(M + " anim session", ok);
            Check(ok[0] && ok[1], M + " first session: Escape opens and closes the menu, the real Exit button closes the editor");

            // ---------------- cycles: design, Begin, complete, release, stage, reopen
            for (int cycle = 1; cycle <= 2; cycle++)
            {
                string C = M + " cycle " + cycle;
                Step(C);
                foreach (var p in FlightGlobals.ActiveVessel.parts) if (p.Resources.Contains("Ore")) p.Resources["Ore"].amount = p.Resources["Ore"].maxAmount;
                yield return OpenByMenu(C + " open");
                yield return GrabFromList(C + " list", ok);
                Check(ok[0], C + ": a real click on the part list grabs a part (reopened editor not locked)");
                el = EditorLogic.fetch;
                port = Port();
                yield return PickAndAttach(TankName, h => StackOn(h, EditorLogic.RootPart, port.DockingNode.referenceNode.id), 0, made);
                tank = made[0];
                yield return PickAndAttach(DecouplerName, h => StackNodes(h, "bottom", tank, "top"), 0, made);
                yield return PickAndAttach(EngineName, h => StackNodes(h, "bottom", made[0], "top"), 0, made);
                yield return PickAndAttach(ProbeName, h => StackNodes(h, "bottom", made[0], "top"), 0, made);
                yield return Wait(1, "staging list");
                string editorStages = Stages(el.ship.parts);
                var s = DesignSession.Instance;
                s.Check();
                L(C + " design " + EditorShip() + "; editor staging " + editorStages + "; canBegin " + s.CanBegin + " [" + string.Join(" | ", s.BlockReasons.ToArray()) + "]");
                {
                    var es = UnityEngine.EventSystems.EventSystem.current;
                    var pe = new UnityEngine.EventSystems.PointerEventData(es) { position = ScreenCenter(el.launchBtn.gameObject) };
                    var hits = new List<UnityEngine.EventSystems.RaycastResult>();
                    es.RaycastAll(pe, hits);
                    L(C + " Begin button interactable " + el.launchBtn.interactable + ", under the cursor [" + string.Join(", ", hits.Take(4).Select(h => h.gameObject.name).ToArray()) + "], locks [" + string.Join(", ", InputLockManager.lockStack.Keys.ToArray()) + "], fsm " + el.EditorConstructionMode + ", selected " + (EditorLogic.SelectedPart != null));
                }
                yield return OsClick(ScreenCenter(el.launchBtn.gameObject), false);
                yield return WaitClosed(C + " begin");
                yield return Wait(1, "charge");
                var job = DesignSession.LastBegun;
                L(C + " job " + (job != null ? job.Describe() : "none"));
                if (job == null || job.State != JobState.Running) { Check(false, C + ": Begin made a running job"); yield break; }
                job.WorkDone = job.WorkRequired - 1e-6;
                ShipyardScenario.Instance.StepAll();
                float t0 = Time.realtimeSinceStartup;
                while ((ShipyardScenario.Instance.Jobs.Contains(job) || ShipyardSpawner.Busy) && Time.realtimeSinceStartup - t0 < 60) yield return null;
                L(C + " spawn: " + (ShipyardSpawner.Last != null ? ShipyardSpawner.Last.Message : "none"));
                port = Port();
                var attachedRoot = port.DockingNode.referenceNode.attachedPart;
                var merged = port.vessel;
                L(C + " attached: merged vessel '" + merged.vesselName + "' currentStage " + merged.currentStage + ", design stages " + Stages(merged.parts) + ", all stages [" + string.Join(",", merged.parts.Select(p => p.inverseStage.ToString()).ToArray()) + "]");
                string label = ReleaseLabel(port);
                var got = new List<string>();
                yield return PawButton(WorldToScreen, port.part, t => label != null && t == label, C + " release", got);
                yield return Wait(3, "release");
                var craft = attachedRoot != null ? attachedRoot.vessel : null;
                Check(craft != null && craft != merged, C + ": released through the port's '" + label + "' (real click)");
                if (craft == null || craft == merged) yield break;
                string craftStages = Stages(craft.parts);
                L(C + " released craft '" + craft.vesselName + "' currentStage " + craft.currentStage + ", stages " + craftStages + ", all [" + string.Join(",", craft.parts.Select(p => p.partInfo.name + "@" + p.inverseStage).ToArray()) + "]");
                Check(craftStages == editorStages, C + ": the released craft's stages are the editor staging list's (" + craftStages + " vs " + editorStages + ")");
                FlightGlobals.SetActiveVessel(craft);
                yield return Wait(3, "switch");
                var hs = new StageRef();
                yield return SpaceStaging(C + " released", craft, hs);
                Shot("bf5-cycle" + cycle + "-staged");
                yield return Wait(1, "shot");
                Check(hs.perPress.SequenceEqual(stockStage.perPress),
                    C + ": real spacebar presses stage the released craft as the same craft launched from the stock VAB (hosted [" + string.Join(" | ", hs.perPress.ToArray()) + "], stock [" + string.Join(" | ", stockStage.perPress.ToArray()) + "])");
                // Clean up the released craft so the build area is free again; back to the construction craft.
                var yv = FlightGlobals.Vessels.FirstOrDefault(v => v.persistentId == yardId);
                FlightGlobals.SetActiveVessel(yv);
                yield return Wait(3, "switch back");
                foreach (var v in FlightGlobals.Vessels.Where(v => v != yv && v.loaded && v.vesselType != VesselType.Flag && v.parts.Any(p => p.partInfo.name == EngineName || p.partInfo.name == DecouplerName || p.partInfo.name == TankName)).ToList())
                    v.Die();
                yield return Wait(3, "cleanup");
            }
            // ---------------- reopen after two cycles: list, Escape menu, Exit
            Step(M + " reopen");
            yield return OpenByMenu(M + " reopen");
            yield return GrabFromList(M + " reopen list", ok);
            Check(ok[0], M + " after 2 build/release cycles: a real click on the part list grabs a part");
            yield return ExitAndEscape(M + " reopen", ok);
            Check(ok[0] && ok[1], M + " after 2 build/release cycles: Escape opens and closes the menu and the real Exit button closes the editor");
            L(M + " results:\n  " + string.Join("\n  ", m4Results.ToArray()));
        }
    }
}
