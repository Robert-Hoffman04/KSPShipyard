using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using KSPShipyard;
using KSPShipyard.Geometry;
using UnityEngine;

// 0.1.23 (BF23): Sterling Systems' pads as ground markers. Run with shipyard-dev-bugfix23.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        static string Bf23Size(BuildAreaReport r)
        {
            if (!(r.Result?.Volume is GroundPrism g)) return "none";
            return (g.Polygon.Max(p => p.X) - g.Polygon.Min(p => p.X)).ToString("F1") + " x " + (g.Polygon.Max(p => p.Y) - g.Polygon.Min(p => p.Y)).ToString("F1");
        }

        static double Bf23Area(BuildAreaReport r)
        {
            if (!(r.Result?.Volume is GroundPrism g)) return 0;
            double a = 0; int n = g.Polygon.Count;
            for (int i = 0; i < n; i++) { var p = g.Polygon[i]; var q = g.Polygon[(i + 1) % n]; a += p.X * q.Y - q.X * p.Y; }
            return Math.Abs(a / 2);
        }

        Vessel Bf23Spawn(string part, Vessel near, float distance, float bearing)
        {
            var b = near.mainBody;
            Vector3d up = (near.transform.position - b.position).normalized;
            Vector3d north = Vector3d.Exclude(up, b.transform.up).normalized, east = Vector3d.Cross(up, north);
            double a = bearing * Math.PI / 180;
            Vector3d s = (Vector3d)near.transform.position + distance * (Math.Cos(a) * north + Math.Sin(a) * east);
            double alt = b.GetAltitude(s);
            if (Physics.Raycast((Vector3)(s + up * 80), -(Vector3)up, out var hit, 300f, 1 << 15)) alt = b.GetAltitude(hit.point);
            var node = ProtoVessel.CreateVesselNode(part, VesselType.Base, new Orbit(near.orbit), 0,
                new[] { ProtoVessel.CreatePartNode(part, ShipConstruction.GetUniqueFlightID(HighLogic.CurrentGame.flightState)) });
            node.SetValue("sit", "LANDED"); node.SetValue("landed", "True");
            node.SetValue("lat", b.GetLatitude(s).ToString("R", CultureInfo.InvariantCulture));
            node.SetValue("lon", b.GetLongitude(s).ToString("R", CultureInfo.InvariantCulture));
            node.SetValue("alt", (alt + 0.2).ToString("R", CultureInfo.InvariantCulture));
            node.SetValue("hgt", "0.2");
            node.SetValue("rot", KSPUtil.WriteQuaternion(Quaternion.Inverse(b.bodyTransform.rotation) * Quaternion.LookRotation((Vector3)north, (Vector3)up)));
            return HighLogic.CurrentGame.AddVessel(node)?.vesselRef;
        }

        BuildAreaReport Bf23Collect(string what)
        {
            var r = BuildAreaCollector.Collect(Port(), ShipyardConfig.Settings);
            L("BF23 " + what + ": " + r.Summary() + " size " + Bf23Size(r) + " area " + Bf23Area(r).ToString("F1"));
            return r;
        }

        IEnumerator Bugfix23()
        {
            Step("BF23");
            string craft = Path.Combine(KSPUtil.ApplicationRootPath, "saves/" + Save + "/Ships/VAB/ShipyardTestPadYard.craft");
            File.WriteAllText(craft, BuildCraft("ShipyardTestPadYard", GroundMarker, new (float, float, float)[0], crewAndOre: true));
            if (Flag("shipyard-dev-bugfix23-own")) { yield return Bf23Own(craft); yield break; }
            CheatOptions.NoCrashDamage = true; CheatOptions.UnbreakableJoints = true;
            yield return LaunchYard(craft, "Runway");
            const double circle = 485.2;   // 24-gon of radius 12.5
            var r = Bf23Collect("no pad");
            Check(!r.Ok, "BF23 no lamps and no pad: no area");
            var v = FlightGlobals.ActiveVessel;
            var pads = new List<Vessel>();
            foreach (var part in new[] { "strl-site-circ-pad01", "strl-site-rect-field01", "strl-site-circ-pad02" })
            {
                var pv = Bf23Spawn(part, v, part.Contains("rect") ? 130 : 90, 0);
                if (pv != null && part.Contains("rect"))
                {
                    // Held still and level: a switch to another size next to the launch pad would push it over.
                    yield return Wait(2, "unpack");
                    pv.parts[0].rb.isKinematic = true;
                    pv.parts[0].transform.rotation = Quaternion.FromToRotation(pv.parts[0].transform.up, (pv.transform.position - v.mainBody.position).normalized) * pv.parts[0].transform.rotation;
                }
                yield return Wait(15, "pad");
                Check(pv != null && pv.loaded, "BF23 " + part + " spawned, loaded, " + pv?.situation);
                if (pv == null) continue;
                foreach (var c in pv.parts[0].GetComponentsInChildren<Collider>()) L("BF23 collider " + c.name + " trigger " + c.isTrigger + " size " + c.bounds.size);
                var m = pv.parts[0].FindModuleImplementing<ModuleBuildPad>();
                r = Bf23Collect(part);
                if (part.EndsWith("pad02")) Check(m == null && !r.Ok, "BF23 the landing pads are not a build site");
                else if (part.Contains("circ"))
                {
                    Check(m != null && r.Ok && r.PlacedMarkers == 1 && Math.Abs(Bf23Area(r) - circle) < 2, "BF23 pad 25 nearby makes the 25 m circle (" + Bf23Area(r) + ")");
                    var up = (pv.transform.position - v.mainBody.position).normalized;
                    Check(Math.Abs(Vector3.Dot(m.WorldPoints.First() - pv.parts[0].transform.position, pv.parts[0].transform.up) - 0.3f) < 0.01f, "BF23 points on the top");
                    var top = pv.parts[0].FindModelTransform("top");
                    var mid = m.WorldPoints.Aggregate(Vector3.zero, (x, y) => x + y) / m.WorldPoints.Count();
                    Check((mid - top.position).magnitude < 0.05f, "BF23 circle centred on the pad's top node (" + (mid - top.position).magnitude + " m off)");
                    ShipyardFlight.Instance.Show(Port());
                    Cam(110, 0.5f, 0); yield return Wait(3, "show"); Shot("bf23-1-circle"); yield return Wait(1, "shot");
                    m.markerType = "None";
                    Check(!Bf23Collect("None").Ok, "BF23 Marker type None turns it off");
                    m.markerType = "Ground";
                    // the part menu offers only None and Ground
                    var opt = m.Fields["markerType"].uiControlFlight as UI_ChooseOption;
                    Check(opt != null && string.Join(",", opt.options) == "None,Ground" && opt.display.Length == 2, "BF23 menu options None, Ground");
                    var paw = new List<string>();
                    // (the pad is another vessel: the setting is an unfocused field, as on planted lamps)
                    Check(m.Fields["markerType"].guiActiveUnfocused, "BF23 setting also on a pad of another craft");
                    // a second part of the pad's vessel would not matter: pads count on any landed vessel
                }
                else
                {
                    var sw = pv.parts[0].Modules.Cast<PartModule>().First(x => x.moduleName == "ModuleB9PartSwitch" && (string)x.GetType().GetField("moduleID").GetValue(x) == "Span");
                    var f = sw.Fields["currentSubtypeName"] ?? sw.Fields["currentSubtypeIndex"];
                    var subs = sw.GetType().GetField("subtypes")?.GetValue(sw) as IList;
                    foreach (var (name, x, z) in new[] { ("25a", 25.0, 50.0), ("25b", 25, 100), ("25c", 25, 150), ("50", 50, 100), ("100", 100, 100) })
                    {
                        Bf23Switch(sw, name);
                        yield return Wait(2, "switched");
                        pv.Landed = true;   // held still, so it has no ground contact of its own
                        r = Bf23Collect("field " + name);
                        var lp = m.WorldPoints.Select(w => pv.parts[0].transform.InverseTransformPoint(w)).ToList();
                        L("BF23 situation " + pv.situation + ", own frame " + string.Join(" ", lp.Select(w => w.ToString("F2")).ToArray()));
                        Check(lp.Count == 4 && lp.All(w => Mathf.Abs(Mathf.Abs(w.x) - (float)x / 2) < 0.01f && Mathf.Abs(Mathf.Abs(w.z) - (float)z / 2) < 0.01f && Mathf.Abs(w.y - 0.3f) < 0.01f), "BF23 field " + name + ": only the shown size's corners");
                        var col = pv.parts[0].GetComponentsInChildren<MeshCollider>().First(k => !k.isTrigger);
                        var cs = Vector3.Scale(col.sharedMesh.bounds.size, col.transform.lossyScale);
                        L("BF23 collider mesh " + cs);
                        Check(r.Ok && Math.Abs(Bf23Area(r) - x * z) < 2, "BF23 field " + name + " area " + Bf23Area(r).ToString("F1") + " of " + x * z);
                        if (name == "25b") { Cam(220, 0.6f, 0); yield return Wait(2, "cam"); Shot("bf23-2-field"); yield return Wait(1, "shot"); }
                    }
                    Bf23Switch(sw, "25a");
                }
                if (pv != null) { ShipyardFlight.Instance.Hide(); pv.Die(); yield return Wait(2, "removed"); }
            }

            yield return Bf23Own(craft);
        }

        /// <summary>A yard standing on each pad, launched normally on the runway: its area in flight, and a tank on the port in the
        /// design view.</summary>
        IEnumerator Bf23Own(string craft)
        {
            CheatOptions.NoCrashDamage = false; CheatOptions.UnbreakableJoints = false;
            foreach (bool rect in new[] { false, true })
            {
                string tag = rect ? "field" : "circle", pad = rect ? "strl-site-rect-field01" : "strl-site-circ-pad01", node = rect ? "top01" : "top";
                Step("BF23 own " + tag);
                if (HighLogic.LoadedScene != GameScenes.SPACECENTER)
                {
                    HighLogic.LoadScene(GameScenes.SPACECENTER);
                    yield return WaitScene(GameScenes.SPACECENTER);
                    yield return Wait(3, "space center");
                }
                string own = Path.Combine(KSPUtil.ApplicationRootPath, "saves/" + Save + "/Ships/VAB/ShipyardTestOwnPad.craft");
                string text = File.ReadAllText(craft).Replace("ShipyardTestPadYard", "ShipyardTestOwnPad");
                int at = text.IndexOf("\tattN = top,", text.IndexOf("part = mk1pod.v2_30\n"));
                text = text.Insert(at, "\tlink = " + pad + "_50\n");
                at = text.IndexOf("\n", text.IndexOf("\tattN = top,", at)) + 1;
                text = text.Insert(at, "\tattN = bottom," + pad + "_50\n");
                var sb = new System.Text.StringBuilder(text);
                var rel = new Vector3(0, -0.4050379f - 0.3f, 0);
                var pos = new Vector3(0, 10 - 1.86f - 0.6423756f, 0) + rel;
                string sub(string id, string v) => "\tMODULE\n\t{\n\t\tname = ModuleB9PartSwitch\n\t\tisEnabled = True\n\t\tmoduleID = " + id + "\n\t\tcurrentSubtype = " + v + "\n\t}\n";
                Part(sb, pad + "_50", pos, Quaternion.identity, rel, 0, new List<string>(), new[] { node + ",mk1pod.v2_30" }, null,
                    (rect ? sub("Span", "25a") : sub("BlastShield", "On")) + sub("Underground", "Off"));
                File.WriteAllText(own, sb.ToString());
                yield return LaunchYard(own, "Runway");
                var v = FlightGlobals.ActiveVessel;
                var r = Bf23Collect("own " + tag);
                var under = v.parts.First(p => p.partInfo.name == pad);
                L("BF23 own parts " + v.parts.Count + " " + v.situation + ", pad underground shown " + (under.FindModelTransform("Underground")?.gameObject.activeInHierarchy));
                Check(v.parts.Count == 5 && r.Ok && r.CraftMarkers == 1 && Math.Abs(Bf23Area(r) - (rect ? 1250 : 485.2)) < 3, "BF23 " + tag + " under the yard: area " + Bf23Area(r).ToString("F1"));
                ShipyardFlight.Instance.Show(Port());
                Cam(rect ? 48 : 38, 0.4f, 0.6f);
                yield return Wait(4, "camera");
                Shot("pic2-" + tag + "-flight"); yield return Wait(1, "shot");
                Port().DesignCraftHere();
                yield return WaitReady("BF23 " + tag);
                var made = new List<Part>();
                yield return Bf21Place("fuelTankSmallFlat", made);
                yield return Wait(2, "check");
                L("BF23 design blocks: " + string.Join(" | ", DesignSession.Instance.BlockReasons.ToArray()));
                Check(EditorHost.Hosting && DesignSession.Instance.CanBegin, "BF23 " + tag + ": a tank on the port can be begun in the design view");
                var app = ShipyardApp.Instance;
                Shot("pic2-" + tag + "-editor-a"); yield return Wait(1, "shot");
                foreach (var c in FindObjectsOfType<VABCamera>()) c.SetCamCoordsFromPosition(EditorLogic.RootPart.transform.position + new Vector3(0.7f, 0.5f, 0.7f).normalized * (rect ? 48 : 38));
                yield return Wait(3, "camera");
                Shot("pic2-" + tag + "-editor-b"); yield return Wait(1, "shot");
                EditorLogic.fetch.exitBtn.onClick.Invoke();
                yield return Wait(2, "exit");
            }
        }

        static void Bf23Switch(PartModule sw, string name)
        {
            var t = sw.GetType();
            var subs = (IList)t.GetField("subtypes").GetValue(sw);
            int i = 0; foreach (var s in subs) { if ((string)s.GetType().GetField("subtypeName").GetValue(s) == name) break; i++; }
            var mm = t.GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            var f = mm.FirstOrDefault(x => x.Name == "SwitchSubtype" && x.GetParameters().Length == 1);
            L("BF23 switch via " + f + " to " + name + " index " + i);
            f.Invoke(sw, new object[] { f.GetParameters()[0].ParameterType == typeof(int) ? (object)i : name });
        }
    }
}
