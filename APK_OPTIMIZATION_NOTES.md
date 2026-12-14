# Quest 3 APK optimization: handoff notes

Branch `APKOptimization`, started 2026-11-17 from `SmokeSpread` (c32cf5bd); its
work reached `dev`, and the branch was cut again from `dev` (eb2ccca0) on
2026-12-10 for session 3 (render settings, below).
These notes carry the state of a Claude Code session so the work can continue
on another machine. Claude: read this whole file before continuing.

## Where things stand (2026-12-14, 10:00, moving to the lab computer)

The user is continuing at the lab, with a demo at 14:00 on 2026-12-14. The
scenes tested now are `Assets/Scenes/Scenarios/Base.unity` and
`AnotherScene.unity` (the Goal section below predates them). The headset
test scripts are in `Tools/QuestPerf/` (README there).

Measured on Quest 3 with the branch as pushed:
- **Base:** 72 FPS in all five rooms with the house full of smoke (GPU 9-12
  ms), and at every spot of a 360 size-up outside (walk 8: GPU 9.9-12.2 ms).
- **AnotherScene:** it gets every change (it has the same skyline,
  neighbor houses, truck and smoke settings as Base). 72 FPS at the spawn
  (8.5 ms), but 58-62 FPS standing 2 m from its burning stove at
  (-8.65, 0.5, -8.01) in thick smoke: GPU 13.3-14.9 ms, CPU main thread 12.7
  ms (Base's kitchen: 9.5). It was 19-27 FPS at the same spot on
  2026-12-10/11. Its generated house has more than the 64 room boxes
  SmokeRoomClipVolumes holds ("Smoke beyond them is clipped to the nearest
  listed room"), which Base never logs.

Open, in the order they matter:
1. Why AnotherScene's fire costs more than Base's (above). The user said
   "not now" on 2026-12-14: ask before starting.
2. The user has not walked walk 8 yet: a 360 size-up from the yard and
   across the street, and crouching under the smoke in the kitchen.
3. Starting a walk log from the headset's app library (`perf-mode.txt`) is
   not yet seen working; over the cable it works.
4. The user's call, not started: raise the camera's near plane from 0.01 m
   to 0.05 m for 5x the depth precision everywhere (the far skyline's windows
   shimmered for lack of it; baking it fixed that one case). Risk: close
   objects such as the hands could clip.
5. When the smoke overloads the GPU, the user prefers SpaceWarp (Unity 6.3)
   over lowering sharpness; another session is trying the 6.3 upgrade.
6. The status page (a claude.ai artifact, private to the user) still shows
   the 2026-12-14 00:30 state, before walks 7 and 8.

How the user wants the work done:
- Ask before any commit, push, merge or PR, and leave the user's own
  uncommitted changes alone.
- Any change to how the smoke or fire looks needs before/after headset
  screenshots and the user's OK. The tuned smoke look is approved.
- Frame rate is about comfort: no missed frames at 72 Hz, judged by missed
  frames and feel rather than averages.
- The user tests with hand tracking and unplugs the cable: make headset
  tests hands-free and log to a file.
- The smoke rises slowly from a fire and mushrooms under the ceiling. It
  blinds the viewer in the fire's room, thins with distance but still fills
  the house, and the viewer gets low to see under it.
- The user chose (2026-12-14): the neighbors' furniture hidden on Quest,
  the truck back in the smoke's depth copy, flames at 0.35 inside.

Gotchas from these sessions:
- Normcore: fires lit before the room is joined go out; light test fires
  after `Realtime.connected`. Opening AnotherScene additively next to Base
  in the Editor makes Normcore reset duplicate view UUIDs on the copies:
  close it without saving.
- No .cs edits while the Editor is in Play mode (compiling hangs it and the
  MCP until Stop). The Android build target changes Editor rendering (URP
  mobile limits, e.g. 32 shadow slices).
- A dark room stops the headset's tracking and a boundary dialog holds the
  app. A Unity Android build restarts adb and cuts a headset run.

## Goal

Standalone Quest 3 APK (not Link) of `Assets/Scenes/Scenarios/building/S1 11.18.unity`
(the only scene in the build list). The user wants it **very smooth** (Quest 3 has
no 60 Hz mode: target 72 FPS, 13.9 ms per frame) while looking **as close as
possible to the PC / Link look**, which they like. The Ignis smoke look on PC is
approved and locked: on Quest it may be cheapened only as far as needed, and the
user judges the look in the headset.

## What is measured (Quest 3, release APK, Vulkan, 72 Hz)

All from logcat on the headset (see Tools below). GPU time is VrApi `App=`.

Outside, at spawn, facing the burning house:
- Starts ~65-72 FPS (GPU 11-15 ms); as smoke fills the house it drops to
  39-50 FPS (GPU 18-25 ms). Hiding all smoke: GPU ~10.5 ms, 67-68 FPS.
- Post-processing ~1.5-3 ms; the skyline (`Silhouettes`, 1.34M of the scene's
  2.3M triangles, 252 renderers) ~2 ms; sun shadows, neighbor houses, TIC
  camera: within noise.
- Fixed foveation is level 2 in both old and new builds; turning it off costs
  6-7 FPS, so it stays.

In the burning room, 2.2 m from the stove at eye height (worst case, where the
user sees the low FPS):
| setting | FPS | GPU ms |
|---|---|---|
| as is | 9 | ~110 |
| smoke card cap 1.5 | 10-11 | ~95 |
| smoke card cap 1.0 | 13-14 | ~70 |
| smoke card cap 0.6 | 20-21 | ~48 |
| plume hidden | 24-25 | ~40 |
| cap 0.6 + flames 0.35 + foveation max | 24 | ~41 |

- The **plume** (`Only_smoke_plume`, 250 cards, `smokeParticleSize` 4, i.e. 4x
  Ignis size) is the single biggest cost: ~65-70 ms. Up close each card covers
  the whole view, so the overdraw is enormous.
- Even without the plume this view is ~40 ms: room smoke ~10-15 ms, flames
  ~5-10 ms, the rest of the scene ~10 ms. The window vent (512 particles) is
  just outside the kitchen window next to this viewpoint and not yet isolated.
- Fewer flame particles (0.35 share, brighter) made no measurable difference.
- CPU main thread is ~12-13 ms per frame: also at the limit; not yet profiled
  (needs a development build with the profiler).

## Changes on this branch

- `HazardTemperature`: cold hazards no longer rewrite MaterialPropertyBlocks
  every frame (498 objects, thousands of native calls a frame); a cold object
  never gets a block, so it stays in URP's SRP Batcher. The thermal shaders
  already default to ambient (0 heat, 21 C), so the TIC looks the same.
- 71 textures used by the scene and by the generator's Resources prefabs:
  Android cap 1024 -> 2048, trilinear, aniso 4 (fixes the "squishy" textures;
  APK ~131 -> 163 MB). Fire/smoke/XR textures untouched.
- OpenXR (Android + Meta Quest feature): foveated rendering API Legacy -> SRP
  Foveation, so `XRDisplaySubsystem.foveatedRenderingLevel` works.
- Player Settings: Frame Timing Stats on (for the probe).
- `QuestPerformanceSettings` now installs itself on Android when a scene has
  none (S1 11.18 had none), applies foveation 0.5, gives every TIC camera a
  `TicCameraBudget` (S1 11.18 had none, so the TIC re-rendered the whole scene
  every frame), disables controller-less Animators (33 on furniture), and holds
  the Quest budgets below. The auto-installed copy leaves the fire variant
  alone (IgnisSmokeDiffusion's contained Wild flames are the approved look).
  New fields, all neutral by default: `smokeNearCardWidth`, `smokeNearSkip`,
  `questFlameParticles`, `questFlameBrightness`, `disableBloom`.
- Near-eye smoke budget: `SmokeCardFacing.hlsl` reads a global
  `_SmokeNearBudget` (x: card width <= x * distance from the eyes; y: skip
  cards closer than y m). `ContainedSmokeBuilder` appends a `KeepNearSmokeCheap`
  Custom HLSL block to every smoke output; all smoke VFX + prefabs rebuilt
  (Tools > Smoke Containment > Build Contained Smoke). Zero on PC = unchanged.
- `QuestPerfProbe` (new): frame timing to logcat, and an A/B probe; only runs
  when launched with an adb intent extra (below).
- `S1 11.18.unity` and the build list (EditorBuildSettings) are committed so the
  build works on another machine. Quality Settings anti-aliasing 4 (user's).

Not on this branch / still elsewhere:
- `Mobile_Renderer` post-processing is **off** here (null post data). The heat
  vignette (PlayerHeatCue, URP Vignette) needs it on. The heat-cue detection
  code for IgnisSmokeDiffusion smoke and a post-on Mobile_Renderer are in the
  GitHub Desktop stash `!!GitHub_Desktop<dev>` on `dev` (machine-local).
- The user's other uncommitted edits (Base.unity, Bed/Cabinets/Couch prefabs,
  deleted Base occlusion data) were left out on purpose.

## Session 2 (2026-11-19): low-resolution smoke

The decision above (half-res pass vs lighter smoke) was settled for the
half-res pass: it keeps the approved look. State found at the start: no fire or
smoke work was uncommitted. The working tree held only the user's own edits
(their "apk optimization" build renamed the app in ProjectSettings, Base.unity,
Bed/Cabinets/Couch prefabs, deleted Base occlusion data), line-ending-only
changes on several assets, and build leftovers. All of those are left alone.

What was built (Quest only; PC renders exactly as before):
- `LowResSmokeFeature` (URP RenderGraph renderer feature on `Mobile_Renderer`):
  before the main pass, it draws the opaque scene depth-only into a small
  depth buffer, then the smoke against it with the normal depth test, into a
  half-resolution RGBA16F texture (premultiplied color + opacity; blend state
  overridden to SrcAlpha/OneMinusSrcAlpha, One/OneMinusSrcAlpha). After the
  transparents (where the Ignis smoke drew before: smoke queue 3010 sorts after
  flames and hose water at 3000), `Hidden/LowResSmoke/Composite` lays it over
  the frame in one full-screen draw (Blend One OneMinusSrcAlpha). Both passes
  keep the main pass one native render pass (the composite declares the same
  color/depth attachments and foveation as URP's transparent pass). Statics for
  tuning: `LowRes` (false = old full-res path), `ScaleOverride`,
  `HighPrecision` (default true), `HasSmoke`.
- Layer 12 `LowResSmoke`; `Mobile_Renderer` Transparent Layer Mask leaves it out.
- `LowResSmokeEffects` (added by QuestPerformanceSettings on Android): every
  0.25 s moves VisualEffects playing Only_smoke_plume / _lingering /
  _contained / Window_smoke_vent onto the layer (not ones with a collider) and
  sets `HasSmoke` while any is visible; nothing runs when there is no smoke.
- `QuestPerformanceSettings`: `lowResSmoke` (default on), `smokeResolution`
  (0 = the feature's 0.5).
- Flames stay full resolution: Flame_box_wild_contained mixes additive flames
  with an alpha-blended Steam output in one renderer, so one blend override
  cannot fit both.

Rejected on the way (do not retry): depth slices composited at fixed depths.
The plume's 4x cards behind the stove were drawn over the stove and its flames.
A per-pixel scene depth is required; the depth-only prepass at low res is it.

Checked in the editor (same frame, 1280x960, S1 11.18 at the stove): the
half-res RGBA16F smoke matches the full-res smoke to about 1% in every region,
and the stove, grates, counters and flames stay in front of it. 8-bit
(R8G8B8A8_SRGB) comes out about 3% lighter and slightly warm (rounding of many
faint layers), hence 16-bit by default.

Plume dialed back on Quest (user, 2026-11-19: "i don't think the plume needs
to be that intense"): `IgnisSmokeDiffusion.plumeParticleSize` (default 1, PC
unchanged; `SetPlumeParticleSize` also updates a burning plume) and
`QuestPerformanceSettings.questPlumeParticleSize` = 0.6. In the editor 0.6
reads as a defined, billowing column over the stove with the flames visible;
1.0 is a uniform wall. The plume's smoke rate is no lever: at a fifth of it the
plume still holds 249 of its 250 particles.

Also found: 8 room lamps (`lamp_light`, point, intensity 0.2, range 10) cast
soft shadows (32 shadow maps a frame after URP drops 16). Measured: turning
them off changes nothing on the headset, so they stay.

### Headset runs (2.2 m from the stove, probe view; FPS from the probe, GPU ms from VrApi App=)

Run 1 (build 1: half-res 0.5, plume as on PC):
full-res smoke (old path) 13 FPS; half-res 0.5 ~18; 0.35 ~23; 0.25 ~25;
no room smoke 33; no flames +1.5; no fire effects at all 67 (GPU 11.8 ms,
CPU-bound: main thread ~10.7 ms). 8-bit vs 16-bit, window vent, lamp shadows:
no difference.

Run 2 (build 2: + plume 0.6 + pass flags matched to URP's):
| step | FPS | GPU ms |
|---|---|---|
| baseline (half-res 0.5, plume 0.6) | 25-27 | 29-37 |
| plume as on PC (1.0) | 23 | 37 |
| plume 0.4 | 27 | 30 |
| smoke 0.35 / 0.25 | 29 / 31 | 31 / 26 |
| smoke full-res (old path) | 12 | 71 |
| no plume | 30 | 26 |
| no flames | 29 | 30 |
| no room smoke (vent + flames remain) | 37 | 22 |
| no fire effects | 67 | 10.5 |
| pass with nothing to draw | 47 | 18 |

Rough split of the ~25 ms the fire adds at the stove: depth-only scene copy
~4.6, composite ~2, flames ~3.5, window vent ~2, lingering smoke ~6, plume ~7.
(`lowres-no-composite` came out at 44 FPS, too fast to be additive: the smoke
draws seem to be dropped when nothing reads the texture. Don't trust that step.)
Run 2 was hands-free: the headset sat on the desk with `prox_close` while
Quest Link was in front; run 1's first attempt was blocked by the lock/account
screen, which only the user can clear.

Run 3 (build 3, the "quick wins" the user approved): the skyline
(`ENVIRONMENT/Silhouettes`, 252 renderers, 1.34M tris, no colliders) moves to
layer 14 `FarScenery` on Quest (`QuestPerformanceSettings.farSceneryRoots`),
which the depth-only copy skips (`LowResSmokeFeature.farSceneryLayer`); smoke
at 0.35 (feature asset); plume 0.4 (`questPlumeParticleSize`). The neighbor
houses (674k tris) stay in the copy: from the street they can stand in front of
the smoke venting from a window. In the editor 0.35 matches full res except a
slightly stair-stepped smoke edge along counter and stove tops.
| step | FPS |
|---|---|
| baseline (all three) | 27.4 at the start, 24-25 later |
| skyline back in the copy | 25.0 |
| smoke at 0.5 | 22.0 |
| plume at 0.6 | 23.7 |
| smoke at 0.25 / near cap 1.0 | 27.8 / 27.0 |
| no plume / no room smoke / no flames | 27.3 / 35.2 / 30.0 |
| no fire effects | 67.3 |
| pass with nothing to draw | 50.5 (GPU 16.1 ms; run 2: 17.8) |
The steps inside the run add up to ~5 FPS for the three changes, but the
baseline only matches run 2's: the smoke and fire grow during each run, so
compare steps within a run, not baselines across builds. From frame times at
the stove now: lingering room smoke ~8 ms, flames ~6.7, the pass itself ~5
(depth copy ~3, composite ~2), plume ~3.4.

The user played build 3 in the headset (2026-11-19): "the narrower plume feels
pretty good", they did not notice the stair-stepped edge, and overall "much
much better than before". This state is committed as the fallback point.

## Session 2, part 2: flames at low resolution, composite inside URP's pass

The user (2026-11-19): 67 FPS "is super fine, its very buttery enough"; the goal
is to get the fire and smoke as close to that as possible, changing the look
little.

- Flames: the contained Wild flames go on layer 15 `LowResFlames` (left out of
  Mobile_Renderer's transparents). Their additive outputs (Shader Graph, no
  LightMode tag = SRPDefaultUnlit) go into a separate 8-bit texture, added to
  the frame before the smoke; their alpha outputs (Steam/Smoke, built-in,
  UniversalForwardOnly) go into the smoke texture ahead of the smoke. The flame
  texture must be 8-bit: in the 16-bit smoke texture, flames stacked past white
  shone through the smoke (stove-top flames far too bright and orange). With
  the separate texture the stove-top region matches to 0.001 in the editor.
- The composite was a render-graph pass of its own after the transparents.
  Probe run 5 showed it split the frame's render pass: ~4.7 ms with the pass
  present but drawing nothing, ~6 ms with the draw; the depth-only copy costs
  ~0.5 ms. Now the feature only leaves its results as global textures
  (`SetGlobalTextureAfterPass`), and two full-screen triangles of
  `LowResSmokeEffects` (`Hidden/LowResSmoke/Composite`, queues 3011 flames add,
  3012 smoke over) draw them inside URP's transparent pass, only for the
  headset camera (`RenderPipelineManager.beginCameraRendering`).
- `LowResSmokeFeature.LowRes = false` now moves the effects back to their own
  layers (URP draws them natively); the feature's own full-res pass is only
  for the editor's Scene view (it would split the pass too).
- Not done (#3 of the plan): the neighbor houses can't leave the depth copy:
  412 of their 439 renderers carry colliders, so their layer can't change, and
  the copy turned out to cost ~0.5 ms in all.

Runs at the stove (FPS):
| step | run 4 (flames low-res) | run 6 (+ composite in URP's pass) |
|---|---|---|
| baseline | 29-31 | 34-38 |
| flames back at full res | 26 | 30 |
| everything native at full res | - | 15 (GPU 70 ms) |
| no flames / no plume | 32 / 33 | 41 / 41 |
| no room smoke | 42 | 54 |
| no fire effects | 67 | 67 |
| smoke and flames at 0.25 | 34 | 43 |
| near-eye cap 1.0 | 31 | 37 |
| pass with nothing to draw | 52 (GPU 16.3) | 67 (GPU 10.6) |
Run 5 (diagnostic): no fire 67 / GPU 10.2; empty pass 51 / 16.5; empty without
the depth copy 53 / 16; empty without the composite pass 67 / 10.3; empty with
the composite pass drawing nothing 56 / ~15.

Probe hiccup: the first launch after the user signed back into the headset
found no fire: Normcore could not connect yet (Wi-Fi), and the scenario's fire
start waits on the multiplayer quorum. Check for the "holding the view" line
before trusting a run.

## Session 2, part 3: thicker, lower smoke in the burning room

The user (2026-11-19): "we need more smoke in the main room where the fire is.
the fire is too easy to see through the smoke, and the smoke is too high off
the ground." Changed (S1 11.18 scene values on IgnisSmokeDiffusion, PC and
Quest alike):
- `lowestSmokeHeight` 0.8 -> 0.3 m, now for the burning room only; the new
  `otherRoomLowestSmokeHeight` keeps the other rooms at 0.8.
- `particlesPerCell` 3 -> 4 and `lingeringOpacity` 3 -> 4.5 in the burning
  room. Other rooms keep about the same density: `otherRoomSmoke`
  0.25 -> 0.125 and `doorwaySmoke` 0.6 -> 0.3 (fewer, more opaque particles).
- Quest only: `questPlumeOpacity` 4 (Plume Opacity 2.5 on PC), so the 0.4-size
  plume hides the fire again; opacity costs no GPU time.
In the editor after 100 s: from 2.2 m standing the flames are mostly veiled,
from the back of the room the fire barely shows and the smoke reaches nearly
to the floor; crouched at 0.9 m the stove front is still visible under the
layer. Build 7 has it; its Quest cost was not measured (more particles, lower
down, so expect some FPS below run 6's ~35 at the stove).

## Session 2, part 4: spottier flames, faster burning room, slower house

The user tried build 7 (2026-11-19): the flames "look a little too full ... can
we make it a little more spotty?"; the smoke should fill the burning room "a
little quicker, and then spread through the rest of the house a little
slower", and be "a little thinner" away from the fire, building up gradually.
- Flames (Quest only): `questFlameParticles` 0.3 and `questFlameBrightness` 1
  (PC keeps IgnisSmokeDiffusion's 0.6 and 1.25). At low resolution the 0.6
  share blurred into a solid sheet; the fire also grows over the stove's front
  within ~30 s. 0.25-0.35 gives separate tongues with gaps, less washed out.
- New `otherRoomStartShare` / `otherRoomBuildUpSeconds` (off by default): away
  from the burning room a patch may hold only Start Share of its smoke when
  the smoke edge arrives, growing to all of it over Build Up Seconds
  (`BuildUp` in `NeedsSmoke`). S1 11.18: 0.3 and 180 s.
- S1 11.18 timing: frontSpeed 0.75 -> 1.0, bankDownSeconds 60 -> 45,
  releaseRate 10 -> 13, spreadingVolumes 0.5 -> 0.35 (more volumes fill the
  burning room first), otherRoomSpeed 0.6 -> 0.38 (edge in other rooms
  1.0 * 0.38 = 0.38 m/s, was 0.75 * 0.6 = 0.45).
Build 8 has it; not measured on the headset.

## Session 2, part 5: smoke lingers after the fire goes out

The user (2026-11-19): the smoke "pretty much fades away instantly" once the
fire is out; it should linger and fade slowly, "gone after 3 minutes", not
necessarily realistic.
- New `lingeringFadeSeconds` (0 = old behavior): the lingering room smoke
  fades over this many seconds instead of `fadeSeconds`, along
  `LingeringFadeAlpha` (alpha times the square of the time left). The plume
  and window vents still use `fadeSeconds`.
- S1 11.18: lingeringFadeSeconds 180, fadeSeconds 8 -> 20 (plume and vents).
- Editor test: at +41 s the room was still thick and the plume gone; at
  +117 s nearly clear. A linear curve was tried to stretch it closer to
  3 minutes, but the user had watched the square curve and said it "was
  fading fine. doesn't have to be exactly 3 minutes", so the square stays.
- Fade only, no change to the burning look; no APK built for it yet.

## Session 3 (2026-12-10/11): render settings, "sharp and smooth"

Scene `AnotherScene` (the build list's scene on `dev`), no fire at the start.
QuestPerfProbe holds the view at the spawn, then lights the stove nearest it
and holds a view 2.2 m from it. Steps alternate with baselines because the
smoke keeps building. GPU = VrApi `App=`; budget 13.9 ms.

Before (dev eb2ccca0): eye buffer 1680x1760 (render scale 1.0), MSAA 4x,
foveation 0.5, post-processing on (scene volume: Neutral tonemapping, bloom
0.25 at threshold 1, vignette 0.2; camera FXAA), smoke and flames at 0.35.

| change (commit) | where | GPU before -> after |
|---|---|---|
| post-processing only while PlayerHeatCue's vignette shows (4688604c) | spawn | 12.3 -> 10.7 ms |
| foveation 1.0 while smoke or flames are in view, 0.5 otherwise (999416c1) | stove | 42 -> 37 ms |
| smoke and flames at 0.25 on Quest (ad23462e), user chose from screenshots | stove | 40-44 -> 33-38 ms |
| render scale 1.2 with no smoke in view, 1.0 with smoke (35524c46) | spawn | 10.9 -> 12.0 ms |
| all together vs. before (run 5) | spawn | 12.0 -> 12.0 ms, 72 FPS, sharper |
| all together vs. before (run 5) | stove | 38-44 -> 30-33 ms, 22 -> 26 FPS |

- Post-processing: bloom (~0) and FXAA (~0) cost nothing measurable; the cost
  is the post path itself (an extra copy of the frame and a final pass).
  Headset screenshots with and without it differ by 2% in color or less.
  With smoke in view it measured no saving (likely because the low-res smoke
  composite needs a copy of the frame anyway), and close to a fire the heat
  cue turns it on.
- Render scale: URP sets the XR display's scale from the pipeline asset's
  Render Scale every frame, so `XRSettings.eyeTextureResolutionScale` set at
  runtime does nothing; set `UniversalRenderPipeline.asset.renderScale`. In XR
  it resizes the eye buffers with no extra copy. Each switch drops ~1 frame
  (3 missed in 4 switches), hence the 10 s delay before growing again. 1.25
  cost about the same as 1.2 (12.1 ms); 1.2 at the stove would cost 6-9 ms.
- Measured and left alone: MSAA 2x (-1.7 ms, jaggier), sun shadows off
  (-0.4 ms), skyline shadows off (0), TIC camera off (0), the OpenXR
  performance-level hint SustainedHigh (no change: the GPU already runs at
  level 4, 640 MHz), runtime static batching of the skyline and neighborhood
  (0, +31 MB). Textures: 60 of 63 already at full size with mips and aniso.
- The skyline still costs 1.4-1.7 ms (1.34M triangles in 252 copies of 3
  meshes, 7-9 materials each) and the neighborhood ~1.6 ms: only fewer
  triangles (simpler far meshes, or culling hidden ones) would save that.
- At the stove the CPU main thread is ~21-22 ms (even with every fire effect
  hidden: ~15 ms), so the fire caps near 45 FPS whatever the GPU does.
  Idle fire scripts (1284 on objects not burning) are ~3.7 ms of it (rough).
- Not in Unity 6000.0 / OpenXR 1.16: Multiview Render Regions (6.1+),
  automatic dynamic resolution (6.3+), on-tile post-processing (6.3+), Meta
  compositor sharpening.

### Base scene: render scale 1.2 only when it fits (2026-12-11)

The user's build of `Base` (build list on their working tree) was choppy after
the fire was out: render scale 1.2 there cost 15-19 ms (50-56 FPS) where it
fits in AnotherScene. QuestPerformanceSettings now reads the headset's GPU
frame time (`XRStats` `perfmetrics.appgputime`, XR_META_performance_metrics,
in seconds; matches VrApi App=), uses 1.2 only when the 1 s average at 1.0
times the cost of 1.2 measured in this scene (first guess 1.1) is under 90% of
the frame, leaves it above 92%, and waits 20 s (doubling, up to 160 s) before
trying again. Logged as `[QuestPerformanceSettings] eye buffers ...`.

Same APK of Base, fire put out, user walking the house (`-e perf old` launches
with the settings from before session 3):
| settings | mean FPS | seconds at 71+ | under 60 | GPU mean |
|---|---|---|---|---|
| before session 3 | 62.6 | 28% | 40% | 14.1 ms |
| session 3 + this | 65.0 | 34% | 23% | 13.2 ms |

So Base's house is over budget at render scale 1.0 either way (GPU 10-17 ms
depending on the view); the Dec 8 build that felt smooth was AnotherScene.
Lamp shadows are already off on Quest (Additional Light Shadows off).

## Next steps

At the stove the frame is ~26 FPS after session 3 (GPU ~31 ms, CPU ~22 ms).
1. (Done in session 3: smoke and flames at 0.25.)
2. Near-eye card cap 1.0: +3 FPS, smaller cards right at the face.
3. CPU: profile a development build (main thread ~10.5 ms with no fire).
4. Only a cheaper kind of room smoke (one analytic smoke layer per room on
   Quest, keeping the Ignis plume and vent) gets near 67 up close. That changes
   the approved lingering smoke look: the user decides.

## Tools and how-to

- The scripts that run and read headset checks are in `Tools/QuestPerf/`
  (since 2026-12-14; its README has the build recipe). On the home machine
  Unity is on D:, so adb is under `D:/Unity/Hub/Editor/...`; set `ADB` for
  the scripts where it is elsewhere.
- adb (bundled with Unity):
  `C:/Program Files/Unity/Hub/Editor/6000.0.66f1/Editor/Data/PlaybackEngines/AndroidPlayer/SDK/platform-tools/adb.exe`
- Test builds used package `com.VirtualEmbodimentLab.questperf`, product name
  "Quest Perf Test", output `Builds/QuestPerf/questperf.apk` (git-ignored), so
  the user's own build stays installed. **Gotcha:** BuildPlayer saves Player
  Settings to disk mid-build, so a temporary identifier ends up in
  `ProjectSettings.asset` even after restoring it in memory. Restore the file
  too (or build with the real identifier).
- Probe: `adb shell am start -n <pkg>/com.unity3d.player.UnityPlayerGameActivity -e perf log`
  (timings every 2 s) or `-e perf probe` (A/B steps, 30 s warm-up, 2 rounds,
  results as `[QuestPerf] step ...` lines). In probe mode the view is held
  2.2 m from the burning fire at 1.7 m eye height, so the headset can sit on a
  table: the user turns the proximity sensor off in Meta Quest Developer Hub
  (or tapes it). Edit `QuestPerfProbe.Steps` to change what is measured.
- Capture: `adb logcat -c`, then `adb logcat -v time VrApi:I Unity:I *:S > log`
  while it runs. VrApi lines give FPS, `App=` (GPU ms), `Fov=` (foveation).
  Unity's own GPU timer reads 0 on this setup; use VrApi.
- Building from the MCP: call `BuildPipeline.BuildPlayer` directly in the
  command (about 1.5-3 min; the call reports the build's warnings as an
  "error", read the logged result). `EditorApplication.delayCall` from a
  command never fires. Back up `ProjectSettings.asset` first and copy it back
  after; Unity also leaves or drops two XR `preloadedAssets` lines around builds.
- Editor captures: `RenderPipeline.SubmitRenderRequest(Camera.main, new
  StandardRequest { destination = rt })` (Unity_Camera_Capture fails on the XR
  camera). In Play mode the editor uses Mobile_RPAsset, so the feature runs.
- Never edit a .cs while the editor plays (the MCP locks until Stop).
- Headset screenshots: `adb shell am startservice -n
  com.oculus.metacam/.capture.CaptureService -a TAKE_SCREENSHOT` (display
  awake), saved to `/sdcard/Oculus/Screenshots/<package>-<time>.jpg`, a
  1440x1440 crop of one eye. The probe logs `[QuestPerf] begin <step>` so a
  script can time one to a step. The headset may auto-sync them to the
  owner's Meta account. From Git Bash, set `MSYS_NO_PATHCONV=1` for device
  paths, and give `adb` `< /dev/null` inside `while read` loops.
- Each build rewrites `ProjectSettings.asset` with the test app id and name:
  `git checkout -- ProjectSettings/ProjectSettings.asset` afterwards (when it
  held no real change). Unity rewrites several assets with LF endings over
  the CRLF checkout; those diffs are empty with `--ignore-cr-at-eol`.
- Unity MCP `Unity_RunCommand`: no System.Reflection, no HashSet; Normcore/XRI
  types only via `System.Type.GetType`; a VFX change set via a global takes
  effect the next frame (output blocks run once per frame).

## Gotchas found

- VFX Graph Custom HLSL: an attribute counts as written only where the code
  assigns it (`attributes.size = ...`). Passed to a function it is read-only and
  the change is silently dropped. Dump generated code with
  `VisualEffectResource.GetShaderSource` (reachable from the builder assembly).
- The window vent graph (Ignis-derived) drops particles outside its `Spread`
  sphere; IgnisSmokeDiffusion sets `Spread_center/radius` on the strip.
- Rooms joined without a door header measure as one room (kitchen + hallway +
  bathroom in S1 11.18).
- `Mobile_Renderer`'s post data can be auto-filled in the editor while the file
  says null; builds use what is loaded in the editor.

### What the house costs (2026-12-11, `-e perf house`, AnotherScene, commit 3bc04c89)

View inside, about 2 m from the kitchen stove, no fire; GPU = VrApi App=.
| change | facing the stove | turned around (rest of the house) |
|---|---|---|
| baseline | 11.8-12.3 ms | 9.3-11.1 ms |
| outside scenery hidden (Silhouettes, Neighborhood, Buildings) | **8.5 ms** | **3.5 ms** |
| MSAA 2x | 10.4 ms | 9.9 ms |
| sun shadows off | 10.8 ms | ~10.2 (no change) |
| render scale 0.9 | 11.0 ms | |
| foveation 1.0 | 11.4 ms | |
| lamps per object 2 (before 2026-12-10) or 0 | no change | no change |

The outside scenery (2.19M triangles: Silhouettes 1.34M in 252 renderers of 3
meshes, Neighborhood 0.72M in 465, Buildings 0.13M in 28) is drawn behind the
walls: AnotherScene has no baked occlusion culling and only 7 of 88 wall
renderers are Occluder Static; the scenery is not Occludee Static.

Correction: the probe's "inside" view is in a Neighborhood house
(`Neighborhood/OtherSideOfStreet/House`, the burnable stove nearest the spawn),
not the HouseGenerator house. Hiding Neighborhood also hid the walls around
the camera, so 8.5 / 3.5 ms overstate what the scenery alone costs.

### Occlusion culling in AnotherScene (2026-12-11)

The committed scenes pointed at occlusion data that does not exist
(guid b80c054e...), so nothing was ever occlusion-culled. Changes:
- Walls, Floors and Ceilings of every generated house (HouseGenerator and
  Neighborhood, 261 renderers; 21 were already set) are Occluder Static and
  Occludee Static. Windows (glass) and doors stay off, so they never block.
- Baked with smallest occluder 1 m, smallest hole 0.25 m, backface 100, no
  Occlusion Area (the whole scene gets view cells): 407 KB of Umbra data in
  `Assets/Scenes/Scenarios/AnotherScene/OcclusionCullingData.asset`.
- `OcclusionSafeEffects` (new, every scene) turns occlusion culling off for
  VFX Graph renderers: their bounds are set by hand in each graph, so smoke
  that drifted through a doorway could be culled with its bounds behind a
  wall. Particle systems still cull normally.

Headset (`-e perf house`, house5.log; GPU = VrApi App=, no fire):
| view | occlusion on | occlusion off (same run) | before the bake (house1) |
|---|---|---|---|
| outside at the spawn | 10.2 ms (1.2) | 12.5 ms (1.2) | 12.2 ms (1.2) |
| inside, facing the stove | 9.4 ms (1.0), 9.9 ms (1.2) | 12.3 ms (1.2, then 1.0) | 11.8-12.3 ms (1.0) |
| inside, turned around | 6.7-6.9 ms (1.2) | 10.3 ms (1.2) | 9.3-11.1 ms (mostly 1.2) |

The render scale in brackets: QuestPerformanceSettings' adaptive sharpness
ran during both probes and switched between 1.0 and 1.2 mid-step, so compare
like with like; here 1.2 costs only 2-6 % more. With occlusion, it went to
1.2 at 12:39:26 inside and stayed there for the last two minutes of the run.
Before the bake, facing the stove, 1.2 took 13.2-13.5 ms and it fell back to
1.0 within 2 s each time. So the bake buys the sharper picture inside, too.

With occlusion on, what is left of the scenery is small: hiding the skyline
(Silhouettes) saves 0.5 ms facing the stove and nothing turned around;
hiding Buildings saves nothing. MSAA 2x saves 0.4-1.1 ms, so it is not needed.
Headset screenshots with occlusion on and off look the same, outside and
inside. In the Editor, renders of 7 views (spawn, the neighborhood kitchen
both ways and out of its window, the main house's hallway and kitchen) match
pixel for pixel with occlusion on and off. A test cube drawn on top of
everything, placed 25 m away behind the walls, is culled; one in plain view
is not.

The first frame that draws scenery never seen before can hitch (the 247 ms
frame when occlusion was first turned off outside): shader pipelines are
built on first draw. That was already true of anything first seen by turning
the head.

Base has the same problem: none of its 270 Walls/Floors/Ceilings renderers is
an occluder, and its 11:02 bake (11.6 KB, uncommitted) only knows about 31
furniture pieces.

#### With the fire (`-e perf fire`, fire1.log, commit 7504a806)

Same run, 2.2 m from the burning stove, occlusion culling switched off between
baselines (render scale 1.0 throughout: smoke in view):
| | occlusion on | occlusion off |
|---|---|---|
| pair a | 24.9 ms, 32 FPS | 31.1 ms, 26 FPS |
| pair b | 26.4-27.3 ms, 29-31 FPS | 33.3 ms, 26 FPS |
| later, more smoke | 30.5 ms, 27 FPS | 38.4 ms, 24 FPS |

The fire makes occlusion worth 6-8 ms rather than the 2.6 ms without it. My
guess, not checked: the fire's lights make every scenery object it lights
more expensive, so culling those objects saves more. Each switch to "off"
logged "VFX Graph effects kept out of occlusion culling: 85 of 85" (93 of
94 once: an effect born within the guard's 0.5 s scan), so the guard works on
the headset. The screenshot pairs a few seconds apart (fire-view-a/b,
fire-no-occlusion-a/b) show the same soft billowy smoke, flames and red glow,
with no piece of smoke or flame missing.

A Unity Android build kills the adb server when it quits, which cuts any
headset run's logcat short: never build while a run is going.

### Occlusion culling in Base (2026-12-11, commit c0f419ac)

Same treatment as AnotherScene: 270 Walls/Floors/Ceilings renderers are
Occluder and Occludee Static (none were), baked with the same settings (402
KB of Umbra data). That replaces an uncommitted 11:02 bake that knew only 31
furniture pieces. Editor: 9 views in and around the main house (spawn, front
door, kitchen both ways, hallway, out of four windows) match pixel for pixel
with occlusion on and off; a test cube 25 m behind the walls is culled.

Headset (questperf package built from Base, basehouse1.log and
basefire1.log; GPU = VrApi App=). Base's kitchen fire burns from the start, so
smoke is always "in view" and the render scale stays 1.0:
| view | occlusion on | occlusion off (same run) |
|---|---|---|
| outside at the spawn | 8.8-8.9 ms | 11.7-13.3 ms |
| inside the kitchen (house probe, view a) | 9.8-10.1 ms | 18.3 ms, 47 FPS |
| inside, turned around (view b) | 11.5 ms | 16.8 ms, 50 FPS |
| 2.1 m from the burning kitchen stove | 13.2-13.9 ms, 63-65 FPS | 24.2-25.2 ms, 37 FPS |

Each switch to "off" logged all VFX Graph effects kept out of culling (27-38
of 27-38). The fire screenshot pairs show the same smoke and flames.

Frame pacing, not occlusion: every Base step misses about 5 refreshes a
second (19 of ~260 frames, longest 28 ms = two refreshes), whatever the GPU
time (8.9-13.9 ms). The GPU sits at its lowest clock (456 MHz) and is 74-78 %
busy. AnotherScene's house run missed none in the same steps. The CPU main
thread is 10-12 ms in Base against 8-9 ms in AnotherScene. This is the next
thing to find: it would explain "buttery smooth, then jittering" in Base.

### Base's missed frames: the thermal camera's heat update (2026-12-11, commit d8027279)

Cause: `ThermalRadiationManager` ran its whole update in one frame every 0.2 s,
the five-a-second rhythm of the missed frames. It runs only while something is
hot: every hot surface was checked against all ~550 `HazardTemperature`
surfaces (a native closest-point call each) with a `RaycastAll` per nearby
pair. With Base's kitchen fire (~60 hot surfaces, 37 burning) that was 34k
pairs and ~2,750 rays per update. In the Editor profiler (Play mode, 300
frames) it took 8.6 ms on average in the slow frames and none otherwise, every
~22 frames, the only marker that jumped. AnotherScene's runs had no fire, so it
never ran there. Surfaces stay hot after the fire is out, which fits the user's
"choppy after the fire is out".

Fix: a pass is spread over frames with a fixed work budget per frame and
applies its result to every surface at once when it ends. Within a pass,
bounds are read once, the closest point is computed in managed code, rays reuse
a buffer, and no ray is cast for heat that could not beat what a surface
already got this pass. Ruled out on the way: Ignis `FireTrigger` (5 Hz too,
but 0.15 ms a second in total).

TIC heat unchanged: with the game paused, the old algorithm run on the same
state heats the same 131 surfaces with total heat 9.65 against 9.63 applied by
the new code. 18 surfaces differ by over 0.001 (max 0.034), less than the old
algorithm's own change over 40 frames (25 surfaces, max 0.049).

Editor, Base, fire burning: worst frame 18.3 -> 9.3 ms, slow frames
(PlayerLoop over 1.5x median) 16 -> 0 of 300; the manager costs at most
0.56 ms in a frame, 0.24 ms on average.

Headset (questperf package built from Base, basehouse2.log and basefire2.log
against basehouse1/basefire1; same probe steps):
| view | before: FPS, missed, longest | after: FPS, missed, longest |
|---|---|---|
| outside at the spawn | 67-68, 18-20 of 270, 28 ms | 72.0, 0 of 289, 15-16 ms |
| inside, view a | 67.3, 19 of 270, 28 ms | 72.0, 0 of 290, 15 ms |
| inside, turned around (view b) | 66-67, 19 of 266-270, 41 ms | 72.0, 0 of 289, 15 ms |
| 2.1 m from the burning stove | 62-65, 19-20 of 250-260, 28-43 ms | 72.0, 0-1 of 288, 15-25 ms |

The CPU main thread went from 10.3-10.7 to 9.5-9.9 ms in the house. At the
stove the GPU time also fell, 13.2-13.9 to 11.8-12.4 ms. With occlusion off the
stove view is still GPU bound (22 ms, 42-43 FPS). Remaining: one late frame
(25-27 ms) in two of the twelve fire steps, cause not looked at yet. The house
run's setup line logged foveation=0.50 post=True at its start (basehouse1:
1.00 and False); VrApi shows Fov=3 throughout both runs.

### A free walk through Base with the heat fix (2026-12-13, `-e perf walk`)

`-e perf walk` (commit 2fe8edf9) writes one CSV line a second to
`/sdcard/Android/data/com.VirtualEmbodimentLab.questperf/files/` while someone
walks with the cable out: logcat keeps only the last minute or so of a walk.
Ignore the first second after a resume: its frame timing carries the pause.

The user walked Base for 2.2 minutes with hand tracking (head at 1.3-1.5 m,
4-18 m around the spawn), with the house fire burning; smoke or flames were
drawn in every second of it. Before that the headset lay on the table at the
spawn for 2.5 minutes.
| part | seconds | missed frames | seconds with none missed | under 60 FPS | GPU over 13.9 ms | CPU main thread |
|---|---|---|---|---|---|---|
| on the table, at the spawn | 148 | 0.1 a second | 97% | 1 s | 0 s | 9.7 ms |
| walking | 134 | 6.7 a second | 36% | 61 s | 59 s | 9-11 ms |

The CPU kept up throughout; the missed frames all come from the GPU, which
needed 13-22 ms (mean 13.9) while the view was full of smoke. With GPU time
at 11-13 ms the walk ran at 66-67 FPS with under 2 missed a second; at 14-16
ms, 58 FPS with 8-10; at 16-19 ms, 49-54 FPS with 12-23. The heaviest spots
were 8-12 m from the spawn (GPU 16-22 ms); near the spawn it stayed at
12-13 ms. Smoke and flames already draw at 0.25 resolution and the render
scale was 1.0 with foveation 1.0, so the cost is the amount of smoke drawn,
not the eye buffer size. SpaceWarp, which the 6.3 trial found smoother in the
same scene, needs Unity 6.3, whose smoke looks different (being looked into).
Log: questperf-walk-20261213-184738.csv, kept in the session notes folder.

### Outside the house: the skyline, the truck and the street (2026-12-13/14)

Walk 6 (questperf-walk-20261213-233956.csv, with the flame fade, flames at
0.35 and the smoke thinning away from the fire's room) held a mean of 70 FPS
inside the house (3 of 50 seconds under 60, GPU 10.5 ms) but 65 outside (11 of
49 under 60, GPU 12.0 ms). Walking the front yard facing west (yaw 242-297)
it fell to 39-49 FPS for 7 seconds with the GPU at 20-24 ms; out of the front
door facing south, 44-49 FPS at 18-22 ms; facing east, 72 FPS at 10-12 ms.
Drop the last minutes of that log: the headset lay on the floor (constant
pose, y 0.57, a flat 20 FPS).

What the view holds: ENVIRONMENT/Silhouettes, a 1.34M-triangle skyline 317 m
and more from the house; ENVIRONMENT/Buildings (125k, from 22 m); the street's
houses (Neighborhood/OneSideOfStreet and OtherSideOfStreet, 526k, from 11 m,
most of it on renderers with their own colliders); and a Ford F250 pickup
parked across the street (369k triangles, glTF materials, at x 0-2.6, z -8 to
-15). None has LODs. Each depth copy of the low-res smoke draws all but the
skyline again, and outside the flames at 0.35 had a copy of their own.

`-e perf outside` (outside1.log, walk 6 plus the skyline baked), GPU ms:

| spot | now | skyline as geometry | no street | no truck | one depth copy | no depth copy | foveation 0.5 | eye 1.2 | both |
|---|---|---|---|---|---|---|---|---|---|
| west (8.0, -2.3) yaw 277 | 16.2 | 16.6 | 11.0 | 12.0 | 13.5 | 12.0 | 16.2 | 17.7 | 18.9 |
| southwest (11.6, -2.1) yaw 242 | 16.5 | 20.1 | 12.0 | 10.9 | 14.1 | 11.7 | 17.9 | 18.6 | 21.2 |
| front door (2.0, -1.5) yaw 156 | 13.0 | 16.9 | 11.5 | 9.3 | 11.0 | 10.6 | 13.6 | 14.5 | 15.4 |
| east (5.8, -1.6) yaw 89 | 10.6 | 10.9 | 10.3 | 10.9 | 9.6 | 10.8 | 10.6 | 11.0 | 11.6 |

The skyline also looked wrong on the headset: dark blocks with faint,
crawling windows. The camera's near plane is 0.01 m and its far plane 1000 m;
with a 24-bit depth buffer that leaves depth steps of about 1 m at 400 m, so
the window faces a few cm in front of the walls z-fight. An editor render
(float depth) shows the windows, as does the bake below.

Changes, in walk7.apk (installed; not measured yet: the room went dark at
00:30 and the headset stopped tracking, "Images too dark", its boundary
dialog holding the app):

- FarSceneryBackdrop (new) renders the far scenery once at start-up into a
  2048 mipmapped cubemap from the eye (near plane 75 m), sets it as the
  Skybox/Cubemap material's `_Tex` and turns the 252 renderers off: 52 ms on
  Quest 3. QuestPerformanceSettings' Bake Far Scenery.
- Outside the house (IgnisSmokeDiffusion.InsideRoomsAt, the rooms' clip
  boxes), the flames share the smoke's resolution and depth copy;
  inside they keep 0.35.
- Depth Copy Skip Roots: the truck, ENVIRONMENT/Buildings and the street's
  collider-free renderers move to the FarScenery layer, which the depth copy
  skips. Renderers with colliders stay, to keep physics. Smoke behind the
  truck would now show over it; `-e perf outside` ends with a spot behind
  the truck to check.
- The viewer's in-smoke fog starts 0.3 m below the bottom of the smoke volumes
  (Viewer Smoke Below Layer): with the layer banked to 1 m, the view clears
  below 0.7 m and is fully hidden from 1.2 m. The visible layer is unchanged.

The street's 526k triangles are mostly furniture inside the neighbors'
houses: Gas_Stove x7 184k (26k each), Cloth 98k, bathtub 87k, BedPillows
34k, sofa_2 33k; the generated walls (unnamed meshes, opaque Brown/Ivory
Lit) are 46k. Most of it has colliders, so it stays in the depth copy.

Ready to run with light (both modes are in walk7.apk): `-e perf outside`
(each change against the old way, no furniture in the neighbors' houses,
the truck's shadow from its body only, no sun shadows, and smoke over the
truck) and `-e perf rooms` (in-smoke at
1.65, 1.2, 0.9 and 0.7 m in five rooms). Writing `walk` to
`perf-mode.txt` in the app's files folder starts a walk log on a launch from
the app library, which passes no extras (not yet seen working).

Walk 7 measured (2026-12-14, `-e perf outside`, GPU ms, 72 FPS unless
noted; walk 6 settings with the skyline baked in brackets):

| Spot | Walk 7 | Flames' own copy | Street and truck in the copy | No truck | No neighbor furniture | Truck shadow from body | No sun shadows |
|---|---|---|---|---|---|---|---|
| West | 11.7 (16.2) | 13.2 | 13.2 (70 FPS) | 10.3 | 10.7 | 11.1 | 11.0 |
| Southwest | 12.9, 69 FPS (16.5) | 14.4 (62) | 14.6 (62) | 10.6 | 10.8 | 12.1 | 11.8 |
| Door | 10.3 (13.0) | 10.5 | 11.1 | 8.1 | 10.2 | 10.3 | 9.8 |
| East | 9.3 (10.6) | 10.3 | 9.5 | 9.3 | 9.7 | 10.1 | 9.5 |
| Behind the truck | 11.1 | | 12.7 (70) | | | | |

Weaker foveation and 1.2x eye buffers still cost 0.5-2 ms outside, too much
facing southwest. The neighbors' furniture does not show from the street
(shots at all three spots look the same without it). Behind the truck,
the house's smoke drew over the truck's cab as a grey patch.

Walk 8 (user's choice): QuestPerformanceSettings' Hidden Furniture Roots
stops drawing every renderer with a named mesh in the two rows of neighbor
houses (132 renderers, 480k triangles; colliders stay), and the truck is
back in the smoke's depth copy.

`-e perf rooms` (walk 7), how deep the head is in the smoke (0-1), with
GPU time 9-12 ms and 72 FPS everywhere:

| Room | 1.65 m | 1.2 m | 0.9 m | 0.7 m |
|---|---|---|---|---|
| Kitchen (fire) | 1.00 | 1.00 | 0.80 | 0.40 |
| Hall | 0.82 | 0.82 | 0.33 | 0 |
| Front room | 0.57 | 0.57 | 0.23 | 0 |
| Back room | 0.30 | 0.30 | 0.12 | 0 |
| Far corner | 0.30 | 0.30 | 0.12 | 0 |

Thickest in the burning room and thinner farther away, as asked; getting
down to 0.7 m clears the view everywhere but the kitchen, where the layer
has banked lower.

Walk 8 measured (2026-12-14, `-e perf outside`, GPU ms; walk 7 in
brackets): west 10.7 (11.7), southwest 11.8-12.2 at 72 FPS (12.9, 69 FPS),
door 10.7 (10.3), east 9.9 (9.3), behind the truck 11.7 (11.1). 72 FPS at
every spot; the device log reports 133 furniture renderers hidden. Behind
the truck the grey patch is gone, though the head sat a little differently
this run, so the venting window no longer lined up behind the cab; with
the truck in the depth copy, as in walk 7's street-in-the-copy step that
removed the patch, smoke behind it is hidden. Weaker foveation or 1.2x eye
buffers still drop facing southwest to 65-71 FPS.
