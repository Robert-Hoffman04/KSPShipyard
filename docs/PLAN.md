# Shipyard: implementation plan

Working name **Shipyard** (rename freely). A KSP 1.12 mod that lets one craft build another
on-site: in orbit or on a planet's surface, from materials it carries, with engineers and
time, instead of launching from KSC.

## 1. The idea

| Term | Meaning |
|---|---|
| **Construction craft** | A vessel with at least one **empty docking port** (the *build port*), the materials, and engineers. |
| **Assembled craft** | The craft being designed and built. Its first part attaches to the build port. |
| **Orbital marker** | Small part. All orbital markers on the construction craft are the vertices of a 3D convex hull. Only valid in space (orbiting / sub-orbital / escaping, never landed or splashed). |
| **Ground marker** | Small part. Ground markers are projected onto the plane perpendicular to local gravity. Their 2D convex hull, extruded upward to a set height (default 10 km, effectively infinite), is the build area. Only valid when landed or splashed. |
| **Build job** | A design that has been committed: it consumes materials and engineer time, and when finished the assembled craft appears attached to the build port. |

Player flow:

1. Fly or land a construction craft with markers, an empty port, materials and engineers.
2. Right-click the port and choose **Design craft here**.
3. Build onto the port with the normal VAB/SPH tools. The build area is drawn and any part
   outside it is shown in red.
4. Press **Begin construction** (replaces Launch). This returns to the construction craft,
   and the job starts.
5. Time passes, even while you are elsewhere. When the job finishes (and the construction
   craft is loaded) the craft appears attached to the port.
6. Choose **Decouple node** on the port to release it, or keep it attached and move crew
   and fuel across first.

## 2. Prior art

[Extraplanetary Launchpads](https://forum.kerbalspaceprogram.com/topic/54284-112-extraplanetary-launchpads-v6993/)
(EL, taniwha, KSP 1.12) is the closest existing mod. It builds craft at launchpads and orbital
docks from RocketParts, and uses survey stakes for ground sites (the stakes need KIS). You pick
a `.craft` file you designed earlier at KSC; you don't edit in place.

How Shipyard differs:

- You design *in the context of the build port*, with the build area and the construction
  craft visible while you work.
- The build area is a convex hull from markers, not a fixed pad.
- The finished craft attaches to an ordinary docking port, so crew and fuel transfer and
  release work with stock mechanics.
- No KIS dependency: the markers are ordinary parts.

EL is GPL-3.0. Read it to see which problems it hit (spawn physics, background progress),
but don't copy code unless Shipyard is also GPL.

## 3. The main decision: where the editing happens

You asked for editing "similar to EVA construction ... using the same or similar UI to the
VAB/SPH". I decompiled KSP's code to see what can be reused. Notes are in
[investigation.md](investigation.md).

**A. Round trip through the real VAB/SPH (recommended for v1).**
Save, switch to the editor scene with the build port as a locked root part, and draw the build
area and a see-through copy of the construction craft around it. Begin construction saves the
design and loads straight back into flight, focused on the construction craft.

- Pros:
  - You get the full editor for free: part list, search, symmetry, gizmos, subassemblies,
    undo, the action group and staging editors.
  - Every mod's editor tweakables keep working: TweakScale, B9PartSwitch, texture switchers,
    procedural parts. With your install this is the deciding factor.
  - Tech-tree locking applies automatically.
- Cons:
  - You get two loading screens per design, roughly 15–40 s each on your install.
  - You see a copy of the construction craft, not the real scene (no terrain, no planet
    behind it).

**B. In-flight editor (possible later).**
A custom editor in the flight scene that places *ghost* parts (no physics) onto the build port.

- Pros: it truly is in place.
- Cons:
  - Everything the editor does would have to be rewritten: part picker, node and surface
    snapping, symmetry, gizmos, the part right-click menu, undo.
  - `EVAConstructionModeEditor` (KSP's EVA construction) does share a base class
    (`EditorLogicBase`) with the editor. But that base only has rotation input, node icons and
    surface raycasts, and EVA construction attaches *real, physics-enabled parts* one at a time.
  - Worst of all, ghost parts would run their PartModules in a flight scene. Most mods'
    tweakables check `HighLogic.LoadedSceneIsEditor`, so TweakScale and the switchers would
    break or misbehave.
  - This is several times the work of A and less compatible.

**C. Load the editor scene on top of flight (rejected).** The editor and flight both depend on
global singletons (`EditorLogic.fetch`, `EditorDriver`, `FlightGlobals`, the cameras,
`HighLogic.LoadedScene`) that assume exactly one scene is loaded. That would be fragile and
crash-prone.

**Plan:** build A first. Keep the job, volume and spawn code independent of the editing method
so that B can be added later as a second way to produce the same "design" object (milestone M7).

## 4. Architecture

```
KSPShipyard/
  Directory.Build.props        KSP paths (same as KSPOnDemandTextures)
  src/Shipyard.Geometry/       netstandard2.0, no Unity: hulls, point tests, cost formulas
  src/Shipyard/                net472 plugin (references Assembly-CSharp, Unity, Harmony)
  tests/Shipyard.Geometry.Tests/  net8 xunit, runs with plain `dotnet test`
  GameData/Shipyard/
    Parts/                     OrbitalMarker, GroundMarker
    Patches/                   MM: add ModuleShipyardPort to docking ports; resource compatibility
    Localization/en-us.cfg
    Shipyard.cfg               SHIPYARD_SETTINGS (rates, heights, resource names)
    Plugins/Shipyard.dll
  tools/deploy.sh              build, then copy into the launcher's mod store (refuses if KSP is running)
  devdriver/                   test-only addon that drives a scripted in-game run (like ODPT's)
```

### 4.1 Plugin components

| Component | Kind | Job |
|---|---|---|
| `ModuleShipyardPort` | PartModule, added to every `ModuleDockingNode` part by MM | Right-click events: *Design craft here*, *Show build area*, *Job status / Cancel*. Checks the port is free. Holds the job ID. |
| `ModuleBuildMarker` | PartModule (`markerType = Orbital/Ground`) | Supplies its marker point (a `markerPoint` transform, falling back to the part position). Highlights itself when the area is shown. |
| `BuildVolume` | Geometry lib | `OrbitalHull` (3D quickhull) and `GroundPrism` (2D monotone-chain hull, plus base height and top height). `Contains(point, tolerance)`, a mesh for drawing, and a degeneracy check (fewer than 4 non-coplanar or 3 non-collinear markers). |
| `ConstructionContext` | Plain data, survives scene switches (static, and also written to the scenario) | Vessel `persistentId`, port part `persistentId` and node ID, mode, marker points and gravity "up", all in **port-local** coordinates, port part name and variant, a snapshot of the construction craft's parts for the ghost, and the material and engineer limits it has. |
| `ShipyardEditor` | `KSPAddon(EditorAny)`, active only while a context exists | Loads the proxy craft, locks the root, swaps Launch, New and Load for Shipyard actions, draws the volume and ghost, checks parts every frame (throttled), and shows costs and time. |
| `ShipyardFlight` | `KSPAddon(Flight)` | Build-area drawing in flight, the job window, completion spawning, and returning from the editor. |
| `ShipyardScenario` | `ScenarioModule` (Flight, Editor, Tracking Station, Space Center) | List of jobs: design `ConfigNode`, costs, `startUT`, work done, rate, state. Background progress is computed from elapsed UT. |
| `JobRules` | Geometry lib (pure) | Material cost, work-hours and the engineer formula, all driven by `Shipyard.cfg`. Unit tested. |

### 4.2 Coordinate frames (the subtle bit)

Everything is stored in the **build port's frame**: origin at the port's attach node, +Y along
the node's outward direction.

- **In flight:**
  - Marker point → `port.transform.InverseTransformPoint`.
  - Gravity "up" → `InverseTransformDirection(-FlightGlobals.getGeeForceAtPosition(port))`, normalised.
- **In the editor:**
  - The proxy root port is placed so that its frame lines up with the editor's (VAB: port
    pointing up; SPH: pointing forward).
  - Part test points are transformed into the same port frame, so the containment check is the
    same code in both scenes.
  - A ground build area therefore appears tilted in the editor if the construction craft sits
    tilted. That is correct: it shows the true "up". Phase 6 can offer to rotate the view so
    gravity points up.

### 4.3 The containment test

- **Test points per part:** the 8 corners of each collider's bounds in the part's local space,
  transformed to the port frame. This is conservative and cheap. A `precise` setting can switch
  to mesh-collider vertices.
- **Orbital mode:** every point must be inside the 3D hull, within a tolerance (default 0.05 m).
- **Ground mode:**
  - project the point onto the ground plane (perpendicular to "up") and require it to be inside
    the 2D hull;
  - its height along "up" must be at least `lowestMarkerHeight − groundTolerance` (default 0.5 m)
    and at most `buildHeight` (10 km).
- The build port itself doesn't have to be inside the hull. The assembled craft does.
- **Overlap warning:** the assembled craft's bounds are also tested against the ghost
  construction craft's part bounds. Overlap is a warning, not a block: you might deliberately
  build around a boom.

## 5. Lifecycle in detail

### 5.1 Entering design mode (flight)

1. **Pre-checks:**
   - Port is free (`ModuleDockingNode` state `Ready`, nothing on its reference node).
   - Not time-warping.
   - Not in the atmosphere under thrust.
   - The vessel situation matches the markers: orbital markers count only in space, ground
     markers only when landed or splashed.
   - The hull is valid (enough non-degenerate markers).
   - If a check fails, a message says why.
2. Build a `ConstructionContext`. Snapshot the vessel's parts as name, variant, local pose and
   model scale (for the ghost; TweakScale's scale can be read from its module node).
3. Write the **proxy craft** to `GameData/Shipyard/PluginData/proxy.craft`. It holds a single
   part: the build port's part with the same name and variant, giving the same node size and
   type, so stock snapping works.
4. `GamePersistence.SaveGame(HighLogic.CurrentGame, "persistent", HighLogic.SaveFolder, OVERWRITE)`.
   Also save a backup named `shipyard-before-design`.
5. `EditorDriver.StartAndLoadVessel(proxyPath, facility)`. The VAB or SPH is chosen per port
   (setting / right-click toggle).

### 5.2 In the editor

- **Root lock:** a Harmony prefix stops the root part being picked up, deleted or re-rooted
  (`EditorLogic` pick/delete paths and the re-root tool). It gets a distinct highlight colour.
- **New** and **Load** are disabled while designing. Loading or merging subassemblies stays on.
- **Launch button:**
  - Listener replaced with *Begin construction*, the same way the stock listener is added:
    `launchBtn.onClick.AddListener(launchVessel)` in `EditorLogic`.
  - The launch-site picker is hidden.
  - The button is disabled, with a tooltip saying why, when parts are outside the area, the
    construction craft lacks the materials, or no engineer is aboard.
- **Exit button:** returns to flight focused on the construction craft (no job), not to the
  Space Center.
- **Cost panel:**
  - materials needed and available;
  - work (engineer-hours) and estimated time at the current crew;
  - total mass and part count.
- **Crew tab:** emptied and locked. Kerbals at KSC can't get on board in orbit; crew walk over
  from the construction craft after completion (it's the same vessel, so transfer works).
- **Begin construction:**
  1. `ship.SaveShip()` → design `ConfigNode`.
  2. Create the job in `ShipyardScenario`.
  3. Save `persistent`.
  4. `FlightDriver.StartAndFocusVessel("persistent", index of the construction vessel by persistentId)`.

### 5.3 The job (any scene)

- **Materials:** reserved, i.e. removed from the construction craft, at Begin, using
  `part.RequestResource` on the loaded vessel. Cancelling refunds `cancelRefund` (default 100%
  minus work done). This avoids editing unloaded vessels' resources in the background.
  *(Decision for you: up front, or gradual while loaded. Up front is simpler and more robust.)*
- **Work:** `work = baseHours + perTonne·dryMass + perPart·partCount` (all in `Shipyard.cfg`).
  - Rate = Σ over engineers aboard of `(1 + experienceLevel) · engineerRate`, with optional small
    contributions from other traits.
  - Rate is recomputed when the vessel is loaded or its crew changes. While unloaded, crew is read
    from the `ProtoVessel`.
  - With 0 engineers the job pauses; it doesn't fail.
- **Minimum skill (optional):** a part with `shipyardMinLevel` (MM-assigned, e.g. reactors,
  large engines) needs at least one engineer of that level.
- **Background:** `progress += rate · (UT − lastUT)`, applied when the scenario loads and every
  few seconds while running, so time warp and being away both work.
- **Fuel and resources in the design:**
  - Tanks spawn **empty** by default (the editor saves them full; the spawn code zeroes them).
    You fill them from the construction craft by transfer.
  - A per-resource whitelist can let some resources spawn full at a material cost (e.g.
    ElectricCharge, free).
- **Completed:** if the construction vessel is loaded, spawn now. Otherwise the job is marked
  *ready* and spawns when the vessel next loads.

### 5.4 Spawning the assembled craft (the riskiest part)

Goal: the assembled craft becomes part of the construction vessel, hanging off the build port,
the same as if the port had been attached in the VAB. That gives the port the stock
`PreAttached` state with its **Decouple node** event (confirmed in `ModuleDockingNode`: the
`st_preattached` state and `Decouple()` → `part.decouple()`).

Steps:

1. Put the construction vessel on rails (`GoOnRails`) so nothing simulates during assembly.
2. Strip the proxy root from the design node. Its child parts' attachment to it becomes their
   attachment to the real port.
3. Load the remaining design as a `ShipConstruct`:
   - `ShipConstruct.LoadShip(ConfigNode)`;
   - re-root it on the part that was attached to the proxy;
   - zero the resources;
   - assign new flight IDs and persistent IDs.
4. Position it by mapping the proxy-relative poses through the real port transform.
5. Create it as a vessel with the internal
   `ShipConstruction.AssembleForLaunch(..., orbit, orbiting, ...)` overload (`internal`, called
   via reflection or a publicised reference). Give it the construction vessel's orbit or landed
   state.
6. Join it to the port with `Part.Couple`, the same merge docking uses: the child part's node is
   linked to the port's reference node. This joins the vessels.
7. Set the port's state to `PreAttached` with `port.fsm.StartFSM(port.st_preattached)`. Both
   members are public, and it's exactly what `ModuleDockingNode`'s own startup routine does when
   it finds something attached to `referenceNode`. If that misbehaves, fall back to saving and
   reloading the vessel, which reaches the same state the stock way.
8. Unpack, and log joint stress for the first seconds.

**Fallback if 5–7 prove too fragile:** spawn the assembled craft as its own vessel positioned
at the port. Then either hold it with a temporary fixed joint, released by a *Release* button,
or (simplest) auto-dock it if its root is a docking port. A proof of concept in M5a decides
between these before any polish.

Ground specifics:

- The assembled craft is held by the port, so it doesn't need to touch the terrain.
- Before unpacking, raycast along "down" from every part. If anything is below the terrain,
  block the spawn with a message. This can happen if the terrain is uneven inside the area.

## 6. Marker parts

- **Shape:** tiny, about 0.1 m, surface-attach only, with a coloured light. Orbital markers are
  cyan, ground markers orange. They can reuse a stock model at first (e.g. a scaled
  `spotLight1`), with a custom model later.
- **Placement:** they can go anywhere on the construction craft, including on booms or trusses,
  to define large areas. In EVA construction they're cargo parts, so they can be added after
  launch.
- **Possible extension (decision for you):** let ground markers be detached and placed on the
  terrain as their own vessels (KSP 1.11+ cargo-part placement) within, say, 200 m. That gives
  large surface sites like EL's stakes, without KIS. v1: markers must be on the construction
  craft, as you described.

## 7. Materials and balance

- Material resource: `materialResource` in `Shipyard.cfg`, defaulting to **MaterialKits** from
  CommunityResourcePack (installed in with-mod). If CRP is missing, Shipyard ships its own
  `ShipyardMaterials` resource. A MM patch can switch the default to `RocketParts` when EL is
  installed.
- `materialsPerTonne` of dry mass (default 1 t of kits per tonne built), plus
  `materialsPerFund` to account for expensive parts (default 0).
- Career: no funds are charged (the materials were already paid for). Optionally a small fund
  fee. Tech locking comes from the editor.
- Facility limits: the VAB/SPH upgrade limits on parts and mass don't apply here, because the
  launch checks are skipped. The build area and materials are the limit. A setting can apply
  them anyway.

## 8. Compatibility and risks

| Risk | Mitigation |
|---|---|
| Spawning a large craft next to a live vessel causes physics explosions | Assemble while packed. The M5a proof of concept tests 5- and 200-part craft, in orbit and landed. |
| Craft with editor-only mod state (TweakScale, B9PartSwitch, TU recolour) | They're stored in the craft node and restored by `LoadShip`, the same path as a normal launch. Test with TweakScale Rescaled in with-mod. |
| Other mods hooking the Launch button (Kerbal Construction Time) | KCT isn't installed. Detect it and warn. Shipyard only replaces listeners while a context is active. |
| Scene round trip loses state | Context is stored in both static memory and the scenario. Save `shipyard-before-design` before going in. Cancel/Exit always returns to the same vessel. |
| KSPCF transpiles `ShipConstruct.SaveShip` / `ConfigNode` | Use the public APIs only, so the transpiled versions behave the same. Test in with-mod, where KSPCF is installed. |
| Memory: the editor plus flight round trip | Same cost as visiting the VAB. Use the existing 7000 MB watchdog unchanged during test runs. |
| Overlaps with the construction craft | Warning in the editor (§4.3). |

## 9. Milestones

Each milestone ends with an in-game check on a launcher instance, using the deploy script
(which never overwrites DLLs while KSP is running) and screenshots of the KSP window only.

| # | Deliverable | Done when |
|---|---|---|
| **M0** | Scaffold: solution, build props, deploy script, empty plugin logging a version line. | `dotnet build` passes. KSP.log shows `[Shipyard] loaded`. |
| **M1** | `Shipyard.Geometry`: quickhull, 2D hull, prism, containment, degeneracy, `JobRules`. | xunit tests pass, including degenerate and near-coplanar marker sets. |
| **M2** | Marker parts and `ModuleShipyardPort` in flight. *Show build area* draws the hull or prism and reports problems. | In-game screenshots of a correct orbital hull and ground prism. |
| **M3** | Editor round trip: proxy root, locked root, Begin/Exit, volume drawn, red out-of-area parts. | Design → editor → Exit/Begin lands back on the same vessel 5/5 times. Out-of-area parts block Begin. |
| **M4** | Jobs: costs, reserve/refund, engineer rate, scenario persistence, background progress, job window. | A job finishes correctly across time warp, vessel switching and save/load. |
| **M5a** | Spawn proof of concept (§5.4), choosing between attach and fallback. | 200-part craft spawns attached in orbit and landed, without explosions. Decouple node releases it. |
| **M5** | Full completion path: empty tanks, ground terrain check, ready-on-load. | End-to-end career test in with-mod. |
| **M6** | Polish: construction-craft ghost in the editor, real marker models, localisation, CRP/EL resource patches, settings UI, CKAN metadata. | Playtest feedback addressed. |
| **M7** | *(optional)* In-flight ghost editor (approach B) as a second way to make designs. | Separate go/no-go after M6. |

M0–M3 are the critical path. M5a is the biggest technical unknown, so it can be pulled forward
and done right after M1 if you'd rather remove that risk first.

## 10. Decisions for you

1. **Editing:** start with the VAB/SPH round trip (A), with in-flight editing (B) maybe later?
   *Recommended: yes.*
2. **Materials:** default to CRP `MaterialKits`? Is producing them in place (ISRU) in scope, or
   left to other mods?
3. **Material charging:** all at Begin (recommended) or gradually as work is done?
4. **Finished craft:** attached to the port and released with *Decouple node* (recommended), or
   spawned free-floating?
5. **Ground markers:** only on the construction craft (as described), or also placeable on the
   terrain (§6)?
6. **Name.**
