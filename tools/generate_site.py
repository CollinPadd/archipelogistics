#!/usr/bin/env python3
"""Generate the slot master and aisle graph for a site, from its parameters.

This is the only place site geometry comes from. The renderer reads what this
emits; it has no geometry of its own and nothing here is hand-placed. Change a
parameter, re-run, and the racks, the slots and the paths all move together.

Emits, into out/<site_id>/:
    slots.csv        one row per pallet position, with BOTH a physical and a
                     presentation position, so the exaggeration is visible in
                     the data rather than hidden in the renderer
    aisle_graph.json nodes and edges for forklift pathing, derived from the
                     same module arithmetic as the racks
    manifest.json    counts, extents, and the parameter hash the output was
                     built from

THE SPLIT THAT MATTERS: x/y/z are true metres and are what the simulation
computes with. px/py/pz carry the presentation exaggeration and are for
drawing only. Nothing that produces a number anyone quotes may read px/py/pz.

Usage:
    python generate_site.py ../params/site-01.json
    python generate_site.py ../params/site-01.json --true-scale
"""
from __future__ import annotations

import argparse
import math
import csv
import hashlib
import json
import os
import sys


# --------------------------------------------------------------- helpers

def load_params(path):
    with open(path, encoding="utf-8") as fh:
        raw = fh.read()
    return json.loads(raw), hashlib.sha256(raw.encode("utf-8")).hexdigest()[:12]


def scale_factors(params, true_scale):
    """Presentation multipliers, or all-ones when exaggeration is off."""
    pres = params.get("presentation", {})
    if true_scale or not pres.get("enabled", False):
        return {"vertical": 1.0, "aisle": 1.0, "rack": 1.0, "on": False}
    return {
        "vertical": float(pres.get("vertical_separation_x", 1.0)),
        "aisle": float(pres.get("aisle_width_x", 1.0)),
        "rack": float(pres.get("rack_depth_x", 1.0)),
        "on": True,
    }


def slot_id(fmt, floor, aisle_prefix, aisle, bay, level, position,
            bay_digits, floor_digits, level_digits):
    return (fmt
            .replace("{floor}", str(floor).zfill(floor_digits))
            .replace("{aisle}", "%s%d" % (aisle_prefix, aisle))
            .replace("{bay}", str(bay).zfill(bay_digits))
            .replace("{level}", str(level).zfill(level_digits))
            .replace("{position}", position))


# ------------------------------------------------------------ geometry

def build_slots(params, sf):
    """One row per pallet position. Pure function of the parameters."""
    b, s, n = params["building"], params["storage"], params["slot_naming"]

    floors = int(b["floors"])
    aisles = int(s["aisle_modules_per_floor"])
    faces = int(s["rack_faces_per_module"])
    bays = int(s["bays_per_face"])
    levels = int(s["levels_per_bay"])
    per_level = int(s["positions_per_bay_level"])
    assert faces == 2, "geometry assumes two rack faces per module"

    aisle_w = float(s["aisle_width_m"])
    rack_d = float(s["rack_depth_m"])
    bay_w = float(s["bay_width_m"])
    level_h = float(s["level_height_m"])
    f2f = float(b["floor_to_floor_m"])
    pallet_w = float(s["pallet_footprint_m"][0])
    letters = n["position_letters"]

    # An aisle module is rack | aisle | rack. Two rack faces serve one aisle,
    # so an "aisle" in the parameters means one module, and the two faces are
    # distinguished by which side of the centreline they sit on.
    module_w = rack_d + aisle_w + rack_d
    module_w_p = (rack_d * sf["rack"]) + (aisle_w * sf["aisle"]) + (rack_d * sf["rack"])

    rows = []
    for floor in range(1, floors + 1):
        z0 = (floor - 1) * f2f
        z0_p = (floor - 1) * f2f * sf["vertical"]
        for aisle in range(1, aisles + 1):
            centre_y = (aisle - 0.5) * module_w
            centre_y_p = (aisle - 0.5) * module_w_p
            for side_ix, side in enumerate(("L", "R")):
                sgn = -1.0 if side == "L" else 1.0
                face_y = centre_y + sgn * (aisle_w / 2.0 + rack_d / 2.0)
                face_y_p = centre_y_p + sgn * (
                    (aisle_w * sf["aisle"]) / 2.0 + (rack_d * sf["rack"]) / 2.0)
                for bay in range(1, bays + 1):
                    bay_x0 = (bay - 1) * bay_w
                    for level in range(1, levels + 1):
                        z = z0 + (level - 1) * level_h
                        z_p = z0_p + (level - 1) * level_h
                        for p_ix in range(per_level):
                            pos = letters[p_ix % len(letters)]
                            x = bay_x0 + (p_ix + 0.5) * pallet_w
                            sid = slot_id(
                                n["format"], floor, n["aisle_prefix"],
                                aisle, bay, level, pos,
                                int(n["bay_digits"]), int(n["floor_digits"]),
                                int(n["level_digits"]))
                            # Two rack faces share an aisle number, so the side
                            # must be part of the identity or L and R collide.
                            sid = "%s%s" % (sid, side)
                            rows.append({
                                "slot_id": sid,
                                "floor": floor,
                                "aisle": aisle,
                                "side": side,
                                "bay": bay,
                                "level": level,
                                "position": pos,
                                "x": round(x, 4),
                                "y": round(face_y, 4),
                                "z": round(z, 4),
                                "px": round(x, 4),
                                "py": round(face_y_p, 4),
                                "pz": round(z_p, 4),
                                "pick_face": 1 if level == 1 else 0,
                            })
    return rows


def build_aisle_graph(params, sf):
    """Nodes and edges for forklift pathing, from the same arithmetic."""
    b, s, d = params["building"], params["storage"], params["dock"]
    st = params["staging"]
    vrc = params["inter_floor_transport"]

    floors = int(b["floors"])
    aisles = int(s["aisle_modules_per_floor"])
    bays = int(s["bays_per_face"])
    aisle_w = float(s["aisle_width_m"])
    rack_d = float(s["rack_depth_m"])
    bay_w = float(s["bay_width_m"])
    f2f = float(b["floor_to_floor_m"])

    module_w = rack_d + aisle_w + rack_d
    module_w_p = (rack_d * sf["rack"]) + (aisle_w * sf["aisle"]) + (rack_d * sf["rack"])
    run_len = bays * bay_w
    cross = 4.0  # cross-aisle depth at each end

    nodes, edges = [], []

    def add_node(nid, x, y, z, py, pz, kind):
        nodes.append({"id": nid, "x": round(x, 3), "y": round(y, 3), "z": round(z, 3),
                      "px": round(x, 3), "py": round(py, 3), "pz": round(pz, 3),
                      "kind": kind})

    def add_edge(a, bb, kind, length):
        edges.append({"from": a, "to": bb, "kind": kind, "length_m": round(length, 3)})

    for floor in range(1, floors + 1):
        z = (floor - 1) * f2f
        z_p = (floor - 1) * f2f * sf["vertical"]
        # Cross-aisle spines at both ends of the rack run.
        for end, x in (("S", -cross / 2.0), ("N", run_len + cross / 2.0)):
            for aisle in range(1, aisles + 1):
                cy = (aisle - 0.5) * module_w
                cy_p = (aisle - 0.5) * module_w_p
                add_node("F%d-X%s-A%d" % (floor, end, aisle), x, cy, z, cy_p, z_p, "cross")
            for aisle in range(1, aisles):
                add_edge("F%d-X%s-A%d" % (floor, end, aisle),
                         "F%d-X%s-A%d" % (floor, end, aisle + 1),
                         "cross_aisle", module_w)
        # Aisle centreline: one node per bay, so a putaway has somewhere to stop.
        for aisle in range(1, aisles + 1):
            cy = (aisle - 0.5) * module_w
            cy_p = (aisle - 0.5) * module_w_p
            prev = "F%d-XS-A%d" % (floor, aisle)
            for bay in range(1, bays + 1):
                nid = "F%d-A%d-B%03d" % (floor, aisle, bay)
                x = (bay - 0.5) * bay_w
                add_node(nid, x, cy, z, cy_p, z_p, "aisle")
                add_edge(prev, nid, "aisle", bay_w if bay > 1 else cross / 2.0 + bay_w / 2.0)
                prev = nid
            add_edge(prev, "F%d-XN-A%d" % (floor, aisle), "aisle", cross / 2.0 + bay_w / 2.0)

    # VRC shafts, placed at the south cross-aisle, spread across the aisles.
    n_vrc = int(vrc["vertical_reciprocating_conveyors"])
    for v in range(1, n_vrc + 1):
        aisle_at = max(1, round(v * aisles / (n_vrc + 1)))
        for floor in range(1, floors + 1):
            z = (floor - 1) * f2f
            z_p = (floor - 1) * f2f * sf["vertical"]
            cy = (aisle_at - 0.5) * module_w
            cy_p = (aisle_at - 0.5) * module_w_p
            nid = "F%d-VRC%d" % (floor, v)
            add_node(nid, -cross, cy, z, cy_p, z_p, "vrc")
            add_edge(nid, "F%d-XS-A%d" % (floor, aisle_at), "vrc_apron", cross / 2.0)
            if floor > 1:
                add_edge("F%d-VRC%d" % (floor - 1, v), nid, "vrc_lift", f2f)

    # Dock doors and staging lanes, ground floor only.
    for door in range(1, int(d["dock_doors"]) + 1):
        y = (door - 0.5) * float(d["door_pitch_m"])
        add_node("DOCK-%02d" % door, -cross - float(d["dock_apron_depth_m"]), y, 0.0, y, 0.0, "dock")
        add_edge("DOCK-%02d" % door, "F1-XS-A%d" % max(1, min(aisles, round(y / module_w) + 1)),
                 "apron", float(d["dock_apron_depth_m"]))
    for lane in range(1, int(st["lanes"]) + 1):
        y = (lane - 0.5) * float(st["lane_width_m"])
        add_node("STG-%02d" % lane, -cross - 2.0, y, 0.0, y, 0.0, "staging")
        add_edge("STG-%02d" % lane, "F1-XS-A%d" % max(1, min(aisles, round(y / module_w) + 1)),
                 "staging_link", 2.0)

    # Factory cells (optional, GUE-01): a hall beyond the NORTH end of the
    # rack run, the far end from the dock, so raw stock crosses the building
    # to be processed and the product crosses back to ship. One node per cell,
    # each linked to the nearest north cross-aisle node, and the cells linked
    # to each other along the hall floor.
    for c in factory_cells(params):
        add_node(c["node"], c["x"], c["y"], 0.0, c["y"], 0.0, "kitting")  # loc.path_node kind CHECK: kitting is the declared processing kind
        a = max(1, min(aisles, round(c["y"] / module_w + 0.5)))
        xn = run_len + cross / 2.0
        add_edge(c["node"], "F1-XN-A%d" % a, "factory_link",
                 math.hypot(c["x"] - xn, c["y"] - (a - 0.5) * module_w))
    cells = factory_cells(params)
    for c0, c1 in zip(cells, cells[1:]):
        add_edge(c0["node"], c1["node"], "factory_floor", math.hypot(c1["x"] - c0["x"], c1["y"] - c0["y"]))

    return {"nodes": nodes, "edges": edges}


def factory_cells(params):
    """The factory block's cells, placed. Empty when the site has no factory.

    Geometry only: what each cell DOES is the chain's business (params
    `chain.steps[].cell`), not the generator's."""
    f = params.get("factory")
    if not f:
        return []
    s, b = params["storage"], params["building"]
    run_len = int(s["bays_per_face"]) * float(s["bay_width_m"])
    gap = float(f.get("gap_from_rack_m", 8.0))
    pitch = float(f.get("cell_pitch_m", 6.0))
    out = []
    for i, cell in enumerate(f["cells"], start=1):
        cid = cell["id"]
        out.append({"i": i, "id": cid, "node": "FAC-%s" % cid, "slot": "FAC-%s" % cid,
                    "x": round(run_len + 4.0 + gap, 4), "y": round((i - 0.5) * pitch, 4),
                    "label": cell.get("label", cid)})
    return out



# ------------------------------------------------- operational slots

def build_operational_slots(params, sf):
    """Dock doors and staging positions, as SLOT MASTER rows.

    These are not pallet storage positions and are deliberately NOT counted
    against storage.total_positions, which declares 2592 rack positions and
    must keep doing so. They exist because stock has to physically be
    somewhere between the truck and the rack: inv.stored_item.slot_id is NOT
    NULL and references loc.slot, so a receipt with nowhere to land cannot be
    recorded at all. The aisle graph has had DOCK-nn and STG-nn nodes since
    the first generator run; this emits the matching slot rows from the same
    parameters and the same coordinates.

    ADDRESS SPACE. loc.slot carries CHECK (aisle >= 1), CHECK (bay >= 1),
    CHECK (lvl >= 1) and CHECK (side IN ('L','R')), plus
    UNIQUE (site_id, floor, aisle, side, bay, lvl, position). A dock door has
    no meaningful rack address, so it gets a degenerate one that cannot
    collide with rack: aisle 90 for the dock, 91..96 for staging lanes 1..6,
    against rack aisles 1..3. That is a modeling compromise forced by the
    slot master being one table, and it is better than a nullable rack
    address that every query would then have to special-case.
    """
    d, st = params["dock"], params["staging"]
    # Same literal the aisle graph uses for the cross-aisle depth, so these
    # rows land on top of the DOCK-nn / STG-nn graph nodes instead of near
    # them. If one moves the other must.
    cross = 4.0
    rows = []

    doors = int(d["dock_doors"])
    pitch = float(d["door_pitch_m"])
    apron = float(d["dock_apron_depth_m"])
    for door in range(1, doors + 1):
        y = (door - 0.5) * pitch
        x = -cross - apron
        rows.append({
            "slot_id": "DOCK-%02d" % door, "zone_id": "DOCK", "kind": "dock",
            "floor": 1, "aisle": 90, "side": "L", "bay": door, "level": 1,
            "position": "A",
            "x": round(x, 4), "y": round(y, 4), "z": 0.0,
            "px": round(x, 4), "py": round(y, 4), "pz": 0.0,
        })

    lanes = int(st["lanes"])
    per_lane = int(st["pallets_per_lane"])
    lane_w = float(st["lane_width_m"])
    lane_len = float(st["lane_length_m"])
    for lane in range(1, lanes + 1):
        y = (lane - 0.5) * lane_w
        for pos in range(1, per_lane + 1):
            x = -cross - 2.0 - (pos - 0.5) * (lane_len / per_lane)
            rows.append({
                "slot_id": "STG-%02d-%02d" % (lane, pos), "zone_id": "STAGE",
                "kind": "staging",
                "floor": 1, "aisle": 90 + lane, "side": "L", "bay": pos, "level": 1,
                "position": "A",
                "x": round(x, 4), "y": round(y, 4), "z": 0.0,
                "px": round(x, 4), "py": round(y, 4), "pz": 0.0,
            })
    for c in factory_cells(params):
        rows.append({
            "slot_id": c["slot"], "zone_id": "FACTORY", "kind": "factory",
            "floor": 1, "aisle": 97, "side": "L", "bay": c["i"], "level": 1,
            "position": "A",
            "x": c["x"], "y": c["y"], "z": 0.0,
            "px": c["x"], "py": c["y"], "pz": 0.0,
        })
    return rows


def validate_operational(params, rows):
    """Declared-vs-generated, the same way validate() does it for rack."""
    problems = []
    d, st = params["dock"], params["staging"]
    want = int(d["dock_doors"]) + int(st["total_staging_pallets"]) + len(factory_cells(params))
    if len(rows) != want:
        problems.append(
            "generated %d operational slots but the parameters declare %d "
            "(%s dock doors + %s staging pallets)"
            % (len(rows), want, d["dock_doors"], st["total_staging_pallets"]))
    seen = set()
    for r in rows:
        if r["slot_id"] in seen:
            problems.append("duplicate operational slot_id %s" % r["slot_id"])
        seen.add(r["slot_id"])
        addr = (r["floor"], r["aisle"], r["side"], r["bay"], r["level"], r["position"])
        if addr in seen:
            problems.append("duplicate operational address %s" % (addr,))
        seen.add(addr)
    return problems



def dock_contradictions(params):
    """Disagreements BETWEEN parameters, as distinct from validate()'s
    disagreements between parameters and geometry.

    These are returned separately and do NOT fail the run, because neither
    side is wrong - they are two ASSUMPTIONs that imply different numbers
    and nobody has decided which is the real dock. Failing would block every
    regeneration on a question only the owner can answer. But they print on
    every single run, because the alternative is that a 2.25x contradiction
    sits in the parameters indefinitely while every downstream result
    quietly picks one side of it.

    This is the slot-count lesson one level up. That one was "a validator
    that recomputes rather than compares is not a validator". This one is:
    two parameters that imply the same quantity must be compared to EACH
    OTHER, or the file is internally inconsistent and nothing notices.
    """
    d = params["dock"]
    s = params["storage"]
    out = []

    doors = int(d["dock_doors"])
    declared = doors * float(d["pallets_per_door_hour"])

    turn_min = d.get("truck_turn_minutes")
    per_receipt = params.get("demand", {}).get("pallets_per_inbound_receipt")
    if turn_min and per_receipt:
        implied_pph = (60.0 / float(turn_min)) * float(per_receipt)
        implied = doors * implied_pph
        if declared > 0 and implied > 0 and abs(declared - implied) / declared > 0.05:
            ratio = max(declared, implied) / min(declared, implied)
            out.append(
                "dock capacity is declared two ways and they disagree by %.2fx"
                % ratio)
            out.append(
                "    pallets_per_door_hour %s -> %.0f pallets/h over %d doors"
                % (d["pallets_per_door_hour"], declared, doors))
            out.append(
                "    truck_turn_minutes %s -> %.1f pallets/door-hour -> %.0f pallets/h"
                % (turn_min, implied_pph, implied))
            out.append(
                "    Both are ASSUMPTION. Which is the real dock needs the owner, and the")
            out.append(
                "    gap straddles the measured dock-binds flip near 7 pallets/door-hour.")

    face = doors * float(d["door_pitch_m"])
    storage_width = (float(s["aisle_modules_per_floor"])
                     * (float(s["aisle_width_m"]) + 2.0 * float(s["rack_depth_m"])))
    if face > storage_width:
        out.append(
            "dock face %.1f m is wider than the %.1f m of storage it feeds"
            % (face, storage_width))
        out.append(
            "    Each door is assigned to its nearest aisle module, so the outer doors")
        out.append(
            "    necessarily clamp to the last one. That is the door-clustering artefact")
        out.append(
            "    behind the lift imbalance, and nobody decided a real building is like this.")
    return out


# ------------------------------------------------------------- validate

def validate(params, slots):
    """SLOT-03: components consistent with the parameters that generated them."""
    b, s = params["building"], params["storage"]
    problems = []
    # Check against the DECLARED total, not against a recomputation that
    # repeats whatever the generator already assumed. The first version of
    # this function compared a number to itself and passed a 2x error.
    declared = int(s["total_positions"])
    if len(slots) != declared:
        problems.append(
            "generated %d slots but total_positions declares %d - the "
            "parameters and the geometry disagree" % (len(slots), declared))
    ids = set()
    for r in slots:
        if r["slot_id"] in ids:
            problems.append("duplicate slot_id %s" % r["slot_id"])
        ids.add(r["slot_id"])
        if not 1 <= r["floor"] <= int(b["floors"]):
            problems.append("floor out of range: %s" % r["slot_id"])
        if not 1 <= r["aisle"] <= int(s["aisle_modules_per_floor"]):
            problems.append("aisle out of range: %s" % r["slot_id"])
        if not 1 <= r["bay"] <= int(s["bays_per_face"]):
            problems.append("bay out of range: %s" % r["slot_id"])
        if not 1 <= r["level"] <= int(s["levels_per_bay"]):
            problems.append("level out of range: %s" % r["slot_id"])
    return problems


# ----------------------------------------------------------------- main

def main():
    ap = argparse.ArgumentParser(description=__doc__,
                                 formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("params")
    ap.add_argument("--true-scale", action="store_true",
                    help="ignore the presentation block; emit true metres only")
    ap.add_argument("--out", default=None)
    args = ap.parse_args()

    params, phash = load_params(args.params)
    sf = scale_factors(params, args.true_scale)
    site = params["site"]["site_id"]
    out_dir = args.out or os.path.join(
        os.path.dirname(os.path.abspath(args.params)), "..", "out", site)
    out_dir = os.path.normpath(out_dir)
    os.makedirs(out_dir, exist_ok=True)

    slots = build_slots(params, sf)
    graph = build_aisle_graph(params, sf)
    ops_slots = build_operational_slots(params, sf)
    problems = validate(params, slots) + validate_operational(params, ops_slots)
    contradictions = dock_contradictions(params)

    fields = ["slot_id", "floor", "aisle", "side", "bay", "level", "position",
              "x", "y", "z", "px", "py", "pz", "pick_face"]
    with open(os.path.join(out_dir, "slots.csv"), "w", newline="", encoding="utf-8") as fh:
        w = csv.DictWriter(fh, fieldnames=fields)
        w.writeheader()
        w.writerows(slots)

    ops_fields = ["slot_id", "zone_id", "kind", "floor", "aisle", "side", "bay",
                  "level", "position", "x", "y", "z", "px", "py", "pz"]
    with open(os.path.join(out_dir, "operational_slots.csv"), "w", newline="",
              encoding="utf-8") as fh:
        w = csv.DictWriter(fh, fieldnames=ops_fields)
        w.writeheader()
        w.writerows(ops_slots)

    with open(os.path.join(out_dir, "aisle_graph.json"), "w", encoding="utf-8") as fh:
        json.dump(graph, fh, indent=1)

    xs = [r["x"] for r in slots]
    ys = [r["y"] for r in slots]
    zs = [r["z"] for r in slots]
    pzs = [r["pz"] for r in slots]
    manifest = {
        "site_id": site,
        "param_sha256_12": phash,
        "presentation_applied": sf["on"],
        "presentation_factors": {k: v for k, v in sf.items() if k != "on"},
        "slots": len(slots),
        "operational_slots": len(ops_slots),
        "graph_nodes": len(graph["nodes"]),
        "graph_edges": len(graph["edges"]),
        "extent_true_m": {"x": round(max(xs) - min(xs), 2),
                          "y": round(max(ys) - min(ys), 2),
                          "z": round(max(zs) - min(zs), 2)},
        "extent_presentation_z_m": round(max(pzs) - min(pzs), 2),
        "validation_problems": problems,
    }
    with open(os.path.join(out_dir, "manifest.json"), "w", encoding="utf-8") as fh:
        json.dump(manifest, fh, indent=1)

    print("site            %s" % site)
    print("params sha      %s" % phash)
    print("presentation    %s" % ("ON %s" % manifest["presentation_factors"]
                                  if sf["on"] else "off (true scale)"))
    print("slots           %d" % len(slots))
    print("ops slots       %d (dock + staging, not pallet positions)" % len(ops_slots))
    print("graph           %d nodes, %d edges" % (len(graph["nodes"]), len(graph["edges"])))
    print("extent true     %.1f x %.1f x %.1f m" % (
        manifest["extent_true_m"]["x"], manifest["extent_true_m"]["y"],
        manifest["extent_true_m"]["z"]))
    print("extent pres z   %.1f m" % manifest["extent_presentation_z_m"])
    print("out             %s" % out_dir)
    if contradictions:
        print()
        for c in contradictions:
            print("CONTRADICTION    " + c)

    if problems:
        print("\nVALIDATION PROBLEMS (%d):" % len(problems))
        for p in problems[:12]:
            print("  " + p)
        return 1
    print("\nvalidation      clean")
    return 0


if __name__ == "__main__":
    sys.exit(main())
