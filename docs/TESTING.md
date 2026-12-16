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

`devdriver/` (`KSPShipyardDev.dll`, never shipped) starts at the main menu and runs one suite, chosen by a flag file in
the KSP root (`game/`). Create exactly one flag before a run and remove it afterwards.

| Flag | File | Covers |
|---|---|---|
| `shipyard-dev-immersive` | Immersive.cs | the immersive VAB/SPH opened with real building clicks, site switching, stock placement |
| `shipyard-dev-immersive-light` | ImmersiveLight.cs | part lighting, low sun, loading craft through the stock Load dialog |
| `shipyard-dev-ghissues` | GithubIssues.cs | GitHub issues #5 (immersiveEditorMode, Hangar Extender bounds), #6 (UT log spam), #7 (Kerbal Konstructs bases), #9 (gizmos) |
| `shipyard-dev-sites`, `shipyard-dev-sites-fresh` | Sites.cs | craft sites in the launch-site list, with and without a flight visit |
| `shipyard-dev-sp` | SitePicker.cs | the launch-site picker with many sites |
| `shipyard-dev-site-launch` | SiteLaunch.cs | launching at a craft site: charge, crew, stability |
| `shipyard-dev-site-bounds`, `shipyard-dev-site-frame` | SiteBounds.cs, SiteFrame.cs | craft-site build areas and frames |
| `shipyard-dev-sitekeep`, `shipyard-dev-sitestaging`, `shipyard-dev-siteapp` | SiteKeep.cs, SiteStaging.cs, SiteApp.cs | site models kept in the editor, staging, the Shipyard app at a site |
| `shipyard-dev-scaffold`, `shipyard-dev-scaffit` | ScaffoldTest.cs, ScaffoldFit.cs | the scaffold during a craft-site job |
| `shipyard-dev-nr`, `shipyard-dev-refitfix` | NearRefit.cs, RefitFix.cs | Refit at nearest pad, site refits |
| `shipyard-dev-sitearea` | SiteArea.cs | construction marker *Show/Hide build area* by real PAW clicks (flight) |
| `shipyard-dev-flowfix`, `shipyard-dev-wasd` | FlowFix.cs, Wasd.cs | editor flow fixes, WASD camera compatibility |
| `shipyard-dev-make-manualtest` | DevDriver.cs | builds the ManualTest save |

Interaction checks use real OS mouse and keyboard input (`OsClick`, `OsKey`, in `RealInput.cs`), so keep the KSP window
in front during a run.

If loading hangs or KSP exits, read `game/KSP.log` straight away.
