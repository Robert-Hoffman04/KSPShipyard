# KSPShipyard

A KSP 1.12 mod for building craft from other craft. A *construction craft* with an empty
docking port, resources and engineers builds an *assembled craft* onto that port, inside a
build area defined by orbital or ground marker parts.

You design it with KSP's own VAB/SPH editor, hosted in place in the frozen flight scene: you
build onto the real docking port in the live world (the VAB/SPH building is never loaded). It costs Ore by default
(configurable) plus every resource the design contains, and takes engineer time to build.
Cancelling refunds everything in full (if storage is too full, it warns you what would be lost first).

Status: in development. M6 is done: a finished job spawns the craft attached node to node to the build port in the stock PreAttached state (landed and in orbit, 200 parts, no kick), it stays attached through save/load, and the port's stock Undock entry releases it cleanly. M5 is done: jobs are charged at Begin and progress with the engineers aboard over game time (time warp, unloaded, other scenes), survive save/load, show as status lines in the port's part menu (progress, time left, charged), block the port from docking, and cancel with a full refund (with a confirmation when storage is too full); the design view's information is a Shipyard app in KSP's launcher with a stock checkbox to show or hide the build volume, opening and closing with the other launcher apps like stock. Verified in game: full M4a/M4b/M4c/M5/M6 run, 423 checks, 0 failed. Bug-fix pass after M6: no flight panels (the port's Show build area only draws the outline), the editor opens from the flight camera's view with its UI swapped in without blank frames, part-list icons pick parts on real clicks, and flight parts open no part menus in the design view. Bug-fix pass 3: the cargo panel is closed from the first frame, parts from the list and WASDQE rotate relative to the port as in the VAB, part icons are lit like stock, dropped loose parts can be picked up again, and SolidFuel costs 2× its units in Ore (configurable `SUBSTITUTE` nodes). Verified in game: full run, 460 checks, 0 failed. Bug-fix pass 4: closing the design view leaves no trace in the stock editor or the flight reverts (Space Center → VAB/SPH, Revert to Launch and Revert to VAB/SPH bring back the player's own craft), the stock Save button writes only the design (the port proxy dropped, the first part on the port as root), hovered design parts highlight green like stock, and a disabled Begin button holds still under the cursor. Verified in game: full run, 469 checks, 0 failed. Bug-fix pass 5: the editor runs on normal time while the flight world is held still (part animations, gizmos, staging, Escape menu as in the VAB), and the design view renders the world exactly as flight does (volumetric clouds, scattering, reflections; pixel-checked against flight from the same pose). Verified in game: full run, 487 checks, 0 failed. M7 is done: a job that finishes while the construction craft is unloaded is placed on the port the next time it loads (landed and in orbit), a design that would start below the ground is held with a message (the job stays complete), the port can't dock during the job, the released craft takes the design's name and a type from its own parts, and in career games the design view's part list shows only researched parts as the stock editor does (jobs cost resources, never funds). Verified in game, including a new career game end to end with real input: full run, 533 checks, 0 failed. M8 is done: marker models built from stock meshes, every player-facing string localised, example ModuleManager patches for other materials, CKAN/KSP-AVC metadata and a release packaging script, released-name entries pruned for destroyed craft, the ground check counts only the terrain (not buildings), and a career part-list sweep across all categories with greyed unpurchased parts. Verified in game: full run, 559 checks, 0 failed (runs/20261125-063937). All milestones of the plan are complete. 0.1.4 (bug-fix pass 8): re-rooting a held or detached subassembly in the design view works as in stock (the attached design keeps the port as its root), Load on an empty port opens the craft browser without the unsaved-changes prompt, the port's *Show build area* previews the area in the stock VAB/SPH, hidden resources such as Kerbalism's process pseudo-resources are not charged, and other mods show their editor forms in the design view (Kerbal Engineer's build window and button, Kerbalism's planner and process configuration). Verified in game with real input (BF8 suite). 0.1.5 (bug-fix pass 9): the flight UI takes clicks again after the design view closes, intake resources (IntakeAir, IntakeAtm) are not charged as materials, a job that completes during time warp is placed only after warp ends and the construction craft has settled at 1x (no velocity kick), and large designs and bases no longer slow the design view down (200 design parts run as smoothly as flight). Verified in game with real input (BF9 and BF3 suites, runs/20261125-174704). 0.1.6 (bug-fix pass 10): the build port copy in the design view takes parts only on its docking node (verified with real drags on the reporter's save), a job completing right after a warp waits for the craft to settle, and placed parts ignore collisions with the construction vessel they overlap. 0.1.7: the Flood marker (an enclosed space on the craft is the build area; leaks are shown and block) and the port's *Build direction* (build sideways, 90° from the port's axis). Verified in game with real input (BF11 suite). 0.1.8 (bug-fix pass 12): *Show build area* draws an arrow from the port pointing the design view's up for the current *Build direction*, and a landed craft on wheels no longer bounces after the design view closes (the freeze now holds every part, not only the root part). Verified in game on the reporter's 6-wheel Rover on the runway (BF12 suite, real clicks on Exit and Begin): all wheels stay grounded, the Rover stays Landed and spin stays 0.003 rad/s, as before opening (before the fix: 0-2 of 6 wheels grounded, Landed flipping, 1.65 rad/s). 0.1.9: a craft whose parts re-render their drag cubes as they start (B9PartSwitch, e.g. NFLV engines on an engine plate) is placed without a jerk (temporary drag rendering copies of the parts kept their joints and pulled the plates to the world origin). Verified on the reporter's 325-part Minmus base (BF10): part drift 11.9 m -> 0.004 m, base root moved 36 m -> 0.002 m, no parts lost. [docs/PLAN.md](docs/PLAN.md) is the approved specification (read-only).
[docs/investigation.md](docs/investigation.md) covers the KSP internals it relies on.

## Playing

Requires KSP 1.12, Harmony 2 and ModuleManager. Install `GameData/KSPShipyard` into your GameData.

1. **Markers.** The markers are the stock EVA work lamps, *Work Lamp - Small* and *Work Lamp - Stand* (*Cargo*
   category), which this mod gives a **Marker type** setting in the part menu (in the VAB/SPH and in flight):
   **None** (the default: a normal lamp), **Ground**, **Orbital** or **Flood**. The lamps keep their own model, light
   and colour picker, so they look like whatever your game has (stock, or ReStock's lamps). They can be
   surface-attached to a craft as well as carried in an inventory. In career they come with Space Exploration, as in stock.

   Orbital markers: mount at least four on the construction craft, not all in one plane. In orbit, the
   volume they enclose is the build area. Ground markers: mount at least three on the craft, or carry them
   on EVA (in a kerbal's inventory, set to Ground) and plant them in the ground within 250 m of the craft. While landed,
   the area they outline, from the lowest marker upwards, is the build area. Flood markers: put one inside an
   enclosed space on the craft that the build port opens into (a cargo bay with its doors shut, a fairing, a box built
   from parts), on its floor or on a wall, then click **Scan Volume** in its part menu (in flight or in the VAB/SPH).
   The scan fills the space once from just in front of the lamp head and stores it with the marker (it is saved with
   the craft and moves with it); the whole space is the build area, landed or in orbit, with no other markers needed.
   Nothing is rescanned by itself: after changing the craft (opening doors, adding parts), scan again to update the
   area. A Flood marker that was never scanned blocks construction. If the last scan found the space open somewhere
   (or larger than 40 m across), *Show build area* draws the way out in red with a red ball at the opening, and nothing
   can be built until it is closed and scanned again. The old marker parts
   (`KSPShipyard_Marker`, `KSPShipyard_GroundMarker`, `KSPShipyard_OrbitalMarker`) still load as hidden parts that
   use the stand lamp's model, keep their type and still mark, so earlier craft and vessels keep working.
2. **The construction craft** needs a free docking port (the build port), an engineer aboard, and
   the materials: Ore (1 t per tonne of the new craft's dry mass) plus every resource the design
   contains. Right-click the port and use *Show build area* to check the markers, in flight or already in the VAB/SPH
   (there it previews the area the craft's own markers make).
3. **Design.** Right-click the port and choose *Design craft here*. KSP's own VAB/SPH editor opens in
   place, with the port as the root of the design. Build as in the VAB. Parts outside the area turn
   red. The *Shipyard* button in the app launcher (bottom right) shows the cost, the work, the time
   with the engineers aboard, and anything blocking construction. *Design view: VAB/SPH style* on
   the port picks the editor controls, and *Build direction* builds along the port or sideways (turned 90°, the
   port's axis horizontal in the design view).
4. **Build.** *Launch* begins construction: the resources are taken and the game resumes (*Exit*
   leaves without a job). The engineers build over game time, also while you're elsewhere. The port's
   part menu shows the progress, and *Cancel construction* refunds everything.
5. **Release.** When the job completes, the craft appears attached to the build port. Use the port's
   stock *Undock* to release it. It takes the design's name.

Other construction materials: see `GameData/KSPShipyard/Patches/Examples` (CRP MaterialKits, EL
RocketParts; inactive until renamed to `.cfg`). Settings are in `GameData/KSPShipyard/KSPShipyard.cfg`.

## Build and deploy

```
dotnet build KSPShipyard.sln   # also copies the DLLs into GameData/KSPShipyard/Plugins
dotnet test
tools/deploy.sh                # Release build, then copies GameData/KSPShipyard to deploy/GameData/KSPShipyard
                               # and the test-only dev driver to deploy/GameData/KSPShipyardDev
tools/launch-test.sh --wait '\[KSPShipyardDev\] (done|FAIL)'   # scripted in-game run, screenshots in runs/<time>/shots
```

`tools/package.sh` builds the release zip (`dist/KSPShipyard-<version>.zip`, no dev driver). CKAN metadata:
`KSPShipyard.netkan` and `GameData/KSPShipyard/KSPShipyard.version` (not published; see the TODOs in them and in
`LICENSE`). Testing: [docs/TESTING.md](docs/TESTING.md).

`devdriver/` is a test-only addon (never shipped): it creates a sandbox save, launches generated test
craft, runs the hosted-editor checks (M4a open/close cycles, M4b designing on the port) and takes
game-only screenshots.

The `shipyard-dev` launcher instance maps `deploy/GameData/KSPShipyard` into its GameData.
Override the target with `DEST=/some/path tools/deploy.sh`. The script refuses to run while KSP is running.
