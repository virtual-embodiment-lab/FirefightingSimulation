# Residential floor plan audit before the fixes

[Latest layout and fire tests](exposure/README.md) · [Read the retest](retest/README.md) · [Compare the same inputs](explorer.html)

**100 houses · 150 floor views · Unity 6000.0.66f1 · Revision `9a5f811b`**

The generator made a connected, repeatable house for every input. **The largest realism problem is how people move through the house.** In 64 of the 84 houses with at least two bedrooms, at least one bedroom could only be reached through another. In 19 of 50 two-story houses, everyone going upstairs had to walk through a bathroom.

[Explore the original floor plans](explorer.html#before) · [Per-seed measurements](results.csv)

## What passed

- **Generation and replay.** All 100 accepted seeds were distinct. Seventy-seven worked on the first attempt. The other 23 were all two-story layouts and took a combined 48 rejected attempts. The generator advanced the seed by up to six. Rebuilding the accepted seeds reproduced the room tiles, door links, window bounds, furniture placements and fire schedules.
- **Physical layout.** All 1,193 room records were connected to the entry in their respective houses. All 1,106 same-floor openings were clear in a Unity overlap query. The existing checks passed for blocker overlap, floor height, clear door tiles and a 0.62 m wide by 1.7 m high path between door tiles within rooms. These are static tests. They do not cover a headset user's ability to turn, climb or move furniture.
- **Fire setup.** The 100 layouts contained 19,332 furnishings and props. There was one origin per house, 96 stoves and four TVs. The houses had 2,475 scheduled targets in total. Ninety-seven used all 25 slots, two used 14 and one used 22. Every two-story schedule reached the upper floor. Water-hitbox alignment, fire components, hazard lists and smoke coverage passed. The largest plan used 46 of the shader's 64 smoke boxes.
- **Play Mode.** Five generated scenes were saved, reopened and tested separately in headless Unity with a local offline Normcore room. The tests checked before and after the first scheduled catch, jumped the clock ahead, extinguished the active fires and checked that the clock stopped. The accelerated runs verify the schedule logic. They do not measure real-time fire dynamics, smoke appearance, Quest performance or multiplayer synchronization.

| Accepted seed | Test | Additional fires observed | Active fires extinguished |
|---|---|---:|---:|
| 303010 | One story, six rooms | 25 of 25 | 26 |
| 382200 | TV origin, one room | 14 of 14 | 15 |
| 493068 | Bedrooms connected in sequence | 25 of 25, including 12 upstairs | 26 |
| 564337 | Highly subdivided upper floor | 25 of 25, including 15 upstairs | 26 |
| 706879 | Suppression around 308 seconds | 13 of 25, remaining 12 stayed off after advancing another 700 seconds | 14 |

## What looked wrong

| Measure | One story, 50 houses | Two stories, 50 houses |
|---|---:|---:|
| Median grid area | 310 m² / 3,337 ft² | 536 m² / 5,769 ft² |
| Median bedroom count | 2 | 8 |
| Median bathrooms containing a toilet | 1 | 1 |
| Missing a bedroom, bathroom or kitchen | 8 | 4 |
| At least one bedroom accessible only through another | 18 | 46 |
| Kitchen accessible only through a bedroom or bathroom | 8 | 10 |
| Houses with a windowless bedroom | 0 | 12 |
| Houses with a bathroom of 3 m² or less | 0 | 12 |
| Median furniture and prop count | 139 | 262.5 |

Counts overlap. A required crossing means there is **no alternative** from the front door to that destination after removing the specified rooms from the connection graph, except for the destination itself. I independently rechecked the crossing counts with a second graph search. An en suite bathroom alone does not count as a through-bedroom route.

### Examples worth opening

[Central hall](views/136711-ground.png) · [Fragmented upper floor](views/564337-upper.png) · [Oversized single room](views/382200-ground.png)

These are overhead Unity views with diagnostic materials. Door headers can hide openings from above. Use the explorer to see opening positions.

| Accepted seed | What to inspect |
|---|---|
| 136711 | A useful reference for circulation. The hall connects the two bedrooms and shared spaces directly. The 24 m² bathroom is still larger than either bedroom. |
| 493068 | Upstairs, the only path from the landing goes through bedrooms 8, 9, 10, 12 and 11 to reach bedroom 7. Room numbers match the explorer. |
| 706879 | The ground-floor stair entrance is in the bathroom. The upper landing opens into a bedroom. |
| 564337 | Room 21 is a one-tile-wide L labeled as a primary bedroom. It has a dresser, cloth and picture, with no bed. |
| 596014 | Eleven spaces are labeled bathrooms. Ten are only 1–3 m². |
| 382200 | A single 466 m² living room contains 31 items. Most of the floor is empty. There is no kitchen, bathroom or bedroom. Seed 239658 has a similar 384 m² living room. |

**Room assignment.** Eight houses have no bedroom, eight have no bathroom, and four have no kitchen, affecting 12 distinct houses. Forty-eight of the 50 two-story houses have multiple rooms labeled “Master Bedroom.” The upstairs floor has no toilet in 41 of 50. Only seven of the 61 plans with separate kitchen and dining rooms connect the two directly.

**Bathrooms.** Of 184 bathroom labels, 92 are upstairs spaces measuring 1–3 m². Of those 92, 65 are completely empty, 11 contain objects but no toilet, and 16 have a toilet. Across the other 92 bathrooms, the median area is 48 m². The room count and mean area alone hide both problems.

**Furniture.** I inspected top-down Unity renders of all 150 floors with roofs hidden and neutral floor and wall materials to make the objects visible. Bed and dining arrangements are generally recognizable. A monitor appears in 321 of 442 bedrooms. Similar desk, lamp and rug arrangements repeat across the large upstairs rooms. In oversized rooms, props sit along the edges with long stretches of empty floor between them. One dining room has no table. Fourteen bedrooms lack generated window objects. Seven of these have no exterior wall and seven have at least one.

## Comparison with residential plans

I used U.S. single-family plans as a reference. The six drawings cover small homes and larger production designs. They illustrate circulation choices and are too few to establish national frequency. None of the six needs a bedroom as the sole route into another bedroom. In the three two-story examples, the stairs connect to shared circulation without requiring passage through a bathroom.

| Published drawing | Layout feature to borrow |
|---|---|
| [Habitat Missoula, sheet A2.1](https://www.habitat.org/sites/default/files/2-Missoula-Montana.pdf#page=2) | A short hall serves both bedrooms and the bath. The kitchen opens toward the living and dining space. |
| [Habitat Loveland, sheet A3](https://www.habitat.org/sites/default/files/documents/Loveland-CO-Building-Plans.pdf#page=3) | A compact shared route serves bedrooms and the bathroom, with laundry and storage given distinct places. |
| [Habitat Riverside, sheet A2](https://www.habitat.org/sites/default/files/4-Riverside-California.pdf) | The dining area and kitchen are together. A small hall groups the secondary bedrooms and shared bath. |
| [Habitat Greater Portland, sheet A1.0](https://www.habitat.org/sites/default/files/3-Portland-Maine.pdf#page=2) | The upstairs landing connects independently to bedrooms and a powder room. Both floors show furniture arrangements. |
| [Toll Brothers Harmony](https://cdn.tollbrothers.com/models/harmony_10787_/floorplans/harmony.pdf) | Upstairs space includes a loft, laundry and baths alongside the bedrooms. Bedroom access branches from shared spaces. |
| [Toll Brothers Callahan](https://cdn.tollbrothers.com/models/callahan_10387_/floorplans/callahan4.pdf) | Even with 4,616 ft² of conditioned space, the plan reserves space for a study, loft, storage, baths and circulation. |

**Whole-house scale.** The [U.S. Census Bureau's 2025 Survey of Construction](https://www.census.gov/construction/chars/highlights.html) reports a median of 2,142 ft² for newly completed single-family homes. The generated median is about 4,198 ft². The grid counts one square metre per tile, including stairwell footprints on both levels. Official finished area and simulated grid area are different measurements. Even subtracting the entire 18 m² upper stairwell from each two-story plan leaves a two-story median of about 5,576 ft².

**Mix of rooms.** About 42% of newly completed U.S. single-family homes had four or more bedrooms, according to the [Census interactive summary](https://www.census.gov/construction/chars/interactive/index.html). The generator looks similar at 46% overall, but those 46 are all two-story homes. No single-story sample reached four bedrooms.

**Floor allocation at similar sizes.** I compared the 66 generated plans at or above 3,500 ft² with the large-home column in [NAHB, Spaces in New Homes, Table 1](https://www.nahb.org/-/media/NAHB/news-and-economics/docs/housing-economics-plus/special-studies/2019/special-study-spaces-in-new-homes-march-2019.pdf#page=3). The survey used 153 builders' complete responses across all size groups in 2018. For each generated house I divided the labeled area by its grid area, then averaged those shares equally. The survey uses estimates of typical finished space, and some real rooms serve multiple functions.

| Share of floor area | Generated large homes | NAHB large homes |
|---|---:|---:|
| All bedrooms | 49.6% | 26.5% |
| All bathrooms | 11.1% | 11.8% |
| Kitchen | 10.9% | 10.5% |

The bedroom gap persists if the upstairs stairwell footprint is removed before grouping. The remaining 64 large plans average 50.9% bedroom area. Treat these comparisons as design guidance. They do not certify building-code compliance or model actual fire behavior.

## Recommended order of changes

1. **Plan public routes first.** Reserve the entrance, shared hall or living space, and stair landings. Make every bedroom independently reachable. The current [door algorithm](../../Assets/Scripts/RoomGeneration.cs#L1093) favors hall connections but can connect private rooms in long chains. Check the route with private rooms removed before accepting a layout.
2. **Stop upper floors fragmenting.** All 12 affected layouts occurred among the 13 independent two-story layouts with hallways requested. In an isolated logging run on those 13 accepted seeds, [wall enforcement](../../Assets/Scripts/RoomGeneration.cs#L1490) took six or seven upstairs spaces to 26 or 27 in 12 cases. It used all 20 iterations each time, creating 138 spaces of at most 3 m² before the stair cut. There were zero such spaces in those rooms before the pass. The remaining case skipped that pass. [Wall detection](../../Assets/Scripts/RoomGeneration.cs#L2287) treats complete rows and columns in the footprint as supports. Use actual lower-floor partitions, test both resulting shapes and merge unusable fragments.
3. **Require functional rooms.** [Subdivision](../../Assets/Scripts/RoomGeneration.cs#L1204) can return an unsplit floor after 100 failed attempts. [Room assignment](../../Assets/Scripts/RoomGeneration.cs#L2606) labels many large upstairs rooms as primary bedrooms and small fragments as bathrooms. Check for a kitchen, a sleeping space and a bathroom that can fit fixtures before furnishing. Limit primary bedrooms, reserve shared bathroom access and use remaining area for storage, laundry or common space.
4. **Validate the finished layout.** The [floor-wide window check](../../Assets/Scripts/RoomGeneration.cs#L686) is followed by a [fresh per-room window calculation](../../Assets/Scripts/RoomGeneration.cs#L1568). Pass the validated window locations to geometry creation, then check the spawned objects. Vary bedroom furniture by role and scale after fixing room sizes. Keep the current collision and fire checks.

## Method and reproduction

This is a fixed stress sample. It uses the Base scene settings, six requested rooms, full clutter, movable cap 10, and a 25-target schedule from 15 to 600 seconds. Input seed number *i* is `10007 + 7919 × i` for zero-based *i* from 0 through 99. The first 50 have one floor. The next 25 have independent floors, and the last 25 repeat the floor template. Hallway generation is enabled on even indices. The scene's hallway chance is 1. Hallway settings describe requested generation, so a failed hallway carve can still fall back to a different plan.

For one example, copy [Base](../../Assets/Scenes/Scenarios/Base.unity), select RoomGenerator, set the floor, hallway and identical-floor controls as shown in the explorer, enter the accepted seed and choose **Rebuild From Seed**.

To repeat the batch, use a disposable project copy at the revision above. Copy [ResidentialSweep.cs](ResidentialSweep.cs) to its Assets/Editor directory and run Unity in batch mode with `-nographics -executeMethod ResidentialSweep.Run -quit`. The sweep calls the existing [procedural checks](../../Assets/Editor/ProceduralHouseChecks.cs). Run `python3 analyze.py /path/to/audit.jsonl --baseline` in this report directory to refresh the CSV and embedded explorer data. Narrative observations and selected examples refer to the original run.

To repeat a Play Mode case in that disposable copy, place [ReplaySpread.cs](ReplaySpread.cs) in Assets/Editor, disable audio, set the environment variable `AUDIT_SAMPLE` to 38, 48, 62, 71 or 89, then run Unity with `-batchmode -nographics -executeMethod ReplaySpread.Go` and omit `-quit`. The test creates or replaces Assets/HouseForAudit.unity in that copy and exits the editor itself. Sample 89 stops the fire early.
