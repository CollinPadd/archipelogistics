# The site drill-down — clicking a site opens its warehouse

Built 2026-12-23. Before this, `viz-macro/index.html` animated vessels between sites and a site was an
inert dot. A site is now a target: clicking it opens a plan of that building in true metres with its
receive, putaway, pick and ship work running underneath, on the same clock as the vessels.

Two files are new, one subcommand is new, one shared file gained an opt-in instrument:

| Path | What it is |
|---|---|
| `sim/Archipelago.Sim/TimelineRun.cs` | the export. `-- timeline` writes `out/<site>/timeline.json` |
| `sim/Archipelago.Tests/TimelineTests.cs` | 6 tests, the first of which is the one that earns the instrument |
| `viz-macro/index.html` | the drill-down panel, the 2D plan and the replay |
| `sim/Archipelago.Sim/Queues.cs` | `Job.Trace`, opt-in, null by default |

---

## THE DECISION: option 2, the event log. Nothing commits.

The task came with two options and the owner had not been asked. **Option 2 was chosen: the run stays
in a transaction and exports a JSON timeline on its way through.** `TimelineRun` has **no `--commit`
flag at all** — not a defaulted one, none — and that absence is the decision expressed in code.

Why, plainly:

1. **The rollback-always discipline is load-bearing, and a page is not worth spending it on.** Every
   number this project publishes is reproducible because no run leaves state behind. A committed named
   run buys genuine rows that invariants can be checked against; but the invariants can already be
   checked against the run *inside* the transaction, which is what the export does — PROV-01, PROV-02 and
   LEDG-01 are all run against the staged state before the rollback and their violation counts are in the
   file.
2. **A committed run needs a run identity and a clean way to drop one, and neither exists.** That is a
   migration, a retention rule and a "which run am I looking at" question on every operational table. It
   is a real feature and it was not the thing being asked for.
3. **The page already replays a capture.** The vessels are a replay of crossing times. A site drill-down
   that replays a captured window is the same artifact doing the same thing, not a new kind of claim.

**What this costs, stated rather than hidden:** the page shows a capture, not live rows. If the database
changes, the page does not, until `-- timeline` is run again. The export carries `generated_utc` and the
page prints the file it is replaying, so a stale capture is visible rather than silent.

---

## What makes the capture reproducible: `db/008`

`ops.sim_clock` is the reason either option works at all, and it is used here as more than a convenience.

The exporter stages the travel model's own schedule into `wrk.work_q` as real rows, then, at three
instants inside the window, sets the clock and lets **one `UPDATE` keyed on the clock** decide which rows
are in flight:

```sql
UPDATE wrk.work_q SET status = CASE
    WHEN started_utc <= @t AND started_utc + (duration_s * interval '1 second') > @t
    THEN 'in_progress' ELSE 'complete' END
 WHERE site_id = @s
```

and reads `wrk.v_in_flight` back. Nothing is hand-picked; the in-flight set at each instant is whatever
the stored times say it is. Those reads are exported as `probes`.

**The page then marks its own homework against them and prints the result on screen.** It recomputes
`elapsed_fraction` for every probed row from the same stored integers and reports the worst
disagreement. On the current FID-01 export: **15 in-flight rows compared across 3 probes, worst
disagreement 4.9e-6** — `elapsed_fraction` is `numeric(6,5)`, so that is the stored precision and nothing
else. The render is falsifiable rather than merely plausible.

One honest limit is printed with it: `wrk.v_in_flight` interpolates a **straight line between two slots**.
The plan draws the **routed path over `loc.path_edge`**, which the view does not model. What the probe
checks is the clock arithmetic, which is the part they share.

---

## Why the drill-down is a 2D plan in the page and not the Godot scene

The brief left this open and the answer is the plan view, for three reasons that are about the artifact
and not about taste:

- **The page is the thing that exists.** It is served, it is one file, it has a clock and a theme. A
  Godot scene cannot be embedded in it, so choosing Godot means the chart opens into nothing and a
  separate executable is the drill-down.
- **`viz/` draws pallet positions and no rack structure**, which is why it reads as slabs in a void. The
  owner said so and was right. `viz/Structure.gd` is a first attempt that is still not wired in, and
  `viz/TourDirector.gd` is 695 lines that have never run. A 3D scene that is not yet legible loses to a
  2D plan driven by real rows.
- **A plan is the right projection for this question.** Receive, putaway, pick and ship are a flow
  across a floor. The thing the third dimension adds here is rack level, and level is shown instead as
  fill depth: one plan cell is one (floor, aisle, side, bay, position), and the levels above it stack
  into that cell's opacity.

`viz/` is not abandoned. It remains the interior renderer; this is a different and much cheaper view of
the same data.

---

## The two feeds, which are labelled and not blended

The export keeps them in separate arrays, because they come from parts of the system that genuinely
cannot see each other:

| Array | Source | What it cannot do |
|---|---|---|
| `tasks` | the travel model: real routes over `loc.path_edge`, real queueing at the cars and the doors, under the lift rule `params` declares | writes no ledger row. A pallet crossing a floor is not a quantity change, by design |
| `ledger`, `lineage` | the real operations against the real schema — receipt, putaway, pick, kit_consume, kit_produce, ship | computes no path. The operations have no idea where anything is |

The page says which is which: the plan and the live feed are the travel model; the panel headed *"The
procedures, as one real transaction"* is the operations, and lists the tran types actually present.

**The schema corrected the procedure chain while it was being written.** The first draft shipped the kit
straight off the kitting position, and `shp.outbound_line`'s `shipped_within_picked` CHECK rejected it.
It was right to: kitting produces stock, it does not allocate it to an order, so a finished good has to
be *picked* to a shipping lane before it can load. The chain is now receive → putaway → pick → kit →
**pick** → ship → BOL, which is one more pick and one more lineage edge than the shorter version, and it
is right rather than merely shorter.

---

## The trace, and the test that earns it

`wrk.work_q` has one `duration_s` and a trip has four durations worth distinguishing. A renderer handed
only the total has to **invent a distribution of the waits along the route** in order to place a truck.

So `Job.Trace` was added to `Queues.cs`: an opt-in list of `EdgePass(edgeIndex, from, to, kind, enter,
exit, queued)`. It is null unless a caller creates one, nothing in the scheduler reads it back, and the
only branch on it is a null-conditional `Add`. **A gap between one pass's exit and the next pass's enter
is the truck standing still in a queue**, which is exactly what the plan has to draw.

Instrumenting a model whose figures are already published needs an argument, so the first test is it:

> `Tracing_does_not_move_a_single_number` — a traced run and an untraced run are compared field by field
> on every completed trip, by **exact equality, not a tolerance**. A tolerance would hide the drift it
> exists to catch.

The other five are properties of the trace as a description of time: every driven edge traced once and in
order; the trace reconciling to the task duration *and* to the waits the servers charged independently;
only `vrc_lift` and exclusive `aisle` edges ever queued for; a lift edge being the only edge that changes
floor (a positive control for the page's floor logic — any other floor-spanning edge would teleport a
forklift between decks and nothing on screen would look wrong); and never more trips in flight than there
are trucks.

**Suite: 103 passed, 0 failed.** The exporter re-checks the same identities on every run and exits 1 if
they fail; on the current FID-01 export the drop-handling residual and the queue-wait residual are both
**0.000000 s over 2,557 edge passes**.

And the published figures did not move: `travel --hours 8` still reports VRC2 at 106.5 %, 3 aisle
blockings in 7,382 crossings, and 198 with an unbounded fleet.

---

## What the plan draws, and the one convention in it

Geometry is `loc.slot` and `loc.path_node`, in **true metres**. `px_m/py_m/pz_m` are not read by the
exporter and are not in the file.

The slot master carries positions and **no shapes**, so a plan has to supply one extent. Both extents
used are *measured off the positions themselves* and printed under the drawing:

- cell width = the minimum gap between distinct x of one rack face → **1.200 m** at FID-01, the pallet pitch
- cell height = the minimum gap between distinct rack y → **1.100 m**, the face-to-face spacing across a module

The caption says what that means: *the slot master carries no rack depth, so the cell is a drawing
convention and not a footprint.* The scale bar's length is chosen from the extent and labelled with the
number it actually is, never a rounded one.

**One state in the plan is not an event, and it is labelled.** The window's pick stream takes pallets out
of rack slots the window never filled — it assumes the building was already holding stock, which is what
a real shift does. Drawing from an empty rack made every pick a withdrawal from nothing and the count
went negative. So the opening state is taken to be exactly the set of slots this window picks from, and
the facts panel says so and calls it an `ASSUMPTION`.

### What it shows that was not designed into it

The dock face is **29.6 m** of doors against **16.8 m** of storage, so the plan's own bounding box is
taller than its racks and six of the eight doors sit beyond the last aisle module. **Open question 1 — is
the dock door clustering real or a generator artefact — is now visible rather than described.** It is
still the least-settled thing in the project.

---

## Sites that have no warehouse

Fourteen sites are on the chart; two have an interior. Clicking any of the other twelve says so
precisely rather than opening an empty panel: they are network nodes, `loc.site` gives them a coordinate
and `net.leg` gives them sailings, and there is no slot master, no path graph and no operations
underneath. The panel names what would give one — a parameters file, then `generate_site.py`,
`load_site.py` and the generated `load.sql`, with `params/site-lop.json` as the worked example.

LOP-01 is the proof that the whole path generalises: one floor, **zero lift cars**, 144 rack positions,
48 plan cells, and the same exporter and the same renderer with no special-casing anywhere.

---

## Running it

```
set ARCHIPELAGO_DSN=postgresql://postgres:archipelago-dev@127.0.0.1:5433/archipelago
dotnet run --project sim/Archipelago.Sim -- timeline                      # FID-01, declared params, 2 h
dotnet run --project sim/Archipelago.Sim -- timeline --site LOP-01        # the one-floor site
python -m http.server 8732 --directory <repo>                             # then /viz-macro/index.html
```

`--site` finds the parameters file by **reading `site.site_id` out of every `params/*.json`**, so a third
site needs no change here. Other flags: `--hours`, `--seed`, `--inbound`, `--pph`, `--params`, `--out`.
Every demand override is applied in memory with `SiteParams with`; `params/*.json` is never written.

`#site=FID-01` in the address opens a site directly, and Escape closes it. The site replay runs on the
**same clock as the vessels**, so the existing speed buttons and pause apply to both.

Two other complete files that had never been reachable were wired into `Program.cs` at the same time,
both of which carried a comment asking for it: `-- batch` (`BatchRun`) and `-- provenance`
(`ProvenanceDemo`).

---

## Export contract — `archipelago.site-timeline/1`

| Key | Contents |
|---|---|
| `site`, `run` | the site as loaded and every parameter the run computed with, including the realized inbound rate against the declared one |
| `stats` | trip counts, mean waits, and **every server measured by kind** against the span the run occupied |
| `geometry` | `bbox_m`, `slots`, `nodes`, `edges`, each positional with its column order declared in `*_columns` so the page reads the order rather than assuming it |
| `tasks` | per trip: slots, car, the four waits, the node `route`, and the `passes` |
| `procedure_chain`, `ledger`, `lineage` | the real transaction |
| `probes` | what `wrk.v_in_flight` returned at each clock instant |
| `notes` | seven of them, including every `ASSUMPTION` the file carries. The page prints all of them verbatim |

`committed: false` and `rolled_back: true` are in the document because a consumer should not have to
trust the filename for that.
