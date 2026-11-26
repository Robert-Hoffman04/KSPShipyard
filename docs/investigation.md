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

## Open: spawn jerk on clipped autostrutted parts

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

**Strongest lead.** At the unpack, `FindObjectsOfType<Joint>()` shows extra `ConfigurableJoint`s, **locked** (`Locked/Locked`),
on GameObjects named `nflv-engine-rutherford-1(Clone) Drag Rendering Clone` (connected to `restock-engineplate-125-2`) and
`nflv-engine-rutherford-vac-1(Clone) Drag Rendering Clone` (connected to `EnginePlate5`): drag-cube render clones of the
engines that still carry a copy of the engine's attach joint, sitting at the render position near the world origin. The
plates being pulled to exactly that point with zero velocity fits a locked joint to a clone. with-mod runs **KSPCF
`DragCubeGeneration`**, which replaces stock drag-cube rendering; it logged `Creating drag cubes for part
'nflv-engine-rutherford-1'` (x9) and `'nflv-engine-rutherford-vac-1'` while the new parts started (before the couple), and the
clones evidently outlive the unpack. A Harmony postfix on stock `DragCubeSystem.SetupPartForRender` that strips joints from the
clone did **not** help, most likely because KSPCF's generator does not go through it.

**Next steps.**
1. Decompile KSPCF `DragCubeGeneration` (`DOTNET_ROLL_FORWARD=Major ilspycmd -t KSPCommunityFixes.Performance.DragCubeGeneration`
   or similar) and find where it clones the part, whether it removes `Joint`/`Rigidbody`, and when it destroys the clone.
2. Confirm with a test-only MM patch `@KSP_COMMUNITY_FIXES:FINAL { @DragCubeGeneration = false }` (in a test-only mapped
   folder; never edit the user's mod files): if the kick disappears, the cause is proven.
3. Fix candidates: before unpacking, destroy (`DestroyImmediate`) every `Joint` whose GameObject name contains
   `Drag Rendering Clone` and that is connected to a part of the vessel, or wait until no such clone exists before
   `GoOffRails`; report the clone joint to KSPCF upstream.
