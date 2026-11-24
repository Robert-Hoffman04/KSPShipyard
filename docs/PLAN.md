# KSPShipyard: implementation plan

**Status: approved.** This document is the specification for KSPShipyard. It is read-only;
changes need a new revision approved by the project owner.

KSPShipyard is a KSP 1.12 mod that lets one craft build another on-site, in orbit or on a
surface, from resources it carries, with engineers and time.

## 1. Concept

| Term | Definition |
|---|---|
| **Construction craft** | A vessel with at least one empty docking port (the **build port**), the required resources, and at least one engineer. |
| **Assembled craft** | The craft being designed and built. Its first part attaches to the build port. |
| **Orbital marker** | A marker part mounted on the construction craft. Together, all orbital markers form the vertices of a 3D convex hull: the orbital build area. Valid only in space (orbiting, sub-orbital or escaping, never landed or splashed). |
| **Ground marker** | A marker part either mounted on the construction craft *or* placed on the terrain as its own vessel. All ground markers in range are projected onto the plane perpendicular to local gravity. Their 2D convex hull, extruded upward to the build height (default 10 km), is the ground build area. Valid only while landed or splashed. |
| **Build job** | A committed design. Its resources are taken up front; it accumulates engineer work over game time, and when finished the assembled craft appears attached to the build port. It can be cancelled for a full refund until it completes. If the construction craft lacks room for the refund, the player is warned before anything is lost. |

Player flow:

1. A construction craft is in place with markers, an empty build port, resources and
   engineers.
2. Right-click the build port → **Design craft here**.
3. The game loads the KSPShipyard design view.
   - It uses the VAB/SPH editor tools, but **the VAB/SPH building is never loaded**.
   - The scene is a static recreation of where the construction craft really is: its
     surroundings, the sky, sunlight, nearby terrain and vessels, and the construction craft
     itself.
   - The build port is the locked root part. The build area is drawn, and parts outside it are
     highlighted red.
4. Click **Begin construction** (replaces Launch). The game returns to flight on the
   construction craft. All resources the job needs are taken from the construction craft and
   the job starts.
5. Game time passes, including while the player is elsewhere. When the work is done and the
   construction craft is loaded, the assembled craft appears attached to the build port.
6. Right-click the build port → **Decouple node** to release the assembled craft. Before that,
   crew and resources can be transferred, because it is part of the same vessel.
7. At any point before completion, **Cancel construction** refunds everything that was taken.
   If the construction craft can't hold it all, the player is warned first and can keep building
   instead.

## 2. Prior art

Extraplanetary Launchpads (EL, KSP 1.12, GPL-3.0) builds saved `.craft` files at pads and
orbital docks from RocketParts, and needs KIS for its survey stakes. KSPShipyard differs:

- It designs in place, in a recreation of the real location.
- Build areas are convex hulls from markers.
- The finished craft attaches to an ordinary docking port.
- There is no KIS dependency.

No EL code is copied.

## 3. Editing approach

Designing uses KSP's own editor (`EditorLogic`): the part list, symmetry, gizmos,
subassemblies, undo, the staging and action group editors, and every mod's editor tweakables
(TweakScale, B9PartSwitch, texture switchers).

Visually the editor is replaced: no VAB/SPH building, crew or props. The scene shows a static
snapshot of the construction craft's real location (§6). The only visible differences from
flight are the editor UI and the fact that nothing moves.

An in-flight editor and loading the editor on top of the flight scene are **out of scope**.

## 4. Repository layout

```
KSPShipyard/
  Directory.Build.props            KSP paths (same scheme as KSPOnDemandTextures)
  src/KSPShipyard.Geometry/        net472 + net8.0 (KSP's Mono has no netstandard facade), no Unity:
                                   hulls, containment, job formulas
  src/KSPShipyard/                 net472 plugin (Assembly-CSharp, UnityEngine, Harmony)
  tests/KSPShipyard.Geometry.Tests/  net8 xunit, `dotnet test`
  GameData/KSPShipyard/
    Parts/OrbitalMarker/, Parts/GroundMarker/
    Patches/                       MM: ModuleShipyardPort on every ModuleDockingNode part
    Localization/en-us.cfg
    KSPShipyard.cfg                KSPSHIPYARD_SETTINGS
    Plugins/KSPShipyard.dll          the plugin
    Plugins/KSPShipyard.Geometry.dll geometry library (separate so it can be unit-tested without KSP)
  tools/deploy.sh                  build, then copy into deploy/GameData/KSPShipyard, which the
                                   `shipyard-dev` launcher instance maps; refuses while KSP runs
  tools/launch-test.sh             launch shipyard-dev under the 7000 MB watchdog, check the log
  devdriver/                       test-only addon driving scripted in-game runs; deploy.sh puts it in
                                   deploy/GameData/KSPShipyardDev (mapped separately, never shipped)
```

## 5. Components

| Component | Kind | Responsibility |
|---|---|---|
| `ModuleShipyardPort` | PartModule, added by MM to every part with `ModuleDockingNode` | Right-click actions: *Design craft here*, *Show build area*, *Job status*, *Cancel construction*. Checks that the port is free. Disables docking on the port while a job is active. |
| `ModuleBuildMarker` | PartModule (`markerType = Orbital` or `Ground`) | Provides the marker point (the `markerPoint` transform, falling back to the part position). Ground markers are also cargo parts (`ModuleCargoPart`), so kerbals can carry them on EVA and place them on the terrain. |
| `BuildVolume` | Geometry library | `OrbitalHull` (3D quickhull) and `GroundPrism` (2D monotone-chain hull, base height and top height). Provides `Contains(point, tolerance)`, a mesh for drawing, and degeneracy checks. |
| `ConstructionContext` | Data carried across the scene switch (static, mirrored in the scenario) | Construction vessel `persistentId`, build port part `persistentId` and node ID, mode, marker points, gravity up, sun direction, available resources and engineers, and the scene snapshot (§6). |
| `ShipyardEditor` | `KSPAddon(EditorAny)`, active only while a context exists | Skips the building, builds the static scene, loads the proxy root, locks the root, replaces the buttons, runs the area check, and shows the cost panel. |
| `ShipyardFlight` | `KSPAddon(Flight)` | Draws the build area in flight, takes the snapshot, charges resources on return, shows the job window, and spawns completed craft. |
| `ShipyardScenario` | `ScenarioModule` (Flight, Editor, Tracking Station, Space Center) | Persistent jobs: design `ConfigNode`, resource ledger, work required and done, rate, state, last UT. |
| `JobRules` | Geometry library (pure, unit-tested) | Material, work and rate formulas, driven by `KSPShipyard.cfg`. |

## 6. Design view: the static scene

### 6.1 No building

- `EditorDriver.Awake` normally loads the building with
  `SceneManager.LoadScene("VABscenery"|"SPHscenery", LoadSceneMode.Additive)`. While a
  `ConstructionContext` is active, a Harmony prefix on that call skips it.
- `EditorDriver.Start` waits for objects from that scene:
  - `GameObject.Find("VABCrew"/"SPHCrew")`;
  - the scenery root `"VABscenery"/"SPHscenery"`;
  - an `UpgradeableInteriorScene` in the root's children;
  - and then `EditorBounds.CenterSceneryOrigin(root)`.

  KSPShipyard creates an empty stand-in hierarchy with those names and an
  `UpgradeableInteriorScene` that reports a non-2 facility level, so the props branch is
  skipped. No building geometry, lights, colliders or props are ever loaded.
- **Fallback** if the stand-in proves brittle: let the scenery scene load, and destroy all its
  renderers, lights and colliders in the `sceneLoaded` callback, before the first rendered frame.
- `RenderSettings.customReflection` (normally the VAB/SPH reflection cubemap) is replaced with
  the captured environment cubemap.
- The VAB/SPH choice only sets the camera style and default symmetry (VAB: radial, orbiting
  camera; SPH: mirror). The visuals are identical either way.

### 6.2 Snapshot taken in flight (at *Design craft here*)

All poses are stored in the **build port frame**: origin at the port's attach node, +Y along
the node's outward direction.

1. **Environment cubemap** (sky, distant planet, horizon, atmosphere).
   - Rendered from the build port's position by running the real flight camera stack into six
     square faces (one render texture per face, drawn by Unity's own frame loop over a few frames
     while the game is paused; every camera property touched is restored), in order:
     1. galaxy camera;
     2. scaled-space camera;
     3. local camera with vessels hidden.
   - Each camera after the first clears depth only, so the layers stack.
   - Resolution `snapshotCubemapSize` (default 1024 per face).
   - Scatterer, EVE/volumetric clouds and Parallax hook specific cameras. Whatever they contribute
     to this capture is kept. If one of them breaks the capture, that mod's layer is skipped and
     the stock render is used.
2. **Construction craft:** a static copy of every renderer.
   - `MeshFilter.sharedMesh` is copied as-is. Skinned meshes are baked with `BakeMesh`.
   - Materials are copied with their textures.
   - Each copy is placed by its pose in the port frame.
   - No PartModules, colliders or physics.
3. **Other vessels** within `snapshotVesselRadius` (default 500 m), copied the same way. Ground
   markers placed on the terrain are included and highlighted.
4. **Terrain** within `snapshotTerrainRadius` (default 1500 m), surface quads only (PQS, plus
   ocean when splashed):
   - Copy each active quad's mesh and material.
   - If the copied material doesn't render correctly outside flight (Parallax terrain shaders
     rely on per-frame globals), the copy uses the body's stock PQS surface material instead.
   - Scatter objects (grass, rocks) are not copied; the cubemap shows them at a distance.
5. **Lighting:**
   - sun direction, colour and intensity (`Sun.Instance.sunLight`);
   - ambient light;
   - planet-shine direction, if present.
6. All copies live under one `DontDestroyOnLoad` root, which is destroyed when the design view
   closes. Copied textures stay referenced until then, and KSPOnDemandTextures must treat them
   as in use (verified in M4).

### 6.3 Arranging the scene in the editor

- **Ground mode:** the snapshot is rotated so gravity up is the editor's +Y. Terrain is level,
  and the build port and construction craft are as tilted as they are in reality.
- **Orbital mode:** the snapshot is rotated so the build port's outward direction is +Y (VAB
  style) or +Z (SPH style).
- **Root part:** the proxy root part is placed exactly on the snapshot's build port, at the
  same rotation, and locked.
- **Sunlight:** a directional light reproduces the sun.
- **Work lamp:** a toggleable lamp attached to the camera, so designs can be made on the night
  side. It's off by default, so the scene matches reality.
- **Camera limits:** `EditorBounds` (`constructionBounds`, `cameraOffsetBounds`,
  `cameraMaxDistance`, `rootPartSpawnPoint`) are set from the build area, capped at the
  snapshot radius. This keeps the camera and dragged parts within the recreated area.

## 7. Build areas

### 7.1 Markers

- **Orbital markers:** mounted on the construction craft only. At least 4 non-coplanar markers.
- **Ground markers:** on the construction craft, and/or placed on the terrain.
  - A placed marker is its own landed vessel and counts when it is within `groundMarkerRange`
    (default 250 m) of the build port.
  - Markers on the craft and on the ground combine into one hull.
  - At least 3 non-collinear markers.
- **Appearance:** tiny surface-attach parts with a coloured light (orbital: cyan, ground:
  orange).
- **Show build area** draws the hull or prism in flight and lists any problems: too few
  markers, degenerate layout, or a marker type that doesn't match the vessel's situation.

### 7.2 Containment test

- **Test points:** the 8 corners of each collider's local bounds, for every part of the
  assembled craft, transformed into the port frame. The proxy root is excluded.
- **Orbital mode:** every point must lie inside the 3D hull, within `orbitalTolerance`
  (default 0.05 m).
- **Ground mode:**
  - the point, projected onto the ground plane, must lie inside the 2D hull;
  - its height along gravity up must be at least `lowestMarkerHeight − groundTolerance`
    (default 0.5 m) and at most `groundBuildHeight` (default 10 000 m).
- **Results in the editor:**
  - parts that fail are highlighted red and *Begin construction* is disabled, with the reason
    shown;
  - the hull is drawn as a translucent mesh.
- **Overlap warning:** any overlap between the assembled craft and the snapshot of the
  construction craft is shown as a warning. It does not block construction.

## 8. Editor behaviour

- **Root part:** the proxy root is a single copy of the build port's part (same part name and
  variant, hence the same node size and type). Harmony prefixes stop it being picked up,
  deleted or re-rooted.
- **New and Load** are disabled. Merging craft and subassemblies stays enabled.
- **Crew tab:** emptied and locked. Crew board after completion by transfer from the
  construction craft.
- **Launch button:** its listener is replaced with **Begin construction**, and the launch-site
  selector is hidden.
- **Exit button:** returns to flight on the construction craft without creating a job.
- **Cost panel:**
  - every resource required, against what the construction craft has (from the context);
  - work in engineer-hours;
  - estimated time with the engineers aboard;
  - dry mass and part count.

  Begin is disabled while any requirement is unmet.
- **Facility limits:** VAB/SPH upgrade-level limits on parts and mass don't apply. The build
  area and the resources are the limit.
- **Begin construction:**
  1. `ship.SaveShip()` → design node.
  2. Job stored in `ShipyardScenario` as **Pending**.
  3. Save `persistent`.
  4. `FlightDriver.StartAndFocusVessel("persistent", index of the construction vessel)`.
- **Backup save:** before entering the design view, the game is saved to `persistent` (which
  `EditorDriver.Start` reloads) and to a backup save named `shipyard-before-design`.

## 9. Resources and jobs

### 9.1 What a job costs

A job costs the sum of:

1. **Structural material:** for each `MATERIAL` node in `KSPShipyard.cfg`, the stated amount
   per tonne of the design's dry mass (`ShipConstruct.GetShipMass`).
   - The default is a single material, **Ore**, at `tonnesPerTonne = 1`.
   - Materials can be changed, added or removed by editing the cfg or with a MM patch.
   - `tonnesPerTonne` converts using the resource's density; `unitsPerTonne` is for massless
     resources.

   ```
   KSPSHIPYARD_SETTINGS
   {
       MATERIAL
       {
           resource = Ore
           tonnesPerTonne = 1
       }
   }
   ```
2. **Contained resources:** every resource the design holds, in the exact amount set in the
   editor. A full tank costs a full tank's worth of that resource from the construction craft.
   An empty tank costs none.

### 9.2 Charging, cancelling and refunds

- **When charged:** everything is taken at once, when the Pending job reaches flight (the
  construction vessel is loaded right after Begin).
  - Resources are drawn vessel-wide.
  - It's all or nothing: if anything is short (which can't happen unless the vessel changed),
    nothing is taken and the job is discarded with a message.
  - Once charged, the job is **Running** and its ledger records exactly what was taken.
- **Cancel construction:** available from the build port's right-click menu and the job window,
  at any time before completion, while the construction craft is loaded.
  - It refunds **100% of the ledger**, regardless of progress, into the construction craft.
  - If the construction craft can't hold the whole refund, a confirmation dialog appears
    before anything happens:

    > **Not enough storage for the full refund**
    > This craft can't hold everything being returned. The following will be lost:
    > Ore 1 240 units (12.4 t) · LiquidFuel 360 units
    >
    > [ **Keep building** ]   [ Cancel and lose the excess ]

    - **Keep building** closes the dialog. The job continues unchanged, and nothing is
      refunded or lost.
    - **Cancel and lose the excess** refunds everything that fits and discards the rest. The
      log records the amounts lost.
    - The dialog lists only resources that don't fit, with their amounts. When everything fits,
      the job is cancelled without the dialog.
- **Construction craft destroyed or recovered while a job is running:** the job and its ledger
  are lost, with a message.

### 9.3 Work and time

- **Work:** `work = workBaseHours + workHoursPerTonne · dryMass + workHoursPerPart · partCount`.
- **Rate:** `Σ engineers aboard the construction craft: engineerRate · (1 + experienceLevel)`,
  in work-hours per game hour.
- **Engineers:**
  - Begin requires at least one engineer aboard.
  - With no engineers aboard, a Running job pauses.
  - The rate is recomputed when the vessel loads or its crew changes. While the vessel is
    unloaded, crew is read from the `ProtoVessel`.
- **Progress:** `done += rate · (UT − lastUT)`. It's applied when the scenario loads and every
  few seconds while running, so time warp and absence both count.
- **Completed:**
  - If the construction craft is loaded, time warp is cancelled and the craft spawns (§10).
  - Otherwise the job becomes **Ready** and spawns the next time the construction craft loads.
- **Build port during a job:** it can't dock.

## 10. Spawning: attached to the build port

The assembled craft becomes part of the construction vessel, attached to the build port, with
the port in the stock `PreAttached` state. Release is the stock **Decouple node** event.

1. The construction vessel goes on rails.
2. The proxy root is removed from the design node. The parts attached to it are reattached to
   the real build port.
3. The design is loaded as a `ShipConstruct`:
   - `LoadShip(ConfigNode)`;
   - re-rooted on the part attached to the proxy;
   - given new flight IDs and persistent IDs;
   - resources exactly as designed (they were paid for).
4. Parts are positioned by mapping their proxy-relative poses through the real build port's
   transform.
5. It becomes a vessel through the internal
   `ShipConstruction.AssembleForLaunch(..., Orbit orbit, bool orbiting, ...)` overload, using
   the construction vessel's orbit or landed state.
6. `Part.Couple(buildPort)` merges it into the construction vessel, node to node.
7. `buildPort.fsm.StartFSM(buildPort.st_preattached)`. That's what `ModuleDockingNode` does
   itself when it finds a part on its reference node. If it misbehaves, saving and reloading the
   vessel reaches the same state the stock way.
8. **Ground mode check:** before unpacking, a downward raycast from every part. If any part is
   below the terrain, the spawn is held and the job stays Ready, with a message.
9. Unpack. Joint stress is logged for the first seconds.

This path is proven with a test (M6) before the completion work depends on it. The fallback is
a separate vessel held by a temporary fixed joint, released with a *Release* action.

## 11. Settings (`KSPShipyard.cfg`)

`groundBuildHeight`, `groundTolerance`, `orbitalTolerance`, `groundMarkerRange`,
`workBaseHours`, `workHoursPerTonne`, `workHoursPerPart`, `engineerRate`,
`snapshotCubemapSize`, `snapshotTerrainRadius`, `snapshotVesselRadius`, and `MATERIAL` nodes
(§9.1).

## 12. Compatibility and risks

| Risk | Handling |
|---|---|
| Spawn physics with large craft | Assemble while on rails. M6 test with 5- and 200-part craft, in orbit and landed. |
| Editor-only mod state (TweakScale, B9PartSwitch, TU recolour) | Stored in the craft node and restored by `LoadShip`. Tested in with-mod. |
| Visual mods in the snapshot (Scatterer, EVE/volumetric clouds, Parallax, Deferred) | A per-mod fallback to the stock render (§6.2). Tested in with-mod, which has all of them. |
| KSPOnDemandTextures unloading snapshot textures | Snapshot materials stay referenced, and ODPT counts them as in use. Verified in M4. |
| Stand-in for the editor's scenery | Fallback to load-then-destroy (§6.1). |
| Launch-button mods (Kerbal Construction Time) | Not installed. Detected and warned about. Listeners are replaced only while a context is active. |
| KSPCF transpiling `ShipConstruct.SaveShip` / `ConfigNode` | Only public APIs are used. Tested with KSPCF. |
| Memory | Flight is unloaded while the design view is open. The snapshot adds about 30–60 MB. The 7000 MB watchdog stays as it is. |

## 13. Milestones

Each milestone ends with an in-game check on a launcher instance:
- deploy with `tools/deploy.sh` (never overwrites DLLs while KSP is running) and launch with
  `tools/launch-test.sh`;
- screenshots of the KSP window only.

| # | Deliverable | Done when |
|---|---|---|
| **M0** | Scaffold: projects, build props, deploy script, plugin logging its version. | `dotnet build` passes. KSP.log shows `[KSPShipyard] loaded`. |
| **M1** | Geometry library: quickhull, 2D hull, prism, containment, degeneracy, `JobRules`. | xunit tests pass, including degenerate and near-coplanar sets. |
| **M2** | Marker parts (ground markers placeable via EVA), `ModuleShipyardPort`, *Show build area* in flight. | Screenshots of a correct orbital hull and a ground prism using both on-craft and terrain markers. |
| **M3** | Design view round trip without the building: stand-in scenery, proxy root, root lock, Begin/Exit, area check, red parts, cost panel. | 5 of 5 round trips return to the same vessel. No building geometry is ever loaded (checked in the log). Out-of-area parts block Begin. |
| **M4** | Static scene: cubemap, construction craft and vessel copies, terrain, sunlight, work lamp, ground/orbital orientation. | Side-by-side screenshots of flight and design view of the same craft, landed and orbiting, look the same. |
| **M5** | Jobs: Pending → charged → Running, contained-resource cost, Ore material, engineer rate, background progress, job window, Cancel with full refund. | A job completes correctly across time warp, vessel switching and save/load. Cancel refunds exactly the ledger. With storage too full, the dialog lists the right excess, and both choices behave as specified. |
| **M6** | Spawn test (§10), with a choice between attach and fallback. Can be pulled forward right after M1. | A 200-part craft spawns attached, in orbit and landed, without explosions. Decouple node releases it. |
| **M7** | Full completion path: Ready-on-load, ground terrain check, ports disabled during the job. | End-to-end career test in with-mod. |
| **M8** | Polish: real marker models, localisation, MM examples for other materials, CKAN metadata. | Playtest feedback addressed. |
