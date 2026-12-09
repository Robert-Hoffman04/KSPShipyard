#!/bin/sh
# Launch the shipyard-dev instance, wait for the main menu, print KSPShipyard's log lines and any
# exceptions, then close the KSP this script started. Every change must pass this before it is
# reported as working.
#
# Refuses to start if any KSP is already running (it never kills a game it didn't start).
# Runs under tools/watchdog.sh on the host with a 7000 MB GPU limit (never raise it).
# Output goes to runs/<timestamp>/ (host-visible, gitignored).
#
# Usage: tools/launch-test.sh [--keep] [--wait PATTERN [MINUTES]]
#   --keep  leave KSP running at the end
#   --wait  after the main menu, wait (default 20 min) until KSP.log contains PATTERN (grep -E),
#           e.g. the dev driver's "\[KSPShipyardDev\] done", then copy its screenshots
#           (state/root-upper/shipyard-shots) into the run folder
set -u
REPO=$(cd "$(dirname "$0")/.." && pwd)
R=$(dirname "$REPO")/KSPLauncher/graphical-launcher-test-v2
INST=${INSTANCE:-shipyard-dev}   # INSTANCE=drydock-dev etc. runs another dev instance
I=$R/data/instances/$INST
L=$I/state/root-upper/KSP.log
RUN=$REPO/runs/$(date +%Y%m%d-%H%M%S)
SHOTS=$I/state/root-upper/shipyard-shots
KEEP=0; WAIT=""; WAITMIN=20
while [ $# -gt 0 ]; do
  case "$1" in
    --keep) KEEP=1 ;;
    --wait) WAIT=${2:?--wait needs a pattern}; shift
            case "${2:-}" in [0-9]*) WAITMIN=$2; shift ;; esac ;;
    *) echo "unknown argument $1" >&2; exit 2 ;;
  esac
  shift
done
# Closes only this instance's KSP (its Proton prefix is in its environment), never a game another instance runs.
close_ksp() { [ $KEEP = 1 ] || { host sh -c 'ours() { for p in $(pgrep -f "[K]SP_x64.exe"); do tr "\\0" "\\n" < /proc/$p/environ 2>/dev/null | grep -q "instances/'$INST'/" && echo $p; done; }; for p in $(ours); do kill $p; done; sleep 5; for p in $(ours); do kill -9 $p; done; true'; echo "closed KSP"; }; }
# Stall check: none of KSP.log, Player.log and the dev driver's devdriver-marker.txt changing for 60 s means the game
# or the driver hung (KSP.log alone can pause while Player.log and the driver carry on).
LASTSIZE=-1; LASTGROW=$(date +%s)
stalled() {
  now=$(date +%s)
  [ -f "$L" ] || { LASTGROW=$now; return 1; }   # no log yet (e.g. first launch building the prefix)
  sz=$(stat -c %s.%Y "$L" "$I/prefix/pfx/drive_c/users/steamuser/AppData/LocalLow/Squad/Kerbal Space Program/Player.log" "$(dirname "$L")/devdriver-marker.txt" 2>/dev/null | tr '\n' ' ')
  if [ "$sz" != "$LASTSIZE" ]; then LASTSIZE=$sz; LASTGROW=$now; return 1; fi
  [ $((now - LASTGROW)) -ge 60 ]
}
stall_exit() {
  echo "STALLED: KSP.log, Player.log and the driver marker have not changed for 60 s ($1). Last 20 lines:"
  tail -20 "$L" | cut -c1-300
  cp "$L" "$RUN/KSP.log" 2>/dev/null; close_ksp; exit 1
}
host() { if command -v flatpak-spawn >/dev/null 2>&1; then flatpak-spawn --host "$@"; else "$@"; fi; }

if host pgrep -f '[K]SP_x64.exe' >/dev/null; then
  echo "KSP is already running; close it first (this script never kills a game it didn't start)." >&2
  exit 1
fi
mkdir -p "$RUN"
rm -f "$L"
rm -rf "$SHOTS"
host sh -c "setsid '$REPO/tools/watchdog.sh' '$RUN/watchdog.log' 7000 2500 $( [ $KEEP = 1 ] && echo 86400 || echo 1800 ) >/dev/null 2>&1 &"
host sh -c "cd '$R' && setsid ./kspvfs/target/debug/kspvfs '$I/instance.toml' >'$RUN/launch.out' 2>&1 &"
echo "launched; run folder $RUN"

# First launch builds a Proton prefix, so allow up to 15 minutes.
i=0
while [ $i -lt 300 ]; do
  grep -q "LOADING to MAINMENU" "$L" 2>/dev/null && break
  # Fail fast: a KSPShipyard assembly that doesn't load makes KSP show an error dialog at once.
  if grep -aqE "Exception loading 'KSPShipyard|\"KSPShipyard[^\"]*\" plugin failed to load" "$L" 2>/dev/null; then
    echo "KSPShipyard ASSEMBLY FAILED TO LOAD:"
    grep -a -A4 -E "Exception loading 'KSPShipyard|\"KSPShipyard[^\"]*\" plugin failed to load" "$L" | head -30
    cp "$L" "$RUN/KSP.log"; close_ksp; exit 1
  fi
  if [ $i -gt 20 ] && ! host pgrep -f '[K]SP_x64.exe' >/dev/null; then
    echo "KSP DIED before the main menu"; tail -20 "$RUN/launch.out"; cp "$L" "$RUN/" 2>/dev/null; exit 1
  fi
  stalled && stall_exit "before the main menu"
  sleep 3; i=$((i+1))
done
if ! grep -q "LOADING to MAINMENU" "$L" 2>/dev/null; then echo "no main menu after 15 min"; cp "$L" "$RUN/" 2>/dev/null; exit 1; fi
sleep 10
if [ -n "$WAIT" ]; then
  echo "waiting up to $WAITMIN min for /$WAIT/"
  i=0
  while [ $i -lt $((WAITMIN * 20)) ]; do
    grep -aqE "$WAIT" "$L" 2>/dev/null && break
    if ! host pgrep -f '[K]SP_x64.exe' >/dev/null; then echo "KSP DIED while waiting"; break; fi
    stalled && stall_exit "waiting for /$WAIT/"
    sleep 3; i=$((i+1))
  done
  grep -aqE "$WAIT" "$L" 2>/dev/null && echo "saw /$WAIT/" || echo "DID NOT SEE /$WAIT/"
  sleep 3
  [ -d "$SHOTS" ] && cp -r "$SHOTS" "$RUN/shots" && echo "screenshots: $RUN/shots"
fi
cp "$L" "$RUN/KSP.log"
echo "--- [KSPShipyard] lines"
grep -a "\[KSPShipyard\]" "$L" | cut -c1-300
echo "--- exceptions with KSPShipyard in the stack"
awk '/^\[EXC/{if(b~/KSPShipyard\./)print b; b=$0; next} /^\[/{if(b~/KSPShipyard\./)print b; b=""; next} {if(b!="")b=b"\n"$0} END{if(b~/KSPShipyard\./)print b}' "$L" | head -60
echo "--- watchdog (peak GPU)"
tail -1 "$RUN/watchdog.log"
close_ksp
grep -aq "\[KSPShipyard\] loaded" "$RUN/KSP.log" || exit 1
if [ -n "$WAIT" ]; then grep -aqE "$WAIT" "$RUN/KSP.log"; fi
