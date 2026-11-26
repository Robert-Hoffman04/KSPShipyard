# Handoff: 0.1.11 markers on the stock work lamps (WIP, budget reached)

Done (committed as WIP, not shipped, not packaged, with-mod untouched and still on 0.1.10):
- `GameData/KSPShipyard/Parts/Marker/WorkLampMarkers.cfg`: `@PART[groundLight1|groundLight2]:HAS[!MODULE[ModuleBuildMarker]]:FOR[KSPShipyard]`
  adds ModuleBuildMarker (markerType None) and surface attach. Old names KSPShipyard_Marker / _GroundMarker / _OrbitalMarker
  are hidden `+PART[groundLight2]` clones (run after ReStock's 000_ReStock pass; ReStock blacklists Squad/Parts/Utility/Lights,
  so a MODEL pointing at Squad's light_07 would break under ReStock, hence clones), model turned 90° like the old part.
- Copied light_07.mu and textures, Marker.cfg, LegacyMarkers.cfg and the B9 variant sets removed. B9PartSwitch moved to
  "supports" in the netkan. ModuleBuildMarker: `markerType` is a persistent UI_ChooseOption (None/Ground/Orbital/Flood);
  no light colour cue any more (the code never touches ModuleLight colours, so the "alt-click copy loses the player's
  colour" bug can no longer come from KSPShipyard).
- PartAssetTests rewritten (no assets shipped, no asset paths, lamp patch and old names present). 56 unit tests pass.
- PLAN.md (design change recorded), README, CHANGELOG, version 0.1.11 (csproj and .version) updated.
- Devdriver: craft use groundLight1 (orbital, flood) and groundLight2 (ground, placed stakes); new suite BF14
  (`shipyard-dev-skip-bugfix14`): real-click Marker type cycle in the stock VAB, plus an 0.1.10-format craft with
  KSPShipyard_Marker (old B9 data) loading and making the orbital area.

Run (m4b, bugfix11, bugfix13, bugfix14, m8; others skipped): runs/20261126-145723, 223 ok, 14 failed:
- BF11 and BF13 (Flood, Scan Volume on the small lamp, wall-mounted, VAB, F5/F9, craft load and launch): all ok.
- BF14 type cycle by real clicks: ok (Scan Volume only on Flood). Old craft: build area from 6 old markers ok; the
  part-count check was a test bug (partInfo.name is "KSPShipyard.Marker"), fixed, not rerun.
- M8 placed ground marker: the spawned stand lamp node had no ModuleBuildMarker node (type None). Fixed in
  SpawnPlacedMarker (adds the node), not rerun.
- M4b launcher "each editor app once" (x7): same failure in ten earlier runs, not marker-related.
- M4b orbit exit / Begin ledger: new. Likely cause: stock lamps' ModuleLight uses ElectricCharge (the old part had
  useResources = false). Test craft now write the lamps off (ModuleLight isOn = False); not rerun. Decide whether
  marker lamps should stay stock (draw EC) — current choice: stock behaviour.

To do:
1. tools/deploy.sh, re-enable the DEV DRIVER mapping, skip flags for all but m4b, bugfix14, m8; run; check the fixes.
2. Real-input check for the colour bug: recolour a lamp, alt-click copy in the VAB (OsKey alt held + OsClick), copy
   has the same lightR/G/B; also after save/load.
3. EVA test: ground marker placed by a kerbal from inventory, then planted (not covered; only spawned placed stakes are).
4. Comment the DEV DRIVER mapping out again, remove skip flags, make sure no KSP runs.
5. Ship: tools/package.sh; kspvfs import, --enable-mod KSPShipyard 0.1.11 on with-mod, remove-mod KSPShipyard 0.1.10,
   check the DLL md5. Make a non-WIP commit. Don't launch with-mod.
