# Handoff: bug-fix pass 5 (second agent)

Commits since 7a0128b: f6af547, the M4c/BF5 check fixes, ba4bb8d (PLAN §3 correction), 2eb7baa.

## Fixed
- **Volumetric clouds / scatterer in the hosted view.**
  - Cause: the flight camera rig (Camera LocalSpace / Camera 00 / 01) sits in the active vessel's hierarchy.
    `WorldFreeze.Hold` disabled every behaviour there, including EVE's `DeferredRaymarchedVolumetricCloudsRenderer`, scatterer's
    hooks and the vessel's `FlightReflectionProbe`.
  - Fix: anything on or under a Camera / the FlightCamera, and `FlightReflectionProbe`, is left running.
  - Also: the part-icon lighting hook no longer toggles reflection probes every frame (that left realtime probes without a cubemap).
    The icon renderers are set to reflectionProbeUsage Off instead.
  - Check: BF5 pixel diff, flight vs hosted from the same pose, area hidden, after flight settles. Sky and ground regions,
    tolerance 0.015. Measured: sky 0.002, ground 0.005.
- **M4c tint:** the mean colour now leaves out the area's orange edge lines. Close up they cover enough of the frame to shift b/r.
  It was never an actual tint. Now 0.88 vs 0.88.
- **markerCam check (M4a):** exactly one editor camera, markerCam, may render.
- **Leg:** KSP's ModuleWheelDeployment snaps a leg to deployed in the editor (on_deployed returns true when LoadedSceneIsEditor).
  - The stock VAB does the same: 1 frame of motion, measured.
  - The stock right-click failed because the leg was behind the tank from the camera, and points were picked on part edges.
    Now the leg goes on a camera-visible side, and the click point must be solid.
  - Leg and panel are compared by how long their meshes visibly move, against stock.
- **Stock VAB launch timeout:** KSP's LaunchSiteClear check failed. A craft from earlier suites was on the pad, and the check
  reads the persistent save. BF5 now removes every craft found by `ShipConstruction.FindVesselsLandedAt(.., "LaunchPad")`
  and saves.
- **M6 orbit SUB_ORBITAL (flaky):** Set Orbit is re-applied until the periapsis is above the atmosphere.

## Open
- Last full run runs/20261125-033724: 469 ok, 0 failed through M4a to M6, BF, BF3 and BF4. M6 orbit OK after the Set Orbit retry.
  It ended FAIL at "BF5 stock VAB": LaunchSiteClear failed again.
  - Cause: BF4 ends in FLIGHT. The pad craft was a live vessel, and leaving flight saved it back after it had been removed
    from flightState.
  - Fix committed in aaace33, not yet run: go to the Space Center first, then remove the craft and save.
- Next: one full run. Then delete this file and update the README status line.
