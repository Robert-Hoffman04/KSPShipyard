# KSPShipyard

A KSP 1.12 mod for building craft from other craft. A *construction craft* with an empty
docking port, resources and engineers builds an *assembled craft* onto that port, inside a
build area defined by orbital or ground marker parts.

You design it with KSP's own VAB/SPH editor, hosted in place in the frozen flight scene: you
build onto the real docking port in the live world (the VAB/SPH building is never loaded). It costs Ore by default
(configurable) plus every resource the design contains, and takes engineer time to build.
Cancelling refunds everything in full (if storage is too full, it warns you what would be lost first).

Status: in development. M4c is done: stock variants, B9PartSwitch and TweakScale work in the hosted editor and survive Begin; craft merge and subassemblies load onto the port; KSP's app launcher shows its editor layout and apps (Engineer's Report, Delta-V, KSPedia, ...) while hosted; the build-area fill no longer tints the view from inside. Next: M5. [docs/PLAN.md](docs/PLAN.md) is the approved specification (read-only).
[docs/investigation.md](docs/investigation.md) covers the KSP internals it relies on.

## Build and deploy

```
dotnet build KSPShipyard.sln   # also copies the DLLs into GameData/KSPShipyard/Plugins
dotnet test
tools/deploy.sh                # Release build, then copies GameData/KSPShipyard to deploy/GameData/KSPShipyard
                               # and the test-only dev driver to deploy/GameData/KSPShipyardDev
tools/launch-test.sh --wait '\[KSPShipyardDev\] (done|FAIL)'   # scripted in-game run, screenshots in runs/<time>/shots
```

`devdriver/` is a test-only addon (never shipped): it creates a sandbox save, launches generated test
craft, runs the hosted-editor checks (M4a open/close cycles, M4b designing on the port) and takes
game-only screenshots.

The `shipyard-dev` launcher instance maps `deploy/GameData/KSPShipyard` into its GameData.
Override the target with `DEST=/some/path tools/deploy.sh`. The script refuses to run while KSP is running.
