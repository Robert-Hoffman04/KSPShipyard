#!/bin/sh
# Usage: run.sh RUNDIR — launch with-mod under the watchdog, wait for the dev driver's done/FAIL, copy log+shots, close KSP.
RUN=$1; mkdir -p $RUN
R=/path/to/KSPLauncher/graphical-launcher-test-v2
I=$R/data/instances/with-mod; U=$I/state-v2/root-upper; L=$U/KSP.log
rm -f $L; rm -rf $U/shipyard-shots
flatpak-spawn --host sh -c "KSP_INSTANCE_MATCH=instances/with-mod/ setsid '/path/to/KSPShipyard/tools/watchdog.sh' '$RUN/watchdog.log' 7000 2500 2400 >/dev/null 2>&1 &"
flatpak-spawn --host sh -c "cd '$R' && setsid ./kspvfs/target/debug/kspvfs '$I/instance.toml' >'$RUN/launch.out' 2>&1 &"
start=$(date +%s); last=-1; lastgrow=$start
while :; do
  sleep 10
  now=$(date +%s)
  if [ -f $L ] && grep -aqE '\[KSPShipyardDev\] (done|FAIL)' $L; then echo "finished"; break; fi
  if [ -f $L ]; then sz=$(stat -c %s $L); if [ "$sz" != "$last" ]; then last=$sz; lastgrow=$now; fi; fi
  if [ $((now-lastgrow)) -ge 180 ]; then echo "STALLED"; break; fi
  if [ $((now-start)) -ge 2400 ]; then echo "TIMEOUT"; break; fi
  if ! flatpak-spawn --host pgrep -f '[K]SP_x64.exe' >/dev/null && [ $((now-start)) -ge 120 ]; then echo "KSP EXITED"; break; fi
done
sleep 3
cp $L $RUN/KSP.log 2>/dev/null; cp -r $U/shipyard-shots $RUN/shots 2>/dev/null
flatpak-spawn --host sh -c 'for p in $(pgrep -f "[K]SP_x64.exe"); do tr "\0" "\n" < /proc/$p/environ 2>/dev/null | grep -q "instances/with-mod/" && kill $p; done; sleep 6; for p in $(pgrep -f "[K]SP_x64.exe"); do tr "\0" "\n" < /proc/$p/environ 2>/dev/null | grep -q "instances/with-mod/" && kill -9 $p; done; true'
grep -a "\[KSPShipyardDev\]" $RUN/KSP.log | grep -a "BF12\|CHECK\|FAIL\|done" | grep -av "waiting" | cut -c1-300 | tail -60
