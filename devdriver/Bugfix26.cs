using System.Collections;
using System.IO;
using System.Linq;
using KSP.UI.Screens;
using KSPShipyard;
using UnityEngine;
using UnityEngine.EventSystems;

// 0.1.26 (BF26): a click on a part icon picks the part up once (Janitor's Closet's run-once icon addon): VAB, design view twice,
// VAB again. Run with shipyard-dev-bugfix26 (text "flight-first": without the first VAB visit) and Janitor's Closet installed.
public partial class ShipyardDevDriver
{
    partial class Runner
    {
        IEnumerator Bf26Click(string where)
        {
            EditorPartIcon icon = null;
            for (float t = Time.realtimeSinceStartup; icon == null && Time.realtimeSinceStartup - t < 20;)
            {
                icon = EditorPartList.Instance != null ? EditorPartList.Instance.GetComponentsInChildren<EditorPartIcon>().FirstOrDefault(i => i.partInfo != null && !i.isGrey && i.btnSpawnPart != null && i.btnSpawnPart.interactable) : null;
                yield return null;
            }
            if (icon == null) { Check(false, "BF26 " + where + ": a part icon"); yield break; }
            int n = icon.GetComponents<MonoBehaviour>().Count(m => m.GetType().Name == "ReplacementClickHandler");
            if (!EditorHost.Hosting) InputLockManager.ClearControlLocks();   // first-run windows (KSP's and other mods') lock the part list
            ExecuteEvents.Execute(icon.gameObject, new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left }, ExecuteEvents.pointerClickHandler);
            var held = EditorLogic.SelectedPart;
            Check(held != null, "BF26 " + where + ": a click on " + icon.partInfo.name + " holds it (Janitor's Closet handlers " + n + ")");
            yield return Wait(1, "held");
            Shot("bf26-" + where.Replace(" ", "-"));
            yield return Wait(1, "shot");
            if (EditorLogic.SelectedPart != null) EditorLogic.fetch.DestroySelectedPart();
            yield return Wait(1, "dropped");
        }

        static string Bf26Buttons() => string.Join(", ", HostedLauncher.VisibleButtons().Select(HostedLauncher.Describe).OrderBy(x => x).ToArray());

        void Bf26Twice(string where)
        {
            var icons = HostedLauncher.VisibleButtons().Select(HostedLauncher.IconName).Where(n => !string.IsNullOrEmpty(n)).GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key + " x" + g.Count()).ToArray();
            L("BF26 " + where + " buttons: " + Bf26Buttons());
            Check(icons.Length == 0, "BF26 " + where + ": no launcher icon twice [" + string.Join(", ", icons) + "]");
        }

        IEnumerator Bugfix26()
        {
            string craft = Path.Combine(KSPUtil.ApplicationRootPath, "saves/" + Save + "/Ships/VAB/ShipyardTestDock.craft");
            File.WriteAllText(craft, Bf24Craft(Bf24Cases[1]));
            Check(AssemblyLoader.loadedAssemblies.Any(a => a.name == "JanitorsCloset"), "BF26: Janitor's Closet is loaded");
            if (!File.ReadAllText(Path.Combine(KSPUtil.ApplicationRootPath, "shipyard-dev-bugfix26")).Contains("flight-first"))
            {
            Step("BF26 VAB first");
            stockEditorVisit = true;
            EditorDriver.StartAndLoadVessel(craft, EditorFacility.VAB);
            yield return WaitScene(GameScenes.EDITOR);
            yield return Wait(8, "VAB");
            yield return Bf26Click("VAB first");
            }
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(15, "space center");   // its late GUI-ready signal must not reach the next scene
            stockEditorVisit = false;
            yield return LaunchYard(craft, "Runway");
            for (int i = 1; i <= 2; i++)
            {
                Step("BF26 design view " + i);
                Bf26Twice("flight before " + i);
                string before = Bf26Buttons();
                var port = FlightGlobals.ActiveVessel.FindPartModulesImplementing<ModuleShipyardPort>().First(x => x.part.partInfo.name == "dockingPort2");
                port.DesignCraftHere();
                yield return WaitReady("BF26");
                yield return Wait(2, "ready");
                yield return Wait(5, "apps");
                Bf26Twice("design view " + i);
                yield return Bf26Click("design view " + i);
                EditorLogic.fetch.exitBtn.onClick.Invoke();
                for (float t = Time.realtimeSinceStartup; EditorHost.Hosting && Time.realtimeSinceStartup - t < 30;) yield return null;
                yield return Wait(6, "back in flight");
                Bf26Twice("flight after " + i);
                Check(Bf26Buttons() == before, "BF26 flight after " + i + ": the same launcher buttons as before");
            }
            Step("BF26 VAB after");
            HighLogic.LoadScene(GameScenes.SPACECENTER);
            yield return WaitScene(GameScenes.SPACECENTER);
            yield return Wait(15, "space center");   // its late GUI-ready signal must not reach the next scene
            stockEditorVisit = true;
            EditorDriver.StartAndLoadVessel(craft, EditorFacility.VAB);
            yield return WaitScene(GameScenes.EDITOR);
            yield return Wait(8, "VAB");
            yield return Bf26Click("VAB after");
        }
    }
}
