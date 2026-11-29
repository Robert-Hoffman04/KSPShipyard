using System.Collections;
using System.Collections.Generic;
using System.Linq;
using KSP.UI;
using KSP.UI.Screens.Flight;
using KSPShipyard;
using UnityEngine;

// 0.1.18 (BF18): the stock Crew tab in the design view seats the construction craft's kerbals (never the KSC roster); the seats
// are kept through a reopen and the job, and the kerbals move from the construction craft only when the craft spawns. A kerbal
// no longer aboard at the spawn leaves the seat empty with a message.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        static string bf18Message;
        const string Bf18Pod = "mk1pod.v2";

        static List<CrewListItem> CrewItems(UIList list)
        {
            var r = new List<CrewListItem>();
            for (int i = 0; i < list.Count; i++) { var c = list.GetUilistItemAt(i)?.GetComponent<CrewListItem>(); if (c != null) r.Add(c); }
            return r;
        }

        /// <summary>Opens the design view with real clicks, puts a Mk1 pod on the port, opens the Crew tab with a real click,
        /// checks the available list and seats the yard's kerbal with a real click on its button.</summary>
        IEnumerator Bf18Assign(string tag, ProtoCrewMember[] seated)
        {
            var port = Port();
            yield return OpenByMenu(tag);
            Check(EditorHost.Ready, tag + ": the design view opens");
            if (!EditorHost.Ready) yield break;
            var el = EditorLogic.fetch;
            var made = new List<Part>();
            yield return PickAndAttach(Bf18Pod, h => StackNodes(h, "bottom", EditorLogic.RootPart, port.DockingNode.referenceNode.id), 0, made);
            Check(made.Count == 1, tag + ": a Mk1 pod is on the port");
            yield return FocusKsp();
            Check(el.crewPanelBtn.gameObject.activeInHierarchy && el.crewPanelBtn.interactable, tag + ": the Crew tab button is shown and enabled");
            yield return OsClick(ScreenCenter(el.crewPanelBtn.gameObject), false);
            yield return Wait(2, "crew tab");
            var d = CrewAssignmentDialog.Instance;
            Check(el.editorScreen == EditorScreen.Crew && d != null, tag + ": a real click opens the Crew tab (screen " + el.editorScreen + ")");
            if (d == null) yield break;
            var yard = port.vessel.GetVesselCrew().Select(c => c.name).ToList();
            var avail = CrewItems(d.scrollListAvail).Select(c => c.GetCrewRef()?.name).ToList();
            var ksc = HighLogic.CurrentGame.CrewRoster.Crew.Where(c => c.rosterStatus == ProtoCrewMember.RosterStatus.Available).Select(c => c.name).ToList();
            var seats = CrewItems(d.scrollListCrew);
            L(tag + ": yard crew [" + string.Join(", ", yard.ToArray()) + "], available list [" + string.Join(", ", avail.ToArray()) + "], KSC available [" + string.Join(", ", ksc.ToArray())
                + "], seats " + seats.Count + " (filled " + seats.Count(s => !s.isEmpty) + ")");
            Check(avail.Count == yard.Count && yard.All(avail.Contains) && !avail.Any(ksc.Contains),
                tag + ": the available list is the yard's kerbals only ([" + string.Join(", ", avail.ToArray()) + "], KSC has " + ksc.Count + " available)");
            Check(seats.Count > 0 && seats.All(s => s.isEmpty), tag + ": the pod's seat starts empty (no auto-crew)");
            Shot("bf18-" + tag.Replace(' ', '-') + "-crew-tab");
            yield return Wait(0.5f, "shot");
            var item = CrewItems(d.scrollListAvail).FirstOrDefault();
            if (item == null) yield break;
            var who = item.GetCrewRef();
            seated[0] = who;
            yield return OsClick(ScreenCenter(item.button.gameObject), false);
            yield return Wait(1.5f, "assigned");
            var m = ShipConstruction.ShipManifest;
            var pcm = m?.GetPartCrewManifest(made[0].craftID);
            Check(pcm != null && pcm.Contains(who) && CrewItems(d.scrollListCrew).Any(s => s.GetCrewRef() == who),
                tag + ": a real click seats " + who.name + " in the pod");
            Check(port.vessel.GetVesselCrew().Contains(who), tag + ": " + who.name + " is still aboard the yard while designing");
            Shot("bf18-" + tag.Replace(' ', '-') + "-assigned");
            yield return Wait(0.5f, "shot");
        }

        IEnumerator Bf18BeginAndSpawn(string tag, ProtoCrewMember who, System.Action<ShipyardJob> afterBegin, List<Part> spawned)
        {
            var el = EditorLogic.fetch;
            yield return FocusKsp();
            yield return OsClick(ScreenCenter(el.launchBtn.gameObject), false);
            yield return WaitClosed(tag + " begin");
            yield return Wait(3, "charged");
            var job = DesignSession.LastBegun;
            Check(job != null && job.State == JobState.Running, tag + ": a real click on Begin started the job (" + (job != null ? job.Describe() : "none") + ")");
            if (job == null) yield break;
            var crewNode = job.Design.GetNode("KSPSHIPYARD_CREW");
            Check(crewNode != null && crewNode.GetValues("seat").Any(v => v.EndsWith("," + who.name)), tag + ": the job's design keeps the seat (" + (crewNode != null ? string.Join("; ", crewNode.GetValues("seat")) : "none") + ")");
            afterBegin?.Invoke(job);
            yield return Wait(3, "after begin");
            job.WorkDone = job.WorkRequired;
            ShipyardScenario.Instance.StepAll();
            float t0 = Time.realtimeSinceStartup;
            bf18Message = null;
            while ((ShipyardSpawner.Busy || ShipyardScenario.Instance.Jobs.Contains(job)) && Time.realtimeSinceStartup - t0 < 60)
            {
                yield return null;
                // Screen messages time out: watch for the crew message while the spawn runs.
                if (bf18Message == null) { var tm = FindText(t => t.Contains("no longer aboard") || t.Contains("boarded")); if (tm != null) { bf18Message = tm.text; Shot("bf18-" + tag.Replace(' ', '-') + "-message"); } }
            }
            L(tag + " crew message seen: " + (bf18Message ?? "none"));
            L(tag + " spawn result: " + (ShipyardSpawner.Last != null ? ShipyardSpawner.Last.Message : "none"));
            if (ShipyardSpawner.Last != null) spawned.AddRange(ShipyardSpawner.Last.Parts);
            yield return Wait(2, "crew spawned");
        }

        IEnumerator Bugfix18(string yardCraft)
        {
            const string M = "BF18";
            // ---------------- moved: seat the yard's engineer, reopen, Begin, spawn
            Step("BF20 professions");
            foreach (var t in new[] { "Engineer+", "Pilot-", "Scientist-", "Tourist-", "ShipyardTestTechnician+", "ShipyardTestMechanic+", "ShipyardTestMedic-" })
            {
                string name = t.Substring(0, t.Length - 1);
                var pcm = HighLogic.CurrentGame.CrewRoster.GetNewKerbal(name == "Tourist" ? ProtoCrewMember.KerbalType.Tourist : ProtoCrewMember.KerbalType.Crew);
                if (name != "Tourist") KerbalRoster.SetExperienceTrait(pcm, name);
                bool is_ = ConstructionContext.IsEngineer(pcm);
                Check(pcm.experienceTrait.Config.Name == name && is_ == t.EndsWith("+"),
                    "BF20: " + name + " (TypeName '" + pcm.experienceTrait.TypeName + "', title '" + pcm.experienceTrait.Title + "') can build: " + is_);
                HighLogic.CurrentGame.CrewRoster.Remove(pcm.name);
            }
            Step(M + " moved");
            yield return LaunchYard(yardCraft);
            yield return FocusKsp();
            var seated = new ProtoCrewMember[1];
            yield return Bf18Assign(M + " moved", seated);
            var who = seated[0];
            if (who == null || !EditorHost.Ready) { Check(false, M + ": nothing assigned"); yield break; }
            // Close and reopen (the VAB/SPH switch reopens the design view with the design): the seat is kept.
            var el = EditorLogic.fetch;
            yield return OsClick(ScreenCenter(el.switchEditorBtn.gameObject), false);
            float t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < 10 && EditorHost.Ready) yield return null;
            yield return WaitReady(M + " reopen");
            yield return Wait(2, "reopened");
            el = EditorLogic.fetch;
            yield return FocusKsp();
            yield return OsClick(ScreenCenter(el.crewPanelBtn.gameObject), false);
            yield return Wait(2, "crew tab");
            var d = CrewAssignmentDialog.Instance;
            var seats = d != null ? CrewItems(d.scrollListCrew) : new List<CrewListItem>();
            var avail = d != null ? CrewItems(d.scrollListAvail) : new List<CrewListItem>();
            Check(seats.Any(s => s.GetCrewRef() == who) && avail.Count == 0, M + " reopen: " + who.name + " is still seated after the design view closed and reopened (seats [" + string.Join(", ", seats.Select(s => s.isEmpty ? "-" : s.GetName()).ToArray()) + "], available " + avail.Count + ")");
            Shot("bf18-reopened-crew-tab");
            yield return Wait(0.5f, "shot");
            var vessel = Port().vessel;
            var yardPod = vessel.parts.First(p => p.protoModuleCrew.Contains(who));
            var spawned = new List<Part>();
            yield return Bf18BeginAndSpawn(M + " moved", who, job => Check(vessel.GetVesselCrew().Contains(who) && job.Rate > 0,
                M + " moved: after Begin " + who.name + " is still aboard the yard and working (rate " + job.Rate + ")"), spawned);
            var pod = spawned.FirstOrDefault(p => p != null && p.partInfo.name == Bf18Pod);
            Check(pod != null && pod.protoModuleCrew.Contains(who) && who.seat != null && who.seat.part == pod,
                M + " moved: " + who.name + " is in the new pod's seat (" + (pod != null ? string.Join(", ", pod.protoModuleCrew.Select(c => c.name).ToArray()) : "no pod") + ")");
            Check(!yardPod.protoModuleCrew.Contains(who) && vessel.GetVesselCrew().Count(c => c == who) == 1 && ShipyardSpawner.Last.CrewMoved == 1,
                M + " moved: the yard's pod no longer has " + who.name + " (yard pod crew " + yardPod.protoModuleCrew.Count + ")");
            var portraits = KerbalPortraitGallery.Instance != null ? KerbalPortraitGallery.Instance.Portraits.Select(p => p.crewMemberName).ToList() : new List<string>();
            Check(portraits.Contains(who.name), M + " moved: the portrait shows " + who.name + " ([" + string.Join(", ", portraits.ToArray()) + "])");
            Cam(14, 0.3f, 2.2f);
            yield return Wait(1, "cam");
            Shot("bf18-moved-spawned");
            yield return Wait(0.5f, "shot");

            // ---------------- skipped: the seated kerbal goes on EVA before the spawn
            Step(M + " skipped");
            yield return LaunchYard(yardCraft);
            yield return FocusKsp();
            seated[0] = null;
            yield return Bf18Assign(M + " skipped", seated);
            who = seated[0];
            if (who == null || !EditorHost.Ready) { Check(false, M + " skipped: nothing assigned"); yield break; }
            vessel = Port().vessel;
            spawned.Clear();
            KerbalEVA eva = null;
            yield return Bf18BeginAndSpawn(M + " skipped", who, job =>
            {
                var from = vessel.parts.First(p => p.protoModuleCrew.Contains(who));
                eva = FlightEVA.fetch.spawnEVA(who, from, from.airlock, true);
                L(M + " skipped: " + who.name + " on EVA: " + (eva != null));
                StartCoroutine(BackToYard(vessel));
            }, spawned);
            pod = spawned.FirstOrDefault(p => p != null && p.partInfo.name == Bf18Pod);
            var msg = bf18Message;
            Check(pod != null && pod.protoModuleCrew.Count == 0 && ShipyardSpawner.Last.CrewMoved == 0 && msg != null && msg.Contains("no longer aboard"),
                M + " skipped: the craft spawned with the seat empty and a message (" + (msg ?? "no message") + ")");
            Check(!vessel.GetVesselCrew().Contains(who) && who.rosterStatus != ProtoCrewMember.RosterStatus.Dead, M + " skipped: " + who.name + " stays on EVA (" + who.rosterStatus + ")");
            Shot("bf18-skipped-spawned");
            yield return Wait(0.5f, "shot");
        }

        IEnumerator BackToYard(Vessel yard)
        {
            yield return new WaitForSecondsRealtime(2);
            if (yard != null && FlightGlobals.ActiveVessel != yard) FlightGlobals.ForceSetActiveVessel(yard);
        }
    }
}
