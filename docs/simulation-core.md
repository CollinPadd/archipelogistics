# The simulation core — Steps A and B

> **Note added 2026-12-23.** The inter-floor arithmetic this
> project carried from day one was wrong: it counted a floor-3 pallet as one lift move when it is two.
> The corrected figures are in `README.md` and `HANDOFF.md`. Nothing in *this* file depended on it.

Written 2026-12-23, the day the first operation executed. This records the decisions that had to be made
to get there, because several of them were not in the plan and a future session must not re-litigate them
from scratch.

---

## What exists

| Path | What it is |
|---|---|
| `sim/Archipelago.Sim/Core.cs` | Connection plumbing, the transaction helper, **the interruption seam**, idempotency, and the ledger primitives |
| `sim/Archipelago.Sim/Operations.cs` | The six operations, in flow order |
| `sim/Archipelago.Sim/Support.cs` | Scaffolding that is explicitly *not* an operation |
| `sim/Archipelago.Sim/Arrivals.cs` | Parameters projection and the seeded Poisson arrival process |
| `sim/Archipelago.Sim/Program.cs` | The smoke run: the flow once, then replayed with the same keys |
| `db/002_ops_idempotency.sql` | `ops.idempotency` — the one table Step A could not proceed without |
| `db/003_seed_ref.sql` | Clients, units, items and reason codes |

Run it:

```
set ARCHIPELAGO_DSN=postgresql://postgres:archipelago-dev@127.0.0.1:5433/archipelago
dotnet run --project sim/Archipelago.Sim
```

It rolls back by default. Pass `--commit` to keep the result.

---

## Six decisions the plan did not anticipate

### 1. The target framework is `net10.0`, not `net8.0`

The plan said .NET 8. Only the .NET 10 runtime is installed here, and more decisively, `../shearline`
targets `net10.0` in all five of its project files. A `net8.0` project cannot reference a `net10.0`
library, so building to the letter of the plan would have produced something that compiles today and can
never be wired to the harness, which is the one thing this project exists for.

### 2. `ops.idempotency` had to be created

`001_schema.sql` has exactly one idempotency mechanism: `rcv.receipt.idem_key`. That covers receiving.
The other five operations had nowhere to record a key, and IDEM-02 is not scoped to receipts.

The alternative was to infer "have I done this already?" from the operational rows, which is exactly the
snapshot reasoning the project's own invariants say cannot work. Two receipts of 40 are indistinguishable
from one receipt of 80. The key has to be recorded explicitly or the question is unanswerable.

The table stores the **first result**, not just the fact that the key was seen, because the contract is
that a replay returns the first result. A caller that gets a different answer on a replay cannot tell a
replay from a new operation.

### 3. Dock and staging slots had to exist before anything could be received

`inv.stored_item.slot_id` is `NOT NULL` and references `loc.slot`. The generator emitted only rack
positions (2,592 at the time, 1,728 since the site went to two floors), so there was physically nowhere
for a receipt to land, even though the aisle graph had carried `DOCK-nn` and `STG-nn` nodes since the
first run.

The fix is in `tools/generate_site.py`, which is the right place: these are derived from
`dock.dock_doors`, `staging.lanes` and `staging.pallets_per_lane`, at the same coordinates as the matching
graph nodes. They are emitted to a **separate file**, `operational_slots.csv`, so that:

- `slots.csv` stays exactly the declared rack total (2,592 then, 1,728 now) and the validator is untouched.
- The renderer, which reads `slots.csv`, still draws pallet positions and only pallet positions.
- `loc.slot` holds all 2,666, because the WMS does need to address a dock door.

**Address space.** `loc.slot` requires `aisle >= 1`, `bay >= 1`, `lvl >= 1`, `side IN ('L','R')` and
uniqueness across the whole component tuple. A dock door has no meaningful rack address, so it gets a
degenerate one that cannot collide: aisle 90 for the dock, 91 to 96 for staging lanes, against rack aisles
1 to 3. That is a compromise forced by the slot master being one table, and it beats a nullable rack
address that every query would then special-case.

### 4. The on-hand row is created at zero, then the ledger, then the quantity

The plan says ledger first, on-hand second. `inv.movement.stored_item_id` is a foreign key, so the row the
ledger names has to exist before the ledger entry can reference it. For a receipt creating new stock, it
does not exist yet.

The sequence is therefore: **row at zero, ledger says +40, seam, quantity becomes 40.** Creating a row
with no quantity is not a quantity change, so the ordering the plan asked for is preserved exactly.

This turns out to be better than a workaround. An interruption at the seam leaves a zero-quantity row and
a +40 ledger entry. That is a detectable, reconstructible inconsistency and it is precisely what LEDG-01
exists to catch. A design where the row did not exist yet would lose the write entirely and leave nothing
to find.

### 5. A move is two ledger rows, not one

`inv.movement` carries `quantity_types_move_something`, which forbids `qty_delta = 0` on a `putaway`,
`move`, `pick` or `ship` row. So moving 40 units from slot A to slot B is **-40 against A's on-hand row
and +40 against B's**, not one row with a from, a to and a zero.

The schema forced the right shape here. LEDG-01 reconciles per `stored_item_id`, and a single net-zero row
would make that reconciliation vacuous for exactly the operation most likely to lose stock.

### 6. `IssueBol` writes no ledger row and crosses no seam

It changes a status, not a quantity. `status_types_move_nothing` and `quantity_types_move_something`
together make it impossible to record a status transition as a movement, which is the schema refusing to
let throughput statistics be inflated by paperwork.

---

## The seam

`Seam.Here(operation)` is called exactly once per quantity-changing operation, between the ledger insert
and the on-hand update. It is a no-op today; shearline arms `Seam.Hook` and the process dies there.

It exists **before** the harness does, deliberately. Retrofitting a seam is how you end up with one that
sits wherever the code was easiest to cut rather than where the interesting failure is.

The smoke run crosses it four times: receive, putaway, pick, ship. `CreateInboundOrder` and `IssueBol`
move no quantity and correctly do not cross it.

---

## Step B — the arrival process, and the gap it closed

Until today the parameters described **capacity** and never described **load**. Eight dock doors at 18
pallets per door-hour is a ceiling. It says nothing about how much turns up. Every Phase 1 number produced
so far was a capacity calculation, and running the simulation against capacity would have measured the
building against itself.

`demand.inbound_pallets_per_hour` is now 60 against a 144/hour dock ceiling, so the dock is not the first
thing to saturate and the inter-floor claim can be tested on its own. Every value in the block is marked
`ASSUMPTION`.

**Poisson, and the direction it is wrong in.** Arrivals are Poisson with a seeded generator. Real arrivals
at an island site cluster around ferry landings, so the true process is burstier. A burstier process queues
worse at the same mean, which makes any congestion this model finds a **lower bound** on what the real site
would see. That is the safe direction to be wrong in, and it is why the process is named in the parameters
rather than assumed.

Verified on 2026-12-23:

| Check | Result |
|---|---|
| Same seed, same schedule | identical |
| Realized mean over 2,000 h | 59.19 pallets/h against a declared 60 |
| Inter-arrival coefficient of variation | 1.000, which is the Poisson signature |
| Different seed, different schedule | yes |

**One finding already, and it matters for Step E.** In a single 8-hour window the realized rate was 53.3
pallets/hour against a declared mean of 60 — an 11% shortfall from Poisson variance alone, with nothing
wrong. A single eight-hour run is not long enough to measure a mean, so any Step E result quoted from one
run of one seed is noise. Either run longer or run many seeds and report the spread.
