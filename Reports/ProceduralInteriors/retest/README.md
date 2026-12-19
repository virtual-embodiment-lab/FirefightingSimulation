# Residential layout retest

[Latest layout and fire tests](../exposure/README.md) · [Compare the same inputs in the interactive viewer](../explorer.html#revised) · [Revised measurements](results.csv) · [Original measurements](../results.csv) · [Original audit](../README.md)

All **100 original inputs** built on the first attempt in Unity 6000.0.66f1. Rebuilding each house reproduced its room tiles, furniture, windows, connections, entrance and fire schedule. The most visible improvement is access. Bedrooms and bathrooms no longer serve as the only passage to another bedroom, the kitchen, dining room or stairs.

## Same inputs, before and after

The original run used revision `9a5f811b`. The revised run kept the same settings and requested seeds. The original generator sometimes advanced the seed on failure, so the rows match by requested input.

| Measure | Original | Revised |
|---|---:|---:|
| Houses needing a different seed | 23 of 100 | 0 of 100 |
| Missing a bedroom, bathroom or kitchen | 12 of 100 | 0 of 100 |
| A private room was the only route to a key destination | 75 of 100 | 0 of 100 |
| A bedroom could only be reached through another bedroom | 64 of 100 | 0 of 100 |
| Stairs reachable only through a bathroom | 19 of 50 | 0 of 50 |
| Two-story houses without an upstairs toilet | 41 of 50 | 0 of 50 |
| Houses with a windowless bedroom | 12 of 100 | 0 of 100 |
| Bathrooms measuring 3 m² or less | 92 of 184 | 0 of 150 |
| Direct kitchen and dining connection when both exist | 7 of 61 | 100 of 100 |
| Median one-story area | 310 m² | 156.5 m² |
| Median two-story area | 536 m² | 351 m² |
| Median bedrooms in two-story houses | 8 | 4 |
| Furniture and props per 10 m² across the sample | 4.5 | 5.6 |
| Blocked interior openings in the physics check | 0 of 1,106 | 0 of 1,129 |

The final houses contain **14,375 furnishings and props** across 25,575 m², down from 19,332 across 43,363 m². The smaller houses are about 26% more densely furnished. The revised run uses 63 distinct item names and includes 966 movable props. All 305 bedrooms have a bed and a window. All 150 bathrooms have a sink, toilet and tub. Each kitchen has a stove, fridge and work surface. Each living room has a sofa and TV. The dining rooms have four to six chairs apiece.

## What changed between runs

The [residential planner](../../../Assets/Scripts/ResidentialPlan.cs) arranges the common and private rooms side by side or, for six-room homes, front to back. A hall or shared living area serves the private rooms. The planner aligns bathrooms and stair openings across floors. The room builder now uses the checked window positions. The general subdivision path remains available for specialty presets, incompatible dimensions, taller buildings and the **Residential Layout** toggle in the Inspector.

The first revision passed the route checks but left 13 kitchens without a fridge, 22 living rooms without a sofa, 29 dining rooms with fewer than two chairs, and 65 bathrooms without a tub. I reviewed [ProcTHOR's candidate scoring](https://github.com/allenai/procthor/blob/main/procthor/generation/floorplan_generation.py), its [object priorities](https://github.com/allenai/procthor/blob/main/procthor/generation/objects.py), and [Fitting Placer's furniture relationships and clearances](https://github.com/david-dot/FittingPlacer). The revised [decorator](../../../Assets/Scripts/RoomDecoration.cs) tries up to eight in-memory arrangements when a room lacks an essential item or group. Only the selected arrangement consumes the movable-item budget and creates Unity objects. All models come from this repository.

Two test inputs exposed a recessed wall that ended one tile before the upper landing. The landing now respects that wall. An additional sweep over four to eight rooms caught a laundry room separating the kitchen and dining room in 20 of the first 100 cases. Keeping that pair adjacent fixed all 20. All 100 additional cases then passed, including checks for private routes, the furniture groups, stairs, smoke coverage, collisions and scheduled fire spread. The original 100 also passed again after that change.

## Visual review and remaining differences

I inspected overhead Unity renders of all 150 revised floors with roofs hidden and neutral materials on walls and floors. The viewer marks the actual openings, which can be hard to distinguish under door headers in the renders. Try **Stair access** on input 706879. The route changed from a bathroom entrance to a living room entrance, and the upper stairs now lead to a loft.

| Matched view | Original | Revised |
|---|---|---|
| 136711, ground floor | [Oversized bathroom](../views/136711-ground.png) | [Bathroom and two bedrooms off the hall](views/136711-ground.png) |
| 382200, ground floor | [Single room](../views/382200-ground.png) | [Six furnished rooms](views/382200-ground.png) |
| 564337, upper floor | [Fragmented bedrooms](../views/564337-upper.png) | [Loft, laundry, bath and three bedrooms](views/564337-upper.png) |

The shared hall and independent bedroom entrances are closer to the [Habitat Missoula plan](https://www.habitat.org/sites/default/files/2-Missoula-Montana.pdf#page=2). The upstairs mix of bedrooms, laundry and loft resembles the [Harmony plan](https://cdn.tollbrothers.com/models/harmony_10787_/floorplans/harmony.pdf). For homes at least 3,500 ft², these are the mean shares of each house's area compared with the large-home column in [NAHB's Spaces in New Homes, Table 1](https://www.nahb.org/-/media/NAHB/news-and-economics/docs/housing-economics-plus/special-studies/2019/special-study-spaces-in-new-homes-march-2019.pdf#page=3).

| Room group | Original, 66 large homes | Revised, 41 large homes | NAHB large homes |
|---|---:|---:|---:|
| Bedrooms | 49.6% | 28.3% | 26.5% |
| Bathrooms | 11.1% | 5.7% | 11.8% |
| Kitchen | 10.9% | 7.2% | 10.5% |

Bedroom allocation is much closer. Large houses still devote relatively little floor area to baths and kitchens. The fixed six-room sample gives every single-story house two bedrooms and every two-story house two baths. Some family rooms and halls feel oversized, and 11 dining rooms lack an exterior window. There are 97 distinct sets of room footprints in world grid coordinates, including rotations and reflections. Two main arrangements still recur. The median revised house measures 2,675 grid ft² versus the [U.S. Census Bureau's 2,142 ft² median for completed single-family homes in 2025](https://www.census.gov/construction/chars/highlights.html). This sample deliberately splits the floor counts evenly and includes the stairwell footprint on both floors. These comparisons guide visual design. They do not establish building-code compliance.

## Fire and replay

Every revised house had a single stove ignition and 25 ordered targets from 15 to 600 seconds. Each of the 50 two-story schedules reached upstairs. The audit checks fire and water hitboxes, doorway transitions, a 0.62 m passage between door tiles, smoke volumes and collision boxes. The quick suite also checked saved settings, fallback ignition when the stove is unavailable and removal of fire state at zero clutter.

| Requested input | Play Mode result | Extinguished, including origin |
|---|---|---:|
| 303010 | 25 of 25 ignited | 26 |
| 382200 | 25 of 25 ignited | 26 |
| 493066 | 25 of 25 ignited, 12 upstairs | 26 |
| 564337 | 25 of 25 ignited, 12 upstairs | 26 |
| 706879 | 13 of 25 ignited before suppression around 308 seconds | 14 |

All five offline Play Mode runs passed. The remaining 12 targets on 706879 stayed off after advancing another 700 seconds. The runs used accelerated time, offline Normcore and a disabled avatar. The test machine had no active OpenXR runtime. No headset movement, networked multiplayer, or real-time fire dynamics were evaluated.

## Reproduction

Use a disposable copy of the project with Unity 6000.0.66f1. The source scenario is [Base](../../../Assets/Scenes/Scenarios/Base.unity). Keep **Residential Layout** enabled.

1. Run [ProceduralHouseChecks](../../../Assets/Editor/ProceduralHouseChecks.cs) with `-batchmode -nographics -executeMethod ProceduralHouseChecks.Run -quit`. Use `ProceduralHouseChecks.RunResidentialMatrix` for the extra 100 cases, with seeds `2000003 + 7907 × i` for i from 0 through 99.
2. Copy [ResidentialSweep.cs](../ResidentialSweep.cs) into the copy's Assets/Editor folder. Run with `-batchmode -nographics -executeMethod ResidentialSweep.Run -quit`. The matched sweep uses `10007 + 7919 × i`, six rooms and full clutter. It requests one floor for inputs 1–50, independent second floors for 51–75 and repeated partitions for 76–100. Odd-numbered samples request a hallway.
3. From the parent report folder, run `python3 analyze.py /path/to/audit.jsonl` to refresh the revised CSV and the viewer. The optional `--baseline` flag replaces the original results and is only for a sweep from the earlier revision.
4. For offline fire tests, put [ReplaySpread.cs](../ReplaySpread.cs) in the disposable editor folder. Disable audio and set `AUDIT_SAMPLE` to 38, 48, 62, 71 or 89. Run with `-batchmode -nographics -executeMethod ReplaySpread.Go` and omit `-quit`. The script saves a separate test scene and exits the editor itself.
