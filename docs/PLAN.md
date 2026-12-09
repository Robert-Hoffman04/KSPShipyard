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
3. The design view opens **in place, in the flight scene**. There is no scene change.
   - The live world stays on screen exactly as it is in flight: the real planet, terrain, KSC,
     sky, sun, the construction craft and other vessels. Every visual mod (Scatterer, EVE,
     Parallax and so on) keeps rendering as normal. Nothing is captured, copied or faked.
   - The game is frozen while designing: no physics, no time passing.
   - VAB/SPH-style editing tools appear on top: the part list, attaching and snapping, symmetry,
     gizmos, and right-click tweakables.
   - The new parts are placeholders with no physics, attached to the build port, which is the
     locked root. The build area is drawn, and parts outside it are highlighted red.
4. Click **Begin construction**. The design view closes, the game unfreezes, all resources the
   job needs are taken from the construction craft, and the job starts.
5. Game time passes, including while the player is elsewhere. When the work is done and the
   construction craft is loaded, the assembled craft appears attached to the build port.
6. Right-click the build port → **Undock** (the stock entry a PreAttached port shows; it runs the node decouple) to release the assembled craft. Before that,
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

**Designing happens in the flight scene, in place, on the live world.** The player never leaves
flight. There is no editor scene, no VAB/SPH building, and no captured or copied backdrop.

- **Game frozen:** while the design view is open, physics and time are frozen. Freezing and
  unfreezing must be safe, including the frozen state surviving a save and load.
- **Editing tools:** VAB/SPH-equivalent tools run in flight, on top of the world:
  - the part list and search;
  - attaching, with stack and surface snapping;
  - symmetry;
  - rotate and offset gizmos;
  - undo;
  - right-click tweakables, including mod tweakables (TweakScale, B9PartSwitch, texture switchers).
- **Placeholder parts:** the new parts have no physics and are attached to the build port.
  They become real parts only when construction completes (§10).
- **Implementation route (owner's decision): host KSP's own editor, taken from the editor
  scene, inside the frozen flight scene.** Nothing in the build tool is reimplemented: the part
  list, search, attaching and snapping, symmetry, gizmos, undo, right-click tweakables (with mod
  tweakables), and the staging and action-group editors are KSP's own `EditorLogic` and editor UI.
  - **Loading:** the editor Unity scene is loaded additively into flight. Everything in it that
    isn't part of the build tool is kept from starting or is removed. That includes:
    - `EditorDriver`'s startup steps: reloading the save, loading the VAB/SPH scenery, changing
      time or pause state, and launch-site setup;
    - duplicate managers, scenarios and cameras;
    - the building.
  - **Editing in place:** the editor works on a design `ShipConstruct` rooted on the real build
    port, in the world at the port's position. Its camera orbits the port.
  - **Scene checks:** KSP and mod code that branches on `HighLogic.LoadedScene` /
    `LoadedSceneIsEditor` is handled with targeted patches, so the build tool behaves as in the
    VAB while the flight scene keeps running underneath. Visual mods keep seeing the flight scene.
  - **Other mods' editor forms (user report, 2026-11-25):** mods show in the design view what they
    show in the stock editor (their editor windows, launcher buttons and part-menu fields), not their
    flight forms. The editor addons (`KSPAddon` `EditorAny`) start when it opens, as the AddonLoader
    would start them for the editor scene, and run in the editor scene context, IMGUI windows
    included; addons that change rendering are skipped (`HOSTED_EDITOR` `skipAddon`). Mod scenario
    modules that also run in the editor (Kerbalism's UI and planner) run their UI messages in the
    editor context while hosted. A mod whose editor addons run there has its flight-only addons
    paused (Kerbal Engineer's flight core), and flight-scene IMGUI is not drawn.
  - **Freeze (user-directed general time fix):** the game is paused the stock way
    (`FlightDriver.SetPause(true, false)`), but the editor runs on normal time (`Time.timeScale` 1),
    as in the VAB, so part animations, coroutines, `FixedUpdate`, tweens and the UI behave as stock.
    The flight world is held still by other means: Unity physics simulation off, `Planetarium`
    paused (UT and the bodies stop), and every script, animation and particle system on the
    loaded vessels disabled or paused, plus Krakensbane, FloatingOrigin and OrbitPhysicsManager.
    Rendering is not frozen: the flight cameras (which can sit in the active vessel's hierarchy),
    the components mods put on them (clouds, scattering) and the vessel's reflection probe keep
    running, so the world looks exactly as in flight.
    The build tool's code (design parts and their modules, part menus, `EditorLogic`, editor apps)
    sees the editor scene and an unpaused game. Universal time, vessels, physics, resource flow and
    engines must stay frozen throughout.
  - **Spike lessons:** a naive additive load (branch `spike/live-world-design-view`,
    `docs/live-world-spike.md`) let `EditorDriver` reload the save, load the VAB, unpause physics
    and start duplicate instances. Those are the specific things the host has to block.
  - **Saving while the design view is open:** a scenario node stores the design and an "open"
    flag. After loading, the game is re-frozen and the design view reopened.

Not used: the editor scene, the VAB/SPH building, and any captured or copied rendering of the
surroundings.

## 4. Repository layout

```
KSPShipyard/
  Directory.Build.props            KSP paths (same scheme as KSPOnDemandTextures)
  src/KSPShipyard.Geometry/        net472 + net8.0 (KSP's Mono has no netstandard facade), no Unity:
                                   hulls, containment, job formulas
  src/KSPShipyard/                 net472 plugin (Assembly-CSharp, UnityEngine, Harmony)
  tests/KSPShipyard.Geometry.Tests/  net8 xunit, `dotnet test`
  GameData/KSPShipyard/
    Parts/Marker/                  the one marker part, the Work Lamp (Stand) model copy and its textures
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
| `ModuleBuildMarker` | PartModule (`markerType = Orbital` or `Ground`, or the active subtype of the B9PartSwitch module named by `switchModuleID`; it also sets the ModuleLight colour) | Provides the marker point (the `markerPoint` transform, falling back to the part position). Ground markers are also cargo parts (`ModuleCargoPart`), so kerbals can carry them on EVA and place them on the terrain. |
| `BuildVolume` | Geometry library | `OrbitalHull` (3D quickhull) and `GroundPrism` (2D monotone-chain hull, base height and top height). Provides `Contains(point, tolerance)`, a mesh for drawing, and degeneracy checks. |
| `ConstructionContext` | Data for one design session (in flight) | Construction vessel and build port, mode, the build volume, available resources and engineers. |
| `EditorHost` + `DesignSession` | Flight-scene design view (route per §3) | Freezes the game, provides the editing tools and placeholder parts on the build port, runs the area check, shows the cost panel, and handles Begin and Exit in place. |
| `ShipyardFlight` | `KSPAddon(Flight)` | Draws the build area in flight, charges resources at Begin, and spawns completed craft (job status is shown as part-menu lines on the build port). |
| `ShipyardScenario` | `ScenarioModule` (Flight, Editor, Tracking Station, Space Center) | Persistent jobs: design `ConfigNode`, resource ledger, work required and done, rate, state, last UT. |
| `JobRules` | Geometry library (pure, unit-tested) | Material, work and rate formulas, driven by `KSPShipyard.cfg`. |

## 6. Design view: in place on the live world

- **What renders:** the flight scene keeps rendering normally while the design view is open, with
  the real cameras, lighting and visual mods. KSPShipyard changes nothing about how the world is
  drawn.
- **Camera:** an editor-style camera orbits the build port, with VAB-style (radial symmetry
  default) or SPH-style (mirror default) controls chosen per port.
  - On closing the design view, the flight camera returns exactly to its previous state.
- **Work lamp:** an optional camera lamp for designing on the night side. It's off by default.
- **Build area:** drawn in the world around the build port, the same as *Show build area* (§7.1).
- **Placeholder parts:** shown at their real positions on the build port. They don't collide
  with or affect the construction craft or the world.
- **Closing:** Exit and Begin both close the design view in place, restoring input, the camera
  and the frozen state. Nothing persists except a Pending job, and only after Begin.
- **Build direction (design change approved by the user, 2026-11-25, 0.1.7):** the build port's part
  menu (flight and stock editor) has *Build direction: along the port / sideways (90°)*, a two-state
  toggle persisted per port next to *Design view: VAB/SPH style*. Along the port (the default) the design
  frame is the port frame, the editor's up along the port's outward axis. Sideways, the design frame is
  the port frame turned exactly 90° about its X axis: the editor's up is square to the port's axis, which
  lies horizontal (along the editor's −Z), "building sideways from the port". No other angles. Parts from
  the list, WASDQE rotation, the gizmos, symmetry and the camera follow the design frame (new parts and
  root-relative symmetry read the root's orientation turned with the frame). The build area and its
  containment test stay in the port frame. The design is stored relative to the port, so the finished
  craft is placed attached exactly as designed in either direction.

## 7. Build areas

*§16 (2026-12-06): build areas now qualify a craft launch site (a construction flag or build-area part) instead of a build
port; the marker, pad and flood rules below still define what a valid area is.*

### 7.1 Markers

- **Orbital markers:** mounted on the construction craft only. At least 4 non-coplanar markers.
- **Ground markers:** on the construction craft, and/or placed on the terrain.
  - A placed marker is its own landed vessel and counts when it is within `groundMarkerRange`
    (default 250 m) of the build port.
  - Markers on the craft and on the ground combine into one hull.
  - At least 3 non-collinear markers.
- **Appearance (user decision, 2026-11-25):** one marker part, `KSPShipyard_Marker`, built from a copy of
  the stock Work Lamp (Stand) model (`light_07` and its textures) kept inside GameData/KSPShipyard, so it
  does not depend on Squad's files (ReStock removes the stock meshes the first markers were built from).
  Two independent B9PartSwitch variant sets (two `ModuleB9PartSwitch` modules, since stock
  `ModulePartVariants` allows one set): Ground (orange light) / Orbital (cyan light), setting
  `markerType` and the light colour; and With legs and post / Without (lamp head only), toggling the
  stand mesh. B9PartSwitch is a required dependency. The old part names `KSPShipyard_GroundMarker` and
  `KSPShipyard_OrbitalMarker` remain as hidden parts (`TechHidden`, category none) fixed to their type.
  A unit test fails if a part config references a model or texture outside GameData/KSPShipyard.
- **Markers on the stock work lamps (design change approved by the user, 2026-11-26, 0.1.11; replaces the
  Appearance decision above):** no marker parts of our own. A ModuleManager patch
  (`@PART[groundLight1|groundLight2]:HAS[!MODULE[ModuleBuildMarker]]:FOR[KSPShipyard]`) adds `ModuleBuildMarker` to
  the stock Work Lamp - Small and Work Lamp - Stand and lets them surface-attach. The type is a persistent KSPField
  cycle (`UI_ChooseOption`) in the part menu, editor and flight: None (default, a normal lamp), Ground, Orbital or
  Flood (with Scan Volume). No light colour cue (the stock lamp's colour picker stays the player's). The legs/lamp-head
  variant set and the copied `light_07` model and textures are removed; B9PartSwitch is no longer required. The old
  names `KSPShipyard_Marker`, `KSPShipyard_GroundMarker` and `KSPShipyard_OrbitalMarker` stay as hidden clones of the
  (stock or ReStock-restyled, ReStock patching first in `000_ReStock`) stand lamp, keeping their saved type. The unit
  test now requires that the mod ships no models or textures and names no asset path.
- **Flood marker (design change approved by the user, 2026-11-25, 0.1.7):** a third value of the Marker
  type variant set, Flood (green light), on the construction craft only. Placed inside an enclosed space
  on the craft (a cargo bay, a fairing, a box built from parts), the whole space is the build area, without
  wrapping it in markers. It works landed and in orbit; with Flood markers on the craft, its ground and
  orbital markers are ignored (noted).
  - The space is found from the craft's own colliders (non-trigger, active, the markers' own left out), in
    the port frame: each collider marks the voxels (`floodVoxelSize`, default 0.2 m) it comes within half a
    voxel diagonal plus `floodGapClose` (default 0.05 m) of, then the free voxels connected (6-neighbour) to
    the marker are filled, within a cube of `floodMaxSize` (default 40 m) around it. Several Flood markers:
    the union of their spaces.
  - **Leaks are not guessed:** if the fill reaches the side of that cube (an opening, or a space larger than
    allowed) the area is not valid. The way out from the marker is drawn red in the outline with a red ball
    at the opening (the last voxel of the way out still walled on at least 4 sides), and the reason blocks
    construction ("not closed: it leaks out at the red ball"). A marker inside a part, or a port that doesn't
    open into the space, is not valid either.
  - The fill is recomputed only when the craft changes (a key of every part's pose relative to the port,
    its variant and animation state, quantised), on a worker thread: nothing is computed per frame.
  - Drawn as the outline of the filled space (the voxel surface's turning edges, one mesh), in flight, in the
    stock editor preview and in the design view, whose red out-of-area check tests parts against the filled
    voxels within `floodTolerance` (default 0.3 m).
- **Show build area** draws the hull or prism in flight and lists any problems: too few
  markers, degenerate layout, or a marker type that doesn't match the vessel's situation.
- **Preview in the stock VAB/SPH (design change approved by the user, 2026-11-25):** the port's
  *Show build area* is also in its part menu in the stock editor (not in the hosted design view).
  It draws the build area the craft's own markers make, as it would look in flight: the orbital
  hull from its orbital markers and the ground prism from its ground markers (up being the
  editor's up). Outline only, no panels; problems get a brief screen message.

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
- **Overlap warning:** any overlap between the placeholder parts and the construction craft
  (or other vessels) is shown as a warning. It does not block construction.

## 8. Editor behaviour

- **Root part:** the real build port is the root of the design. It can't be picked up,
  deleted or re-rooted. A detached or held subassembly (a merged craft or subassembly not yet
  placed) is re-rooted as in stock.
- **Loading designs:** loading saved craft and subassemblies onto the build port is allowed.
  With nothing on the port but the port itself, Load opens the craft browser without the
  unsaved-changes prompt (the port alone counts as empty).
- **Crew:** placeholder parts carry no crew. Crew board after completion by transfer from the
  construction craft.
- **Begin construction** and **Exit** buttons replace Launch and Exit.
- **Cost panel** (user decision: a *Shipyard* app in KSP's bottom-right application launcher
  in the design view, opening a panel anchored to the launcher and styled exactly like the stock
  editor apps such as Engineer's Report; no separate window):
  - the build-area status and the reasons Begin is disabled;
  - a toggle to show or hide the build-area outline in the design view, remembered;
  - every resource required, against what the construction craft has;
  - work in engineer-hours;
  - estimated time with the engineers aboard;
  - dry mass and part count.

  Begin is disabled while any requirement is unmet.
- **Facility limits:** VAB/SPH upgrade-level limits on parts and mass don't apply. The build
  area and the resources are the limit.
- **Begin construction:** the placeholder parts are saved as the design (a craft
  `ConfigNode` rooted on the build port), the job is stored in `ShipyardScenario`, the
  resources are charged (§9.2), the placeholders are removed, and the game unfreezes.
- **Exit:** the placeholders are removed and the game unfreezes. No job is created.
- **Backup save:** before opening the design view, the game is saved to a backup named
  `shipyard-before-design`.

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
   Hidden resources (`RESOURCE_DEFINITION` with `isVisible = false`) are not materials but mods'
   internal state, e.g. Kerbalism's processes (`_FuelCell`): they are left out of the cost, the
   missing-material checks, charging and refunds (`ignoreHiddenResources = true`; more by name with
   `IGNORE_RESOURCE { name = ... }`). User report, 2026-11-25.
   Intake resources (any resource a part's `ModuleResourceIntake` collects, such as `IntakeAir`
   or CRP's `IntakeAtm`) are not materials either: an intake's buffer refills itself
   (`ignoreIntakeResources = true`). A resource named by a `MATERIAL` node is never ignored.
   User report, 2026-11-25.
3. **Non-transferable resources (user decision, 2026-11-24):** "Solid Fuel should be handled
   separately from most resources, since in stock KSP it's not transferable or manufacturable
   on site. Just use twice that amount of Ore for now."
   - SolidFuel in the design is **not** taken from the construction craft's SolidFuel. It costs
     2 × its units of **Ore**, added to the Ore material cost. Refunds return that Ore.
   - The Shipyard panel's resource list shows it as e.g. "SolidFuel → Ore (2×)".
   - Configured like materials, so other non-transferable resources can be added later:

   ```
   SUBSTITUTE
   {
       resource = SolidFuel
       payWith = Ore
       factor = 2
   }
   ```

### 9.2 Charging, cancelling and refunds

- **When charged:** everything is taken at once, when the Pending job reaches flight (the
  construction vessel is loaded right after Begin).
  - Resources are drawn vessel-wide.
  - It's all or nothing: if anything is short (which can't happen unless the vessel changed),
    nothing is taken and the job is discarded with a message.
  - Once charged, the job is **Running** and its ledger records exactly what was taken.
- **Cancel construction:** available from the build port's right-click menu (which also shows the job's progress, time left and charges),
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
  - If the construction craft is loaded, time warp is cancelled and the craft spawns (§10)
    once the construction craft has been off rails at 1x for 2 seconds (a craft unpacked
    straight after on-rails warp gets a velocity kick). User report, 2026-11-25.
  - Otherwise the job becomes **Ready** and spawns the next time the construction craft loads.
- **Build port during a job:** it can't dock.

### 9.4 Parts' own costs (`KSPSHIPYARD_COST`, GitHub issue #2)

A Module Manager patch can add this node to any `PART`. Parts without it cost as in §9.1.

```
KSPSHIPYARD_COST
{
    replaceDefault = true     // this part's dry mass is left out of the MATERIAL cost (default false: on top of it)
    workHours = 5             // extra work hours
    area = 3                  // optional overrides of the measured size, m2 and m3
    volume = 1
    RESOURCE
    {
        name = Insulation
        perTonne = 1          // per t of dry mass; perVolume per m3, perArea per m2, perPart fixed; they add up
        perArea = 2
    }
    PART                      // ingredient: cargo parts
    {
        name = superconductingMagnet
        count = 2
    }
}
```

- **Size:** measured once per part from its prefab. Area: the six sides of the drag cube (the mean of several cubes;
  without one, the surface of the colliders' hull). Volume: the sum of the colliders' volumes, a mesh collider as its
  convex hull, at most the hull of all of them. Both are approximate. They scale with `Part.rescaleFactor` (TweakScale);
  parts that change shape in other ways use the configured size.
- **Resources** named here are always materials, even if hidden or ignored (§9.1), and are not substituted.
- **Ingredients** are found by part name ('_' and '.' are the same) in the stock cargo containers (`ModuleInventoryPart`)
  of the construction craft. Kerbals' own inventories don't count.
- **Charge:** all or nothing together with the resources (§9.2). The ledger keeps the stored parts' snapshots.
- **Cancel:** the parts go back into containers with room (slots, volume and mass limits; stacks are filled first). What
  doesn't fit is named in the "Not enough storage" dialog; if more would be lost by the time it is confirmed, it asks again.
- **Errors** in the node (unknown resource or part, bad number, a part that can't be stored as cargo) are logged with the
  part's name and block Begin for designs with that part.

## 10. Spawning: attached to the build port

*Superseded by §16 (2026-12-06): new craft are no longer built off docking ports; they are designed in the always-immersive
editor at a construction flag or build-area part and launched from there. This section stays as the record of the port route.*

The assembled craft becomes part of the construction vessel, attached to the build port, with
the port in the stock `PreAttached` state. Release is the stock **Undock** entry, which on a PreAttached port runs the stock node decouple.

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
`floodMaxSize`, `floodVoxelSize`, `floodGapClose`, `floodTolerance` (§7.1),
and `MATERIAL` and `SUBSTITUTE` nodes (§9.1).

## 12. Compatibility and risks

| Risk | Handling |
|---|---|
| Spawn physics with large craft | Assemble while on rails. M6 test with 5- and 200-part craft, in orbit and landed. |
| Editor-only mod state (TweakScale, B9PartSwitch, TU recolour) | Stored in the craft node and restored by `LoadShip`. Tested in with-mod. |
| Mod tweakables on placeholder parts in flight (TweakScale, B9PartSwitch, texture switchers) | Assessed in the spike (§3). Tested in game with those mods. |
| Freezing the game | Freeze and unfreeze must be lossless, including across save and load. |
| Launch-button mods (Kerbal Construction Time) | Not installed. Detected and warned about. Listeners are replaced only while a context is active. |
| KSPCF transpiling `ShipConstruct.SaveShip` / `ConfigNode` | Only public APIs are used. Tested with KSPCF. |
| Memory | The design view adds only placeholder parts and UI to the running flight scene. The 7000 MB watchdog stays as it is. |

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
| **M3** | *(superseded by M4)* Design view in the editor scene. Its area check, red parts and cost panel carry over to M4. | Done, then replaced. |
| **M4a** | Editor hosted in flight: the editor scene loaded additively into the frozen flight scene with only the build tool active (no save reload, no scenery, no unpause, no duplicate managers or cameras). KSP's part list, toolbar and editor camera run over the live world around the build port. | In game: the editor UI appears over the live world with all visual mods unchanged, time and physics stay frozen, the log shows no duplicate-instance or scene errors, and closing it leaves flight exactly as before (5 of 5). Screenshots. |
| **M4b** | Designing on the real port: a design `ShipConstruct` rooted on the build port (root locked), KSP's own placement, snapping, symmetry, gizmos and undo; the area check with red parts and the cost panel; Begin and Exit in place; saving and loading while open. The old editor-scene round trip and snapshot code are removed. | A multi-part design with symmetry is built on the port in game. Out-of-area parts block Begin. Begin stores the Pending job, and Exit leaves no trace. Save and load while open restores the design. Screenshots. |
| **M4c** | Tweakables and loading: stock variants, B9PartSwitch and TweakScale (added to `shipyard-dev`) working through the hosted editor; loading saved craft and subassemblies onto the port. | Variants, B9 subtypes (with correct resources) and TweakScale sizes apply in the hosted editor and survive Begin into the saved design. Screenshots. |
| **M5** | Jobs: Pending → charged → Running, contained-resource cost, Ore material, engineer rate, background progress, job status in the port's part menu, Cancel with full refund. | A job completes correctly across time warp, vessel switching and save/load. Cancel refunds exactly the ledger. With storage too full, the dialog lists the right excess, and both choices behave as specified. |
| **M6** | Spawn test (§10), with a choice between attach and fallback. Can be pulled forward right after M1. | A 200-part craft spawns attached, in orbit and landed, without explosions. The stock Undock entry releases it. |
| **M7** | Full completion path: Ready-on-load, ground terrain check, ports disabled during the job. | End-to-end career test in `shipyard-dev` (KSPShipyard is only tested there, never in with-mod). |
| **M8** | Polish: real marker models, localisation, MM examples for other materials, CKAN metadata. | Playtest feedback addressed. |

## 14. Refit: completed ships back into the editor

Any vessel docked to a valid build port (built by KSPShipyard or not) can be taken back into the
design view, changed, and rebuilt as a refit job.

- **Eligible:** a ship docked (or PreAttached) to a build port of a construction craft. The port's
  part menu offers *Refit docked ship*. The ship may extend outside the build area.
- **Frozen parts:** parts outside the build area are frozen: they can't be moved, removed or
  tweaked, and they are neither charged nor refunded. Frozen as well, so nothing can be moved
  that couldn't be put back: every part on the attachment path from the build port to a frozen
  part (moving it would drag the frozen part along), and every part attached directly to a
  frozen part. Frozen parts show as locked in the design view. New parts may still attach to
  frozen parts, on free nodes or surface-attached to their sides, if the new parts lie inside the
  area (even when the frozen part itself is partly outside). Begin requires every non-frozen
  part to be inside the area.
- **Asteroids and comets:** a docked side holding an asteroid or comet (stock, or reshaped by
  Volumetric Asteroids) can be refitted. The asteroid is always frozen, wherever it is, and is
  carried through the design view, Begin, completion and Cancel exactly as it was (its own saved
  state, not KSP's craft save, which can't hold it). It shows in the design view so parts can be
  placed on it. Parts surface-attached to an asteroid are not frozen just for touching it: they
  can be moved or removed and surface-attached to it again, so the asteroid's surface is a
  normal place to build.
- **Crew:** on entering the refit, crew aboard the docked ship move to free seats on the
  construction craft. If there aren't enough seats, the refit is refused with a message.
- **Design view:** opens with the docked ship loaded onto the port as the design, exactly like
  loading a craft (§8), so all editing works the same.
- **Cost (pay the difference):** parts added are charged like a normal job; parts removed are
  refunded into the construction craft using the Cancel refund rules (§9.2), including the
  too-full warning. Kept parts keep their tank contents; removed parts' contents go back to the
  construction craft.
- **During the job:** at Begin, the original ship is removed into the job (stored in it) and the
  port is disabled as for any job. On completion the modified ship spawns on the same port
  (§10). Cancel restores the original ship exactly and refunds what was charged.

## 15. Always-immersive VAB/SPH (approved by the user, 2026-12-06; route changed by the user the same day)

- **Route (owner's decision):** the stock editor scene stays. Instead of the VAB/SPH building, the
  editor scene renders the real world at the selected launch site: the planet terrain (PQS), the
  KSC buildings and the pad or runway, the sky and the sun, placed correctly around the editor
  floor. No flight scene, no anchor vessel. Visual mods (Scatterer, EVE, Parallax and so on) are
  out of scope for now.
- **Free-standing design:** stock editing, unchanged. The first part placed becomes the root, as
  in stock. There's no build area or containment check.
- **Site switching:** the stock launch-site picker moves the rendered world to the new site right
  away.
- **Stock editor features:** New, Load, Save, Exit, the staging editor and craft files all behave
  as stock. Exit returns to the Space Center.
- **Crew:** the stock crew assignment (from the astronaut complex roster) applies only at the
  stock launch pads. Other sites crew the craft from the crew they actually have there.
- **Launch:** goes through a separate *launch-cost provider* interface. For the stock pads, the
  provider charges stock funds and launches exactly like stock. Later pads can plug in their own
  provider (for example shipyard-style resources and work) without changing the editor code.
  Crew sourcing follows the same per-site provider split.
- **Unchanged:** refit keeps working as it does now. *Superseded by §16:* building off a docking port (§1–§10 port
  builds) is replaced by construction flags and craft launch sites; the port-build code stays until §16 launching is in
  place, then goes.
- **First milestone:** a spike that shows the planet, KSC and launch site rendering in the editor
  scene in the right place around the editor, with the building hidden.

## 16. Construction flags and craft launch sites (approved by the user, 2026-12-06)

The user's words:

> "Rather than having docking nodes be build off of, instead add a new part called a construction flag, do not worry too
> much as this is a placeholder. It should let users pick between VAB/SPH. In either case, the flag is considered the floor
> level for when editor loads. In case of sph, it will need to advertise which direction is forward clearly. If your craft
> has a marker, and the marker had valid build area at the last time it was loaded, then it should appear as a launchable
> location in the main editor drop down. Any part that currently has built-in build areas, (like the space dock and launch
> pad in the save) should get the same functionality as the marker."

Design:

- **Construction flag:** a placeholder part (`KSPShipyard_ConstructionFlag`, a clone of a stock mesh; the mod still ships
  no models). Its part menu has *Editor: VAB / SPH*. In SPH mode it shows a clear forward arrow along the direction the
  SPH's forward (the runway's take-off direction) will take.
- **Build-area parts:** every part with built-in build areas (`ModuleBuildPad`: e.g. the Spacedocks Redeployed docks, the
  Sterling and Keridian pads) gets the same site behaviour as the flag: the VAB/SPH choice, the SPH arrow and a site entry.
- **Floor and orientation:** the editor opens with its floor origin at the site part's transform: the part's up is the
  editor's up, and in SPH mode its forward arrow is the SPH's forward (VAB: the VAB's facing).
- **Validity:** whenever the site's vessel is loaded, the site records whether its build area is valid (the vessel's markers,
  pads or flood spaces form a valid area for its situation per §7; a flag on a craft with no markers counts the flag's own
  vessel situation only, landed/splashed or orbiting). The result is stored in the part's module in the save, so it survives
  while the vessel is unloaded.
- **Editor dropdown:** the stock editor launch-site list shows, next to the stock sites, every site whose area was valid the
  last time its vessel was loaded and whose VAB/SPH choice matches the open editor, named after the vessel (and the part
  when a vessel has several). Choosing one moves the always-immersive editor (§15) to that spot with the same live-world
  rendering as the stock sites; the site's pose is computed from the saved vessel (body, position, orbit, rotation).
- **Launch:** goes through the §15 launch-cost provider: the craft's cost is pulled as resources from the site's vessel
  like a shipyard job (not stock funds), and crew come from the crew at the site, as §15 says for non-stock sites. The
  launched craft appears at the site with the editor floor on the site part's transform.
- **First milestone:** the flag part, the site behaviour on build-area parts, persisted validity, the dropdown entries and the
  editor opening at the site. Launching from these sites can follow in a later milestone.

## 17. Refit from an occupied stock launch site (approved by the user, 2026-12-07)

> "When you attempt to launch something on a stock pad, while an existing craft is already there, it can detect it and
> gives the option to recover or something else. I want the option to Refit there as well which brings it into the editor"

- The stock "launch site not clear" dialog gets a **Refit** button beside its stock options.
- Refit brings the vessel occupying the site into the editor, using the §14 refit rules.
- Launching the refitted craft replaces that vessel. It never duplicates it.
- The same dialog, Refit included, also appears when the user switches the editor to an occupied site in the launch-site
  list (user, 2026-12-07: "The popup should probably also now show up whenever you switch to that pad").

## 18. Refit at the nearest pad (approved by the user, 2026-12-07)

> "I'd like a refit to nearest pad option. With a configurable range, that brings it back into that pads editor"

- **Where:** a "Refit at nearest pad" entry in the stock flight altimeter hover menu, next to Space Center / Recover. The user
  asked for it to be one of those options.
- **Pads:** stock launch sites and §16 craft sites, meaning construction flags and build-area parts.
- **Range:** configurable. The entry is offered only when such a pad is within range of the active vessel.
- **Behaviour:** the vessel opens in that pad's editor under the §17 refit rules. It is moved to the pad only when the refit
  is successfully launched, and launching replaces it there. Leaving the editor without launching leaves the vessel
  exactly as it was.
- **Orbital shipyards count too** (user, 2026-12-07: "make sure an orbit shipyard can count for a refit too"). A vessel in
  orbit within range of an orbital craft site, such as a space dock, is offered the refit there. Launching it there uses
  the orbital craft-site launch.

## 19. Nearby craft tab in the editor (approved by the user, 2026-12-08)

> "In the editor, create a new tab under the sub assemblies icon, in the same group, this is going to let you bring in other
> craft near the launch pad"

- **Tab:** a new part-list category tab in the editor, under the Subassemblies icon and in the same group.
- **Listed craft:** vessels within `nearestPadRange` (§18) of the editor's current launch site, whether a stock pad or a
  §16 craft site. The site's own vessel and debris are left out.
- **Bringing one in:** it is picked up like a subassembly. It can be attached to the ship or placed free-standing.
- **On launch:** the original vessel is consumed into the new craft. Its crew stay aboard in their seats and its resources
  stay. Its already-built parts count toward cost only as a difference, like a refit (§14/§17), so they are free.
- **Before launch:** leaving the editor without launching leaves the original vessel unchanged (as in §18).

## 20. Construction scaffolding (approved by the user, 2026-12-08)

> "When building at a remote pad, it uses the construction time. During that time nothing renders. Instead I would like to
> create a system that draws some kind of adaptive scaffolding over the area. Something that can roughly approximate the
> shape of the desired vehicle."

- **When:** while a remote-site construction job is waiting for its construction time to pass, scaffolding stands where the
  craft will appear, in the craft's final pose. It is drawn whenever the site is loaded in flight.
- **Shape (voxel shell):** the design's part colliders are split into cubic cells of about 1–2 m. Every occupied cell gets
  scaffold. The result is a blocky outline of the vehicle: stack, side boosters, wings.
- **Fill threshold (user, 2026-12-08):** a cell gets scaffold only when at least `scaffoldFillPercent` of its volume is
  inside the craft's colliders (setting in `KSPShipyard.cfg`), so thin parts such as radiator fins are not boxed in.
- **Look (pillar pieces, user, 2026-12-08):** the scaffold is built from the user's pillar pieces (bottom, middle, top,
  top+bottom; one cell each, Y-up). Each vertical run of filled cells becomes a pillar: a bottom piece at its lowest cell,
  a top piece at its highest, middle pieces between, and the top+bottom piece for a single-cell run. Pieces are scaled to
  the cell size. (Replaces the earlier frame lattice.)
- **Progress:** static. The full scaffold appears when the job starts and stays unchanged until completion.
- **Completion:** when the craft actually loads in, the scaffold is taken down from the top downward in a short animation,
  revealing the craft.
- **Visual only:** it has no colliders, mass or physics effect, and is not saved as parts. It is rebuilt from the job's
  design whenever the site loads, and removed when the job is cancelled.

### 20.1 Construction time at craft sites (approved by the user, 2026-12-08)

> "Craft-sites SHOULD have been using the built time to start with. Also this version should disable port building in
> general. Stock Kerbin sites should not use the build-time though"

- **Craft-site launches take construction time:** launching at a §16 craft site charges the cost as now, then runs a §9.3
  job (work-hours, engineers at the site's vessel). The scaffold stands while it runs; the craft spawns at the site when
  the work is done, then the scaffold comes down.
- **Refits at craft sites:** take construction time only for the added work (parts added or changed). The original vessel
  is taken away when the refit launches (it is being rebuilt); only the scaffold, covering the new shape, stands while the
  work runs. Cancelling the job brings the original back unchanged. (User correction, 2026-12-08.)
- **Stock Kerbin sites stay instant:** the stock launch pad, runway and other stock launch sites launch straight away.
- **Port building is removed:** the §10 docking-port route (Design craft here / Begin on a build port) is no longer offered.
