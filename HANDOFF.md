# HANDOFF — archipelago, updated 2026-12-23 — **SUPERSEDED IN PART BY `docs/phase1-findings.md`**

> ## READ `docs/phase1-findings.md` FIRST. THIS FILE IS STALE IN PLACES.
>
> Step E ran on 2026-12-23: 176 cells at 24 seeds each, 4,224 replications, against the 2-floor site.
> It **overturned two conclusions written in this file** and they are struck through below where they
> appear. Where this file and the findings page disagree, **the findings page wins.**
>
> | This file claimed | Step E measured |
> |---|---|
> | the site is balanced to within 6% | **about 3.6× out of balance.** The 1.06× mixed units: it compared an *inbound* dock ceiling against a *total-pallet* lift ceiling. Counting the pick stream too, the lifts lose steady state at inbound 40.7/h against the dock's 144 |
> | `pallets_per_door_hour` is the highest-value measurement | **it is not.** The measured flip is near 7, not 17, so that parameter would have to be wrong by 2.5× to change which resource binds |
> | balance the doors and nothing in the building binds | **overturned.** 38% of lift-crossing traffic is an *exact length tie* between the two cars, so door reassignment alone cannot resolve it. The lever that moves the worst car most is the **lift-selection rule**, which is WMS task assignment, not the building |
>
> Step E also found something nobody designed in: **the instability presents as a forklift shortage.**
> With six trucks the lift queue can never exceed five, so lift wait is set by fleet size rather than by
> demand, and it barely moves between an 8-hour and a 16-hour horizon while the wait for a truck doubles.
> A utilisation report, or anyone reading the lift column alone, would conclude the site needs forklifts.
>
> **THE OWNER RULED ON TWO OPEN QUESTIONS LATER ON 2026-12-23. One of them moves the answer and the
> other invalidates a figure that has not been re-measured yet. Both are written up in the addendum at
> the bottom of `docs/phase1-findings.md`; the summary is:**
>
> | Question | Ruling | State |
> |---|---|---|
> | Which dock parameter is real? | **Use the industry standard.** They were never in conflict: 18/door-hour is *handling* (6 pallets = 20 min), 45 min is the *turn* (20 min handling + 25 min fixed). The effective door capacity is a turn, so it is **8 pallets/door-hour and a 64/h dock ceiling**, not 144/h | **Measured.** Under the declared zoning rule, at the effective rate, the **dock binds in 8 of 8 seeds** (worst door 0.873 mean, 0.974 worst) where at 18/door-hour the lift binds in 8 of 8. The binding constraint changes hands |
> | Does a forklift ride the lift or hand off at it? | **Hands off.** It does not ride | **NOT MODELLED.** `Queues.cs` still keeps the truck with the pallet across the lift. Every fleet figure in this file and on the findings page is still the riding model. Finding 1 is the thing most exposed and must be re-measured |


Written for a fresh session with no conversation history. Everything needed is on disk; nothing below
requires reconstructing a prior discussion.

---

## Paste this as the opening prompt

> Read `C:\Users\colli\OneDrive\Desktop\archipelago\HANDOFF.md` first, then `README.md` in the same folder.
> I am continuing the archipelago project at the point that handoff describes. Do not re-derive decisions
> that are already recorded there — the fork, the engine choice, the renderer language, and the
> presentation/physical split are settled. Start from "Immediate next step".

---

## What this is

A multi-site WMS simulation with a 3D renderer, modeling an island logistics network in the San Juans and
Fidalgo, built in phases. Owner: Collin Wolfe Paddock (signs as **CWP**; his own name in these files is a
byline, not contamination). He is an experienced production SQL Server DBA and WMS implementation
consultant — never explain T-SQL, schema reasoning, or warehouse operations to him. Do explain
measurement, instrumentation, and anything Azure-platform-shaped.

**Phase 2 does not start until Phase 1 is running and tested.** The gate is the four-part definition of
done in `README.md`, all four parts.

## Four rules that are not up for renegotiation

1. **The WMS data model is authoritative; the 3D model is a renderer over it.** Geometry is generated from
   slot master data and never hand-modeled. If a slot is not in the data, it does not exist in the scene.
2. **Presentation exaggeration lives in the parameters, never in the renderer, and never leaks into the
   simulation.** `slots.csv` carries `x/y/z` (true metres, what the simulation computes with) and
   `px/py/pz` (exaggerated, for drawing only). If a travel-time or throughput number ever reads `px/py/pz`,
   every conclusion drawn from it is fiction while still looking rigorous.
3. **Invariants are declarative data** in `invariants/invariants.json`, executable in
   `db/tests/invariants.sql`. Application code must contain no check that is not in those files.
4. **`scope` is the load-bearing field on an invariant.** `snapshot` invariants are checkable by one query.
   `transition` invariants are not — a duplicate receipt produces a perfectly *legal* snapshot, and two
   receipts of 40 units are indistinguishable from one receipt of 80. No constraint, trigger, or nightly
   report can see that. This comes from `shearline`, which this simulation is eventually the system under
   test for. Exemptions are a trust boundary: each names the real-world event where material genuinely
   enters or leaves the modeled universe, and an exemption added to make a test pass is a bug.

## Settled decisions — do not reopen

| Decision | Resolution |
|---|---|
| Share or fork the `wms-reference` schema | **Forked**, 2026-12-22 |
| Database engine | **PostgreSQL 16.** The only reason `wms-reference` needed SQL Server was its T-SQL linter and statement gate; neither applies here |
| Renderer vs simulation language | Simulation core **C#** (shearline's interruption seam must run in-process). Renderer **GDScript** — it reads CSV and instantiates meshes, needs no .NET. Moves to C# only if it needs to share types |
| Blender or Godot | **Godot 4**, for the above reason. Reconsidered by the owner 2026-12-22 after the first frame rendered and **reaffirmed**. Blender is available for offline stills, not on the critical path |
| Scale | **1,728 pallet positions: 2 floors** × 3 aisle modules × **2 rack faces** × 18 bays × 4 levels × 2 positions. Reduced from 3 floors / 2,592 on 2026-12-23 at the owner's direction. The third floor is removed from the active parameters, not from the design: set `building.floors` back to 3 and `storage.total_positions` to 2592, regenerate and reload to restore it |

## State on disk

| Path | State |
|---|---|
| `params/site-01.json` | Geometry, capacity, labor, presentation scale. Every value carries a `basis`; **14 marked `ASSUMPTION`** |
| `invariants/invariants.json` | 14 invariants — 4 transition-scoped, 7 that no constraint catches |
| `db/001_schema.sql` | PostgreSQL. 9 schemas, 32 tables, 291 columns, 71 FKs. **Parses against the real PG grammar** (`pglast`), all FKs resolve to unique targets |
| `db/tests/invariants.sql` | **25** executable invariant queries, zero-rows-means-holds, `@id`-tagged. Was 20 before provenance and siting added PROV-01/02 and PLAN-01/02/03 |
| `tools/generate_site.py` | Emits `out/<site>/slots.csv`, `aisle_graph.json`, `manifest.json`. Validates against the parameters and exits 1 on mismatch |
| `tools/load_site.py` | Emits `out/<site>/load.sql` (286 KB, 15 statements, parses clean). Idempotent |
| `tools/check_invariants.py` | `--offline` validates all **25** against the schema; `--dsn` runs them live. It parses every `db/0NN_*.sql`, not just `001` - that was a real bug found 2026-12-23 |
| `db/006_siting.sql` + `docs/siting.md` | **Product D, built 2026-12-23.** `plan` schema for candidate parcels, one-way-referenced only. `dotnet run --project Archipelago.Sim -- siting`. FID-01 finally has a coordinate, chosen deliberately mid-corridor and marked ASSUMPTION |
| `db/002_ops_idempotency.sql` | **`ops.idempotency`.** Step A could not proceed without it: `001` has an idempotency key for receipts and for nothing else |
| `db/003_seed_ref.sql` | Clients, units, items, reason codes. Idempotent. Without it no operation can execute |
| `sim/Archipelago.Sim/` | **The simulation core. Six operations, executed against the live database 2026-12-23.** See `docs/simulation-core.md` |
| `out/<site>/operational_slots.csv` | 8 dock + 66 staging slots, generated. Kept out of `slots.csv` so the declared rack total (**1,728** at two floors) and the renderer are untouched |
| `viz/` | Godot 4 mock: **1,728** slabs in one MultiMesh, aisle graph as lines, orbit camera |
| `docs/visualization.md` | Four zoom tiers, the float-precision boundary, entity↔record mapping |
| `docs/local-postgres.md` | **How to start the local PostgreSQL 16.9 and Godot 4.8.** Both are portable zips under `C:\Users\colli\tools`, outside OneDrive. PG listens on 127.0.0.1:5433 and is not a service: start it first |
| `docs/img/first-frame-2026-12-23-2floors.png` | The first frame the renderer ever produced, captured from a real Vulkan run |
| `sim/Archipelago.Sim/TimelineRun.cs` + `out/<site>/timeline.json` | **The site drill-down export, 2026-12-23.** `-- timeline` runs the real operations and the real travel model in one transaction, exports a replayable window, and **rolls back — there is no `--commit` flag**. See `docs/site-drilldown.md` |
| `video/` | **15-second concept video, 2026-12-23.** Four Blender 5.3 shot scripts, each self-contained and re-runnable, reading `out/FID-01/timeline.json` and `out/network/geography.json`; `STYLE.md` is the shared spec, `assemble.py` stitches to `archipelago-15s.mp4` (14.0 s with crossfades). Rendered on the laptop iGPU at 16–24 TAA samples; the desktop 4060 Ti can re-render at 64. `frames/` is not shipped. An attention-getter for the page, not a model |
| `params/weather-rules.json`, `params/network-ops.json`, `params/weather-scenarios/` + `out/weather/` | **The weather layer, 2026-12-23.** `-- weather --all` writes a baseline-vs-weather schedule per scenario; nothing touches the database. See `docs/weather.md` |
| `viz-macro/index.html` | The network chart. **Sites are now clickable and open a 2D plan of the building in true metres** with its work running on the vessels' own clock. `#site=FID-01` deep-links one |

## What is verified, and what is not — read this before claiming anything works

**Executed on 2026-12-22 against a real PostgreSQL 16.9 and a real Godot 4.8, for the first time:**

- `db/001_schema.sql` runs clean in one transaction. Catalog afterwards: 9 schemas, 32 tables, 3 views,
  71 FKs, 55 unique, 63 check constraints, 57 indexes. The two `UNIQUE NULLS NOT DISTINCT` constraints and
  the `GENERATED … STORED` column are present in `pg_constraint` / `pg_attribute`. **None of the four
  predicted failures happened** — `timestamptz(3)`, `INCLUDE`, the generated column and the `LATERAL`
  join all executed.
- **(three-floor figures, historical)** `out/FID-01/load.sql` loaded 1 site, 8 zones, 2,592 slots, 200 nodes, 207 edges; the orphan-slot query
  returns zero rows. **Re-running it is a no-op** (identical counts), so the idempotency claim holds.
- All blocks in `db/tests/invariants.sql` execute live via `check_invariants.py --dsn`, 0 violated. **This count has grown: 20 at the time of writing, 25 as of 2026-12-23.** Trust the tool's own output over any number written in prose here.
- **Five negative probes, in one transaction that was rolled back, each behaved exactly as predicted:**
  (1) two identical loose-stock rows with `hu_id` and `lot_code` both NULL hit the GRAIN-01 unique
  constraint — the porting fix works; (2) with that constraint dropped, the GRAIN-01 oracle returned the
  duplicate as a witness; (3) a negative quantity in a reserve zone was caught by INV-NEG-01, which no
  constraint covers; (4) with the floor CHECK dropped, SLOT-03 caught `floor = 0`; (5) `inv.v_on_hand`
  and its `LEFT JOIN LATERAL` executed with real rows. Both constraints were back after the rollback.
- The Godot scene opens in 4.8 without rewriting `project.godot`. Headless, the script builds a
  `MultiMesh` of 2,592 instances and a 414-vertex line mesh (207 edges) — **three-floor figures; now 1,728 and 142** — and frames the camera at the
  slot-bound centre. Windowed, it rendered a frame on the GPU (Vulkan, Forward+); see `docs/img/`.

**Still not verified, and do not describe as working:**

- **No simulation has ever run.** Part 4 of the definition of done cannot exist yet. Every finding so far
  came from arithmetic or a generator.
- **The 20 "HOLDS" results are against empty operational tables.** They prove the queries execute, not
  that the invariants hold under load. The five probes above are the only evidence the oracle detects
  anything, and they were run by hand. Part 2 of the definition of done — a test suite — is not started.
- **The renderer has had one headless probe and one captured frame.** Nobody has orbited it, and the
  `USE_PRESENTATION = false` path has not been exercised.
- In headless mode `MultiMesh.get_instance_transform()` returns zeros; that is the dummy rendering server
  not storing buffers, not a bug. Do not chase it.

## Immediate next step

The execution chain is done. Start the server first — it is not a service and will be down after a
reboot. Commands are in `docs/local-postgres.md`.

Then, in order:

1. **The travel-time model.** `loc.path_edge` has lengths and `capacity_per_hour` on the four lift edges
   (34.04/h each, from `vrc_throughput_pallets_per_hour × vrc_availability`). Nothing consumes them yet.
   This is what turns the aisle-congestion candidate from a sentence into a number.
2. **A negative test suite for the invariants** — the five hand probes above, made repeatable, one fixture
   per snapshot invariant, each in a transaction that rolls back. The transition-scoped ones (LEDG-01,
   IDEM-01, CONS-01) stay out of it on purpose; they need the harness.
3. **Forklifts in the renderer**, consuming `wrk.v_in_flight.elapsed_fraction`.

**Blender question, raised and closed 2026-12-22.** The owner asked whether to switch the renderer to Blender
and decided to **continue with Godot**. Reason recorded: the renderer is for watching and debugging the
simulation while it runs, which needs a live frame loop. Blender remains available for offline stills from a
baked event log, off the critical path. Do not reopen.

## Plan for the next sessions — written to be executed by a smaller model

Budget note, 2026-12-22: the owner expects the next sessions to run on a less capable model. Everything
below is therefore a decision already made, not a question. Execute in order. Do not redesign.

**Decision, settled 2026-12-22: operations live in C#, not in PostgreSQL functions.** The database holds
tables and views only. Reason: shearline's interruption seam must sit between the ledger write and the
on-hand update, inside the process under test. A PL/pgSQL function would hide that seam inside one
statement. There are zero functions or triggers in `db/001_schema.sql` and that stays true.

**Distance to the Phase 2 gate, measured 2026-12-22:** parts 1 and 3 of the definition of done are met at
mock level. Parts 2 and 4 are at zero and both wait on the simulation core, which has zero lines.

### Step A — the simulation core skeleton — **DONE 2026-12-23**

- Create `sim/Archipelago.Sim/` as a .NET 8 console project. Use Npgsql. No ORM.
- One static class per operation, each exposing `Execute(NpgsqlConnection cx, Guid idemKey, ...)`.
  The six operations, in flow order: `CreateInboundOrder`, `Receive`, `Putaway`, `Pick`, `Ship`, `IssueBol`.
- Every operation that changes `inv.stored_item.actual_qty` does exactly three things in one transaction,
  in this order: (1) insert the `inv.movement` row with `stored_item_id` set, (2) update on-hand,
  (3) record the idempotency key. Between (1) and (2) is where shearline will interrupt. Put a no-op
  `Seam.Here("<op>")` call there now so the seam exists before the harness does.
- An operation called twice with the same `idemKey` must return the first result and write nothing.
  Check the key first, inside the same transaction, with `SELECT ... FOR UPDATE`.
- Connection string from env `ARCHIPELAGO_DSN`; the local value is in `docs/local-postgres.md`.

### Step B — the arrival process and the missing parameter — **DONE 2026-12-23**

- `params/site-01.json` has no demand section. Add `"demand": { "inbound_pallets_per_hour": <n>,
  "inbound_pallets_per_hour_basis": "ASSUMPTION", "outbound_orders_per_hour": <n>, ... }`. Pick numbers
  below the dock capacity of 144 pallets/hour so the first runs test flow, not saturation. 60 inbound is a
  reasonable first value. Mark every value `ASSUMPTION`.
- The arrival process is Poisson with that mean. Seeded RNG; the seed is a run parameter and is logged.

### What Steps A and B actually produced

Full detail, including the six decisions the plan did not anticipate, is in `docs/simulation-core.md`.
Read that before touching the core. The short version:

**The smoke run works.** `dotnet run --project sim/Archipelago.Sim` runs the Phase 1 flow end to end
against the live database, then replays all six operations with the same idempotency keys. Measured:

| | |
|---|---|
| Ledger rows written by one pass | 6 |
| Seam crossings | 4 (receive, putaway, pick, ship — the two status-only operations correctly cross none) |
| Ledger rows after replaying all six | 6, unchanged — IDEM-02 holds |
| LEDG-01 mismatches | 0 |
| On-hand after 40 received and 40 shipped | 0 |

It rolls back by default. A smoke run that leaves rows behind is repeatable exactly once.

**Five things the plan did not anticipate, all settled — do not reopen:**

1. **`net10.0`, not `net8.0`.** Only the .NET 10 runtime exists here and `../shearline` targets `net10.0`
   in all five of its project files. A `net8.0` project cannot reference it, which would have defeated
   the entire reason the core is C#.
2. **`ops.idempotency` had to be created.** `001_schema.sql` keys receipts and nothing else. The
   alternative was inferring "did I already do this?" from operational rows, which is exactly the
   snapshot reasoning this project's own invariants say cannot work.
3. **Dock and staging slots had to be generated.** `inv.stored_item.slot_id` is NOT NULL against
   `loc.slot`, so a receipt had physically nowhere to land. Now emitted by `generate_site.py` into a
   separate `operational_slots.csv`, with a degenerate rack address (aisle 90 dock, 91–96 staging) that
   cannot collide with rack aisles 1–3. At two floors `loc.slot` holds **1,802** and `slots.csv` holds exactly **1,728**; the figures were 2,666 and 2,592 at three.
4. **The on-hand row is created at zero, then the ledger, then the quantity.** The ledger's FK means the
   row must exist before it can be named. Creating it at zero is not a quantity change, so the ordering
   the plan asked for is exact — and an interruption at the seam now leaves a zero-quantity row beside a
   +40 ledger entry, which is a reconstructible inconsistency rather than a lost write.
5. **A move is two ledger rows.** `quantity_types_move_something` forbids `qty_delta = 0` on a move, so
   a 40-unit transfer is −40 against the source row and +40 against the destination. A single net-zero
   row would have made LEDG-01 vacuous for the operation most likely to lose stock.

**Step B closed a gap bigger than the step.** The parameters described capacity and never described load,
so every Phase 1 number so far was a capacity calculation. `demand.inbound_pallets_per_hour` is now 60
against a 144/hour dock ceiling, all marked `ASSUMPTION`. Arrivals are seeded Poisson; verified
deterministic, converging to 59.19 pallets/h over 2,000 hours against a declared 60, with an
inter-arrival coefficient of variation of 1.000.

**A finding that constrains Step E.** In a single 8-hour window the realized rate was 53.3 pallets/hour
against a declared mean of 60 — an 11% shortfall from Poisson variance alone, with nothing wrong. **One
eight-hour run cannot measure a mean.** Any Step E number quoted from a single run of a single seed is
noise. Run longer, or run many seeds and report the spread.

### Step C — travel time and the lift queue — **DONE 2026-12-23**

- Read `loc.path_node` and `loc.path_edge` into an in-memory graph. Shortest path by `length_m`.
  Travel time = length / `forklift_speed_m_s` from params; add a fixed handling time per pick and drop.
- The four `vrc_lift` edges have `capacity_per_hour = 34.04`. Model each lift as a FIFO server with
  service time `3600 / 34.04` seconds. Record every wait in `wrk.work_q.duration_s`; the wait is the
  measurement the 1.41× finding is waiting for.
- Aisle edges: one forklift per segment at a time. This is the congestion candidate. Record waits.

### Step D — the transition test suite — **DONE 2026-12-23. Definition-of-done part 2 now exists.**

- `sim/Archipelago.Tests/`, xUnit. Each test opens a transaction, runs operations, checks, rolls back.
- For each of the six operations: run it twice with one `idemKey`, assert one ledger row (IDEM-02).
- For each: sum of `inv.movement.qty_delta` per `stored_item_id` equals `actual_qty` (LEDG-01).
- For `Receive`: assert it is on the exemption list in `invariants/invariants.json` and nothing else is.
- Make tonight's five snapshot probes repeatable in the same project, one test each, constraint dropped
  inside the transaction where the probe needs it.

### What Steps C and D actually produced

Both were executed against the live database and both were re-run and re-verified independently of the
worker that wrote them. Build is warning-clean under `TreatWarningsAsErrors`; the no-argument smoke run
still exits 0.

**New files:** `sim/Archipelago.Sim/TravelTime.cs`, `Queues.cs`, `TravelRun.cs`, and the whole of
`sim/Archipelago.Tests/`. Run the travel model with
`dotnet run --project Archipelago.Sim -- travel --hours 8`, and the suite with `dotnet test` from
`sim/Archipelago.Tests`.

#### The aisle-congestion candidate is falsified at the current parameters

The README has carried this since the visualization work: *"aisle congestion may bind before the lifts do,
in which case the 1.41× prediction is wrong."* It does not. Measured over 8 simulated hours, 774 trips:

| | |
|---|---|
| Lift wait per trip | 169.73 s |
| Aisle wait per trip | 0.004 s |
| Busiest aisle segment utilisation | 0.3% |
| One segment's ceiling vs one lift's | ~2,400–3,200 trucks/h against 34.04/h |

It is not close, and it is not close enough that a modelling choice could flip it. **The 1.41× finding
survives its first real challenge.** Remove aisle congestion from the candidate list, but keep the
caveats in point 5 below.

#### The lifts bind — but not for the reason anyone designed in

This is the first thing the simulation has revealed that was not put into it, and it is a **distributional**
result, not a capacity one.

Aggregate floor-1-to-floor-2 demand is 63.75 crossings/hour against a combined capacity of 68.08 — **93.6%,
which is adequate.** Yet VRC2 runs at 152.8% and VRC1 at 34.5%. One lift's queue grows without bound while
the other sits two-thirds idle.

The cause is geometry, independently confirmed against `loc.path_edge`:

- **Six of the eight dock doors attach to the single cross node `F1-XS-A3`.** A1 and A2 get one each.
- VRC1 hangs off `F1-XS-A1` and VRC2 off `F1-XS-A2`, so from A3 the nearer lift is VRC2 by 17.6 m to 23.2 m.
- Inbound therefore genuinely prefers VRC2, and it is not a tie-break artefact: a second independent
  Dijkstra found that 4 of 6 representative dock-to-floor-2 routes are *exactly* equal either way, and
  adding a balanced tie-break moved VRC2 only from 152.8% to 143.2%.

**The actionable statement: a third VRC is the wrong first fix. Door-to-aisle assignment is.** Balancing
the two existing lifts puts each near 93.6%, which is a long queue but a stable one, instead of one
unbounded queue beside an idle machine. That is a slotting and door-assignment change, and
`slot_optimization` is currently a *deferred* feature. **This is the roadmap-reordering case the README
anticipated, and it has now happened.**

#### Why that finding is not yet safe to quote, and what the owner must decide

**The door clustering may be an artefact of the generator rather than a fact about the building.**
`tools/generate_site.py` assigns each door to `round(y / module_width) + 1`. Eight doors at 3.7 m pitch
span 29.6 m of dock face, while three aisle modules span only 16.8 m, so doors 4 through 8 necessarily
clamp to module 3. That is a faithful consequence of the declared parameters — the dock really is wider
than the storage footprint — but **nobody ever decided that every one of those doors feeds the A3 cross
aisle.** A real building would spread them. Until the owner rules, the binding-constraint finding rests on
an undeclared modelling choice, and that is exactly the kind of thing that produces a number that looks
rigorous and is fiction.

**Two more things need the owner, not a guess:**

1. **Does the forklift ride the VRC, or hand off at it?** No parameter says. The model keeps the truck with
   the pallet, which charges lift waiting time to the fleet. If the real operation hands off, fleet
   utilisation is overstated. Reported, not invented.
2. **Is `Ship` a CONS-01 exemption?** The doc comment on `Ship` in `Operations.cs` claims it is, citing
   consumption. `invariants/invariants.json` names *events*, not operations, so it cannot settle this.
   The counter-argument is sharp: `shp.shipment` carries a `dest_site`, so a shipment to another site in
   the network is a **transfer** — precisely the transition CONS-01 exists to check — and exempting the
   operation exempts both readings. "An exemption added to make a test pass is a bug" cuts against the
   broad reading. No Phase 1 consequence yet, because nothing writes `net.in_transit`. Decide before
   Phase 2.

#### The test suite, and what it is honestly worth

25 tests at the time of writing and **45 as of 2026-12-23**, all passing, all rolling back. Verified three ways: row counts across all tables are
identical before and after, dropped constraints are confirmed restored *from a second connection*, and the
suite was run twice back to back.

- **IDEM-02 and LEDG-01 are tested as real transitions**, not snapshots: the before-state, the after-state
  and the operation between them are all held inside one transaction.
- **Two positive controls prove the detectors can fail.** This matters more than the 25 passes, because
  "every oracle returned zero rows" is also what a broken oracle returns.
- **The honest limit is written into the test names.** `LEDG-01` is reconciliation only for rows created
  inside the test transaction; for pre-existing rows it degrades to a necessary condition, because an
  equal-and-opposite pair of errors reconciles perfectly. The committed, cross-process, post-crash case
  needs two processes and a kill — that is shearline, not this suite.
- Still uncovered and why: IDEM-01, CONS-02, CONS-03 and VAR-01 are Phase 2; LEDG-02 needs cycle counting;
  HU-01/02/03 need handling units no operation writes; the ALLOC family needs an `allocate` operation that
  does not exist; FLOW-01 needs a timed run with an hour boundary.

#### One real defect found and fixed

The smoke run's LEDG-01 check used an **inner join**, so it could not see an on-hand row with no ledger
rows at all — which is the exact signature it exists to catch, and what an interruption at the seam would
leave if the ordering were ever reversed. Against planted state the inner-join form reported 1 mismatch
where the correct form reports 2. Now `LEFT JOIN` with `COALESCE`. It was found by the positive control,
which is the whole argument for writing one.

### The sweep, and a correction to the project's headline number — 2026-12-23

`sim/Archipelago.Sim/Sweep.cs`, reachable as `dotnet run --project Archipelago.Sim -- sweep`. The travel
model and the arrival process are now both dynamic: every parameter is overridden in memory with a `with`
expression and logged, `params/site-01.json` is never written. **1,035 cells, 24,840 replications, 24
seeds per cell.** `--seeds` below 20 is refused outright, citing the 11% swing Step B measured.

#### THE 1.41× FIGURE WAS WRONG. It is about 2.1×.

Independently re-verified against the live database before being accepted:

| | |
|---|---|
| Rack positions per floor | 864, 864, 864 |
| Lift traversals a floor-1 / 2 / 3 pallet needs | 0 / 1 / **2** |
| Mean traversals per pallet | **1.000** geometric, 1.006 measured — **not 0.667** |
| Every `vrc_lift` edge spans | exactly 1 floor (checked against `loc.path_node.floor`) |
| `vrc_cycle_basis` in the parameters | *"load, travel one floor, unload, return"* |

The old number read "67% of positions are above the ground floor" as 0.667 lift moves per pallet. A
floor-3 pallet takes **two** cycles, which is why there are four lift edges and not two. **Lift demand is
1.5× what was assumed.** The dock-binds crossover moves from 12.8 to **8.5** pallets/door-hour, bracketed
empirically at 9.3 by the door-rate sweep. The site is balanced within 1.4 at **three** VRCs, not the two
it has.

A second correction in the same direction: Step C's "VRC2 at 152.8%" treated the four lift edges as four
independent servers. One physical car has one hoist, and `vrc_throughput_basis` says *per VRC*, so a car's
two edges share one server. Under that reading **VRC2 is at 249.8%**. The situation is worse than
published, not better.

#### What the sweep can and cannot be quoted for

**87 of 1,035 cells are stable. 742 are UNSTABLE and 206 DRIFTING, and their waits are printed in
parentheses because they are a function of the 8-hour horizon rather than a steady state.** The declared
configuration is among the refused ones:

```
d=60 f=6 vrc=2 v=2.2 pph=18  ->  UNSTABLE
worst offered load 2.498 on lift (24/24 seeds oversubscribed)
drain 20.1 h against an 8 h window
```

Two independent instability detectors, which is why this is trustworthy. The structural one computes
offered load from the **generated workload**, never from completions — with a bounded fleet of six trucks
a saturated lift shows a *short* queue and a completion-based ratio can never exceed 1.0 no matter how
oversubscribed the machine is. The empirical one regresses cycle time against arrival time and fires when
the trend over the run exceeds the mean. The drift detector is knowingly left with conservative false
positives at low trip counts, because every tuning move would make more cells look stable, which is the
wrong direction for that detector.

**Seed variance is now measured rather than asserted.** At the declared configuration, realized inbound
has mean 60.47/h, sd 6.40, range 49.50 to 74.25 — a 40.9% spread. Seed 20261223, the declared `run_seed`
Step B used, returns 53.25/h and is the **4th lowest of 24**. Even in the quietest *stable* cells the
coefficient of variation on lift wait is 0.28 to 0.48. **That retires single-seed reporting for good.**

#### Crossovers, measured

- **The dock never binds at the declared 18 pallets/door-hour, at any demand.** Both ceilings are linear
  in demand, so the ratio is demand-invariant; demand only decides which saturates first, and the lifts
  always do. At 2 cars the lifts saturate at inbound 21.7 pallets/h against the dock's 144, 6.6× apart.
- **At one car, no inbound rate is stable, including zero**, because the pick stream alone exceeds the
  lift ceiling.
- **The declared fleet of 6 sits essentially on the fleet-versus-lift crossover** (6.45 at two cars and a
  realistic load), which is the least informative place a parameter can be.

#### Soft spots the owner should know

1. **The third VRC is synthesis, not data.** Built from the generator's own placement rule, faithfully,
   but it inherits the unresolved door-clustering question — a third car helps as much as it does
   *because* six doors feed one cross node.
2. **The dock queue double-counts.** `pallets_per_door_hour`'s basis already includes a handling cycle
   that the travel model also charges. Every dock wait is an **upper bound**, which is the safe direction:
   it can only make the dock look like it binds sooner, so "the dock does not bind at 18" is strengthened.
3. **`truck_turn_minutes: 45` is still unconsumed**, and eight doors at 45 minutes per 6-pallet truck
   implies a **64 pallets/hour** dock ceiling rather than 144. That would change the answer materially.
   Not modelled, because it is a different claim and needs the owner.
4. **Horizon sensitivity was not executed.** That unstable means double at 16 hours follows from the
   offered load and the drift slope, and the 20.1-hour drain is consistent, but nobody ran it.

### THE SITE IS NOW 2 FLOORS — read this before quoting any earlier number

Changed 2026-12-23 at the owner's direction: *"for now we can set the limit at 2 floors."* Applied,
regenerated, reloaded and re-verified. The 864 floor-3 slots, 62 floor-3 path nodes and 65 edges touching
them were deleted from the database after confirming nothing referenced them and every operational table
was empty. Reversible by restoring the two parameters and reloading.

| | 3 floors (historical) | **2 floors (current)** |
|---|---|---|
| Rack positions | 2,592 | **1,728** |
| Path nodes / edges | 200 / 207 | **138 / 142** |
| `vrc_lift` edges | 4 | **2** (one per car) |
| Mean lift traversals per pallet | 1.000 | **0.500** |
| Lift ceiling | 68.1 pallets/h | **136.2 pallets/h** |
| Dock ceiling at `pallets_per_door_hour: 18` | 144 pallets/h | 144 pallets/h |
| Dock : lift balance | 2.13× | **1.06×** |
| `pallets_per_door_hour` flip point | 8.5 | **17.0** |

**Everything the sweep and Step C measured was measured at 3 floors and is now historical.** Re-run
before quoting. A fresh 8-hour run at 2 floors gives: 377 lift crossings (was 759), lift wait 117.26 s
per trip (was 169.73), aisle wait still 0.00 s with 3 blockings across 7,382 crossings.

#### Two consequences that matter more than the smaller numbers

**1. ~~The site is now balanced to within 6%~~ — OVERTURNED BY STEP E, see the banner at the top of this file. The claim below mixed an inbound ceiling with a total-pallet ceiling; the real figure is about 3.6× out of balance and the flip point is near 7, not 17.** Original text: Lift
capacity is 136.2 pallets/h against a dock capacity of 144. The flip point is `pallets_per_door_hour`
= 17.0 and the declared value is 18, an `ASSUMPTION`. **The site is balanced within 1.06× at a number
nobody has measured, and a 6% error in that one parameter changes which resource binds.** That is the
sharpest version of this project's standing claim it has ever had, and it makes measuring
`pallets_per_door_hour` the single highest-value act available.

**2. The only thing still binding is the door clustering.** Aggregate lift load is a comfortable 69.2%
of capacity — yet VRC2 alone is at **106.5%** while VRC1 sits at 31.9%, because six of the eight dock
doors attach to `F1-XS-A3` and the nearer car from there is always the same one. **At two floors, door
assignment is not merely the cheapest fix, it is the only thing left to fix.** Balance the doors and
nothing in the building binds at the declared demand.

#### A TRAP that two floors creates — do not fall into it

At two floors, "fraction of positions above the ground floor" and "mean lift traversals per pallet" are
**both exactly 0.500**. They coincide. The arithmetic error that made the old 1.41× figure wrong —
reading *fraction above ground* as *lift moves per pallet* — is therefore **invisible at two floors and
produces the right answer by accident.**

It is wrong again the moment a third floor returns, where the readings are 0.667 and 1.000. If anyone
restores floor 3, every lift number must be recomputed from traversals and not from the fraction above
ground. This is written down here because the coincidence is exactly the kind of thing that gets
re-derived confidently and wrongly a month from now.

### The generator now reports parameter CONTRADICTIONS, 2026-12-23

`validate()` has always compared the parameters against the generated geometry. It never compared
parameters against **each other**, so two values implying the same quantity could disagree indefinitely
with nothing noticing. That is the slot-count lesson one level up: *a validator that recomputes rather
than compares is not a validator* becomes *two parameters that imply the same quantity must be compared
to each other.*

`dock_contradictions()` now prints on every run. It currently reports two, both real and both needing
the owner:

```
CONTRADICTION    dock capacity is declared two ways and they disagree by 2.25x
                 pallets_per_door_hour 18 -> 144 pallets/h over 8 doors
                 truck_turn_minutes 45    -> 8.0 pallets/door-hour -> 64 pallets/h
CONTRADICTION    dock face 29.6 m is wider than the 16.8 m of storage it feeds
```

**They are warnings, not failures, and that is deliberate.** Neither side is wrong — they are two
`ASSUMPTION`s that imply different numbers, and failing the run would block every regeneration on a
question only the owner can answer. The generator still exits 0 with them present and still exits 1 on a
genuine parameters-versus-geometry mismatch; both were verified.

The second contradiction is the door-clustering artefact, now stated by the tool itself rather than only
in prose.

### The simulation clock — `db/008`, 2026-12-23

`wrk.v_in_flight` computed `elapsed_fraction` from `now()`. Correct for watching a live system, wrong for
everything else: a renderer tour could not be captured twice, no test could assert a position, and
**shearline could not replay a crash**, because the before and after states would differ for a reason
unrelated to the interruption being studied — which makes the view useless as an oracle exactly when it
is most wanted.

Fixed with a one-row `ops.sim_clock` the view prefers via `COALESCE` and falls past when absent. No
function and no trigger. Single-row by construction: a boolean primary key with a `CHECK` that it is
true admits exactly one row, so a second insert collides on the key.

**The default is deliberately the LIVE behaviour**, not the frozen one. A clock silently stuck at an old
timestamp would make a running system look frozen, which is worse than a demo being non-reproducible.

Proven: with the clock 60 s into a 120 s task the view returns exactly 0.50000 and returns it again on
re-read; at 90 s it returns 0.75000; a second clock row is rejected; deleting the row restores live
behaviour. 25 invariant blocks and 45 tests still pass.

### State at the end of 2026-12-23, and two half-finished things

Everything below was verified by running it, in this order, after the last change:

| Check | Result |
|---|---|
| `tools/generate_site.py` | exit 0, validation clean, 2 contradictions printed |
| `check_invariants.py --offline` | 25 blocks, 0 problems |
| `check_invariants.py --dsn` | 0 violated |
| `dotnet build` | 0 errors, 0 warnings |
| smoke flow | exit 0, three times in a row |
| `-- siting`, `-- travel --hours 8` | exit 0 |
| `dotnet test` | **61 passed**, 0 failed |
| Godot scene, headless | 1,728 slabs, 142 edges |
| All 8 migrations onto an empty database | applied in order, pipeline ran, scratch db dropped |

**Two pieces of work were cut off mid-flight by a session limit and are left in a known state:**

1. **`sim/Archipelago.Tests/SitingTests.cs` is complete and passing.** It landed before the cutoff and
   took the suite from 45 to 61 tests. One of its tests failed on first run and **the failure was
   correct** — see the haversine note below.
2. **`viz/TourDirector.gd` exists, parses, and is NOT wired into `Main.tscn`.** It is a 695-line
   on-rails tour that was never finished or run. It cannot affect the scene, because nothing references
   it. A parse error on an un-inferrable type was fixed so the file is at least valid. **Treat it as a
   draft to finish or delete, not as working code.** The companion change to `SiteRenderer.gd` — reading
   the exaggeration factor and counts from `manifest.json` instead of hardcoding them — **did** land and
   works; the heads-up display now reads its numbers from data.

### A floating-point result that corrects this project's own earlier note

The siting distance function clamps haversine's intermediate term, because that term can exceed 1.0 for
near-antipodal inputs and make `asin(sqrt(a))` return NaN. The test written to prove the clamp is
load-bearing **failed, and it was right to.**

**`a > 1.0` is not sufficient for a NaN.** `sqrt` rounds a one-ulp excess straight back to exactly 1.0,
and `asin(1.0)` is π/2. The term has to exceed 1.0 by **two** ulps before `sqrt` still returns something
out of domain. Measured over 400,000 near-antipodal samples:

| | |
|---|---|
| produced `a > 1.0` | 5.65% |
| produced `sqrt(a) > 1.0`, the actual NaN condition | **0.007%** |

So the hazard is real but roughly 800× rarer than "a exceeds 1" implies, and the earlier note conflated
the two conditions. The clamp stays — 0.007% of a large number is not zero and it costs two comparisons —
but any contract written about it must distinguish the two. Both halves are now pinned by tests.

### ONE WAREHOUSE NOW WORKS, AND THE TEMPLATE INSTANTIATES — 2026-12-23

The owner's call, and it was the right one: *"get one warehouse working then use that solution for the
net series, as we do irl for multi solution."* We had been building network, siting and elevator work
while site-01 was unstable in 24 of 24 seeds — which breaks this project's own gate, that Phase 2 does
not start until Phase 1 runs.

**The site is now stable, and the fix is a task-assignment rule rather than hardware.**
`dotnet run --project Archipelago.Sim -- rules` compares five lift-selection rules over 24 paired seeds:

| rule | worst-car load at declared demand | |
|---|---|---|
| shortest path, first-found tie-break | **1.240** | the default. No steady state |
| shortest path, balanced tie-break | 1.207 | barely helps |
| static zoning | **0.903** | stable, and a stored column |
| least-expected-completion | 0.828 | stable |
| least-queue | **0.795** | stable, best |

**No third lift. No rebuilt dock. A dispatch rule.** `params/site-01.json` now declares
`material_handling.lift_zoning` with the assignment chosen exhaustively over all eight region-to-car
options: A1 and A2 to VRC1, A3 to VRC2. A3 carries six of the eight doors, so it gets a car to itself.

**A test failed and the failure was the finding.** It asserted that a queue-reading rule's answer must
change with fleet size, since deeper queues mean different choices. It does not. The per-trip sequence is
`212121…` at a fleet of 2 and at a fleet of 12. **Least-queue has degenerated to strict alternation**:
with two cars of equal service time, "send it to the shorter queue" always means "send it to the one that
did not just get a job". The rule is not a no-op — it beats the control decisively — but it is
behaviourally a round-robin counter. **So the implementability objection evaporates.** No WMS can read
lift queue depth at dispatch; every WMS can keep a counter. The best rule here is the trivial one. That
holds for two identical cars and is asserted with its limits in `LiftRuleTests`.

**The template instantiates.** `params/site-lop.json` is site-01 with different numbers — one floor, one
aisle module, 12 bays, 3 levels, 144 positions, 2 dock doors, zero VRCs. The same generator produced it
with no special-casing, and a single-floor site correctly emits **zero lift edges**. Both sites now sit in
the same database:

| site | rack | total slots | edges | lifts |
|---|---|---|---|---|
| FID-01 | 1,728 | 1,802 | 142 | 2 |
| LOP-01 | 144 | 168 | 17 | 0 |

All 25 invariant blocks hold across both, which is what `site_id` on every operational table was for. 97
tests pass.

**One thing the second site exposed.** The dock-face-wider-than-storage contradiction reproduces at
LOP-01 at a quarter the scale — 7.4 m of doors against 5.6 m of storage. It is therefore **structural in
the template, not a quirk of site-01**, which is a much stronger argument that the door clustering is a
generator artefact rather than a real building's layout. That question still needs the owner.

### THE NETWORK PAGE HAS A WEATHER LAYER — 2026-12-23 (weather session)

Full write-up in `docs/weather.md`. In short:

- **Weather is scenario input, never ledger data.** `-- weather` reads `loc.site` and `net.leg` read-only
  (the transaction is rolled back) and writes only `out/weather/`. `net.sailing` stays empty: the
  timetable the weather acts on is **derived in memory** from `net.leg.sailings_per_day` and labelled
  `ASSUMPTION`, like the flows, shifts and climber cadence in `params/network-ops.json`.
- **Every threshold is in `params/weather-rules.json`, with a basis.** The sources include the NWS
  marine definitions, COLREGS Rules 6/19/35, the AMS rain bands and OSHA/NOAA 30/30 lightning. Launch
  holds for the climber are adapted from 14 CFR 417 App. G (10 nm / 30 min lightning; thick cloud into
  freezing within 5 nm, used for icing too) and the NASA Artemis II wind limits. Each adaptation is
  stated. The shear proxy is the one rule with no source at all.
- **Overlapping cells take the worst effect, never the sum.** That is tested by exact equality, as are
  the other three cases the brief named: a cell that covers nothing, fog over one leg, and the lightning
  hold on the climber (+70 min exactly).
- **What the presets found.** Fog delays the most sailings (22 of 192, 4 cancelled) and moves the item
  to orbit by **0 min**. The Pacific front and the Fidalgo thunderstorm each cost the day-0 item **24 h**,
  and in both cases through a missed **1-a-day charter** or a **farm shift boundary**, never the climber.
  A held climber recovers in hours. The cadence worth sourcing first is the charters'.
- **The page.** Place, drag and resize cells on the chart, with drift and a growing or shrinking radius.
  A scrub on the network clock and a live preview of what is slowed and why come from the same rules file.
  The impact panel shows **only the simulation's numbers**, and a fingerprint both sides compute
  identically flags it as stale the moment the cells change. `#wx=pacific-front&t=D0-08:30` deep-links a
  moment.

- **Later the same day:** cells can **come and go** (`bursts`, seeded spells cut the same way in C# and
  the page, and checked equal for all 7 Pacific-front cells). The Pacific front preset is now showery,
  with returns on D1 and D2: still +24 h to orbit, through the same missed charter, and 14 held ops. The
  **chart is a 3D plane**: drag to orbit, shift-drag to pan, wheel to zoom, and the pointer is
  unprojected so weather editing works tilted. See `docs/weather.md`.

- **Then: Sinclair and Cypress sail straight to Guemes** (owner's request). `db/012_direct_to_guemes.sql`
  adds `CHTR-CYP-GUE` (4.886 km) and `CHTR-SIN-GUE` (7.123 km) and retires `CHTR-CYP-FID` and
  `CHTR-SIN-FID`; nothing referenced them. The tracks come from the new `tools/route_legs.py`: the same
  A* as `geography.py`, run over the rings already in `geography.json` because the OSM cache is not on
  disk. A positive control re-routed the two retired legs and `CHTR-BUR-FID` to within 0.6% of their
  stored tracks. Use `py -3.11` for it, the interpreter with Pillow. The ore and drilled-product flows
  now land at the Guemes west shore, truck 6 min to the works and are received there. The page's baked
  legs were re-baked from the live `net.leg`; the old copy predated `db/011`. Weather re-run: fog and
  front are unchanged, and the storm has 6 held ops (+1, the new Guemes yard). The page gained a
  **`Resources` layer**: what each load is, how much is collected, and its trip to the terminal, all
  from the simulation's flows. `video/story0_origins.py` still draws the old Fidalgo legs; it is a
  rendered film and was not re-rendered.

- **Then: the flows rebuilt** (owner's request, 2026-12-23). Drilling on Sinclair, Cypress and Burrows;
  mining on Decatur, Center, Obstruction, Blakely and Waldron (the islands with no product; no site
  added); San Juan farms only, on four plots, each a step `"at"` position. `db/013_burrows_flounder_bay.sql`
  lands the Burrows charter at Flounder Bay (Skyline Marine Center), and the load
  trucks on to the county landing. `db/014_burrows_west_landing.sql` then moved the Burrows landing to
  the island's west point by the lighthouse (the old point, called a centroid in 009, sat on the
  north-east horn in Burrows Pass), so the boat sails 2.536 km round the north shore. `db/015_flounder_bay_channel.sql`: a sand spit closes Flounder Bay off from Burrows Bay, so the
  track now keeps south of the spit, rounds its free east end and runs up the basin to Skyline (4.139 km).
  Past the bay entrance it is hand-traced from the OSM coastline (Overpass, 2026-12-23), because the 75 m
  mask cannot resolve the channel; the route's basis says so. Then two page features: an `Elevator`
  checkbox (a perpendicular parabola tether at the Fidalgo base, climber on the simulated departures) and
  a WMS panel in the right-hand column when a warehouse is clicked (procedures, ledger moves verified as
  they post, books at the instant, oracles). `tools/route_legs.py` gained `@LAT,LON,NAME` landing overrides and
  `--dump LAT,LON` (prints the water mask; the inner marina basin is sealed at 75 m). The sim honours
  `"at"` on steps and site activities (`WeatherSchedule.cs`, `WeatherRun.cs`). Re-run: fog 21/192 +0,
  front 4/192 +18 h, storm 3/192 (2 cancelled) +18 h; the item's plan is now the D1 08:00 climber
  because ore via Lopez lands at 18:12. 112 tests pass, 0 invariants violated. The page: one token per
  resource per place with pips, per-resource cards, producing-site glyphs, farm plots, upright labels
  with collision culling when turned, `#view=` in the hash. Four critique agents reviewed the visuals;
  their advice is summarised in the conversation, not yet acted on beyond these.

**Verified:** `dotnet test` **112 passed** (104 + 8 `WeatherTests`); `check_invariants.py --dsn` **0
violated**; `-- timeline` still rolls back clean. The page was rendered headless in Chrome in both
themes; its fingerprint equals the C# one for every preset, and synthetic pointer events placed, flagged
and moved a cell.

**Environment trap on this desktop.** If VS Code was started before the user-level variables were set,
its shells do not have `ARCHIPELAGO_DSN`. 77 tests then fail with "ARCHIPELAGO_DSN is not set", and
`check_invariants.py` reports `psycopg not installed`, because psycopg cannot find libpq without
`C:\Program Files\PostgreSQL\16\bin` on PATH. Restart the editor, or read the variable from the user
registry. Use `py -3.14`; the bare `python` on PATH is a different interpreter.

### THE DRILL-DOWN FOLLOWS ONE LOT THROUGH ITS PROCEDURES — 2026-12-23 (later session)

Full write-up in `docs/site-drilldown.md`, section *Following one lot*. In short:

- **The chain had no clock.** `procedure_chain`, `ledger` and `lineage` carried no time and no route, and
  their `wq_id`s were not in `tasks`. So `TimelineRun.cs` now drives the chain's own five forklift moves
  through **the same scheduler run** as the background, re-running once per dependency. Earlier trips
  must come out bit-identical, the exporter checks this, and a new test,
  `A_trip_added_later_does_not_move_anything_before_it`, states it. Each trip is joined to its ledger
  rows on `wq_id`, its `wrk.work_q` row is stamped with the model's instants, and `wrk.v_in_flight` is
  probed at each trip's last-edge entry. Exported as the new `follow` section, which is additive. The
  contract string is unchanged.
- **The page** (`viz-macro/index.html`) has a lot picker, ◀ Step / Play / Step ▶, the arrow keys and a
  new scrub with numbered step ticks. **There was no scrub before, despite the brief.** It also has a
  numbered caption, the lot in `--follow` (an alias of `--basis-straight`) with other traffic dimmed,
  a floor that follows the load through the lift hop, and the kit drawn as parents feeding the child
  from `prov.lineage`. Times that aren't in the data are printed as such: the trailer instant is
  *chosen* (`--follow-at`), the kit's 600 s is params' `ASSUMPTION`, ship has no duration, and origin
  has no time.
- **Cost:** `tasks` is now the background as perturbed by the followed lot. Six trips moved at each
  site, all after the followed arrival. At FID-01, VRC1 load went from 0.601 to 0.655. No `travel` or
  `sweep` figure is affected.
- **Also fixed:** opening a no-warehouse site and then a real one left no plan to draw into.
- **Seen, not designed:** at FID-01 the RAW-COMP putaway waits **103 s for VRC1** behind the RAW-ALLOY
  putaway from the same instant, because static zoning sends all of A1 to one car.
- Verified: invariants 25 blocks / 0 violated, **104 tests passed**, both exports reconcile at 0.000000 s
  with nothing persisted, followed-lot probe disagreement 2.7e-6. The page was driven in headless Chrome
  over CDP for both sites and both themes, with no script errors.
- **Shell gotcha on this desktop:** a VS Code terminal opened before the user-level variables were set
  has no `ARCHIPELAGO_DSN` (76 tests fail on "not set") and no PostgreSQL `bin` on PATH (psycopg can't
  find libpq, and `check_invariants.py` says "psycopg not installed"). Restart VS Code, or export both.
- **Not done:** the video files are still uncommitted, as before. `viz-macro/index.html` also gained a
  concept-video card (`.story` section) from another writer during this session; it was left as found.

### THE NETWORK CHART IS INTERACTIVE — clicking a site opens its warehouse, 2026-12-23

Full write-up in `docs/site-drilldown.md`. The short version for a fresh session:

**The decision the task turned on: option 2, the event log. Nothing commits.** `-- timeline` runs the real
operations and the real travel model inside one transaction, exports `out/<site>/timeline.json`, and rolls
back; it then re-counts the operational tables **on a fresh connection** to prove it. There is no
`--commit` flag at all, and that absence is the decision. The rollback-always discipline is why every
number here is reproducible, and a committed run would also have needed a run identity and a clean way to
drop one, neither of which exists. The cost — the page replays a capture rather than reading live rows —
is what the vessels already do.

**`db/008`'s `ops.sim_clock` is used as a check, not a convenience.** The exporter stages the model's own
schedule into `wrk.work_q`, sets the clock to three instants, lets one `UPDATE` keyed on the clock decide
which rows are in flight, and reads `wrk.v_in_flight` back. The page recomputes `elapsed_fraction` for
every probed row and **prints the worst disagreement on screen**: 15 rows compared, worst 4.9e-6, which is
the stored precision of `numeric(6,5)` and nothing else.

**The drill-down is a 2D plan in the page, not the Godot scene.** The page is the artifact that exists,
Godot cannot be embedded in it, `viz/` still draws no rack structure, and a plan is the right projection
for a flow across a floor. Rack level shows as fill depth instead: one plan cell is one (floor, aisle,
side, bay, position) and the levels above it stack into its opacity. `viz/` is still the interior
renderer; this is a cheaper view of the same data.

**`Queues.cs` gained `Job.Trace`, opt-in and null by default.** `wrk.work_q` has one `duration_s` and a
trip has four durations worth distinguishing, so a renderer handed only the total has to invent a
distribution of the waits in order to place a truck. The trace records where the time actually went, and
a gap between one pass leaving an edge and the next entering one is the truck standing still in a queue.
**The first test is the one that earns the instrument**: a traced run and an untraced run are compared
field by field by exact equality, not a tolerance. `travel --hours 8` still reports VRC2 at 106.5% and 3
aisle blockings in 7,382 crossings, so nothing moved.

**Verified by running it, in this order:**

| Check | Result |
|---|---|
| `dotnet build` | 0 errors, 0 warnings |
| `dotnet test` | **103 passed**, 0 failed (was 97; `TimelineTests` adds 6) |
| smoke run, `travel --hours 8` | exit 0, published figures unchanged |
| `check_invariants.py --dsn` | 25 blocks, **0 violated** |
| `-- timeline` on both sites | exit 0; trace residuals **0.000000 s** over 2,557 edge passes; after rollback `wrk.work_q` 0, `inv.movement` 0, `prov.lineage` 0, `ops.sim_clock` 0 |
| page rendered headless in Edge, `#site=FID-01`, `#site=LOP-01`, `#site=ORC-01` | plan, forklifts, feed and counters all populate; the unmodelled site explains itself |
| 400-sample independent replay of both exports | every route chains, every position inside the slot-master bbox, **peak concurrent trips 6 = the declared fleet** |

**Three things worth knowing before touching it.**

1. **The schema corrected the procedure chain mid-write.** Shipping the kit straight off the kitting
   position was rejected by `shp.outbound_line`'s `shipped_within_picked` CHECK, and rightly: kitting
   produces stock, it does not allocate it to an order. The chain is now receive → putaway → pick → kit →
   **pick** → ship → BOL.
2. **One state in the plan is not an event, and it is labelled.** The window's picks come out of slots the
   window never filled, so the opening stock is taken to be exactly the set of slots the window picks
   from. Drawing from empty made every pick a withdrawal from nothing. `ASSUMPTION`, stated on screen.
3. **Two complete files that had never been reachable are now wired into `Program.cs`** — `-- batch`
   (`BatchRun`) and `-- provenance` (`ProvenanceDemo`) — and `Archipelago.Sim.csproj` now has
   `InternalsVisibleTo("Archipelago.Tests")`, which closes the gap `Batch.cs` documented and worked
   around.

### Siting — Product D, built 2026-12-23. See `docs/siting.md`.

`dotnet run --project Archipelago.Sim -- siting` and `-- siting --sweep-share`. New `plan` schema in
`db/006`, terminal traffic shares in `db/007`, invariants PLAN-01/02/03.

**The incumbent finally has a coordinate.** It had none until today, and the entire defended
binding-constraint finding was produced without one, which measures how little position mattered to that
question. The position is an `ASSUMPTION`, unverified, chosen deliberately mid-corridor so it does not
bias candidates. **Replace it with a real parcel before quoting anything outside the project.**

**Siting moves drayage and provably cannot move throughput.** The generator reads one parameters file,
that file had no coordinate at all, so the slot master, path graph, lift capacities and door count are
functions of inputs that cannot see where the building is. The empirical test of regenerating at two
coordinates and diffing is impossible rather than merely unrun — there is no coordinate to vary — which
makes the structural argument the stronger one.

**Two findings from running it.**

1. **Drayage does not discriminate along the Anacortes corridor.** For two terminals, the sum of
   distances is minimised along the entire segment between them, so the five kilometres between Ship
   Harbor and the county landing is a *ridge* of equally good sites, not a peak. Terminal-adjacency buys
   0.1%, because parking beside one terminal lengthens the trip to the other.
2. **The terminal traffic split decides the answer and sits on its own tipping point.** The winner flips
   between a state-ferry share of 0.45 and 0.50; the declared value is 0.50. Under that split siting is
   worth 0.1%; under any lopsided split it is worth 75–93%. **The highest-value measurement here is not a
   distance, it is a count of pallet movements by terminal.** Nobody has counted. The README's own flow,
   with the Guemes crossing carrying manufacturing in both directions, argues the share is below 0.5,
   which puts the answer at the opposite end of town from intuition.

### Step E — run it, then write part 4 (one session)

- Run eight simulated hours at the Step B demand. Export lift waits, aisle waits, dock occupancy.
- Write `docs/phase1-findings.md`, one page: what the run showed that nobody designed in. If nothing
  surprised, say so and say which parameter to move next. That page is the gate.

**Read this before running it.** Step C already produced the raw material, and three things constrain
what Step E may claim:

1. **One 8-hour run of one seed cannot measure a mean.** Step B measured an 11% swing from Poisson
   variance alone with nothing wrong. Run many seeds and report the spread, or run far longer.
2. **The system is unstable at these parameters**, because one lift is oversubscribed. Its queue grows
   linearly, so every mean wait is a function of the horizon, not a steady-state value. The lift-to-aisle
   *ratio* is robust; the absolute waits are not. Say which is which.
3. **Settle the door-assignment question first** (above). The headline finding currently rests on an
   undeclared modelling choice in the generator.

### Step F — forklifts in the renderer (after E, not before)

- `wrk.v_in_flight` already has `elapsed_fraction`. Poll it from GDScript; a forklift is one `BoxMesh`
  at `lerp(from_slot.pos, to_slot.pos, elapsed_fraction)`. Nothing else.

**Known trap for a smaller model:** `MultiMesh.get_instance_transform()` returns zeros under
`--headless`. That is the dummy rendering server, not a bug. Do not spend a session on it.

## Phase 1 findings so far, both falsifiable by the simulation

**Inter-floor transport binds before the dock — by about 2.1×, NOT the 1.41× published earlier. See the correction below; the old figure counted a floor-3 pallet as one lift move when it is two.** Historical text follows: 67% of positions are above the ground floor;
two VRCs at 95s cycle and 92% availability supply 68.1 pallets/hour against 96.0 demanded. **But the
crossover is at 12.8 pallets/door-hour and `pallets_per_door_hour: 18` is an `ASSUMPTION`** — below that
the dock binds instead. The real statement is that the site is balanced within a factor of 1.4 at a number
nobody has measured. Two cheap fixes to test: a third VRC, or velocity-based slotting so fewer putaways
need a lift — which is currently a *deferred* feature, so if it resolves the binding constraint the
roadmap reorders.

**Aisle congestion is an uncounted candidate.** Single-width aisles mean two forklifts cannot share a
segment. This may bind before the lifts do, which would make the 1.41× finding wrong.

## Two bugs already found this way — the pattern is worth repeating

1. **The parameters said `aisles_per_floor: 6` without saying whether that counted aisle modules or rack
   faces.** The generator read modules and emitted 5,184 slots against a declared 2,592 — and the validator
   missed it, because it recomputed the expected count using the same assumption the generator had made. It
   now checks against the *declared* total. **A validator that recomputes rather than compares is not a
   validator.**
2. **PostgreSQL treats NULLs as distinct in unique constraints; SQL Server treats them as equal.** The
   grain constraint ported verbatim, so `GRAIN-01` was silently unenforced for loose stock — `hu_id` and
   `lot_code` both NULL, which is the *common* case. Fixed with `UNIQUE NULLS NOT DISTINCT` (needs PG 15+).
   `rcv.receipt.idem_key` and `shp.shipment.bol_number` keep NULLs-distinct deliberately and are annotated;
   do not "fix" them.

## Open questions that need the owner, not a guess

> **Two were answered on 2026-12-23 and are struck from the list below:**
>
> - *Which dock parameter is real?* — **the industry standard.** They describe different parts of one
>   turn and reconcile exactly at six pallets a trailer. The effective door capacity is **8/door-hour**.
>   Measured consequence: the dock becomes the binding constraint, 8 of 8 seeds. See the findings addendum.
> - *Does a forklift ride the lift or hand off at it?* — **hands off.** **Not yet modelled**, and that
>   is the top of the next list, because it is a scheduler change that invalidates every published fleet
>   number.
>
> Still open and still needing the owner: **the dock door clustering** (six of eight doors on one cross
> node, reproducing at LOP-01 at a quarter scale, so structural in the template), and **whether `Ship` is
> a CONS-01 exemption**. The drill-down now draws the clustering rather than describing it — the plan's
> bounding box is 29.6 m of dock face against 16.8 m of storage.

1. **Ferry parameters are entirely unsourced.** WSF serves Lopez, Shaw, Orcas and San Juan from Anacortes;
   the Guemes crossing is Skagit County, short and small-capacity. Vessel capacities, sailing counts,
   crossing times and cancellation rates are all Phase 2 inputs, none are in the parameters file yet, and
   `net.leg.is_verified` defaults to false so an unsourced number cannot silently become a result.
2. **Which non-ferry islands are in scope.** The brief names Sinclair, Burrows, Waldron, Blakely, Cypress,
   Decatur, Center, Obstruction and says to use judgment on the rest. Judgment not yet applied.
3. **The 14-month payback is to be derived, not asserted.** No cost model exists. Expect it to be
   parameter-dominated given how much is an assumption, and say so — a payback that only works at one
   specific input is a finding, not a result.

## Sibling projects, for context only

- `../wms-reference/` — the SQL Server project this forked from. Its `spec/SPEC-10-functional-coverage.md`
  is the functional checklist archipelago's coverage was measured against. Do not edit it from here.
- `../shearline/` — the .NET crash-and-retry harness this is eventually the system under test for. Read
  `../shearline` only if wiring that up; the invariant `scope` field already encodes what it needs.


### EVERY WAREHOUSE RUNS ITS OWN CHAIN; GUEMES TAPS CASKS AND HAS A FACTORY — 2026-12-23

- **Per-site chains.** `params/site-*.json` may declare a `chain` block (`docs/site-chain.md`);
  `-- timeline --site X` runs it (sim `SiteChain.cs`) in place of the legacy FAB-TANK kit. All six
  warehouses now have one and a timeline: GUE-01, FID-01, LOP-01, SJI-01, ORC-01, SHW-01. Every run:
  oracles PROV-01/PROV-02/LEDG-01 at 0, nothing persisted after rollback.
- **GUE-01.** `params/site-gue.json`: one floor, 3 doors, and a `factory` block (six cells beyond the
  north end of the rack: TAP, BLEND, LEACH, SMELT, FORGE, ASSY; zone FACTORY, zone_type repack,
  path-node kind kitting). The chain taps 120 L and 60 L off two 200 L casks (the rest stays on tap,
  on the books), cuts the draw 1 : 1.5 with diluent, leaches 2% key minerals from 1,500 kg of crop,
  smelts ore to ingot at 70%, processes ingots with the concentrate into billet and assembles the
  product with the blend. Items and the litre unit: `db/016`. Yard items: `db/017`. New yard
  geometry: `params/site-sji.json`, `site-orc.json`, `site-shw.json`.
- **Generator.** `tools/generate_site.py` emits the factory cells; `load_site.py` adds the FACTORY
  zone; every rack-slot filter now excludes FACTORY.
- **Page.** The WMS panel shows each site's own procedures with what each verifies; the floor plan
  draws the factory hall; the lot follow labels tap/dilute/... steps. The network card and "Read
  this before you trust the picture" moved to the bottom of the page; the WMS column only exists
  while a site is open, otherwise the chart is full width. Orbit drag no longer triggers the
  browser's image drag (the no-drop cursor), is damped with a little momentum, and tilt stops at
  68 degrees with soft resistance.
- **ORC-02, the N0RD compound** (owner's name): a second warehouse on Orcas, north near Eastsound
  (position ASSUMPTION), `params/site-n0rd.json`. It receives and holds 20 L of the works' OIL-BLEND,
  released only after 36 finished GUE-PRODUCT ("dozens", owner). It is not an elevator leg; the
  elevator is unchanged.
- **Black helicopters (recharge flights).** `params/network-ops.json` `helicopter`: after every 3rd
  HIGH-ENERGY period (DERIVED on the page from the simulated flows: >= 8 loads working at once for
  >= 20 min; the three weather runs show 4-7 such periods), a black helicopter flies Anacortes
  Airport -> N0RD compound (29 km, 8 min), transfers 4 clients, sits 45 min and draws a 2 L
  demonstration of the compound's oil blend. Drawn on the chart and listed under Resources in
  motion. People, not loads: nothing is fed back into the simulation or the ledger.
- **Next brief:** `PROMPT-next-orcas-elevator-leg.md` (Delft 2015 / Haber 1910 thesis applied to
  logistics, the Orcas "N0RD compound" as a second elevator leg). Its open questions need the owner.
