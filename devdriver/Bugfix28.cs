using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KSPShipyard;
using UnityEngine;

// 0.1.28 (BF28): Ablator isn't taken from the craft; it costs the same number of units of Ore. Run with shipyard-dev-bugfix28.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        IEnumerator Bugfix28()
        {
            const string M = "BF28";
            string craft = Path.Combine(KSPUtil.ApplicationRootPath, "saves/" + Save + "/Ships/VAB/ShipyardTestDock.craft");
            File.WriteAllText(craft, Bf24Craft(Bf24Cases[1]));
            yield return LaunchYard(craft, "Runway");
            var v = FlightGlobals.ActiveVessel;
            SetRes(v, "Ore", r => r.maxAmount);
            var port = v.FindPartModulesImplementing<ModuleShipyardPort>().First(x => x.part.partInfo.name == "dockingPort2");
            port.DesignCraftHere();
            yield return WaitReady(M);
            var made = new List<Part>();
            yield return PickAndAttach("HeatShield0", h => StackNodes(h, "bottom", EditorLogic.RootPart, port.DockingNode.referenceNode.id), 0, made);
            yield return Wait(1, "attached");
            made[0].Resources["Ablator"].amount = 20;   // the radial tank's Ore must do
            DesignSession.Instance.Check();
            var c = DesignSession.Instance.Cost;
            double mat = c.Materials["Ore"], ore = c.Total["Ore"];
            var app = ShipyardApp.Instance;
            if (!app.IsShowing) { ClickLauncher(app.appLauncherButton); yield return Wait(1.5f, "app"); }
            app.Refresh();
            L(M + " app text: " + app.Text.Replace("\n", " | "));
            L(M + " blocks: " + string.Join(" | ", DesignSession.Instance.BlockReasons.ToArray()));
            Check(Math.Abs(c.Contained["Ablator"] - 20) < 1e-6 && !c.Total.ContainsKey("Ablator") && Math.Abs(ore - mat - 20) < 1e-3, M + ": 20 Ablator cost 20 Ore on top of " + mat + " (" + ore + ")");
            Check(DesignSession.Instance.CanBegin, M + ": can begin without Ablator aboard");
            Shot("bf28-cost"); yield return Wait(1, "shot");
            EditorLogic.fetch.launchBtn.onClick.Invoke();
            yield return WaitClosed(M + " begin");
            yield return Wait(2, "begun");
            var job = DesignSession.LastBegun;
            Check(job != null && job.State == JobState.Running && job.Ledger.Keys.All(k => k == "Ore") && Math.Abs(job.Ledger["Ore"] - ore) < 1e-3, M + ": the job took Ore only (" + job?.Describe() + ")");
        }
    }
}
