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
