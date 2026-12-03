using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using KSPShipyard;
using UnityEngine;

// Bug-fix pass 32 (0.1.29, PLAN §14 phase 2): a Volumetric Asteroids rock with a tunnel dug into it, grappled on the docked
// side, is refitted: the design shows the dug shape (a ray into the tunnel goes past where stock's rock would be), a part
// surface-attaches to the tunnel wall, Begin and completion bring the rock back with the same digs file, mass and ore, and a
// second refit's Begin + Cancel does too. VA is reached by reflection (soft dependency).
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        static string Bf32Spec() { var f = Path.Combine(KSPUtil.ApplicationRootPath, "shipyard-dev-bf32"); return File.Exists(f) ? File.ReadAllText(f).Trim() : null; }

        static PartModule Va(Part p) => p?.Modules.Cast<PartModule>().FirstOrDefault(m => m.GetType().FullName == "VolumetricAsteroids.ModuleVolumetricAsteroid");
        static T VaGet<T>(PartModule m, string prop) { var v = m?.GetType().GetProperty(prop)?.GetValue(m, null); return v is T t ? t : default(T); }
        static string DigDir => Path.Combine(KSPUtil.ApplicationRootPath, "saves", HighLogic.SaveFolder, "VolumetricAsteroids");
        static string[] DigFiles() => Directory.Exists(DigDir) ? Directory.GetFiles(DigDir).Select(Path.GetFileName).OrderBy(x => x).ToArray() : new string[0];

        static bool VaDig(PartModule m, Vector3 from, Vector3 to, double r)
        {
            var d3 = m.GetType().Assembly.GetTypes().Concat(AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name == "VolumetricAsteroids.Core").SelectMany(a => a.GetTypes()))
                .First(t => t.Name == "Double3");
            object D(Vector3 v) => Activator.CreateInstance(d3, (double)v.x, (double)v.y, (double)v.z);
            return (bool)m.GetType().GetMethod("DigCapsule").Invoke(m, new[] { D(from), D(to), (object)r });
        }

        /// <summary>Distance along a ray to the first collider of this part, or -1.</summary>
        static float HitOn(Part p, Vector3 origin, Vector3 dir, float max)
        {
            var hits = Physics.RaycastAll(origin, dir, max, ~0, QueryTriggerInteraction.Ignore).Where(h => h.collider.GetComponentInParent<Part>() == p).OrderBy(h => h.distance).ToList();
            return hits.Count > 0 ? hits[0].distance : -1;
        }

        static object SurfaceFrom(Part held, Part parent, Vector3 origin, Vector3 dir)
        {
            var hits = Physics.RaycastAll(origin, dir, 30f, ~0, QueryTriggerInteraction.Ignore).Where(h => h.collider.GetComponentInParent<Part>() == parent).OrderBy(h => h.distance).ToList();
            if (hits.Count == 0) throw new Exception("no wall from " + origin + " along " + dir);
            var hit = hits[0];
            var rot = Quaternion.LookRotation(hit.normal, parent.transform.rotation * Vector3.up) * Quaternion.LookRotation(held.srfAttachNode.orientation, Vector3.up);
            var pos = hit.point - rot * held.attRotation * held.srfAttachNode.position;
            return MakeAttachment(held, parent, AttachModes.SRF_ATTACH, held.srfAttachNode, null, pos, rot);
        }


        static string PartState(Part p, Part rock)
        {
            if (p == null) return "gone";
            var rs = p.GetComponentsInChildren<Renderer>().Where(r => r.enabled && !(r is ParticleSystemRenderer)).ToList();
            return "at " + p.transform.position.ToString("F2") + " (rock-local " + rock.transform.InverseTransformPoint(p.transform.position).ToString("F2") + "), parent " + (p.parent != null ? p.parent.partInfo.name : "-")
                + ", tr parent " + (p.transform.parent != null ? p.transform.parent.name : "-") + ", attPos " + p.attPos.ToString("F2") + " attPos0 " + p.attPos0.ToString("F2")
                + ", active " + p.gameObject.activeInHierarchy + ", renderers " + rs.Count + " visible " + rs.Count(r => r.isVisible) + ", in ship " + EditorLogic.fetch.ship.parts.Contains(p);
        }

        /// <summary>Real keys, a real click on a part on the rock and a real drag on the offset, then the rotate gizmo's handle:
        /// the part stays where the drag put it (a few metres at most), attached to the rock and drawn.</summary>
        IEnumerator Bf32Gizmos(Part p, Part rock, string M)
        {
            var el = EditorLogic.fetch;
            var cam = el.editorCamera;
            var vab = EditorCamera.Instance.GetComponent<VABCamera>();
            // aim: the part as pivot, a heading from which the click ray reaches the part first
            bool seen = false;
            for (int h = 0; h < 12 && !seen; h++)
            {
                if (vab != null) { vab.PlaceCamera(EditorHost.Frame.InverseTransformPoint(PartPoint(p)), 10f); vab.camHdg = h * Mathf.PI / 6; vab.camPitch = 0.3f; }
                for (int i = 0; i < 20; i++) yield return null;
                var sp = cam.WorldToScreenPoint(PartPoint(p));
                seen = sp.z > 0 && Physics.Raycast(cam.ScreenPointToRay(sp), out var hit, 1000f, LayerUtil.DefaultEquivalent) && hit.collider.GetComponentInParent<Part>() == p;
            }
            L(M + " gizmo: camera sees " + p.partInfo.name + " " + seen + "; " + PartState(p, rock));
            Check(seen, M + ": the camera has the part on the rock in view, the mouse reaches it");
            if (!seen) yield break;
            Func<Vector3, Vector2> toScreen = w => cam.WorldToScreenPoint(w);
            foreach (var kind in new[] { "gizmoOffset", "gizmoRotate" })
            {
                yield return FocusKsp();
                yield return OsKey(kind == "gizmoOffset" ? KeyCode.Alpha2 : KeyCode.Alpha3);
                yield return Wait(0.5f, "mode");
                yield return OsClick(toScreen(PartPoint(p)), false);
                yield return Wait(1, "gizmo");
                var g = Gizmo(kind);
                L(M + " " + kind + ": selected " + (EditorLogic.SelectedPart != null ? EditorLogic.SelectedPart.partInfo.name : "-") + ", gizmo " + GizmoInfo(g));
                Check(g != null && EditorLogic.SelectedPart == p, M + ": " + kind + " attaches to the part on the rock");
                if (g == null) continue;
                Vector2 c0 = toScreen(g.transform.position);
                var mc = Camera.allCameras.FirstOrDefault(c => c.name == "markerCam" && c.enabled);
                Vector2? grab = null;
                // every screen point on a handle; grab the handle that covers the most screen (an arrow seen end-on is a few
                // pixels), at its middle point
                var onHandle = new Dictionary<Collider, List<Vector2>>();
                if (mc != null)
                    for (float rad = 20; rad < 500; rad += 8)
                        for (int a = 0; a < 48; a++)
                        {
                            var sp = c0 + new Vector2(Mathf.Cos(a * Mathf.PI / 24), Mathf.Sin(a * Mathf.PI / 24)) * rad;
                            if (Physics.Raycast(mc.ScreenPointToRay(sp), out var hit, 10000f, 1 << g.gameObject.layer) && hit.collider.transform.IsChildOf(g.transform))
                            { if (!onHandle.TryGetValue(hit.collider, out var lst)) onHandle[hit.collider] = lst = new List<Vector2>(); lst.Add(sp); }
                        }
                if (onHandle.Count > 0)
                {
                    var best = onHandle.OrderByDescending(kv => kv.Value.Count).First();
                    var pts = best.Value.OrderBy(q => (q - c0).magnitude).ToList();
                    grab = pts[pts.Count / 2];
                    L(M + " " + kind + ": handles under the cursor " + string.Join(", ", onHandle.Select(kv => kv.Key.name + " " + kv.Value.Count)) + "; grab " + best.Key.name + " at " + grab.Value.ToString("F0"));
                }
                if (grab == null) { Check(false, M + ": " + kind + ": a handle under the cursor"); continue; }
                var pos0 = p.transform.position; var rot0 = p.transform.rotation;
                var radial = (grab.Value - c0).normalized;
                var to = kind == "gizmoOffset" ? grab.Value + radial * 40f : grab.Value + new Vector2(-radial.y, radial.x) * 120f;
                yield return OsDrag(grab.Value, to);
                var pos1 = p.transform.position; var rot1 = p.transform.rotation;
                L(M + " " + kind + " drag: moved " + (pos1 - pos0).magnitude.ToString("F3") + " m, turned " + Quaternion.Angle(rot0, rot1).ToString("F1") + " deg; " + PartState(p, rock));
                yield return OsKey(KeyCode.Alpha1);
                yield return Wait(2, "settle");
                p = el.ship.parts.FirstOrDefault(x => x != null && x.craftID == p.craftID) ?? p;
                var pos2 = p.transform.position;
                var sp2 = cam.WorldToScreenPoint(PartPoint(p));
                bool drawn = p.GetComponentsInChildren<Renderer>().Any(r => r.enabled && r.isVisible);
                L(M + " " + kind + " after: " + PartState(p, rock) + "; moved since the drag " + (pos2 - pos1).magnitude.ToString("F3") + " m, on screen " + sp2.ToString("F0"));
                Shot("bf32-" + kind);
                yield return Wait(0.5f, "shot");
                float moved = (pos2 - pos0).magnitude, turned = Quaternion.Angle(rot0, p.transform.rotation);
                bool didIt = kind == "gizmoOffset" ? moved > 0.05f && moved < 5f : turned > 3f && moved < 2f;
                Check(didIt && (pos2 - pos1).magnitude < 0.01f && p.parent == rock && el.ship.parts.Contains(p) && drawn && sp2.z > 0,
                    M + ": " + kind + " drag on the part on the rock: " + (kind == "gizmoOffset" ? "moved " + moved.ToString("F2") + " m" : "turned " + turned.ToString("F1") + " deg") + ", stays there, attached to the rock, drawn");
            }
        }

        static void EnsureLive(PartModule va, Vector3 dirL)
        {
            var col = va.GetType().GetProperty("Collision").GetValue(va, null);
            var ensure = col.GetType().GetMethod("Ensure");
            var dt = ensure.GetParameters()[0].ParameterType;
            double ext = (double)va.GetType().GetProperty("Extent").GetValue(va, null);
            for (double r = 0; r <= ext + 4; r += 2)
            {
                var p = dirL * (float)r;
                ensure.Invoke(col, new object[] { Activator.CreateInstance(dt, (double)p.x, (double)p.y, (double)p.z), 4.0 });
            }
        }

        IEnumerator WaitShown(PartModule m, string what)
        {
            float t0 = Time.realtimeSinceStartup;
            while (m != null && !VaGet<bool>(m, "Shown") && Time.realtimeSinceStartup - t0 < 90) yield return null;
            yield return Wait(3, what);
        }

        IEnumerator Bugfix32Save(string spec)
        {
            const string M = "BF32";
            var a = spec.Split('|');
            Step(M + " load " + a[0] + "/" + a[1]);
            yield return new WaitForSeconds(5);
            HighLogic.SaveFolder = a[0];
            var game = GamePersistence.LoadGame(a[1], a[0], true, false);
            if (game == null) throw new Exception("could not load " + a[0] + "/" + a[1]);
            HighLogic.CurrentGame = game;
            FlightDriver.StartAndFocusVessel(game, game.flightState.activeVesselIdx);
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
            yield return Wait(10, "settle");
            yield return FocusKsp();
            var port = Port();
            var rock = port?.vessel.parts.FirstOrDefault(p => p.FindModuleImplementing<ModuleAsteroid>() != null);
            var va = Va(rock);
            Check(port != null && rock != null && va != null, M + ": the save loads with a Volumetric Asteroids rock grappled");
            if (va == null) yield break;
            yield return WaitShown(va, "VA shown");
            Check(VaGet<bool>(va, "Shown"), M + ": VA's surface is shown (" + VaGet<string>(va, "Error") + ")");

            // ---------------- the dig: a tunnel 8 m deep, 2.5 m radius, from the side away from the claw
            Step(M + " dig");
            var claw = port.vessel.parts.First(p => p.FindModuleImplementing<ModuleGrappleNode>() != null);
            var c = rock.transform.position;
            var away = (c - claw.transform.position).normalized;
            var side = Vector3.Cross(away, rock.transform.up).normalized;
            if (side.sqrMagnitude < 0.1f) side = Vector3.Cross(away, Vector3.right).normalized;
            // far: start rays beyond the rock whatever its size (the fixture is a 1 km rock)
            float far = (float)(double)va.GetType().GetProperty("Extent").GetValue(va, null) + 20f;
            L(M + ": rock extent " + (far - 20).ToString("F1") + " m");
            // the rock is 30 m out: VA streams the live rock's colliders only near craft, so have it build them along the axis
            EnsureLive(va, rock.transform.InverseTransformDirection(side));
            float stockHit = HitOn(rock, c + side * far, -side, far * 2);
            float surfR = far - stockHit;
            L(M + ": surface " + surfR.ToString("F2") + " m from the centre along the tunnel's axis");
            var sideL = rock.transform.InverseTransformDirection(side);
            bool dug = VaDig(va, sideL * (surfR + 2), sideL * (surfR - 8), 2.5);
            yield return Wait(6, "dug");
            GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            yield return Wait(2, "saved");
            EnsureLive(va, sideL);
            float dugHit = HitOn(rock, c + side * far, -side, far * 2);
            string digs0 = VaGet<string>(va, "DigsName");
            var files0 = DigFiles();
            L(M + ": dig " + dug + ", ray hit " + stockHit.ToString("F2") + " -> " + dugHit.ToString("F2") + ", digs " + digs0 + ", files [" + string.Join(", ", files0) + "]");
            Check(dug && dugHit > stockHit + 5 && digs0 != null && files0.Contains(digs0), M + ": the tunnel is dug and saved");
            if (digs0 == null) yield break;
            byte[] bytes0 = File.ReadAllBytes(Path.Combine(DigDir, digs0));
            var rock0 = Rock(rock);
            L(M + ": rock before " + Desc(rock0));
            FlightCamera.fetch.SetTargetPart(port.part);
            Cam(60, 0.2f, 2.2f);
            yield return Wait(1, "cam");
            Shot("bf32-dug");
            yield return Wait(0.5f, "shot");

            void SameDigs(Part r, string when)
            {
                var m = Va(r);
                string d = VaGet<string>(m, "DigsName");
                var files = DigFiles();
                bool sameBytes = d != null && File.Exists(Path.Combine(DigDir, d)) && File.ReadAllBytes(Path.Combine(DigDir, d)).SequenceEqual(bytes0);
                var rs = Rock(r);
                L(M + " " + when + ": digs " + d + ", files [" + string.Join(", ", files) + "], " + Desc(rs));
                Check(d == digs0 && sameBytes && files.Length == files0.Length && files.SequenceEqual(files0), M + ": " + when + " the rock names the same digs file, unchanged, no other file appeared or went");
                Check(SameRock(rock0, rs), M + ": " + when + " the rock's mass and ore are unchanged (" + Desc(rock0) + " -> " + Desc(rs) + ")");
            }

            // ---------------- refit 1
            Step(M + " refit");
            var made = new List<Part>();
            float t0;
            yield return Bf29Click(port, t => t.StartsWith("Refit"), M + " open");
            yield return WaitReady(M + " open");
            var ds = DesignSession.Instance;
            var el = EditorLogic.fetch;
            var st = ds?.Refit;
            Check(EditorHost.Hosting && st != null, M + ": the refit opens");
            if (st == null) yield break;
            var dRock = el.ship.parts.FirstOrDefault(p => p.partInfo.name == "PotatoRoid");
            Check(dRock != null && st.IsFrozen(dRock), M + ": the rock is in the design, frozen");
            if (dRock == null) yield break;
            var shape = dRock.GetComponent<DesignRock>();
            t0 = Time.realtimeSinceStartup;
            while (shape != null && !shape.Finished && Time.realtimeSinceStartup - t0 < 60) yield return null;
            Check(shape != null && shape.Surface != null && shape.Collision != null && shape.Finished && shape.Wanted > 0,
                M + ": VA shows the rock on the design's rock and has built its colliders inside the build area (" + (shape != null ? shape.Done + "/" + shape.Wanted : "none") + ")");
            {
                var vc = dRock.GetComponentsInChildren<Collider>(true).Where(cc => cc.transform.GetComponentsInParent<Transform>(true).Any(tt => tt.name == DesignRock.CollisionName)).ToList();
                L(M + ": design VA colliders " + vc.Count + ", enabled " + vc.Count(cc => cc.enabled && cc.gameObject.activeInHierarchy) + ", layers [" + string.Join(",", vc.Select(cc => cc.gameObject.layer).Distinct().Select(x => x.ToString()).ToArray())
                    + "], first bounds " + (vc.Count > 0 ? vc[0].bounds.center + "/" + vc[0].bounds.size : "-") + ", rock at " + dRock.transform.position + ", autoSync " + Physics.autoSyncTransforms);
            }
            var dSide = dRock.transform.TransformDirection(sideL);
            var dc = dRock.transform.position;
            float dHit = HitOn(dRock, dc + dSide * far, -dSide, far * 2);
            L(M + ": design rock dug shape " + (shape != null && shape.Surface != null ? "by VA" : "none") + ", ray into the tunnel hits at " + dHit.ToString("F2") + " (live dug " + dugHit.ToString("F2") + ", stock " + stockHit.ToString("F2") + ")");
            Check(shape != null && dHit > stockHit + 5 && Math.Abs(dHit - dugHit) < 1.5f, M + ": the design shows the dug shape (the ray into the tunnel goes past stock's surface)");
            Cam(60, 0.2f, 2.2f);
            yield return Wait(1, "cam");
            Shot("bf32-design");
            yield return Wait(0.5f, "shot");
            // a part on the tunnel's wall, 4 m inside
            var inside = dc + dSide * (surfR - 4);
            var wallDir = Vector3.Cross(dSide, dRock.transform.up).normalized;
            if (wallDir.sqrMagnitude < 0.1f) wallDir = Vector3.Cross(dSide, Vector3.right).normalized;
            Exception ex = null;
            var attach = PickAndAttach(Bf31Srf, h => SurfaceFrom(h, dRock, inside, wallDir), 0, made);
            while (true)
            {
                try { if (!attach.MoveNext()) break; }
                catch (Exception e) { ex = e; break; }
                yield return attach.Current;
            }
            var dNew = made.FirstOrDefault();
            float depth = dNew != null ? Vector3.Dot(dNew.transform.position - dc, dSide) : 0;
            L(M + ": attach " + (ex != null ? "failed: " + ex.Message : "ok") + ", part " + (dNew != null ? "at depth " + depth.ToString("F2") + " (surface " + surfR.ToString("F2") + ")" : "none"));
            Check(ex == null && dNew != null && dNew.parent == dRock && dNew.attachMode == AttachModes.SRF_ATTACH && !st.IsFrozen(dNew) && depth < surfR - 2,
                M + ": a part surface-attaches to the tunnel's wall inside the rock and is free");
            // ---------------- undo/redo: the rock stays drawn every frame; angle snap is off over the rock
            {
                Func<int> drawn = () =>
                {
                    int n = 0;
                    foreach (var p in EditorLogic.fetch.ship.parts)
                        if (p != null && RockParts.IsRock(p)) n += p.GetComponentsInChildren<MeshRenderer>(false).Count(r => r.enabled && r.GetComponent<MeshFilter>()?.sharedMesh != null && r.GetComponent<MeshFilter>().sharedMesh.vertexCount > 0);
                    foreach (var g in UnityEngine.Object.FindObjectsOfType<RockGhost>()) n += g.GetComponentsInChildren<MeshRenderer>(false).Count(r => r.enabled);
                    return n;
                };
                foreach (var key in new byte[] { (byte)'Z', (byte)'Y' })
                {
                    yield return FocusKsp();
                    int before = el.ship.parts.Count, empty = 0, frames = 0;
                    keybd_event(0x11, 0, 0, UIntPtr.Zero);
                    yield return null;
                    keybd_event(key, 0, 0, UIntPtr.Zero);
                    for (int i = 0; i < 3; i++) { yield return null; frames++; if (drawn() == 0) empty++; }
                    keybd_event(key, 0, 2, UIntPtr.Zero);
                    keybd_event(0x11, 0, 2, UIntPtr.Zero);
                    t0 = Time.realtimeSinceStartup;
                    while (Time.realtimeSinceStartup - t0 < 6) { yield return null; frames++; if (drawn() == 0) empty++; }
                    string what = key == 'Z' ? "undo" : "redo";
                    L(M + ": " + what + ": parts " + before + " -> " + el.ship.parts.Count + ", frames without the rock drawn " + empty + "/" + frames);
                    Check(el.ship.parts.Count != before && empty == 0, M + ": " + what + " (ctrl+" + (char)key + ") changes the design and the rock stays drawn every frame (" + empty + " empty frame(s))");
                }
                dRock = el.ship.parts.FirstOrDefault(p => p.partInfo.name == "PotatoRoid");
                shape = dRock?.GetComponent<DesignRock>();
                t0 = Time.realtimeSinceStartup;
                while (shape != null && !shape.Finished && Time.realtimeSinceStartup - t0 < 60) yield return null;
                Check(dRock != null && st.IsFrozen(dRock) && shape != null && shape.Surface != null && shape.Finished, M + ": after undo/redo the rock is frozen and VA shows it with colliders");
                dc = dRock != null ? dRock.transform.position : dc;
                // snap: the editor's hit on the rock turns snap off, on another part it stays
                bool was = GameSettings.VAB_USE_ANGLE_SNAP;
                GameSettings.VAB_USE_ANGLE_SNAP = true;
                var hitF = AccessTools.Field(typeof(EditorLogic), "hit");
                bool onRock = true, onOther = false;
                if (dRock != null && Physics.Raycast(dc + dSide * far, -dSide, out var rh, far * 2, LayerUtil.DefaultEquivalent)) { hitF.SetValue(el, rh); onRock = RockParts.SnapHere(el); }
                var other = el.ship.parts.FirstOrDefault(p => !RockParts.IsRock(p) && p.GetComponentInChildren<Collider>() != null);
                if (other != null)
                {
                    var oc = other.GetComponentsInChildren<Collider>().First(cc => !cc.isTrigger);
                    var o = oc.bounds.center + Vector3.up * 50;
                    if (oc.Raycast(new Ray(o, Vector3.down), out var rh2, 100)) { hitF.SetValue(el, rh2); onOther = RockParts.SnapHere(el); }
                }
                GameSettings.VAB_USE_ANGLE_SNAP = was;
                var patched = Harmony.GetPatchInfo(AccessTools.Method(typeof(EditorLogic), "checkAttach"));
                Check(!onRock && onOther && patched != null && patched.Transpilers.Count > 0, M + ": angle snap is skipped over the rock (snap on rock " + onRock + ", on " + (other?.partInfo.name ?? "-") + " " + onOther + ")");
            }
            // ---------------- a part on the rock's far side: more than 30 m from every other part, inside the build area
            // (VA streams the live rock's colliders only within about 30 m of craft; the design's must exist all over the area)
            Part farPart = null;
            {
                var dClaw = el.ship.parts.FirstOrDefault(p => p.FindModuleImplementing<ModuleGrappleNode>() != null);
                var dAway0 = ((dc - (dClaw != null ? dClaw.transform.position : el.ship.parts[0].transform.position))).normalized;
                ds.Port.GetFrame(out var fp, out var fr);
                // the straight far side of a small rock; on a rock bigger than the area, the first direction (fixed seed) whose
                // wall is inside the area and > 30 m from every other part
                var rng = new System.Random(32);
                Vector3 dAway = dAway0, farPt = dc, livePt = dc; float farHit = -1, nearest = 0; int liveCol = 0; bool inArea = false;
                for (int tryN = 0; tryN < 400; tryN++)
                {
                    dAway = tryN == 0 ? dAway0 : new Vector3((float)rng.NextDouble() * 2 - 1, (float)rng.NextDouble() * 2 - 1, (float)rng.NextDouble() * 2 - 1).normalized;
                    farHit = HitOn(dRock, dc + dAway * far, -dAway, far * 2);
                    farPt = dc + dAway * (far - farHit);
                    livePt = rock.transform.TransformPoint(dRock.transform.InverseTransformPoint(farPt));
                    nearest = float.MaxValue;
                    foreach (var v in FlightGlobals.VesselsLoaded) foreach (var p in v.parts) if (p != rock) nearest = Math.Min(nearest, (p.transform.position - livePt).magnitude);
                    liveCol = rock.GetComponentsInChildren<Collider>(false).Count(cc => cc.enabled && cc is MeshCollider && cc.bounds.SqrDistance(livePt) < 1f);
                    inArea = ds.Volume != null && ds.Volume.Contains(BuildAreaCollector.ToVec3(Matrix4x4.TRS(fp, fr, Vector3.one).inverse.MultiplyPoint3x4(farPt)), 0);
                    if (farHit > 0 && nearest > 30 && inArea) { L(M + ": far side direction found after " + tryN + " tries"); break; }
                }
                L(M + ": far side: design ray hits " + (farHit > 0 ? (far - farHit).ToString("F2") + " m from the centre" : "nothing") + ", nearest other part " + nearest.ToString("F1") + " m, live rock colliders there " + liveCol + ", in the area " + inArea);
                Check(farHit > 0 && nearest > 30 && inArea, M + ": the design rock has a wall on its far side, > 30 m from every other part, inside the build area");
                ex = null;
                var attach2 = PickAndAttach(Bf31Srf, h => SurfaceFrom(h, dRock, farPt + dAway * 5, -dAway), 0, made);
                while (true)
                {
                    try { if (!attach2.MoveNext()) break; }
                    catch (Exception e) { ex = e; break; }
                    yield return attach2.Current;
                }
                farPart = made.FirstOrDefault(); // PickAndAttach clears the list
                float farDist = farPart != null ? Vector3.Dot(farPart.transform.position - dc, dAway) : 0;
                L(M + ": far attach " + (ex != null ? "failed: " + ex.Message : "ok") + ", part " + (farPart != null ? "at " + farDist.ToString("F2") + " m along the far axis" : "none"));
                Check(ex == null && farPart != null && farPart.parent == dRock && farPart.attachMode == AttachModes.SRF_ATTACH && !st.IsFrozen(farPart) && farDist > (far - farHit) - 1,
                    M + ": a part surface-attaches on the rock's far side and is free");
                if (farPart != null) yield return Bf32Gizmos(farPart, dRock, M);
            }
            ds.Check();
            yield return Wait(1, "checked");
            L(M + ": cost added " + ds.Cost.Added + ", reasons [" + string.Join(" | ", ds.BlockReasons.ToArray()) + "]");
            Shot("bf32-attached");
            yield return Wait(0.5f, "shot");
            yield return FocusKsp();
            yield return OsClick(ScreenCenter(el.launchBtn.gameObject), false);
            yield return WaitClosed(M + " begin");
            yield return Wait(3, "charged");
            var job = DesignSession.LastBegun;
            Check(job != null && job.Refit && job.State == JobState.Running, M + ": Begin starts the refit job (" + job?.Describe() + ")");
            if (job == null || !job.Refit) yield break;
            job.WorkDone = job.WorkRequired;
            ShipyardScenario.Instance.StepAll();
            t0 = Time.realtimeSinceStartup;
            while ((ShipyardSpawner.Busy || ShipyardScenario.Instance.Jobs.Contains(job)) && Time.realtimeSinceStartup - t0 < 60) yield return null;
            yield return Wait(5, "spawned");
            var res = ShipyardSpawner.Last.Parts.Where(p => p != null).ToList();
            var nRock = res.FirstOrDefault(p => p.partInfo.name == "PotatoRoid");
            var nSrf = res.FirstOrDefault(p => p.partInfo.name == Bf31Srf);
            Check(ShipyardSpawner.Last.Ok && nRock != null && nSrf != null && nSrf.parent == nRock, M + ": the refitted ship spawns with the rock and the part on its tunnel wall");
            Check(res.Count(p => p.partInfo.name == Bf31Srf && p.parent == nRock) == 2, M + ": both parts on the rock (tunnel wall and far side) spawn");
            if (nRock == null) yield break;
            yield return WaitShown(Va(nRock), "VA shown again");
            GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            yield return Wait(2, "saved");
            SameDigs(nRock, "after completion");
            EnsureLive(Va(nRock), sideL);
            float nHit = HitOn(nRock, nRock.transform.position + nRock.transform.TransformDirection(sideL) * far, -nRock.transform.TransformDirection(sideL), far * 2);
            Check(Math.Abs(nHit - dugHit) < 1.5f, M + ": after completion the tunnel is there (ray " + nHit.ToString("F2") + ")");
            Cam(60, 0.2f, 2.2f);
            yield return Wait(1, "cam");
            Shot("bf32-refitted");
            yield return Wait(0.5f, "shot");

            // ---------------- refit 2: remove the part, Begin, Cancel
            Step(M + " refit 2");
            yield return Bf29Click(port, t => t.StartsWith("Refit"), M + " open 2");
            yield return WaitReady(M + " open 2");
            ds = DesignSession.Instance; el = EditorLogic.fetch; st = ds?.Refit;
            if (st == null) { Check(false, M + ": the second refit opens"); yield break; }
            dRock = el.ship.parts.FirstOrDefault(p => p.partInfo.name == "PotatoRoid");
            var dSrf = el.ship.parts.FirstOrDefault(p => p.partInfo.name == Bf31Srf);
            Check(dRock != null && dRock.GetComponent<DesignRock>() != null && dRock.GetComponent<DesignRock>().Surface != null && dSrf != null && !st.IsFrozen(dSrf), M + ": the second refit shows the dug rock and the free part on the wall");
            if (dSrf != null)
                typeof(EditorLogic).GetMethod("deletePart", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public).Invoke(el, new object[] { dSrf, false, true });
            yield return Wait(1, "delete");
            ds.Check();
            yield return FocusKsp();
            yield return OsClick(ScreenCenter(el.launchBtn.gameObject), false);
            yield return WaitClosed(M + " begin 2");
            yield return Wait(3, "begun");
            job = DesignSession.LastBegun;
            Check(job != null && job.Refit && job.State == JobState.Running, M + ": the second refit begins");
            if (job == null || !job.Refit) yield break;
            port.CancelConstruction();
            yield return Wait(2, "cancel");
            t0 = Time.realtimeSinceStartup;
            while ((ShipyardSpawner.Busy || ShipyardScenario.Instance.Jobs.Contains(job)) && Time.realtimeSinceStartup - t0 < 60) yield return null;
            yield return Wait(5, "restored");
            res = ShipyardSpawner.Last.Parts.Where(p => p != null).ToList();
            nRock = res.FirstOrDefault(p => p.partInfo.name == "PotatoRoid");
            nSrf = res.FirstOrDefault(p => p.partInfo.name == Bf31Srf);
            Check(!ShipyardScenario.Instance.Jobs.Contains(job) && nRock != null && nSrf != null && nSrf.parent == nRock, M + ": Cancel brings the ship back with the part on the wall");
            if (nRock == null) yield break;
            yield return WaitShown(Va(nRock), "VA shown after cancel");
            GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            yield return Wait(2, "saved");
            SameDigs(nRock, "after Cancel");
            Cam(60, 0.2f, 2.2f);
            yield return Wait(1, "cam");
            Shot("bf32-cancelled");
            yield return Wait(0.5f, "shot");
        }
    }
}
