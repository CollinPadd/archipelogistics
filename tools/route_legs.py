#!/usr/bin/env python3
"""
route_legs.py -- route charter legs over water and write them into
out/network/geography.json, without re-fetching OpenStreetMap.

    py -3.14 tools/route_legs.py --add CHTR-SIN-GUE:NFI-SIN:GUE-01 \
        --add CHTR-CYP-GUE:NFI-CYP:GUE-01 --drop CHTR-SIN-FID --drop CHTR-CYP-FID

tools/geography.py builds geography.json from a cache of OSM downloads
(out/network/_osm-cache) that is not kept in the repository. This tool uses
the island rings ALREADY IN geography.json, so it needs no network:

  * the same WaterMask, A* and line-of-sight simplification as geography.py,
    at the same 75 m grid and one cell of dilation;
  * BUT the rings are geography.json's Douglas-Peucker-decimated copies
    (35 m tolerance), not the raw Nominatim polygons, and the land-crossing
    check is against those same rings, not the 75,333-segment raw coastline
    geography.py used. Both are stated in each new route's basis.

A positive control runs first: every --control leg that geography.json
already holds is re-routed here, and its length must agree with the stored
track to within --control-tol (default 3%), or the tool refuses to write.

Endpoints are site centroids from geography.json's sites, snapped to the
nearest water cell, exactly as geography.py does for charter legs.
"""
import argparse
import importlib.util
import json
import math
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.join(HERE, "..")


def load_geo_module():
    spec = importlib.util.spec_from_file_location(
        "geography", os.path.join(HERE, "geography.py"))
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--geo", default=os.path.join(ROOT, "out", "network",
                                                  "geography.json"))
    ap.add_argument("--add", action="append", default=[],
                    help="LEG-ID:ORIGIN-SITE:DEST-SITE, optionally "
                         "@LAT,LON[,NAME] to land at a point that is not the "
                         "destination site (a marina), the landside being drayage")
    ap.add_argument("--drop", action="append", default=[],
                    help="leg_id to remove from geography.json routes")
    ap.add_argument("--control", action="append", default=[],
                    help="existing leg to re-route as a positive control")
    ap.add_argument("--control-tol", type=float, default=0.03)
    ap.add_argument("--knots", type=float, default=10.0,
                    help="charter speed for crossing_minutes (ASSUMPTION, "
                         "the basis every charter leg in 009 uses)")
    ap.add_argument("--metres", type=float, default=75.0)
    ap.add_argument("--dry-run", action="store_true")
    ap.add_argument("--dump", help="LAT,LON[,CELLS]: print the water mask around "
                    "a point as text (# land, + dilated margin, . water, @ point) and stop")
    args = ap.parse_args()

    geo = load_geo_module()
    with open(args.geo, encoding="utf-8") as f:
        doc = json.load(f)

    rings = [i["ring"] for i in doc["islands"]]
    mask = geo.WaterMask(rings, metres=args.metres, dilate=1)
    sites = {s["id"]: s for s in doc["sites"]}
    if args.dump:
        v = [float(x) for x in args.dump.split(",")]
        n = int(v[2]) if len(v) > 2 else 18
        cy, cx = mask.cell(v[0], v[1])
        for y in range(cy - n, cy + n + 1):
            row = ""
            for x in range(cx - 2 * n, cx + 2 * n + 1):
                row += ("@" if (y, x) == (cy, cx) else "#" if mask.is_land(y, x, dilated=False)
                        else "+" if mask.is_land(y, x) else ".")
            lat = mask.latlon(y, cx)[0]
            print(f"{lat:9.5f} {row}")
        lo0 = mask.latlon(cy, cx - 2 * n)[1]; lo1 = mask.latlon(cy, cx + 2 * n)[1]
        print(f"          lon {lo0:.4f} .. {lo1:.4f}, one cell = {args.metres:.0f} m")
        for sid, si in sites.items():
            yy, xx = mask.cell(si["lat"], si["lon"])
            if abs(yy - cy) <= n and abs(xx - cx) <= 2 * n:
                print(f"          site {sid} at row {yy - cy:+d}, col {xx - cx:+d}")
        return

    # every ring edge, for the land-crossing check
    edges = []
    for isl in doc["islands"]:
        r = isl["ring"]
        for i in range(len(r) - 1):
            edges.append((tuple(r[i]), tuple(r[i + 1]), isl["name"]))

    def hits(pts):
        out = []
        for i in range(len(pts) - 1):
            p, q = tuple(pts[i]), tuple(pts[i + 1])
            for a, b, name in edges:
                if geo.seg_intersect(p, q, a, b):
                    out.append((i, name))
        return out

    def route(origin, dest, land=None):
        o, d = sites[origin], sites[dest]
        if land:
            d = {"lat": land[0], "lon": land[1]}
        (sy, sx), snap_o = mask.nearest_water(o["lat"], o["lon"])
        (gy, gx), snap_d = mask.nearest_water(d["lat"], d["lon"])
        cells = mask.astar((sy, sx), (gy, gx))
        if cells is None:
            raise SystemExit(f"{origin}->{dest}: no water path")
        pulled = mask.string_pull(cells)
        pts = [[round(v, 6) for v in mask.latlon(y, x)] for y, x in pulled]
        straight = geo.haversine_km((o["lat"], o["lon"]), (d["lat"], d["lon"]))
        return pts, geo.track_km(pts), straight, snap_o, snap_d

    by_leg = {r["leg_id"]: r for r in doc["routes"]}

    print("== positive control")
    for lid in args.control:
        old = by_leg.get(lid)
        if not old:
            raise SystemExit(f"control {lid} is not in {args.geo}")
        pts, tk, _, _, _ = route(old["from"], old["to"])
        rel = abs(tk - old["track_km"]) / old["track_km"]
        print(f"   {lid:<13} stored {old['track_km']:7.3f} km  "
              f"re-routed {tk:7.3f} km  ({rel * 100:+.1f}%)  "
              f"ring crossings {len(hits(pts))}")
        if rel > args.control_tol:
            raise SystemExit(f"control {lid} disagrees by {rel:.1%}; "
                             f"the decimated rings are not a fair stand-in")

    print("== new legs")
    new = []
    for spec in args.add:
        land = None
        if "@" in spec:
            spec, at = spec.split("@", 1)
            parts = at.split(",")
            land = (float(parts[0]), float(parts[1]), parts[2] if len(parts) > 2 else "the landing")
        lid, origin, dest = spec.split(":")
        pts, tk, straight, so, sd = route(origin, dest, land)
        h = hits(pts)
        if h:
            raise SystemExit(f"{lid} crosses land: {h[:5]}")
        cm = round(tk / (args.knots * 1.852) * 60, 2)
        print(f"   {lid:<13} {len(pts):>3} wp  track={tk:7.3f} km  "
              f"straight={straight:7.3f} km  crossing={cm} min  "
              f"snap {so * 1000:.0f} m / {sd * 1000:.0f} m  ring crossings 0")
        print(f"   {'':<13} waypoints {pts}")
        new.append({
            "leg_id": lid, "mode": "charter_boat", "from": origin, "to": dest,
            "waypoints": pts,
            **({"lands_at": {"lat": land[0], "lon": land[1], "name": land[2]}} if land else {}),
            "track_km": round(tk, 3),
            "straight_km": round(straight, 3),
            "crossing_minutes": cm,
            "is_verified": False,
            "basis": (
                f"ASSUMPTION, NOT SOURCED. Shortest navigable-water path from "
                f"A* over a {args.metres:.0f} m water mask, then line-of-sight "
                f"simplified, by tools/route_legs.py. Rasterised from the "
                f"DECIMATED island rings in this file (35 m Douglas-Peucker), "
                f"not the raw OSM polygons, and checked for land crossings "
                f"against those same rings only. No operator, vessel or "
                f"sailed track exists for this leg. Endpoints are the nearest "
                f"water cell to each site centroid: origin snapped "
                f"{so * 1000:.0f} m, destination snapped {sd * 1000:.0f} m"
                + (f" from {land[2]} ({land[0]}, {land[1]}), where the boat "
                   f"lands; the rest of the way to {dest} is drayage and not "
                   f"in this track" if land else "") + ". "
                f"crossing_minutes is the track at an assumed "
                f"{args.knots:g} knots. Depth, rocks, tidal current and "
                f"traffic separation are NOT modelled."),
        })

    routes = [r for r in doc["routes"]
              if r["leg_id"] not in set(args.drop)
              and r["leg_id"] not in {n["leg_id"] for n in new}]
    routes.extend(new)
    routes.sort(key=lambda r: r["leg_id"])
    doc["routes"] = routes
    print(f"== {len(routes)} routes after dropping {args.drop or 'none'}")
    if args.dry_run:
        print("   dry run, nothing written")
        return
    with open(args.geo, "w", encoding="utf-8") as f:
        json.dump(doc, f, separators=(",", ":"))
    print(f"   wrote {os.path.relpath(args.geo, ROOT)}")


if __name__ == "__main__":
    sys.exit(main())
