# Changelog

## Unreleased

- The construction marker (*Construction Flag*, or a pad or dock with its own build area) now has *Show build area* /
  *Hide build area* in its part menu, in flight and in the VAB/SPH: it draws the site's build area and lights its markers.
- Removed the in-flight design view (the editor hosted in flight on a build port) and everything that only served it:
  building and refitting on docking ports, the docking port's part-menu entries (*Show/Hide build area*, build direction,
  VAB/SPH style, *Cancel construction*), placing finished port jobs, the cargo-part ledger and the asteroid refit display.
  Build and refit at craft sites. Port jobs in an existing save are dropped on load.
- Removed the `HOSTED_EDITOR` block from `KSPShipyard.cfg` and the localisation strings nothing uses any more.

## 0.2.14

- Added `immersiveEditorMode` setting to `KSPSHIPYARD_SETTINGS` in `GameData/KSPShipyard/KSPShipyard.cfg` (#5):
  - `AlwaysOn` (default): always uses the immersive world scene in the VAB/SPH.
  - `AlwaysOff`: always uses the stock VAB/SPH building scene.
  - `OrbitalOnly`: uses the immersive world scene only at orbital construction sites, and the stock VAB/SPH building at KSC and ground sites.
- Fixed repository URLs in `KSPShipyard.version` and `KSPShipyard.netkan` for AVC / CKAN indexing.

## 0.2.13

- Fixed doubled offset/rotation gizmos in the immersive VAB/SPH (#9): flight's EVA-construction `markerCam` is disabled
  while the immersive editor is active and restored on exit.
- Fixed hosted editor Action Groups breaking vanilla app windows (#8): `EditorActionGroups` now runs in `EditorScope`,
  flight's `EditorActionGroups.Instance` singleton is preserved and restored on close, and closing the hosted editor
  while the Action Groups panel is open deactivates it and clears `EditorActionGroups_CameraLock` (`ControlTypes.GUI`).
- Fixed Ferram Aerospace Research (`FAR`) log spam and NREs in the hosted editor (#8): FAR's `GeometryPartModule`
  mesh-rebuild methods now run inside `EditorScope` so voxelization completes cleanly instead of repeating every tick.
- Fixed Kerbal Konstructs bases outside KSC not loading in the immersive VAB/SPH (#7): `StaticDatabase.OnBodyChanged`
  and `StaticDatabase.UpdateCache` are updated for the active site whenever the immersive editor opens or switches sites.
- Fixed Hangar Extender camera bounds being overwritten at stock VAB/SPH (#5): `EditorStockFloor.RestoreCameraLimits`
  only enforces build-area limits when a craft site overrides the stock bounds.
- Removed leftover 30-second periodic UT debug logging in the immersive editor (#6).

## 0.2.12

- Fixed blown-out brightness on reflective terrain (such as Minmus's Parallax flats) in the immersive VAB/SPH: the
  editor's Deferred and Textures Unlimited reflection probes are re-rendered against the site's live world in world
  space instead of keeping the VAB skybox from scene load.
- Fixed dark parts on craft at off-Kerbin sites (e.g. Minmus): Deferred's `internalSpaceToWorld` matrix now rotates
  editor-space normals into the site's world frame during the editor camera's render, so parts sample the right faces
  of the world reflection probe.
- Fixed dark part-list icons in the editor menu at off-Kerbin sites and at night: the UI cameras keep the stock
  editor ambient lighting and skybox while drawing part thumbnails.

## 0.2.11

- Terrain at craft sites on other bodies (e.g. Minmus) is sharp in the VAB/SPH: the editor resets the terrain shader
  offset after moving the world to the site, which had left Parallax terrain blocky.
- With Parallax installed, the editor at a site keeps Parallax on the site's body, so its terrain textures and scatters
  load for that body instead of Kerbin.

## 0.2.10

- Refits of craft with TweakScale or B9PartSwitch/variant parts keep every part where it is on the vessel (attached
  parts were shifted by the modules re-applying their node offsets in the editor).
- The editor keeps starting when another mod's part icon throws (seen with VABOrganizer), so refits open reliably.
- Parts of the site's own vessel no longer show in the editor's staging list.
- The stock Delta-V tools start on the site's body and situation (vacuum in orbit or on airless bodies) instead of
  Kerbin sea level.
- The scaffold is solid and lit by the scene, sorts correctly with the station, and comes down pillar by pillar:
  each top steps down one cell, a bottom becomes a top-bottom, which then disappears.
- A newly built craft at an orbital site no longer drifts away from its scaffold.

Known issues:
- The scaffold's colours read darker than intended in orbit lighting.
- A craft file saved from a refit in 0.2.9 or earlier keeps the shifted part positions; refit again and re-save.

## 0.2.9

- At a craft site the editor's bounds and camera fit the site's real build area, and the site's origin sits at the
  centre of the build area. The WASD editor camera works there too.
- Craft loaded at a craft site are centred in the build area.
- The construction scaffold is built from proper pillar pieces (`GameData/KSPShipyard/Scaffold`) instead of the old
  lattice, and lines up exactly with the finished craft.
- The scaffold is taken down along the site's up direction, also in orbit.
- Launch clamps are left out of the scaffold at sites off the ground.
- The Shipyard window reads the site's engineer count from the save.

Known issue: at an orbital site a newly built craft can drift about 0.5 m from its scaffold after it appears.

## 0.2.8

- *Revert to Launch* and *Revert to VAB/SPH* work after launching at a craft site.
- *Edit Here* followed by *Exit* returns to the same vessel and camera view.
- The construction scaffold fits the craft exactly and no longer clips into the site.
- Thin parts such as radiator fins no longer get scaffolding. The threshold is the new `scaffoldFillPercent` setting in
  `KSPShipyard.cfg` (default 25).

## 0.2.7

- At a craft site the editor shows a Shipyard window with the craft's cost, the work it needs, the site's engineers,
  the estimated build time and anything that blocks the launch. It is hidden at stock launch sites.
- Launching at a craft site needs an engineer at the site.
- The site vessel no longer disappears from the editor when you load a craft or start a new one.

## 0.2.6

- Launching at a craft site now takes construction time: the site's engineers build the craft over game time inside a
  scaffold, the craft appears when the work is done, and the scaffold is then taken down from the top.
- Refits at a craft site take time only for the added or changed parts. The original vessel is away while it is rebuilt
  and comes back unchanged if the job is cancelled.
- Stock launch sites (launch pad, runway and the others) still launch straight away.
- Building onto a docking port (*Design craft here* on a build port) is no longer offered; build at a craft site instead.
- The editor's launch-site list is bigger, and each entry shows the site and the location below it.

## 0.2.5

- New *Nearby craft* tab in the editor's Subassemblies group. It lists craft within refit range of the launch site and
  brings one in as an attachable assembly, with its crew and resources kept. You pay only the cost difference; the
  original craft is consumed on launch and restored if the launch is aborted.

## 0.2.4

- Craft-site vessels shown in the immersive editor now load like real craft: TweakScale sizes, part variants and
  B9PartSwitch subtypes render as in flight.

## 0.2.3

- Launch site markers (Construction Flags and pads or docks with their own build area) get an *Edit Here* button in
  their part menu that opens their editor directly at that site.
- New *Launch site: Enabled/Disabled* toggle in the same menu. Disabled sites leave the editor's launch-site list and
  are not offered by REFIT VESSEL.

## 0.2.2

- Fairings now fade under the pointer and can be shaped in the immersive VAB/SPH.
- New debug cheat "No building requirements" (Alt+F12 -> Cheats): craft-site launches and shipyard jobs take no
  resources and skip the engineer, material and cargo checks. Build-area validity and stock launch pad funds still
  apply.
- The craft-site launch message now says when nothing was taken.

## 0.2.1

- REFIT VESSEL in the flight altimeter menu: the active vessel can be refitted at the nearest stock launch site or craft
  site, orbital docks included, within `nearestPadRange` (default 2000 m, in `KSPShipyard.cfg`). The vessel moves only
  when the refit is launched; backing out of the editor leaves it as it was.
- Refit from the "launch site not clear" dialog, both on launch and when switching the editor to an occupied site, now
  follows the same rules.
- Refits at craft sites cost only the resource difference: removed parts are refunded into the site vessel, and the
  crew stays aboard.
- Refitted craft are set down by their colliders, so they stand on the site instead of sinking or floating.
- Crew mass is no longer charged in construction costs.

## 0.2.0

- Immersive VAB/SPH, always on: the stock editor shows the live world at the
  selected launch site (terrain, KSC buildings, the pad or runway, sky, sun and visual mods such as Scatterer, EVE and
  Parallax) instead of the VAB/SPH building. Parts are lit by the Sun like the scenery. The stock launch-site picker
  and the VAB/SPH switch move the world to the new site; New, Load, Save and Exit work as stock.
- Construction flags and craft launch sites: a new *Construction Flag* part (a placeholder model) and every part with a
  built-in build area (Sterling, Keridian Dynamics and Spacedocks Redeployed pads and docks) can be a launch site. Pick
  *Editor: VAB / SPH* in its part menu; in SPH mode an arrow shows forward. A site whose build area was valid the last
  time its vessel was loaded appears in the editor's launch-site list, and the editor floor stands on it.
- Launching from a craft site: the launch costs the craft's resources, taken from the site vessel (refused with a
  message if it is short), and the craft is crewed from the kerbals at the site. Ground craft are set down on the site
  as stock does; at orbital sites launch clamps are left off and cost nothing.
- Fixed the Crater mobile launch pad ending up beside or below its deck: it is set down once the terrain is under its
  legs.
- Game time is held while the immersive editor is open.
- The stock editor camera limits are kept, also with WASD Editor Camera (Continued) toggled.
- Refit from an occupied launch site: the stock "launch site not clear" dialog has a *Refit* button that brings the
  vessel on the site into the editor (refit rules as for docked ships); launching replaces that vessel. The dialog also
  appears when you switch the editor to an occupied site.

## 0.1.30

- Flood marker: the space may now be up to 250 m across (`floodMaxSize`, was 40 m). This is the user's decision and
  overrides the plan's limit. The fill starts with the fine 0.2 m voxels and switches to coarser voxels only when the
  space is bigger (about 0.63 m at 250 m), so the grid stays under its memory cap. The cube never shrinks below
  `floodMaxSize` without saying so.
- A closed space that is larger than the limit now says "larger than the flood limit (N m)" instead of "leaks out at the
  red ball", and shows no red ball. Real leaks keep the leak message and the red ball.
- Flood marker: when the voxels have to round, the space comes out a little too big rather than too small. Voxels of a
  wall that touch the filled space count as space, so a build port at the edge of a large (coarse-voxel) space opens
  into it, and parts may sit right against the walls.
- Fixed Scan Volume leaking into a Volumetric Asteroids rock: the rock's colliders are built across the whole flood cube
  before the scan. This work is spread over many frames, so the game no longer freezes while a large rock is scanned.

## 0.1.29

- Refit (GitHub issue #4): a ship docked to a build port, built by KSPShipyard or not, can be changed and rebuilt.
  *Refit docked ship* in the port's part menu opens the design view with the ship loaded as the design. Its crew moves
  to free seats on the construction craft first (the refit is refused with a message if there aren't enough seats).
- A refit costs the difference: added parts are charged as in a new job, removed parts and emptied tanks are refunded
  into the construction craft, and kept parts keep their contents. If the refund doesn't fit, a dialog lists what would
  be lost before Begin (*Keep designing* or *Begin and lose the excess*).
- At Begin the ship leaves the port and is stored in the job; when the job completes, the refitted ship appears on the
  port. *Cancel construction* puts the original ship back as it was (its crew returns to their seats) and refunds the
  charge; what the refit returned at Begin is taken back.
- Exit leaves the ship and its crew as they were.
- A docked ship that sticks out of the build area can still be refitted. Its parts outside the area are frozen, and so
  are the parts that hold them to the port and the parts attached directly to them. Frozen parts are tinted blue in the
  design view. They can't be picked up, moved, removed or changed, they cost nothing and are not refunded, and they come
  back exactly as they were. New parts may attach to them if they are inside the area.
- A refitted ship can hold a grappled asteroid or comet, stock or Volumetric Asteroids (dug tunnels included). The rock
  is frozen: it shows in the design view as it is, and new parts can be built onto it inside the build area. The editor
  camera is framed on the build area, and parts placed on a rock don't snap to its bounds or to angle steps.
- Fixed crew portraits missing after leaving a refit with Exit, and the rock disappearing on undo/redo.
- Fixed parts attached to a rock (such as an SSPX greenhouse) becoming unclickable in the design view.
- A Flood marker's *Scan Volume* no longer treats ships docked to the craft's build ports as walls, so a docked ship can
  be refitted inside a Flood area (scan again after docking if the area was scanned with the ship aboard).
- Fixed a build port that could no longer dock after a construction job finished (its docking type was lost).

## 0.1.28

- Ablator is no longer taken from the construction craft: each unit costs one unit of Ore instead, like solid fuel (2 units). The example patches for other materials pay for it with theirs.

## 0.1.27

- Fixed a mod's flight toolbar button showing next to its editor one in the design view (two Kerbal Engineer buttons) with Janitor's Closet installed.
- Toolbar buttons of addons that run in every scene (Click Through Blocker) stay in the design view.

## 0.1.26

- Fixed parts being trashed at once when clicked in the part list, in the design view and afterwards in the VAB/SPH, with Janitor's Closet installed. Mod addons that KSP starts only once per game run were started again each time the design view opened.

## 0.1.25

- Keridian Dynamics (KDVA): the KD-Keronica marks out a ground build area over its 2.5 m top, wide enough for 2.5 m parts.

## 0.1.24

- Keridian Dynamics (KDVA): the KD-Pad marks out a ground build area over its surface, and the KD-OrbitalHangar an orbital
  one between its arms, with no marker lamps needed.
- Spacedocks Redeployed: all nine docks mark out an orbital build area inside their rings or arms. The MicroDock, NanoDock and
  MiniDock do so once erected.
- The built-in areas of pads and docks no longer show a ball at every corner; only lamps do.
- Fixed wrong orbital build areas when many markers lie in one plane.

## 0.1.23

- Sterling Systems' Rocket Pad 25m and Construction Field now mark out a ground build area over their surface, with no
  marker lamps needed. The field follows its size setting. They count on the construction craft, or on any landed craft
  within 250 m of it. Their **Marker type** setting turns this off (None).
- Work lamps left at None no longer count as ignored ground markers in messages.

## 0.1.22

- Fixed the frame rate dropping to about 5-10 FPS in the design view when Hangar Extender is installed. It searched the whole
  scene every frame for a VAB/SPH building, which the design view doesn't have. It now stays off there.

## 0.1.21

- Construction costs can be configured per part: a Module Manager patch adds a `KSPSHIPYARD_COST` node to any part, with
  resources per tonne, per m3, per m2 or per part, extra work hours, and ingredient parts taken from the construction
  craft's cargo containers. It can add to the normal cost or replace it. The Shipyard panel shows what is needed, and
  cancelling returns the parts too. Example: `Patches/Examples/PartCosts.cfg.example`. Without such patches nothing changes.

## 0.1.20

- Who can build now depends on a kerbal's skills, not on the profession's name. Any profession with ConstructionSkill,
  ELConstructionSkill, RepairSkill or ConverterSkill counts (the stock Engineer, MKS Mechanics and Technicians, ...).
  The list is `BUILDER_SKILLS` in `KSPShipyard.cfg`.
- Fixed no kerbal counting as an engineer when the game isn't in English: the check compared the profession's translated title.
- The last texts that could not be translated (a new design's name and description, material setting errors) now can be. The README explains how to
  contribute a translation. The Shipyard panel says "Begin" instead of "Launch".

## 0.1.19

- Fixed the design view failing to open on KSP Retooled (1.13.0-rc31, Unity 6.7) with "RenderSettings.customReflection
  is currently not referencing a cubemap". The reflection texture is now read and restored through the newer engine's
  property when it exists.

## 0.1.18

- The stock Crew tab now works in the design view, to move crew from the construction craft into the craft being built.
  Its list of available kerbals shows only the kerbals aboard the construction craft, not the KSC roster. The editor no
  longer fills seats on its own, and the Astronaut Complex button does nothing there.
- The seats you choose are kept with the design: through a reopen (the VAB/SPH switch, or a save loaded while the design
  view was open) and in the construction job. Nothing moves while you design or while the job runs. The kerbals stay on
  the construction craft and can be used as normal.
- When the craft spawns, each seated kerbal moves from their part on the construction craft into their seat on the new
  craft, the same way a stock crew transfer works (portraits and the vessel's crew list are updated). If a kerbal is no
  longer aboard by then (on EVA, transferred away or dead), their seat stays empty and a message says so.
- Test (BF18): real clicks on the Crew tab and a kerbal's button. Checks that only the yard's kerbals are listed and the
  seat is kept through a reopen. Then Begin and the spawn: the kerbal is in the new pod and gone from the yard's pod. A
  seated kerbal who goes on EVA before the spawn leaves the seat empty, with a message.

## 0.1.17

- The loading screen shown while the design view opens and closes is now drawn over everything. Its camera now renders
  into a texture that is drawn in front of all UI, so mod windows and overlay canvases no longer show on top of it.

## 0.1.16

- Merge in the design view (the Load dialog's Merge) now holds the merged craft at the cursor, as in the stock VAB.
  The editor's drag plane (where a held part follows the cursor) was worked out in the flight world's coordinates, where
  up isn't +Y and y = 0 is wherever the floating origin happens to be: a merged craft stayed where its craft file put it
  or wherever that plane fell, often off screen. The plane is now found in editor space around the port.
- The camera no longer jumps on a merge or load: VABCamera/SPHCamera set their height to the ship's centre in world
  coordinates (the VAB's own in the stock editor); while hosted the centre is taken in editor space, so the camera
  stays on the design as in the VAB instead of being thrown to a height from the flight world.
- Test (BF17): real clicks on Load, the craft and Merge, three merges (2- and 30-part craft) on the pad and in orbit; the camera must stay by the port and the held craft at the cursor.

## 0.1.15

- Mods' editor toolbar buttons and windows in the onsite design view: addons KSP starts anew in both flight and the
  editor (KSPAddon FlightAndEditor / FlightEditorAndKSC, e.g. SystemHeat's heat management, Dynamic Battery Storage's
  systems monitor, Far Future Technologies' antimatter manager) now get an editor instance as on a real scene change;
  their flight instance pauses meanwhile and gets its singletons back on close. Before, only the flight instance ran and
  its button was parked, so these buttons were missing from the design view.
- The app launcher is unready while the editor's addons start (as between scenes), so addons add their button once, on
  the launcher's ready event.
- The flight build area is hidden while the design view is open (only the design view's own is drawn) and shown again
  on Exit.
- Build areas with many faces fill every face turned to the camera: the visible-face set was compared by a hash that
  collided from 31 triangles on, leaving a stale set drawn.
- Test (BF16): toolbars and launcher of the design view against a real stock VAB with the same craft, every launcher
  button opened with real clicks in both; the flight area hidden and restored; fill of a 44- and 76-triangle area in
  120 views. M4a no longer counts two different mods' unnamed buttons as one app, nor NFLV's missing category icons
  (logged by the stock VAB too). M8's greyed-part check picks a stock part (a Kerbalism container wasn't in the list).
  shipyard-dev now has SystemHeat (a FlightAndEditor addon with an editor toolbar button).

## 0.1.14

- Opening and closing the onsite design view now shows KSP's own loading screen (the one shown between scenes) over
  the moment the game hitches, without changing scene: it comes up before the editor scene loads (or unloads), and
  goes once frames are back to normal, at most 1.5 s later.
- Test (BF15): three open and close cycles with real clicks; every frame over 100 ms must be under the loading screen,
  and flight (camera, UI, input) must be back as before.

## 0.1.13

- A planted work lamp's **Marker type** setting now shows and can be changed with the yard (or any other craft) as the
  active vessel. The field showed only within 2 m of the active vessel (KSP's default unfocused range; now 200 m), and
  KSP ignores part-menu taps while the active vessel can't be controlled (e.g. the yard's only kerbal is out setting
  lamps); the Marker type arrows on a lamp of another vessel now still work then (not while paused).
- Test (BF14 EVA): the kerbal is set down on the pad surface 9 m beside the yard (1 m out from the old 8 m spot) and
  must stand upright before placing; a kerbal lying ragdolled gets up from a real movement key tap, as stock requires.

## 0.1.12

- A work lamp placed by a kerbal on EVA now shows the **Marker type** setting in its part menu (with the kerbal as the
  active vessel). A placed lamp is
  its own vessel and is never the active one, and the setting was not marked to show on unfocused vessels.

## 0.1.11

- The markers are now the stock EVA work lamps (`groundLight1` *Work Lamp - Small*, `groundLight2` *Work Lamp -
  Stand*), patched by ModuleManager with a **Marker type** setting in the part menu: None (default, a normal lamp),
  Ground, Orbital or Flood. Flood keeps **Scan Volume**. The lamps can now also be surface-attached to a craft.
- The *Build Marker* part, its copied Work Lamp model and textures, and the legs / lamp-head-only variant set are
  gone. The marker type no longer recolours the light: the lamp's own colour picker is the player's.
- Old craft and saves keep loading: `KSPShipyard_Marker`, `KSPShipyard_GroundMarker` and `KSPShipyard_OrbitalMarker`
  are hidden copies of the (stock or ReStock) stand lamp, keeping their saved type and marking as before.
- B9PartSwitch is no longer required (still supported).

## 0.1.10

- Flood marker: new part-menu button **Scan Volume** (flight and VAB/SPH). It fills the marker's space once and stores
  the result on the marker, in the marker part's frame, saved with the craft or vessel. Nothing is swept automatically
  any more: *Show build area*, the editor preview, the design view's out-of-area check and Begin all use the stored
  volume until the next scan. A Flood marker never scanned blocks construction with its reason; a scan that leaked
  blocks and shows the leak as before.
- Flood marker: the fill starts out along the marker's mounting axis just beyond the lamp head (clear of its own
  colliders and the surface it is mounted on), not at its base, so a marker on a cargo bay's inside wall fills the bay.
  Verified in game with real input (BF13: wall-mounted marker in a closed 2.5 m service bay, scan valid, doors opened
  leave the area unchanged, rescan shows the leak).

## 0.1.9

- Fixed: a craft with engine plates (the reporter's Elektron, NFLV Rutherfords on a ReStock engine plate) jerked the base
  and broke it apart when it was placed. When the new parts start, B9PartSwitch has their drag cubes rendered again, and
  both stock and KSPCF render them on a temporary copy of the live part at the world origin that still has the part's
  rigidbody and its locked joint to the real parent; a physics step while the copy existed pulled the engine plates to
  the world origin. During a spawn these copies now lose their joints before every physics step, and the craft is joined
  and unpacked only after the drag cubes are done. Verified on the reporter's 325-part Minmus base (BF10): part drift
  11.9 m -> 0.004 m, base root moved 36 m / 97 deg -> 0.002 m / 0 deg, no parts lost (before: the base broke up).

## 0.1.8

- *Show build area* (in flight and in the stock VAB/SPH preview) also draws a white arrow from the build port pointing
  the design view's up for the port's current *Build direction*; it turns when the setting is toggled.
- Fixed: a landed craft on wheels bounced around after the design view closed (Exit or Begin). The world
  freeze held only the vessel's root part: in flight each physical part is its own root object, so the other parts'
  modules kept running with physics off, and the wheels' suspension and tire forces piled up and were applied all at
  once in the first physics step after the freeze. Every part of every loaded vessel is now held.
  Verified on the reporter's 6-wheel Rover on the runway, brakes on: after Exit and after Begin all 6 wheels stay
  grounded, it stays Landed and spin stays 0.003 rad/s, the same as before opening (before the fix, after Exit: 0-2 of 6
  wheels grounded, Landed flipping, 1.65 rad/s).
- Test tooling: BF12 suite (`devdriver/Bugfix12.cs`, flag file `shipyard-dev-bf12`). Exit and Begin are real clicks; the port's part-menu entries are called directly there because
  the Rover's lab is in front of the port.

## 0.1.7

- New marker type **Flood** (a third value of the Build Marker's *Marker type*, green light). Placed inside an enclosed
  space on the construction craft (a cargo bay with its doors shut, a fairing, a box built from parts) that the build
  port opens into, the whole space is the build area, landed or in orbit, without wrapping it in markers. The space is
  filled on a voxel grid from the craft's own colliders, only when the craft changes and on a worker thread. If it
  leaks (an opening, or larger than `floodMaxSize`), the area is not valid: the way out is drawn red with a red ball at
  the opening and the reason blocks construction. Shown by *Show build area* in flight and in the stock VAB/SPH, and
  used by the design view's red out-of-area check. Settings: `floodMaxSize`, `floodVoxelSize`, `floodGapClose`,
  `floodTolerance`.
  In the VAB/SPH the editor turns parts' solid colliders into triggers; the fill reads the part prefab to tell real
  triggers (airlocks, ladders) from walls, so a closed bay reads the same in the editor as in flight.
- New build port option **Build direction: along the port / sideways (90°)**, saved per port next to *Design view:
  VAB/SPH style*. Sideways turns the design view's frame 90° so the port's axis lies horizontal: parts from the list,
  WASDQE, the gizmos, symmetry and the camera follow it, and the finished craft is placed exactly as designed.
- Test tooling: BF11 suite (`devdriver/Bugfix11.cs`).

## 0.1.6

- The build port's copy in the design view takes parts only on its docking node: its other nodes are gone and surface
  attach is off, so nothing can be placed below or beside the port (parts dropped there snap to the docking node).
- A job that completes just after a time warp ends now also waits until the construction craft has been off rails at
  1x for 2 seconds before its craft is placed (0.1.5 only waited when it completed during warp).
- Placing a craft: every collider of the new parts that overlaps a part of the construction vessel is set to ignore it
  (as stock does for parts of one vessel) before the unpack and for the first seconds after it; a landed construction
  vessel is put back exactly where it stood if it moved while on rails. Closing the design view refreshes the vessel's
  collision ignores after re-enabling its colliders.
- Known issue (open, see `docs/investigation.md`): on some bases a placed craft with engine plates (ReStock plates
  holding NFLV engines, KSPCF installed) is jerked in the first physics step after it is placed and can twist the
  base. Reproduced with the reporter's save; the lead is a drag-cube render clone of the engines that keeps a locked
  joint to the plate. Save before completing such a job.
- Test tooling: BF10 suite (`devdriver/Bugfix10.cs`) reproduces a spawn on a copy of a real save and checks the
  proxy's nodes with real drags.

## 0.1.5

- The flight UI takes clicks again after the design view closes (Exit or Begin): action group toggles, time warp and
  the other flight buttons stayed disabled for the rest of the session, because UGUI kept the cached "not
  interactable" state of the CanvasGroup the design view had used to hide them.
- Intake resources are not construction materials: any resource a part's `ModuleResourceIntake` collects (stock
  `IntakeAir`, CRP's `IntakeAtm`, ...) is left out of the cost, the missing-material checks, charging and refunds.
  Setting: `ignoreIntakeResources` in `KSPShipyard.cfg`. A resource named by a `MATERIAL` node is never ignored.
- A job that completes during time warp no longer spawns its craft in the same frame: the craft is placed once the
  construction craft has been off rails at 1x for 2 seconds, so it is not kicked (and blown apart) by the unpack
  after on-rails warp.
- Performance with large designs and bases: the design check runs on change (otherwise once a second) with a
  bounding-sphere broad phase and no per-check allocations, highlights change only when needed, the flight-UI and
  icon-lighting scans no longer search every object every second, and the editor's pause flag is set without
  reflection. A 200-part design runs as smoothly as flight.
- Test tooling: BF9 suite (real clicks on the flight UI action-group toggles after Exit, Begin and a spawn, intake costs,
  200-part frame times, spawns after high warp landed and in orbit). BF3's loose-part re-pick clicks a point on the
  part's own collider (a ring part's centre is empty).

## 0.1.4

- The re-root tool works on a detached or held subassembly in the design view (a merged craft or subassembly not yet
  placed), as in stock. Only the attached design keeps the build port as its root.
- Load with nothing on the build port (the port alone counts as empty) opens the craft browser straight away, without
  the unsaved-changes prompt.
- New: in the stock VAB/SPH, the docking port's *Show build area* previews the build area its craft's markers make, as
  it would look in flight (orbital hull from the orbital markers, ground prism from the ground markers). Outline only.
- Hidden resources (`isVisible = false`, such as Kerbalism's process pseudo-resources `_FuelCell`, `_Scrubber`, ...)
  are not construction materials: they are left out of the cost, the missing-material checks, charging and refunds,
  so parts with Kerbalism processes (fuel cells and others) can be built. Settings: `ignoreHiddenResources` and
  `IGNORE_RESOURCE { name = ... }` in `KSPShipyard.cfg`.
- Other mods show their editor forms in the design view: every editor addon (`KSPAddon` `EditorAny`) starts with it
  and runs in the editor context, IMGUI windows included (Kerbal Engineer's build window and launcher button); mod
  scenario modules that also run in the editor run their UI in the editor context (Kerbalism's planner and its
  process configuration window); a mod whose editor addons run has its flight-only addons paused (Kerbal Engineer's
  flight core). Editor addons that change rendering stay off (`HOSTED_EDITOR` `skipAddon` in `KSPShipyard.cfg`).
- Test tooling: the launch and watchdog scripts only ever close the `shipyard-dev` instance's KSP.

## 0.1.3

- Offset and rotate gizmos sit on the same point of the part as in the stock VAB and stay on it while the camera orbits and zooms:
  - the editor's gizmo camera kept the VAB's off-centre projection (the view centre shifted right of the parts list), so every gizmo was drawn to the right of its part; it now uses the world camera's projection, pose and field of view, synced after every Update;
  - the gizmos' own Update (EVA construction's, which runs whenever the loaded scene is flight) moved the rotate gizmo from the attach node to the part's origin and re-turned both gizmos every frame; it is skipped while the editor is hosted, as it does nothing in the VAB.

## 0.1.2

- Design parts no longer show Waterfall plumes (for example the Near Future Launch Vehicles Orca): part modules' `Start` now runs in the editor context like their other Unity messages, so Waterfall (and any effect mod keyed on the scene) behaves as in the stock VAB.
- Flight-scene IMGUI (Kerbal Engineer's flight windows and any other flight addon's `OnGUI`) is not drawn while the editor is hosted, and comes back when it closes.
- Offset and rotate gizmos in Absolute mode follow the port frame (the same axes as the camera and WASDQE); Local mode still follows the part.

## 0.1.1

- One *Build Marker* part replaces the two marker parts. It is a copy of the stock Work Lamp (Stand) model
  and textures inside the mod, so nothing depends on Squad's files: with ReStock (which removes the stock
  models the old markers were built from) the old markers failed to compile and did not appear.
- Variant set A (Ground or Orbital) sets the marker type and the light colour (orange or cyan); variant set
  B (With legs and post, or Without: lamp head only) toggles the stand. Both use B9PartSwitch (two modules,
  different moduleIDs), which is now a required dependency.
- `KSPShipyard_GroundMarker` and `KSPShipyard_OrbitalMarker` stay as hidden parts fixed to their type, so
  saved craft and vessels still load.
- A unit test fails if a part config references a model or texture outside GameData/KSPShipyard.

## 0.1.0

First feature-complete version (milestones M0 to M8 of docs/PLAN.md).

- Orbital and ground build markers; the build area is their convex hull (orbit) or a prism over their
  2D hull (landed). Ground markers can be carried on EVA and planted in the ground.
- *Design craft here* on any free docking port opens KSP's own VAB/SPH editor in place in the frozen
  flight scene, rooted on the real port, with the area check (red parts), a Shipyard app with the cost,
  work and time, and Begin construction / Exit.
- Jobs: charged at Begin (Ore per tonne of dry mass by default, plus every contained resource; SolidFuel
  paid with Ore), built by the engineers aboard over game time, shown in the port's part menu,
  cancellable with a full refund.
- Completion: the craft appears attached to the port (on load if the construction craft was unloaded),
  held if it would start below the terrain; the port's stock Undock releases it with the design's name.
- Career: only researched parts in the design view's part list, unpurchased parts greyed as in the
  stock editor.
- M8 polish: marker models composited from stock meshes (surveyor stake and hull beacon), every
  player-facing string localised (Localization/en-us.cfg), example ModuleManager patches for other
  materials (CRP MaterialKits, EL RocketParts; inactive until renamed), KSP-AVC version file and CKAN
  metadata, released-name entries pruned for destroyed craft, the ground check ignores buildings.
