# Handoff 0.1.13

Marker type on a planted lamp with the yard active:
- Cause 1: `markerType` had no `unfocusedRange`, so KSP's default (2 m from the active vessel's root) hid it from the yard.
  Now `unfocusedRange = 200f`, and `requireFullControl = false` on the UI_ChooseOption.
- Cause 2: with the yard's only crew out on EVA the yard is uncontrollable, KSP locks `TWEAKABLES_ANYCONTROL`, and
  `UIPartActionChooseOption.OnTap_inc/dec` drop the tap. Harmony prefix `MarkerTypeUnfocusedTap` (ModuleBuildMarker.cs)
  applies the tap for the markerType field of a lamp on a non-active vessel when that lock is set (not while paused).

BF14 EVA test:
- The kerbal ragdolled when it let go of the ladder by the capsule, and stock never stands an *active* ragdolled kerbal
  up without a movement key (`KerbalEVA.CanRecover` needs `tgtRpos != 0`). Test now: release ladder (Space, retried),
  set it on the pad surface 9 m beside the yard (raycast on Launch Pad, 0.35 m above), tap a real S key while it lies
  ragdolled, and checks it is Idle (Grounded), landed, upright (tilt < 20 deg) before placing; never places otherwise.

Verified run 20261126-211507 (BF14 only, skip flags removed afterwards): kerbal stands (tilt 0), plants the lamp;
kerbal active: Marker type shown, Ground -> Orbital by a real arrow click; yard active (controllable False,
TWEAKABLES_ANYCONTROL locked): Marker type shown, Orbital -> Flood by a real arrow click. In the yard-active shot a
KER Maneuver Tool window happened to open over the area; the log confirms the menu was open with the new value.
