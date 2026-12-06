# Always-immersive VAB/SPH spike (PLAN §15 open technical risk)

## Question
How to stand the frozen flight scene up at a launch site with no player vessel, and host the editor on top.

## Findings (decompiled FlightDriver.Start)
- **No vessels: not possible without patching core flight.** `RESUME_SAVED_*` with an empty flight state logs
  "Flight State contains no vessels. Returning to KSC"; `NEW_FROM_FILE` without a craft returns to KSC too. After start,
  `FloatingOrigin.SetOffset`, `FlightGlobals.SetActiveVessel`, `FlightCamera` position and the PQS target all come from the
  active vessel. Rejected.
- **Existing vessel + moved camera:** needs a vessel already near the site; not general. Rejected.
- **Hidden anchor vessel through the stock launch path: works (chosen).** `FlightDriver.StartWithNewLaunch(craft, flag,
  site, emptyManifest)` does the site lookup (PSystemSetup spawn point), PreLaunchState backup and spawn exactly as a stock
  launch. The anchor is a one-part craft (`dockingPort2`, which carries ModuleShipyardPort); its renderers are disabled the
  frame it exists, and EditorHost freezes the world and disables its colliders on open.

## Prototype (src/KSPShipyard/ImmersiveEditor.cs)
- Harmony prefix on `EditorDriver.StartEditor(facility)` (what the VAB/SPH buildings call) at the Space Center: writes
  `saves/<save>/KSPShipyard/immersive-anchor.craft`, launches it at LaunchPad (VAB) / Runway (SPH).
- Postfix on `ShipConstruction.FindVesselsLandedAt` while the anchor launch is pending: no recovery of vessels on the site.
- `ImmersiveEditorFlight` (Flight addon): hides the anchor, waits until it is unpacked, opens `EditorHost.Open(port)`.
- `DesignSession.Exit` prefix while active: close the editor, `Die()` the anchor, save, load the Space Center.
- Off by default: `KSPSHIPYARD_SETTINGS { alwaysImmersive = true }` turns it on (the dev driver sets `ImmersiveEditor.Enabled`).

## In-game evidence (shipyard-dev, run 2026-12-06 14:51, flag `shipyard-dev-immersive`, devdriver/Immersive.cs)
Real OS click on the VAB building at the KSC: no VAB scene loaded; flight started at LaunchPad in ~8 s; anchor PRELAUNCH,
landedAt 'LaunchPad', 0 visible renderers; hosted editor open, world frozen, VAB style. Screenshots copied to
`runs/20261206-145000-ai/shots` (`ai-VAB-0-ksc.png`, `ai-VAB-1-editor.png`).

## Exit and SPH pass (run 2026-12-06 15:25, `runs/20261206-152530`, both passes `done`, no CHECK-FAILED)
- **Exit root cause: the handler, not the click position.** The real click hit `ButtonExit` (EventSystem raycast at its
  centre), but the button was `interactable False`: the anchor is a fresh uncommanded launch, so its
  `vessel_noControl_<id>` lock and the launch's `PhysicsEase` lock hold ALL_SHIP_CONTROLS, which includes every EDITOR_* bit,
  and with the world frozen neither ever clears. Fix: `ImmersiveEditor.Opened(v)` clears both locks.
- **SPH click after a VAB Exit did nothing:** during Exit's close the unfrozen anchor set its no-control lock again; it
  outlived the vessel into the Space Center and its KSC_FACILITIES bit made every building ignore clicks. Exit now removes it
  after `Die()`. (The test's building point also used UIVectorCamera and then the SPH apron's ground collider: fixed in
  devdriver/Immersive.cs; the KSC intro dialog is closed with a real click.)
- Test waits in devdriver/Immersive.cs are 30 s max with CHECK-FAILED + screenshot; run with `--wait ... 6` (minutes).
- Evidence: `ai-VAB-0-ksc`, `ai-VAB-1-editor`, `ai-VAB-2-back`, `ai-SPH-0-ksc`, `ai-SPH-1-editor`, `ai-SPH-2-back` in
  `runs/20261206-152530/shots`.

## Visuals: NOT right yet (next chunk)
- The editor UI itself matches a stock VAB (compared with `runs/20261128-022753/shots/bf16-stock-vab.png`): the bottom-left
  fuel/symmetry widget, bottom-right KER/launcher/RESET and the VESSEL Delta-V panel are stock editor UI (stock shows the dV
  panel once there is a part). The flight UI is hidden. Extra: the ship name reads "KSPShipyard immersive anchor addition".
- **The world renders wrong.** VAB: a flat grey wash over the pad (no sky, KSC barely visible). SPH: overexposed white sky,
  washed-out terrain, a big grey slab at top left. A normal hosted editor on the pad (`runs/20261128-023030/shots/bf16-hosted-area.png`)
  renders fine with the same camera set, so it is specific to opening right after the launch. A 6 s settle before opening
  (`ImmersiveEditorFlight.SettleSeconds`) did not change it. Unchecked: scatterer/EVE state right after the scene start, the
  flight camera's own position (the camera pose is now set from `ImmersiveEditor.SitePose`, 60-70 m from the site on the KSC
  side, 8-15 m up, 12 deg down: `EditorHost.InitialCameraPose`), and whether the world freeze stops their first-frame setup.
  Next step: compare against the same launch with no editor open after the same seconds, then with the freeze off.

## Open issues (later chunks)
1. Exit: fixed (above).
2. **Camera starts inside the pad geometry** (the design frame is the anchor port at the pad spawn point, fog/close-up in
   the screenshot). The free-standing mode needs its own frame/camera pivot above the site instead of the port.
3. Free-standing mode (no port root, first part is root), launch-cost providers and site switching: as PLAN §15.
4. The anchor briefly shows flight UI / is a real PRELAUNCH vessel in the save while open; Exit removes it. A save while
   open must handle it.
