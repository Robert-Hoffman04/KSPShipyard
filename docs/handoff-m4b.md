# M4b handoff

## State

Branch `main` builds, and `dotnet test` passes (38 tests). The dev-driver mapping in the `shipyard-dev` instance is commented out again.

### Runs

- **Latest full run:** `runs/20261124-133704`. It ran M4a's 5 cycles plus M4b, with 191 CHECKs ok and 2 failed. It stopped at the end of M4b because of the log-clean check (see Known bugs).
- **Earlier run:** `runs/20261124-132837`. Every M4b check passed except one log-clean check (TrackingFilters, now fixed). It is the source of the screenshots below.

## Done and verified in game (`runs/20261124-132837`, `runs/20261124-133704`)

- **Design rooted on the real port.**
  - The editor starts through KSP's `LOAD_FROM_FILE` from a one-part craft, a copy of the port part with the same variant.
  - The root is placed exactly on the real port part. Its meshes are hidden so the real port renders, and it is kept there every frame (undo rebuilds it).
  - Checks: rooted check, and parts at the port in the port frame.
  - Screenshot: `m4b-1-design-on-port.png` (FL-T400, 3 radial decouplers in radial symmetry, and a probe core on the real port in the live KSC world).
- **Parts placed with KSP's own code.** The driver uses KSP's own attach path: `OnPartListIconTap`, then attachment, then `createSymmetry` + `CheckSymPartsAttach`, then the FSM `on_partAttached` event.
- **Root lock.** The root can't be picked, deleted or re-rooted, and New is blocked. Load is blocked except Merge.
- **Area check.**
  - Inside: Begin is enabled.
  - Outside: a part moved 9 m sideways turns red, and Begin is disabled with the reason shown. Pressing Begin creates no job.
  - Moving it back re-enables Begin.
  - Screenshot: `m4b-2-area-outside.png`.
- **Cost panel.**
  - A full FL-T400 costs 180 LF and 220 Ox; a half tank costs half.
  - Ore = dry mass / Ore density (tonnesPerTonne 1).
  - Contained ElectricCharge is costed.
  - Work and time match the formula.
  - Screenshot: `m4b-3-cost-panel.png`.
- **The editor's own staging list.** The editor StageManager runs while hosted (flight's is set aside and restored), and the decouplers show in it.
- **Editor-mode part menus.** These work through an "editor scope": HighLogic scene flags are switched only inside Part lifecycle methods of design parts, `UIPartActionController`/`UIPartActionWindow`, and the editor StageManager. The tank's menu shows editor resource sliders.
- Screenshot for staging and part menus: `m4b-4-staging-and-part-menu.png`.
- **VAB/SPH switch per port.** It sets the port's style, closes, and reopens in SPH with the design kept, staying frozen throughout. Screenshot: `m4b-5-sph-style.png`.
- **Save while open.** The scenario's `OPEN_DESIGN` node holds the proxy-relative design.
- **Load reopens the design view.** Loading that save re-freezes the game and reopens the design view (same parts, same place, symmetry, SPH style). Screenshot: `m4b-7-reopened-after-load.png`.
- **Exit closes in place.**
  - Flight globals and render state are identical to before.
  - Nothing is taken, and no design parts are left over.
  - Screenshot: `m4b-6-after-exit.png`.
- **Begin construction.**
  - The job is stored Pending, the editor closes, and the job is charged all-or-nothing vessel-wide. It becomes Running with a ledger equal to the cost.
  - The game unfreezes, Design craft here is no longer offered, and the job and ledger are in the save.
  - Screenshot: `m4b-8-after-begin.png`.
- **Old code removed.** DesignView, ShipyardEditor, EditorPatches, SceneSnapshot, SkyCapture, DesignScene, ModCompat, the snapshot settings, and the devdriver M3/M4 paths are gone.
- **Flight UI hidden systematically.**
  - Every UI object under MainCanvas, AppCanvas and ActionCanvas that existed before the editor loaded, plus every other root canvas, is made invisible. That covers navball, altimeter, staging, app launcher and vessel labels.
  - It uses a CanvasGroup at alpha 0 with raycasts off, and non-UI renderers off. Nothing is deactivated.
  - Everything is restored on close.
  - The dev-driver `UiCheck` lists the visible UI while open and fails on any flight object. In `runs/20261124-133704` it passed on open in all 5 M4a cycles and in M4b.

## Done but not verified

- `DestroyImmediate` fix for the flight-UI leak after the style switch (see Known bugs 1). It builds and is deployed, but has not been run.
- The StageManager instance is now handed back before the editor scene unloads. That fixed the StageTumbler NREs at close in run `133704` (none were logged there), but the run still failed for the other reasons below.

## Not started

- Overlap-warning tuning (Known bugs 3).
- Any orbital-mode M4b test. Only ground mode on the pad has been tested.

## Known bugs / open

1. **Flight UI leak after the style switch** (`133704`: MainCanvas/Flight and AppCanvas/ApplicationLauncher visible).
   - Cause: the old session removed its added CanvasGroup with a deferred `Destroy`, and the new session (same frame) captured that dying group.
   - Fixed with `DestroyImmediate`, but still needs a run.
2. **Crewed port menu missing "Control from Here" after M4b Exit** (`133704`, `PortMenuCheck` after exit).
   - It passed in `132837`, so this is probably a side effect of the switch-time leak (1) or of the editor scope. Re-run first.
   - If it persists, check `HighLogic.LoadedScene` after close (the EditorScope depth must be 0) and whether the vessel still has control.
3. **Overlap warning false positive.**
   - Every design part "overlaps" `ShipyardTestYard/Rockomax32.BW` (the yard's main tank under the port).
   - The world boxes come from the mesh bounds of each part's enabled MeshRenderers. The tank's bounds probably reach past the port.
   - Log the box extents, or use colliders instead of mesh bounds. It is a warning only and does not block Begin.
4. **Kopernicus asteroid spawner while frozen.** It fires while frozen, which is benign now that flight UI isn't deactivated.

## Next steps

1. Uncomment the dev-driver mapping (3 lines under "DEV DRIVER DISABLED ...").
2. Run `tools/launch-test.sh --wait '\[KSPShipyardDev\] (done|FAIL)' 40`.
3. Expect bugs 1 and 2 to be gone. Fix 3. Get to 0 CHECK-FAILED and `done`.
4. Look at all the `m4a-*` and `m4b-*` shots. Then commit, re-comment the mapping, and update the README.

## Gotchas

- **Style switch timing.** The switch closes and reopens in the same frame, so `EditorHost.Hosting` never goes false. Wait for a new `DesignSession.Instance` instead.
  - The old runner's `OnDestroy` runs after the new session started; it must check `runner == this`, or it tears down the new session (which caused the VAB scenery load).
- **Attach timing.** EditorLogic's place state recomputes `attachment` from the mouse every frame. Set the attachment and fire `on_partAttached` in the same frame, and fill `cPartAttachments` via `CheckSymPartsAttach`.
- **Silent waits.** The launch-test stall detector kills runs that are quiet for 90 s, so every driver wait must log.
- **Don't deactivate flight UI.** Its scripts keep running and error on StartCoroutine. Hide it visually instead.
- **Flight colliders are off while hosted.** All loaded vessels' colliders are disabled so editor picking and surface attach only find design parts. They are restored before unpause.
- **EditorBounds frames.** `constructionBounds` is used in world space (centred on the port). The camera fields are in editor space (the frame).
- **Root pose is applied after load.** The design is saved proxy-relative (root at the origin). The root pose is set after load, and the children follow through the transform parenting.

## M4c open items

- Stock variants, B9PartSwitch and TweakScale in the hosted editor (editor scope may need widening to the PartModule events and fields that mods check).
- Loading craft and subassemblies onto the port (Merge is allowed; plain Load is blocked).
