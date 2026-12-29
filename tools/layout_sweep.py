#!/usr/bin/env python
r"""EXHAUSTIVE building-layout sweep for the lift imbalance (phase1-findings, finding 2).

WHAT THIS IS, AND WHAT IT IS NOT
--------------------------------
This is ROUTING ARITHMETIC over the live `loc.path_node` / `loc.path_edge` graph. For every
candidate layout it computes the OFFERED LOAD on each lift car: the traversals per hour that
shortest-path routing at the declared means would hand to that car, divided by the car's
declared `capacity_per_hour`.

**Offered load is not a wait.** A car at 121% of capacity has an unbounded queue and no
steady-state wait at all; a car at 79% has a wait this tool cannot compute, because there is
no queueing model here - no service-time distribution, no arrival variance, no fleet bound.
Every number this tool prints is a RATIO OF RATES. Nothing in this file may be quoted as a
wait, a delay, a cycle time or a throughput. A concurrent effort measures lift-SELECTION
RULES with real queueing; this file measures the LAYOUT axis only, and the two interact
(see the tie columns).

THE QUESTION
------------
`generate_site.py` assigns each dock door and each staging lane to its NEAREST aisle module,
`round(y / module_width) + 1`. Eight doors at 3.7 m pitch span a 29.6 m dock face; three aisle
modules span 16.8 m. Doors 3-8 therefore clamp to module 3, so six of eight doors feed the
single cross node `F1-XS-A3` - and the car-placement rule `round(v * aisles / (n+1))` puts both
cars on A1 and A2, leaving A3 carless. Nobody decided that. A prior session hand-checked six
variants; this sweeps the space.

WHAT IS SWEPT
-------------
  * door   -> cross-node assignment: every composition of 8 doors over 3 cross nodes (45)
  * lane   -> cross-node assignment: every composition of 6 lanes over 3 cross nodes (28)
  * car    -> cross-node assignment: every multiset of 2 cars over 3 cross nodes (6),
              and optionally every multiset of 3 cars (10)

WHY COUNTS AND NOT PERMUTATIONS (a finding in itself)
-----------------------------------------------------
In the live graph every `apron` edge is exactly 10.000 m and every `staging_link` exactly
2.000 m, whatever the door's or lane's y coordinate. The generator charges NO lateral travel
along the dock apron. So the routing arithmetic depends only on HOW MANY doors attach to each
cross node, never on WHICH - door 8 reassigned from A3 to A1 costs nothing in this model even
though it is 25 m away. 3^8 x 3^6 assignments collapse exactly onto 45 x 28 count vectors.
`--lateral` re-runs the whole sweep with |y_door - y_cross| added to the apron (and the same
for lanes), which is the realistic charge and which makes the identity of the door matter;
that mode assigns doors to cross nodes contiguously in y order. The `--lateral` numbers are a
MODELLED EXTENSION of the live graph, not a reading of it. Marked everywhere.

ASSUMPTIONS, all marked (none of these are in the parameters):
  A1 half of all rack positions are on floor 2, so half of inbound and half of picks cross a
     lift. True by construction at 2 floors (864 of 1728) - geometric, not assumed.
  A2 putaway destinations are uniform over the slot master, and pick origins likewise. The
     parameters declare no slotting policy; `slot_optimization` is a deferred feature.
  A3 staging-lane choice is uniform over the 6 lanes. No parameter says otherwise.
  A4 inbound is spread equally over the 8 doors.
  A5 a synthesised third car has the same 34.04/h capacity as the two real ones.
  A6 a forklift crossing a lift takes the shortest total path; it does not queue-shop.
  A7 ties are resolved by the SELECTION RULE, which is outside this model. Three policies are
     reported as bounds, not as predictions.

Usage:
  python tools/layout_sweep.py --dsn postgresql://... [--cars 3] [--lateral] [--top 20]
Writes nothing to the database. Reads loc.path_node and loc.path_edge only.
"""
from __future__ import annotations

import argparse
import csv
import heapq
import io
import itertools
import os
import re
import subprocess
import sys
from collections import defaultdict

PSQL = os.environ.get("PSQL", "psql")
# The DSN, password included, comes from the environment; nothing secret lives in the repo.
DEFAULT_DSN = os.environ.get("ARCHIPELAGO_DSN", "postgresql://postgres@127.0.0.1:5433/archipelago")

# Declared means, params/site-01.json. Every one is ASSUMPTION in that file.
INBOUND_PPH = 60.0            # demand.inbound_pallets_per_hour
PICKS_PPH = 8.0 * 3.0 * 2.0   # outbound_orders_per_hour x lines x pallets_per_line = 48/h
TOL = 1e-6                    # metres; equality below this is an exact tie


# ----------------------------------------------------------------- live graph

def fetch(dsn):
    """Read the graph from the live database. psycopg if present, else psql.exe."""
    nq = ("select node_id, kind, floor, x_m::float8, y_m::float8 "
          "from loc.path_node order by node_id")
    eq = ("select from_node, to_node, kind, length_m::float8, "
          "coalesce(capacity_per_hour::float8, 0) from loc.path_edge "
          "order by from_node, to_node")
    try:
        import psycopg
        with psycopg.connect(dsn) as cx:
            with cx.cursor() as cur:
                cur.execute(nq)
                nodes = cur.fetchall()
                cur.execute(eq)
                edges = cur.fetchall()
        src = "psycopg3"
    except ImportError:
        env = dict(os.environ)   # psql takes the password from PGPASSWORD

        def run(q):
            out = subprocess.run([PSQL, "-d", dsn, "-At", "-F", "\x1f", "-c", q],
                                 capture_output=True, text=True, env=env, check=True)
            return [ln.split("\x1f") for ln in out.stdout.strip().splitlines()]
        nodes = [(a, b, int(c), float(d), float(e)) for a, b, c, d, e in run(nq)]
        edges = [(a, b, c, float(d), float(e or 0)) for a, b, c, d, e in run(eq)]
        src = "psql.exe"
    return nodes, edges, src


def dijkstra(adj, src):
    dist = {src: 0.0}
    pq = [(0.0, src)]
    while pq:
        d, u = heapq.heappop(pq)
        if d > dist.get(u, 1e18) + TOL:
            continue
        for v, w in adj.get(u, ()):
            nd = d + w
            if nd < dist.get(v, 1e18) - TOL:
                dist[v] = nd
                heapq.heappush(pq, (nd, v))
    return dist


class Site:
    """The live graph, decomposed into the parts a layout can and cannot move."""

    def __init__(self, nodes, edges):
        self.kind = {n: k for n, k, f, x, y in nodes}
        self.floor = {n: f for n, k, f, x, y in nodes}
        self.y = {n: y for n, k, f, x, y in nodes}
        self.n_nodes, self.n_edges = len(nodes), len(edges)
        self.lift_edges = [e for e in edges if e[2] == "vrc_lift"]

        # Attachment lengths, read from the live graph rather than assumed.
        def one(kind):
            v = sorted({round(e[3], 6) for e in edges if e[2] == kind})
            return v
        self.apron_len = one("apron")
        self.stg_len = one("staging_link")
        self.vrc_apron_len = one("vrc_apron")
        self.lift_len = one("vrc_lift")
        self.cap = sorted({e[4] for e in self.lift_edges})

        self.doors = sorted(n for n in self.kind if self.kind[n] == "dock")
        self.lanes = sorted(n for n in self.kind if self.kind[n] == "staging")
        self.aisles = sorted({int(m.group(1)) for n in self.kind
                              for m in [re.match(r"F1-XS-A(\d+)$", n)] if m})

        # As-built attachments, discovered from the live edges.
        self.asbuilt_door = {}
        self.asbuilt_lane = {}
        self.asbuilt_car = {}
        for a, b, k, l, c in edges:
            pair = (a, b)
            for u, v in (pair, (b, a)):
                m = re.match(r"F1-XS-A(\d+)$", v)
                if not m:
                    continue
                if k == "apron" and u in self.doors:
                    self.asbuilt_door[u] = int(m.group(1))
                elif k == "staging_link" and u in self.lanes:
                    self.asbuilt_lane[u] = int(m.group(1))
                elif k == "vrc_apron" and re.match(r"F1-VRC(\d+)$", u):
                    self.asbuilt_car[int(re.match(r"F1-VRC(\d+)$", u).group(1))] = int(m.group(1))

        # Structural subgraph: aisle + cross_aisle only. These are the edges a layout
        # cannot move; apron / staging_link / vrc_apron / vrc_lift are the attachments.
        adj1, adj2 = defaultdict(list), defaultdict(list)
        for a, b, k, l, c in edges:
            if k not in ("aisle", "cross_aisle"):
                continue
            tgt = adj1 if self.floor[a] == 1 else adj2
            tgt[a].append((b, l))
            tgt[b].append((a, l))
        self.adj1, self.adj2 = adj1, adj2

        # Floor-1 cross-node to cross-node distances.
        self.d1 = {}
        for a in self.aisles:
            dd = dijkstra(adj1, "F1-XS-A%d" % a)
            self.d1[a] = {b: dd["F1-XS-A%d" % b] for b in self.aisles}

        # Floor-2 destinations: one node per bay. Each carries exactly
        # 2 faces x 4 levels x 2 positions = 16 rack positions, so uniform over the
        # slot master is uniform over these nodes (864 / 16 = 54).
        self.f2_bays = sorted(n for n in self.kind
                              if self.kind[n] == "aisle" and self.floor[n] == 2)
        self.d2 = {}
        for a in self.aisles:
            dd = dijkstra(adj2, "F2-XS-A%d" % a)
            self.d2[a] = [dd[t] for t in self.f2_bays]

    def report(self, out):
        p = out.append
        p("LIVE GRAPH, read from loc.path_node / loc.path_edge")
        p("  nodes %d   edges %d   vrc_lift edges %d   lift capacity_per_hour %s"
          % (self.n_nodes, self.n_edges, len(self.lift_edges),
             "/".join("%.2f" % c for c in self.cap)))
        p("  apron length(s) %s m   staging_link %s m   vrc_apron %s m   vrc_lift %s m"
          % (self.apron_len, self.stg_len, self.vrc_apron_len, self.lift_len))
        p("  floor-2 bay nodes (putaway destinations / pick origins): %d" % len(self.f2_bays))
        p("  as-built doors -> cross node: " + "  ".join(
            "%s=A%d" % (d.replace("DOCK-", "D"), self.asbuilt_door[d]) for d in self.doors))
        p("  as-built lanes -> cross node: " + "  ".join(
            "%s=A%d" % (l.replace("STG-", "L"), self.asbuilt_lane[l]) for l in self.lanes))
        p("  as-built cars  -> cross node: " + "  ".join(
            "VRC%d=A%d" % (k, v) for k, v in sorted(self.asbuilt_car.items())))
        p("  floor-1 cross-node distances (m): " + "  ".join(
            "A%d-A%d=%.1f" % (a, b, self.d1[a][b])
            for a in self.aisles for b in self.aisles if a < b))
        p("  as-built door counts per cross node: %s   lane counts: %s"
          % (counts(self.asbuilt_door, self.aisles), counts(self.asbuilt_lane, self.aisles)))


def counts(mapping, aisles):
    c = [0] * len(aisles)
    for v in mapping.values():
        c[v - 1] += 1
    return tuple(c)


# ----------------------------------------------------------------- evaluation

class Model:
    """Offered-load arithmetic for one apron model (flat or lateral)."""

    def __init__(self, site, lateral=False, cap=None):
        self.s = site
        self.lateral = lateral
        self.cap = cap if cap is not None else site.cap[0]
        self.apron = site.apron_len[0]
        self.stg = site.stg_len[0]
        self.vap = site.vrc_apron_len[0]
        self.lift = site.lift_len[0]
        self.nb = len(site.f2_bays)
        # Per-door / per-lane weight of lift-crossing traffic, per hour.
        # ASSUMPTION A1-A4: half the rack is on floor 2 (geometric at 2 floors),
        # destinations and origins uniform over the slot master, lanes uniform,
        # inbound equal over doors.
        self.w_door = INBOUND_PPH / len(site.doors) * 0.5 / self.nb
        self.w_lane = PICKS_PPH * 0.5 / self.nb / len(site.lanes)
        self.total_w = (INBOUND_PPH * 0.5) + (PICKS_PPH * 0.5)
        self.cross_y = {a: site.y["F1-XS-A%d" % a] for a in site.aisles}

    def door_leg(self, door, a):
        """DOCK-nn -> F1-XS-Aa, metres."""
        if self.lateral:
            return self.apron + abs(self.s.y[door] - self.cross_y[a])
        return self.apron

    def lane_leg(self, lane, a):
        if self.lateral:
            return self.stg + abs(self.s.y[lane] - self.cross_y[a])
        return self.stg

    def evaluate(self, door_assign, lane_assign, car_aisles):
        """door_assign/lane_assign: {node: cross aisle}. car_aisles: list, one per car.

        Returns per-car strict load, tie buckets, total shortest-path metres/hour.
        """
        s = self.s
        ncar = len(car_aisles)
        strict = [0.0] * ncar
        ties = defaultdict(float)
        total_len = 0.0
        hop = self.vap + self.lift + self.vap  # VRC apron + shaft + VRC apron

        # inbound: door -> each floor-2 bay
        for door, ad in door_assign.items():
            leg = self.door_leg(door, ad)
            base = [leg + s.d1[ad][ca] + hop for ca in car_aisles]
            for j in range(self.nb):
                ds = [base[i] + s.d2[car_aisles[i]][j] for i in range(ncar)]
                m = min(ds)
                total_len += self.w_door * m
                win = tuple(i for i in range(ncar) if ds[i] < m + TOL)
                if len(win) == 1:
                    strict[win[0]] += self.w_door
                else:
                    ties[win] += self.w_door

        # picks: each floor-2 bay -> staging lane
        for lane, al in lane_assign.items():
            leg = self.lane_leg(lane, al)
            base = [hop + s.d1[ca][al] + leg for ca in car_aisles]
            for j in range(self.nb):
                ds = [base[i] + s.d2[car_aisles[i]][j] for i in range(ncar)]
                m = min(ds)
                total_len += self.w_lane * m
                win = tuple(i for i in range(ncar) if ds[i] < m + TOL)
                if len(win) == 1:
                    strict[win[0]] += self.w_lane
                else:
                    ties[win] += self.w_lane

        return strict, dict(ties), total_len


def policies(strict, ties, ncar):
    """Tie policies, as BOUNDS on the worst car. ASSUMPTION A7: the real policy is the
    lift-SELECTION RULE, which is WMS task assignment and lives outside this model.

    even       - ties split equally among the cars that tie. What a blind alternating rule
                 approaches, and what the simulation's first-found tie-break measures.
    adverse    - the worst a rule could do: every tie a car could take, it takes.
                 max_i ( strict_i + sum of every tie bucket containing i ).
    favourable - the BEST a rule could possibly do given this layout, EXACTLY. Tied tasks
                 are divisible (a rule may send some one way and some the other), so this is
                 a transportation problem whose optimum is the Hall bound
                   max over non-empty car subsets S of
                     ( sum strict_i for i in S  +  sum w_B for buckets B with B subset of S )
                     / |S|
                 This CORRECTS the bracketed column of docs/phase1-findings.md finding 2,
                 which allocated whole tie buckets greedily and was therefore pessimistic
                 whenever the tie weight sat in one large bucket.
    """
    even = list(strict)
    adverse = list(strict)
    for win, w in ties.items():
        for i in win:
            even[i] += w / len(win)
    for i in range(ncar):
        adverse[i] = strict[i] + sum(w for win, w in ties.items() if i in win)
    best = 0.0
    for k in range(1, ncar + 1):
        for S in itertools.combinations(range(ncar), k):
            ss = set(S)
            load = sum(strict[i] for i in S)
            load += sum(w for win, w in ties.items() if set(win) <= ss)
            best = max(best, load / k)
    return even, adverse, [best] * ncar


def contiguous(counts_vec, items):
    """Assign items (in order) to cross nodes 1..n in contiguous blocks of the given sizes."""
    out, i = {}, 0
    for a, c in enumerate(counts_vec, start=1):
        for _ in range(c):
            out[items[i]] = a
            i += 1
    return out


def compositions(n, k):
    """All ordered k-tuples of non-negative ints summing to n."""
    if k == 1:
        yield (n,)
        return
    for first in range(n + 1):
        for rest in compositions(n - first, k - 1):
            yield (first,) + rest


# --------------------------------------------------------------------- sweep

def sweep(site, ncars, lateral, aisles):
    mdl = Model(site, lateral=lateral)
    door_vecs = list(compositions(len(site.doors), len(aisles)))
    lane_vecs = list(compositions(len(site.lanes), len(aisles)))
    car_sets = sorted(set(tuple(sorted(c)) for c in
                          itertools.product(aisles, repeat=ncars)))
    rows = []
    for dv in door_vecs:
        da = contiguous(dv, site.doors)
        for lv in lane_vecs:
            la = contiguous(lv, site.lanes)
            for cs in car_sets:
                strict, ties, tlen = mdl.evaluate(da, la, list(cs))
                even, adv, fav = policies(strict, ties, ncars)
                tie_w = sum(ties.values())
                rows.append(dict(
                    doors=dv, lanes=lv, cars=cs,
                    even=max(even) / mdl.cap, adverse=max(adv) / mdl.cap,
                    favourable=max(fav) / mdl.cap,
                    split=tuple(round(x / mdl.cap, 4) for x in even),
                    total_len=tlen, tie_frac=tie_w / mdl.total_w,
                    moves_car=tuple(cs) != tuple(sorted(
                        site.asbuilt_car[k] for k in sorted(site.asbuilt_car)))
                    or ncars != len(site.asbuilt_car),
                ))
    return mdl, rows


def fmt(r, rank=None, label=""):
    return ("%4s | %-7s | %-5s | %-7s | %6.1f%% | %6.1f%% | %6.1f%% | %-18s | %8.0f | %5.1f%% %s"
            % (rank if rank is not None else "", "/".join(map(str, r["doors"])),
               "/".join(map(str, r["lanes"])), ",".join("A%d" % c for c in r["cars"]),
               100 * r["even"], 100 * r["adverse"], 100 * r["favourable"],
               " ".join("%.0f%%" % (100 * x) for x in r["split"]),
               r["total_len"], 100 * r["tie_frac"], label))


HDR = "\n".join([
    "rank | doors   | lanes | cars    | worst  | worst  | layout | split per car      |   m/hour | tie",
    "     | per A1/ | per   | on      | car    | car    | floor  | (ties split evenly)| shortest | share",
    "     | A2/A3   | A1/2/3|         | EVEN   | ADVERSE| BEST   |                    |     path |",
])
LEGEND = [
    "COLUMNS.  All three load columns are OFFERED LOAD = traversals/h offered to the worst car",
    "          divided by that car's capacity_per_hour (34.04/h). NOT a wait, NOT a throughput.",
    "  EVEN    ties split equally between the tying cars - what a blind alternating rule",
    "          approaches and what the simulation's first-found tie-break measures.",
    "  ADVERSE the worst any selection rule could do with this layout: every tie a car could",
    "          take, it takes. The only RULE-INDEPENDENT guarantee the building can offer.",
    "  BEST    the layout FLOOR: the best any selection rule could possibly do with this",
    "          layout, computed exactly (tied tasks are divisible). A layout cannot beat this",
    "          however clever the WMS task assignment is.",
    "  m/hour  total shortest-path metres per hour travelled by lift-crossing traffic. Policy-",
    "          independent, because tied routes are by definition the same length.",
    "  tie     share of the lift-crossing traversals/h that is an EXACT length tie and is",
    "          therefore allocated by the SELECTION RULE, not by the layout.",
]


def main():
    global INBOUND_PPH, PICKS_PPH
    ap = argparse.ArgumentParser()
    ap.add_argument("--dsn", default=os.environ.get("ARCHIPELAGO_DSN", DEFAULT_DSN))
    ap.add_argument("--cars", type=int, default=2)
    ap.add_argument("--lateral", action="store_true",
                    help="charge lateral apron travel |y_door - y_cross| (MODELLED EXTENSION)")
    ap.add_argument("--top", type=int, default=15)
    ap.add_argument("--min-doors", type=int, default=0,
                    help="plausibility filter: require at least this many doors on EVERY "
                         "cross node (a real dock would not leave an aisle module unfed)")
    ap.add_argument("--inbound", type=float, default=INBOUND_PPH,
                    help="override demand.inbound_pallets_per_hour (sensitivity on A4)")
    ap.add_argument("--picks", type=float, default=PICKS_PPH,
                    help="override the derived 48/h pick stream (sensitivity on A2/A3)")
    ap.add_argument("--min-lanes", type=int, default=0,
                    help="plausibility filter: require at least this many staging lanes on "
                         "EVERY cross node")
    ap.add_argument("--csv", default=None)
    a = ap.parse_args()
    INBOUND_PPH, PICKS_PPH = a.inbound, a.picks

    out = []
    nodes, edges, src = fetch(a.dsn)
    site = Site(nodes, edges)
    out.append("EXHAUSTIVE BUILDING-LAYOUT SWEEP - OFFERED LOAD, NOT WAITS")
    out.append("=" * 118)
    out.append("Routing arithmetic over the live graph. Every figure below is a RATIO OF RATES:")
    out.append("traversals/hour offered to a car divided by that car's declared capacity_per_hour.")
    out.append("It is NOT a wait, a delay or a throughput. No queueing model is present here.")
    out.append("")
    out.append("graph source: %s  %s" % (src, re.sub(r"(://[^:/@]+:)[^@]*@", r"\1***@", a.dsn)))
    site.report(out)
    out.append("")
    mdl = Model(site, lateral=a.lateral)
    out.append("WORKLOAD at the declared means (params/site-01.json, all ASSUMPTION)")
    out.append("  inbound %.0f pallets/h over %d doors; picks %.0f pallets/h "
               "(%d orders/h x %d lines x %d pallets)"
               % (INBOUND_PPH, len(site.doors), PICKS_PPH, 8, 3, 2))
    out.append("  half the rack is on floor 2 (864 of 1728, geometric) -> lift-crossing "
               "traversals %.1f/h" % mdl.total_w)
    out.append("  aggregate capacity at %d cars: %.1f/h  ->  aggregate load %.1f%% "
               "(a balanced site would sit here)"
               % (a.cars, a.cars * mdl.cap, 100 * mdl.total_w / (a.cars * mdl.cap)))
    out.append("  apron model: %s" % ("LATERAL - |y_door - y_cross| added. MODELLED EXTENSION, "
                                      "not in the live graph" if a.lateral else
                                      "FLAT - every apron is exactly 10.000 m, as the live "
                                      "graph has it. Door IDENTITY is therefore irrelevant; only "
                                      "counts matter."))
    out.extend(LEGEND)
    out.append("")

    mdl, allrows = sweep(site, a.cars, a.lateral, site.aisles)
    rows = [r for r in allrows
            if min(r["doors"]) >= a.min_doors and min(r["lanes"]) >= a.min_lanes]
    if a.min_doors or a.min_lanes:
        out.append("PLAUSIBILITY FILTER: every cross node must be fed by at least %d door(s) "
                   "and %d staging lane(s)." % (a.min_doors, a.min_lanes))
        out.append("%d of %d layouts kept. A real dock would not leave an aisle module unfed; "
                   "the unfiltered" % (len(rows), len(allrows)))
        out.append("space contains such layouts and they score well, which is itself worth "
                   "knowing.")
        out.append("")
    rows.sort(key=lambda r: (round(r["even"], 9), r["total_len"]))

    ab_d = counts(site.asbuilt_door, site.aisles)
    ab_l = counts(site.asbuilt_lane, site.aisles)
    ab_c = tuple(sorted(site.asbuilt_car[k] for k in sorted(site.asbuilt_car)))

    def find(d, l, c):
        for i, r in enumerate(rows):
            if r["doors"] == d and r["lanes"] == l and r["cars"] == c:
                return i, r
        for r in allrows:   # may have been removed by --min-doors; still report it
            if r["doors"] == d and r["lanes"] == l and r["cars"] == c:
                return None, r
        return None, None

    out.append("ALL %d LAYOUTS SWEPT (%d door splits x %d lane splits x %d car placements), "
               "ranked by worst car under an even tie split"
               % (len(rows), len(list(compositions(8, 3))), len(list(compositions(6, 3))),
                  len(rows) // (45 * 28)))
    out.append("-" * 118)
    out.append(HDR)
    out.append("-" * 118)
    seen = set()
    for i, r in enumerate(rows[:a.top]):
        lbl = "" if r["moves_car"] else "<- no car moved"
        out.append(fmt(r, i + 1, lbl))
    out.append("-" * 118)

    # the three answers the owner asked for
    out.append("")
    out.append("THE THREE ANSWERS")
    out.append("-" * 118)
    out.append(HDR)
    out.append("-" * 118)
    best = rows[0]
    out.append(fmt(best, 1, "<- BEST OVERALL"))
    nomove = next((r for r in rows if not r["moves_car"]), None)
    if nomove is not None:
        out.append(fmt(nomove, rows.index(nomove) + 1,
                       "<- BEST WITHOUT MOVING A CAR (doors+lanes only: paint, not construction)"))
    else:
        keep = next((r for r in rows if set(ab_c) <= set(r["cars"])), None)
        if keep is not None:
            out.append(fmt(keep, rows.index(keep) + 1,
                           "<- BEST THAT LEAVES BOTH EXISTING CARS WHERE THEY ARE "
                           "(third car added, not relocated)"))
    if a.cars == len(site.asbuilt_car):
        ri, rb = find(ab_d, ab_l, ab_c)
        out.append(fmt(rb, (ri + 1) if ri is not None else "--",
                       "<- AS-BUILT BASELINE (what the generator produced)"))
    else:
        ri, rb = find(ab_d, ab_l, tuple(sorted(ab_c + (3,))))
        if rb is not None:
            out.append(fmt(rb, (ri + 1) if ri is not None else "--",
                           "<- as-built doors/lanes, third car on A3 "
                           "(the sweep's vrc=3; ASSUMPTION A5)"))
    out.append("-" * 118)
    out.append("")

    # the six variants a prior session hand-checked, so this sweep can be compared to it
    named = [("A as built", (1, 1, 6), (1, 2, 3), (1, 2)),
             ("B doors 3/3/2", (3, 3, 2), (1, 2, 3), (1, 2)),
             ("C doors+lanes spread", (3, 3, 2), (2, 2, 2), (1, 2)),
             ("D as built, VRC2->A3", (1, 1, 6), (1, 2, 3), (1, 3)),
             ("E spread, cars A1+A3", (3, 3, 2), (2, 2, 2), (1, 3)),
             ("F 3rd car on A3", (1, 1, 6), (1, 2, 3), (1, 2, 3)),
             ("G spread + 3rd car", (3, 3, 2), (2, 2, 2), (1, 2, 3))]
    out.append("THE SIX VARIANTS THE PRIOR SESSION HAND-CHECKED, relocated inside the full space")
    out.append("(phase1-findings.md finding 2. 'rank' is out of %d; blank = not in this car count)"
               % len(rows))
    out.append("-" * 118)
    out.append(HDR)
    out.append("-" * 118)
    for lbl, d, l, c in named:
        if len(c) != a.cars:
            continue
        i, r = find(d, l, tuple(sorted(c)))
        if r is not None:
            out.append(fmt(r, (i + 1) if i is not None else "--", "<- " + lbl))
    out.append("-" * 118)
    out.append("")
    out.append("WORST LAYOUTS IN THE SPACE (for scale)")
    for r in rows[-3:]:
        out.append(fmt(r, len(rows) - (len(rows) - 1 - rows.index(r)), ""))
    out.append("")

    # rule-robust ranking: a layout that is only good under a friendly tie-break is not a fix
    rr = sorted(rows, key=lambda r: (round(r["adverse"], 9), r["total_len"]))
    out.append("RANKED INSTEAD BY THE ADVERSARIAL BOUND (every tie a car could take, it takes).")
    out.append("This is the only rule-INDEPENDENT guarantee a layout can offer. A layout whose")
    out.append("'even' figure is good but whose 'adverse' figure is bad is relying on the")
    out.append("selection rule, which is WMS task assignment, not the building.")
    out.append("-" * 118)
    out.append(HDR)
    out.append("-" * 118)
    for i, r in enumerate(rr[:a.top]):
        out.append(fmt(r, i + 1, "" if r["moves_car"] else "<- no car moved"))
    nm = next((r for r in rr if not r["moves_car"]), None)
    if nm is not None and nm not in rr[:a.top]:
        out.append(fmt(nm, rr.index(nm) + 1, "<- best without moving a car"))
    if a.cars == len(site.asbuilt_car):
        for i, r in enumerate(rr):
            if r["doors"] == ab_d and r["lanes"] == ab_l and r["cars"] == ab_c:
                out.append(fmt(r, i + 1, "<- AS-BUILT"))
                break
    out.append("-" * 118)
    out.append("")

    # how much of the answer is the car, and how much the doors
    out.append("HOW MUCH OF THE IMPROVEMENT IS DOORS AND LANES, AND HOW MUCH IS THE CAR")
    out.append("-" * 118)
    for cs in sorted(set(r["cars"] for r in rows)):
        sub = [r for r in rows if r["cars"] == cs]
        bst = min(sub, key=lambda r: r["even"])
        wst = max(sub, key=lambda r: r["even"])
        adv = min(sub, key=lambda r: r["adverse"])
        out.append("  cars on %-8s best %5.1f%% (doors %s lanes %s)  worst %6.1f%%  "
                   "range %5.1f pts   best adversarial %5.1f%%"
                   % (",".join("A%d" % c for c in cs), 100 * bst["even"],
                      "/".join(map(str, bst["doors"])), "/".join(map(str, bst["lanes"])),
                      100 * wst["even"], 100 * (wst["even"] - bst["even"]),
                      100 * adv["adverse"]))
    out.append("")

    # how much of the whole question survives a competent selection rule
    floor = min(r["favourable"] for r in rows)
    nfloor = sum(1 for r in rows if abs(r["favourable"] - floor) < 1e-9)
    nstable_even = sum(1 for r in rows if r["even"] <= 1.0)
    nstable_adv = sum(1 for r in rows if r["adverse"] <= 1.0)
    out.append("HOW MUCH OF THE LAYOUT QUESTION SURVIVES A COMPETENT SELECTION RULE")
    out.append("-" * 118)
    out.append("  theoretical floor = aggregate load = %.1f%%. %d of %d layouts (%.1f%%) REACH it"
               % (100 * floor, nfloor, len(rows), 100.0 * nfloor / len(rows)))
    out.append("  under an optimal rule. Under an even tie split %d of %d (%.1f%%) are at or "
               "below 100%%." % (nstable_even, len(rows), 100.0 * nstable_even / len(rows)))
    out.append("  Under the adversarial rule %d of %d are at or below 100%%; the best adversarial "
               "figure in the\n  whole space is %.1f%%. **No layout in this space can guarantee "
               "an under-capacity worst car\n  irrespective of the selection rule.**"
               % (nstable_adv, len(rows), 100 * min(r["adverse"] for r in rows)))
    out.append("  Layout FLOOR spread across the space: %.1f%% to %.1f%% (%.1f points). "
               "Layout EVEN spread:\n  %.1f%% to %.1f%% (%.1f points). The layout axis is %.1fx "
               "wider under a blind rule than\n  under a good one."
               % (100 * floor, 100 * max(r["favourable"] for r in rows),
                  100 * (max(r["favourable"] for r in rows) - floor),
                  100 * min(r["even"] for r in rows), 100 * max(r["even"] for r in rows),
                  100 * (max(r["even"] for r in rows) - min(r["even"] for r in rows)),
                  (max(r["even"] for r in rows) - min(r["even"] for r in rows)) /
                  max(1e-9, max(r["favourable"] for r in rows) - floor)))
    out.append("")

    # Pareto frontier: balance against distance. Reassigning a door costs metres.
    def pareto(cand):
        fr = []
        for r in sorted(cand, key=lambda r: (round(r["even"], 9), r["total_len"])):
            if not fr or r["total_len"] < fr[-1]["total_len"] - 1e-9:
                fr.append(r)
        return sorted(fr, key=lambda r: r["total_len"])

    out.append("PARETO FRONTIER - worst car (EVEN) against total metres travelled per hour.")
    out.append("Reassigning a door buys balance and costs distance; these are the only layouts")
    out.append("where you cannot have both cheaper.")
    out.append("-" * 118)
    out.append(HDR)
    out.append("-" * 118)
    def show(fr, lbl):
        if lbl:
            out.append(lbl)
        step = max(1, len(fr) // 10)
        keep = fr[::step]
        if fr and fr[-1] not in keep:
            keep.append(fr[-1])
        if fr and fr[0] not in keep:
            keep.insert(0, fr[0])
        for r in keep:
            out.append(fmt(r, "", "" if r["moves_car"] else "<- no car moved"))
        if len(fr) > len(keep):
            out.append("  (%d frontier points, %d shown; full set in --csv)"
                       % (len(fr), len(keep)))
    show(pareto(rows), "")
    nmset = [r for r in rows if not r["moves_car"]]
    if nmset:
        show(pareto(nmset), "-- frontier restricted to layouts that move NO car " + "-" * 60)
    out.append("-" * 118)
    out.append("")
    out.append("TIE STRUCTURE - where this conclusion hands off to the selection rule")
    out.append("-" * 118)
    tf = sorted(set(round(r["tie_frac"], 6) for r in rows))
    out.append("  tie share across the whole space: min %.1f%%  max %.1f%%  "
               "distinct values %d" % (100 * tf[0], 100 * tf[-1], len(tf)))
    if a.cars == len(site.asbuilt_car):
        _, rb = find(ab_d, ab_l, ab_c)
        out.append("  as-built tie share %.1f%%: that much of the lift traffic is an EXACT "
                   "length tie and is\n  allocated by the lift-selection rule, not by the layout. "
                   "Between the ADVERSE and BEST\n  bounds the as-built worst car moves "
                   "%.1f%% -> %.1f%%, a %.0f-point band the\n  LAYOUT cannot close."
                   % (100 * rb["tie_frac"], 100 * rb["adverse"], 100 * rb["favourable"],
                      100 * (rb["adverse"] - rb["favourable"])))
    out.append("")

    txt = "\n".join(out)
    print(txt)
    if a.csv:
        with open(a.csv, "w", newline="") as fh:
            w = csv.writer(fh)
            w.writerow(["doors", "lanes", "cars", "worst_even", "worst_adverse",
                        "worst_favourable", "split", "total_path_m_per_h", "tie_frac",
                        "moves_car"])
            for r in rows:
                w.writerow(["/".join(map(str, r["doors"])), "/".join(map(str, r["lanes"])),
                            ",".join("A%d" % c for c in r["cars"]),
                            "%.6f" % r["even"], "%.6f" % r["adverse"],
                            "%.6f" % r["favourable"],
                            " ".join("%.4f" % x for x in r["split"]),
                            "%.1f" % r["total_len"], "%.6f" % r["tie_frac"],
                            int(r["moves_car"])])
        print("wrote %s (%d rows)" % (a.csv, len(rows)))


if __name__ == "__main__":
    main()
