# Testing KSPShipyard

Two layers: unit tests for the geometry and job rules, and scripted in-game runs on the `shipyard-dev`
launcher instance. Every change is checked in game before it is reported as working.

## Unit tests

```
export PATH=$HOME/.dotnet:$PATH DOTNET_ROOT=$HOME/.dotnet
dotnet build KSPShipyard.sln
dotnet test          # geometry (hulls, prisms, containment), JobRules, localisation keys, part asset paths
```

`LocalizationTests` fails if any `#KSPShipyard_...` key used in the code or the part configs is missing
from `Localization/en-us.cfg`, or defined twice.

## The launcher instance

`KSPLauncher/graphical-launcher-test-v2/data/instances/shipyard-dev/instance.toml` maps:

- `deploy/GameData/KSPShipyard`, the mod, filled by `tools/deploy.sh`;
- `deploy/GameData/KSPShipyardDev`, the dev driver. This mapping is commented out for manual play
  (`# DEV DRIVER DISABLED for manual play ...`). Uncomment it before an automated run and comment it
  out again afterwards, keeping the TOML valid.

`PartAssetTests` fails if the mod ships any model or texture or names an asset path (the markers are the stock
work lamps patched by ModuleManager), or if the lamp patch or the hidden old marker names go missing.

Mods (ReStock, Harmony2, ModuleManager, CRP, B9PartSwitch, TweakScale, KSPCF, visual mods) are installed only
through the launcher's CKAN. The game's writable files are in `state/root-upper` (KSP.log, saves,
`shipyard-shots`).

## A run

```
flatpak-spawn --host sh -c "ps -eo args | grep KSP_x64.exe | grep -v grep"   # must print nothing
tools/deploy.sh          # refuses while KSP runs
tools/launch-test.sh --wait '\[KSPShipyardDev\] (done|FAIL)' 70
```

`launch-test.sh` starts the instance under `tools/watchdog.sh` (7000 MB GPU limit, never raised), waits
for the pattern, copies the screenshots to `runs/<time>/shots`, saves `KSP.log` excerpts and closes the
KSP it started (it and the watchdog only ever close the shipyard-dev instance's KSP, found by its Proton prefix). A run passes when the log ends with
`[KSPShipyardDev] done` and has no `CHECK-FAILED` line:

```
grep -c 'CHECK ok' runs/<time>/*.log; grep 'CHECK-FAILED' runs/<time>/*.log
```

Screenshots are of the KSP window only. Look at them: the checks can't judge how things look.

## The dev driver

`devdriver/` (`KSPShipyardDev.dll`, never shipped) starts at the main menu, creates sandbox (and one
career) saves, writes generated test craft and runs the suites in order:

| Suite | File | Covers |
|---|---|---|
| M2 (opt-in) | DevDriver.cs | build-area screenshots (flag `shipyard-dev-m2`) |
| M4a | M4a.cs | hosted editor open/close cycles, frozen world, no duplicate managers |
| M4b | M4b.cs | designing on the port, area check, Begin/Exit, save/load while open |
| M4c | M4c.cs | variants, B9PartSwitch, TweakScale, loading craft |
| M5 | M5.cs | jobs, warp, switching, cancel and refund dialog |
| M6 | M6.cs | spawning attached (200 parts, landed and orbit), release |
| Bugfix 1 to 9, 11, 13, 14 | Bugfix*.cs | regressions and features from the bug-fix passes (real mouse and keyboard); BF8 needs Kerbal Engineer Redux and Kerbalism in shipyard-dev; BF11 covers the Flood marker and building sideways; BF13 the Flood marker's Scan Volume on a cargo bay's inside wall, in flight and the stock VAB, kept through F5/F9, a saved and loaded craft and its launch; BF14 the Marker type on the stock work lamps (real clicks), colour copy, old-format marker craft, and an EVA kerbal planting a Ground lamp from its inventory (place button, then Space) |
| Bugfix 15 | Bugfix15.cs | KSP's loading screen over the design view's open and close: three cycles with real clicks, every frame over 100 ms under it, flight as before after |
| Bugfix 16 | Bugfix16.cs | the design view's top bar and launcher against a real stock VAB with the same craft (real clicks on every launcher button; SystemHeat in shipyard-dev covers a FlightAndEditor addon), the flight build area hidden while the design view is open, the fill of many-faced areas |
| Bugfix 17 | Bugfix17.cs | Merge in the design view with real clicks (Load, craft, Merge): 2- and 30-part craft merged three times on the pad and in orbit; the camera stays by the port and the merged craft is held at the cursor |
| Bugfix 18 | Bugfix18.cs | the Crew tab in the design view (real clicks): only the construction craft's kerbals listed, no auto-crew, a seat kept through a close and reopen and the job, the kerbal moved into the spawned craft's seat and out of the yard; a seated kerbal on EVA at the spawn leaves the seat empty with a message |
| Bugfix 21 | Bugfix21.cs | parts' own construction costs (`KSPSHIPYARD_COST`, test parts in `devdriver/GameData/KSPShipyardDevCosts.cfg`): resources per mass, volume, area and part, replaceDefault, TweakScale, bad configs, ingredient parts from stacked containers but not a kerbal's inventory, save/load mid-job, cancel, the refund dialog with full containers, volume and mass limits, a lost container, completion |
| M7 | M7.cs | Ready-on-load, terrain hold, names, career end to end (with the M8 part-list sweep) |
| M8 | M8.cs | marker models (VAB and flight), localisation sweep, materials, pruning, terrain-only check |

Interaction checks use real OS mouse and keyboard input (`OsClick`, `OsKey`, `OsDrag`), so keep the
KSP window in front during a run.

Skip a suite by creating `shipyard-dev-skip-<suite>` (m4a, m4b, m4c, m5, m6, bugfix, bugfix3,
bugfix4, bugfix5, bugfix6, bugfix7, bugfix8, bugfix9, bugfix11, bugfix13, bugfix14, bugfix15, bugfix16, bugfix17, bugfix18, bugfix21, m7, m8) in `state/root-upper`. Remove every skip flag afterwards: a full run must run
everything.

Reproduction on a real save (BF10, `devdriver/Bugfix10.cs`): a flag file `shipyard-dev-repro` in the KSP root holding
`saveFolder|saveName|craftFile|portPartName` makes the driver run only BF10 on that save, on any instance that maps the dev
driver: it loads the save, checks with real drags that the build port proxy takes parts only on its docking node (bug B),
merges the craft, puts it on the port, Begins, completes the job at near-max warp and watches the spawn for 16 s (bug A).
Use a copy of the save (e.g. `saves/<copy>/persistent.sfs` plus the craft in `saves/<copy>/Ships/VAB`), never the player's
own folder, and remove the flag file, the copy and the dev driver mapping afterwards.

If loading hangs or KSP exits, read `state/root-upper/KSP.log` straight away.

BF12 (`devdriver/Bugfix12.cs`): a flag file `shipyard-dev-bf12` in the KSP root holding `saveFolder|saveName|portPartName`
makes the driver run only BF12 on that save (e.g. a copy of the save with the landed rover active): it spawns four placed
ground markers, checks the build area's up arrow along the port and sideways (real clicks on the part menu), then opens the
design view with real clicks, Exits, and measures the craft's speed and movement for 10 s, and the same after Begin.
