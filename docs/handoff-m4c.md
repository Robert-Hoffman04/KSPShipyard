# M4c handoff (work in progress)

Stopped at a stable point on request. Code builds, `dotnet test` passes (38/38). No full run with 0 failed checks yet.
Last in-game runs: `runs/20261124-141740` (M4c only, M4a/M4b skipped by flag files, since removed) and
`runs/20261124-140325` (M4a only, before the M4c changes).

## Status per item

| Item | Status |
|---|---|
| Stock variants (switch in part menu, mass and cost) | **Verified in game** (141740): RV-1X 5-horn via the PAW variant selector, design dry mass +0.00125 t, part cost +5, `selectedVariant = 5Horn` survives Begin into the job's design. |
| TweakScale | **Verified in game** (141740): PAW scale control "smaller" -> 0.9375 m, tank resources, dry mass and cost panel follow, `currentScale` survives Begin. Needed: editor addons started (below), editor scope on Part/PartModule Awake, and TWEAKABLES removed from the host's flight input lock (it blocked every PAW button/slider that checks `TWEAKABLES` -- also a real usability bug for users). |
| B9PartSwitch | **Not working yet.** Addon `PrefabManagerEditor` now starts, but it adds its `UI_SubtypeSelector` prefab to flight's `UIPartActionController.fieldPrefabs` after that controller's `Start` already ran `SetupItemControls`, so the PAW logs "ItemPrefab for control type 'UI_SubtypeSelector' not found" (100x) and shows no selector. Next step: snapshot `fieldPrefabs` before `StartEditorAddons`, after the addon's Start (1-2 frames) call KSP's private `UIPartActionController.SetupItemControls()` via reflection; on close restore the list and call it again. Test part: `devdriver/GameData/KSPShipyardDevTestParts.cfg` (`KSPShipyardTest.B9Tank`, MM clone of FL-T100, deployed to KSPShipyardDev only). |
| Load/Merge craft | **Done, test incomplete.** Plain Load is refused (existing `AllowLoad` patch) and Merge is allowed. The dev-driver test failed because `loadBtn` first shows stock's "unsaved changes" PopupDialog (`LoadCraft`); next step: in M4c.cs press its third button ("don't save" -> `onLoadConfirm`) before looking for `CraftBrowserDialog`. |
| Subassembly | **Verified in game** (141740): `ShipConstruction.LoadTemplate` + `EditorLogic.OnPartListIconTap(ShipTemplate)`, held and surface-attached, 2 parts added. |
| deltaTime audit | **Done, not separately verified**: `PatchDeltaTime` now also covers UIPanelTweener, UIHoverSlidePanel, EditorPartIcon, UITreeView, StageManager/StageGroup/StageIcon, PartListTooltip, InventoryPartListTooltipController, UITransitionBase, Highlighting.Highlighter, FuelFlowOverlay, iTween. PanelCheck/UiCheck still pass. |
| Stale "Can't begin construction" message | **Verified in game** (141740): message kept as `DesignSession.RefusalMessage`, removed by `Check()` once the block reasons change. |
| Sepia tint | **Confirmed artifact, not fixed.** Same game time: flight (and paused flight) mean colour b/r ~1.0, hosted b/r 0.64. RenderSettings, ambient, fog, lights, shadow settings and camera components are identical (only extra: editor "PartList Light", layer 25; disabling it changes nothing). Disabling any single flight-camera component, FlightCamera enabled, editor roots off: no fix. Scatterer's sunlight modulator hooks shift it only slightly (0.64 -> 0.72). Next suspects: Scatterer local scattering container / SkyNode uniforms, EVE/volumetric clouds (disabling `DeferredRaymarchedVolumetricCloudsRenderer` changes flight but not hosted -> clouds not updating while hosted), anything updated in `Update` that stops (e.g. via EditorScope/our patches). Tool: `TintProbe` in devdriver/M4c.cs (logs mean colours). The M4c tint CHECK compares `EditorHost.RenderDump()` before/while open; it currently fails only because of the PartList Light -- exclude it, and add a pixel b/r check. |
| Kopernicus asteroid spawner | **Done, not yet verified**: `EditorHostPatches.PatchAsteroidSpawner` skips `DiscoverableObjects.UpdateAsteroid` while hosted (it runs on real time; a vessel spawned while hosted would also lose its persistent id on restore). The M4c check "no vessel appeared and time did not move" has a test bug: `utBefore` is taken before opening (game running); take it after open. |
| ApplicationLauncher (bottom-right buttons: Engineer's Report, Delta-V, KSPedia, mod buttons) | **Not started** (analysis only). Cause: M4b's `HideFlightUi` hides the `ApplicationLauncher` object (it is in the hidden list), and the launcher never runs its editor layout because the scene stays FLIGHT. Plan: don't hide the ApplicationLauncher child; after the editor scene's objects Start, call the launcher's private `StartupSequence()` inside `EditorHostPatches.EditorScope` (LoadedScene=EDITOR -> SpawnHorizontal at bottom right, editor spacers, `DetermineVisibilityOfAllApps` hides FLIGHT-only buttons, editor apps visible); after unloading on close call it again in flight context (SpawnVertical, flight visibility). Watch for duplicate buttons from flight apps on `onGUIApplicationLauncherReady`. Consider allowlisting `TweakScale.GUI.ToolbarSupport` (its VAB button). Dev checks to add: launcher visible in editor layout (!IsPositionedAtTop), expected stock buttons present, no FLIGHT-only buttons visible, Engineer's Report opens, flight layout/buttons restored after Exit; UiCheck must treat the launcher in editor mode as editor UI. |
| Full regression (M4a, M4b landed + orbit, M4c) with 0 failures | **Not done.** |

## Code changes (this session)
- `EditorHost`: `RenderDump()`; `EditorAddons` allowlist (B9 `PrefabManagerEditor`, TweakScale `TweakScaleHotKeys`, `GameEventEditorListener`) started by type name while hosted (destroyed with the other new flight roots on close); FlightLock no longer locks TWEAKABLES.
- `EditorHostPatches`: EditorScope widened to Part.Awake, PartModule.Awake, every `UIPartActionItem` subclass in all loaded assemblies, all EditorLogic instance methods; deltaTime audit; asteroid spawner hold.
- `DesignSession`: `Check()` runs in EditorScope (ModulePartVariants.GetModuleMass only counts the variant mass in the editor); stale refusal message cleared.
- `devdriver/M4c.cs` (runs after M4b; flags `shipyard-dev-skip-m4a/-m4b/-m4c` in the instance root skip parts), test cfg deployed by `tools/deploy.sh`.
- Gotchas: KSP part names turn `_` into `.` (`RCSblock.01.small`); the aerodynamic nose cone's node is `bottom01`.

## Mods added to shipyard-dev
Through the launcher's CKAN only: `kspvfs ckan install <instance.toml> B9PartSwitch TweakScale --game-version 1.12.5`, which also enabled dependencies KSP-Recall v0.5.0.3 and TweakScale-Redist v2.4.8.9 (B9PartSwitch v2.21.0.4, TweakScale v2.4.8.9). They are intended to stay (PLAN M4c: "added to shipyard-dev"); KSPShipyard uses them only as soft dependencies (type names looked up at runtime).

## state/GameData
`state/GameData/999_Scale_Redist.dll` (0 bytes) is the mount placeholder for the *current* TweakScale-Redist mapping (like `ModuleManager.4.2.3.dll`), not an orphan. If TweakScale is ever removed, delete that file.

## Dev driver mapping
Re-commented with the original "DEV DRIVER DISABLED" line. Uncomment before automated runs.
