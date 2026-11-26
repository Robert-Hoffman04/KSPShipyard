# Handoff: 0.1.6 (bug-fix pass 10), work in progress

Two user reports against 0.1.5:

- **A.** "Loaded my quicksave, entered the in-flight editor, merged the Elektron craft and built it. Went to almost maximum
  time warp; when it stopped, the side with the new craft jerked up into the air, twisting the craft."
- **B.** "The non-docking node of the docking port is still there in the editor, so you could place parts there."

State: code for both is written and builds (`dotnet build`, `dotnet test` 51/51), **not yet tested in game**. The WIP
commit is on `main`; nothing is deployed, packaged or imported. Version is still 0.1.5.

## Why it stopped

In-game testing was impossible during this session: the user's with-mod KSP (pid 55607, must not be closed) holds 4.2 GB
of the 8 GB GPU (6.4 GB in use on the card), so a shipyard-dev KSP would pass the watchdog's 7000 MB limit at once (the
watchdog measures the whole card). Also `tools/launch-test.sh` and `tools/deploy.sh` refuse to run while *any* KSP runs.
Wait until with-mod's KSP has exited (`flatpak-spawn --host pgrep -f '[K]SP_x64.exe'` prints nothing), then test.

## Evidence for A (with-mod `state-v2/root-upper/KSP.log`, 0.1.5)

User files copied (never modify the originals): quicksave `saves/default/Test Base On Minimuss.sfs`,
`saves/default/Ships/VAB/Elektron.craft`.

- Base: `Mun Fuel Factory`, 325 parts, **PRELAUNCH** on Minmus (lat 24.609, lon 146.455), trusses lying on the ground,
  with robotics (4 hinges, 2 pistons, 1 rotor). Build port `truss-circular-docking-01` (NFC annular truss, node `top`
  size 4) on `strl-shl-sun01` (Sterling Systems sunshield).
- Design: Elektron, 47 parts, root `restock-engineplate-125-2` on its `bottom` node (variant index 0 = Boattail-Dark,
  bottom node at y -1.3, so the nine Rutherfords hang inside the boattail toward the port). The design check reported
  `overlap [nflv-engine-rutherford-1 ~ Mun Fuel Factory/strl-shl-sun01]`: the engines clip into the base.
- Two spawns, both with the same kick, **with and without warp**:
  - 18:03:40, job completed 0.36 s after a warp ended (unpacked 18:03:39.98). `Complete()` saw no warp and spawned at
    once (gap in 0.1.5's settle rule). Watch: speed change **2.08 m/s at +0.01 s**, part drift **11.3 m**.
  - 18:06:25, completed during warp, placed 3 s after the unpack (the 0.1.5 settle worked). Watch: **2.27 m/s at
    +0.01 s**, 2.46 m/s at +2.2 s, drift **12.0 m**; base parts broke off at +2 s (`truss-octo-03`) and
    `truss-octo-docking-octo` exploded three times at +8 s.
- So the warp settle is not the cause: the kick comes from the spawn itself, in the first physics step after the unpack,
  and lasts seconds (a sustained push, not a joint snap). Part drift 12 m relative to the port means the craft swung
  ~50 degrees about the port.
- Joint snapping is ruled out by the decompile: `PartJoint.Create` computes both anchors from the same world point at
  the current poses (no pull toward node positions). `ModulePartVariants` applies the variant's nodes in `OnStart`,
  before the couple. BF9's small plate spawns (3 parts, no overlap) have 0.0006 m drift.

Ranked suspects (the new diagnostics log enough to decide in one run):

1. **Collisions between the craft and base parts it clips into** (engines in the sunshield): parts of one vessel only
   ignore each other through `CollisionManager` (KSPCF's `CollisionManagerFastUpdate` replaces it, same rule: only
   colliders active and enabled at its pass). Any collider (re)activated after that pass collides, and a disabled or
   deactivated collider loses its ignore pairs (Unity). A deep overlap gives a sustained depenetration push, matching
   "jerks up, twisting".
2. **The base moving while packed**: `OrbitDriver.updateFromParameters` positions a packed vessel by its CoM
   (`SetPosition(orbitPos - rot*localCoM)`); `VesselPrecalculate.SetLandedPosRot` positions a landed one by its root.
   If the CoM rule wins after the couple (CoM jumps toward the 15 t craft), the base is shifted into the ground and
   pops out on unpack.
3. Related real bug found: the design view disables all 1335 vessel colliders and re-enables them on close without a
   refresh, so the base's own clipped parts collide until its next unpack.

## What the WIP changes do

- `ShipyardSpawner`:
  - `IgnoreOverlaps`: every collider of a new part that overlaps a collider of another part of the same vessel ignores
    it (stock rule, `sameVesselCollision` respected). Run after the couple, before the unpack, and every physics step
    for the first 3 s of the watch. Logs `collision ignores ...: N overlapping same-vessel collider pair(s) with the new
    parts, M not ignored (now ignored): part/collider x part/collider`. **M > 0 in the reproduction confirms suspect 1.**
  - Landed: the root's pose in the body frame is recorded before going on rails; before the unpack the log says
    `before unpacking: root moved X m, turned Y deg while on rails`, and the root is put back (pristine positions, lat/lon/
    alt and srfRelRotation recomputed) when it moved > 5 mm or 0.05 deg. **X > 0 confirms suspect 2.**
  - `ContactProbe` on the new parts and the vessel parts around them logs the first 40 physics contacts during the watch
    (`contact enter: part (new) with other (same vessel | terrain | vessel ...), impulse, relative speed`).
  - The watch samples every 0.1 s for 1 s then every 0.5 s (surface speed, root move/turn, craft root offset, contacts)
    and the result adds `MaxRootMove`, `MaxRootTurn`, `UnignoredPairs`, `Contacts` to its message.
- `ShipyardScenario.Complete`: always defers the spawn to `ReadyStep` (2 s off rails at 1x), also when a warp ended just
  before the completion (the 18:03:40 case).
- `EditorHost.Restore`: fires `GameEvents.OnCollisionIgnoreUpdate` after re-enabling the vessel colliders (suspect 3).
- Bug B: `EditorHost.RestrictProxyNodes(root, dockingNodeId, log)`, called from `DesignSession.KeepRootOnPort` whenever
  the proxy root is (re)built and once a second: removes every proxy stack node except the docking node (unless a design
  part is already on it), destroys their icons, and sets surface attach off on a copy of the proxy's `AttachRules` (the
  object may be shared with the prefab). Log: `build port proxy: only its docking node 'top' takes parts; removed
  node(s) [bottom]; surface attach off`. `StripProxy`/`DesignOnly` only use the docking node, so saving and spawning are
  unaffected (still to verify).

## What is left

1. **Reproduce A in shipyard-dev** (after with-mod's KSP exits). Add NFC through the launcher's CKAN (ReStock+ and NFLV
   are already in shipyard-dev):
   `cd graphical-launcher-test-v2 && flatpak-spawn --host ./kspvfs/target/debug/kspvfs ckan install data/instances/shipyard-dev/instance.toml NearFutureConstruction --game-version 1.12.5`.
   For the user's own base and Elektron, the parts also need NearFutureExploration, NearFutureElectrical,
   StationPartsExpansionRedux, SterlingSystems, Benjee10 (MMSEV dock, HDU attic) and MechJeb2. A constructed base is
   cheaper: a heavy landed (PRELAUNCH) base with `truss-circular-docking-01` on a large part, and the BF9 plate design
   with Boattail-Dark and engines on the N9 nodes, so the engines clip into the part under the port; full tanks
   (the user's design is ~12 t).
2. **BF10 suite** (`devdriver/Bugfix10.cs`, skip flag `shipyard-dev-skip-bugfix10`, wired in `DevDriver.Script` after
   BF9; add it to docs/TESTING.md): (a) the clipping design, Begin by real click, complete at near-max warp
   (`CompleteAtWarp(job, 6)`), then `SpawnChecks` plus: `UnignoredPairs` logged, `MaxRootMove < 0.05`, `MaxRootTurn < 0.5`,
   speed change < 0.1, drift < 0.05, no part lost and no explosion over 10 s; compare with the same craft docked the stock
   way if time allows. (b) Bug B with real input: open the design view, `OsDrag` a part from the list onto the proxy's
   bottom node position and onto its side; check it does not attach (`EditorLogic.RootPart.children` unchanged, the part
   not in `ship.parts` attached to the root) while the docking node still takes a part; Begin and spawn the design.
   Skip every other suite with the `shipyard-dev-skip-*` flags in `state/root-upper`.
3. If the reproduction shows a different cause, fix it at the root; the diagnostics stay (they are cheap).
4. Ship 0.1.6: `.version`, csproj, CHANGELOG, README status; commit with the trailer; comment the DEV DRIVER mapping
   back out; remove skip flags; `tools/package.sh`; `kspvfs import dist/KSPShipyard-0.1.6.zip`;
   `kspvfs data/instances/with-mod/instance.toml --enable-mod KSPShipyard 0.1.6`; `kspvfs remove-mod KSPShipyard 0.1.5`.
