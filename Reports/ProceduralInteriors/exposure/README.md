# Residential variety and fire spread

[Compare all three versions](../explorer.html) · [Current measurements](results.csv) · [Previous report](../retest/README.md) · [Previous measurements](../retest/results.csv)

**Try input 25845 in the viewer.** Leave the stove burning, then switch to **Stop just after first spread**. In Unity the wall above the stove caught at 19.5 seconds. Turning off the stove fire left that wall burning. It lit a cloth at 67.5 seconds and the cloth lit a box at 85.5 seconds. Spread ended there. Without intervention the model predicts 25 secondary ignitions in the same house. Dots in the viewer mark past ignitions, including fires that have since gone out.

## How much do the layouts vary?

The comparison uses the same 100 requested seeds as the [previous run](../retest/README.md) at `945b89ec`. In each run, 50 houses have one story, 25 allow different upstairs partitions, and 25 repeat the lower partitions. Each layout uses the six-room setting with full clutter. All furniture and props come from this project.

| Measure | Previous | Current |
|---|---:|---:|
| Different ground outlines, ignoring rotation and reflection | 72 | 99 |
| Ground-floor door patterns with room types | 23 | 52 |
| Whole-house door patterns with room types | 26 | 58 |
| Whole-house door patterns ignoring room types | 15 | 33 |
| Median living room | 42 m² | 28 m² |
| Median family room | 52 m² | 28 m² |
| Median hallway | 26 m² | 16 m² |
| Living and family rooms over 40 m² | 75 of 125 | 0 of 145 |
| Dining rooms without a window | 11 of 100 | 0 of 100 |
| Median floor area, one story | 156.5 m² | 129.5 m² |
| Median floor area, two stories | 351 m² | 336 m² |
| Furniture and props per 10 m² | 5.62 | 5.81 |
| Blocked same-floor openings | 0 of 1,129 | 0 of 1,076 |

The [analysis](../analyze.py) counts rooms linked by at least one door. It treats a double-width door as one link and all bedrooms as the same type. It compares the graphs for each floor in order, ignoring room numbering, wall lengths, furniture and orientation. The second count ignores room types too. The outline measure uses only occupied ground tiles and ignores the interior. A different footprint can still play like the same house. The most common whole-house pattern with room types appears 12 times.

The new [residential layouts](../../../Assets/Scripts/ResidentialCourt.cs) vary which rooms open into the center, whether dining or living space connects the wings, and how a short hall serves the bedrooms. Entrances face all four directions. Seven one-story homes have a bedroom and study, while 43 have two bedrooms. The two-story homes have three or four bedrooms and two or three baths. Of 25 houses allowed to vary upstairs, 19 actually changed their partitions. The [earlier layouts](../../../Assets/Scripts/ResidentialPlan.cs) are still in use.

All 100 requested seeds built on the first try. A second build reproduced each house and its fire forecasts. All 1,075 room records were connected, each house had one physical front door, and stairs and shared rooms were reachable without crossing a bedroom or bathroom. The physics checks included door clearances, a 0.62 m walking path inside rooms, smoke volumes and matching fire and water hitboxes.

There are 13,505 items across 23,245 m², including 909 movable props and 63 distinct item names. All 260 bedrooms have a bed and window. All 175 bathrooms have a toilet, sink and tub. Each living room has seating and a TV. All 100 kitchens have a stove, fridge and work surface and connect directly to dining space with four to six chairs.

## Visual review and real homes

I reviewed overhead Unity renders of all 150 floors with the roof hidden and neutral wall and floor colors. The [viewer](../explorer.html) marks openings beneath door headers.

| Input | Previous | Current |
|---|---|---|
| 136711 | [Long cross hall](../retest/views/136711-ground.png) | [Short 8 m² hall and north entry](views/136711-ground.png) |
| 382200 | [Ground floor](../retest/views/382200-ground.png) | [Compact kitchen and east entry](views/382200-ground.png) |
| 564337 | [Upper floor](../retest/views/564337-upper.png) | [Loft, family room and 18 m² laundry](views/564337-upper.png) |

For homes of at least 3,500 ft², the table compares the mean share of each house devoted to each use against [NAHB's Spaces in New Homes, Table 1](https://www.nahb.org/-/media/NAHB/news-and-economics/docs/housing-economics-plus/special-studies/2019/special-study-spaces-in-new-homes-march-2019.pdf#page=3). Membership changed as the plans got smaller. The generator counts the stairs on both levels and lacks some spaces found in real houses, including dedicated closets and garages.

| Room group | Previous, 41 homes | Current, 36 homes | NAHB large homes |
|---|---:|---:|---:|
| Bedrooms | 28.3% | 24.9% | 26.5% |
| Bathrooms | 5.7% | 11.9% | 11.8% |
| Kitchen | 7.2% | 7.7% | 10.5% |

The largest bathrooms in the first pass reached 30 m². Moving the upper partition toward the service room where both doors still fit brought the maximum to 24 m². Large kitchens remain relatively small. Recessed wings are easy to recognize across several plans, and some upper rooms still have more open flooring than their furnishings need. The area comparison is a visual design reference. The houses have not been assessed for building-code compliance.

## What makes something catch

[FireTransfer](../../../Assets/Scripts/FireTransfer.cs) traces routes across floor tiles, through real openings and up stairs. Paths lose strength with distance and openings. A hall can carry heat even if a side table is present. To pass beyond another furnished room, something there has to catch first. Walls block direct transfer. The route is baked at generation time.

[FireExposure](../../../Assets/Scripts/FireExposure.cs) tracks heat separately for each fuel every half second. The source's fuel, age, temperature, remaining flame coverage, nearby fires and the receiving item's resistance all matter. Small clutter can catch readily and burn out quickly. The hottest source contributes most, with a bounded contribution from neighbors. If a source goes out, its contribution stops. Exposed fuel cools, while objects already burning keep their own lifetime and can ignite new objects.

The [Unity timeline](../../../Assets/Scripts/FireSpreadTimeline.cs) now previews what would happen with no intervention. The default 15 seconds is the earliest allowable spread and 600 seconds ends evaluation of new ignitions. Neither forces an ignition or puts out a burning item. Existing hand-authored timelines still use their scheduled times and check that the source is burning. Regenerate a house to use the new model. The saved Base scene was left alone.

The design draws on the roles of heat transfer, fuel and geometry described in [NIST's Fire Dynamics overview](https://www.nist.gov/el/fire-research-division-73300/firegov-fire-service/fire-dynamics). All values are gameplay tuning. This model cannot predict real ignition times or safe conditions.

## Intervention tests on 100 matched homes

Each run starts with one stove and 25 possible secondary targets. Counts below exclude the stove. These are deterministic model runs over the generated Unity geometry. The separate Play Mode tests below exercise the live fire components.

| Action | Result |
|---|---|
| No intervention | 2,049 secondary ignitions across 100 homes, with 6–25 per house. Only 51 houses reached all 25. Fire reached upstairs in 22 of 50. |
| Put out the stove one second before the first predicted spread | Zero secondary ignitions in all 100 homes. |
| Keep the stove at 35% output | First spread was delayed in all 100. The median moved from 19.5 to 56 seconds. |
| Put out only the stove just after the first ignition step | 1,308 secondary ignitions. The total fell in 37 homes. In 67 homes another object ignited later. The other 33 had no later spread, including one where two objects caught together. |
| Put out every burning kitchen item once, at the first ignition elsewhere | In 91 homes, fire already outside the kitchen ignited more objects outside it. The remaining nine saw no further spread outside. |

The first balance pass gave a burning cloth enough influence to sustain almost every chain. Only one house saw fewer ignitions after an early stove knockdown just after the first catch. The revised model gives small items less fuel and lets heat dissipate faster after a strong source disappears. The [automated checks](../../../Assets/Editor/ProceduralHouseChecks.cs) also isolate a severed branch, a second live route to the same target, an already burning downstream object, residual cooling and source burnout.

## Play Mode

I saved and reopened generated copies in Unity 6000.0.66f1, connected to an offline Normcore room and used Ignis to apply suppression. Each test checked all potential targets, including ones absent from the predicted spread. After final knockdown the spread clock had to stop and an attempted 700-second skip had to leave all targets inactive.

| Input | Test | Observed result, excluding stove |
|---|---|---|
| 25845 | Stove out after the first ignition | 3 caught, including 2 after the stove was out |
| 25845 | Run without skips until after the kitchen knockdown | At 51.5 seconds, 6 kitchen fires were put out. One dining chair was burning. Twenty seconds later 3 chairs and the table were burning. |
| 303010 | Uninterrupted, then repeat with stove out after first ignition | 25 versus 1. The burning cloth survived, then spread stopped. |
| 382200 | Uninterrupted, then repeat with partial suppression | 25 without intervention. With 65% of the extinguishing radius applied, the stove was still burning and no other object had caught at 18.6 seconds, past the normal 17.5-second first catch. |
| 493066 | Uninterrupted | 8 caught, all on the ground floor |
| 564337 | Uninterrupted, then repeat with early knockdown | 24 caught, 9 upstairs. Zero caught with early knockdown. |
| 706879 | Suppress all active fires halfway through the forecast, then repeat with only the stove suppressed after first spread | 8 at the halfway checkpoint. All 14 predicted targets eventually caught in the stove-only run. |

The continuous test ran Unity at four times normal speed. Most other cases accelerated the spread clock with **Skip Ahead**. That shortcut advances heat and fuel age, while Ignis visuals and their cleanup still use Unity time. The partial-spray test waits for local input to resume after the synchronized start and checks that Ignis registered the intended radius. These are offline lifecycle tests with the avatar disabled. No active OpenXR runtime was available. Headset movement, live tool aiming and multi-client play remain unverified.

## What to improve next

**Review the one-story, six-room house shape first.** Some generated houses have an odd exterior outline even when room access and furnishing checks pass. The exact seed was not recorded. In the [viewer](../explorer.html), select **Current** and **One story** to review the 50 matching samples with hallways both on and off. Compare [136711](views/136711-ground.png) and [382200](views/382200-ground.png) as starting points. Check whether deep recesses or narrow connections between wings explain the shape before changing the generator.

1. **Make doors and ventilation matter during play.** Track doors opening and closing, then update heat paths through them. The model currently treats all generated openings as open and allows stair transfer upward. It has no airflow or oxygen model.
2. **Vary ignition sources.** All 100 houses defaulted to the stove. Use the seed to vary electrical faults, appliance fires and furniture fires.
3. **Track water saturation.** Let wet materials resist ignition and dry over time, including objects sprayed before they catch.
4. **Add compact floor plans and storage.** Break up the repeated recessed wings with more rectangular layouts, fitted closets, garages and smaller service areas. Spend more of the large-house area budget on kitchens.
5. **Test online and on hardware.** Compare two clients through ownership changes and late joins. The network shares fire state, but partially accumulated heat is local. Measure frame time and check stair clearance with a headset.

## Reproduction

Use a disposable copy of [Base](../../../Assets/Scenes/Scenarios/Base.unity) and keep Residential Layout enabled. The two report scripts run from the copy's `Assets/Editor` folder.

1. Run Unity with `-batchmode -nographics -executeMethod ProceduralHouseChecks.Run -quit`, then repeat with `ProceduralHouseChecks.RunResidentialMatrix`. The extra 100 cases use four to eight rooms, both floor counts, variable clutter and seeds `2000003 + 7907 × i`, with i from 0 to 99.
2. Run [ResidentialSweep](../ResidentialSweep.cs) with `-batchmode -nographics -executeMethod ResidentialSweep.Run -quit`. It writes `audit.jsonl` at project root. The matched seeds are `10007 + 7919 × i` for the same index range. Odd sample numbers request hallways.
3. Run `python3 Reports/ProceduralInteriors/analyze.py /path/to/audit.jsonl --exposure` to update the current [CSV](results.csv) and [interactive viewer](../explorer.html). Pattern IDs group equivalent layouts within the run. The CSV's `fire_targets` counts forecast ignitions and `eligible` counts candidates.
4. For [ReplaySpread](../ReplaySpread.cs), disable audio, set `AUDIT_SAMPLE` and `AUDIT_MODE`, and use `-batchmode -nographics -executeMethod ReplaySpread.Go` without `-quit`. The harness saves a separate test scene and exits the editor. Use `control` for samples 38, 48, 62, 71 and 89, `cut` for 3, 38 and 89, `early` for 71, `partial` for 48 and `room` for 3.
