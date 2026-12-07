using System.Collections;
using System.IO;
using System.Linq;
using KSP.UI.Screens;
using KSPShipyard;
using UnityEngine;

// Flag "shipyard-dev-site-frame" (PLAN §16, site frame fix): a fresh copy of saves/ManualTest. A Construction Flag is placed
// with real clicks in the VAB and launched; back in the VAB each craft site (the space dock, the Minimus pad, the flag) is
// chosen in the stock launch-site list with a real click and Kerbal X loaded through the real Load dialog; screenshots from
// two camera angles each.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        IEnumerator SfAngles(string tag, float dist = 45f, bool opposite = false)
        {
            var vab = EditorCamera.Instance != null ? EditorCamera.Instance.GetComponent<VABCamera>() : null;
            // Pivot on the craft's centre height, as stock VABCamera.ResetCamera does after a load (PlaceCamera(up * centre.y)).
            float pivotY = vab != null ? vab.scrollHeight : 0;
            if (EditorLogic.fetch != null && EditorLogic.fetch.ship != null && EditorLogic.fetch.ship.parts.Count > 0)
            {
                bool any = false; var cb = new Bounds();
                foreach (var q in EditorLogic.fetch.ship.parts) foreach (var r in q.GetComponentsInChildren<Renderer>()) if (r.enabled) { if (!any) { cb = r.bounds; any = true; } else cb.Encapsulate(r.bounds); }
                if (any) pivotY = cb.center.y;
            }
            float[] hdg = { 0.6f, 2.6f, 0.6f + Mathf.PI, 2.6f + Mathf.PI }, pitch = { 0.15f, 0.55f, 0.15f, 0.55f };
            for (int i = 0; i < (opposite ? 4 : 2); i++)
            {
                if (vab != null) { vab.camPitch = pitch[i]; vab.camHdg = hdg[i]; vab.scrollHeight = pivotY; HarmonyLib.AccessTools.Field(typeof(VABCamera), "distance").SetValue(vab, Mathf.Max(vab.minDistance, dist)); }
                MoveCursor(new Vector2(Screen.width * 0.9f, Screen.height * 0.2f));
                yield return Wait(3, "camera");
                Shot(tag + "-a" + i);
                yield return Wait(1, "shot");
            }
        }

        IEnumerator SiteFrame()
        {
            const string M = "SFR";
            yield return new WaitForSeconds(5);
            string root = KSPUtil.ApplicationRootPath, src = Path.Combine(root, "saves/ManualTest"), dst = Path.Combine(root, "saves/" + StSave);
            if (Directory.Exists(dst)) Directory.Delete(dst, true);
            foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories)) { var d = Path.Combine(dst, f.Substring(src.Length + 1)); Directory.CreateDirectory(Path.GetDirectoryName(d)); File.Copy(f, d); }
            var g = GamePersistence.LoadGame("persistent", StSave, true, false);
            HighLogic.SaveFolder = StSave;
            HighLogic.CurrentGame = g;
            g.Start();
            yield return StWaitScene(GameScenes.SPACECENTER, "start");
            if (aiTimedOut) yield break;
            ImmersiveEditor.Enabled = true;
            stockEditorVisit = true;
            yield return Wait(3, "ksc");

            Step(M + " place flag");
            yield return StOpen(Object.FindObjectOfType<VehicleAssemblyBuilding>(), M + " VAB (flag)");
            if (aiTimedOut) yield break;
            yield return StPlaceRoot(M, "KSPShipyard.ConstructionFlag");
            yield return OsClick(ScreenCenter(EditorLogic.fetch.launchBtn.gameObject), false);
            for (float t = Time.realtimeSinceStartup; HighLogic.LoadedScene == GameScenes.EDITOR && Time.realtimeSinceStartup - t < 10;)
            {
                yield return Wait(1, "launch");
                yield return AiCloseDialogs(M + " launch");
            }
            yield return StWaitScene(GameScenes.FLIGHT, "flag launch");
            if (aiTimedOut) yield break;
            yield return Wait(8, "flag settles");
            var flag = FlightGlobals.ActiveVessel?.FindPartModulesImplementing<ModuleConstructionSite>().FirstOrDefault();
            Check(flag != null, M + ": flag vessel in flight");
            if (flag != null) { FlightGlobals.ActiveVessel.vesselName = "Flag Site"; flag.Check(); }
            yield return StToKsc();

            Step(M + " VAB");
            yield return StOpen(Object.FindObjectOfType<VehicleAssemblyBuilding>(), M + " VAB");
            if (aiTimedOut) yield break;
            var sites = CraftSites.All();
            foreach (var s in sites) L(M + ": site '" + s.Name + "' '" + s.Display + "' " + s.Editor);
            string[] want = { "Kerbin Ship Yard", "Minimus Launch Pad", "Flag Site" };
            string[] tags = { "sfr-dock", "sfr-pad", "sfr-flag" };
            for (int i = 0; i < want.Length; i++)
            {
                var s = sites.FirstOrDefault(x => x.Display.StartsWith(want[i]) && x.Editor == "VAB");
                Check(s != null, M + ": site " + want[i] + " listed for the VAB");
                if (s == null) continue;
                Step(M + " " + want[i]);
                yield return StPick(M, s.Name, tags[i] + "-site");
                yield return LtLoadDialog(M, tags[i] + "-load");
                yield return Wait(3, "craft");
                yield return AiCloseDialogs(M);
                var sp = CraftSites.SpawnTransform(s.Name, true);
                if (sp != null) L(M + ": " + want[i] + " frame pos " + sp.position + " up " + sp.up + " fwd " + sp.forward);
                yield return SfAngles(tags[i]);
            }
            yield return SfAllPads(M);
        }

        /// <summary>Every part with a built-in build area in the loaded part database: a renderers-only copy of its model (its
        /// unfold animation sampled fully open) placed so its site frame lies on the editor floor origin, around the loaded
        /// craft, as at a site made from that part; two shots each. Kerbal X for the large docks and pads, a Mk1 pod (placed
        /// with real clicks) for the nano/micro/mini docks. Intersection check: every craft part collider against mesh colliders
        /// built from the copy's render meshes (Physics.ComputePenetration); any overlap deeper than 5 cm is CHECK-FAILED.</summary>
        IEnumerator SfAllPads(string M)
        {
            var pads = PartLoader.LoadedPartsList.Where(a => a.partPrefab != null && a.partPrefab.FindModuleImplementing<ModuleBuildPad>() != null).ToList();
            L(M + ": " + pads.Count + " part(s) with a build area: " + string.Join(", ", pads.Select(a => a.name + " [" + a.partUrl + "]").ToArray()));
            string[] small = { "nanoDock", "microDock", "miniDock", "KD-OrbitalHangar" };
            pads = pads.OrderBy(a => small.Contains(a.name) ? 1 : 0).ToList();
            float floorY = EditorBounds.Instance != null ? EditorBounds.Instance.constructionBounds.min.y : 0;
            bool smallCraft = false;
            foreach (var info in pads)
            {
                var pf = info.partPrefab;
                var pad = pf.FindModuleImplementing<ModuleBuildPad>();
                foreach (var t in pf.GetComponentsInChildren<Transform>(true))
                    if (System.Text.RegularExpressions.Regex.IsMatch(t.name, "launch|spawn|pos", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                        L(M + ": " + info.name + " transform '" + t.name + "' at " + pf.transform.InverseTransformPoint(t.position) + " up " + pf.transform.InverseTransformDirection(t.up) + " fwd " + pf.transform.InverseTransformDirection(t.forward));
                if (small.Contains(info.name) && !smallCraft)
                {
                    smallCraft = true;
                    var cam = EditorCamera.Instance.cam;
                    if (EditorLogic.RootPart != null)
                    {
                        yield return OsClick((Vector2)cam.WorldToScreenPoint(EditorLogic.RootPart.transform.position), false);
                        yield return Wait(1, "picked up");
                        yield return OsClick(new Vector2(Screen.width * 0.06f, Screen.height * 0.5f), false);
                        yield return Wait(1, "dropped on the part list");
                    }
                    Check(EditorLogic.RootPart == null, M + ": Kerbal X removed with real clicks");
                    yield return StPlaceRoot(M, "mk1pod.v2");
                    var tank = PartLoader.getPartInfoByName("fuelTankSmallFlat");
                    var ticon = EditorPartList.Instance.GetComponentsInChildren<EditorPartIcon>().FirstOrDefault(i => i.partInfo == tank && i.gameObject.activeInHierarchy);
                    if (EditorLogic.RootPart != null)
                    {
                        if (ticon != null) yield return OsClick(ScreenCenter(ticon.gameObject), false);
                        else { L(M + ": no visible icon for the tank; held with SpawnPart"); EditorLogic.fetch.SpawnPart(tank); }
                        var below = (Vector2)cam.WorldToScreenPoint(EditorLogic.RootPart.transform.position - EditorLogic.RootPart.transform.up * 0.9f);
                        MoveCursor(below);
                        yield return Wait(1, "held at the pod's bottom");
                        yield return OsClick(below, false);
                        yield return Wait(1, "attached");
                    }
                    // The pod was dropped where the cursor was: stand the craft on the floor origin, as a loaded craft stands.
                    if (EditorLogic.RootPart != null)
                    {
                        float lo = float.MaxValue;
                        foreach (var q in EditorLogic.fetch.ship.parts) foreach (var r in q.GetComponentsInChildren<Renderer>()) if (r.enabled) lo = Mathf.Min(lo, r.bounds.min.y);
                        var rp = EditorLogic.RootPart.transform.position;
                        EditorLogic.RootPart.transform.position = new Vector3(0, rp.y - lo + floorY, 0);
                        yield return Wait(1, "on the floor");
                    }
                    L(M + ": small craft " + string.Join(", ", EditorLogic.fetch.ship.parts.Select(q => q.partInfo.name).ToArray()));
                }
                ModuleBuildPad.SiteFrameOf(pf, out var fp, out var fr);
                var model = pf.transform.Find("model");
                if (model == null) { L(M + ": " + info.name + " has no model"); continue; }
                var holder = new GameObject("sfr pad " + info.name);
                var c = Object.Instantiate(model.gameObject, holder.transform, false);
                c.SetActive(true);
                foreach (var comp in c.GetComponentsInChildren<Component>(true))
                    if (!(comp is Transform || comp is MeshFilter || comp is Renderer || comp is Animation || comp is Collider)) Object.DestroyImmediate(comp);
                c.transform.localPosition = model.localPosition; c.transform.localRotation = model.localRotation; c.transform.localScale = model.localScale;
                if (pad.deployAnimation != "")
                    foreach (var an in c.GetComponentsInChildren<Animation>(true))
                        if (an[pad.deployAnimation] != null) { var st = an[pad.deployAnimation]; an.Play(pad.deployAnimation); st.normalizedTime = 1; st.speed = 0; an.Sample(); }
                var R = Quaternion.Inverse(fr);
                holder.transform.rotation = R;
                holder.transform.position = new Vector3(0, floorY, 0) - R * fp;
                yield return null;
                var b = new Bounds(holder.transform.position, Vector3.zero);
                var padCols = new System.Collections.Generic.List<Collider>();
                int unreadable = 0;
                foreach (var oc in c.GetComponentsInChildren<Collider>(true)) { oc.isTrigger = false; oc.gameObject.layer = 2; if (oc.enabled && oc.gameObject.activeInHierarchy) padCols.Add(oc); }
                int ownCols = padCols.Count;
                foreach (var r in c.GetComponentsInChildren<Renderer>())
                {
                    if (!r.enabled || !r.gameObject.activeInHierarchy) continue;
                    b.Encapsulate(r.bounds);
                    Mesh mesh = null;
                    if (r is SkinnedMeshRenderer sk) { mesh = new Mesh(); sk.BakeMesh(mesh); }
                    else { var mf = r.GetComponent<MeshFilter>(); mesh = mf != null ? mf.sharedMesh : null; }
                    if (mesh == null || !mesh.isReadable) { unreadable++; continue; }
                    var go = r is SkinnedMeshRenderer ? new GameObject("sfr col") : r.gameObject;
                    if (go != r.gameObject) { go.transform.SetParent(r.transform, false); }
                    go.layer = 2;
                    var mc = go.AddComponent<MeshCollider>(); mc.sharedMesh = mesh;
                    padCols.Add(mc);
                }
                foreach (var r in c.GetComponentsInChildren<Renderer>(true))
                {
                    var mf = r.GetComponent<MeshFilter>(); var sm = mf != null ? mf.sharedMesh : (r as SkinnedMeshRenderer)?.sharedMesh;
                    L(M + ": " + info.name + " renderer '" + r.name + "' " + r.GetType().Name + " enabled " + r.enabled + " active " + r.gameObject.activeInHierarchy + " mesh '" + (sm ? sm.name : "-") + "' verts " + (sm ? sm.vertexCount : 0) + " readable " + (sm ? sm.isReadable : false) + " lossyScale " + r.transform.lossyScale + " bounds " + r.bounds.min + ".." + r.bounds.max + " shader " + (r.sharedMaterial ? r.sharedMaterial.shader.name : "-"));
                }
                // Draw the copy with the craft (part layer 0, editor camera only): on layer 2 the world cameras drew it too, in
                // world coordinates, so ground pads showed beside the craft instead of under it.
                foreach (var t in c.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = 0;
                foreach (var oc in padCols) L(M + ": " + info.name + " collider '" + oc.name + "' " + oc.GetType().Name + " bounds " + oc.bounds.min + ".." + oc.bounds.max);
                Physics.SyncTransforms();
                var craftB = new Bounds(Vector3.zero, Vector3.zero); bool cb = false;
                var hits = new System.Collections.Generic.List<string>();
                var ship = EditorLogic.fetch.ship;
                foreach (var p in ship.parts)
                {
                    // Launch clamps stretch their girder to whatever lies below by design: not part of the craft's volume.
                    if (p.FindModuleImplementing<LaunchClamp>() != null) continue;
                    foreach (var r in p.GetComponentsInChildren<Renderer>()) if (r.enabled && r.GetComponentInParent<Part>() == p) { if (!cb) { craftB = r.bounds; cb = true; } else craftB.Encapsulate(r.bounds); }
                    foreach (var pc in p.GetComponentsInChildren<Collider>())
                    {
                        if (!pc.enabled || pc.isTrigger || pc.GetComponentInParent<Part>() != p) continue;
                        foreach (var qc in padCols)
                            if (Physics.ComputePenetration(pc, pc.transform.position, pc.transform.rotation, qc, qc.transform.position, qc.transform.rotation, out var dir, out var dist) && dist > 0.05f)
                                hits.Add(p.partInfo.name + "/" + pc.name + " x " + qc.name + " " + dist.ToString("F2") + " m");
                    }
                }
                L(M + ": pad " + info.name + " frame local pos " + fp + " rot " + fr.eulerAngles + "; pad bounds " + b.min + " .. " + b.max + "; craft bounds " + craftB.min + " .. " + craftB.max + "; " + ownCols + " own collider(s) + " + (padCols.Count - ownCols) + " render-mesh collider(s), " + unreadable + " unreadable mesh(es)");
                foreach (var h in hits.Distinct().Take(12)) L(M + ": " + info.name + " overlap " + h);
                Check(padCols.Count > 0 && hits.Count == 0, M + ": " + info.name + " craft (" + ship.parts.Count + " parts) clear of the pad's meshes (" + hits.Count + " overlap(s))");
                yield return SfAngles("sfr-all-" + info.name, smallCraft ? 14f : 45f, info.name.StartsWith("sssyeSpaceDockLarge"));
                if (info.name == "sssyeSpaceDockLargeS3")
                {
                    // Diagnosis: the same view without the editor's off-centre projection.
                    var ec = EditorCamera.Instance.cam; var pm0 = ec.projectionMatrix;
                    ImmersiveEditorWorld.DebugNoLensShift = true;
                    for (int k = 0; k < 20; k++) { ec.ResetProjectionMatrix(); yield return null; }
                    Shot("sfr-all-" + info.name + "-a1-noshift");
                    yield return Wait(1, "shot");
                    ImmersiveEditorWorld.DebugNoLensShift = false; ec.projectionMatrix = pm0;
                    yield return Wait(1, "shift back");
                }
                Object.Destroy(holder);
                yield return null;
            }
        }
    }
}
