# Handoff: 0.1.7 (Flood marker, build direction) — WIP, not shipped

Stopped at the context budget after the first in-game run. Nothing is released: no package, no with-mod import, the
version is bumped to 0.1.7 in the csproj and `.version` only. CHANGELOG/README/TESTING/PLAN are already written for
0.1.7 (PLAN.md §6 "Build direction" and §7.1 "Flood marker" added, file back to read-only).

## State of the machine

- No KSP running (the run's KSP was closed by `launch-test.sh`). with-mod untouched (still 0.1.6).
- shipyard-dev: the DEV DRIVER mapping is commented out again.
- Skip flags left in `shipyard-dev/state/root-upper`: `shipyard-dev-skip-{m4a,m4b,m4c,m5,m6,bugfix,bugfix3..bugfix9,m7,m8}`
  (so only BF11 runs). Remove them all before a full run / at the end.
- Last run: `runs/20261125-235029` (KSP.log, 4 screenshots).

## Code (all builds, 56 unit tests pass)

- `src/KSPShipyard.Geometry/FloodFill.cs`: voxel fill (FloodShape box/sphere/capsule/triangle, FloodFill.Compute, FloodRegion
  with Contains and FeatureEdges, FloodVolume). Leak = reaching the side of the floodMaxSize cube; leak point = last voxel of
  the BFS way out walled on >= 4 of 6 axis rays. Unit tests: `tests/.../FloodFillTests.cs`.
- `src/KSPShipyard/FloodArea.cs`: per-port cache; key = parts' quantised pose rel. port + variant + ModuleAnimateGeneric
  animTime; colliders read on the main thread, fill on a ThreadPool worker; `Started` counter; `Busy(owner)`.
- BuildMode.Flood / MarkerType.Flood wired through BuildAreaCollector (Flood wins over other markers when present,
  `ProblemText` shared), ShipyardFlight, ShipyardEditorArea, BuildAreaVisual (`CreateFlood`: outline strips mesh "outline",
  red "leak path" + "leak" ball), ConstructionContext (FloodVolume, FloodTolerance), DesignSession, ShipyardApp, Marker.cfg
  (Flood subtype, floodR/G/B), settings floodMaxSize/VoxelSize/GapClose/Tolerance, localisation.
- Feature 2 (toggle only, per the user's correction: along the port / sideways 90°, NO roll steps):
  `ModuleShipyardPort.buildSideways` + `ToggleBuildOrientation` event + `GetDesignFrame` (port frame * AngleAxis(90, X));
  EditorHost uses GetDesignFrame for `Frame`; `EditorHostPatches.RootFrameReads` transpiles EditorLogic SpawnPart,
  SetIconAsPart, SpawnConstruct, UpdateSymmetry, UpdateChildMirrorSymmetry so `rootPart.transform` reads get a stand-in
  rotated with the frame (only when sideways). Design is saved relative to the port, so spawn should be unaffected.
- Test: `devdriver/Bugfix11.cs` (+ flood yard craft: X200-32, ServiceBay_250_v2 with doors on action group 1, Clamp-O-Tron
  on the bay's inner `bottom2` node, X200-8 cap, Flood marker lamp on the tank top inside the bay), wired in DevDriver.cs
  with skip flag `shipyard-dev-skip-bugfix11`.

## Evidence from run 20261125-235029

OK: marker variant Flood (shown "Flood"), green light (0.35,1,0.35); real click on "Build direction: along the port" turns it
sideways. Fill time 10-35 ms on the worker, no frame spikes (idle 268 frames, max 20.7 ms, 0 GC).

FAILED (the craft/geometry, not yet the features):
1. Stock VAB, bay closed: Leak at port-frame (0.8, -0.6, 0) — i.e. below the port, at the marker on the tank top. The marker
   is in a pocket between the tank top and the bay's bottom bulkhead/floor, or the tank-bay seam leaks. Look at
   `bf11-vab-flood-leak.png`/`-valid.png`; log the bay's colliders (names, types, bounds in the port frame).
2. Flight landed: PortOutside (the marker's pocket does not include the port's outside point (0, 0.2, 0)). Same cause: the
   marker is not in the space above the port. Fix the test craft: put the marker INSIDE the bay above the port's top
   (e.g. surface-attach it to the bay's inner wall or the cap's underside, at y about port top + 0.3), and check the bay's
   own colliders (the v2 bay may have a solid floor plate at bottom2; the port sits on it).
3. VAB leak step: "no report" — the real right-click did not reach the port (hidden in the bay even with the cap removed);
   aim the VAB camera straight down (camPitch ~1.4) or check what the ray hits (PawButton logs it).
4. Because the area was invalid, "Design craft here" was hidden; the fallback direct call refused, so the design view never
   opened (TimeoutException). The whole sideways design part of BF11 (frame up square to the axis, list part upright,
   real W, camera, radial symmetry, red out-of-area long tank, Begin, spawn pose match) and the orbit step are untested.
5. The perf check failed only because the report was not Ok; computations in idle were 0 (good). While the doors animate,
   recomputes run each refresh (expected: the key includes animTime).

## Next steps

1. Fix the BF11 craft (marker position above the port inside the bay; verify the bay's colliders), rerun BF11 only
   (re-enable DEV DRIVER mapping, `tools/deploy.sh`, `tools/launch-test.sh --wait '\[KSPShipyardDev\] (done|FAIL)' 30`
   with run_in_background, watchdog 7000 MB), look at the screenshots.
2. If the closed bay still leaks: likely gaps between the bay doors' mesh colliders; raise `floodGapClose` or the voxel
   pad, or log the leak path. Don't guess a leak away: the requirement is to show it.
3. Then verify feature 2 in the design view (the checks are written), fix as needed.
4. Ship: remove skip flags, comment out the DEV DRIVER mapping, commit (trailer `Co-Authored-By: Claude Opus 5.5
   <noreply@anthropic.com>`), `tools/package.sh`, kspvfs import / --enable-mod KSPShipyard 0.1.7 / remove-mod 0.1.6,
   relaunch with-mod and check its KSP.log for `[KSPShipyard] loaded v0.1.7`.

## Pitfalls

- Never `until ! pgrep -f ...` loops; use background runs and wait for the notification.
- `FloodArea.Get` must be called on the main thread (reads transforms/colliders); only the fill runs on the worker.
- The flood volume is in the port frame (not the design frame); keep the containment test there when sideways.
- Don't touch the 0-byte DLLs in with-mod's CryoTanks/NFE/NFSolar layers.
