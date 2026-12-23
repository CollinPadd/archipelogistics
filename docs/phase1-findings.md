# Phase 1 findings — what the simulation revealed that was not designed into it

Definition-of-done part 4. Written 2026-12-23 by the Step E session against the **2-floor** site as loaded
(1,728 rack positions, 138 path nodes, 142 edges, two `vrc_lift` edges at 34.04/h). Every number here was
produced in this session. Nothing is carried from the 3-floor figures. Where a number was implied by the
parameters rather than revealed by running them, it is in the "arithmetic" section, not the findings.

## What was run

| Run | Scope | Result on disk |
|---|---|---|
| `travel --hours 8`, seed 20261223, 7 scenarios | one seed, used for mechanism only, never for a mean | console |
| `sweep` × 5: main grid; door rate 4–18; inbound 20–60 with picks fixed at 48/h; same with picks scaled; 16 h horizon | **176 cells × 24 seeds = 4,224 replications**, all rolled back | `out/FID-01/sweep-e-*-{cells,seeds}.csv` |
| Per-car offered load by shortest-path routing over live `loc.path_edge`, under alternative door, lane and car attachments | routing arithmetic, **not** queueing; labelled wherever used | this page, table below |
| Gate checks | 45 tests pass; 22 invariant blocks, 0 violated; smoke run exits 0 | — |

**Stability ledger (constraint 2).** Of 176 cells: 30 stable, 6 drifting, 54 partially unstable, 86 unstable.
The declared cell (`d=60 f=6 vrc=2 v=2.2 pph=18`) is **UNSTABLE in 24 of 24 seeds**, worst car offered
1.240 of capacity (range 1.032–1.546). With two cars and the declared pick stream **no swept inbound rate is
labelled stable, 20/h included** (20/h is DRIFTING). Steady-state figures below come only from the stable
cells: three cars at inbound 20, 30, 35 and 45, and two cars at inbound ≤ 35 with picks scaled down with it.

**Seed spread (constraint 1).** Realized inbound at the declared cell: mean 60.47/h, sd 6.40, range
49.5–74.25, a 40.9% spread. The declared `run_seed` 20261223 realizes 53.25/h, **4th lowest of 24**. Its
single-run "VRC2 at 106.5%" (HANDOFF) understates the 24-seed mean of **124%**.

## Three things the simulation revealed

**1. The instability does not appear where it is. It appears as a forklift shortage.** In the declared
cell the lift wait is the most stable-looking number in the output: 126.6 s per trip at 8 h, **125.9 s at
16 h**, seed cv 0.07. What doubles with the horizon is the wait for a truck: 3,566 → 6,511 s per trip,
drain 10.2 → 19.9 h. With six trucks the lift queue can never exceed five, so the lift wait is set by the
fleet size, not by demand: at 4, 6 and 8 trucks it is 52, 127 and 204 s. Going from 4 to 8 trucks cut
pallet waiting by 23% and tripled lift queueing. A WMS utilisation report, or a reader of the lift column
alone, would conclude the site needs forklifts. No parameter implies this; it is the bounded fleet meeting an
oversubscribed server. It depends on the truck riding the lift (open question below). The 16 h run was the
horizon-sensitivity check HANDOFF said nobody had executed; the stable cell `d=30 vrc=3 f=6` moved 34.1 →
35.0 s lift and 79 → 84 s fleet, which is what steady state looks like.

**2. The imbalance is geometric, and reassigning doors alone does not cure it.** Measured worst-car share
at two cars: 0.786 (0.755–0.817 across seeds). The `travel` balanced tie-break moves VRC2 only from 106.5%
to 104.7%. Routing over the live graph at the declared means (60/h inbound over 8 doors, 48/h picks, uniform
slots and lanes; 54.0 lift traversals/h against 68.1 aggregate, 79%) explains why: **38% of lift-crossing
traffic is an exact length tie between the two cars**, and the strictly-shorter remainder alone puts VRC2 at
**90.6%** if every tie went to VRC1. Offered load on the worst car, ties split evenly (which is what the
simulation's first-found tie-break measures), with the "all ties to the lighter car" bound in brackets:

| Layout (routing arithmetic, declared means) | worst car |
|---|---|
| A. as built: doors 3–8 and lanes 4–6 on `XS-A3`, cars on A1 and A2 | **121%** [91%] — sim measures 124% |
| B. doors spread 3/3/2 over the cross nodes | 110% [83%] |
| C. doors and staging lanes both spread | 104% [91%] |
| D. as built, VRC2 moved from A2 to A3 | 106% [80%] |
| E. doors and lanes spread, cars at A1 and A3 | **83%** |
| F. third car on A3 (the sweep's `vrc=3`) | 70% [68%] — sim measures 93%, because 67% of traffic ties and first-found gives the A3 car 0.58 of it |

HANDOFF's "balance the doors and nothing in the building binds" is **overturned** under shortest-path
routing. The lever that moves the worst car most is the **lift-selection rule**, which is WMS task
assignment, not the building, followed by door-and-lane attachment plus car placement together.

**3. The declared site is about 3.6× out of balance, not 6%.** Three layers, two of them arithmetic:
1.06× compares an inbound dock ceiling (144/h) with a total-pallet lift ceiling (135.5/h), mixing units;
counting the pick stream, the lifts saturate at inbound 89.5/h, 1.61× (arithmetic); with the **measured**
worst-car share the lifts lose steady state at **inbound 40.7/h** (41.5 at 16 h; 47.9 with picks scaled),
3.5–3.6× below the dock. The door-rate sweep confirms it: at the declared demand the lift stays the
oversubscribed server for `pallets_per_door_hour` ≥ 8 (lift 1.24 vs dock 0.99) and the dock only overtakes at
≤ 6 (dock 1.32). The flip is near **7**, not the arithmetic 17. `pallets_per_door_hour` would have to be
wrong by 2.5× to change which resource binds, so **it is not the highest-value measurement**.

## The three known claims, tested

- **Aisle congestion does not bind and is not close: confirmed.** Across all 176 cells the largest mean
  aisle wait is 0.038 s per trip and the busiest segment's offered load 1.7%. Single run: 3 blockings in
  7,382 crossings; with an unbounded fleet, 198 blockings and 0.21 s per trip.
- **Lifts bind distributionally: confirmed and sharpened** (finding 2). Aggregate load 79% at the declared
  means; one car at 124%.
- **Balanced within 6%: overturned** (finding 3).

## Computed by arithmetic, so not findings

- Mean lift traversals per trip 0.502 and fraction of trips touching a lift 0.502 coincide, as warned. Lift
  ceiling was computed from traversals: 2 × 34.04 / 0.502 = 135.5 total pallets/h.
- **Dock wait in every stable cell is batch arithmetic.** It is 201 s per trip at inbound 30 and 285 at 60,
  identical across car counts, fleets and speeds, and equals inbound share × 2.5 × 3600 / pph: six pallets
  from one truck served one at a time at one door. The sweep's "dock binds in N of N stable cells" label is
  this, plus the declared double count. It is not evidence that the dock binds.
- Forklift speed: +75% (1.6 → 2.8 m/s) gives −5 to −6% task time and +6% lift wait in stable cells.
- A synthesised third car raises the steady-state threshold from 40.7 to 69.5 inbound/h, with worst-car
  share 0.58 and 43% of lift capacity unusable; it inherits the door-clustering question.

## Not verified — every item is `ASSUMPTION` or unmodelled

- **Cost: 100% unverified.** The parameters contain nothing monetary. **No payback can be derived.**
- **`truck_turn_minutes: 45` is unconsumed.** Eight doors × 60/45 trucks/h × 6 pallets = 64 pallets/h,
  i.e. 8 pallets/door-hour against the declared 18. The two dock parameters disagree by 2.25× and the gap
  straddles the measured flip near 7. Both `ASSUMPTION`; which one is the real dock is the owner's call.
- **Rides or hands off at the lift.** Unstated; the model keeps the truck with the pallet. Finding 1's
  fleet symptom and every fleet utilisation depend on it.
- **Door clustering.** Doors attach by `round(y / 5.6) + 1`; a 29.6 m dock face over a 16.8 m storage
  footprint clamps doors 3–8 to A3, and the car rule `round(v × 3 / 3)` leaves A3, where six doors and
  three lanes attach, without a car. Nobody decided either. Finding 2 shows the layout matters only
  together with the selection rule.
- Everything in `demand` is `ASSUMPTION`, including the 48/h pick stream that the inbound axis hides.

## What to move next

Not `pallets_per_door_hour`. In order: (1) **decide and model the lift-selection rule**, the cheapest
change and the one the routing table says moves the worst car most; (2) **the owner rules on door, lane and
car attachment**, since the headline finding still rests on a generator choice; (3) **reconcile the two dock
parameters**. This page exists, so part 4 of the gate exists; whether the binding-constraint finding is
accepted waits on (2).

---

# Addendum, 2026-12-23 — the owner ruled on two open questions, and one of them moves the answer

Written by the site-drill-down session. Every number below was produced in this session by
`dotnet run --project sim/Archipelago.Sim -- timeline`, against the live 2-floor site, with each run
rolled back. Where this section and anything above it disagree, the later date wins and the difference is
stated rather than silently corrected.

## Open question 2 is answered, and the two dock parameters were never in conflict

**Owner's ruling: use the industry standard.** The standard decomposition of a dock turn is *fixed time*
— check in, spot the trailer, dock lock, doors, paperwork, seal, release — plus *variable handling* at a
pallet rate. The two parameters the generator has been printing as a contradiction on every run describe
different parts of one turn:

| | |
|---|---|
| `pallets_per_door_hour: 18` | the **handling** rate. 6 pallets off a trailer takes 6 / 18 = **20 minutes** |
| `truck_turn_minutes: 45` | the **turn**. 45 − 20 = **25 minutes** of fixed overhead, which is inside the standard 20–30 min range for a drop |

**They reconcile exactly at the declared `pallets_per_inbound_receipt: 6`**, and the "2.25× disagreement"
was a comparison of a handling rate against a turn. Neither parameter is wrong. What was wrong is the
quantity derived from them: the **door capacity is a turn, not a handling rate.**

- effective door rate = 6 pallets / 45 min = **8.0 pallets/door-hour**
- effective dock ceiling = 8 doors × 8.0 = **64 pallets/h**, against the 144/h this project has quoted since before anything was simulated

The declared 144/h assumed a door could be re-presented with a fresh trailer the instant the last pallet
came off it.

**The 64/h arithmetic was already on this page**, in "Not verified", written as evidence that the two
parameters *disagree*. What is new here is the reading that they do not: one is handling, one is a turn,
and at six pallets a trailer they are the same 45 minutes described twice. The new work is the
measurement below.

## And it changes which resource binds — 8 of 8 seeds

Measured with the **declared static-zoning lift rule** (the fix that made the site work), at declared
demand, over an 8-hour arrival window, as the busiest single server of each kind over the span each run
occupied. Eight consecutive seeds from the declared `run_seed`:

| `pallets_per_door_hour` | worst car | worst door | binds |
|---|---|---|---|
| **18**, the handling rate | 0.840 ± 0.053 [0.736 .. 0.905] | 0.410 ± 0.028 [0.365 .. 0.456] | **lift, in 8 of 8** |
| **8**, the effective turn | 0.795 ± 0.051 [0.701 .. 0.843] | **0.873 ± 0.058 [0.782 .. 0.974]** | **dock, in 8 of 8** |

The flip is unanimous and it is not marginal at the top of the range: the worst door reaches **0.974 of
capacity**. Both resources stay under 1.0, so both queues are still bounded — the site does not lose
steady state, the *binding constraint changes hands*.

**This refines finding 3 rather than overturning it.** Finding 3 measured the flip near
`pallets_per_door_hour` ≈ 7 and concluded the parameter was not the highest-value measurement, because it
would have to be wrong by 2.5× to change which resource binds. Both halves of that still hold — and the
owner's ruling is exactly that 2.25× restatement. Two things moved the flip past the effective rate:
fixing the lift rule dropped the worst car from 1.240 to about 0.84, and reading the door as a turn
dropped the door rate to 8. **The sentence that is now wrong is "it is not the highest-value
measurement."** With the lift rule fixed, the dock is the next thing to bind, and `truck_turn_minutes` is
the parameter that decides it.

**Three limits on this, in the order they matter.**

1. **Eight seeds, not 24.** This page's own standard is 24 paired seeds, and 8 is below it. The direction
   is unanimous across the 8 and the gap at `pph` 8 is wider than the spread, but it is not yet a swept
   result. **Re-run the door axis of the sweep under the zoning rule before quoting the table outside the
   project** — the sweep currently runs the first-found tie-break, so its existing door cells measure a
   building whose lift rule has since been replaced.
2. **The door occupancy at 8/door-hour is the physical quantity; the dock *waits* are still an upper
   bound.** At 8/door-hour a door is busy 450 s × 6 = exactly one 45-minute turn per trailer, which is
   what a turn means. (At 18/door-hour it was busy only 20 minutes per trailer, i.e. the handling alone,
   which understates a real door.) The *waits* remain an upper bound for the reason `SiteParams`
   already gives: the model releases the door before asking for a truck, so door time and travel time are
   charged in series where a real dock overlaps them.
3. **`truck_turn_minutes` is still `ASSUMPTION`.** Nothing has been sourced. What changed is that the two
   parameters are now consistent and the derived ceiling is 64/h rather than 144/h; the 45 minutes itself
   has no more evidence behind it than it had this morning.

## Open question 3 is answered and is NOT yet modelled

**Owner's ruling: the forklift hands off at the lift.** It does not ride.

**Nothing in the model has been changed to match, and every fleet figure on this page is still the
riding model.** `Queues.cs` keeps the truck with the pallet for the whole trip including the lift
traversal, which is 105.76 s per crossing at a service time read from `loc.path_edge`.

What the ruling costs, so the next session can price it before starting:

- **Finding 1 is the thing most exposed.** "The instability presents as a forklift shortage" rests on the
  fleet being held at the lift: with six trucks the lift queue can never exceed five, which is why lift
  wait is set by fleet size rather than by demand. Hand-off breaks that coupling directly. The finding
  may survive, invert, or become a statement about staging space at the car instead — it is not
  predictable from here and must be re-measured.
- **It is a real change to the scheduler, not a parameter.** A hand-off trip releases its truck at the
  car and acquires a different truck on the far floor, so one trip becomes two fleet acquisitions with a
  wait between them, and the pallet needs somewhere to stand at the car — which is a buffer the slot
  master does not currently have.
- **Every fleet utilisation, every truck wait and the drain time change.** The 4,224-replication sweep
  and this page's fleet numbers would all need re-running.

Recorded here, not acted on, because acting on it invalidates the published figures and that is a
session's work in its own right. **It is the top of the next list.**
