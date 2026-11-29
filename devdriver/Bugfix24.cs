using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KSPShipyard;
using KSPShipyard.Geometry;
using UnityEngine;

// 0.1.24 (BF24): Keridian Dynamics and Spacedocks Redeployed parts as build areas. Run with shipyard-dev-bugfix24; the file's
// text, if any, is the parts to test (space separated).
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        sealed class Bf24Case
        {
            public string Part, OuterNode, BayNode, Anim, Tank = "fuelTankSmallFlat";
            public Vector3 Outer, OuterDir, Bay, BayDir, Size;   // Size: expected extents of the points in the part's frame
            public bool Ground;
        }

        static readonly Bf24Case[] Bf24Cases =
        {
            new Bf24Case { Part = "KD-Pad", Ground = true, OuterNode = "top", Outer = new Vector3(0, -0.2f, 0), Size = new Vector3(9.5f, 0, 9.5f) },
            new Bf24Case { Part = "KD-Keronica", Ground = true, OuterNode = "top", Outer = new Vector3(0, 0.35f, 0), Size = new Vector3(2.54f, 0, 2.54f), Tank = "Rockomax8BW" },
            new Bf24Case { Part = "KD-OrbitalHangar", OuterNode = "top", Outer = new Vector3(0, 5, 0), OuterDir = Vector3.up, BayNode = "back", Bay = new Vector3(0, 0, 1.3f), BayDir = Vector3.forward, Size = new Vector3(22.4f, 6, 11.5f) },
            new Bf24Case { Part = "sssyeSpaceDockSmallS2", OuterNode = "top", Outer = new Vector3(0, 8.589f, 0), OuterDir = Vector3.up, BayNode = "bottom", Bay = new Vector3(0, 5.715f, 0), BayDir = Vector3.down, Size = new Vector3(13.1f, 17.85f, 9) },
            new Bf24Case { Part = "sssyeSpaceDockMediumS3", OuterNode = "top", Outer = new Vector3(0, 12.8835f, 0), OuterDir = Vector3.up, BayNode = "bottom", Bay = new Vector3(0, 8.5725f, 0), BayDir = Vector3.down, Size = new Vector3(26.4f, 36.75f, 18.15f) },
            new Bf24Case { Part = "sssyeSpaceDockLargeS2", OuterNode = "top", Outer = new Vector3(0, 14.59f, 0), OuterDir = Vector3.up, BayNode = "bottom", Bay = new Vector3(0, 11.764f, 0), BayDir = Vector3.down, Size = new Vector3(27.6f, 38.25f, 19) },
            new Bf24Case { Part = "microDock", OuterNode = "topNode", Outer = new Vector3(0, 2.41f, 0), OuterDir = Vector3.up, BayNode = "loadNode", Bay = new Vector3(0, -0.9f, 0), BayDir = Vector3.down, Anim = "dockExtend", Size = new Vector3(5.3f, 7.35f, 5.3f) },
            new Bf24Case { Part = "nanoDock", OuterNode = "bottomNode", Outer = new Vector3(0, -1.57f, 0), OuterDir = Vector3.down, BayNode = "loadNode", Bay = new Vector3(0, 0, -0.86f), BayDir = Vector3.back, Anim = "dockDeploy", Size = new Vector3(2.6f, 2.8f, 3.4f) },
            new Bf24Case { Part = "miniDock", OuterNode = "topNode", Outer = new Vector3(0, 1.9f, 0), OuterDir = Vector3.up, BayNode = "loadNode", Bay = new Vector3(0, 0.48f, 0), BayDir = Vector3.down, Anim = "unfurlDock", Size = new Vector3(10.4f, 5.15f, 20.7f) },
        };

        /// <summary>Mk1 pod under a tank, the dock on the tank's top by its outer node, a docking port on the dock's bay node.</summary>
        static string Bf24Craft(Bf24Case c)
        {
            const string tank = "Rockomax32.BW_1", pod = "mk1pod.v2_30", dock = "dockingPort2_2", ore = "RadialOreTank_31";
            string part = c.Part + "_50";
            var root = new Vector3(0, 40, 0);
            var sb = new System.Text.StringBuilder();
            sb.Append("ship = ShipyardTestDock\nversion = 1.12.5\ndescription = test\ntype = VAB\nsize = 9,6,9\nsteamPublishedFileId = 0\npersistentId = 1\nrot = 0,0,0,1\nmissionFlag = Squad/Flags/default\nvesselType = Ship\n");
            var rot = c.Ground ? Quaternion.identity : Quaternion.FromToRotation(c.OuterDir, Vector3.down);
            var dockRel = c.Ground ? Vector3.zero : new Vector3(0, 1.86f, 0) - rot * c.Outer;
            Part(sb, tank, root, Quaternion.identity, Vector3.zero, 0, c.Ground ? new List<string> { pod, ore, dock } : new List<string> { pod, ore, part },
                new[] { "top," + (c.Ground ? dock : part), "bottom," + pod }, null);
            var podPos = new Vector3(0, -1.86f - 0.6423756f, 0);
            var padRel = new Vector3(0, -0.4050379f - c.Outer.y, 0);
            Part(sb, pod, root + podPos, Quaternion.identity, podPos, 0, c.Ground ? new List<string> { part } : new List<string>(),
                c.Ground ? new[] { "top," + tank, "bottom," + part } : new[] { "top," + tank }, null);
            var radial = new Vector3(Mathf.Cos(60 * Mathf.Deg2Rad), 0, Mathf.Sin(60 * Mathf.Deg2Rad));
            Part(sb, ore, root + radial * 1.45f, Quaternion.LookRotation(-radial, Vector3.up), radial * 1.45f, 1, new List<string>(), new string[0], "srfAttach," + tank);
            if (c.Ground)
            {
                Part(sb, part, root + podPos + padRel, Quaternion.identity, padRel, 0, new List<string>(), new[] { c.OuterNode + "," + pod }, null);
                Part(sb, dock, root + new Vector3(0, 1.86f, 0), Quaternion.identity, new Vector3(0, 1.86f, 0), 0, new List<string>(), new[] { "bottom," + tank }, null);
                return sb.ToString();
            }
            Part(sb, part, root + dockRel, rot, dockRel, 0, new List<string> { dock }, new[] { c.OuterNode + "," + tank, c.BayNode + "," + dock }, null);
            var bayRel = c.Bay + c.BayDir * 0.28f;
            Part(sb, dock, root + dockRel + rot * bayRel, rot * Quaternion.FromToRotation(Vector3.up, c.BayDir), rot * bayRel, 0, new List<string>(), new[] { "bottom," + part }, null);
            return sb.ToString();
        }

        IEnumerator Bugfix24()
        {
            string only = File.ReadAllText(Path.Combine(KSPUtil.ApplicationRootPath, "shipyard-dev-bugfix24"));
            foreach (var c in Bf24Cases)
            {
                if (only.Trim() != "" && !only.Split(new[] { ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries).Contains(c.Part)) continue;
                string M = "BF24 " + c.Part;
                Step(M);
                if (HighLogic.LoadedScene != GameScenes.SPACECENTER)
                {
                    HighLogic.LoadScene(GameScenes.SPACECENTER);
                    yield return WaitScene(GameScenes.SPACECENTER);
                    yield return Wait(3, "space center");
                }
                if (PartLoader.getPartInfoByName(c.Part) == null) { Check(false, M + ": the part is loaded"); continue; }
                string craft = Path.Combine(KSPUtil.ApplicationRootPath, "saves/" + Save + "/Ships/VAB/ShipyardTestDock.craft");
                File.WriteAllText(craft, Bf24Craft(c));
                CheatOptions.NoCrashDamage = CheatOptions.UnbreakableJoints = !c.Ground;   // a dock hanging over the launch site, for a moment
                yield return LaunchYard(craft, c.Ground ? "Runway" : "LaunchPad");
                var home = FlightGlobals.GetHomeBody();
                for (int a = 0; a < 3 && !c.Ground; a++)
                {
                    FlightGlobals.fetch.SetShipOrbit(FlightGlobals.Bodies.IndexOf(home), 0, home.Radius + 100000, 0, 0, 0, 0, 0);
                    yield return Wait(10, "orbit settle");
                    var av = FlightGlobals.ActiveVessel;
                    if (av != null && av.situation == Vessel.Situations.ORBITING && av.orbit.PeA > home.atmosphereDepth) break;
                }
                if (!c.Ground) { yield return WarpToDay(FlightGlobals.ActiveVessel); yield return Wait(4, "after warp"); }
                var v = FlightGlobals.ActiveVessel;
                var dockPart = v.parts.FirstOrDefault(p => p.partInfo.name == c.Part);
                var m = dockPart != null ? dockPart.FindModuleImplementing<ModuleBuildPad>() : null;
                Check(m != null && v.parts.Count == 5, M + ": on the craft with its pad module (" + v.parts.Count + " parts, " + v.situation + ")");
                if (m == null) continue;
                if (!c.Ground)
                {
                    var bay = dockPart.FindAttachNode(c.BayNode); var outer = dockPart.FindAttachNode(c.OuterNode);
                    L(M + " nodes: bay " + (bay != null ? bay.position.ToString("F2") + " " + bay.orientation.ToString("F2") : "none") + ", outer " + (outer != null ? outer.position.ToString("F2") + " " + outer.orientation.ToString("F2") : "none"));
                    Check(bay != null && (bay.position - c.Bay).magnitude < 0.1f && Vector3.Dot(bay.orientation.normalized, c.BayDir) > 0.9f, M + ": the bay node is where the test puts the port, facing out of it");
                    Check(outer != null && Vector3.Dot(outer.orientation.normalized, c.OuterDir) > 0.9f, M + ": the outer node faces as the test assumes");
                }
                var ports = v.FindPartModulesImplementing<ModuleShipyardPort>();
                L(M + " build ports: " + string.Join(", ", ports.Select(x => x.part.partInfo.name + " free " + x.IsPortFree(out var why) + " " + why).ToArray()));
                var port = ports.First(x => x.part.partInfo.name == "dockingPort2");
                if (c.Anim != null)
                {
                    Check(!BuildAreaCollector.Collect(port, ShipyardConfig.Settings).Ok, M + ": folded, no area");
                    var an = dockPart.FindModulesImplementing<ModuleAnimateGeneric>().First(x => x.animationName == c.Anim);
                    an.Toggle();
                    for (float t = Time.realtimeSinceStartup; Time.realtimeSinceStartup - t < 60 && an.animTime < 0.995f;) yield return null;
                    yield return Wait(2, "unfolded");
                    L(M + " unfolded: animTime " + an.animTime + " " + an.aniState);
                }
                var r = BuildAreaCollector.Collect(port, ShipyardConfig.Settings);
                var pts = m.WorldPoints.Select(w => dockPart.transform.InverseTransformPoint(w)).ToList();
                var b = new Bounds(pts.Count > 0 ? pts[0] : Vector3.zero, Vector3.zero);
                foreach (var p in pts) b.Encapsulate(p);
                L(M + " area: " + r.Summary() + "; part frame " + b.min.ToString("F2") + " .. " + b.max.ToString("F2"));
                Check(r.Ok && (b.size - c.Size).magnitude < 0.2f, M + ": area " + b.size.ToString("F2") + " of " + c.Size.ToString("F2"));
                var vol = r.Result?.Volume;
                Check(vol != null && vol.Contains(new Vec3(0, 0, 0.3), 0.3), M + ": the port is in it");
                ShipyardFlight.Instance.Show(port);
                float size = Mathf.Max(8, c.Size.magnitude);
                Cam(size * 1.5f, 0.5f, 0.7f);
                yield return Wait(4, "camera");
                Shot("bf24-" + c.Part + "-flight"); yield return Wait(1, "shot");
                port.DesignCraftHere();
                yield return WaitReady(M);
                var made = new List<Part>();
                yield return PickAndAttach(c.Tank, h => StackNodes(h, "bottom", EditorLogic.RootPart, port.DockingNode.referenceNode.id), 0, made);
                yield return Wait(2, "check");
                DesignSession.Instance.Check();
                L(M + " blocks: " + string.Join(" | ", DesignSession.Instance.BlockReasons.ToArray()));
                Check(DesignSession.Instance.CanBegin, M + ": a tank on the port can be begun");
                Shot("bf24-" + c.Part + "-editor"); yield return Wait(1, "shot");
                EditorLogic.fetch.exitBtn.onClick.Invoke();
                yield return Wait(3, "exit");
                if (c.Anim != null)
                {
                    for (float t = Time.realtimeSinceStartup; EditorHost.Hosting && Time.realtimeSinceStartup - t < 20;) yield return null;
                    yield return Wait(3, "back in flight");
                    var an = dockPart.FindModulesImplementing<ModuleAnimateGeneric>().First(x => x.animationName == c.Anim);
                    Check(BuildAreaCollector.Collect(port, ShipyardConfig.Settings).Ok, M + ": still an area after the design view");
                    an.Toggle();
                    yield return Wait(1, "collapsing");
                    L(M + " collapsing: animTime " + an.animTime + " " + an.aniState);
                    Check(an.animTime > 0.05f && !BuildAreaCollector.Collect(port, ShipyardConfig.Settings).Ok, M + ": no area while collapsing");
                    for (float t = Time.realtimeSinceStartup; Time.realtimeSinceStartup - t < 60 && an.animTime > 0.005f;) yield return null;
                    yield return Wait(1, "collapsed");
                    Check(!BuildAreaCollector.Collect(port, ShipyardConfig.Settings).Ok, M + ": no area once collapsed");
                }
            }
        }
    }
}
