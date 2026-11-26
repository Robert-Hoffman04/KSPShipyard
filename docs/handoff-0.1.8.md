# Handoff: 0.1.8 (bug-fix pass 12), work in progress

Stopped at the context budget. Code for both items is written and builds; the "before" BF12 run on with-mod reproduced the bounce
(see "Evidence"); the "after" run, packaging and shipping are NOT done. Version files are already bumped to 0.1.8.

## Item 1: build direction indicator (done in code, not yet seen in game)

User changed the request mid-task: the arrow points **up** (the design view's up), not down (a down arrow hides inside the
craft for a port in the standard orientation).

- `BuildAreaVisual.CreateUpArrow(bool sideways)`: white arrow (crossed strips, same `lineMat` as the outline), in the port
  frame (GetFrame: +Y out of the port). Along the port: from 0.3 m out, 2.5 m along +Y. Sideways: starts 0.6 m out along
  +Y and runs 2.5 m along +Z (the design frame's up, `rotation * SidewaysTurn`).
- `ShipyardFlight` and `ShipyardEditorArea` keep one `upArrow` while Show build area is on (also with no markers in the
  editor preview), rebuilt when `port.buildSideways` changes, destroyed on Hide.
- `ModuleShipyardPort.ToggleBuildOrientation` refreshes the shown area at once.

## Item 2: rover bounces after Exit (root cause found, fix written, not yet verified)

Root cause: `WorldFreeze.Hold` disabled behaviours only under `v.gameObject`. In flight every physical part is its own root
object (`Part` sets `partTransform.parent = null` when it gets its rigidbody), so only the root part (and its physicsless
children) was held. The other parts' modules kept running at timeScale 1 with `Physics.autoSimulation` off; the wheels'
VehiclePhysics (`VehicleBase.FixedUpdate` -> `VPWheelCollider` `AddForceAtPosition`) kept adding suspension/tire forces
every FixedUpdate, PhysX accumulated them, and the first physics step after the thaw applied the whole session's forces
at once. Evidence in the user's log (with-mod KSP.log of 00:47, Rover on the Runway): "5 loaded vessel(s): 145
component(s) disabled" for a 90-part rover + 4 markers + a kerbal: far too few.

Fix: `Hold` now walks `v.gameObject` plus every `v.parts[i].gameObject` (behaviours and particle systems), same skip rules.

## Evidence

- `runs/bf12-before/` (with-mod, imported 0.1.7 + dev driver; gitignored, local only), Rover on the Runway, 4 placed
  ground markers, real clicks to open, 15 s in the design view, real click on Exit:
  - before opening (6 s): wheels grounded 6/6 throughout, landed, angular max 0.008 rad/s.
  - after Exit (10 s): wheels grounded 0-2/6, landed flips False/True (bouncing), angular max 1.653 rad/s, speed max 3.18 m/s.
  - the freeze log still says "5 loaded vessel(s): 145 component(s) disabled" (only root parts held).
  - Begin was not reached: reopening timed out (the rover had bounced; the port's Design entry was not offered).
  - Measurement caveat: the baseline already shows srfSpeed ~0.9 m/s and ~5 m "moved" in 6 s with all wheels grounded
    and no rotation. Either the save's rover creeps on the runway (brakes off) or the displacement measure (lat/lon/alt
    re-projected each FixedUpdate in `Still`) drifts. Use wheels grounded, Landed and angular speed as the main signal,
    or engage brakes (`v.ActionGroups.SetGroup(KSPActionGroup.Brakes, true)`) before measuring, and compare to baseline.
- Arrow shots from this run are of 0.1.7 (no arrow); BF12's two arrow checks fail there as expected.

## Next steps (exact)

1. with-mod is still set up for testing (see "State"). Rebuild and deploy: `tools/deploy.sh`.
2. Map the new mod for the after run: `flatpak-spawn --host .../kspvfs data/instances/with-mod/instance.toml --disable-mod KSPShipyard`
   (from graphical-launcher-test-v2), and add a `[[mappings]]` for `deploy/GameData/KSPShipyard` -> `GameData/KSPShipyard`
   next to the dev driver mapping at the end of with-mod's instance.toml.
3. Recreate the test setup (it was cleaned up): back up with-mod `instance.toml` and `state-v2/root-upper/settings.cfg`;
   copy `saves/default/persistent.sfs` to `saves/shipyard-bf12/persistent.sfs`; write the flag file
   `state-v2/root-upper/shipyard-dev-bf12` with `shipyard-bf12|persistent|Benjee10.MMSEV.baseDockLowProfile`; set
   `TEXTURE_QUALITY = 1`; append a `[[mappings]]` for `deploy/GameData/KSPShipyardDev` -> `GameData/KSPShipyardDev`.
   Run (background): `tools/run-withmod-bf12.sh /path/to/KSPShipyard/runs/bf12-after`
   (a temporary copy of the scratchpad script, don't ship it; it launches under tools/watchdog.sh 7000 MB with `KSP_INSTANCE_MATCH=instances/with-mod/`, waits for
   `[KSPShipyardDev] done|FAIL`, copies log + shots, closes KSP). Scratchpad:
   `<scratchpad>/bf12/`.
   Check `CHECK` lines, the after-Exit/after-Begin numbers (pass: < 0.1 m/s, < 0.1 m), and the shots
   `bf12-arrow-along.png`, `bf12-arrow-sideways.png`.
4. Cleanup: restore with-mod `instance.toml` and `state-v2/root-upper/settings.cfg` from the scratchpad copies
   (`bf12/instance.toml.orig`, `bf12/settings.cfg.orig`), delete `state-v2/root-upper/saves/shipyard-bf12` and the flag
   file `state-v2/root-upper/shipyard-dev-bf12`.
5. Ship: version files are already bumped to 0.1.8 (csproj, .version, CHANGELOG, README). Commit, `tools/package.sh`,
   then from graphical-launcher-test-v2 via `flatpak-spawn --host`: `kspvfs import <zip>`,
   `kspvfs data/instances/with-mod/instance.toml --enable-mod KSPShipyard 0.1.8`, `kspvfs remove-mod KSPShipyard 0.1.7`.
   The user said NOT to relaunch with-mod for them at the end (not available for manual testing); leave no KSP running.

## Pitfalls

- If wheels misbehave after the fix, look at the re-enable path: `KSPWheelController` (VehicleBase) re-initialises in
  `OnEnable` (new solver, wheel state reset) and `VPWheelCollider` re-enables its `WheelCollider`; the collision-ignore
  refresh (`OnCollisionIgnoreUpdate`) fires in Restore before the thaw and runs on CollisionManager's next FixedUpdate.
- The port on the Rover is `Benjee10.MMSEV.baseDockLowProfile` (the user's "inline" port; the user used it in the log).
- BF12's arrow checks fail on 0.1.7 (no arrow exists there); expected in the before run.

## State

- with-mod: restored (instance.toml and settings.cfg as before, the copy save, flag file and shots removed); KSPShipyard
  0.1.7 still enabled; no KSP running. The user's saves were not modified.
- shipyard-dev: untouched (DEV DRIVER mapping commented out, no skip flags).
