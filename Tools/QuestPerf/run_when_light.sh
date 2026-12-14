#!/bin/bash
# Waits for the headset to have enough light to track, then runs the outside
# and rooms checks with walk7.apk. Skips any round where the headset is awake
# or the app is running (someone may be using it). Gives up at $3 (HHMM).
ADB="${ADB:-/d/Unity/Hub/Editor/6000.0.66f1/Editor/Data/PlaybackEngines/AndroidPlayer/SDK/platform-tools/adb.exe}"
export MSYS_NO_PATHCONV=1
apk="$1"; every="${2:-900}"; until_hhmm="${3:-0930}"
pkg=com.VirtualEmbodimentLab.questperf
cd "$(dirname "$0")"
adb() { "$ADB" "$@" < /dev/null; }
while true; do
  now=$(date +%H%M)
  if [ "$now" -ge "$until_hhmm" ] && [ "$now" -lt 1800 ]; then echo "$(date +%T) gave up: still no light"; exit 2; fi
  state=$(adb shell dumpsys power | grep -o 'mWakefulness=[A-Za-z]*')
  running=$(adb shell pidof $pkg)
  if [ -z "$state" ]; then echo "$(date +%T) headset not reachable"; sleep "$every"; continue; fi
  if [ "$state" != "mWakefulness=Asleep" ] || [ -n "$running" ]; then
    echo "$(date +%T) skipped: $state app=${running:-none}"; sleep "$every"; continue
  fi
  adb logcat -c
  adb shell am broadcast -a com.oculus.vrpowermanager.prox_close >/dev/null
  adb shell input keyevent KEYCODE_WAKEUP
  sleep 40
  dark=$(adb logcat -d | grep -c "Images too dark")
  guardian=$(adb shell dumpsys activity activities | grep -c "ResumedActivity.*GuardianDialogActivity")
  if [ "$dark" -gt 0 ] || [ "$guardian" -gt 0 ]; then
    echo "$(date +%T) still dark ($dark warnings, boundary dialog $guardian)"
    adb shell am broadcast -a com.oculus.vrpowermanager.automation_disable >/dev/null
    sleep "$every"; continue
  fi
  echo "$(date +%T) light enough: running the outside check"
  PROBE_LIMIT=900 SHOTDELAY=4 SHOTS="west-now west-scenery-in-depth west-no-neighbor-furniture west-truck-body-shadow west-no-sun-shadows southwest-now southwest-no-neighbor-furniture southwest-truck-body-shadow door-now door-no-neighbor-furniture east-now past-truck-now past-truck-scenery-in-depth" \
    bash ./run_probe.sh "$apk" outside2.log outside | tail -3
  if ! grep -q "probe finished" outside2.log; then
    echo "$(date +%T) outside check did not finish; trying again later"
    sleep "$every"; continue
  fi
  echo "$(date +%T) running the rooms check"
  PROBE_LIMIT=900 SHOTDELAY=4 SHOTS="kitchen-1.65 kitchen-1.2 kitchen-0.9 kitchen-0.7 hall-1.65 hall-0.9 front-1.65 front-0.9 back-1.65 corner-1.65" \
    bash ./run_probe.sh "$apk" rooms1.log rooms | tail -3
  echo "$(date +%T) done"
  exit 0
done
