# Handoff 0.1.12

Bug: a work lamp placed from EVA had no Marker type selector in its part menu.

Cause: `ModuleBuildMarker.markerType` had `guiActive`/`guiActiveEditor` but not `guiActiveUnfocused`. A planted lamp is
its own vessel, never the active one, so KSP's part menu shows only unfocused fields for it.

Fix: `guiActiveUnfocused = true` on the field.

Verified (run 20261126-201702, BF14 EVA): with the kerbal active beside the planted lamp, a real right click shows
Marker type and a real arrow click changes it Ground -> Orbital (shot bf14-8-planted-menu-kerbal.png).

Open:
- With the yard vessel active, the planted lamp's menu still has no Marker type. At ~6 m, the lamp's own stock
  Lights On / Blink events are hidden too, but the colour sliders show. At ~13 m, only "Module Deployed" shows.
  `requireFullControl = false` on the UI_ChooseOption was tried, but the test that would check it never got far
  enough to run, so it was not shipped.
- The BF14 EVA test is flaky: the teleported kerbal often stays ragdolled or ends up on the ladder, and then can't
  place the lamp. The user asked for no forced stand-up; it is now set 9 m from the yard (was 8 m). The test needs a
  reliable way to reach clear pad ground before placing.
- BF14 EVA now also right-clicks the planted lamp, first with the kerbal active, then with the yard active.
