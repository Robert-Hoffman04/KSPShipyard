#!/bin/sh
# Launch the shipyard-dev instance, wait for the main menu, print KSPShipyard's log lines and any
# exceptions, then close the KSP this script started. Every change must pass this before it is
# reported as working.
#
# Refuses to start if any KSP is already running (it never kills a game it didn't start).
# Runs under tools/watchdog.sh on the host with a 7000 MB GPU limit (never raise it).
# Output goes to runs/<timestamp>/ (host-visible, gitignored).
#
# Usage: tools/launch-test.sh [--keep]   (--keep leaves KSP running at the main menu)
set -u
REPO=$(cd "$(dirname "$0")/.." && pwd)
R=/path/to/KSPLauncher/graphical-launcher-test-v2
I=$R/data/instances/shipyard-dev
L=$I/state/root-upper/KSP.log
RUN=$REPO/runs/$(date +%Y%m%d-%H%M%S)
KEEP=0; [ "${1:-}" = "--keep" ] && KEEP=1
close_ksp() { [ $KEEP = 1 ] || { host sh -c 'pkill -f "[K]SP_x64.exe"; sleep 5; pkill -9 -f "[K]SP_x64.exe"; true'; echo "closed KSP"; }; }
host() { if command -v flatpak-spawn >/dev/null 2>&1; then flatpak-spawn --host "$@"; else "$@"; fi; }

if host pgrep -f '[K]SP_x64.exe' >/dev/null; then
  echo "KSP is already running; close it first (this script never kills a game it didn't start)." >&2
  exit 1
fi
mkdir -p "$RUN"
rm -f "$L"
host sh -c "setsid '$REPO/tools/watchdog.sh' '$RUN/watchdog.log' 7000 2500 1800 >/dev/null 2>&1 &"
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
  sleep 3; i=$((i+1))
done
if ! grep -q "LOADING to MAINMENU" "$L" 2>/dev/null; then echo "no main menu after 15 min"; cp "$L" "$RUN/" 2>/dev/null; exit 1; fi
sleep 10
cp "$L" "$RUN/KSP.log"
echo "--- [KSPShipyard] lines"
grep -a "\[KSPShipyard\]" "$L" | cut -c1-300
echo "--- exceptions with KSPShipyard in the stack"
awk '/^\[EXC/{if(b~/KSPShipyard\./)print b; b=$0; next} /^\[/{if(b~/KSPShipyard\./)print b; b=""; next} {if(b!="")b=b"\n"$0} END{if(b~/KSPShipyard\./)print b}' "$L" | head -60
echo "--- watchdog (peak GPU)"
tail -1 "$RUN/watchdog.log"
close_ksp
grep -aq "\[KSPShipyard\] loaded" "$RUN/KSP.log"
