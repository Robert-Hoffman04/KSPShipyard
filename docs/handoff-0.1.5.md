# Handoff: bug-fix pass 9 (0.1.5), work in progress

Stopped early: the context grew too large. Everything below is committed as WIP on `main` and not pushed. Version numbers
are already bumped to 0.1.5 (csproj, `KSPShipyard.version`). The CHANGELOG, the README status and PLAN.md are **not** updated yet,
`tools/package.sh` has not been run, and nothing was imported into with-mod.

New suite: `devdriver/Bugfix9.cs` (BF9), registered in `DevDriver.cs` with the skip flag `shipyard-dev-skip-bugfix9`.
Logs: `runs/20261125-165857` and `runs/20261125-170231` are baselines with the old 0.1.4 code. `runs/bf9-partial-KSP.log` is the
partial run with the fixes, ended by hand after the perf step.

## Item 5: flight UI takes no clicks after the design view. VERIFIED IN GAME after Exit; Begin is untested with the fix

- Root cause: `EditorHost.HideFlightUi` adds a `CanvasGroup` (interactable false) to each flight UI object. `ShowFlightUi`
  then `DestroyImmediate`d it. UGUI `Selectable` caches whether its groups allow interaction, and only updates that cache on a
  CanvasGroup change. Destroying the group does not count, so every flight button stayed `interactable == false` for the rest
  of the session. This explains why it persisted across vessel switches. The baseline log showed no input locks and
  `IsInteractable() == False`.
- Fix (in `EditorHost.ShowFlightUi`): restore alpha, blocksRaycasts and interactable on the group first, then destroy it, then
  `BroadcastMessage("OnCanvasGroupChanged")` on that object.
- Evidence: in the baseline, real clicks after Exit toggled nothing. With the fix, real clicks after Exit toggled RCS, SAS,
  lights, gear and brakes (`CHECK ok`, `runs/bf9-partial-KSP.log`).
- Next step: rerun BF9 to cover the after-Begin and after-spawn passes.
- Pitfall: BF9 finds only `WarpToSunriseButton`, which is masked or hidden while landed (its raycast hits nothing), and no warp
  rate arrows. The time-warp click is therefore not really verified. The same cached-interactable fix applies to it.

## Item 3: intake resources counted as materials. IMPLEMENTED, unit-tested; in game only for stock IntakeAir

- Root cause: only hidden (`isVisible = false`) and listed resources were ignored. CRP's `IntakeAtm` is visible, so it was
  charged. Stock `IntakeAir` is hidden, so it was already ignored.
- Fix:
  - New rule: a resource that any part prefab's `ModuleResourceIntake.resourceName` names is not a material.
    It is cached in `ShipyardConfig.IntakeResources()`, with the new setting `ignoreIntakeResources = true` in `KSPShipyard.cfg`.
  - `JobRules.IsIgnoredResource(s, name, hidden, intake)` is a new overload, and `WithoutIgnored` takes an `intake` function.
  - A configured MATERIAL is never ignored.
- Unit tests: `IntakeResourcesAreNotMaterials` and `IntakeRuleIsConfigurableAndNeverDropsTheMaterial` in `JobRulesTests.cs`.
  `dotnet test` passes (51).
- In game: BF9 checks that a CircularIntake's IntakeAir is left out (passed). shipyard-dev has no part carrying IntakeAtm.
- Next step: update PLAN.md §9.1 item 2 (unlock, edit, relock) and the CHANGELOG.

## Item 2: performance with many parts. IMPLEMENTED, measured in game (fixed build only)

- Causes found (per-part and periodic work):
  - `EditorScope.Enter` and `Exit` set `FlightDriver.pause` with `FieldInfo.SetValue` (boxing) around every design part
    module's Update, FixedUpdate and LateUpdate.
  - `FlightGui.Scan` ran every second over all MonoBehaviours, calling `Attribute.GetCustomAttribute` per object.
  - `IconLighting` called `FindObjectsOfType<Renderer>()` every second.
  - `DesignSession.Check` ran 4 times a second: an O(design boxes × world boxes) SAT test with arrays and closures allocated
    per pair, highlight calls on every red part on every check, and per-box logging at init.
- Fixes:
  - `EditorHostPatches`: a DynamicMethod setter for the pause flag.
  - `FlightGui`: a per-type cache, and the scan runs every 5 s after the first 5 s.
  - `EditorHost`: the icon renderer search covers only the UI master and the editor scene.
  - `DesignSession`:
    - a check on `onEditorShipModified` or `onEditorPartEvent`, otherwise once a second;
    - the geometry tests run only when parts moved;
    - a bounding-sphere broad phase and an allocation-free `Obb.Overlap`;
    - reused lists;
    - highlights set only on change;
    - the proxy root's meshes re-hidden only when the root changes.
- Evidence with the fixed build and 200 design parts:

  | Case | Mean | p95 | Max | GC runs |
  |---|---|---|---|---|
  | Hosted | 21.2 ms | 23.0 ms | 25.5 ms | 0 |
  | Hosted, design changing every frame | 21.2 ms | 23.0 ms | 25.2 ms | 0 |
  | Flight | 20.8 ms | 22.5 ms | — | — |

  The design check takes 0.23 ms. The old code's hosted run in `runs/20261125-170231` had a 74 ms max and 1 GC.
- Next step:
  - Get an old-code measurement with a large *world*, because the user's base had about 325 parts. The overlap cost
    scaled with world boxes, and shipyard-dev's yard is tiny.
  - Collect the stock VAB numbers (the end of BF9).
  - Make sure BF3's part-icon lighting check still passes after the `IconLighting` change, and run bugfix3 too.

## Item 1: craft explodes on spawn. FIX IMPLEMENTED, NOT VERIFIED IN GAME

- Data from with-mod's KSP.log (16:35, `Minimus Fuel Factory`):
  - The design was the user's `Elektron.craft`, 47 parts. Its root is the ReStock+ `restock-engineplate-125-2` on its
    variant-moved `bottom` node, set on the NFC annular truss port `truss-circular-docking-01`.
  - The job completed during on-rails time warp while the base was packed.
  - The spawn ran in the same frame: GoOffRails came about 0.85 s later.
  - Result: speed change 14.4 m/s, then explosions and Suborbit.
  - The same port and base with a cupola-root design (also completed at warp) was fine (0.15 m/s).
- Likely root cause (not yet confirmed):
  - The spawn unpacked the landed construction craft straight after on-rails warp.
  - Stock `Vessel.GoOffRails` hands Krakensbane the orbit velocity minus the rotating-frame velocity.
  - With a stale warp-time orbit, that is up to twice the surface rotation speed (about 9 m/s on Minimus), which fits the
    14 m/s kick. The port and the engine plate look incidental: the joint anchors are computed from the current pose
    (`PartJoint`), so a node offset gives no force.
- Fix:
  - `ShipyardSpawner.CanSpawn` refuses while the craft is packed or in time warp (new loc key `#KSPShipyard_WhySettling`).
  - `ShipyardScenario.Complete` does not spawn in the frame a job completes during warp. `ReadyStep` spawns once the craft
    has been off rails at 1x for 2 s, and also waits if warp is active.
  - The spawner logs the frame velocity, the warp rate and the rotating frame at unpack, and any speed jumps during the watch.
- Next step:
  - Run BF9's "spawn at warp landed" (10000x) and "spawn at warp orbit" (1000x) steps. They use an engine plate on its
    `Boattail-Dark` bottom node with a tank and a Terrier.
  - Ideally also reproduce on old code first: the baseline run stalled at 100000x (no log output for 90 s, so
    launch-test closed KSP). Index 6 and 5 are now used, with heartbeat logging.
  - Optionally verify with the user's save. Copy `Test Base On Minimuss.sfs` into a new save folder in with-mod, merge
    `Ships/VAB/Elektron.craft` on the truss port, Begin, and warp. Never modify the user's `default` save.
- Pitfall: KSP.log is buffered, so the live log lags. Wait for launch-test to finish, matching `^/bin/sh tools/launch-test.sh`.
  A bare `pgrep launch-test` matches other sessions' shells.

## Environment state

- No KSP is running. The user's with-mod KSP was closed at the start, with permission, and has not been restarted.
- shipyard-dev: the DEV DRIVER mapping is commented out again and all skip flags are removed. To run only BF9, uncomment the
  mapping and create the skip flags for m4a, m4b, m4c, m5, m6, bugfix, bugfix3 to bugfix8, m7 and m8.
- kspvfs: commits `7f9dbd1` (stale copy-ups) and `181a082` (deleting old versions) are in. Check the `--dry-run` fix before
  importing.

## Remaining shipping steps

1. Write the CHANGELOG 0.1.5 entry and the README status, and update PLAN.md for the intake rule and the settle-after-warp
   spawn (unlock, edit, relock).
2. Rerun BF9 in full under `tools/launch-test.sh` (watchdog 7000 MB).
3. Commit with the trailer `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
4. Run `tools/package.sh`.
5. Run `kspvfs import dist/KSPShipyard-0.1.5.zip`, then `kspvfs data/instances/with-mod/instance.toml --enable-mod KSPShipyard 0.1.5`.
6. Launch with-mod, check `[KSPShipyard] loaded v0.1.5` in `with-mod/state-v2/root-upper/KSP.log`, and leave it running.
