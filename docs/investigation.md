# Investigation notes (KSP 1.12, with-mod install)

These notes come from decompiling `Assembly-CSharp.dll` with ilspycmd. Run it with
`DOTNET_ROLL_FORWARD=Major`, because the installed tool targets .NET 6 and only .NET 8 is present.
The decompiled output is kept out of the repo (`ref-decomp/` is gitignored). Regenerate it with:

```sh
export PATH=$HOME/.dotnet:$HOME/.dotnet/tools:$PATH DOTNET_ROOT=$HOME/.dotnet DOTNET_ROLL_FORWARD=Major
M=<KSP>/KSP_x64_Data/Managed
ilspycmd -t EditorLogic $M/Assembly-CSharp.dll -r $M > ref-decomp/EditorLogic.cs
```

## Editor and EVA construction

- `EditorLogicBase : MonoBehaviour` is shared by `EditorLogic` (VAB/SPH) and
  `EVAConstructionModeEditor`. It only holds helpers:
  - `partRotationInputUpdate`, the attach-node icon helpers, `FindPartSurface` (surface raycast),
    `FindPartsInChildren`, `CreateSelectedPartIcon`.
  - Snapping, symmetry, picking and the part list are all in the subclasses.
- `EVAConstructionModeEditor` works on **real parts in the flight scene**:
  - `AttachPart` → `KerbalEVA.Weld(part)`. `DropAttachablePart` → `GetProtoVesselNode` makes the
    dropped part its own vessel.
  - Mass limits, inventory slots and kerbal assistance (`UpdateAssistingKerbals`) all assume one
    part at a time.
  - Its gizmos (rotate/offset) are the editor's `EditorGizmos` classes. These work in flight,
    which is useful for a later in-flight editor (plan M7).
- `EditorLogic` buttons are public fields wired in `Start`:
  - `saveBtn → saveShip`
  - `exitBtn → exitEditor`
  - `launchBtn → launchVessel`
  - `loadBtn → loadShip`
  - `newBtn → NewShip`

  So Shipyard can swap listeners without Harmony.
- Launch path: `launchVessel(site)` → `ShipConstruction.CreateBackup(ship)` → (dialogs) →
  `goForLaunch()` → `FlightDriver.StartWithNewLaunch(savedCraftPath, FlagURL, site, ShipManifest)`.
- `EditorDriver.Awake` loads the building with
  `SceneManager.LoadScene("VABscenery"|"SPHscenery", LoadSceneMode.Additive)`. It also turns
  `VABCamera`/`SPHCamera` on or off on the scene's `EditorCamera`.
- `EditorDriver.Start` (a coroutine) does the following:
  - `GamePersistence.LoadGame("persistent", ...).Load()`: entering the editor reloads the
    persistent save, so it must be saved first.
  - Busy-waits for `GameObject.Find("VABCrew"/"SPHCrew")`, then for the scenery root
    `"VABscenery"/"SPHscenery"`.
  - Reads `UpgradeableInteriorScene` from the root's children. Level 2 VAB also looks up
    `model_props`, `model_vab_prop_truck_01` and `model_vab_elevators`.
  - Then calls `EditorBounds.CenterSceneryOrigin(root)`.
  - Also sets `RenderSettings.customReflection` to `vabCamera.VABReflection` /
    `sphCamera.SPHReflection`.

  A stand-in hierarchy with those names lets the editor start without the building.
- `EditorBounds` (public static `Instance`) has public fields for the camera and placement
  limits: `constructionBounds`, `cameraOffsetBounds`, `cameraStartDistance`,
  `cameraMinDistance`, `cameraMaxDistance`, `rootPartSpawnPoint`, `sceneryCenter`, plus
  `SetExtents`.
- `EditorDriver.StartAndLoadVessel(fullFilePath, facility)` opens the editor with a craft
  loaded. KSPOnDemandTextures' devdriver already uses it successfully.

## Ship construction and spawning

- `ShipConstruct.GetShipMass(out dryMass, out fuelMass)` gives the design's dry mass for material cost.
- `ShipConstruct.SaveShip() : ConfigNode` and `ShipConstruct.LoadShip(ConfigNode[, uint persistentID])`.
- `ShipConstruction.AssembleForLaunch(ship, landedAt, displayLandedAt, flag, game, crew)` is
  public; it calls the internal overload below with `isLanded: true`.
- The internal overload adds orbit support:

  ```
  AssembleForLaunch(ShipConstruct, string landedAt, string displaylandedAt, string flagURL, Game,
      VesselCrewManifest, bool fromShipAssembly, bool setActiveVessel, bool isLanded,
      bool preCreate, Orbit orbit, bool orbiting, bool isSplashed) : Vessel
  ```

  It takes an `Orbit`, so it's the right tool for spawning in orbit. Reach it via reflection or a
  publicised reference.
- `ShipConstruction.CalculateCraftSize`, `FindCraftCenter` and `PutShipToGround(ship, spawnPoint)`
  are available for sizing and placement.
- `FlightDriver.StartAndFocusVessel(string saveName | Game, int vesselIdx)` loads into flight
  focused on one vessel (by index into `flightState.protoVessels`).
- `Part.Couple(Part tgtPart)` merges vessels (used by docking). `Part.decouple(float)` splits
  them. `Part.SetHierarchyRoot`.

## Docking ports

- `ModuleDockingNode` has public `fsm` and `st_preattached`.
- On startup, if `referenceNode.attachedPart` is set (something attached in the editor), it
  calls `fsm.StartFSM(st_preattached)`.
- `PreAttached` turns on the `Decouple` event. `Decouple()` → `part.decouple()` plus ejection
  force, then the `on_undock` event.

  So a craft attached directly to a port is released with stock **Decouple node**, which is the
  plan's completion mechanic.

## Install facts (with-mod instance)

- Harmony2 is installed (`000_Harmony/0Harmony.dll`). The KSPOnDemandTextures build props
  already reference it.
- CommunityResourcePack v112.0.1 is installed and defines `MaterialKits` (the plan's default
  material).
- Visual mods that hook cameras (these matter for the snapshot): Scatterer, StockVolumetricClouds,
  Deferred, ParallaxContinued (+ OuterParallax), Kopernicus.
- Not installed: Extraplanetary Launchpads, KIS/KAS, Kerbal Construction Time.

## Prior art

- Extraplanetary Launchpads 6.99.x (KSP 1.12, GPL-3.0):
  - Builds `.craft` files at pads and orbital docks from RocketParts.
  - Survey stakes need KIS.
  - Forum reports include stakes not registering, and a freeze when launching from an orbital
    dock. Spawn physics is a known hard area.

## Resolved: spawn jerk on clipped autostrutted parts (drag rendering clones)

Reported against 0.1.5 (bug A, tabled in 0.1.6): a craft built on the user's base (`Mun Fuel Factory`, 325 parts, landed
PRELAUNCH on Minmus; Elektron design, 47 parts, root `restock-engineplate-125-2` on the NFC `truss-circular-docking-01` port,
NFLV Rutherfords clipping into the base's sunshield) jerks up and twists the base when it is placed, with or without warp.

**Reproduction.** with-mod, dev driver suite `devdriver/Bugfix10.cs`, run when the KSP root holds a flag file
`shipyard-dev-repro` with `saveFolder|saveName|craftFile|portPartName` (used: `shipyard-repro|persistent|Elektron.craft|truss-circular-docking-01`,
a copy of the user's `Test Base On Minimuss.sfs` and `Elektron.craft`). 100 % reproducible: speed change 2.0-2.5 m/s at
+0.01 s, part drift ~12 m, base root moved 34-81 m and turned 93-180 deg, base parts break off after a few seconds.

**Ruled out (logged, runs 2026-11-25 21:11-22:27):**
- collisions with the base: every overlapping new-part/base collider pair is ignored before the unpack (887 pairs, 0 not ignored);
- the base moving on rails: root moved 0.000 m before the unpack;
- part variants: `ModulePartVariants.UpdatePartPosition` moves nothing during the spawn;
- stale orgPos/orgRot: every part's pristine pose (vessel + orgPos/orgRot) equals its real pose and every joint has 0 anchor
  error right before the first physics step;
- **KSPCF `AutoStrutDrift`**: with it switched off (test-only MM patch) the kick is identical (2.007 m/s, 11.9 m). The 14
  autostruts (9 Rutherfords `ForceGrandparent` -> the port, `fuelTank.long` -> the port, ...) are rebuilt by stock
  `Part.SecureAutoStruts` after the first physics step, from the already displaced poses (0 error at creation): they are a
  consequence, not the cause;
- no `ConfigurableJoint` of a new part loses its connected body.

**What happens.** In the very first physics simulation step after the unpack (between the last `FixedUpdate` script, execution
order +32000, and the first `WaitForFixedUpdate`), the two ReStock engine plates (`restock-engineplate-125-2`, the craft's root,
and the mid-craft `EnginePlate5`) are teleported to about the **world origin** (the floating origin, which is next to the base's
root): 3.1 m and 11.9 m, rigidbody velocity 0 (a constraint, not a push). Everything jointed to them is dragged after them at
70-600 m/s, which is the kick.

**Lead (confirmed).** At the unpack, `FindObjectsOfType<Joint>()` shows extra `ConfigurableJoint`s, **locked** (`Locked/Locked`),
on GameObjects named `nflv-engine-rutherford-1(Clone) Drag Rendering Clone` (connected to `restock-engineplate-125-2`) and
`nflv-engine-rutherford-vac-1(Clone) Drag Rendering Clone` (connected to `EnginePlate5`): drag-cube render clones of the
engines that still carry a copy of the engine's attach joint, sitting at the render position near the world origin. The
plates being pulled to exactly that point with zero velocity fits a locked joint to a clone. with-mod runs **KSPCF
`DragCubeGeneration`**, which replaces stock drag-cube rendering; it logged `Creating drag cubes for part
'nflv-engine-rutherford-1'` (x9) and `'nflv-engine-rutherford-vac-1'` while the new parts started (before the couple), and the
clones evidently outlive the unpack. A Harmony postfix on stock `DragCubeSystem.SetupPartForRender` that strips joints from the
clone did **not** help, most likely because KSPCF's generator does not go through it.

**Resolved in 0.1.9 (cause proven).** The Rutherfords (NFLV) carry a B9PartSwitch mesh switch; when they start in flight
B9PartSwitch refreshes their drag cubes (`ModuleB9PartSwitch.RecalculateDragCubes` -> `DragCubeSystem.SetupDragCubeCoroutine`
on the live part). Both KSPCF `DragCubeGeneration` (`RenderDragCubesOnCopy`) and stock (`RenderDragCubesCoroutine` /
`SetupPartForRender`) render on `Object.Instantiate(livePart, Vector3.zero, ...)`: a copy at the world origin that keeps the
part's `Rigidbody` and its attach `ConfigurableJoint` (locked, `connectedBody` = the real parent's rigidbody). Neither removes
them; the copy lives for a frame per cube (KSPCF `DestroyImmediate` at the end; stock deferred `Destroy`). Any physics step
while it exists pulls the real parent (the engine plates) to the world origin. Disabling KSPCF `DragCubeGeneration`
(test-only MM patch) did **not** remove the kick (2.60 m/s, 11.8 m) because stock does the same thing.

Fix (`ShipyardSpawner`): during a spawn, a `TimingManager` FixedUpdate hook at `BetterLateThanNever` (just before each physics
step) removes every `Joint` on a GameObject named `* Drag Rendering Clone` and makes its rigidbody kinematic with no
collisions; and after the new parts start the spawner waits (up to 5 s) until no clone is left before coupling and unpacking.
Run on the reporter's base (BF10, with-mod): 10 clone joints removed (9 to `restock-engineplate-125-2`, 1 to `EnginePlate5`,
all clones at (0,0,0)), drag cubes done 0.2 s after the parts started.

| BF10 on the reporter's base | speed change | part drift | base root | parts / breaks |
|---|---|---|---|---|
| 0.1.8 | 2.005 m/s | 11.94 m | 36.1 m, 96.7 deg | base breaks up at +8 s (372 -> 86 parts) |
| 0.1.8, KSPCF DragCubeGeneration off | 2.60 m/s | 11.84 m | 60.0 m, 116.5 deg | 109 parts lost |
| 0.1.9 | 0.148 m/s | 0.0036 m | 0.002 m, 0.00 deg | 372 parts, 0 deaths, 0 joint breaks, ground speed 0.000 m/s at +1-10 s |

The remaining 0.15 m/s peak is not a kick: in the first 10 physics steps after the unpack the speed change stays at
0.001-0.013 m/s and the parts moving fastest relative to the root are the base's own (`Benjee10.base.HDU.attic`,
`nflv-docking-5-1`, 0.2-0.4 m/s), not the new parts; it builds up later as the 325-part base settles on its joints. BF10's
strict 0.1 m/s check still reports it.

## Refit of docked ships (PLAN §14, issue #4, 0.1.29)

Working notes for `Refit.cs` (`RefitState`).

- **The docked ship.** The part on the port: the other docking node (`otherNode`, a stock dock), else the part on the
  port's reference node (PreAttached, e.g. a craft this mod spawned), else the part with `dockedPartUId`. The ship is every
  part reachable from it in the vessel's part tree without passing the port, so it works whichever side holds the
  vessel's root.
- **The design.** KSP's own `ShipConstruct.SaveShip` on `[port, ship parts...]` (a `new ShipConstruct(facility)` with
  those flight parts), with session craft ids written into the parts for the call and restored after it. The output is
  shaped into the design form `DesignSession.SaveDesign` writes: proxy root first (a bare copy of the port, its variant
  only), poses relative to the port, the tree's `link`s re-rooted at the port, references to construction-craft parts
  dropped, docked pairs joined on their attach nodes (a stock dock is not on either attach node, so `attN` would say
  `Null`), and docking states `Ready` as in a saved craft. The editor opens it through the normal reopen path
  (`EditorHost.Open(port, design)`, a craft file), so all editing is stock.
- **Kept, added, removed.** `ShipConstruct.LoadShip` keeps `craftID` from the file (`part.craftID = uint.Parse(...)`), and
  the editor's undo and reopen go through SaveShip/LoadShip, so a design part with a session id and the same part name is
  a kept part. New parts (from the list, symmetry copies, loaded craft) get instance ids.
- **Cost.** Per original part (in flight, before the editor opens) `DesignSession.ComputeCost([part])`: dry mass,
  contents, its `KSPSHIPYARD_COST`. Charged: added parts as a normal job, a kept part's extra dry mass as material, more
  contents. Refunded: removed parts' material, contents, part-cost resources and ingredient parts, a kept part's lost
  dry mass, less contents. Substitutes apply on both sides (removed solid fuel returns Ore). Netted per resource
  (`JobRules.NetDifference`). Work: base + per tonne of added and changed mass + per added or removed part.
- **Resources available** to a refit exclude the docked ship's tanks and containers (they leave with it).
- **Begin.** The refund is planned against the construction craft's free space (`JobRules.RefundSplit`, the
  `CargoStore` plan for ingredient parts); if anything would be lost the stock-styled dialog asks *Keep designing* /
  *Begin and lose the excess*. After the close, the ship is released with the stock `ModuleDockingNode.Undock` (Docked) or
  `Decouple` (PreAttached) with `undockEjectionForce` 0 for the call, the active vessel kept on the construction craft,
  and the released vessel removed with `Vessel.Die` (its crew left at Begin's open). The port's FSM is put back to Ready.
  Then the job is charged and the refund paid (what really went back is `Refunded`).
- **Cancel.** Refunds the ledger (Cancel rules) and takes back `Refunded` (Cancel is refused with a message if that is no
  longer aboard: the ship comes back whole, so its refund can't be kept). The job then becomes a Ready job whose design
  is the stored original, placed by the §10 spawn once the craft is settled; the original's crew seats are in its design,
  so they move back in. The original comes back attached PreAttached (released with Undock, like a built craft), not in
  the stock Docked state.
- **Save while open.** `OPEN_DESIGN` holds a `REFIT` node (session id -> part persistentId, crew moves, the original
  design); the reopen resumes the refit before the design view opens.
- **Flood areas.** The Flood fill uses the craft's colliders, which include the docked ship: its parts are walls, not
  free space, so a ship docked inside a Flood area is usually refused as outside the area.

### Refit finished (0.1.29)

- `Bugfix29Docked` now gets a real stock **Docked** state: the test ship is a Clamp-O-Tron on the T100's far end, so after
  the zero-force undock its port faces away from the yard. The test turns the whole ship around its port (every part's
  transform and rigidbody together; `Vessel.SetRotation`/`SetPosition` with pristine coords jumbled the parts because their
  `orgPos` still referred to the old vessel) to 0.35 m in front of the yard's port, and the stock magnets dock it.
- That run found a real bug: `ModuleShipyardPort.BlockDocking` saved the node types before the docking node's `OnStart`
  filled them, so after a job the port's `nodeTypes` came back empty and nothing could dock to it again. The types are
  now restored from the node's `nodeType` setting.
- Flood: a marker's scan in flight leaves out ships docked to the vessel's build ports (`RefitState.DockedParts`), unless
  the marker or the vessel root is on that side. A scan stored while the ship was aboard must be redone.
- The null `ShipyardApp.Instance` at BF29's `app text` line was a test bug: the driver kept the first design view's panel,
  which is destroyed with that view. It now re-reads the instance (checked).
- Runs: BF29 + docked `runs/20261202-141354` (47 checks, 0 failed).

### Handoff (0.1.29, branch `refit-wip`, not merged, not released)

**Passed:** unit tests 70/70; BF29 + BF29 docked `runs/20261202-141354` (47 ok, 0 failed, screenshots in `shots/`).
Full suite `runs/20261202-141946` (no flags): M4a, M4b, M4c, M5, M6 passed (551 ok before the BF suites), then the
watchdog's 1800 s limit (`launch-test.sh` passes 1800 to `watchdog.sh`) killed KSP in BF9. Failures in that run:
BF open (an `app-launcher-icon` FlightAppLauncher button x2 in the design view's launcher), BF3 stock/hosted icon click
held nothing (+3 follow-ons), BF5 key 2/3 (stock VAB gizmo not visible). All are stock-VAB/real-input checks, none touch
refit code; they look order/focus dependent.
Part 2 `runs/20261202-145031` (skip m4a..m6, bugfix16/17/18/21/29, m7, m8): BF open and BF3 **passed** this time
(47 ok, 0 failed), but KSP exited at `BF5 reopen` (15:01:42; the log ends in stock `ManeuverTool` / `AppUIInputPanel`
NullReferenceException spam, 14896 [EXC] lines; watchdog didn't kill it). Cause not investigated.

**Remaining:**
1. Re-enable the dev driver mapping in shipyard-dev `instance.toml`. Run the suite in chunks under 30 min with
   `shipyard-dev-skip-*` flags: (a) bugfix suite from BF5 onwards (BF, BF3, BF4 already passed in part 2): find why KSP
   exited at BF5 reopen; (b) bugfix11..bugfix21 + bugfix29 + m7 + m8. If BF open's launcher check fails again, check whether
   that FlightAppLauncher icon is new (compare to 0.1.28) before calling it flaky.
2. Flood fix (`ModuleBuildMarker.ScanVolume`) is only covered indirectly (BF11/BF13 Flood scans must still pass); no
   in-game test of a Flood refit yet.
3. Ship per the task: merge into main, `tools/package.sh`, private-info grep (commits, zip, DLLs), push, `gh release create
   v0.1.29 dist/KSPShipyard-0.1.29.zip` with the CHANGELOG section as notes (GH_CONFIG_DIR set to the gh config, outside
   the sandbox), commit message "Closes #4". Install in with-mod: `data/mod/KSPShipyard/0.1.29/` (content + mod.json),
   `mods.lock.json` version/source, `state-v2/cow-dirs/GameData%2FKSPShipyard/source.json` (fingerprint: FNV-1a over
   the sorted tree, per `.crates-before-sandbox/core/src/cow.rs`; a Python port that reproduces 0.1.28's `dd1b87ba70a55b3f`
   is easy: path bytes, 0, 'd'/'f', then size u64 LE and mtime ns u128 LE for files), DLLs into `upper/Plugins`; delete 0.1.28.

### Frozen parts (PLAN §14, 0.1.29)

- `RefitState.Freeze` (at Enter, in flight): outside parts (`FindOutside`, as the old refusal check), every part on the
  port-rooted tree path to one, every part attached directly to one (parent/children), plus symmetry counterparts. Stored
  as session craft ids (`Frozen`, saved as `frozen` values in `REFIT`). Enter no longer refuses parts outside the area
  (`#KSPShipyard_RefitOutside` replaced by `#KSPShipyard_PartFrozen`).
- Editor locks (`EditorHostPatches`): `pickPart` postfix returns null for frozen parts (no pick, move, gizmo, copy);
  part menus refused; `deletePart`/`deletePartAndSymmetryParts` refused; re-root was already refused. Stock surface
  attach casts its own ray (not `pickPart`), so new parts can still surface-attach or stack onto frozen parts.
- Tint: `DesignSession.FrozenColor` (blue) via the same AlwaysOn highlight as the red/yellow ones.
- Cost: frozen parts are skipped in `RefitState.Cost` (not kept/added/removed; `DesignCost.Frozen` counts them). Area and
  overlap checks skip them.
- Begin: `RefitState.WithFrozen` copies the original PART nodes of frozen parts into the job design (keeping only
  link/attN/srfN/sym from the editor), so their state and pose come back exactly. Cancel uses the original as before.
- Test: `Bf29Frozen` at the end of BF29 lowers `GroundBuildHeight` so the pod is outside. Run
  `runs/20261202-151755` (BF29 + docked): 62 ok, 0 failed; shots `bf29-frozen-design.png`, `bf29-frozen-refitted.png`.

**Handoff gaps:** the "Frozen" screen message on a refused click didn't show (the pick postfix checks
`Input.GetMouseButtonDown`, apparently false at that point); the blue tint isn't obvious in the screenshot (hover
highlight overrides it); the stricter surface-attach assertion (parent == frozen tank, SRF_ATTACH) was added after the
run and has not been run yet (that run's log shows the RCS port attached to the frozen tank). No case with a free kept
part next to frozen ones was tested.

### Frozen-part gaps fixed (0.1.29, not run in game)

- Message: `pickPart` also runs for hover and stock picks on the left button's release, so the postfix now posts
  `#KSPShipyard_PartFrozen` on either edge (`GetMouseButtonDown(0) || GetMouseButtonUp(0)`), via `FrozenRefused`
  (throttled to once per 2 s, logged as "<what> of frozen part X refused"). The part-menu (`SelectPart`) and delete
  refusals of frozen parts post it too (`AllowOrTell`).
- Tint: `DesignSession.LateUpdate` re-applies the frozen colour (AlwaysOn) to frozen parts whose highlight the editor's hover
  changed (only when colour/type/active differ). `FrozenColor` is now a saturated cyan `(0, 0.85, 1)`.
- Driver: `Bf29FrozenFree` (after `Bf29Frozen`) reopens the refitted ship (tank + pod + RCS port on the tank) with the pod
  outside: tank and pod frozen, RCS port free and kept (cost frozen 2 / kept 1); a real click on the pod shows the
  message and the tint is still `FrozenColor` under the mouse; a real right click on the RCS port opens its menu and a
  real left click picks it up; then the editor is closed without Begin. Shots `bf29-frozen-free-tint.png`,
  `bf29-frozen-free-picked.png`. Builds clean, unit tests 70/70. **Not run** (no KSP runs approved): run BF29 + docked
  to check these and the stricter surface-attach assertion from the previous section.

### Refit stuck after a failed Enter (0.1.29, BF30)

User report (with-mod): "Refit docked ship" opened nothing, the next click said "The design view is already open". The
craft was two `dockingPort2` stacked top to top in the VAB (both `PreAttached`); the non-root one carried a claw holding
a 1 km asteroid with six ground markers on it. `FindOther` on the root port correctly returns the other port (its
`referenceNode` part), so the "docked ship" was that port + claw + asteroid + its markers (which is why `PotatoRoid` and
6x `groundLight1` were logged as outside the area). No Harmony patch is at fault: `SaveShip_Patch2` only wraps KSPCF's
`ModUpgradePipeline` postfix and `ConfigNodePerf` prefix/postfix.

- **Root cause:** an asteroid part's `partInfo.partPrefab` is null (probed in game: SaveShip of the `PotatoRoid` alone
  throws NRE, every other field fine), and stock `ShipConstruct.SaveShip` reads `part.partInfo.partPrefab.mass`. Stock
  never saves an asteroid in a craft. Enter set `Current` before `Capture`, so the exception left the refit stuck.
- **Fix:** Enter refuses when the docked side holds a part with no prefab or a `ModuleAsteroid`/`ModuleComet`
  (`#KSPShipyard_RefitAsteroid`). Everything after the checks (name, Capture, Freeze, crew, Hide, editor open) runs in a
  try/catch; any failure goes through `Failed`: Abandon (renderers shown, crew back), `Current` cleared, error logged and
  shown (`#KSPShipyard_RefitFailed`).
- **Test:** `devdriver/Bugfix30.cs`, flag file `shipyard-dev-bf30` (`saveFolder|saveName`), run in with-mod on a copy of
  `1km-asteroid/Refit glitch here.sfs` (the save has Kerbalism parts, so it can't load in shipyard-dev). Two real clicks
  on "Refit docked ship". With only the cleanup: both clicks failed cleanly (NRE logged, no stuck state). With the
  refusal: both clicks refused with the asteroid message, no state left, renderers 121/121 unchanged, crew unchanged.
  Flag, save copy and the with-mod dev driver mapping removed/commented afterwards.
- Installed into with-mod as 0.1.29 (content replaced, Plugins DLLs, fingerprint `b64da08c6fc8487b`).

### Asteroids and comets in a refit, phase 1 (0.1.29, in progress, not installed)

PLAN §14 "Asteroids and comets" replaces the BF30 refusal (`#KSPShipyard_RefitAsteroid` removed).

- **Prefab finding (stock, shipyard-dev):** the database `PotatoRoid` (`PartLoader.getPartInfoByName`) *has* a prefab, but a
  live asteroid's `part.partInfo` is a **different** `AvailablePart` whose `partPrefab` is null (logged in both BF31 runs).
  So SaveShip fails on the live part; LoadShip by name uses the database prefab and should work.
- **Code (`RockParts.cs`, builds, not yet exercised in game):** Harmony on `ShipConstruct.SaveShip`: a part with no prefab
  gets itself as its `partInfo.partPrefab` for the call (SaveShip only reads `.mass`), restored in a finalizer. On every
  `ShipConstruct.LoadShip(ConfigNode, ...)`: a part name whose database prefab is null gets an inactive copy of a live part
  of that name (generated `PAsteroid` mesh and joints stripped) for the call. `ModuleAsteroid/ModuleComet.OnStart` finalizer
  drops exceptions on vessel-less parts (the design view: mesh and collider are made before the vessel-only steps).
  The rock's state (seed, `prefabBaseURL`, `currentState`, resources, module fields) is in its SaveShip PART node, and
  `WithFrozen` copies that original node into the job design at Begin, so completion respawns it from its own state.
- **Refit.cs:** `Freeze` always freezes rocks (`RockParts.IsRock`: no prefab or `ModuleAsteroid`/`ModuleComet`) plus the
  path from the port; neighbours are frozen as before except parts surface-attached to a rock (`parent == rock`,
  `SRF_ATTACH`, not themselves outside the area). `CaptureCosts` gives a rock an empty cost (never charged/refunded; it is
  frozen so `Cost` skips it anyway).
- **Test `devdriver/Bugfix31.cs`** (flag `shipyard-dev-bugfix31`): orbital yard builds dockingPort2 + `GrapplingDevice`,
  completes, spawns a class-A asteroid ~60 m ahead (`DiscoverableObjectsUtil.SpawnAsteroid`), arms the claw, places the rock
  0.3 m in front of the grapple node, then the refit / surface attach / Begin / complete / second refit (real pick) /
  Begin / Cancel checks with shots `bf31-*`. `Bugfix30.cs` is updated to expect the refit to open with the asteroid drawn
  and frozen (not run).
- **Runs:** `runs/20261202-181112` and `runs/20261202-181807`: both failed in the **fixture**, before any refit code ran:
  the claw never grabbed. Run 1: magnets didn't catch (claw `Ready`). Run 2 added a direct stock `Grapple` call, but by then
  the claw's forward ray no longer hit the rock ("gap now no hit"): the rock drifts off after `Vessel.SetPosition` +
  `ChangeWorldVelocity` (probably wrong velocity frame, or SetPosition on an unpacked vessel doesn't stick).
  Stopped there (approach failed twice). Dev mapping commented out again, flag removed, KSP closed.

**Next (phase 1 still to do):** fix the fixture: e.g. keep the rock packed/on rails until placed, place it with
`orbit`-consistent velocity (`av.SetWorldVelocity(yard.obt_velocity ...)`), or do the grab in the same physics frame as
the placement; or build the grabbed state in a save (claw `ModuleGrappleNode` state `Grappled` + `dockUId`, rock PART
linked to the claw). Then run BF31, then the with-mod BF30 on a save copy, then install 0.1.29. Not installed into
with-mod (the code is unverified in game). Comet not attempted.
**For phase 2 (Volumetric Asteroids):** the rock is rebuilt from its seed by `ModuleAsteroid.OnStart` both in the design view
and at completion; a dug (reshaped) mesh must be restored from VA's own saved module data in the PART node, and the
design-view copy needs VA's collider for surface attach. The LoadShip live-copy fallback strips `PAsteroid` children,
which may not cover VA's mesh object.

### Asteroid refit, phase 1: BF31 from a save (0.1.29, not installed)

- **Fixture:** the claw-grab fixture is replaced by a save. `tools/bf31-fixture.py <src.sfs> <dest>` turns a copy of the
  with-mod save `1km-asteroid/Refit glitch here.sfs` into `shipyard-dev/.../saves/shipyard-dev-bf31/persistent.sfs`: only the
  active vessel (two `dockingPort2` top to top, claw `Grappled`, `PotatoRoid`), mod-only modules stripped (TU, MechJeb,
  CryoTanks, `ModuleVolumetricAsteroid`), the six markers on the VA rock dropped, the rock made stock `PA_C` 16 m out, the
  yard's four Orbital markers moved into a tetrahedron around the rock (the original four are coplanar: degenerate hull),
  Ore 300/400 added to the cargo unit. Flag `shipyard-dev-bf31` (`shipyard-dev-bf31|persistent`) runs `Bugfix31Save`, which
  loads it, targets the flight camera on the port and runs the refit part (`Bf31Refit`); the old claw-grab fixture is kept
  behind `shipyard-dev-bugfix31` but unused.
- **Runs:** `runs/20261202-185516` (last; shots `bf31-grabbed/design/attached/refitted/picked/cancelled`), earlier
  `20261202-183053`, `-183520`, `-183832`, `-184745` (fixture/test fixes). Passing in game: the refit opens with the rock in
  the design, drawn (35.6 m, 31 colliders) and frozen with claw and port; a linearRcs surface-attaches to the rock and is
  free; cost only the new part (rock neither charged nor refunded); Begin, completion spawns port + claw + rock + RCS on
  the rock; rock seed/class/mass/resources unchanged; second refit: the RCS on the rock is free and the rock frozen; Begin
  and Cancel bring everything back, rock unchanged, yard Ore unchanged. **No mod code change was needed.**
- Test fixes: the yard-resources check after Cancel now compares Ore only (Kerbalism life support uses EC/O2 meanwhile).
- **Still failing (one check): a real click picks up the part on the asteroid.** Real gap in the mod: the design view's
  editor camera has `maxDistance` 28 m (VAB camera), so with a 36 m rock the camera can't get outside the rock to see a part on
  its far side (part at (-14.4, 13, 0.9), camera stuck inside/against the rock; tried 32 views). Two attempts failed, so
  stopped. Fix to do: in `EditorHost` (where `minHeight/maxHeight` are set, ~line 503) raise the VAB/SPH camera
  `maxDistance` (and `maxHeight`) to fit the design's bounds when it holds a rock (or always to the ship's bounds), then
  rerun BF31.
- **Not done:** BF30 in with-mod and the 0.1.29 install (both gated on BF31 passing). Dev mapping commented out, flag
  removed, KSP closed. The fixture save is left in shipyard-dev (`saves/shipyard-dev-bf31`).

### Asteroid refit, phase 1: editor camera limits fitted to the design (0.1.29, installed)

- **Fix:** `EditorHost.FitCameraToDesign` (called at open and from the `SetInitialCameraPosition` patch after a load/merge)
  grows the stock camera limits to the design's renderer bounds (editor space, frozen parts and rocks included) plus 10 m:
  `VABCamera/SPHCamera.maxDistance`, `minHeight/maxHeight`, and `EditorBounds.cameraMaxDistance`/`cameraOffsetBounds`.
  Never shrinks below the hosted defaults. BF31: max distance 28 -> 137 m; 1 km save: 1869 m, height up to 712 m.
- **BF31 (shipyard-dev):** `runs/20261202-190530` passes, including the real click picking the RCS on the rock
  (`bf31-picked`). Test fix: the view search works in editor space (`EditorHost.Frame`), looking from the part's side.
  `runs/20261202-190120` was the same fix with the old world-space search (camera outside the rock, click missed).
- **BF30 (with-mod, copy of `Refit glitch here.sfs`):** `runs/20261202-191001`: the refit opens with the asteroid drawn
  and frozen (9 frozen), camera limits 1869 m, camera placed 145 m from the rock (`bf30-design`). One check failed in the
  test: it closed with a raw `EditorHost.Close` (no Exit callback), so the refit state was only cleared by `Refit.Watch`
  10 s later (logged), after the 5 s check. Test changed to close with `RefitState.AfterExit` (not rerun). Save copy removed.
- Installed into with-mod as 0.1.29 (content replaced, Plugins DLLs, fingerprint `8aa4ca5ebf27cc9c`). Dev mappings
  commented out, flags removed.

### Asteroid refit, phase 2: Volumetric Asteroids (dug) rocks (0.1.29, installed)

- **Approach (KSPShipyard only, no VA change):** `RockParts.PatchVolumetric` (soft, by type name) skips
  `ModuleVolumetricAsteroid.OnStart` on a vessel-less part, so VA does nothing on the design-view copy (its loaded fields:
  digs file name, recipe, centre are saved back unchanged). `DugShape.Copy` (from the `ModuleAsteroid.OnStart` finalizer)
  finds the live rock (`RefitState.ById[craftID]`), and copies into a `ShipyardDugShape` child of the design rock: VA's surface
  pieces (renderers, mesh copies) and VA's streamed full-resolution chunk colliders (`Collision.Colliders`), in the part's
  own space. Stock's rock renderers and all its colliders are switched off and moved to Ignore Raycast (again for 3 frames:
  stock's colliders appear one frame after OnStart). Begin/completion/Cancel needed nothing new: the frozen rock's node is
  the original's (VA's `digs` name included), so the respawned rock reads the same `.vad`.
- **Fixture:** `tools/bf32-fixture.py` (as bf31, but keeps a fresh `ModuleVolumetricAsteroid`). Driver `devdriver/Bugfix32.cs`
  (flag `shipyard-dev-bf32` = `shipyard-dev-bf32|persistent`) digs an 8 m tunnel (r 2.5) via `DigCapsule`, saves, refits.
  shipyard-dev got a VA mapping (deploy-user copy, readonly, as with-mod).
- **Runs:** `runs/20261202-193012` passes (19 checks, shots `bf32-dug/design/attached/refitted/cancelled`): design ray into
  the tunnel hits at the dug depth (199.33 vs stock 188.88); linearRcs attached on the tunnel wall 4 m inside, free; Begin +
  completion and second refit Begin + Cancel: same `.vad` name and bytes, same single file in the folder, mass and Ore unchanged,
  tunnel there. Earlier `-192155` (stock colliders not found under PAsteroid) and `-192607` (collider from LOD surface
  meshes: no tunnel) failed the dug-shape check.
- **Gaps:** only VA chunks streamed near vessels (30 m) are copied as colliders, so a big rock's far side has no colliders in
  the design (no attach there). The design's copy is a snapshot taken at open (LOD of that moment). The tunnel isn't visible
  in the shots from the default camera (checked by raycast). Not tested: comets (out of scope), Retooled, the with-mod BF30.
- Installed into with-mod as 0.1.29 (fingerprint `60c5d2dd174c045f`). Dev mapping commented out, flag removed, KSP closed.

### Asteroid refit, phase 2b: VA itself shows the design's rock (0.1.29, not installed)

- **Approach:** `DugShape.Copy` (snapshot of render pieces + near-vessel collider chunks) is gone. `DugShape.Show` adds a
  `DesignRock` to the design's rock, which calls VA's new `ModuleVolumetricAsteroid.ShowOn(part, eyes, out collision)`
  (VA branch `shipyard-design-twin`): VA builds its own `AsteroidSurface` (LOD following the editor camera via `EyesFrom`)
  and its own `AsteroidCollision` (`Still()`: colliders on, no vessel streaming) on the design part, from the live rock's
  `DensityField` (shared, not copied). `DesignRock` then calls VA's `AsteroidCollision.Ensure` for every 8 m chunk of the
  rock inside the build area (nearest the camera first, 6 ms/frame), then `Physics.SyncTransforms`. VA's module still
  doesn't start on the vessel-less part (its OnStart is too vessel-bound for a minimal change).
- **VA branch `shipyard-design-twin`** (worktree `../VA-shipyard-twin`): commit 1 = snapshot of VA main's uncommitted
  plugin source (what `deploy-user` was built from); commit 2 = the hook (`ModuleVolumetricAsteroid.ShowOn`,
  `AsteroidSurface.EyesFrom`/`Lod`, `AsteroidCollision.Still`, null-vessel guard in `IgnoreOwnVessel`). Builds stock + retooled.
  Test build deployed at `../VA-shipyard-twin/deploy-shipyard` (shipyard-dev mapping pointed there for the run, then restored).
- **Fixture:** rock moved 16 -> 30 m out (`tools/bf32-fixture.py`) so its far side is > 30 m from every other part; the test
  asks the live rock's VA (`Ensure`) for colliders along the tunnel axis (the live side is now beyond VA's 30 m streaming).
- **BF32 far-side case:** ray from beyond the rock's far side (away from the claw) hits the design rock; nearest other part
  36.9 m; live rock has 0 colliders there; point inside the build area; surface-attach a linearRcs there.
- **Runs:** `runs/20261202-195157`: 22 ok, 1 failed. All real checks pass (VA colliders 88/88 chunks in the area, tunnel
  hit 199.33 = live, tunnel-wall attach, far-side wall found, far attach logged "attached linearRcs x1 to PotatoRoid",
  completion spawns **both** RCS on the rock, digs/mass/ore unchanged, refit 2 + Cancel). The one failure was a test bug
  (`PickAndAttach` clears the result list, so the far part was read as none); fixed, **not rerun**.
  Earlier: `-193910` (live tunnel ray missed: rock now out of VA's streaming; test fix), `-194508` (design colliders not
  hit: DesignRock added twice and the second ShowOn took a template already moved to Ignore Raycast + no transform sync; fixed).
- **Not done:** rerun BF32 once to confirm the far-side check; then install 0.1.29 into with-mod (needs the VA hook too: the
  shipped VA has no `ShowOn`, and then the design keeps stock's undug shape). Dev mapping commented out, flag removed, KSP closed.
- **Rerun:** `runs/20261202-195732` passes (23 checks, no failure), including the far-side wall, the far-side attach and
  both parts spawning on the rock. Installed into with-mod as 0.1.29 (fingerprint `b6f875836a8a8069`; with-mod's VA copy
  already carries `ShowOn`). Dev mapping commented out, VA mapping back on deploy-user, flag removed, KSP closed.

### Refit fixes from manual play: portraits, undo keeps the rock, no angle snap on rocks (0.1.29, installed)

- **Portraits after Exit:** `MoveCrewBack` despawns/respawns the IVA crew, but the portrait gallery only rebuilds on a
  vessel change, so it stayed empty. `Refit.SpawnNext` now calls `KerbalPortraitGallery.StartReset(v)` a frame after
  `SpawnCrew`. BF29 checks portraits after Exit (`runs/` BF29 run at 20:57: 1 portrait for 1 crew).
- **Undo/redo:** stock `EditorLogic.RestoreState` rebuilds every part, the rock too, whose new VA surface takes frames.
  A prefix (hosted only) makes `RockGhost`: mesh copies of the old rock in place, removed once a rock of the rebuilt
  design is drawn (+0.5 s), 15 s cap. BF32 presses real ctrl+Z / ctrl+Y: 0 frames without the rock drawn; after redo the
  rock is frozen, VA shows it with colliders.
- **Angle snap on rocks:** transpiler on `EditorLogic.checkAttach` replaces its one `GameSettings.VAB_USE_ANGLE_SNAP` read
  with `RockParts.SnapHere(el)`: false when the editor's `hit` is on a rock (`IsRock`), i.e. the no-snap path. BF32 checks it.
- Installed into with-mod as 0.1.29 (fingerprint `b0e219b3413e7c5a`; VA unchanged). Dev mapping commented out, flags removed, KSP closed.
- **Runs:** BF32 `runs/20261202-205209` passes (27 checks). BF29 run (20:56) portrait check passes; the never-before-run
  `Bf29FrozenFree` real right/left click on the free RCS port failed (click landed on the frozen tank: aim issue in the
  test, unrelated to these changes; open); run aborted on idle heartbeats after BF29 docked.

### Refit with a 1 km rock: camera from the build area; offset gizmo on a rock part (in progress, not installed)

- **Camera:** `EditorHost.FitCameraToDesign` and the load/merge placement (`CameraOnLoad`) now use only the build area's
  mesh (`EditorHost.AreaBounds`, from `DesignSession.Volume`), never the parts (the 1 km rock gave a 2.7-11 km max distance
  in the user's log). Also fitted right after the session's Init ("area").
- **Gizmo vanish, cause:** stock `onOffsetGizmoUpdate` snaps the part back toward its parent by
  `EditorGeometryUtil.TestPartBoundsSeparate` (closest points between layer-0 collider bounds). The design rock's stock
  colliders are off/Ignore Raycast and VA's exist only in the build area, so the gap is measured to the wrong place and the
  part is thrown into/beyond the rock. Fix: Harmony prefix `RockParts.NoBoundsSnapOnRockPatch` skips the snap when the
  parent is a rock (hosted), logging what stock would have moved. Pre-fix run on the small (stale) fixture: offset drag
  moved the part 0.00 m (snapped back), rotate fine.
- **Test:** `Bf32Gizmos` in BF32 (real keys 2/3, real click, real handle drag; asserts moved/turned, parent rock, drawn, no
  later drift). Fixture regenerated from with-mod `1km-asteroid/Refit glitch here.sfs`. Run `runs/20261202-231232` with the
  fix was started and cut off at handoff: **not verified**. Not committed-as-passing, not installed as 0.1.29 yet.
- Next: rerun BF32 (re-enable dev mapping lines 30-32 of shipyard-dev instance.toml, flag `shipyard-dev-bf32|persistent`),
  confirm the gizmo checks and the camera log, then install 0.1.29 into with-mod (VA unchanged).
- **Verified:** BF32 `runs/` 23:24 run passes (32 checks, no failure). Camera log: "camera limits fitted to the build area
  (area): bounds (-60,-10.3,-60)..(60,69.7,60), max distance 451.3 m" (area-sized, not rock-sized). Offset gizmo on the rock
  part: moved 0.30 m and stays, attached and drawn; the patch logged "stock's bounds snap would move it 6.50 m; skipped".
  Rotate check also passes (turned 60 deg, no move); the user's rotate-vanish report was not investigated further (user to
  reassess). Note: `bf32-fixture.py` turns the 1 km PA_F rock into a class C (16 m) rock, so the gizmo checks ran on a
  16 m rock, not a km-scale one. Test changes: ray start distance from VA's `Extent`; far-side direction search (first
  direction whose wall is in the area, > 30 m from parts); the gizmo grab takes the handle covering most screen (the first
  hit was an arrow seen end-on: the click fell through to the frozen rock). Earlier attempt 23:14 failed only the offset
  grab; 23:19 timed out opening the refit (no mod log after the click; not reproduced). Installed into with-mod as 0.1.29 (fingerprint `b50af3c4b515d111`). Dev mapping commented out, flag removed, KSP closed.

### SSPX greenhouse on the rock can't be right-clicked (0.1.29, installed)

- **Cause:** `DesignRock.StockOff` (every 30 frames) turned off every non-trigger collider under the rock's transform and moved it to
  Ignore Raycast. In the editor, attached parts are transform children of their parent, so every part attached to the design rock
  lost its colliders too (BF33 measured it for the greenhouse and a stock linearRcs: `colliders 8 enabled 0 layers [0T,2off]`).
  The click then fell through to the rock ("part menu of frozen part PotatoRoid refused" in the user's log).
- **Fix:** `StockOff` only touches colliders whose owning part is the rock itself.
- **Test:** `devdriver/Bugfix33.cs` (flag `shipyard-dev-bf33|persistent`, fixture = `bf32-fixture.py` output, SSPX mapped into
  shipyard-dev for the run). Greenhouse surface-attached on the rock and one on the claw: same colliders/renderers/layers on both
  (renderers 26/41 enabled either way: SSPX variant switching, not us); real right click opens the menu on both.
  Pre-fix run (00:17) reproduced it: 0 enabled colliders, the right click hit the rock; with the fix `runs/20261203-002346` passes (10 checks).
  BF32 rerun on a regenerated fixture `runs/20261203-003114` passes (32 checks).
- Installed into with-mod as 0.1.29 (fingerprint `766f6ebcd59ffc00`). Dev mapping/SSPX mapping back as before, flags removed, KSP closed.

### Flood fill fails in the user's "FLOOD FILL FAIL" save (in progress, not fixed, not installed)

- **Setup:** save copied to shipyard-dev `saves/shipyard-dev-bf34/` (with its KSPShipyard/VolumetricAsteroids subfolders).
  shipyard-dev's `mods.lock.json` was replaced by with-mod's mod list minus KSPShipyard (old list kept as
  `mods.lock.json.pre-bf34`). Test `devdriver/Bugfix34.cs`, flag `shipyard-dev-bf34` = `shipyard-dev-bf34|FLOOD FILL FAIL`
  (dev mapping lines 30-32 of instance.toml must be re-enabled; both undone after the runs).
- **Test:** loads the save, unlocks and extends all 7 pistons (the sun shield's tether250 goes 0 -> 25.5, all others were
  already at max), relocks, dumps the shield's colliders, scans the one Flood marker (groundLight2), requires an enclosed
  space. Then diagnostics: dumps every collider shape in the marker frame to `shipyard-shots/bf34-shapes.txt`, and rescans
  at max size 60 and 80 m. Offline tools in `runs/20261203-192025/` (`P.cs` = console replay of `FloodFill.Compute` on
  the dump: `dotnet run -- dump MAXSIZE VOXEL`; `an6.py dump Y` = ASCII slice map).
- **Sun shield is not the cause:** `strl-shl-sun01` is a ModuleDeployableSolarPanel, EXTENDED; its folded colliders are on
  inactive objects (skipped), its 74 open-arc MeshColliders are active, readable, layer 0, and are used.
- **Found and fixed: Volumetric Asteroids streams the rock's colliders.** VA (`AsteroidCollision`) builds chunk colliders
  only within ~30 m (LoadRange) of each loaded rigidbody, so around a Flood marker the rock's surface has holes. Fix in
  `FloodArea.Scan`: `EnsureRockColliders` calls VA's public `AsteroidCollision.Ensure(Double3, reach)` (by reflection)
  around the seed with reach = maxSize/2*sqrt(3) before reading colliders. In game: "built PotatoRoid's colliders within 35 m
  of the seed (35 ms)", shapes 140966 -> 143390.
- **Still leaks after the fix** (runs `20261203-190037`, `-190943`, `-192025`): every leak now ends on the side of the
  max-size cube: 40 m -> straight up to (0,21.4,0) (the rock ceiling above the marker is at y 23.97, 22.6 m above the seed,
  i.e. beyond the 20 m half-cube); 60 m -> (30,5.4,-10.4); 80 m -> (39.6,4.6,-18.2). The y=5 slice of the dump shows the
  marker in a long rock channel open towards +x/-z (marker frame); the shield sits at x -21..-6, z 0..20, not at that end.
  So with these colliders the space is larger than floodMaxSize (or open beyond it); no gap smaller than the cube was found.
- **Open questions for the next agent:** (1) where the user expects the closing wall: maybe another vessel/part (only the
  marker's vessel counts), or the shield should end up elsewhere (check its position before/after extension against the
  save's; look at a screenshot from outside the rock: the BF34 shot's camera is inside the rock). (2) Whether VA's chunks beyond
  35 m were still missing in the 60/80 m rescans (Ensure reach grows with max size, and the 80 m leak moved from an
  "opening" at 37.8 to the cube side). The BF34 check still FAILS. Fix is deployed to `deploy/` only; not installed.
- **Answered (run `runs/20261203-192729`):** the test now also builds the rock's colliders out to 220 m (22 s, VA `Ensure`) and dumps
  every shape to `shipyard-shots/bf34-shapes-far.txt` (639k shapes), and takes 4 shots from outside the rock (`bf34-outside-*.png`, camera
  placed 120 m from the marker, FlightCamera disabled for the shots).
  (1) **Missing rock is not the cause.** The 60/80 m rescans did build 52/69 m of rock; their leaks are at the cube side. (The old
  offline "opening" at ~37 m was missing rock in the 35 m dump.)
  (2) **The space is closed, just much larger than the cube.** The marker sits on the floor of a tunnel dug in the rock: floor y~0,
  ceiling y~21-24 (marker frame), ~10 m wide, running diagonally from the sun shield end (x -20, z +20; the shield and rock close
  it) to a rock end wall at about (101, 3..19, -64), some 120 m from the marker. Offline replay (`P.cs`, project `rp.csproj` in the run
  folder) on the far dump: max 300 m at voxel 1.0 or 0.8 m -> **None (enclosed), ~55 000 m3**. At voxel 0.5 the grid hits the 64 M
  voxel cap (half side 99.5 m) and "leaks" at the cube side just before the end wall (99, 6.5, -62).
  No other vessel or skipped collider is involved: the walls are the rock (PotatoRoid, same vessel) and the shield. PLAN §Flood
  counts only the craft's own colliders and says a space larger than `floodMaxSize` is not valid ("Leaks are not guessed").
  So with floodMaxSize 40 (default) the result is per spec; the shown "leaks out at the red ball" message is misleading (it is a
  too-large space). Making it pass needs a design decision (not taken, PLAN locked): a larger cube (needs ~210 m with the marker
  near one end, i.e. voxel >= ~0.7 m because of the 64 M voxel cap, which also silently shrinks any cube > ~80 m at 0.2 m), an
  adaptive voxel size, or a distinct "space larger than floodMaxSize" message. BF34 still FAILS; nothing installed.

### Issue #3: CaptureTools compatibility (blocked: no binary we may use; not tested in game)

- **Getting it:** not in the launcher mod store. GitHub `Halbann/CaptureTools` has no releases, only tag `1.3.0` with source
  (the `GameData/CaptureTools/Plugins` folder is a symlink to `Source/bin/Debug`, so no DLL; no FFmpeg binary either). Not on
  SpaceDock or CKAN. It is paid software (gumroad, `license.txt`: "All Rights Reserved. You may not redistribute"), so it was
  not built from source. Needs the owner's purchased copy dropped into the launcher store; nothing added to shipyard-dev.
- **Static reading of 1.3.0 source** (what to check once a copy exists):
  - Addon is `FlightAndEditor`, created in flight. During a shipyard session `HighLogic.LoadedScene` is FLIGHT (we only
    swap it to EDITOR inside the `EditorHostPatches` ~589 window), so CaptureTools takes its **flight** paths, not its editor ones.
  - Main capture in flight clones `GalaxyCamera`, `Camera ScaledSpace`, `Camera 00` and follows `FlightCamera.fetch.mainCamera`'s
    `parent.parent` pivot. `EditorHost` copies the editor camera pose onto `FlightCamera.fetch.transform` each frame (~560), so the
    capture should show the live world (good) at the editor pose; but its pivot/distance smoothing reads `mainCamera.transform.parent`
    / `parent.parent` (FlightCamera's pivot), which we move as a whole, so expect zoom distance not to follow the editor's.
    It strips layer 8 from the clones' culling mask; whether design parts/gizmos (editor layers) show needs checking in game.
  - Build animation (`BuildAnimation.StartBuild`) in flight animates `FlightGlobals.ActiveVessel.Parts`, i.e. the **construction
    craft**, not the design (`EditorLogic.SortedShipList` is used only when LoadedSceneIsEditor). Its loop also runs only while
    `Time.timeScale == 0`; the shipyard editor runs at timeScale 1 (`WorldFreeze` pauses via FlightDriver.SetPause), so in a shipyard
    session it would stop at once. A KSPShipyard-side fix would be a Harmony patch on `CaptureTools.StartBuild`/`StartMainCapture`
    swapping LoadedScene to EDITOR while `EditorHost.Hosting` (as the existing patch does) - but then CT's editor path renders only
    "Main Camera" with Skybox clear (no world), so the background would be lost. Must be decided against the real binary.
- Next: get the user's CaptureTools 1.3.0 zip into the store, map it into shipyard-dev (keep the BF34 list), open a design session,
  F8, record main capture + build animation, check frames.

- **User's decision (overrides PLAN §Flood on these points only; PLAN.md not edited):** (1) floodMaxSize raised to 250 m,
  with a voxel that adapts to the cube so the grid stays under the cap; (2) a separate result for a closed space larger than
  the limit, "larger than the flood limit (N m)", never "leaks out at the red ball".
- **Implemented:** `FloodFill.Compute` runs in passes: first the configured voxel (0.2) on the largest cube the grid allows
  (2*199+1 = 399 voxels a side, 63.5 M, about 80 m) or floodMaxSize if smaller; if the fill reaches the cube side still walled
  in, the cube doubles up to floodMaxSize with voxel = max(fine, cube/398) (0.63 m at 250 m). The old silent shrink is gone
  (the grid never exceeds the cap and the cube is always at least floodMaxSize). New `FloodProblem.TooLarge` /
  `BuildAreaProblem.TooLarge`: the way out is TooLarge when its last voxel is still walled in on >= 4 sides, or it was never
  walled in at all (walls only beyond the cube); a Leak goes walled -> open (the existing "opening" test). TooLarge has no red
  ball or path. Key `#KSPShipyard_FloodTooLarge`; `#KSPShipyard_FloodLeak` lost its "(or is larger than N m)". FloodResult
  carries VoxelSize, CubeSize, Passes (logged with the scan). EnsureRockColliders reach is floodMaxSize/2*sqrt(3) (whole cube).
  Unit tests: closed 120 m tunnel encloses at 250 (voxel 0.2..0.7, cube >= 250), TooLarge at 40, small box keeps 0.2 in one
  pass, an open box at 250 is a Leak in one pass. Offline replay of the 220 m dump: None, 56 342 m3, 3 passes, voxel 0.628,
  ~0.7 s; at 40 m: TooLarge.
- BF34 test rewritten: scan at the default (250), require enclosed (volume > 30 000 m3, logged with timing), cube not shrunk,
  the port's flood area valid, open the design view and require CanBegin; then rescan at 40 m and require TooLarge with the
  "larger than the flood limit (40 m)" text, no "leaks", no red ball.
- **In game (run `runs/20261203-194626`, shipyard-dev, with-mod mod list):** the scan at 250 m encloses: 227 334 voxels,
  **56 342 m3**, 3 passes, last voxel 0.63 m, 2.3 s on the worker thread. The cost is VA's `Ensure` out to 217 m: **21.5 s
  on the main thread** for the first scan (it caches: the next scan's Ensure took 0 ms). At 40 m the result is TooLarge with
  "larger than the flood limit (40 m)", no red ball (checks pass). **Still failing:** "flood build area is valid at a port":
  the test took the first of 14 ports, which is docked and outside the space. The test now logs every port (position in
  the marker frame, free, problems) and prefers one that is not PortOutside; it is built and deployed but **not run yet**
  (another KSP held the machine). Next: rerun BF34 (re-enable dev mapping lines 30-32, flag `shipyard-dev-bf34` =
  `shipyard-dev-bf34|FLOOD FILL FAIL`), choose the right port from the log (maybe a refit of a docked ship), check CanBegin,
  then the full suite with `mods.lock.json.pre-bf34` restored. Also consider making Ensure grow per pass or run spread over
  frames to avoid the 21 s freeze. Dev mapping commented out and flag removed at handoff; mods.lock still the BF34 list.
- **Freeze fixed (not committed):** `FloodArea.Scan` is now a coroutine on the marker. `EnsureRockColliders` lists the rock's
  chunks within reach (and within VA's `Extent`), nearest the seed first, and calls VA's `Ensure` one chunk at a time with at
  most 40 ms per frame, then one whole-reach `Ensure` (builds only what VA's streaming may have dropped meanwhile; took 3 ms).
  `Shapes` (762 924 triangle shapes, ~270 ms in one go) is spread the same way. Results unchanged.
  In game `runs/20261203-200558`: 12 463 chunks over 662 frames, worst Ensure frame 71 ms, whole scan 49 s, **worst frame
  measured by BF34 120 ms** (was 21.5 s), enclosed 56 346 m3, 3 passes; TooLarge at 40 m still passes. BF34 now checks the
  worst frame (< 150 ms incl. rendering).
- **BF34 port check still fails, and it is the save, not the code:** all 14 ports logged (run `20261203-195610`); every one is
  PortOutside (the 9 free ones too; positions in the marker frame from (-22.8,21.8,53.3) to (9.4,122,122.3)); none opens into the
  tunnel. Needs a port placed in the tunnel in the save (or the user to say which port should work) before CanBegin can be tested.
- mods.lock.json.pre-bf34 restored to mods.lock.json; dev mapping commented out, flag removed. **Full regression suite not run**
  (time limit): next agent runs it in <30 min chunks with `shipyard-dev-skip-*` flags (see the 0.1.29 handoff).
- **Port check was the code, not the save (run `runs/20261203-201336`, probe dump):** BF34 now logs, per port, the filled
  state along the port's outward axis and the nearest filled voxel. 13 ports are really outside: the filled region's box is
  x -18.8..103, y 0..24, z -79.8..19 (marker frame) and those ports sit at z 33..122 (no filled voxel within 15 m). The
  free `dockingPort2` at the marker, (2.0, 0.26, -1.2), faces +Y straight into the tunnel, but its first filled voxel was
  1.0 m out: with 0.63 m voxels the walls' half-diagonal pad (0.55 m) made the voxels at the port face solid, and the
  probe (0.2 m out, reach 0.615 m) missed by ~0.19 m.
- **User's rule (design):** when voxel rounding has to err, the space is too big, never too small; thin passages and the
  cells at a port face count as space. Implemented in `FloodFill.ComputeLocked`: after the fill (and after the leak test,
  so no new way out), every wall voxel 26-touching the filled space is added to the region. Unit tests 74/74 (new
  `CoarseVoxelsKeepThePortFaceInTheSpace`; tunnel volume bound raised to 14 500 for the 12 000 m3 tunnel).
- **In game `runs/20261203-201802`:** encloses 66 858 m3 (was 56 346: the wall layer), 3 passes, worst frame 113 ms;
  `dockingPort2` (2.0, 0.0, -1.2) **ok, no problems**, area valid; design view opens there (screenshot
  `bf34-editor.png`), only block "Attach at least one part" (empty design; outside 0). The test now accepts exactly that
  (changed after the run, not rerun). 40 m: TooLarge, no red ball, passes.
- **Regression, chunk 1 (`runs/20261203-202315`, suite mods.lock restored, all `shipyard-dev-skip-*` set except bugfix11
  and bugfix13, the two Flood-scan suites): 44 ok, 0 failed, `done`.** Not run (time limit): the rest of the suite. Next
  agent: chunks (a) m4a..m6, (b) bugfix, 3..9, (c) bugfix14..21 + 29, (d) m7 + m8, each by touching the other
  `shipyard-dev-skip-*` flags in shipyard-dev's root; then one BF34 rerun (flag file + with-mod mod list minus KSPShipyard)
  to confirm the relaxed design-view check. Dev mapping commented out, flags removed, mods.lock is the suite list.
- **Regression chunk (a) m4a..m6 (`runs/20261203-203027`): 438 ok, 0 failed, `done`.** Chunk (b) was started and stopped
  at the user's request (no result); chunks (b)-(d) not run: the user does not want the full suite now.
- **BF34 rerun (`runs/20261203-205306`, with-mod list minus KSPShipyard):** 8 ok, 1 failed. The relaxed design-view check
  passes ("opens on the port with no build-area block (only the empty-design one)"); enclosed, cube not shrunk, port valid and
  TooLarge at 40 m all pass. **Failed:** worst scan frame 158 ms against the 150 ms limit (earlier runs 113-120 ms). Not
  investigated (one run only); likely frame-time noise or a heavier Ensure frame. Next: look at the per-frame log of the scan
  and lower the 40 ms per-frame Ensure budget if one frame is the cause.
- **Green outline at the top of `runs/20261203-201802/shots/bf34-editor.png`:** it is the flood area's own outline
  (`BuildAreaVisual`, FloodColor), seen edge-on from inside the tunnel; the dense grid is the 0.63 m voxel faces. Expected
  build-area display, not a new bug. With the edge-voxel rule it now follows the wall voxels (the rock surface) instead of
  sitting one voxel inside.
- shipyard-dev restored: suite mods.lock, dev mapping commented out, bf34 flag and skip flags removed, KSP closed.
- **Frame stall fixed (0.1.30):** the per-frame budget for building the rock's colliders and reading shapes is 16 ms (was
  40). A chunk is started only if the slowest recent chunk (decaying estimate) still fits in what is left of the frame,
  so one heavy chunk ends the frame instead of stacking on others. BF34 rerun (`runs/20261203-210223`, with-mod list
  minus KSPShipyard): **9 ok, 0 failed**; worst scan frame 93 ms (worst Ensure frame 43 ms: a single chunk, which can't be
  split), 12 463 chunks over 2354 frames; the scan now takes 79 s (was 47 s). BF11 + BF13 (`runs/20261203-210757`,
  suite lock, all other suites skipped): 44 ok, 0 failed, `done`. Released as 0.1.30 and installed into with-mod.
  shipyard-dev restored (suite lock, dev mapping commented out, flags removed, KSP closed).
