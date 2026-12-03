using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KSPShipyard;
using UnityEngine;

// Bug-fix pass 33 (0.1.29): an SSPX greenhouse (sspx-dome-greenhouse-5-1) placed on the design's Volumetric Asteroids rock
// in a refit can't be right-clicked and renders partly wrong. Compares it with the same part off the rock (on a frozen
// part) and with a stock part on the rock: colliders, layers and renderers right after attaching and some seconds later,
// then a real right click on each (its part menu must open) and screenshots.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        const string Bf33Gh = "sspx-dome-greenhouse-5-1";
        static string Bf33Spec() { var f = Path.Combine(KSPUtil.ApplicationRootPath, "shipyard-dev-bf33"); return File.Exists(f) ? File.ReadAllText(f).Trim() : null; }

        static string Bf33Dump(Part p)
        {
            var cs = p.GetComponentsInChildren<Collider>(true).Where(c => c.GetComponentInParent<Part>() == p).ToList();
            var rs = p.GetComponentsInChildren<Renderer>(true).Where(r => r.GetComponentInParent<Part>() == p && !(r is ParticleSystemRenderer)).ToList();
            return p.partInfo.name + ": colliders " + cs.Count + " enabled " + cs.Count(c => c.enabled && c.gameObject.activeInHierarchy && !c.isTrigger)
                + " layers [" + string.Join(",", cs.Select(c => c.gameObject.layer + (c.enabled ? "" : "off") + (c.isTrigger ? "T" : "")).Distinct().ToArray()) + "]"
                + "; renderers " + rs.Count + " enabled " + rs.Count(r => r.enabled && r.gameObject.activeInHierarchy)
                + " layers [" + string.Join(",", rs.Select(r => r.gameObject.layer.ToString() + (r.enabled ? "" : "off")).Distinct().ToArray()) + "]"
                + " shaders [" + string.Join(",", rs.SelectMany(r => r.sharedMaterials).Where(m => m != null).Select(m => m.shader.name).Distinct().ToArray()) + "]"
                + "; tr parent " + (p.transform.parent != null ? p.transform.parent.name : "-");
        }

        IEnumerator Bf33Attach(string name, Func<Part, object> at, List<Part> made)
        {
            Exception ex = null;
            var it = PickAndAttach(name, at, 0, made);
            while (true)
            {
                try { if (!it.MoveNext()) break; }
                catch (Exception e) { ex = e; break; }
                yield return it.Current;
            }
            if (ex != null) L("BF33 attach " + name + " failed: " + ex.Message);
        }

        /// <summary>Aims the camera at the part until a ray through its middle reaches it first, then a real right click.</summary>
        IEnumerator Bf33RightClick(Part p, string what)
        {
            const string M = "BF33";
            var el = EditorLogic.fetch;
            var cam = el.editorCamera;
            var vab = EditorCamera.Instance.GetComponent<VABCamera>();
            bool seen = false; string first = "-";
            for (int h = 0; h < 12 && !seen; h++)
            {
                if (vab != null) { vab.PlaceCamera(EditorHost.Frame.InverseTransformPoint(PartPoint(p)), 14f); vab.camHdg = h * Mathf.PI / 6; vab.camPitch = 0.3f; }
                for (int i = 0; i < 20; i++) yield return null;
                var sp = cam.WorldToScreenPoint(PartPoint(p));
                if (sp.z > 0 && Physics.Raycast(cam.ScreenPointToRay(sp), out var hit, 1000f, LayerUtil.DefaultEquivalent))
                {
                    var hp = hit.collider.GetComponentInParent<Part>();
                    first = (hp != null ? hp.partInfo.name : "-") + " (" + hit.collider.name + ", layer " + hit.collider.gameObject.layer + ")";
                    seen = hp == p;
                }
            }
            L(M + " " + what + ": first hit through its middle " + first + "; " + Bf33Dump(p));
            Shot("bf33-" + what.Replace(' ', '-'));
            yield return Wait(0.5f, "shot");
            Check(seen, M + ": " + what + ": the mouse ray through its middle reaches it first (" + first + ")");
            yield return FocusKsp();
            yield return OsClick(cam.WorldToScreenPoint(PartPoint(p)), true);
            yield return Wait(1, "menu");
            var ctl = UIPartActionController.Instance;
            bool open = ctl != null && ctl.windows.Any(w => w != null && w.part == p);
            Check(open, M + ": a real right click on the " + what + " opens its part menu");
            ctl?.Deselect(true);
            yield return Wait(0.5f, "menu closed");
        }

        IEnumerator Bugfix33Save(string spec)
        {
            const string M = "BF33";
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
            Check(port != null && PartLoader.getPartInfoByName(Bf33Gh) != null, M + ": the save loads with a port; SSPX's greenhouse is loaded");
            if (port == null || PartLoader.getPartInfoByName(Bf33Gh) == null) yield break;

            Step(M + " refit");
            FlightCamera.fetch.SetTargetPart(port.part);
            Cam(60, 0.2f, 2.2f);
            yield return Wait(1, "cam");
            yield return Bf29Click(port, t => t.StartsWith("Refit"), M + " open");
            yield return WaitReady(M + " open");
            var ds = DesignSession.Instance;
            var el = EditorLogic.fetch;
            var st = ds?.Refit;
            Check(EditorHost.Hosting && st != null, M + ": the refit opens");
            if (st == null) yield break;
            var dRock = el.ship.parts.FirstOrDefault(p => p.partInfo.name == "PotatoRoid");
            var shape = dRock != null ? dRock.GetComponent<DesignRock>() : null;
            float t0 = Time.realtimeSinceStartup;
            while (shape != null && !shape.Finished && Time.realtimeSinceStartup - t0 < 60) yield return null;
            Check(shape != null && shape.Finished, M + ": VA shows the rock with colliders in the build area");
            if (shape == null) yield break;
            L(M + ": editor camera culling mask 0x" + el.editorCamera.cullingMask.ToString("X"));

            var made = new List<Part>();
            // on the rock: the greenhouse surface-attached on the rock's side facing the port, then a stock part next to it
            var dc = dRock.transform.position;
            var toPort = (ds.Port.transform.position - dc).normalized;
            var side = Vector3.Cross(toPort, Vector3.up).normalized; if (side.sqrMagnitude < 0.1f) side = Vector3.Cross(toPort, Vector3.right).normalized;
            float far = (float)(double)Va(dRock).GetType().GetProperty("Extent").GetValue(Va(dRock), null) + 20f;
            var dir1 = (toPort + side * 0.6f).normalized;
            yield return Bf33Attach(Bf33Gh, h => SurfaceFrom(h, dRock, dc + dir1 * far, -dir1), made);
            var ghRock = made.FirstOrDefault(p => p.partInfo.name == Bf33Gh);
            var dir2 = (toPort - side * 0.6f).normalized;
            yield return Bf33Attach(Bf31Srf, h => SurfaceFrom(h, dRock, dc + dir2 * far, -dir2), made);
            var rcsRock = made.FirstOrDefault(p => p.partInfo.name == Bf31Srf);
            // off the rock: on the largest frozen part that isn't the rock
            var host = el.ship.parts.Where(p => p != dRock && st.IsFrozen(p)).OrderByDescending(p => p.GetComponentsInChildren<Collider>().Where(c => c.GetComponentInParent<Part>() == p).Select(c => c.bounds.size.sqrMagnitude).DefaultIfEmpty(0).Max()).FirstOrDefault();
            Part ghOff = null;
            if (host != null)
            {
                var hd = (host.transform.position - dc).normalized;
                var hs = Vector3.Cross(hd, Vector3.up).normalized; if (hs.sqrMagnitude < 0.1f) hs = Vector3.right;
                yield return Bf33Attach(Bf33Gh, h => SurfaceFrom(h, host, PartPoint(host) + hs * 8f, -hs), made);
                ghOff = made.FirstOrDefault(p => p.partInfo.name == Bf33Gh && p.parent == host);
            }
            L(M + ": on the rock " + (ghRock != null ? ghRock.parent?.partInfo.name : "none") + ", rcs " + (rcsRock != null ? rcsRock.parent?.partInfo.name : "none") + ", off the rock on " + (host != null ? host.partInfo.name : "-") + " " + (ghOff != null ? "ok" : "none"));
            Check(ghRock != null && ghRock.parent == dRock && rcsRock != null && rcsRock.parent == dRock && ghOff != null && ghOff.parent == host, M + ": the greenhouse and a stock part attach on the rock, a greenhouse off it");
            foreach (var p in new[] { ghRock, rcsRock, ghOff }) if (p != null) L(M + " just attached: " + Bf33Dump(p));
            yield return Wait(4, "the rock's periodic updates");
            foreach (var p in new[] { ghRock, rcsRock, ghOff }) if (p != null) L(M + " 4 s later: " + Bf33Dump(p));
            if (ghRock != null && ghOff != null) Check(Bf33Dump(ghRock).Split(';')[0].Replace("sspx","") == Bf33Dump(ghOff).Split(';')[0].Replace("sspx","") && Bf33Dump(ghRock).Split(';')[1] == Bf33Dump(ghOff).Split(';')[1], M + ": the greenhouse on the rock has the same colliders and renderers (enabled, layers) as off the rock");
            if (ghOff != null) yield return Bf33RightClick(ghOff, "greenhouse off the rock");
            if (rcsRock != null) L(M + ": stock part on the rock (not clicked: flush with the rock, its collider is a trigger): " + Bf33Dump(rcsRock));
            if (ghRock != null) yield return Bf33RightClick(ghRock, "greenhouse on the rock");
            EditorHost.Close(M + " close");
            yield return WaitClosed(M + " close");
        }
    }
}
