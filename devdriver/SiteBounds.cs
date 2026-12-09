using System.Collections;
using System.IO;
using System.Linq;
using KSPShipyard;
using UnityEngine;

// Flag "shipyard-dev-site-bounds" (content: "<save> <site display prefix>", default "ManualTest Kerbin Ship Yard"): a fresh copy
// of the save; the site is picked in the stock launch-site list with a real click, then checked: EditorBounds match the site's
// build area, the camera starts framing the whole area, and a pod dragged with real input goes near the far edge but not out.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        static void SbMark(string s) { File.AppendAllText(Path.Combine(KSPUtil.ApplicationRootPath, "sitebounds-step.txt"), s + "\n"); L("SB mark: " + s); }

        IEnumerator SiteBounds()
        {
            const string M = "SB";
            yield return new WaitForSeconds(5);
            string root = KSPUtil.ApplicationRootPath;
            var spec = File.ReadAllText(Path.Combine(root, "shipyard-dev-site-bounds")).Trim();
            string save = "ManualTest", want = "Kerbin Ship Yard";
            if (spec.Length > 0) { int sp = spec.IndexOf(' '); save = sp > 0 ? spec.Substring(0, sp) : spec; if (sp > 0) want = spec.Substring(sp + 1); }
            string src = Path.Combine(root, "saves/" + save), dst = Path.Combine(root, "saves/" + StSave);
            if (Directory.Exists(dst)) Directory.Delete(dst, true);
            foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories)) { var d = Path.Combine(dst, f.Substring(src.Length + 1)); Directory.CreateDirectory(Path.GetDirectoryName(d)); File.Copy(f, d); }
            var g = GamePersistence.LoadGame("persistent", StSave, true, false);
            HighLogic.SaveFolder = StSave; HighLogic.CurrentGame = g; g.Start();
            yield return StWaitScene(GameScenes.SPACECENTER, "start");
            if (aiTimedOut) { SbMark("done"); yield break; }
            ImmersiveEditor.Enabled = true;
            stockEditorVisit = true;
            SbMark("ksc");
            yield return Wait(3, "ksc");
            var site = CraftSites.All().FirstOrDefault(x => x.Display.StartsWith(want));
            Check(site != null, M + ": site '" + want + "' listed");
            if (site == null) { SbMark("done"); yield break; }
            SpaceCenterBuilding b = site.Editor == "SPH" ? (SpaceCenterBuilding)Object.FindObjectOfType<SpacePlaneHangarBuilding>() : Object.FindObjectOfType<VehicleAssemblyBuilding>();
            yield return StOpen(b, M + " " + site.Editor);
            if (aiTimedOut) { SbMark("done"); yield break; }
            SbMark("editor");
            yield return StPick(M, site.Name, "sb-site");
            for (float t = Time.realtimeSinceStartup; !CraftSiteArea.Has && Time.realtimeSinceStartup - t < 30;) yield return Wait(0.5f, "area");
            Check(CraftSiteArea.Has, M + ": site area applied");
            if (!CraftSiteArea.Has) { SbMark("done"); yield break; }
            yield return Wait(3, "camera settles");
            var eb = EditorBounds.Instance;
            Vector3 lo = CraftSiteArea.Lo, hi = CraftSiteArea.Hi;
            L(M + ": area " + lo.ToString("F2") + ".." + hi.ToString("F2") + " size " + (hi - lo).ToString("F2") + "; EditorBounds construction " + eb.constructionBounds.min.ToString("F2") + ".." + eb.constructionBounds.max.ToString("F2")
                + " extents " + eb.constructionBounds.extents.ToString("F2") + ", cam offset " + eb.cameraOffsetBounds.center.ToString("F1") + " ext " + eb.cameraOffsetBounds.extents.ToString("F1") + ", cam max " + eb.cameraMaxDistance.ToString("F1"));
            Check((eb.constructionBounds.size - (hi - lo)).magnitude < 0.05f && (eb.constructionBounds.center - (lo + hi) * 0.5f).magnitude < 0.05f, M + ": EditorBounds extents match the build area");
            var cam = EditorCamera.Instance.cam;
            {
                var v0 = EditorCamera.Instance.GetComponent<VABCamera>(); var s0 = EditorCamera.Instance.GetComponent<SPHCamera>();
                L(M + ": camera driver: VABCamera " + (v0 != null && v0.enabled) + ", SPHCamera " + (s0 != null && s0.enabled) + ", WASD installed " + (WasdCompat.Type != null) + " on " + WasdCompat.CameraOn + "; cam pos " + cam.transform.position.ToString("F1") + " fwd " + cam.transform.forward.ToString("F2"));
            }
            int inView = 0;
            for (int i = 0; i < 8; i++)
            {
                var c = new Vector3((i & 1) != 0 ? hi.x : lo.x, (i & 2) != 0 ? hi.y : lo.y, (i & 4) != 0 ? hi.z : lo.z);
                var v = cam.WorldToViewportPoint(c);
                if (v.z > 0 && v.x >= 0 && v.x <= 1 && v.y >= 0 && v.y <= 1) inView++;
                L(M + ": corner " + c.ToString("F1") + " viewport " + v.ToString("F2"));
            }
            Check(inView == 8, M + ": camera starts framing the whole area (" + inView + "/8 corners in view)");
            var vab = EditorCamera.Instance.GetComponent<VABCamera>();
            var sph = EditorCamera.Instance.GetComponent<SPHCamera>();
            float maxD = vab != null && vab.enabled ? vab.maxDistance : sph.maxDistance;
            L(M + ": camera max distance " + maxD.ToString("F1") + ", area radius " + ((hi - lo).magnitude * 0.5f).ToString("F1"));
            Shot("sb-area-start");
            yield return Wait(1, "shot");
            SbMark("framed");

            // Placement with real input: a pod as root, then dragged towards the area's far +X edge (inside) and past it.
            if (EditorLogic.RootPart == null) yield return StPlaceRoot(M, "mk1pod.v2");
            var rp = EditorLogic.RootPart;
            Check(rp != null, M + ": pod placed");
            if (rp == null) { SbMark("done"); yield break; }
            // KSP drags a part in the plane at its camera depth: move along the camera's right axis to where that line leaves the area.
            var bb = eb.constructionBounds;
            var rgt = cam.transform.right; var p0 = rp.transform.position;
            float tExit = float.MaxValue;
            for (int a = 0; a < 3; a++) if (Mathf.Abs(rgt[a]) > 1e-3f) { float t = ((rgt[a] > 0 ? bb.max[a] : bb.min[a]) - p0[a]) / rgt[a]; if (t > 0) tExit = Mathf.Min(tExit, t); }
            L(M + ": drag line from " + p0.ToString("F1") + " along " + rgt.ToString("F2") + " leaves the area after " + tExit.ToString("F1") + " m");
            float[] ts = { tExit - 2f, tExit + 15f };
            string[] tag = { "inside", "outside" };
            for (int k = 0; k < 2; k++)
            {
                yield return OsClick((Vector2)cam.WorldToScreenPoint(rp.transform.position), false);
                yield return Wait(1, "picked");
                var target = p0 + rgt * ts[k];
                var scr = (Vector2)cam.WorldToScreenPoint(target);
                MoveCursor(scr);
                yield return Wait(1.5f, "dragged");
                var held = rp.transform.position;
                yield return OsClick(scr, false);
                yield return Wait(1, "dropped");
                var p = rp.transform.position;
                bool inside = bb.Contains(p) || (bb.ClosestPoint(p) - p).magnitude < 0.05f;
                float along = Vector3.Dot(p - p0, rgt);
                L(M + ": " + tag[k] + " target " + target.ToString("F1") + " screen " + scr.ToString("F0") + ": held at " + held.ToString("F1") + ", dropped at " + p.ToString("F1") + " (" + along.ToString("F1") + " m of " + tExit.ToString("F1") + "), in bounds " + inside);
                if (k == 0) Check(inside && along > tExit - 4f, M + ": pod placed near the far edge, inside (" + along.ToString("F1") + " of " + tExit.ToString("F1") + " m)");
                else Check(inside && along > tExit - 4f, M + ": pod dragged past the edge stays at the edge (" + along.ToString("F1") + " of " + tExit.ToString("F1") + " m)");
                Shot("sb-place-" + tag[k]);
                yield return Wait(1, "shot");
            }
            // Zoomed fully out: the whole area.
            if (WasdCompat.CameraOn) WasdCompat.PullBack((lo + hi) * 0.5f, maxD);
            else if (vab != null && vab.enabled) HarmonyLib.AccessTools.Field(typeof(VABCamera), "distance").SetValue(vab, vab.maxDistance);
            else if (sph != null) HarmonyLib.AccessTools.Field(typeof(SPHCamera), "distance").SetValue(sph, sph.maxDistance);
            MoveCursor(new Vector2(Screen.width * 0.9f, Screen.height * 0.2f));
            yield return Wait(3, "zoomed out");
            {
                int n = 0;
                for (int i = 0; i < 8; i++) { var v = cam.WorldToViewportPoint(new Vector3((i & 1) != 0 ? hi.x : lo.x, (i & 2) != 0 ? hi.y : lo.y, (i & 4) != 0 ? hi.z : lo.z)); if (v.z > 0 && v.x >= 0 && v.x <= 1 && v.y >= 0 && v.y <= 1) n++; }
                Check(n == 8, M + ": fully zoomed out shows the whole area (" + n + "/8 corners)");
            }
            Shot("sb-area-max");
            yield return Wait(1, "shot");
            SbMark("done");
        }
    }
}
