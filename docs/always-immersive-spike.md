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

## Visuals: fixed (run 2026-12-06 15:47, `runs/20261206-154755`, clean rerun `runs/20261206-155155` (done, 20 CHECK ok, no CHECK-FAILED`)
- **Bisect** (VAB anchor launch, temporary dev modes, removed after): (a) plain flight, no editor, no freeze: same grey wash,
  so neither the editor nor the freeze caused it; (b) frozen without the editor: same; turning Scatterer's behaviours off
  removed the wash (EVE or Parallax off did not); (c) the anchor launched with its renderers NOT hidden: normal sky and KSC.
- **Root cause: `ImmersiveEditor.Hide` disabled every Renderer under the part**, which included two that visual mods attach
  to the active vessel: Deferred's `Quad` (`Deferred/DummyForwardShader`) and EVE's `ScreenSpaceShadowsManager`
  (`EVE/InvisibleShadowCaster`). With those off, Scatterer's screen-space scattering drew a flat grey wash (VAB) / blown-out
  sky (SPH; the grey slab was the same effect). The normal hosted editor never hid vessel renderers, so it was fine.
- **Fix:** Hide only the part's model renderers (`Part.FindModelComponents<Renderer>()`) with KSP/Standard/Legacy shaders;
  other renderers stay on (log: "5 model renderer(s), 2 visual-mod renderer(s) left on"). The test counts model renderers only.
- Ship name: the design craft on the anchor is named with stock `#autoLOC_900530` ("Untitled Space Craft"), empty description.
- Evidence: `ai-VAB-1-editor.png` (pad, blue sky, EVE clouds, KSC tanks/tower) and `ai-SPH-1-editor.png` (runway, sky,
  hills) look like normal flight at the site.

## Open issues (later chunks)
1. Exit: fixed (above).
2. **Camera starts inside the pad geometry** (the design frame is the anchor port at the pad spawn point, fog/close-up in
   the screenshot). The free-standing mode needs its own frame/camera pivot above the site instead of the port.
3. Free-standing mode (no port root, first part is root), launch-cost providers and site switching: as PLAN §15.
4. The anchor briefly shows flight UI / is a real PRELAUNCH vessel in the save while open; Exit removes it. A save while
   open must handle it.
