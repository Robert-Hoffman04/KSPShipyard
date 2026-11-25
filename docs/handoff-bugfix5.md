# Handoff: bug-fix pass 5

Commit 72f74de (plus this doc). Focused BF5 run `runs/20261125-010120`: every BF5 check passed and the run ended in "done".

## Done
- **General time fix (bug 2):** `WorldFreeze` (src/KSPShipyard/WorldFreeze.cs). The game is still paused the stock way, but
  `Time.timeScale` is 1, so the editor runs exactly as it does in the VAB. The world is held by other means:
  - physics simulation is off;
  - `Planetarium.pause` stops UT;
  - every script, Animation, Animator and particle system on the loaded vessels is disabled or paused;
  - Krakensbane, FloatingOrigin and OrbitPhysicsManager are disabled.

  The cause was that legacy Animation advances on scaled time, so a deltaTime patch could never fix it.
  - `EditorScope` now also shows `FlightDriver.Pause = false`.
  - Every PartModule's Update, FixedUpdate and LateUpdate on design parts is scoped.
  - Removed: `PatchDeltaTime`, the hover postfix and the delta-V postfix.
  - PLAN §3 freeze wording updated (user-directed).
- **Gizmos (bug 1):**
  - The editor's `markerCam` (gizmo layer 11) is kept rendering.
  - Flight's own `markerCam` is turned off while hosted. It drew a second, offset gizmo.
- **Staging (bug 3):** `ModuleShipyardPort.WatchStaging`. On release, the craft's `currentStage` is set to its top stage + 1.
  The merged vessel gets the same treatment once per attach.
- **Softlock / Escape (bug 4):**
  - PAUSE was taken out of the hosted lock.
  - `PauseMenu.Update` now sees "not paused" while hosted, so Escape opens the menu.
  - A blocked `SetPause(false)` removes the `gamePause` lock.
  - The original softlock was never reproduced exactly. 2 full design, Begin, spawn, release, reopen cycles pass with real input.

## Open
- **Volumetric clouds (coordinator's extra bug): NOT fixed.**
  - Compare `runs/20261125-010120/shots/bf5-view-flight.png` with `bf5-view-hosted.png`. In the hosted view the sky clouds
    are missing and a cloud slab is drawn over the ground on the right.
  - Camera sets and the cloud components on each camera match flight (that check passes, so it doesn't catch this).
  - Suspect EVE's `DeferredRaymarchedVolumetricCloudsRenderer` (decompiled in ref-decomp/eve): its reprojection or matrices
    when Camera 00 is posed from the editor camera in a late Update, or something in WorldFreeze, e.g. the disabled
    FloatingOrigin.
  - Next step: try leaving FloatingOrigin enabled, and pose the flight camera before EVE's OnPreRender (onPreCull or an
    earlier execution order). Then add a pixel-diff check between the flight and hosted views.
- **Leg check is weak.** In the editor, "Start Extended" snaps the leg from 0 to 1 with no in-between frames. The stock-VAB
  leg menu never opened from the right-click (no reference). Solar panels animate in both.
- The orbit right-drag in the BF5 view shots did not rotate the camera.
- The full regression run result is in the report (if it finished).

## Full regression run runs/20261125-010800: 463 ok, 6 failed, ended FAIL
- 5 of the failures are the old "cycle N: no editor camera renders" check (Bugfix/M4 camera-set check). It now sees the editor's
  `markerCam` rendering. That is intentional (the gizmos), so the check needs to allow `markerCam`.
- 1 is "M4c tint: from inside the build volume the area doesn't tint the view (b/r 0.81 vs 0.89)". It could be the cloud
  rendering problem, or the world freeze affecting the area visual. Investigate.
- BF5's stock VAB launch timed out waiting for FLIGHT in the full run. It passed in focused runs. Check that the launch
  click lands after the earlier checks; a leftover dialog or lock is possible.
