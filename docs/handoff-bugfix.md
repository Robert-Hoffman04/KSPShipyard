# Bug-fix pass handoff (between M6 and M7)

All six user bugs are fixed, and the BF checks pass in game (devdriver/Bugfix.cs runs after M6; skip it with `shipyard-dev-skip-bugfix`).
Last full run: runs/20261124-190639: 437 CHECK ok, 1 CHECK-FAILED.

## Open: M6 landed "save/load after release"
- The released 200-part tower stands on the construction craft and never touches the ground.
- Its situation at save time decides what happens:
  - LANDED: it reloads whole. This happened in every run before this pass, and in an M6-only run after it (runs/20261124-190330).
  - FLYING: it reloads crushed (1 part). This happened in the last three full runs.
- None of this pass's changes run outside the hosted editor, but the switch to FLYING started with this pass, so the cause is still unexplained.
- Next steps:
  - Find out why KSP leaves the released vessel FLYING in full runs.
  - Decide whether a FLYING vessel resting on another one needs handling (save, or a nudge to LANDED); that would be an M6 or M7 fix.
