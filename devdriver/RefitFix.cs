using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using KSP.UI.Screens;
using KSPShipyard;
using UnityEngine;

// Refit-fix pass (0.2.9 user bug), on a copy of a real save (flag file "shipyard-dev-refitfix" in the KSP root holding
// "saveFolder|vesselName|craftPath"): a site refit must lay the parts out as the vessel has them. Logs, per part, the
// position relative to the root in flight (transforms), in the snapshot, in the refit editor and in the craft file.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        static string RfSpec() { var f = Path.Combine(KSPUtil.ApplicationRootPath, "shipyard-dev-refitfix"); return File.Exists(f) ? File.ReadAllText(f).Trim() : null; }

        /// <summary>For each stack-attached part, the distance between its node and its parent's matching node (0 when the
        /// layout follows the attach nodes as they are now, after TweakScale/B9 moved them).</summary>
        static void NodeGaps(string tag, List<Part> parts)
        {
            foreach (var p in parts)
            {
                if (p.parent == null) continue;
                var cn = p.FindAttachNodeByPart(p.parent); var pn = p.parent.FindAttachNodeByPart(p);
                if (cn == null || pn == null) { L(tag + " gap " + p.partInfo.name + " srf/none"); continue; }
                var cw = p.transform.TransformPoint(cn.position); var pw = p.parent.transform.TransformPoint(pn.position);
                L(tag + " gap " + p.partInfo.name + " " + cn.id + "->" + pn.id + " " + (cw - pw).magnitude.ToString("F3") + " nodeLocal " + V3(cn.position) + " parentNodeLocal " + V3(pn.position) + " scale " + V3(p.transform.GetChild(0).localScale) + " attPos " + V3(p.attPos) + " attPos0 " + V3(p.attPos0));
            }
        }

        static KerbalFSM Fsm() => EditorLogic.fetch != null ? Traverse.Create(EditorLogic.fetch).Field("fsm").GetValue<KerbalFSM>() : null;

        static string V3(Vector3 v) => v.x.ToString("F3") + "," + v.y.ToString("F3") + "," + v.z.ToString("F3");

        IEnumerator RefitFix(string spec)
        {
            const string M = "RF";
            var a = spec.Split('|');
            Step(M + " load " + a[0]);
            yield return new WaitForSeconds(5);
            HighLogic.SaveFolder = a[0];
            var game = GamePersistence.LoadGame("persistent", a[0], true, false);
            if (game == null) throw new Exception("could not load " + a[0]);
            HighLogic.CurrentGame = game;
            int idx = game.flightState.protoVessels.FindIndex(v => v.vesselName == a[1]);
            if (idx < 0) throw new Exception("no vessel " + a[1]);
            var craftNode = ConfigNode.Load(Path.Combine(KSPUtil.ApplicationRootPath, a[2]));
            var cparts = craftNode.GetNodes("PART");
            Vector3 cp0 = KSPUtil.ParseVector3(cparts[0].GetValue("pos"));
            Quaternion cr0 = KSPUtil.ParseQuaternion(cparts[0].GetValue("rot"));
            Func<int, Vector3> craftRel = i => Quaternion.Inverse(cr0) * (KSPUtil.ParseVector3(cparts[i].GetValue("pos")) - cp0);
            var pv0 = game.flightState.protoVessels[idx];
            for (int i = 0; i < pv0.protoPartSnapshots.Count; i++)
                L(M + " snap " + i + " " + pv0.protoPartSnapshots[i].partName + " snap " + V3(pv0.protoPartSnapshots[i].position) + " craft " + V3(craftRel(i)));

            FlightDriver.StartAndFocusVessel(game, idx);
            yield return WaitScene(GameScenes.FLIGHT);
            yield return WaitVessel();
            yield return Wait(5, "settle");
            var fv = FlightGlobals.ActiveVessel;
            var rt = fv.rootPart.transform;
            float worst = 0;
            for (int i = 0; i < fv.parts.Count; i++)
            {
                var p = fv.parts[i];
                var rel = rt.InverseTransformPoint(p.transform.position);
                int ci = i;
                float d = (rel - craftRel(ci)).magnitude; worst = Mathf.Max(worst, d);
                L(M + " flight " + i + " " + p.partInfo.name + " world " + V3(rel) + " orgPos " + V3(p.orgPos) + " craft " + V3(craftRel(ci)) + " d " + d.ToString("F3"));
            }
            L(M + " flight vs craft worst " + worst.ToString("F3"));
            Shot("rf-flight");
            yield return Wait(2, "shot");

            Step(M + " editor");
            EditorDriver.editorFacility = EditorFacility.VAB;
            EditorDriver.StartupBehaviour = EditorDriver.StartupBehaviours.START_CLEAN;
            HighLogic.LoadScene(GameScenes.EDITOR);
            yield return WaitScene(GameScenes.EDITOR);
            float t0 = Time.realtimeSinceStartup;
            while ((EditorLogic.fetch == null || EditorLogic.fetch.ship == null) && Time.realtimeSinceStartup - t0 < 60) yield return new WaitForSeconds(0.5f);
            t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < 60 && (EditorLogic.fetch == null || Fsm()?.CurrentState?.name != "st_idle")) yield return new WaitForSeconds(0.5f);
            L(M + " editor state " + Fsm()?.CurrentState?.name + " after " + (Time.realtimeSinceStartup - t0).ToString("F0") + " s");
            yield return Wait(8, "editor settle");
            var ed = EditorLogic.fetch;
            var pv = HighLogic.CurrentGame.flightState.protoVessels.First(v => v.vesselName == a[1]);
            Check((bool)AccessTools.Method(typeof(SiteRefit), "Open").Invoke(null, new object[] { ed, pv, "LaunchPad", false }), M + ": the refit opens");
            yield return Wait(4, "refit settle");
            var eparts = ed.ship.parts;
            var er = eparts[0].transform;
            worst = 0; float worstCraft = 0;
            var snaps = pv.protoPartSnapshots;
            for (int i = 0; i < eparts.Count; i++)
            {
                var rel = er.InverseTransformPoint(eparts[i].transform.position);
                var sp = Quaternion.Inverse(snaps[0].rotation) * (snaps[i].position - snaps[0].position);
                float d = (rel - sp).magnitude; worst = Mathf.Max(worst, d);
                float dc = (rel - craftRel(i)).magnitude; worstCraft = Mathf.Max(worstCraft, dc);
                float da = Quaternion.Angle(Quaternion.Inverse(er.rotation) * eparts[i].transform.rotation, Quaternion.Inverse(snaps[0].rotation) * snaps[i].rotation);
                L(M + " refit " + i + " " + eparts[i].partInfo.name + " editor " + V3(rel) + " vessel " + V3(sp) + " d " + d.ToString("F3") + " ang " + da.ToString("F2") + " | craft pos " + V3(craftRel(i)) + " d " + dc.ToString("F3"));
            }
            L(M + " refit vs vessel worst " + worst.ToString("F3") + ", vs craft pos worst " + worstCraft.ToString("F3"));
            Check(worst < 0.01f, M + ": every refit part is where the vessel has it relative to the root (worst " + worst.ToString("F3") + " m)");
            Shot("rf-refit-editor");
            yield return Wait(2, "shot");
            NodeGaps(M + " refit", eparts);
            Debug.Log("[KSPShipyardDev] RF refit craft:\n" + ed.ship.SaveShip());
            Step(M + " original craft");
            AccessTools.Method(typeof(EditorLogic), "ShipToLoadSelected", new[] { typeof(ConfigNode), typeof(CraftBrowserDialog.LoadType) })
                .Invoke(ed, new object[] { craftNode, CraftBrowserDialog.LoadType.Normal });
            yield return Wait(4, "craft settle");
            eparts = ed.ship.parts; er = eparts[0].transform;
            for (int i = 0; i < eparts.Count; i++)
                L(M + " orig " + i + " " + eparts[i].partInfo.name + " editor " + V3(er.InverseTransformPoint(eparts[i].transform.position)) + " craft " + V3(craftRel(i)));
            NodeGaps(M + " orig", eparts);
            Shot("rf-original-editor");
            yield return Wait(2, "shot");
        }
    }
}
