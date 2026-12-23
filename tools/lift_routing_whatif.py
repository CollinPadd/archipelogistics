r"""Per-car offered lift load under alternative door, lane and car attachments.

Step E, 2026-12-23. Routing arithmetic over loc.path_edge, NOT a queueing simulation: for each
lift-crossing origin/destination pair it finds the shortest path with every other car's lift edge
removed, so a pair is a strict win for one car or an exact tie. Weights are the DECLARED means.
The "ties all to the lighter car" row is greedy on strict load, not an optimum; the "split evenly"
row is what the simulation's first-found tie-break measures. See docs/phase1-findings.md, finding 2.

Usage: dump the graph first (psql wants Windows paths for \copy), then:
  python tools/lift_routing_whatif.py <dir containing nodes.csv and edges.csv>
  nodes.csv: node_id,floor   edges.csv: from_node,to_node,kind,length_m
"""
import csv, heapq, sys
from collections import defaultdict
S = sys.argv[1]
with open(S+'/nodes.csv') as fh:
    nodes = {r['node_id']: int(r['floor']) for r in csv.DictReader(fh)}
with open(S+'/edges.csv') as fh:
    base = [(r['from_node'], r['to_node'], r['kind'], float(r['length_m'])) for r in csv.DictReader(fh)]
CAP = 34.04  # traversals/h per car, loc.path_edge.capacity_per_hour

def dijkstra(edges, src):
    adj = defaultdict(list)
    for a,b,k,l in edges:
        adj[a].append((b,l)); adj[b].append((a,l))
    dist = {src: 0.0}; pq = [(0.0, src)]
    while pq:
        d,u = heapq.heappop(pq)
        if d > dist.get(u, 1e18): continue
        for v,l in adj[u]:
            nd = d+l
            if nd < dist.get(v, 1e18) - 1e-9:
                dist[v] = nd; heapq.heappush(pq, (nd, v))
    return dist

def cars_in(edges):
    return sorted({a[-1] for a,b,k,l in edges if k=='vrc_lift'})

def analyse(label, edges, inbound=60.0, picks=48.0, doors=8, lanes=6, note=''):
    cars = cars_in(edges)
    # shortest path via each car alone: drop the other cars' lift edges
    via = {}
    for c in cars:
        e = [x for x in edges if not (x[2]=='vrc_lift' and x[0][-1] != c)]
        via[c] = {}
        for d in range(1, doors+1):
            via[c]['DOCK-%02d'%d] = dijkstra(e, 'DOCK-%02d'%d)
        for k in (1,2,3):
            via[c]['F2-XS-A%d'%k] = dijkstra(e, 'F2-XS-A%d'%k)
    # workload at declared means: traversals/h that MUST cross a lift
    od = []  # (src, dst, weight)
    for d in range(1, doors+1):
        for k in (1,2,3):
            od.append(('DOCK-%02d'%d, 'F2-XS-A%d'%k, inbound/doors*0.5/3))   # half of rack is floor 2, aisles uniform
    for k in (1,2,3):
        for j in range(1, lanes+1):
            od.append(('F2-XS-A%d'%k, 'STG-%02d'%j, picks*0.5/3/lanes))     # half of picks originate on floor 2
    strict = {c: 0.0 for c in cars}; ties = defaultdict(float); total = 0.0
    for s,t,w in od:
        total += w
        ds = {c: via[c][s][t] for c in cars}
        m = min(ds.values()); winners = tuple(sorted(c for c in cars if ds[c] < m + 1e-6))
        if len(winners)==1: strict[winners[0]] += w
        else: ties[winners] += w
    tie_total = sum(ties.values())
    # three tie policies
    worst = dict(strict); best = dict(strict); half = dict(strict)
    for ws, w in ties.items():
        hv = max(ws, key=lambda c: strict[c]); lv = min(ws, key=lambda c: strict[c])
        worst[hv] += w; best[lv] += w
        for c in ws: half[c] += w/len(ws)
    print(f"\n{label}{note}")
    print(f"  cars {cars}  lift-crossing traversals {total:.1f}/h  (aggregate capacity {CAP*len(cars):.1f}/h = {total/(CAP*len(cars)):.1%})")
    print(f"  strictly shorter via one car: " + ", ".join(f"{c}: {strict[c]:.1f}/h" for c in cars) + f"   exact ties: {tie_total:.1f}/h ({tie_total/total:.0%})")
    for name, pol in (("ties all to the already-heavier car", worst), ("ties split evenly (what alternation does)", half), ("ties all to the lighter car", best)):
        wc = max(pol, key=pol.get)
        print(f"  {name:44s} -> worst car {wc} at {pol[wc]/CAP:6.1%}   " + "  ".join(f"{c}={pol[c]/CAP:.0%}" for c in cars))

def reattach_doors(edges, rule):
    out = []
    for a,b,k,l in edges:
        if k=='apron' and a.startswith('DOCK-'):
            n = int(a[5:]); out.append((a, 'F1-XS-A%d'%rule(n), k, l))
        else: out.append((a,b,k,l))
    return out
def reattach_lanes(edges, rule):
    out = []
    for a,b,k,l in edges:
        if k=='staging_link' and a.startswith('STG-'):
            n = int(a[4:]); out.append((a, 'F1-XS-A%d'%rule(n), k, l))
        else: out.append((a,b,k,l))
    return out
def move_car(edges, car, aisle):
    out = []
    for a,b,k,l in edges:
        if k=='vrc_apron' and a.endswith('VRC'+car):
            out.append((a, a[:2]+'-XS-A%d'%aisle, k, l))
        else: out.append((a,b,k,l))
    return out
def add_car3(edges):
    e = list(edges)
    for f in (1,2): e.append((f'F{f}-VRC3', f'F{f}-XS-A3', 'vrc_apron', 2.0))
    e.append(('F1-VRC3','F2-VRC3','vrc_lift',8.0))
    return e

spread = lambda n: ((n-1)%3)+1
print("OFFERED LIFT LOAD BY CAR, computed from shortest-path routing over loc.path_edge at the DECLARED means")
print("(inbound 60/h over 8 doors round-robin, picks 48/h, destinations uniform over the slot master, lanes uniform).")
print("This is routing arithmetic over the graph, NOT a queueing simulation; it is the same offered-load quantity the sweep's structural detector uses.")
analyse("A. as built (doors 3-8 on XS-A3, lanes 4-6 on XS-A3, cars on A1 and A2)", base)
analyse("B. doors spread 3/3/2 over the cross nodes, lanes and cars as built", reattach_doors(base, spread))
analyse("C. doors AND staging lanes spread evenly, cars as built", reattach_lanes(reattach_doors(base, spread), spread))
analyse("D. as built, but VRC2 moved from A2 to A3 (cars at the two ends)", move_car(base, '2', 3))
analyse("E. doors and lanes spread, cars at A1 and A3", move_car(reattach_lanes(reattach_doors(base, spread), spread), '2', 3))
analyse("F. as built plus a synthesised third car on A3 (the sweep's vrc=3)", add_car3(base))
analyse("G. doors and lanes spread plus a third car on A3", add_car3(reattach_lanes(reattach_doors(base, spread), spread)))
