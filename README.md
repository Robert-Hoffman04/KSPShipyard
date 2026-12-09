# KSPShipyard

A KSP 1.12 mod for building craft from other craft. A *construction craft* with an empty
docking port, resources and engineers builds an *assembled craft* onto that port, inside a
build area marked out with orbital, ground or flood marker lamps.

You design it with KSP's own VAB/SPH editor, hosted in place in the frozen flight scene: you
build onto the real docking port in the live world (the VAB/SPH building is never loaded). It costs Ore by default
(configurable) plus every resource the design contains, and takes engineer time to build.
Cancelling refunds everything in full (if storage is too full, it warns you what would be lost first).

Requires KSP 1.12, Harmony 2 and ModuleManager. See [CHANGELOG.md](CHANGELOG.md) for what changed in each version.

## Playing

Install `GameData/KSPShipyard` from the release zip into your GameData.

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
   area. A Flood marker that was never scanned blocks construction. If the last scan found the space open somewhere,
   *Show build area* draws the way out in red with a red ball at the opening, and nothing can be built until it is
   closed and scanned again. A space may be up to 250 m across; a larger one is reported as larger than the limit. The old marker parts
   (`KSPShipyard_Marker`, `KSPShipyard_GroundMarker`, `KSPShipyard_OrbitalMarker`) still load as hidden parts that
   use the stand lamp's model, keep their type and still mark, so earlier craft and vessels keep working.

   Sterling Systems' *Rocket Pad 25m* and *Construction Field* work as ground markers by themselves: their surface is
   the build area (the field's follows its size setting). The pad can be part of the construction craft or of any other
   landed craft within 250 m. Pads and ground markers in range are joined into one area, so set the pad's **Marker type** to
   None if you don't want it to count.

   Other pads and docks that work by themselves: Keridian Dynamics' *KD-Pad* and *KD-Keronica* (ground) and *KD-OrbitalHangar* (orbital), and
   all of Spacedocks Redeployed's docks (orbital; the MicroDock, NanoDock and MiniDock once erected). An orbital one must be
   part of the construction craft.
2. **The construction craft** needs a free docking port (the build port), an engineer aboard (or any
   kerbal whose profession has a construction, repair or converter skill, such as an MKS Mechanic or Technician), and
   the materials: Ore (1 t per tonne of the new craft's dry mass) plus every resource the design
   contains (solid fuel and ablator are paid in Ore instead: 2 units per unit of solid fuel, 1 per unit of ablator). Right-click the port and use *Show build area* to check the markers, in flight or already in the VAB/SPH
   (there it previews the area the craft's own markers make).
3. **Design.** Right-click the port and choose *Design craft here*. KSP's own VAB/SPH editor opens in
   place, with the port as the root of the design. Build as in the VAB. Parts outside the area turn
   red. The *Shipyard* button in the app launcher (bottom right) shows the cost, the work, the time
   with the engineers aboard, and anything blocking construction. *Design view: VAB/SPH style* on
   the port picks the editor controls, and *Build direction* builds along the port or sideways (turned 90°, the
   port's axis horizontal in the design view). The *Crew* tab seats kerbals who are aboard the construction
   craft; they stay there until the craft is finished and move into their seats when it appears.
4. **Build.** *Begin* begins construction: the resources are taken and the game resumes (*Exit*
   leaves without a job). The engineers build over game time, also while you're elsewhere. The port's
   part menu shows the progress, and *Cancel construction* refunds everything.
5. **Release.** When the job completes, the craft appears attached to the build port. Use the port's
   stock *Undock* to release it. It takes the design's name.
6. **Refit.** A ship docked to a build port (built there or not) can be changed: right-click the port and choose
   *Refit docked ship*. Its crew moves to free seats on the construction craft (there must be enough), and the design
   view opens with the ship as the design. You pay the difference: added parts cost as usual, removed parts and emptied
   tanks are refunded into the construction craft (with the same warning when it can't hold it all), and kept parts keep
   their contents. At *Begin* the ship leaves the port into the job; the refitted ship appears on the port when the job
   completes. *Cancel construction* puts the original ship back as it was and refunds what was taken.
   Parts of the ship outside the build area are frozen (tinted blue): they can't be changed and come back as they were.
   A grappled asteroid or comet (stock or Volumetric Asteroids) is frozen too, and new parts can be built onto it.

7. **Immersive VAB/SPH.** The VAB/SPH always shows the live world at the selected launch site (terrain, KSC, the pad or
   runway, sky and visual mods) instead of the building, and you build right there. A *Construction Flag* (or a pad or dock with its own build area)
   on a craft whose build area is valid becomes a launch site in the editor's site list: pick *Editor: VAB / SPH* in its
   part menu (in SPH mode an arrow shows forward). Launching there takes the craft's resources from the site vessel and
   crews it from the kerbals at the site. If a stock launch site is occupied, its "not clear" dialog offers *Refit* to
   bring the vessel there into the editor. In flight, *REFIT VESSEL* in the altimeter menu refits the active vessel at
   the nearest launch site or craft site within `nearestPadRange` (2000 m by default). *Edit Here* in a site's part menu opens its editor
   directly, and *Launch site: Disabled* takes a site out of the list and REFIT VESSEL.
   Launches and refits at a craft site take construction time: the site's engineers build inside a scaffold, and the
   craft appears when the work is done (a refit counts only the added work; cancelling brings the original back).
   Stock launch sites launch straight away.

Building onto a docking port (steps 2-6 above) is no longer offered since 0.2.6; build at a craft site instead.

Other construction materials: see `GameData/KSPShipyard/Patches/Examples` (CRP MaterialKits, EL
RocketParts; inactive until renamed to `.cfg`). Single parts can be given their own cost with a Module Manager patch:
extra or replacement resources by mass, volume, area or part, work hours, and ingredient parts taken from the
construction craft's cargo containers (`PartCosts.cfg.example`). Settings are in `GameData/KSPShipyard/KSPShipyard.cfg`.

## Translating

All text is in `GameData/KSPShipyard/Localization/en-us.cfg`. To translate it, copy that file to your language's code
(such as `ru.cfg`, `es-es.cfg`, `de-de.cfg` or `zh-cn.cfg`), change the `en-us` node inside to the same code, and translate
the text after each `=`. Keep the `#KSPShipyard_...` keys and the `<<1>>` placeholders; their order in the sentence can
change. Save it as UTF-8. Lines you leave out stay in English. Pull requests are welcome.

## Development

[docs/PLAN.md](docs/PLAN.md) is the specification, [docs/investigation.md](docs/investigation.md) covers the KSP
internals the mod relies on, and [docs/TESTING.md](docs/TESTING.md) covers the in-game tests.

### Build and deploy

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
