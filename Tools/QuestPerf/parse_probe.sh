#!/usr/bin/env bash
# Summarizes a QuestPerfProbe run from a logcat capture (adb logcat -v time VrApi:I Unity:I *:S).
# For each "[QuestPerf] step ..." line, averages the VrApi lines of the 4 s before it
# (the step's measuring window): FPS, App= (GPU ms), CPU&GPU ms, GPU%, CPU%, CPU/GPU levels, foveation.
# Usage: parse_probe.sh <logcat file>
log="$1"
awk '
function secs(t,   a) { split(t, a, ":"); return a[1]*3600 + a[2]*60 + a[3] }
function field(line, key,   i, rest) {
  i = index(line, key "=")
  if (i == 0) return ""
  rest = substr(line, i + length(key) + 1)
  sub(/[,(].*/, "", rest)
  return rest
}
/VrApi/ && /FPS=/ {
  n++
  t[n] = secs($2)
  fps = field($0, "FPS"); sub(/\/.*/, "", fps); f[n] = fps
  app = field($0, "App"); sub(/ms/, "", app); g[n] = app
  cg = field($0, "CPU&GPU"); sub(/ms/, "", cg); c[n] = cg
  gp[n] = field($0, "GPU%"); cp[n] = field($0, "CPU%")
  i = index($0, "CPU4/GPU="); lv[n] = substr($0, i + 9, 3)
  fov[n] = field($0, "Fov")
  next
}
/\[QuestPerf\]/ {
  msg = $0; sub(/.*\[QuestPerf\] /, "", msg)
  if (msg ~ /^step /) {
    now = secs($2); sf = sg = sc = sgp = scp = k = 0; lvl = ""; fv = ""
    for (j = 1; j <= n; j++) if (t[j] > now - 4.5 && t[j] <= now + 0.5) { k++; sf += f[j]; sg += g[j]; sc += c[j]; sgp += gp[j]; scp += cp[j]; lvl = lv[j]; fv = fov[j] }
    label = msg; sub(/^step [0-9]+\/[0-9]+ /, "", label); sub(/:.*/, "", label)
    unity = msg; sub(/^[^:]*: /, "", unity)
    if (k > 0) printf "%-30s vrFPS=%5.1f GPU(App)=%6.2f ms CPU&GPU=%6.2f GPU%%=%4.2f CPU%%=%4.2f lvl=%s fov=%s | %s\n", label, sf/k, sg/k, sc/k, sgp/k, scp/k, lvl, fv, unity
    else printf "%-30s (no VrApi lines) | %s\n", label, unity
  } else if (msg !~ /^fps=/ && msg !~ /^begin /) {
    print "# " msg
  }
}
' "$log"
