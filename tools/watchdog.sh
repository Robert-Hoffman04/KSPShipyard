#!/bin/sh
# Host-side safety net for test runs: SIGKILLs KSP before it can wedge the machine.
# Runs detached on the host (not inside the editor sandbox), so it keeps working even if the
# session that started it is gone. Stops on its own once KSP has exited.
#
# Kills KSP when any of these happen:
#   - GPU memory in use (nvidia-smi, whole card) reaches GPU_LIMIT_MB
#   - nvidia-smi stops answering twice in a row (driver in trouble)
#   - the kernel logs an NVIDIA error (NVRM / Xid)
#   - available system memory drops below RAM_MIN_MB
#   - the run takes longer than MAX_SECONDS
#
# Usage: watchdog.sh LOGFILE [GPU_LIMIT_MB] [RAM_MIN_MB] [MAX_SECONDS]
LOG=$1
GPU_LIMIT_MB=${2:-7300}
RAM_MIN_MB=${3:-2500}
MAX_SECONDS=${4:-2400}

# Only the shipyard-dev instance's KSP (its Proton prefix is in its environment): never a game another instance runs.
MATCH=${KSP_INSTANCE_MATCH:-instances/shipyard-dev/}
ours() { for p in $(pgrep -f "[K]SP_x64.exe"); do tr '\0' '\n' < /proc/$p/environ 2>/dev/null | grep -q "$MATCH" && echo $p; done; }

log() { echo "$(date +%T) $*" >> "$LOG"; }
kill_ksp() {
  log "KILLING KSP: $*"
  for p in $(ours); do kill -9 $p; done
  sleep 2
  for p in $(ours); do kill -9 $p; done
  log "after kill: gpu $(timeout 3 nvidia-smi --query-gpu=memory.used --format=csv,noheader,nounits) MB"
  exit 1
}

log "watchdog start: gpu limit ${GPU_LIMIT_MB} MB, ram floor ${RAM_MIN_MB} MB, max ${MAX_SECONDS} s"
start=$(date +%s)
since=$(date '+%Y-%m-%d %H:%M:%S')
seen=0; misses=0; peak=0; last_report=0
while :; do
  now=$(date +%s); el=$((now - start))
  if [ -n "$(ours)" ]; then seen=1
  elif [ $seen = 1 ]; then log "KSP exited; peak gpu ${peak} MB; watchdog done"; exit 0
  elif [ $el -gt 300 ]; then log "KSP never started; watchdog done"; exit 0
  fi

  gpu=$(timeout 3 nvidia-smi --query-gpu=memory.used --format=csv,noheader,nounits 2>/dev/null | tr -dc 0-9)
  if [ -z "$gpu" ]; then
    misses=$((misses + 1)); log "nvidia-smi did not answer ($misses)"
    [ $misses -ge 2 ] && [ $seen = 1 ] && kill_ksp "nvidia-smi not answering"
  else
    misses=0
    [ "$gpu" -gt "$peak" ] && peak=$gpu
    [ $seen = 1 ] && [ "$gpu" -ge "$GPU_LIMIT_MB" ] && kill_ksp "GPU memory ${gpu} MB >= ${GPU_LIMIT_MB} MB"
  fi

  avail=$(awk '/MemAvailable/ {print int($2/1024)}' /proc/meminfo)
  [ $seen = 1 ] && [ "$avail" -lt "$RAM_MIN_MB" ] && kill_ksp "available RAM ${avail} MB < ${RAM_MIN_MB} MB"

  if [ $seen = 1 ] && journalctl -k --since "$since" --no-pager -q 2>/dev/null | grep "NVRM:" | grep -qv "loading NVIDIA"; then
    kill_ksp "kernel NVIDIA error: $(journalctl -k --since "$since" --no-pager -q | grep 'NVRM:' | grep -v 'loading NVIDIA' | head -2 | tr '\n' ' ')"
  fi

  [ $el -ge $MAX_SECONDS ] && [ $seen = 1 ] && kill_ksp "time limit ${MAX_SECONDS} s"

  if [ $((now - last_report)) -ge 1 ]; then log "gpu ${gpu:-?} MB (peak ${peak}), ram available ${avail} MB"; last_report=$now; fi
  sleep 0.5
done
