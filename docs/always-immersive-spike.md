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

---

# Editor-scene route (PLAN §15 as rewritten, 2026-12-06): the anchor/flight path above is removed

## Findings (decompiled PSystemSetup, UpgradeableObject, FlightDriver, ShipConstruction)
- The planet system (PSystemSetup, Kerbin PQS, ScaledSpace, FlightCamera stack, GalaxyCubeControl, Sun, SunFlare) is
  DontDestroyOnLoad and stays loaded in the editor. `PSystemSetup.OnLevelLoaded` only switches it per scene: `SetEditor`
  turns ScaledCamera, galaxy, FlightCamera, Sun/flare off and `SetPQSInactive()`; `SetSpaceCentre` turns them all on,
  `cb.forceActivate`, targets the PQS sphere at the FlightCamera, `SetPQSActive(pqs)`, `FloatingOrigin.SetOffset(KSC)`.
  `OnSceneChange` -> `SetDisabled` resets everything for the next scene, so nothing needs undoing on exit.
- The KSC buildings (incl. the pad/runway models that hold the spawn transforms `Facility/LaunchPad_spawn`) are
  UpgradeableObjects: on a SPACECENTER -> EDITOR switch `OnGameSceneSwitchRequested` despawns their level model (the
  facility transform is left empty; the spawn lookup fails). `uo.setLevel(uo.FacilityLevel)` spawns it again the stock way;
  the EDITOR -> SPACECENTER switch despawns and respawns as usual.
- Launch frame: `ShipConstruction.PutShipToGround` translates the craft so its lowest point sits on the spawn point. The
  spawn transform's own `up` is NOT the surface normal (logged (-0.8,0,0.6) at the pad), so the editor frame is built from
  the body's local up at the spawn position and the spawn transform's heading.
- Editor cameras: `Main Camera` (depth -1, parts/editor layers) and `sceneryCam` (depth -2, layer 15 + skybox: the building).
  FlightCamera's `Camera 00` is depth 0, i.e. after the editor camera.

## Approach (src/KSPShipyard/ImmersiveEditor.cs, `ImmersiveEditorWorld`, EditorAny addon, alwaysImmersive only)
1. Wait for `VABscenery`/`SPHscenery`, EditorBounds and EditorLogic; disable the scenery's renderers (colliders stay).
2. Invoke the private `PSystemSetup.SetSpaceCentre` (reflection), respawn the KSC facility levels, find the launch site's
   spawn transform (SpaceCenterFacility spawn point, else LaunchSite), `FloatingOrigin.SetOffset(spawn.position)`.
3. Each LateUpdate the FlightCamera (ScaledCamera and the galaxy camera follow it) is posed as
   `spawn.position + frame * (editorCam.pos - floor)`, `frame * editorCam.rot`, same FoV; floor =
   (rootPartSpawnPoint.x, constructionBounds.min.y, rootPartSpawnPoint.z).
4. sceneryCam off; flight cams drawn before the editor camera, without the part layer; the editor camera clears depth only
   and drops the world layers (so it doesn't draw the terrain a second time in editor coordinates).

## Alternatives considered
- Moving/rotating the planet so the site sits at the editor origin with editor up: true shared depth, but CelestialBody
  rotation/inverseRotation and Planetarium drive the body transform every frame; more invasive. Later, if depth matters.
- Moving the editor (parts, camera, bounds) into the world frame: EditorLogic assumes Y-up everywhere. Rejected.

## In-game evidence (shipyard-dev, run 2026-12-06 16:57, `runs/20261206-165742`, all CHECK ok, no CHECK-FAILED)
Real clicks on the VAB and the SPH buildings at the Space Center open the stock editor scene; a pod (VAB) / Mk1 cockpit
(SPH) is spawned and dropped as root with a real click; a real click on Exit ("Don't Save") returns to the Space Center.
- `ai-VAB-2-part.png`: the real launch pad (water tower, fuel tanks, pipes), KSC grass and trees, Mun in the sky; the pod
  hangs at the stock spawn height straight above the pad centre. No VAB building.
- `ai-SPH-2-part.png`: the runway threshold markings under the cockpit, aligned with the runway; grass, hills.
- The building's renderers live in the additive scenes `VABscenery`/`SPHscenery` and the upgrade-level interior
  (`VABmodern`/`SPHmodern`, loaded later); all renderers of every scene other than the editor scene and
  DontDestroyOnLoad are switched off for the first 20 s.

## Open issues
1. The save's time was night at the KSC: black sky (galaxy cube is on, but no atmosphere glow at night); untested by day.
   Sun light is on (SetSpaceCentre); the editor's own lights still light the world near the craft.
2. Depth: the craft is always drawn over the world (editor camera clears depth). Matching near/far of the flight cameras
   to the editor camera (same pose relative to the content) would allow a shared depth buffer.
3. The editor camera's bounds/colliders are still the building's (camera limits, floor collider); site switching, the
   free-standing mode, launch providers: later milestones.
4. Planetarium is unpaused (SetSpaceCentre) while editing; the stock editor pauses it.

## Lighting, black ground, depth (run 2026-12-06 17:05-17:20, `runs/20261206-1705*`..`1714*` and the night run after)

Evidence (dev-driver `AiDiag`: lights, sun elevation, ray hits under the black areas, per-camera rendering path):
- **The save is not at night.** Sun elevation at the KSC (dot of sun direction and local up) is 0.96, i.e. near noon. The
  Space Center scene of the same save is in daylight.
- **Lighting was the building's, not the Sun's.** `Sun.Instance.sunLight` ("SunLight") is enabled by SetSpaceCentre but is
  off again a frame later in the editor scene (logged `en False`), and RenderSettings.sun was the VAB's "Shadow Light"; the
  VAB/SPH interior's ~60 lights (indoor spots, window lights, "SpotlightSun") were still on and lit the terrain. The editor's
  RenderSettings also differ from the Space Center's (logged there: fog off, skybox none, sun = SunLight; editor: fog on,
  skybox "Sunny3 Skybox").
  Fix: the building scenes' Lights are switched off with their renderers; before every camera render (`Camera.onPreCull`)
  the Sun light is kept on, RenderSettings.sun = SunLight, fog off, no skybox (restored on exit). Result: sun lighting
  and shadows in the editor (`ai-VAB-2-part.png`, `ai-SPH-2-part.png` of run 171422).
- **Black ground = Parallax, not missing PQS.** Rays from the flight camera through the black areas hit
  `localSpace/PQStorage/Kerbin Zn...` quads, enabled and visible, shader `Custom/Parallax`, ~10 m under the pad ground
  collider. The quads are there; they draw black. The shipyard-dev instance has Parallax Continued, Scatterer, EVE,
  Deferred and Kopernicus installed. Decompiled ParallaxContinued: its managers destroy themselves unless
  `HighLogic.LoadedScene` is FLIGHT/TRACKSTATION/SPACECENTER (e.g. `Awake: if (scene != 7 && scene != 8) Destroy(this)`),
  so in the EDITOR scene the near (high-detail) Parallax terrain has no textures/params and renders black; far terrain
  (low-detail path) looks right.
- **Black sky = Scatterer.** Scatterer replaces the stock atmosphere and its scene gate is FLIGHT/SPACECENTER/TRACKSTATION/
  MAINMENU; in the editor scene nothing draws the sky. Its tonemapping is also missing, which is why the editor terrain is
  brighter/whiter than the Space Center view.
- Both are visual mods: out of scope per PLAN §15 for now. Making them work needs either a compatibility shim per mod
  (start their scene managers in the editor) or a test instance without visual mods to confirm the stock look. Not done.

Depth: the editor camera now keeps the flight camera's depth (clearFlags Nothing) and takes Camera 00's near/far
(0.21 / 750000) every frame (restored on exit); both cameras have the same pose and FoV, so their depth buffers agree.
The parts still render correctly; occlusion of a part by a world object was NOT checked in a screenshot yet (no test
places a part behind a building).

Night test: flag `shipyard-dev-immersive-night` (dev only) steps UT by hours at the Space Center and keeps the lowest sun.

Screens (all CHECK ok, no CHECK-FAILED): day `runs/20261206-171422/shots/ai-{VAB,SPH}-2-part.png`, night
`runs/20261206-171824/shots/ai-{VAB,SPH}-2-part.png` (+ `ai-*-0-ksc.png` for the Space Center view of the same time).
Still wrong, compared with the Space Center view:
1. Near terrain black (Parallax) and no sky/atmosphere (Scatterer): see above. By day the sky is black.
2. Night: the editor view is much brighter than the Space Center at night (sun intensity 0, same flat ambient 0.243 in both
   scenes; the Space Center's darkness comes from Scatterer/EVE post-processing that isn't running). Stars and the galaxy
   now show at night. By day the terrain is brighter/whiter than the Space Center (no Scatterer tonemapping).
3. Shared depth not yet verified with an occluding object.
4. The SPH interior's colliders (e.g. `ShadowPlane`, layer 0) are still there; editor raycasts hit them.
Next step suggestion: confirm the stock look in an instance without visual mods, then decide on per-mod shims.

## Visual mods run as at the Space Center (run 2026-12-06 17:35-17:50, `runs/20261206-173933` day, `-174321` night, `-174729` first frames)

Gates found (decompiled): Parallax `ParallaxGUI.Awake` destroys itself unless FLIGHT/TRACKSTATION; `RuntimeOperations` (feeds
`_PlanetOrigin`, `_TerrainShaderOffset`, camera data, quad range checks) is a `FlightAndKSC` addon, so never started in the
editor (this was the black near terrain); its `MainCamera` is `Camera.main` (the editor camera). Scatterer (`EveryScene`)
activates in `Awake` only for FLIGHT/SPACECENTER/TRACKSTATION/MAINMENU and keeps a static singleton. EVE `GlobalEVEManager`
(`EveryScene`) sets up the managers whose `SceneLoad == HighLogic.LoadedScene`. Deferred `KSCReflectionProbe` is `SpaceCentre`.

Fix (`src/KSPShipyard/ImmersiveVisualMods.cs`, started from ImmersiveEditorWorld.Enable, stopped in OnDestroy):
- Transpiler on every method of the listed assemblies (KSPSHIPYARD_SETTINGS `immersiveVisualMod`, default Scatterer,
  ParallaxContinued, Deferred and the EVE dlls) that reads `HighLogic.LoadedScene` (ldsfld/ldsflda) or `Camera.main`: they
  read SPACECENTER and the flight main camera while immersive. KSP and every other mod still read EDITOR.
- Their non-once KSPAddons that AddonLoader starts for SpaceCentre are started in the editor scene; editor-scene instances of
  every-scene addons are replaced (destroyed, stale static singleton fields nulled, recreated). They go with the scene.
Result: day VAB/SPH match the Space Center (blue Scatterer sky, ocean, Parallax grass/scatter, same brightness); night matches
(dark, stars); Exit back to the Space Center renders as before. No CHECK-FAILED.

Leftover edits of the stopped agent: kept (scenery colliders off; VAB depth-test shot). It had also disabled the visual mods
in shipyard-dev's mods.lock.json (forbidden); restored from the backup.

First frame (user item 1): scenery renderers/lights/colliders and sceneryCam are now hidden every frame from the editor's
first frame (no VAB/SPH building shown, `ai-VAB-0c-active.png`). STILL OPEN: for the first ~1-2 s after the world appears the
near terrain and sky are black while Scatterer (Init after 5 fixed frames) and Parallax quads initialise, and before Enable the
view shows parts only. Next: keep KSP's loading screen (or LoadingCover) up from scene load until Scatterer.Instance is
initialised and Parallax has run a frame, and enable the world earlier (before EditorDriver's first rendered frame).
Also seen: a bright flare sprite on the pad water tower in the editor views (also present before this change; not in SC view).
EVE clouds are not visible near the horizon in the editor views (SC shows a few); not investigated.

## First frame is the finished view; EVE clouds (run 2026-12-06 18:01, `runs/20261206-180117`)

- KSP's loading screen (LoadingBufferMask) is held over the editor scene load: armed on `onGameSceneLoadRequested(EDITOR)`,
  a Harmony prefix skips `LoadingBufferMask.Hide` while held (max 30 s). `ImmersiveEditorWorld` releases it once the world is
  shown and Scatterer (`coreInitiated` + the body's `ScattererCelestialBody.active`) and Parallax (`RuntimeOperations` running,
  `EventHandler.currentParallaxBody` set) report ready for 15 frames with no >0.3 s hitch (`ImmersiveVisualMods.ModsReady`).
  The building, the late world switch-on, the black Scatterer/Parallax frames and the camera move all happen under it.
  Released ~9-10 s after the click (23 frames after the world is shown).
- EVE clouds: `Atmosphere.CloudsPQS` disables itself in its `onGameSceneLoadRequested` handler for any scene but
  SC/FLIGHT/TS/MAINMENU. `ImmersiveVisualMods.Start` now calls its `SceneLoaded(SPACECENTER)`; clouds show in VAB and SPH.
- Driver: `ai-<F>-0f-NNN.png`, every 6th frame for 5 s from the moment the loading screen drops. Looked at all: no building,
  no black terrain/sky, no camera jump, clouds present. Exit by real click still returns to the Space Center.
- Still visible: the part-list panel on the very first frame is briefly drawn unfilled (stock UI populating); the water-tower
  flare sprite on the pad (as before).

## Site switching (run 2026-12-06 18:27, `runs/20261206-182736`)

- `ImmersiveEditorWorld.LateUpdate` watches `EditorLogic.fetch.launchSiteName` (the stock picker's toggle calls
  `EditorDriver.setLaunchSite`, which sets it). On a change `SwitchSite` shows KSP's loading screen and holds it
  (`ImmersiveEditor.HoldLoadingScreenNow`, same Hide prefix as the scene load), waits two frames, takes the new site's spawn
  transform (`SpawnTransform`: SpaceCenterFacility spawn point, else `PSystemSetup.GetLaunchSite`), moves the floating origin
  there; `Pose` then puts the FlightCamera (the PQS target since SetSpaceCentre) at the new site. Release uses the same
  readiness wait as the scene load (`WaitReadyThenRelease`), with at least 2 s. The editor floor and craft are untouched.
- Sites offered in shipyard-dev (sandbox, Making History installed): VAB only `LaunchPad` (EditorDriver.ValidLaunchSites;
  Desert/Woomerang pads not offered); SPH `Runway`, `Island_Airfield`.
- Driver (`AiSwitchSites` in devdriver/Immersive.cs): real cursor moves onto the picker's `LaunchSitesHoverArea` (the panel
  slides down), real click on the site's toggle, every 6th frame shot. Hold ~3 s per switch, no black frame under it,
  root part stays at the same editor position, Exit still works. No CHECK-FAILED.
- Runway -> Island -> Runway: back on the Runway the view is identical to before (`ai-SPH-site-Runway-final.png`).
- STILL WRONG at Island_Airfield (`ai-SPH-site-Island_Airfield-final.png`): the camera sees a grassy hillside with the
  whole lower half of the view black (a large flat black surface under the craft, no runway visible). The spawn transform's
  forward logged as (0,1,0) (fallback heading used). Not yet diagnosed; candidates: the Island airfield PQSCity2 model not
  activated/lit (its LOD/`OnSetup` keyed to the Space Center camera), Scatterer ocean or Parallax near quads not re-targeted
  after a large origin jump (try `FloatingOrigin.ResetOffset`/PQS `ForceStart`/Scatterer body re-init), or a wrong spawn
  height. Next: log PQSCity2 state + a flight-camera raycast at the island, and compare with launching to the island in stock.

### Island_Airfield and the Making History pads (run 2026-12-06 18:36, `runs/20261206-183609`)

- **Island black ground is not ours.** A stock launch (immersive off, `FlightDriver.StartWithNewLaunch` to
  `Island_Airfield`, `ai-ref-Island_Airfield-flight.png`) shows the same flat black ground under the craft in flight.
  The black surface is the island's own PQSCity model (`IslandAirfield/model_island_ap_exterior_v41/..._v46_ground`,
  shader KSP/Scenery/Diffuse, texture `ksc_exterior_terrain_tile_01`, layer 15): flight-camera rays hit its
  `_ground_collider` at 42-74 m, Parallax terrain behind it. In the editor and in flight the model has the same
  position relative to the spawn point (154, -121, 207), is active and enabled with the same material, texture and colour.
  So the editor renders the island exactly as flight does in this instance; the black comes from an installed mod
  combination (KSC runway models with the same shader render fine; the island ground's material is an "(Instance)",
  so something rewrites it — candidates: Kopernicus/Parallax KSC ground texture replacement, Deferred). Not changed (mods
  are off limits). Spawn: Island_Airfield is a LaunchSite (no SpaceCenterFacility), its spawn transform's forward is the
  site's up, so `SiteFrame` uses the spawn transform's up projected on the horizon — same path as LaunchPad.
- **VAB Desert/Woomerang pads:** stock hides them because the test save has the difficulty option
  `AllowOtherLaunchSites = False` (`EditorDriver.setupValidLaunchSites` adds `makinghistory_assets` sites only when
  `OtherLaunchSitesValid()`, which checks that option). Stock would not offer them either. With the option set true by
  the driver, the VAB picker offers `LaunchPad, Woomerang_Launch_Site, Desert_Launch_Site` and the SPH also
  `Desert_Airfield`; real-click switches to all of them work (`ai-VAB-site-*-final.png`, `ai-SPH-site-Desert_Airfield-final.png`),
  Woomerang shows local night (correct for its longitude). Exit still works; no CHECK-FAILED.
- Gap: the stock in-flight references for Desert/Woomerang (`ai-ref-*-flight.png`) were taken while KSP's loading
  screen was still up (12 s wait too short for Making History sites); retake with a wait on `FlightGlobals.ready` and
  the loading screen gone.
- Driver: flag `shipyard-dev-immersive-ref` runs the stock reference launches first; `AiSiteDump` logs the site model.

### Stock placement at every site (run 2026-12-06 18:49, `runs/20261206-184948`, run cut short; editor pass incomplete)

- Stock (`FlightDriver.Start` + `ShipConstruction.PutShipToGround`): craft keeps its editor coordinates, editor origin on the
  spawn transform, rotated by the spawn transform's rotation; a Making History mobile pad (PQSCity2) is first positioned
  (`positionMobileLaunchPad.OnScenerySettingChanged`, `pqsCity2.Reset`, `Orientate`). `SpawnTransform` now does the same
  preparation, `SiteFrame` is `spawn.rotation`, editor floor x/z = 0. Reference logs: root in spawn coords is (0, ~1.7, 0),
  rot (0,0,0) at LaunchPad, Runway, Island, Desert pad/airfield; Woomerang y 7.3; Crater -11.4, MahiMahi -7.0, Cove -3.1,
  GlacierLake -5.1 (these may be perturbed by the driver calling SpawnTransform in flight, which re-orients the pad; check).
- Stock-discovered sites: `LaunchSite.requiresPOIVisit` + `ProgressTracking.NodeComplete(poiName)`; driver `AiUnlockSites`
  completes the POI node (Crater, MahiMahi, Cove, GlacierLake) and saves.
- Open: editor shots for every site not yet looked at; vertical offset (editor root y 10 vs stock lowest point on spawn);
  Island black ground must be re-checked against the new settled reference shot.

### Spawn point alignment (run 2026-12-06 19:19)

- Geometry was already right: the editor root is at (0, 15, 0) in spawn-transform coordinates at LaunchPad, Desert and Woomerang
  (horizontal offset 0.00 m), and the pad grid centre is at x/z ~0.03 m of the spawn transform in both editor and flight.
- The sideways offset was the editor camera's off-centre projection (lens shift m02 = -0.1, 128 px at 2560 wide, keeping the view
  centre clear of the parts panel). The flight cameras drew the world without it, so the world was shifted against the craft. Pose
  now gives the flight cameras the editor camera's m02/m12 each frame (reset on exit).
- Driver: flag file `shipyard-dev-immersive-sites` (comma list) limits refs and site switches and skips the SPH; refs now run after
  the VAB and add `ai-ref-<site>-editorview` and `-editorview-heightmatched` shots from the editor camera's pose.

## Switch-editor button and the water-tower flare (runs 2026-12-06 19:52-20:39, final `runs/20261206-203514` day, `-203050` night)

- **Switch editor (VAB <-> SPH) went black.** The stock button does not reload the editor scene: `EditorDriver.initEditor`
  unloads the building scenes and loads the other ones additively (`SPHscenery`, `SPHmodern` ...). Each additive load fires
  `PSystemSetup.OnLevelLoaded` with the building scene's own build index (logged 10, 11, 14, 17), which PSystemSetup treats as
  a scene without planet: ScaledSpace, Camera 00 and the PQS were switched off (log: "Unload requested: Kerbin",
  "'Camera ScaledSpace' is inactive"). AddonLoader also started a second set of every-scene addons (Scatterer, EVE).
  Fix (`ImmersiveEditor.cs`): a prefix on `EditorDriver.SwitchEditor` holds KSP's loading screen; a postfix on
  `PSystemSetup.OnLevelLoaded` switches the world on again while immersive (`WorldOn`: SetSpaceCentre, facility levels, Sun,
  floating origin back on the site); `onEditorRestart` (fired once the new building is in) hides the new building, its lights,
  colliders and sceneryCam, takes the new editor floor, restarts the visual mods for the Space Center and moves the world to the
  new editor's default site (`EditorLogic.launchSiteName`), then releases the loading screen with the usual readiness wait.
  Test: flag `shipyard-dev-immersive-switch` (VAB only): real clicks on `switchEditorBtn` VAB -> SPH -> VAB; checks the world
  shows Runway / LaunchPad; shots `ai-switch-{SPH,VAB}-{final,late}`.
- **Water-tower flare.** It is the KSC night light billboard `ksp_pad_waterTower/model_runway_new_fx_flare_wide_02`
  (layer 15, shader MaskedTexture, parent has `DayNightGameObjectSwitch`). Two faults:
  1. *Shown by day*: `DayNightGameObjectSwitch.Update` only runs in FLIGHT/SPACECENTER; in the editor the respawned facility
     keeps the prefab state (on). Its `Update` now gets the visual-mod transpiler (reads SPACECENTER while immersive): off by
     day, on at night, as at the Space Center and in flight.
  2. *Wrong spot* (128 px left of the lamp, exactly the editor lens shift): Unity draws transparent objects with
     `Camera.nonJitteredProjectionMatrix`, which assigning `projectionMatrix` left unshifted. `LensShift` sets both, and
     `OnCameraPreCull` re-applies it when something reset a flight camera's projection before its render (seen in the log).
  Its pad-local position was identical in the Space Center, the editor and flight (-51.2, 30.8, -50.9).
  Night shot `runs/20261206-203050/shots/ai-VAB-2-part.png`: flare on the dome front, as in `ai-ref-LaunchPad-flight.png`.
- **Hazy sky / white ocean patches after a switch: fixed (run 2026-12-06 20:54, `runs/20261206-205440`).** Cause: each additive
  building load runs `AddonLoader.StartAddons(EDITOR)`, which started Scatterer and EVE again; with the transpiler their Awake reads
  SPACECENTER, so the second Scatterer ran its full set-up despite its "Destroying duplicate instance" path (it only
  `Destroy(this)`s, then still inits the body manager and later runs its OnDestroy cleanup with `isActive`), and a second
  `GlobalEVEManager` set up the cloud managers again; `Restart` then also stopped and re-created the whole set. Fix: a prefix on
  `AddonLoader.StartAddon` skips every type of the visual-mod assemblies while `ImmersiveVisualMods.Presenting`
  (`AddonLoaderSkipVisualModsWhilePresenting`), and `Restart` no longer stops/starts the visual mods (they live in the editor scene
  and survive the building swap). Driver now does two round trips (`ai-switch-*`, `ai-switch2-*`): VAB after one and two round
  trips (`ai-switch-VAB-late.png`, `ai-switch2-VAB-late.png`) match the first open (`ai-VAB-2-part.png`): blue ocean, clear sky.

## Part lighting and launch clamps (run 2026-12-06 22:59, flag `shipyard-dev-immersive-kx`: Kerbal X loaded in the VAB)
- **Washed-out parts.** Only one light reaches the parts (SunLight, mask includes layer 0); no building/editor light is left on.
  Scatterer tints and dims the Sun light per camera (`SunlightModulatorCameraRenderingHook`: modulated colour on OnPreCull,
  original back on OnPostRender) and puts that hook only on the flight cameras. In flight those cameras draw the parts; here
  the editor camera draws them afterwards and got the raw white Sun (worst with a low, reddened sun; looked right before the
  visual mods ran in the editor). Fix: the same hook on the editor camera while immersive (removed on exit).
- **Launch clamp towers missing.** ReStock replaces LaunchClamp with `ModuleRestockLaunchClamp`, which in the editor turns the
  girder renderer off and draws it with `Graphics.DrawMeshInstanced`; that draw does not show here. Fix: each clamp is switched
  to ReStock's own non-instancing fallback (`instancingEnabled = false`, girder renderer on), which builds the girder mesh as in
  flight. Shots `ai-kx-1/2`: towers reach the pad.

## Low-sun part lighting and craft loading (run 2026-12-06 23:25, `runs/20261206-232509`, flag `shipyard-dev-immersive-light`)
- **The Scatterer hook (d585dbc) was not the cause.** Measured at every camera's render (devdriver/ImmersiveLight.cs, a copy of
  the ManualTest save, UT moved to a low morning sun, elevation dot 0.137): the editor camera already saw the same Sun colour
  (0.925,0.845,0.703), intensity 0.9, ambient (0.243,0.251,0.255) and rendering path (Deferred) as flight's Camera 00. Reflection
  probes differ (the editor parts blend Deferred's VAB/SPH probe and its KSC probe, flight uses the camera pivot's probe), but
  switching the VAB/SPH probe off changed nothing visible.
- **Root cause: Sun direction.** The parts are in editor axes and the world in site axes (world = spawn.rotation * editor; at the
  pad site up is (-0.8,0,0.6) in world, editor up is (0,1,0)). The editor camera lit the parts with the Sun's world direction, so
  the craft was lit from the wrong side: with the low sun behind the craft it came out front-lit, golden-white (in flight the
  facing side is in shade). Fix: for the editor camera's render (Camera.onPreCull -> onPostRender) the Sun light is rotated by
  inverse(spawn.rotation), then restored.
- Shots: `lt-A-editor.png` (fix, grey back-lit craft) vs `lt-ref-flight.png` (stock flight, same camera pose and time) match;
  `lt-B-editor-worldsun.png` (dev switch `DebugWorldSun`, old behaviour) shows the golden wash of the user's screenshots.
- **Loading screen on craft load.** Stock EditorLogic loads a craft (and New) through `StartEditor(isRestart: true)`, which fires
  `onEditorRestart`; our Restart held KSP's loading screen. Restart now runs only when `EditorDriver.editorFacility` changed (the
  VAB <-> SPH switch, which keeps its hold); first open keeps its hold. Real clicks on Load, the Kerbal X entry and the dialog's
  Load button: 0 of ~265 frames show the loading screen (CHECK ok, twice per run).

## §16 notes: craft sites without a flight visit (run 2026-12-07 01:14, `runs/20261207-011424`, flag `shipyard-dev-sites-fresh`)

Bug: in ManualTest neither craft was in the VAB launch-site list. Two causes:
- `siteValid` was only written while the vessel was loaded in flight. The pad had no `ModuleConstructionSite` node at all
  (saved before the module existed), so `CraftSites.All` skipped it.
- After the user flew to the dock it *was* in `EditorDriver.ValidLaunchSites` (log 01:04:07), but the editor was empty:
  stock `EditorLogic.UpdateUI` hides `launchSiteSelector` while `EditorLogic_rootPartMode` locks EDITOR_LAUNCH, so the
  list could not be opened until a part was placed.

Fix:
- `CraftSites.All` now looks at every part with a `ModuleConstructionSite` node, a `ModuleBuildPad` node, or a prefab that
  has the module. When the node has a `siteState`, the flight check has run, so the stored `siteValid` is used. Otherwise
  (no node, or the check never ran) `CraftSites.UnloadedValid` evaluates the ProtoVessel:
  - The build mode comes from the situation, as `BuildAreaCollector.ModeFor` does (landed, splashed or prelaunch:
    Ground; orbiting, sub-orbital or escaping: Orbital; otherwise none, which is invalid). Any saved Flood marker makes it
    Flood, which defaults to valid.
  - A site part with no markers or pads on the vessel counts on its own, like a flag.
  - Otherwise some build pad on the vessel must be saved with `markerType` equal to the mode. If the pad has a
    `deployAnimation`, its saved `ModuleAnimateGeneric.animTime` must be at least 0.99.
  - Defaults, because these checks need the loaded vessel: each pad's own area counts as valid (pads are authored
    surfaces), placed markers and nearby ground lamps are not counted, and part-switched area transforms are assumed
    shown. The next flight visit writes the real result, and that result then takes precedence.
- In the always-immersive editor, `EditorSiteTabWhileEmpty` keeps the launch-site tab shown when `EditorLogic_rootPartMode`
  is the only lock on EDITOR_LAUNCH, so the site can be chosen before the first part. It is a transpiler that replaces
  the selector's `SetActive` call. A postfix that re-enabled the tab after stock hid it disabled it on every UpdateUI,
  which stopped the panel's slide coroutine half-way and left the panel stuck.

Verified on a fresh copy of ManualTest, opened straight into the VAB with no flight visit and an empty editor. The tab was
hovered with the real mouse, and the list was scrolled with the real wheel: "Minimus Launch Pad - Alpha" and "Kerbin Ship
Yard - Alpha" are both listed (`sf-vab-both-listed.png`). Picking the pad with a real click moved the world to Minmus
(`sf-vab-pad.png`).

## Dock launch: launch clamps were the cause (runs 2026-12-07 04:11 `runs/20261207-041155`, 04:16 `runs/20261207-041631`)

- With the clamps stripped (flag `shipyard-dev-site-noclamps`) Kerbal X spawned intact at the dock (70/70 parts) and stayed
  put. Stock `LaunchClamp.OnVesselUnpack` adds a world-fixed joint even off the ground, so in orbit the clamps anchor to space
  as stock unpacks the craft and tear it apart (the ~25 force-0 breaks).
- Fix: at an orbital site the clamps and everything attached below them are left off the craft and out of the cost, as stock
  Making History does for a craft that starts in orbit (`EditorLogic.MissionCheckLaunchClamps`); the player gets a screen
  message. (EL instead swaps in its own extending clamp; we have no such module, so stock's precedent wins.)
- Dock: 70 parts, max move 0.91 m, rel speed 0.06 m/s over 15 s, Valentina moved over. Pad unchanged: 73 parts with clamps,
  LANDED, stable. Remaining joint-break log lines are only landingLeg1-2 suspension joints (also on the stable pad).

## SPH launch at a flag site (run 2026-12-07 05:35, `runs/20261207-053501`, flag `shipyard-dev-site-flagrun`)

- **Rotation was not the cause.** The SPH places a root part with its up along the hangar's +Z (a plane's nose), and the flag's
  frame maps editor axes 1:1 onto the flag (part up = up, part +Z = SPH forward), so the E42's nose already lay along the arrow
  at spawn (earlier log: root up (0,1,0) = arrow (0,1,0); at KSC body up is (-0.8,0,0.6), so world +Y is horizontal, north;
  the arrow mesh is drawn along the frame's +Z, measured 0.0 deg from the frame arrow, 90.1 deg from body up).
- **Cause: the editor pose floats.** The E42's lowest collider was 9.7 m above the editor floor; keeping the editor pose dropped
  it 9.7 m onto its gear, which broke and rolled it onto the pad hardware. Fix: on the ground a craft without launch clamps is
  lowered (or raised) so its lowest collider is the stock clearance above the ground under it (frame plane, the site's
  colliders, terrain), as stock PutShipToGround does; with clamps the editor pose is kept (raise only).
- **Flag editor in flight.** The flag has no control, and stock locks every part-menu field (TWEAKABLES) of an uncontrolled
  active vessel, even with requireFullControl off: the Editor chooser did nothing in flight. In flight it is now a part-menu
  button ("Editor: VAB" / "Editor: SPH"); the editor keeps the chooser.
- Test: the flag is placed from the SPH (stood upright) onto the runway; Kerbal X at the flag (VAB), then a real click on the
  flag's "Editor" button, then E42 at the flag (SPH): lowered 9.34 m, nose 0.9 deg from the arrow, elevation -0.1 deg, 48/48
  parts, max move 0.03 m over 15 s. Minimus pad and the VAB flag launch still stable (73/73 parts).

## WasdEditorCameraContinued compatibility

Tested with WasdEditorCameraContinued 0.7.3.3 (linuxgurugamer, KSP 1.12; needs ToolbarController and ClickThroughBlocker).
It does not replace the editor camera: it disables VABCamera/SPHCamera and writes the same `Main Camera` transform in its own
LateUpdate (position, yaw/pitch). FOV and near/far planes are left alone. Key 5 toggles back to the stock camera.

- **One-frame lag (fixed).** Pose() ran in our LateUpdate, which came before WASD's, so while flying the world was drawn one
  frame behind the parts (measured at render time: 0.6 m with WASD/QE, ~1 deg with mouse look; 0 with the stock camera). The
  flight cameras (and ScaledCamera/galaxy rotation) are now posed again before the frame's first camera renders.
- **Editor floor (fixed).** WASD writes its own movement box into `EditorBounds.constructionBounds` when its camera is switched
  off (VAB floor 0.8 m, SPH 1.4 m instead of 0) and a zero box while it carries a part. The editor floor (world line-up after a
  VAB/SPH switch, craft-site launch FloorY) now comes from the building's stock value, kept when EditorBounds wakes.
- **Camera limits (for the planned camera-limits work).** With WASD on, the camera position is clamped to WASD's own hangar
  boxes (WASD_Settings.cfg BOUNDS, `enforceBounds = true`): VAB -28.8..29.7 x 0.8..70 x -22.5..22.7, SPH -43.2..43 x
  1.4..30.3 x -56..56. Switching back to stock it also overwrites `cameraOffsetBounds` and `cameraMaxDistance` with that box.
  Any limits we set must be re-applied after its toggle, or WASD's bounds patched/extended from our side.
- Site switching, VAB <-> SPH switching (loading-screen hold) and the toggle work; WASD's camera stays on across the switch.
- Driver: flag `shipyard-dev-wasd` (devdriver/Wasd.cs), real keys/mouse, render-time alignment probe.
