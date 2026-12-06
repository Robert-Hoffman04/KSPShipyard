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

## Open issues (next chunks)
1. **Exit by real click did nothing** (no `Exit` log line; the run sat waiting, KSP was killed by hand). Unchecked whether
   the click reached the button (UI layout over the pad) or the listener; the test now fails after 20 s with a screenshot.
   The SPH pass did not run yet.
2. **Camera starts inside the pad geometry** (the design frame is the anchor port at the pad spawn point, fog/close-up in
   the screenshot). The free-standing mode needs its own frame/camera pivot above the site instead of the port.
3. Free-standing mode (no port root, first part is root), launch-cost providers and site switching: as PLAN §15.
4. The anchor briefly shows flight UI / is a real PRELAUNCH vessel in the save while open; Exit removes it. A save while
   open must handle it.
