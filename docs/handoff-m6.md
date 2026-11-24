# M6 handoff (work in progress)

State at handoff: M6 spawning works in game (landed and in orbit, 200 parts, no kick). The release and save/load parts
do not work yet. Last quick run: `runs/20261124-163721` (M4c + M6 only; M4a/M4b/M5 skipped by flags, which are now removed).
That run had 103 CHECK ok and the failures listed under "Open" below.

## Done (in the code)

- `src/KSPShipyard/ShipyardSpawner.cs`: the PLAN §10 path.
  - Puts the construction vessel on rails and holds unpacking.
  - Removes the proxy root from the design node (`StripProxy`; it parses both attN forms, including 1.12's
    `node, id_x|y|z_...`) and calls `LoadShip`.
  - Places the parts through the port's transform.
  - Calls the internal `AssembleForLaunch` (13 parameters, with `fromShipAssembly` true so the new vessel stays packed),
    passing the construction vessel's orbit or landed state.
  - Waits until every part has started, then joins both nodes and calls `root.Couple(port)`.
  - Starts the port's FSM in `st_preattached` and sets the persisted `state`.
  - Unpacks, then watches for 6 s: speed change (orbital energy in orbit, surface speed when landed), part drift and joint force.
  - Triggered from `ShipyardScenario.Complete` when the yard is loaded. Ready-on-load is left for M7.
- Measured results:
  - Landed 200 parts: speed change 0.020 m/s, drift 0.010 m.
  - Orbit, M4c design and 200 parts: 0.0000 m/s, 0 m.
  - Parts, resources (full tanks), TweakScale and the variant all match. The B9 check now reads the value through `Module.Save` (not yet confirmed in game).
- User rule: a Shipyard toolbar button appears only in the hosted design view.
  - `ShipyardJobApp` and the new `ShipyardAreaApp` are now plain MonoBehaviours.
  - They use `StockAppUI.CreatePanel`: the stock GenericAppFrame and list, anchored at stock's top-right position, with no launcher button.
  - `StockAppUI.HoverLock` blocks clicks under the panel.
  - `ShipyardApp` is only created by `EditorHost` (hosted view).
  - Checks: `NoShipyardButton()` runs in flight before, during and after a job, with the job window open and with the area panel open, and in the stock VAB and SPH. All of these passed.
- Flight build-area problem list: moved from IMGUI to `ShipyardAreaApp` (stock panel). Its checks pass.
- Fresh sandbox job window: `StockAppUI.TryGet` now reads the Engineer's Report prefab from `UIAppSpawner.apps` first.
  - `StockAppUI.Reset()` is there for the test.
  - M6 creates the new sandbox `shipyard-dev-fresh`, and the check passes (source `UIAppSpawner/...`).
- Dev driver:
  - `devdriver/M6.cs` holds the tower generator, spawn and match checks, release and save/load checks, and the stock editor visit.
  - `M4c` stores `M4cDesign`.
  - `DevDriver.stockEditorVisit` turns the scenery guard off during the deliberate stock VAB/SPH visit.

## Open (next steps)

1. **Save/load loses PreAttached.** After reloading, the port is `Ready`, although the save holds `state = PreAttached` and
   the vessel reloads whole. Check that the port's and the root's attN entries point at each other in the saved PART nodes
   (`Couple` doesn't write attach nodes; we set `refNode.attachedPart` and the child node before `Couple`; check that both
   survive, e.g. `SetHierarchyRoot`). Read the ModuleDockingNode startup coroutine (ref-decomp/clean/ModuleDockingNode.cs
   around line 1470): what makes it call `StartFSM(st_preattached)` on load?
2. **Release click finds no buttons.** `ClickPaw` saw no labels, because PAW event buttons aren't matched by
   `GetComponentsInChildren<Button>` + TMP text. Use `UIPartActionButton` items (see `OpenPaw`'s `Texts`) and invoke their button.
   Also confirm which label stock shows for a PreAttached port. In 1.12 the active event is `Undock`, which calls `Decouple()`
   when `undockPreAttached`. `Decouple` ("Decouple Node") starts with active=false. If the game shows "Undock", correct PLAN §10's
   wording (unlock, fix, relock, commit).
3. The `M6 orbit 200` case had no save/load between spawn and release, so the release failure there is item 2 alone.
4. The M4c check "opening Shipyard closes Delta-V" failed in both quick runs, but passed in the M5 full run. Its message now
   prints the states. Check whether it is caused by the skip flags (M4a/M4b not run) or by the prefab-source change in `StockAppUI.TryGet`.
5. The joint force always reads 0. Read `attachJoint.Joint.currentForce` after unpack, or drop the metric.
6. Then make the final full run (M4a to M6, no skip flags), look at the screenshots, update the README status line, and remove this file.

To test: uncomment the KSPShipyardDev mapping in the shipyard-dev instance.toml. When done, re-comment it with the exact original line.
