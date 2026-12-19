"""Analyze the Unity sweep. Use --baseline only for data from 9a5f811b."""
import csv
import json
import statistics
import sys
from collections import Counter
from pathlib import Path

OUT = Path(__file__).resolve().parent
BEDROOMS = {"Bedroom", "Master Bedroom"}
PRIVATE = BEDROOMS | {"Bathroom"}
SQFT = 1 / 0.3048**2


def names(room):
    return {x["name"] for x in room["items"]}


def measure(p):
    rooms = p["rooms"]
    if p["error"] or not rooms:
        raise RuntimeError(f"Check layout {p['index']} in audit.jsonl. {p['error']}")
    graph = [set() for r in rooms]
    for edge in p["doors"]:
        a, b = edge["a"], edge["b"]
        graph[a].add(b)
        graph[b].add(a)

    def reachable(start, avoid=frozenset()):
        # A bedroom can be the destination, just not an intermediate room.
        visit, seen = [start], {start}
        for node in visit:
            if node != start and rooms[node]["type"] in avoid:
                continue
            for neighbor in graph[node] - seen:
                seen.add(neighbor)
                visit.append(neighbor)
        return seen

    def indices(*types):
        return {i for i, r in enumerate(rooms) if r["type"] in types}

    entry = p["entry"]
    assert entry >= 0 and p["fronts"] == 1
    beds, baths = indices(*BEDROOMS), indices("Bathroom")
    dining, kitchen, stairs = indices("Dining Room"), indices("Kitchen"), indices("Stairwell")
    wcs = {i for i in baths if names(rooms[i]) & {"Sink and Toilet", "Toilet"}}
    private_free = reachable(entry, PRIVATE)
    # Use only same-level doors to check the link between kitchen and dining room.
    connected = any(graph[i] & kitchen for i in dining)
    areas = [len(r["tiles"]) // 2 for r in rooms]
    total = sum(areas)
    items = [f for r in rooms for f in r["items"]]
    missing = sum(not group for group in [beds, baths, kitchen])
    inter = [e for e in p["doors"] if rooms[e["a"]]["level"] == rooms[e["b"]]["level"]]
    fires = p["fires"]
    return dict(
        sample=p["index"], requested=p["requested"], seed=p["seed"], retries=p["seed"]-p["requested"],
        floors=p["floors"], hallway_setting=int(p["hallways"]), identical=int(p["identical"]),
        checks_passed=int(not p["check"] and not p["error"]), replay=int(p["replay"]),
        area_m2=total, grid_ft2=round(total * SQFT), rooms=len(rooms), openings=len(inter),
        obstructed=sum(bool(o["obstruction"]) for o in inter), disconnected=len(rooms)-len(reachable(entry)),
        hallways=len(indices("Hallway")), bedrooms=len(beds), primary_labels=len(indices("Master Bedroom")),
        bathrooms=len(baths), bathrooms_with_toilet=len(wcs), empty_bathrooms=sum(not rooms[i]["items"] for i in baths),
        tiny_bathrooms=sum(areas[i] <= 3 for i in baths),
        no_upstairs_wc=int(p["floors"]>1 and not any(rooms[i]["level"] for i in wcs)),
        kitchens=len(kitchen), dining=len(dining), kitchen_dining_door=int(connected),
        missing_room_types=missing, windowless_bedrooms=sum(not rooms[i]["windows"] for i in beds),
        bedrooms_without_bed=sum("Bed" not in names(rooms[i]) for i in beds),
        missing_dining_table=sum(not names(rooms[i]) & {"Long Table","Dining Table"} for i in dining),
        private_crossing=int(bool((beds | stairs | dining | kitchen)-private_free)),
        bedrooms_via_bedroom=len(beds - reachable(entry, BEDROOMS)),
        stairs_via_private=int(bool(stairs-private_free)),
        stairs_via_bathroom=int(bool(stairs-reachable(entry, {"Bathroom"}))),
        kitchen_via_private=int(bool(kitchen-private_free)),
        toilet_only_via_bedroom=int(bool(wcs) and not wcs & reachable(entry,BEDROOMS)),
        bedroom_m2=sum(areas[i] for i in beds), bathroom_m2=sum(areas[i] for i in baths),
        kitchen_m2=sum(areas[i] for i in kitchen), living_m2=sum(areas[i] for i in indices("Living Room")),
        dining_m2=sum(areas[i] for i in dining), largest_room_m2=max(areas),
        furnishings=len(items), blockers=sum(f["blocker"] for f in items), movable=sum(f["movable"] for f in items),
        origin=p["origin"], fire_targets=p["targets"], smoke_boxes=p["smokeBoxes"],
        first_s=round(fires[1]["seconds"],1), last_s=round(fires[-1]["seconds"],1),
        fires_on_upper_level=sum(rooms[f["room"]]["level"]==1 for f in fires),
        burn_rooms=len({f["room"] for f in fires}))


def analyze(path, baseline=False):
    plans = [json.loads(s) for s in Path(path).read_text().splitlines()]
    rows = [measure(p) for p in plans]
    assert len(rows) == 100 and len({r["seed"] for r in rows}) == 100
    folder = OUT if baseline else OUT / "retest"
    folder.mkdir(exist_ok=True)
    if not baseline:
        for plan, row in zip(plans, rows):
            rooms = plan["rooms"]
            def group(t):
                return [r for r in rooms if r["type"] == t]
            row["tubs"] = sum("Tub" in names(r) for r in group("Bathroom"))
            row["dining_chairs"] = sum(i["name"] == "Chair" for r in group("Dining Room") for i in r["items"])
            row["complete_kitchen"] = int(any({"Stove", "Fridge+Oven"} <= names(r) and
                                                names(r) & {"Counter", "Long Table"} for r in group("Kitchen")))
            row["living_sofa"] = int(any(names(r) & {"Couch", "sofa_1"} for r in group("Living Room")))
            row["living_tv"] = int(any("TV" in names(r) for r in group("Living Room")))
            row["interior_dining"] = sum(not r["windows"] for r in group("Dining Room"))
    with (folder / "results.csv").open("w",newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=rows[0], lineterminator="\n")
        writer.writeheader()
        writer.writerows(rows)
    for n in [0,1,2]:
        group = [r for r in rows if not n or r["floors"] == n]
        print("Floors",n or "all",len(group),"plans")
        for key in ["area_m2","grid_ft2","bedrooms","bathrooms_with_toilet","furnishings","blockers","movable"]:
            vs = [row[key] for row in group]
            print(key, "min / median / max",min(vs),statistics.median(vs),max(vs))
        for key in ["retries","checks_passed","replay","missing_room_types","tiny_bathrooms","empty_bathrooms",
                    "no_upstairs_wc","windowless_bedrooms","bedrooms_without_bed","missing_dining_table",
                    "private_crossing","bedrooms_via_bedroom","stairs_via_private","stairs_via_bathroom",
                    "kitchen_via_private","toilet_only_via_bedroom","obstructed","disconnected"]:
            print(key, "plans / occurrences",sum(row[key]>0 for row in group),sum(row[key] for row in group))
        print("Avg % of floor area", {k:round(100*statistics.mean(r[k]/r["area_m2"] for r in group),1)
              for k in ["bedroom_m2","bathroom_m2","kitchen_m2","dining_m2","living_m2"]})
    print("Origins",Counter(r["origin"] for r in rows))
    print("Schedule lengths",Counter(r["fire_targets"] for r in rows))
    print("Door directly from kitchen to dining",sum(r["kitchen_dining_door"] for r in rows),
          "of",sum(bool(r["kitchens"] and r["dining"]) for r in rows))
    return plans,rows


def pack(plan, row):
    """Keep measured footprints and openings. A run is x, z, number of tiles."""
    rooms = []
    for room in plan["rooms"]:
        runs = []
        for x, z in zip(room["tiles"][::2],room["tiles"][1::2]):
            if runs and runs[-2] == z and runs[-3] + runs[-1] == x:
                runs[-1] += 1
            else:
                runs.extend([x,z,1])
        boxes = [[item["name"], *[round(item[k],2) for k in ("x","z","w","d")],int(item["movable"])]
                 for item in room["items"] if item["blocker"]]
        rooms.append([room["type"], room["level"], runs, boxes, [round(n,2) for n in room["windows"]],
                      len(room["items"])])
    doors = [[e[k] for k in ("a","b","x","y","u","v")] for e in plan["doors"]]
    fires = [[e["room"],e["name"],round(e["seconds"]),round(e["x"],2),round(e["z"],2)] for e in plan["fires"]]
    tags = []
    if row["missing_room_types"]: tags.append("missing")
    if row["tiny_bathrooms"]: tags.append("tiny")
    if row["bedrooms_via_bedroom"]: tags.append("chain")
    if row["stairs_via_bathroom"]: tags.append("stairs")
    if row["windowless_bedrooms"]: tags.append("windows")
    if row["retries"]: tags.append("retried")
    if row["no_upstairs_wc"]: tags.append("wc")
    return dict(id=plan["index"],seed=plan["seed"],input=plan["requested"],level=plan["floors"],
                hall=plan["hallways"],same=plan["identical"],area=row["area_m2"],count=row["furnishings"],
                entry=[plan["entry"],*plan["entryTile"],plan["direction"]],tags=tags,
                rooms=rooms,doors=doors,fires=fires)


def update_explorer(path, data, baseline=False):
    html = path.read_text()
    element = "baseline" if baseline else "plans"
    begin = f'<script id="{element}" type="application/json">'
    prefix, rest = html.split(begin, 1)
    suffix = rest.split("</script>", 1)[1]
    payload = json.dumps(data,separators=(",",":")).replace("</","<" + chr(92) + "/")
    path.write_text(prefix + begin + payload + "</script>" + suffix)


if __name__ == "__main__":
    baseline = "--baseline" in sys.argv[2:]
    plans, rows = analyze(sys.argv[1], baseline)
    report = OUT / "explorer.html"
    if report.exists():
        update_explorer(report, [pack(p,r) for p,r in zip(plans,rows)], baseline)
