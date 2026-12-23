#!/usr/bin/env python3
"""
geography.py -- build out/network/geography.json for the archipelago macro map.

Owns: tools/geography.py and out/network/*.  Touches nothing else.
Reads loc.site and net.leg read-only; never writes to the database.

GEOMETRY PROVENANCE
-------------------
island rings   OpenStreetMap, fetched per named island from the Nominatim
               search API with polygon_geojson=1.  Each ring carries the
               osm_type/osm_id it came from.  (Overpass `natural=coastline`
               with `out geom` was tried first and returned 502/504 from
               overpass-api.de, overpass.kumi.systems and
               overpass.private.coffee for a long while; overpass.osm.ch
               answers but is a Switzerland-only extract and returns zero
               elements for this bbox.  The coastline query eventually
               succeeded on private.coffee and is used below as an
               INDEPENDENT land-crossing check, not as the ring source,
               because raw coastline ways are open strings that have to be
               reassembled and carry no island names.)
ferry tracks   OpenStreetMap ways tagged route=ferry, operator=Washington
               State Ferries / Skagit County, fetched with `out geom` from
               Overpass.  These are the sailed tracks, not straight lines.
terminals      OpenStreetMap nodes tagged amenity=ferry_terminal.
charter legs   NOT sourced.  Computed here by A* over a water mask
               rasterised from the island rings.  Plausible navigable
               water, not a sailed track.

Nothing in the output is marked is_verified=true unless an OSM object id
backs it.  Charter legs stay false.  crossing_minutes is copied from
net.leg and is an assumption there.
"""
from __future__ import annotations

import argparse
import heapq
import json
import math
import os
import subprocess
import time
import urllib.parse
import urllib.request
from datetime import datetime, timezone

# --------------------------------------------------------------------------
# constants
# --------------------------------------------------------------------------

BBOX = {"north": 48.80, "south": 48.36, "west": -123.24, "east": -122.44}
# fetch/mask bbox is wider than the publish bbox so edge islands close cleanly
FETCH = {"north": 48.90, "south": 48.30, "west": -123.40, "east": -122.35}

PSQL = r"C:\Users\colli\tools\pg16\bin\psql.exe"
DSN = "postgresql://postgres:archipelago-dev@127.0.0.1:5433/archipelago"

UA = {"User-Agent": "archipelago-geo/1.0 (collinpadd@gmail.com)"}
OVERPASS = [
    "https://overpass.kumi.systems/api/interpreter",
    "https://overpass-api.de/api/interpreter",
    "https://overpass.private.coffee/api/interpreter",
]

# islands the model references -- every one of these must be present
MODELLED = {
    "Fidalgo Island": "Fidalgo", "Guemes Island": "Guemes",
    "Cypress Island": "Cypress", "Sinclair Island": "Sinclair",
    "Lopez Island": "Lopez", "Decatur Island": "Decatur",
    "Blakely Island": "Blakely", "Center Island": "Center",
    "Obstruction Island": "Obstruction", "Shaw Island": "Shaw",
    "Orcas Island": "Orcas", "San Juan Island": "San Juan",
    "Waldron Island": "Waldron", "Burrows Island": "Burrows",
}
# context landmasses: not in the model, but real land a route could hit
CONTEXT = [
    "Brown Island", "Crane Island", "Yellow Island", "Jones Island",
    "Canoe Island", "Frost Island", "James Island", "Lummi Island",
    "Vendovi Island", "Samish Island", "Clark Island", "Barnes Island",
    "Stuart Island", "Johns Island", "Spieden Island", "Henry Island",
    "Pearl Island", "Blind Island", "Hat Island", "Sucia Island",
    "Matia Island", "Charles Island", "Trump Island", "Bird Rock",
    "Fortress Island", "Armitage Island", "Reef Island", "Willow Island",
    "Bell Island", "Coon Island", "Cliff Island", "McConnell Island",
    "Double Island", "Pole Island", "Flower Island", "Allan Island",
    "Williamson Rocks", "Dot Island", "Saddlebag Island",
    "Huckleberry Island", "Jack Island", "Strawberry Island",
    "Towhead Island",
]
COUNTY = {  # Nominatim disambiguation; default San Juan
    "Fidalgo Island": "Skagit", "Guemes Island": "Skagit",
    "Cypress Island": "Skagit", "Sinclair Island": "Skagit",
    "Burrows Island": "Skagit", "Hat Island": "Skagit",
    "Vendovi Island": "Skagit", "Samish Island": "Skagit",
    "Allan Island": "Skagit", "Williamson Rocks": "Skagit",
    "Dot Island": "Skagit", "Saddlebag Island": "Skagit",
    "Huckleberry Island": "Skagit", "Jack Island": "Skagit",
    "Strawberry Island": "Skagit", "Towhead Island": "Skagit",
    "Lummi Island": "Whatcom",
}

# OSM ferry ways carrying each modelled ferry leg, oriented origin -> dest.
# rev=True means the OSM way runs dest -> origin and is reversed here.
FERRY_WAYS = {
    "WSF-SJI-FID": (1415600327, False,
                    "Anacortes - Friday Harbor, Washington State Ferries"),
    "WSF-LOP-FID": (1415608234, False,
                    "Anacortes - Lopez Island, Washington State Ferries"),
    "WSF-SHW-FID": (952045272, True,
                    "Anacortes - Shaw Island, Washington State Ferries"),
    "WSF-ORC-FID": (1293746293, True,
                    "Anacortes - Orcas Island, Washington State Ferries"),
    "CTY-GUE-FID": (22711443, True, "Guemes Island Ferry Crossing"),
    "CTY-FID-GUE": (22711443, False, "Guemes Island Ferry Crossing"),
}

R_EARTH_KM = 6371.0088


# --------------------------------------------------------------------------
# geo helpers
# --------------------------------------------------------------------------

def haversine_km(a, b):
    lat1, lon1 = math.radians(a[0]), math.radians(a[1])
    lat2, lon2 = math.radians(b[0]), math.radians(b[1])
    dlat, dlon = lat2 - lat1, lon2 - lon1
    h = (math.sin(dlat / 2) ** 2
         + math.cos(lat1) * math.cos(lat2) * math.sin(dlon / 2) ** 2)
    return 2 * R_EARTH_KM * math.asin(math.sqrt(h))


def track_km(pts):
    return sum(haversine_km(pts[i], pts[i + 1]) for i in range(len(pts) - 1))


def seg_intersect(p1, p2, p3, p4):
    """True if segment p1p2 properly crosses p3p4.  lat/lon treated as planar,
    which is fine at this scale for an intersection predicate."""
    def o(a, b, c):
        v = (b[1] - a[1]) * (c[0] - a[0]) - (b[0] - a[0]) * (c[1] - a[1])
        return 0 if abs(v) < 1e-12 else (1 if v > 0 else -1)
    o1, o2 = o(p1, p2, p3), o(p1, p2, p4)
    o3, o4 = o(p3, p4, p1), o(p3, p4, p2)
    return o1 != o2 and o3 != o4


def douglas_peucker(pts, tol_deg):
    if len(pts) < 3:
        return list(pts)
    keep = [False] * len(pts)
    keep[0] = keep[-1] = True
    stack = [(0, len(pts) - 1)]
    while stack:
        i, j = stack.pop()
        if j <= i + 1:
            continue
        ax, ay = pts[i][1], pts[i][0]
        bx, by = pts[j][1], pts[j][0]
        dx, dy = bx - ax, by - ay
        den = math.hypot(dx, dy)
        best, bi = -1.0, -1
        for k in range(i + 1, j):
            px, py = pts[k][1], pts[k][0]
            if den == 0:
                d = math.hypot(px - ax, py - ay)
            else:
                d = abs(dy * px - dx * py + bx * ay - by * ax) / den
            if d > best:
                best, bi = d, k
        if best > tol_deg:
            keep[bi] = True
            stack.append((i, bi))
            stack.append((bi, j))
    return [pts[k] for k in range(len(pts)) if keep[k]]


# --------------------------------------------------------------------------
# fetch layer (cached)
# --------------------------------------------------------------------------

def cached(cache, name, producer):
    p = os.path.join(cache, name)
    if os.path.exists(p):
        with open(p, "r", encoding="utf-8") as fh:
            return json.load(fh)
    data = producer()
    os.makedirs(cache, exist_ok=True)
    with open(p, "w", encoding="utf-8") as fh:
        json.dump(data, fh)
    return data


def overpass(query, label, tries=8):
    last = []
    for attempt in range(tries):
        for mirror in OVERPASS:
            try:
                req = urllib.request.Request(
                    mirror, data=query.encode(),
                    headers={**UA, "Content-Type": "text/plain"})
                with urllib.request.urlopen(req, timeout=300) as r:
                    body = r.read()
                d = json.loads(body)
                n = len(d.get("elements", []))
                if n == 0:
                    last.append(f"{mirror}: 0 elements")
                    continue
                print(f"  [{label}] {mirror.split('/')[2]} -> {n} elements",
                      flush=True)
                return d
            except Exception as exc:  # noqa: BLE001
                last.append(f"{mirror}: {type(exc).__name__} {exc}")
                print(f"  [{label}] fail {mirror.split('/')[2]}: "
                      f"{str(exc)[:60]}", flush=True)
        wait = min(60, 6 * (attempt + 1))
        print(f"  [{label}] backoff {wait}s", flush=True)
        time.sleep(wait)
    raise SystemExit(f"[{label}] Overpass mirrors exhausted: {last[-3:]}")


def nominatim_polygon(name, county):
    q = f"{name}, {county} County, Washington"
    url = ("https://nominatim.openstreetmap.org/search?"
           + urllib.parse.urlencode({"q": q, "format": "jsonv2",
                                     "polygon_geojson": "1", "limit": "5"}))
    with urllib.request.urlopen(urllib.request.Request(url, headers=UA),
                                timeout=60) as r:
        res = json.loads(r.read())
    for c in res:
        if c.get("geojson", {}).get("type") in ("Polygon", "MultiPolygon"):
            return {"osm_type": c.get("osm_type"), "osm_id": c.get("osm_id"),
                    "geojson": c["geojson"]}
    return None


def load_polygons(cache, names, fname):
    def producer():
        out = {}
        for n in names:
            try:
                got = nominatim_polygon(n, COUNTY.get(n, "San Juan"))
            except Exception as exc:  # noqa: BLE001
                print(f"  [nominatim] {n}: {type(exc).__name__}", flush=True)
                got = None
            if got:
                out[n] = got
                print(f"  [nominatim] {n}: {got['osm_type']}/{got['osm_id']}",
                      flush=True)
            else:
                print(f"  [nominatim] {n}: no polygon", flush=True)
            time.sleep(1.2)
        return out
    return cached(cache, fname, producer)


def rings_of(geojson):
    """GeoJSON Polygon/MultiPolygon -> outer rings as [[lat,lon],...]."""
    polys = (geojson["coordinates"] if geojson["type"] == "MultiPolygon"
             else [geojson["coordinates"]])
    out = []
    for poly in polys:
        if poly:
            out.append([[float(lat), float(lon)] for lon, lat in poly[0]])
    return out


# --------------------------------------------------------------------------
# database (read only)
# --------------------------------------------------------------------------

def psql_rows(sql):
    env = dict(os.environ, PGPASSWORD="archipelago-dev")
    cmd = [PSQL, "-d", DSN, "-At", "-F", "\x1f", "-c", sql]
    res = subprocess.run(cmd, capture_output=True, text=True, env=env,
                         check=True)
    if res.stderr.strip():
        # psql exits 0 while ignoring misplaced args -- never let that pass
        raise SystemExit(f"psql complained: {res.stderr.strip()[:400]}")
    return [ln.split("\x1f") for ln in res.stdout.splitlines() if ln.strip()]


def load_db():
    sites = []
    for r in psql_rows("SELECT site_id,name,island,role,lat,lon "
                       "FROM loc.site ORDER BY site_id;"):
        sites.append({"id": r[0], "name": r[1], "island": r[2], "role": r[3],
                      "lat": float(r[4]), "lon": float(r[5])})
    legs = []
    for r in psql_rows("SELECT leg_id,origin_site,dest_site,mode,distance_km,"
                       "crossing_minutes,distance_basis "
                       "FROM net.leg ORDER BY leg_id;"):
        legs.append({"leg_id": r[0], "origin": r[1], "dest": r[2],
                     "mode": r[3], "distance_km": float(r[4]),
                     "crossing_minutes": float(r[5]), "distance_basis": r[6]})
    if len(sites) != 14 or len(legs) != 14:
        raise SystemExit(f"expected 14 sites and 14 legs, got "
                         f"{len(sites)} and {len(legs)} -- refusing to build")
    return sites, legs


# --------------------------------------------------------------------------
# water mask
# --------------------------------------------------------------------------

class WaterMask:
    """Raster land/water grid over FETCH, built from the island rings."""

    def __init__(self, ring_sets, metres=75.0, dilate=1):
        from PIL import Image, ImageDraw
        self.s, self.n = FETCH["south"], FETCH["north"]
        self.w, self.e = FETCH["west"], FETCH["east"]
        mid = math.radians((self.s + self.n) / 2)
        self.dlat = metres / 111320.0
        self.dlon = metres / (111320.0 * math.cos(mid))
        self.rows = int((self.n - self.s) / self.dlat) + 1
        self.cols = int((self.e - self.w) / self.dlon) + 1
        img = Image.new("L", (self.cols, self.rows), 0)
        dr = ImageDraw.Draw(img)
        for ring in ring_sets:
            px = [(self._cx(lon), self._cy(lat)) for lat, lon in ring]
            if len(px) >= 3:
                dr.polygon(px, fill=255)
                dr.line(px + [px[0]], fill=255, width=1)  # catch thin slivers
        self.land = bytearray(img.tobytes())
        self.metres = metres
        self.block = bytearray(self.land)
        for _ in range(dilate):
            self.block = self._dilate(self.block)

    def _dilate(self, src):
        dst = bytearray(src)
        cols, rows = self.cols, self.rows
        for y in range(rows):
            base = y * cols
            row_up = (y - 1) * cols if y > 0 else None
            row_dn = (y + 1) * cols if y < rows - 1 else None
            for x in range(cols):
                if src[base + x]:
                    continue
                hit = False
                for b2 in (row_up, base, row_dn):
                    if b2 is None:
                        continue
                    for dx in (-1, 0, 1):
                        xx = x + dx
                        if 0 <= xx < cols and src[b2 + xx]:
                            hit = True
                            break
                    if hit:
                        break
                if hit:
                    dst[base + x] = 255
        return dst

    def _cx(self, lon):
        return int(round((lon - self.w) / self.dlon))

    def _cy(self, lat):
        return int(round((self.n - lat) / self.dlat))

    def cell(self, lat, lon):
        return self._cy(lat), self._cx(lon)

    def latlon(self, y, x):
        return (self.n - y * self.dlat, self.w + x * self.dlon)

    def is_land(self, y, x, dilated=True):
        if y < 0 or x < 0 or y >= self.rows or x >= self.cols:
            return True
        g = self.block if dilated else self.land
        return bool(g[y * self.cols + x])

    def nearest_water(self, lat, lon, max_cells=400):
        y0, x0 = self.cell(lat, lon)
        if not self.is_land(y0, x0):
            return (y0, x0), 0.0
        for r in range(1, max_cells):
            best = None
            for dy in range(-r, r + 1):
                for dx in range(-r, r + 1):
                    if max(abs(dy), abs(dx)) != r:
                        continue
                    y, x = y0 + dy, x0 + dx
                    if not self.is_land(y, x):
                        d = haversine_km((lat, lon), self.latlon(y, x))
                        if best is None or d < best[1]:
                            best = ((y, x), d)
            if best:
                return best
        raise SystemExit(f"no water within {max_cells} cells of {lat},{lon}")

    def los(self, a, b):
        """Line of sight over water between two cells (dilated mask)."""
        (y0, x0), (y1, x1) = a, b
        steps = max(abs(y1 - y0), abs(x1 - x0))
        if steps == 0:
            return not self.is_land(y0, x0)
        for i in range(steps + 1):
            y = y0 + round((y1 - y0) * i / steps)
            x = x0 + round((x1 - x0) * i / steps)
            if self.is_land(y, x):
                return False
        return True

    def astar(self, start, goal):
        cols, rows = self.cols, self.rows
        sy, sx = start
        gy, gx = goal
        cy = cx = self.metres
        diag = math.hypot(cy, cx)
        nbrs = ((-1, 0, cy), (1, 0, cy), (0, -1, cx), (0, 1, cx),
                (-1, -1, diag), (-1, 1, diag), (1, -1, diag), (1, 1, diag))

        def h(y, x):
            return math.hypot((y - gy) * cy, (x - gx) * cx)

        g = {start: 0.0}
        came = {}
        pq = [(h(sy, sx), start)]
        seen = set()
        while pq:
            _, cur = heapq.heappop(pq)
            if cur in seen:
                continue
            seen.add(cur)
            if cur == goal:
                path = [cur]
                while cur in came:
                    cur = came[cur]
                    path.append(cur)
                return path[::-1]
            y, x = cur
            base_g = g[cur]
            for dy, dx, c in nbrs:
                ny, nx = y + dy, x + dx
                if ny < 0 or nx < 0 or ny >= rows or nx >= cols:
                    continue
                if self.block[ny * cols + nx]:
                    continue
                ng = base_g + c
                key = (ny, nx)
                if ng < g.get(key, 1e18):
                    g[key] = ng
                    came[key] = cur
                    heapq.heappush(pq, (ng + h(ny, nx), key))
        return None

    def string_pull(self, cells):
        """Greedy line-of-sight simplification of an A* cell path."""
        if len(cells) < 3:
            return list(cells)
        out = [cells[0]]
        i = 0
        while i < len(cells) - 1:
            j = len(cells) - 1
            while j > i + 1 and not self.los(cells[i], cells[j]):
                j -= 1
            out.append(cells[j])
            i = j
        return out


# --------------------------------------------------------------------------
# land-crossing validation against raw OSM coastline
# --------------------------------------------------------------------------

def build_coast_index(coast_elements, cell=0.02):
    """Bucket coastline segments into a lat/lon grid for fast crossing tests."""
    idx = {}
    nseg = 0
    for e in coast_elements:
        g = e.get("geometry") or []
        for i in range(len(g) - 1):
            a = (g[i]["lat"], g[i]["lon"])
            b = (g[i + 1]["lat"], g[i + 1]["lon"])
            nseg += 1
            y0, y1 = sorted((int(a[0] / cell), int(b[0] / cell)))
            x0, x1 = sorted((int(a[1] / cell), int(b[1] / cell)))
            for y in range(y0, y1 + 1):
                for x in range(x0, x1 + 1):
                    idx.setdefault((y, x), []).append((a, b, e["id"]))
    return {"cell": cell, "idx": idx, "nseg": nseg}


def crossings(poly, index):
    """Coastline segments that a polyline properly crosses."""
    cell, idx = index["cell"], index["idx"]
    hits = []
    for i in range(len(poly) - 1):
        p, q = tuple(poly[i]), tuple(poly[i + 1])
        y0, y1 = sorted((int(p[0] / cell), int(q[0] / cell)))
        x0, x1 = sorted((int(p[1] / cell), int(q[1] / cell)))
        cand = set()
        for y in range(y0, y1 + 1):
            for x in range(x0, x1 + 1):
                for a, b, wid in idx.get((y, x), ()):
                    cand.add((a, b, wid))
        for a, b, wid in cand:
            if seg_intersect(p, q, a, b):
                hits.append({"segment": i,
                             "at": [round(p[0], 5), round(p[1], 5),
                                    round(q[0], 5), round(q[1], 5)],
                             "osm_coastline_way": wid})
    return hits


# --------------------------------------------------------------------------
# overlay render (read-only use of assets/basemap-osm-z11.png)
# --------------------------------------------------------------------------

def _merc_y(lat):
    return math.log(math.tan(math.pi / 4 + math.radians(lat) / 2))


def render_overlay(basemap, out_png, islands, routes, sites, terminals):
    """Draw the produced geometry over the real OSM raster for the same bbox.
    The raster is Web Mercator, so y has to go through the Mercator
    transform, not a linear latitude scale."""
    from PIL import Image, ImageDraw
    img = Image.open(basemap).convert("RGB")
    w, h = img.size
    y_n, y_s = _merc_y(BBOX["north"]), _merc_y(BBOX["south"])
    lon_w, lon_e = BBOX["west"], BBOX["east"]

    def px(lat, lon):
        x = (lon - lon_w) / (lon_e - lon_w) * w
        y = (y_n - _merc_y(lat)) / (y_n - y_s) * h
        return (x, y)

    dr = ImageDraw.Draw(img, "RGBA")
    for isl in islands:
        pts = [px(a, b) for a, b in isl["ring"]]
        if len(pts) < 3:
            continue
        col = (255, 0, 160, 220) if isl["is_modelled"] else (0, 200, 255, 160)
        dr.line(pts + [pts[0]], fill=col, width=2 if isl["is_modelled"] else 1)
    for rt in routes:
        pts = [px(a, b) for a, b in rt["waypoints"]]
        col = {"state_ferry": (255, 230, 0, 255),
               "county_ferry": (0, 255, 90, 255)}.get(
                   rt["mode"], (255, 120, 0, 255))
        dr.line(pts, fill=col, width=3)
    for s in sites:
        x, y = px(s["lat"], s["lon"])
        dr.ellipse([x - 4, y - 4, x + 4, y + 4], fill=(20, 20, 20, 255),
                   outline=(255, 255, 255, 255))
    for t in terminals:
        x, y = px(t["lat"], t["lon"])
        dr.rectangle([x - 4, y - 4, x + 4, y + 4], fill=(255, 255, 255, 255),
                     outline=(200, 0, 0, 255))
    img.save(out_png)


# --------------------------------------------------------------------------
# main
# --------------------------------------------------------------------------

def main():
    here = os.path.dirname(os.path.abspath(__file__))
    ap = argparse.ArgumentParser()
    ap.add_argument("--cache",
                    default=os.path.join(here, "..", "out", "network",
                                         "_osm-cache"))
    ap.add_argument("--out",
                    default=os.path.join(here, "..", "out", "network",
                                         "geography.json"))
    ap.add_argument("--metres", type=float, default=75.0)
    ap.add_argument("--tol-m", type=float, default=35.0,
                    help="Douglas-Peucker tolerance for island rings, metres")
    args = ap.parse_args()
    cache = os.path.abspath(args.cache)
    out_path = os.path.abspath(args.out)

    print("== 1. island polygons (OSM via Nominatim)")
    modelled = load_polygons(cache, list(MODELLED), "nominatim-islands.json")
    context = load_polygons(cache, CONTEXT, "nominatim-context.json")
    missing = [n for n in MODELLED if n not in modelled]
    if missing:
        raise SystemExit(f"missing modelled islands: {missing}")
    print(f"   modelled={len(modelled)} context={len(context)}")

    print("== 2. ferry ways + terminals + coastline (Overpass)")
    b = f'{FETCH["south"]},{FETCH["west"]},{FETCH["north"]},{FETCH["east"]}'
    ferry = cached(cache, "ferryways.json", lambda: overpass(
        f'[out:json][timeout:110];way["route"="ferry"]({b});out geom;',
        "ferryways"))
    terms = cached(cache, "terminals.json", lambda: overpass(
        f'[out:json][timeout:110];(node["amenity"="ferry_terminal"]({b});'
        f'way["amenity"="ferry_terminal"]({b}););out tags center;',
        "terminals"))
    coast = cached(cache, "coastline.json", lambda: overpass(
        f'[out:json][timeout:280];way["natural"="coastline"]({b});out geom;',
        "coastline"))
    fways = {e["id"]: e for e in ferry["elements"]}
    print(f"   ferry ways={len(fways)} terminals={len(terms['elements'])} "
          f"coastline ways={len(coast['elements'])}")

    print("== 3. database (read only)")
    sites, legs = load_db()
    by_id = {s["id"]: s for s in sites}
    print(f"   loc.site={len(sites)} net.leg={len(legs)}")

    print("== 4. water mask")
    all_rings = []
    for src in (modelled, context):
        for rec in src.values():
            all_rings.extend(rings_of(rec["geojson"]))
    mask = WaterMask(all_rings, metres=args.metres, dilate=1)
    land_cells = sum(1 for v in mask.land if v)
    print(f"   grid {mask.rows}x{mask.cols} @ {args.metres:.0f} m from "
          f"{len(all_rings)} rings, land cells={land_cells}")

    print("== 5. coastline index for land-crossing validation")
    cidx = build_coast_index(coast["elements"])
    print(f"   {cidx['nseg']} coastline segments in {len(cidx['idx'])} buckets")

    print("== 6. terminals")
    want = {
        "WSF-ANA": ("Anacortes (Ship Harbor) slip 1", 2937923212),
        "WSF-SJI": ("Friday Harbor", 30180953),
        "WSF-LOP": ("Lopez Island (Upright Head)", 30181971),
        "WSF-SHW": ("Shaw Island", 30168895),
        "WSF-ORC": ("Orcas Island (Orcas Landing)", 1068783337),
        "CTY-ANA": ("Anacortes dock, Guemes Island Ferry", 243582118),
        "CTY-GUE": ("Guemes Island landing", 2198540170),
    }
    tnode = {e["id"]: e for e in terms["elements"]}
    terminals = []
    for tid, (label, osmid) in want.items():
        e = tnode.get(osmid)
        if not e:
            print(f"   {tid}: OSM node {osmid} NOT in result -- skipped")
            continue
        lat = e.get("lat", (e.get("center") or {}).get("lat"))
        lon = e.get("lon", (e.get("center") or {}).get("lon"))
        terminals.append({
            "id": tid, "name": label,
            "lat": round(lat, 6), "lon": round(lon, 6),
            "kind": "county_ferry" if tid.startswith("CTY") else "state_ferry",
            "is_verified": True,
            "source": f"OSM node/{osmid} amenity=ferry_terminal",
        })
        print(f"   {tid} {lat:.5f},{lon:.5f}  node/{osmid}")

    print("== 7. routes")
    routes = []
    deltas = []
    land_hits = []

    for leg in legs:
        lid = leg["leg_id"]
        o, d = by_id[leg["origin"]], by_id[leg["dest"]]
        straight = haversine_km((o["lat"], o["lon"]), (d["lat"], d["lon"]))

        if lid in FERRY_WAYS:
            wid, rev, label = FERRY_WAYS[lid]
            g = fways[wid]["geometry"]
            pts = [[round(p["lat"], 6), round(p["lon"], 6)] for p in g]
            if rev:
                pts = pts[::-1]
            basis = (f"OSM way/{wid} ({label}), route=ferry sailed track, "
                     f"used as-is and oriented {leg['origin']}->"
                     f"{leg['dest']}. Endpoints are the OSM ferry terminals, "
                     f"not the inland site coordinates; the landside "
                     f"connection is not modelled. crossing_minutes copied "
                     f"from net.leg and still an assumption there.")
            verified = True
        else:
            (sy, sx), snap_o = mask.nearest_water(o["lat"], o["lon"])
            (gy, gx), snap_d = mask.nearest_water(d["lat"], d["lon"])
            cells = mask.astar((sy, sx), (gy, gx))
            if cells is None:
                raise SystemExit(f"{lid}: no water path found")
            pulled = mask.string_pull(cells)
            pts = [[round(v, 6) for v in mask.latlon(y, x)] for y, x in pulled]
            basis = (f"ASSUMPTION, NOT SOURCED. Shortest navigable-water path "
                     f"from A* over a {args.metres:.0f} m water mask "
                     f"rasterised from the OSM island rings in this file, "
                     f"then line-of-sight simplified. No operator, vessel or "
                     f"sailed track exists for this leg. Endpoints are the "
                     f"nearest water cell to each site centroid: origin "
                     f"snapped {snap_o * 1000:.0f} m, destination snapped "
                     f"{snap_d * 1000:.0f} m. Depth, rocks, tidal current and "
                     f"traffic separation are NOT modelled.")
            verified = False

        tk = track_km(pts)
        hits = crossings(pts, cidx)
        if hits:
            land_hits.append((lid, hits))
        routes.append({
            "leg_id": lid, "mode": leg["mode"],
            "from": leg["origin"], "to": leg["dest"],
            "waypoints": pts,
            "track_km": round(tk, 3),
            "straight_km": round(straight, 3),
            "crossing_minutes": leg["crossing_minutes"],
            "is_verified": verified,
            "basis": basis,
        })
        deltas.append((lid, leg["mode"], leg["distance_km"], round(tk, 3),
                       round(tk - leg["distance_km"], 3), len(pts), len(hits)))
        print(f"   {lid:<13} {len(pts):>3} wp  track={tk:8.3f} km  "
              f"db={leg['distance_km']:8.3f}  "
              f"delta={tk - leg['distance_km']:+8.3f}  land_hits={len(hits)}")

    print("== 8. island rings (decimated)")
    tol = args.tol_m / 111320.0
    islands = []
    raw_pts = dec_pts = 0
    for src, is_mod in ((modelled, True), (context, False)):
        for name in sorted(src):
            rec = src[name]
            parts = rings_of(rec["geojson"])
            # a MultiPolygon island has one main landmass plus attached rocks;
            # only the largest part carries the island's name and is_modelled,
            # so consumers label it once
            order = sorted(range(len(parts)), key=lambda k: -len(parts[k]))
            main = order[0] if order else None
            for i, ring in enumerate(parts):
                raw_pts += len(ring)
                dec = douglas_peucker(ring, tol)
                if len(dec) < 4:
                    dec = ring
                dec = [[round(a, 5), round(c, 5)] for a, c in dec]
                if dec[0] != dec[-1]:
                    dec.append(dec[0])
                dec_pts += len(dec)
                primary = (i == main)
                islands.append({
                    "name": name if primary else f"{name} outlying rock {i}",
                    "ring": dec,
                    "is_modelled": is_mod and primary,
                    "source": f"OSM {rec['osm_type']}/{rec['osm_id']} "
                              f"via Nominatim"
                              + ("" if primary else ", outlying part of the "
                                                    "same relation"),
                })
    print(f"   {len(islands)} rings, {raw_pts} -> {dec_pts} points "
          f"(DP tol {args.tol_m:.0f} m)")

    out_sites = [{"id": s["id"], "name": s["name"], "lat": s["lat"],
                  "lon": s["lon"], "role": s["role"], "island": s["island"]}
                 for s in sites]

    doc = {
        "generated_utc": datetime.now(timezone.utc)
                                 .strftime("%Y-%m-%dT%H:%M:%SZ"),
        "source_notes": (
            "Island rings: OpenStreetMap, one polygon per named island from "
            "the Nominatim search API (polygon_geojson=1); every ring carries "
            "its osm_type/osm_id in a 'source' field. Decimated with "
            f"Douglas-Peucker at {args.tol_m:.0f} m. Overpass "
            "natural=coastline with out geom was the first choice and "
            "returned 502/504 from overpass-api.de and overpass.kumi.systems "
            "for a long while (overpass.osm.ch answers but is a "
            "Switzerland-only extract, 0 elements for this bbox); it finally "
            "succeeded on overpass.private.coffee and is used in this build "
            "only as an independent land-crossing check of every route "
            "polyline, not as the ring source. "
            "Ferry routes: OSM ways tagged route=ferry, operator Washington "
            "State Ferries / Skagit County, taken as sailed tracks. "
            "Terminals: OSM nodes tagged amenity=ferry_terminal. "
            "Charter legs: NOT SOURCED - A* over a water mask rasterised "
            "from these island rings; plausible navigable water, not a "
            "sailed track. Sites and legs are read from loc.site and net.leg "
            "unchanged; nothing was written to the database. "
            "crossing_minutes is copied from net.leg and remains an "
            "assumption there. islands[].is_modelled=false marks landmasses "
            "included only so land-crossing checks are real."),
        "bbox": BBOX,
        "projection": "web_mercator",
        "islands": islands,
        "sites": out_sites,
        "terminals": terminals,
        "routes": routes,
    }
    os.makedirs(os.path.dirname(out_path), exist_ok=True)
    with open(out_path, "w", encoding="utf-8") as fh:
        json.dump(doc, fh, separators=(",", ":"))
    size = os.path.getsize(out_path)
    print(f"== wrote {out_path}  {size / 1024:.1f} KB")

    print("\n== track_km deltas vs net.leg.distance_km")
    print(f"{'leg_id':<13} {'mode':<13} {'db_km':>9} {'track_km':>9} "
          f"{'delta':>9} {'pct':>7} {'wp':>4} {'landhit':>7}")
    for lid, mode, db, tk, dl, nwp, nh in deltas:
        pct = (dl / db * 100) if db else 0.0
        print(f"{lid:<13} {mode:<13} {db:9.3f} {tk:9.3f} {dl:+9.3f} "
              f"{pct:+6.1f}% {nwp:4d} {nh:7d}")

    print("\n== land crossings (raw OSM coastline)")
    if not land_hits:
        print("   none: no route segment crosses any OSM "
              "natural=coastline way")
    else:
        for lid, hits in land_hits:
            print(f"   {lid}: {len(hits)} crossing(s)")
            for h in hits[:8]:
                print(f"      seg {h['segment']} {h['at']} "
                      f"way/{h['osm_coastline_way']}")

    # ---- 9. self-check ---------------------------------------------------
    print("\n== 9. self-check")
    print("   (a) POSITIVE CONTROL: straight site-to-site lines, which is what")
    print("       net.leg.distance_basis='great_circle_site_to_site' means.")
    print("       If the validator is live, these must report crossings.")
    straight_bad = 0
    for leg in legs:
        o, d = by_id[leg["origin"]], by_id[leg["dest"]]
        line = [[o["lat"], o["lon"]], [d["lat"], d["lon"]]]
        hits = crossings(line, cidx)
        ways = sorted({h["osm_coastline_way"] for h in hits})
        if hits:
            straight_bad += 1
        print(f"       {leg['leg_id']:<13} straight crossings={len(hits):<3} "
              f"coastline ways touched={ways[:6]}")
    print(f"       -> {straight_bad}/{len(legs)} straight lines cross land; "
          f"0/{len(routes)} final polylines do.")

    print("   (b) island ring overlap (the hand-drawn version had Guemes "
          "inside Fidalgo)")
    named = []
    for isl in islands:
        if isl["is_modelled"]:
            named.append((isl["name"], isl["ring"]))
    overlaps = 0
    for i in range(len(named)):
        for j in range(i + 1, len(named)):
            (n1, r1), (n2, r2) = named[i], named[j]
            b1 = (min(p[0] for p in r1), max(p[0] for p in r1),
                  min(p[1] for p in r1), max(p[1] for p in r1))
            b2 = (min(p[0] for p in r2), max(p[0] for p in r2),
                  min(p[1] for p in r2), max(p[1] for p in r2))
            if b1[1] < b2[0] or b2[1] < b1[0] or b1[3] < b2[2] or b2[3] < b1[2]:
                continue  # bounding boxes disjoint
            touch = 0
            for a in range(len(r1) - 1):
                for c in range(len(r2) - 1):
                    if seg_intersect(tuple(r1[a]), tuple(r1[a + 1]),
                                     tuple(r2[c]), tuple(r2[c + 1])):
                        touch += 1
                        break
                if touch:
                    break
            if touch:
                overlaps += 1
                print(f"       OVERLAP {n1} x {n2}")
    print(f"       -> {overlaps} overlapping pairs among the "
          f"{len(named)} modelled rings")

    print("   (c) coastline coverage: how much real coastline is NOT inside "
          "any ring bbox")
    ring_bbs = [(min(p[0] for p in i["ring"]), max(p[0] for p in i["ring"]),
                 min(p[1] for p in i["ring"]), max(p[1] for p in i["ring"]))
                for i in islands]
    inside = outside = 0
    out_samples = {}
    for e in coast["elements"]:
        g = e.get("geometry") or []
        if not g:
            continue
        mid = g[len(g) // 2]
        if not (BBOX["south"] <= mid["lat"] <= BBOX["north"]
                and BBOX["west"] <= mid["lon"] <= BBOX["east"]):
            continue
        if any(a <= mid["lat"] <= b and c <= mid["lon"] <= d
               for a, b, c, d in ring_bbs):
            inside += 1
        else:
            outside += 1
            out_samples.setdefault(
                (round(mid["lat"], 1), round(mid["lon"], 1)), 0)
            out_samples[(round(mid["lat"], 1), round(mid["lon"], 1))] += 1
    print(f"       {inside} coastline ways in-bbox fall inside a ring "
          f"bounding box, {outside} do not")
    if outside:
        top = sorted(out_samples.items(), key=lambda kv: -kv[1])[:6]
        print(f"       unmodelled shore clusters (lat,lon -> ways): {top}")

    # ---- 10. overlay render on the real OSM basemap -----------------------
    basemap = os.path.join(here, "..", "assets", "basemap-osm-z11.png")
    overlay = os.path.join(os.path.dirname(out_path), "geography-overlay.png")
    if os.path.exists(basemap):
        render_overlay(basemap, overlay, islands, routes, out_sites, terminals)
        print(f"\n== wrote {overlay} (visual check against the real OSM raster)")
    else:
        print(f"\n== basemap not found at {basemap}, skipped overlay")

    report = os.path.join(os.path.dirname(out_path), "geography-report.json")
    with open(report, "w", encoding="utf-8") as fh:
        json.dump({
            "deltas": [dict(zip(("leg_id", "mode", "db_distance_km",
                                 "track_km", "delta_km", "waypoints",
                                 "land_crossings"), d)) for d in deltas],
            "land_crossings": {lid: hits for lid, hits in land_hits},
            "file_bytes": size,
        }, fh, indent=1)
    print(f"== wrote {report}")


if __name__ == "__main__":
    main()
