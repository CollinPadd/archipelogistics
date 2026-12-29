# Archipelago

**A make-believe supply chain across the San Juan Islands, Washington, simulated warehouse by warehouse and drawn as a live map you can watch.**

![The VesselWatch page: night header with the story video, and the live map of the islands with boats and warehouses](docs/img/vesselwatch-2026-12-24.jpg)

## In one minute

- **The story.** Raw materials are mined, drilled and farmed on small islands with no ferry. Charter boats carry them to warehouses on the ferry islands, ferries carry them to a distribution centre at Anacortes (Fidalgo), and a factory on Guemes turns them into one finished item, which rides a space elevator to orbit.
- **The simulation.** Every pallet is tracked the way a real warehouse system tracks it: received, put away on a shelf, picked, shipped, and on a named boat while it travels. Nothing can appear or vanish along the way; automated checks prove that after every step.
- **The map.** `viz-macro/index.html` replays the simulation: boats sail their real routes, warehouses light up while they work, weather delays sailings, and clicking a warehouse opens its step-by-step work.

## See it

**On a phone or any browser:** <https://collinpadd.github.io/archipelogistics/viz-macro/> (the live demo, hosted by GitHub Pages).

**On your own computer:**

```
git clone https://github.com/CollinPadd/archipelogistics.git
cd archipelogistics
py -m http.server 8000
```

Open <http://localhost:8000/viz-macro/index.html>. It has to be served like this: opened straight from disk, the browser blocks the data files and the warehouses won't open.

## What's real and what's made up

| Real, from public sources | Invented, and labelled as such |
|---|---|
| Island shapes, ferry terminals and ferry routes (OpenStreetMap, WSDOT, Skagit County) | The charter boats, mines, farms and quantities |
| Distances, routed through the water | The Guemes factory, the N0RD compound and its helicopters |
| | The space elevator |

Every number that is a guess is marked `ASSUMPTION` in the parameter files. None of the 14 transport legs has been checked against a real timetable yet.

## The most interesting finding so far

**The bottleneck isn't the ferry.** Inside the Fidalgo warehouse, the freight lifts between floors run out of capacity about 3.6 times sooner than the loading docks. And one lift does 78% of the work, only because of where the dock doors happen to sit. From the outside it looks like a forklift shortage, so buying forklifts would be the wrong fix. Details: [docs/phase1-findings.md](docs/phase1-findings.md).

## What's where

| Folder | What's in it |
|---|---|
| `viz-macro/` | The map page |
| `sim/` | The simulation (C#, .NET 10) and its tests |
| `db/` | The warehouse database (PostgreSQL 16) |
| `params/` | Every input: sites, routes, weather, schedules |
| `invariants/` | The rules the data must never break |
| `out/` | Simulation results the page reads (committed, so no database is needed to view it) |
| `tools/` | Python scripts that generate the warehouse layouts and routes |
| `docs/` | Write-ups; [HANDOFF.md](HANDOFF.md) has the latest working state |
| `video/` | The 43-second concept video |

To rerun the simulation you need PostgreSQL and .NET: `dotnet run --project sim/Archipelago.Sim -- timeline` exports one warehouse, `-- weather --all` the network.

---

# Engineering notes

Everything below is the detailed design record: the decisions, the corrections and the open questions.

The eventual purpose of the network is to move material to a launch point. That premise is load-bearing in
one specific way and in no other: it is why the network terminates at a single consolidation site rather
than distributing to many, and it is why throughput to that one point is the thing being measured. Nothing
else in the model depends on it.

## The architecture rule

**The WMS data model is authoritative. The 3D model is a renderer over it.**

Geometry is generated from slot master data — floor, aisle, bay, level, position — and never hand-modeled.
If a slot does not exist in the data, it does not exist in the scene. This is not a style preference: a
hand-drawn warehouse and a WMS diverge within a day, and after that every conclusion drawn from the picture
is about the picture.

The rule is enforced in three places rather than trusted:

- `SLOT-01` in `invariants/invariants.json` — every occupied slot exists in the slot master.
- `SLOT-03` — a slot's components are consistent with the parameters that generated it, which catches the
  case where `params/site-01.json` is edited and the slot master is not regenerated.
- The renderer reads the slot master. It has no geometry of its own to fall back on.

## Tooling, and why

**PostgreSQL 16 for the data. C# simulation core. Godot 4 for the renderer.** Blender is available for
offline stills and is not on the critical path.

*Database:* PostgreSQL, decided 2026-12-22 when this forked from `wms-reference`. That project needed SQL
Server because two of its tools are T-SQL-specific; neither applies here, so the only argument for a
non-open-source engine went away.

*Renderer vs simulation:* the brief allowed Blender-or-Godot, and the deciding constraint is external to
it — this is intended as the system under test for [`shearline`](../shearline), a .NET crash-and-retry
harness whose interruption seam has to run **inside the process it tests**. That is why shearline is C#
rather than Python. Blender's Python API cannot host a .NET harness; Godot can, so Godot it is.

But that argument applies to the *simulation*, not the view. So the split is: the authoritative model and
ledger in C# where shearline can arm writes inside them, and the renderer in **GDScript** — it reads the
slot master and instantiates meshes, which needs no .NET and no build step. If the renderer ever needs to
share types with the core, it moves to C#; until then GDScript is the cheaper half.

All three are free. None involves a hand-modeling workflow.

## Phases, and the gate between them

**Phase 2 does not start until Phase 1 is running and tested.** The gate is the definition of done below,
all four parts, not three.

### Phase 1 — one site, end to end

Flow: inbound order creation → receipt → putaway to slot → storage → kitting/staging → shipping lane →
outbound BOL creation.

Two floors as of 2026-12-23, three by design. Floor 2 (and 3 when restored) is a pick module / mezzanine carrying its own rack, not racking stacked on
open floor — and the lift transitions between them are modeled as real constraints with throughput limits,
because they are a candidate for the binding constraint.

Scale: **1,728 pallet positions** — 2 floors × 3 aisle modules × 2 rack faces × 18 bays × 4 levels × 2
positions. **Reduced from 3 floors / 2,592 on 2026-12-23**, which puts it just above the 1,500 floor of
the 1,500–3,000 target. The third floor is gone from the active parameters, not from the design.

The "2 rack faces" term is explicit because leaving it implicit cost a bug. An earlier parameter file said
`aisles_per_floor: 6` without saying whether that counted modules or faces, the generator read it as modules
and emitted 5,184 slots against a declared 2,592 — and the validator missed it, because it recomputed the
expected count using the same assumption the generator had made. It now checks against the declared total
instead.

### Phase 2 — the network

Sites on each ferry-served island, plus Fidalgo and Guemes. Raw material originates on non-ferry islands
and moves by chartered boat to the ferry-served islands, consolidates to Fidalgo, crosses to Guemes for
manufacture, and returns to Fidalgo for distribution.

Every leg is a distinct transport mode with its own capacity, sailings per day, crossing time, fixed cost
per sailing, variable cost per unit, and cancellation rate. **None of it is hard-coded and none of it is
currently verified** — see the open question below.

## The measurement, which is the point

Inter-site movement is a three-part ledger: `onhand[origin]`, `intransit[origin→destination]`,
`onhand[destination]`. Conservation is asserted **across every transition**, exempt only at inbound receipt
from a non-ferry island, production at Guemes, and consumption.

In-transit is a first-class record with a sailing identity, not a status flag on a line. A flag cannot
answer "which boat is it on" and cannot survive the boat being cancelled.

Two things about how this is written down:

**Invariants are declarative data** (`invariants/invariants.json`), not assertions scattered through code.
Application code must contain no check that is not in that file.

**Scope is the load-bearing field**, and it comes from shearline's commitment that an interruption is a step
in the plan rather than an error handler. A duplicate receipt produces a perfectly *legal* snapshot — it is
wrong only relative to the transition that produced it. Two receipts of 40 units look exactly like one
receipt of 80. No snapshot oracle can structurally see that, which is why the conservation and idempotency
invariants are transition-scoped and cannot be validated by a constraint, a trigger, or a nightly report.

Exemptions are a trust boundary. Each one names the real-world event where material genuinely enters or
leaves the modeled universe. An exemption added to make a test pass is a bug.

## Economics

A cost model with free parameters — capital per site, vessel charter or operating cost, labor, carrying
cost, unit production cost, unit sale price — solved for the configuration where cumulative cash flow
crosses zero.

**The 14-month payback is a target to derive, not a figure to assert.** The deliverable is the derivation,
the sensitivity, and a statement of which parameter it is most sensitive to. Per the brief's own guard: a
payback that only works at one specific input is a finding, not a result. Given that most transport
parameters are currently assumptions, the honest expectation is that the model will turn out to be
parameter-dominated, and saying so is part of the output.

## The empirical question

**Identify the binding constraint from the simulation. Do not assume it is the ferry.**

Candidates, none privileged: berth and dock time; the collection boats from non-ferry islands; staging
footprint at Guemes; inter-floor transport; labor hours per sailing window.

The parameters file is written so each of these can be varied independently — and Phase 1 already answers
part of the question before any code runs, which is worth recording now because it is a prediction the
simulation can falsify later.

**At the declared parameters, inter-floor transport binds before the dock. By roughly 3.6× once it is
measured rather than computed — and the road to that number went through two corrections worth keeping
on the page, because both were found by executing arithmetic rather than trusting it.**

> **Correction 1, the 1.41× figure was wrong.** It read *"67% of positions are above the ground floor"*
> as 0.667 lift moves per pallet. **That counts a top-floor pallet as one lift move when it is one per
> deck crossed.** A VRC cycle is one floor — `vrc_cycle_basis` says *"load, travel one floor, unload,
> return"* — which is why `loc.path_edge` carried four lift rows at three floors and carries two at two.
>
> **Correction 2, the replacement was also wrong, in a subtler way.** Comparing a lift ceiling of 135.5
> *total* pallets/hour against a dock ceiling of 144 *inbound* pallets/hour gives a comfortable 1.06×
> — and **mixes units.** The dock sees inbound only; the lifts see inbound plus the outbound pick
> stream. Counting both, the lifts saturate at 89.5 inbound pallets/hour, which is 1.61×. Measured with
> the real per-car load rather than an aggregate, they lose steady state at **40.7 inbound pallets/hour
> against the dock's 144 — about 3.6×.**

| | |
|---|---|
| Rack positions | 864 on each of 2 floors, 1,728 total |
| Mean lift traversals per pallet | 0.500 geometric, 0.502 measured |
| Lift ceiling, two cars | 135.5 **total** pallets/hour |
| Dock ceiling, 8 doors at 18/door-hour | 144 **inbound** pallets/hour |
| Where the lifts actually lose steady state | **40.7 inbound pallets/hour** |

**A trap this creates, written down because it will otherwise be re-derived wrongly.** At two floors,
"fraction of positions above the ground floor" and "mean lift traversals per pallet" are **both exactly
0.500**. They coincide, so the error behind correction 1 is invisible here and gives the right answer by
accident. It is wrong again the moment a third floor returns, where the two readings are 0.667 and 1.000.
Always compute lift demand from traversals.

**And `pallets_per_door_hour` is not the thing to measure.** The dock-binds flip is near **7**, not the
17 the aggregate arithmetic suggests, so that parameter would have to be wrong by 2.5× to change which
resource binds. Worse, the two dock parameters already contradict each other: `truck_turn_minutes: 45`
over 8 doors at 6 pallets a truck implies **8 pallets/door-hour**, not the declared 18. Both are marked
`ASSUMPTION` and the gap straddles the flip. **Which one is the real dock is an open question for the
owner.**

Full detail, including what the simulation revealed that was not designed into it, is in
`docs/phase1-findings.md`, which is the authoritative page.


Two ways to break the bind, both cheap to test by varying the parameters: a third VRC, or moving fast-moving
items to the ground floor so fewer putaways need a lift at all — which is velocity-based slotting, currently
a deferred feature. If slotting turns out to resolve the site's binding constraint, that reorders the
roadmap.

## Phase 1 findings — part 4 of the definition of done

**`docs/phase1-findings.md` exists as of 2026-12-23 and is the authoritative statement of what the
simulation revealed.** It was written from 176 swept cells at 24 seeds each. Where this README disagrees
with it, that page wins. It overturned two claims this file previously carried: that the site is balanced
to within 6% (it is about 3.6× out of balance, the earlier figure mixed an inbound ceiling with a
total-pallet one) and that balancing the dock doors would resolve the lift imbalance (38% of lift traffic
is an exact length tie, so the lever is the lift-selection rule instead).

The finding nobody designed in: **the instability presents as a forklift shortage.** With a bounded fleet
the lift queue cannot exceed the fleet size, so lift wait is set by how many trucks exist rather than by
demand, and it barely moves when the horizon doubles while the wait for a truck doubles with it. Anyone
reading the lift column alone would buy forklifts.

## Definition of done, per phase

1. The data model.
2. A test suite covering the conservation and idempotency invariants.
3. A rendered scene generated from the data.
4. A one-page summary of what the simulation revealed **that was not designed into it**.

Part 4 is the one that is easy to skip and is the reason the project exists.

## Status

| Item | State |
|---|---|
| `params/site-01.json` | Written. Every value carries a basis; 14 marked `ASSUMPTION` |
| `invariants/invariants.json` | Written. 14 invariants — 4 transition-scoped, and 7 that no constraint catches |
| `docs/visualization.md` | Written. Four zoom tiers, the precision boundary, entity↔record mapping |
| `db/001_schema.sql` | **Executes on PostgreSQL 16.9** (2026-12-22). 9 schemas, 32 tables, 3 views, 71 FKs. Slot master loaded and idempotent; all 20 invariant queries run live, 0 violated on the loaded site |
| `tools/generate_site.py` | Written. Emits slot master + aisle graph; validates against params |
| `viz/` | Mock Godot 4 project. Opened in Godot 4.8 and rendered. Now **1,728 slabs, 142 edges** at two floors; see `docs/img/first-frame-2026-12-23-2floors.png` |
| Aisle graph generator | Done — **138 nodes, 142 edges** at two floors, emitted with the slot master. Was 200/207 at three |
| Travel-time model | **Done 2026-12-23.** Dijkstra over `loc.path_edge`, FIFO lift servers, exclusive aisle segments. `dotnet run --project Archipelago.Sim -- travel` |
| Godot renderer | Mock only — racks and paths, no pallets, no forklifts |
| Concept video | **Rendered 2026-12-23.** `video/archipelago-15s.mp4` — 14 s, four Blender 5.3 shots (warehouse floor → island boat → archipelago → orbit + end card) built from the same `timeline.json` and `geography.json` the page reads; `video/STYLE.md` is the shared spec, `video/assemble.py` stitches. An illustration that points at the page, not a model |
| Network chart | **Interactive 2026-12-23.** `viz-macro/index.html` animates vessels and **a site now opens** to a 2D plan of its building in true metres, with receive/putaway/pick/ship running on the same clock. Fed by `dotnet run --project Archipelago.Sim -- timeline`, which exports one window and **rolls back**. See `docs/site-drilldown.md` |
| Test suite | **Done 2026-12-23. Definition-of-done part 2.** 25 xUnit tests, all rolling back, with two positive controls proving the detectors can fail |
| Cost model | Not started |
| Local toolchain | PostgreSQL 16.9 on 127.0.0.1:5433 and Godot 4.8, portable, under `C:\Users\colli\tools` — `docs/local-postgres.md` |

One addition to the Phase 1 binding-constraint question came out of the visualization work: **aisle
congestion**. If an aisle is single-width, two forklifts cannot occupy the same segment, and that is a
throughput ceiling nobody has counted. It may bind before the lifts do, in which case the 1.41× prediction
above is wrong. Added to the candidate list.

**Settled 2026-12-23 by the travel model and confirmed across 1,035 swept cells: it does not bind, and
it is not close.** Over 8 simulated hours
and 774 trips, lift wait was 169.73 s per trip against 0.004 s of aisle wait, with the busiest segment at
0.3% utilisation. A single aisle segment passes roughly 2,400–3,200 trucks per hour against a lift's 34.
The 1.41× prediction survives its first real challenge.

**But the simulation found something nobody designed in, and it is distributional rather than
aggregate.** One VRC is massively oversubscribed while the other sits idle, because six of the eight dock
doors attach to a single cross aisle and the nearer lift from there is always the same one.

Quantified over the sweep, as the worst-loaded car's share of all lift traversals:

| VRC cars | worst car's share | fair share | multiple of fair | aggregate capacity unusable |
|---|---|---|---|---|
| 2 | 77.6% | 50% | 1.55× | **35.6%** |
| 3 | 53.7% | 33% | 1.61× | **37.9%** |

**A third VRC moves the imbalance rather than fixing it**, and it gets slightly worse, because the
generator sites a third car on the same cross node the six doors already feed. **Door-to-aisle assignment,
not machine count, is the lever.** That is the roadmap-reordering case this README anticipated, now with
numbers on it.

Two caveats that keep this from being safe to quote. The door clustering follows from the generator's
door-to-module arithmetic and nobody ever decided a real building would be laid out that way. And the
third-car results are a faithful **synthesis** rather than data, so they inherit that same unresolved
question. See `HANDOFF.md`.

**Forklift speed is nearly irrelevant**, which is worth knowing before anyone buys faster trucks: a 75%
speed increase buys 2 to 3% off mean task duration and slightly *raises* lift wait, because faster trucks
reach the queue sooner. One lift cycle is 105.76 seconds and aisle travel is noise beside it.

## Open questions

1. **Ferry parameters are entirely unverified.** The brief says to source them and mark what cannot be
   sourced. Washington State Ferries serve Lopez, Shaw, Orcas and San Juan from Anacortes; the Guemes
   crossing is operated by Skagit County from Anacortes and is short and small-capacity. Vessel capacities,
   sailing counts, crossing times and cancellation rates are all Phase 2 inputs and none are in the
   parameters file yet, deliberately — Phase 2 has not started. They need real sourcing before any network
   conclusion is quoted.
2. **Which non-ferry islands are in scope.** The brief names Sinclair, Burrows, Waldron, Blakely, Cypress,
   Decatur, Center and Obstruction and says to use judgment on the rest. Judgment not yet applied.
3. ~~Whether the WMS schema is shared or forked.~~ **Decided 2026-12-22: forked, and ported to PostgreSQL.**
   The only argument for SQL Server was `wms-reference`'s T-SQL linter and statement gate, neither of which
   applies here, so this uses an actually open-source engine. `db/001_schema.sql` carries forward what was
   right in that schema (site and client on every operational table, allocation as rows, readable transaction
   types, typed configuration) and fixes two things it got wrong — see below.
