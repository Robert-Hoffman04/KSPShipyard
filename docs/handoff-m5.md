# M5 handoff

## Done (code, builds, unit tests pass: 41)
- ShipyardScenario: per-second job step (charge Pending when loaded, progress done += rate·ΔUT from engineers aboard,
  loaded crew or ProtoVessel crew, works in flight/KSC/tracking station), completion -> Ready (+ warp stop when loaded;
  spawn is M6), job lost with message when the build port can't be found (destroyed/recovered), port followed across
  docking. Cancel: RefundSplit; full fit cancels directly, otherwise PopupDialog "Not enough storage for the full refund"
  with Keep building / Cancel and lose the excess; losses logged. IMGUI job window (status, ledger, Cancel).
- ModuleShipyardPort: "Construction" status field, Cancel construction, Construction status (window) events;
  docking blocked during a job (nodeTypes swapped, restored after).
- JobRules: Fill, Fraction, Step (+ unit tests).
- User decision (PLAN §8 updated, commit 2046e32): design info window removed; ShipyardApp (UIApp) in the hosted
  editor's launcher built from Engineer's Report's GenericAppFrame/GenericCascadingList prefabs, with a
  build-area outline toggle remembered in the scenario (showAreaInEditor).
- devdriver/M5.cs: ShipyardAppCheck (called in M4c), ShipyardAppGoneCheck, and the full M5 script (exact cancel,
  progress/levels/pause, save/load, vessel switch, KSC progress + unloaded completion, loaded completion stops warp,
  refund dialog both choices, recovery loses the job).

## Verified in game
- Run 1 (m4a/m4b skipped): the Shipyard button appears in the hosted launcher (check ok), no flight UI leak.
  Panel failed to build: Engineer's Report was not started when our app initialized. Fixed (build lazily from the
  editor-scene ER instance); run 2 was launched but not evaluated.

## Not verified yet
- Everything in M5 in game; the app panel look/screenshots; the full M4a+M4b+M4c+M5 run.

## Next steps
1. Uncomment the KSPShipyardDev mapping in shipyard-dev instance.toml, create state/root-upper/shipyard-dev-skip-m4a
   and -m4b for quick iterations (delete them afterwards), deploy, run launch-test with --wait ... 40.
2. Fix failures, look at m4c-app-* and m5-* screenshots, then a full run with no skip flags, 0 CHECK-FAILED.
3. Re-comment the mapping.
