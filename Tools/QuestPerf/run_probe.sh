#!/usr/bin/env bash
# Installs the perf-test APK on the connected Quest, runs QuestPerfProbe hands-free and
# captures logcat until the probe finishes (or a timeout).
# Usage: run_probe.sh <apk> <output log> [mode=probe|log] [seconds for log mode]
# SHOTS="label1 label2 ..." (in step order) takes a headset screenshot 2.5 s into the first
# step with each label and pulls them next to the log as <log>.<label>.jpg.
export MSYS_NO_PATHCONV=1
ADB="${ADB:-/d/Unity/Hub/Editor/6000.0.66f1/Editor/Data/PlaybackEngines/AndroidPlayer/SDK/platform-tools/adb.exe}"
apk="$1"; out="$2"; mode="${3:-probe}"; logSeconds="${4:-60}"
pkg=com.VirtualEmbodimentLab.questperf
act=com.unity3d.player.UnityPlayerGameActivity
shotdir=/sdcard/Oculus/Screenshots

"$ADB" install -r -g "$apk" || { echo "INSTALL FAILED"; exit 1; }
"$ADB" shell am force-stop $pkg
# Keep the display on without anyone wearing the headset.
"$ADB" shell am broadcast -a com.oculus.vrpowermanager.prox_close >/dev/null
"$ADB" shell input keyevent KEYCODE_WAKEUP
"$ADB" logcat -c
# Another Unity build exiting kills the adb server; restart the capture from the
# last line it got (the headset's buffer still holds the lines in between).
rm -f "$out.restarts"
(
  : > "$out"
  while true; do
    last=$(grep -o "^[0-9-]* [0-9:.]*" "$out" 2>/dev/null | tail -1)
    "$ADB" start-server >/dev/null 2>&1
    # -T repeats the lines stamped with that exact time: harmless for the averages.
    if [ -n "$last" ]; then
      "$ADB" logcat -v time -T "$last" VrApi:I Unity:I AndroidRuntime:E CRASH:E DEBUG:E '*:S' >> "$out" &
    else
      "$ADB" logcat -v time VrApi:I Unity:I AndroidRuntime:E CRASH:E DEBUG:E '*:S' >> "$out" &
    fi
    echo $! > "$out.logcatpid"
    wait $!
    echo "logcat capture restarted $(date +%T) after $last" >> "$out.restarts"
    sleep 2
  done
) &
logpid=$!
rm -f "$out.shots"
if [ -n "$SHOTS" ]; then
  (
    for s in $SHOTS; do
      until grep -qE "\[QuestPerf\] begin $s\s*$" "$out" 2>/dev/null; do
        grep -q "probe finished" "$out" 2>/dev/null && exit 0
        sleep 0.5
      done
      sleep ${SHOTDELAY:-2.5}
      before=$("$ADB" shell ls $shotdir | grep -c questperf)
      "$ADB" shell am startservice -n com.oculus.metacam/.capture.CaptureService -a TAKE_SCREENSHOT >/dev/null 2>&1
      for i in $(seq 1 20); do
        sleep 0.5
        name=$("$ADB" shell ls -t $shotdir | grep questperf | head -1 | tr -d '\r')
        [ "$("$ADB" shell ls $shotdir | grep -c questperf)" -gt "$before" ] && break
      done
      echo "$s $name" >> "$out.shots"
    done
  ) &
  shotpid=$!
fi
sleep 1
"$ADB" shell am start -n $pkg/$act -e perf "$mode"
start=$(date +%s)
sleep 20; "$ADB" shell dumpsys activity activities | grep -m2 "topResumedActivity" | sed "s/^/FRONT: /"
limit=$( { [ "$mode" = probe ] || [ "$mode" = house ] || [ "$mode" = fire ] || [ "$mode" = smoke ] || [ "$mode" = look ] || [ "$mode" = wall ] || [ "$mode" = fog ] || [ "$mode" = flames ] || [ "$mode" = outside ] || [ "$mode" = rooms ]; } && echo "${PROBE_LIMIT:-600}" || echo "$logSeconds")
while true; do
  sleep 5
  now=$(date +%s)
  if grep -q "probe finished" "$out"; then echo "PROBE FINISHED"; break; fi
  if grep -q "FATAL EXCEPTION\|Fatal signal\|CRASH" "$out"; then echo "CRASH"; break; fi
  if [ $((now - start)) -ge "$limit" ]; then echo "TIMEOUT after $limit s"; break; fi
done
[ -n "$shotpid" ] && { sleep 3; kill $shotpid 2>/dev/null; }
kill $logpid 2>/dev/null; kill $(cat "$out.logcatpid" 2>/dev/null) 2>/dev/null
"$ADB" shell am force-stop $pkg
"$ADB" shell am broadcast -a com.oculus.vrpowermanager.automation_disable >/dev/null
if [ -f "$out.shots" ]; then
  while read -r label name; do
    [ -n "$name" ] && "$ADB" pull "$shotdir/$name" "$out.$label.jpg" < /dev/null >/dev/null && "$ADB" shell rm "$shotdir/$name" < /dev/null && echo "SHOT $label -> $out.$label.jpg"
  done < "$out.shots"
fi
grep -c "VrApi" "$out" | sed 's/^/VrApi lines: /'
grep "\[QuestPerf\]" "$out" | grep -v "fps=\|begin " | head -5
