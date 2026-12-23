# Paste this into a fresh session to continue after Step E

Everything a fresh session needs is on disk. Nothing below requires reconstructing a prior conversation.
Copy the block between the lines.

---

Read `C:\Users\colli\OneDrive\Desktop\archipelago\docs\phase1-findings.md` **first**, then `HANDOFF.md`,
then `README.md`, all in the same folder. The order matters and is explained below.

**`HANDOFF.md` and `README.md` are stale as of 2026-12-23 and contradict the findings page. The findings
page wins.** It was written from 176 swept cells at 24 seeds each against the 2-floor site; the two older
documents carry 3-floor numbers and two conclusions the simulation has since overturned. Do not re-derive
Step E, do not re-run the sweep to check it, and do not resolve a contradiction in favour of the older file.

**Environment, all live and working:**

- PostgreSQL 16.9 on `127.0.0.1:5433`. DSN `postgresql://postgres:archipelago-dev@127.0.0.1:5433/archipelago`.
  **`ARCHIPELAGO_DSN` was NOT set in the shell last session — export it yourself before running anything.**
  If the server is down, start it per `docs/local-postgres.md`; it is not a Windows service and does not
  survive a reboot.
- `psql` is at `C:\Users\colli\tools\pg16\bin\psql.exe`, password `archipelago-dev`. Its `\copy` needs a
  **Windows-style path** for the target or it fails with no such file.
- .NET SDK 10. The projects target `net10.0` — do not change that, shearline targets it too.
- Godot 4.8 at `C:\Users\colli\tools\godot\Godot_v4.8-stable_win64_console.exe`.
- The site is **2 floors**: 1,728 rack positions, `loc.slot` holds 1,802 with dock and staging, 138 path
  nodes, 142 edges, **2** `vrc_lift` edges at 34.04/h each.

**What already works, verified 2026-12-23, so do not rebuild it:**

```
dotnet run --project sim/Archipelago.Sim                      # six-operation smoke flow, exits 0, rolls back
dotnet run --project sim/Archipelago.Sim -- travel --hours 8  # travel model, lift and aisle queues
dotnet run --project sim/Archipelago.Sim -- sweep --help      # seed and parameter sweep
cd sim/Archipelago.Tests && dotnet test                       # 45 tests, all roll back
python tools/check_invariants.py --dsn "%ARCHIPELAGO_DSN%"    # 22 invariant blocks, 0 violated
python tools/lift_routing_whatif.py out/FID-01/graph          # Step E's door/lane/car routing table
```

Note the counts: **45 tests and 22 invariant blocks.** `HANDOFF.md` says 25 and 20. That is one of the
stale facts, not a regression.

## Task 1, first and bounded: reconcile the two stale documents with the findings page

Small, surgical edits. Keep the superseded claim visible as history where the project already does that —
the 1.41x correction is written up as a kept mistake and that habit is deliberate — but make the current
answer unambiguous. The specific contradictions:

| `HANDOFF.md` / `README.md` says | Step E measured |
|---|---|
| "Balance the doors and nothing in the building binds at the declared demand" | **Overturned.** Doors spread 3/3/2 still leaves the worst car at 110%. 38% of lift-crossing traffic is an exact length tie between the two cars, so the **lift-selection rule** is the lever, not door assignment. Only doors and lanes spread *together with* moving a car to A3 reaches 83% |
| "At two floors, door assignment is ... the only thing left to fix" | Overturned, same row |
| "the whole site is balanced to within about 6%", so `pallets_per_door_hour` is "the single highest-value act available" | **Overturned.** 1.06x mixes an inbound dock ceiling with a total-pallet lift ceiling. Measured, the lifts lose steady state at inbound 40.7/h against a dock of 144, about 3.6x apart. The flip is near **7** pallets/door-hour, not 17, so that parameter would have to be wrong by 2.5x to matter |
| "Horizon sensitivity was not executed" | Executed. 8 h against 16 h, and it produced finding 1 |
| README headline "inter-floor transport binds before the dock by about 2.1x" | A 3-floor number. Rewrite rather than rescale: at 2 floors the aggregate arithmetic says 1.06x and the measured answer is ~3.6x by a different route, via the worst car's share |
| "Step E — run it, then write part 4" | **DONE.** `docs/phase1-findings.md` is the gate page |

`HANDOFF.md` also told Step E to settle the door-assignment question *first*. It was not settled — it
needs the owner — and Step E proceeded while flagging it in every affected claim. Say so plainly rather
than quietly dropping the instruction.

## Task 2, the deliverable: Step F, forklifts in the renderer

`wrk.v_in_flight` already computes `elapsed_fraction`. A forklift is one `BoxMesh` at
`lerp(from, to, elapsed_fraction)`. Nothing else. The Godot project is `viz/`, GDScript, and it reads CSV
today.

**Three traps, all verified against the live database this session, one of which blocks the step as
written:**

1. **`wrk.v_in_flight` filters `status = 'in_progress'`, and `TravelRun.WriteWorkQueue` writes
   `'complete'`.** The view therefore returns **zero rows for every run the simulation has ever produced**,
   even with `--commit`. The plan sentence "poll `v_in_flight` from GDScript" cannot work as written. Decide
   between writing in-progress rows, having the renderer read `wrk.work_q` directly, or driving playback
   from the per-trip CSV, and **say which you chose and why** — this is a modelling decision, not a bug fix.
2. **`elapsed_fraction` is wall-clock**: `now() - started_utc` over `duration_s`. A committed run stamps
   simulated seconds onto `DateTime.UtcNow` at write time, so its rows are already in the past and every
   fraction clamps to 1.0 immediately. Animating a historical run needs a time offset or a replay driver.
3. **The view carries both `x/y/z` and `px/py/pz`.** The renderer reads the **presentation** columns; the
   simulation reads the physical ones. Rule 2 of the project is that presentation must never leak into the
   simulation, and this view hands you both sets a column apart.

Also known and documented: `MultiMesh.get_instance_transform()` returns zeros under `--headless`. That is
the dummy rendering server, not a bug. Do not spend a session on it.

`travel` rolls back by default. Whatever you need persisted, pass `--commit` deliberately and say so.

## What needs the owner, not a guess

Carried forward unresolved, and three of them bear on Task 2:

1. **The lift-selection rule.** Step E's cheapest, highest-leverage lever. Shortest-path-by-length is what
   the model does; a load-aware rule is a WMS task-assignment change.
2. **Door, lane and car attachment.** Doors attach by `round(y / 5.6) + 1`, which clamps doors 3 to 8 onto
   `F1-XS-A3`; the car rule leaves A3 without a car. Nobody decided either, and the headline finding still
   rests on that generator arithmetic.
3. **`truck_turn_minutes: 45` against `pallets_per_door_hour: 18`.** They imply 8 and 18 pallets per
   door-hour. Both `ASSUMPTION`, 2.25x apart, and the gap straddles the measured flip near 7.
4. **Does the forklift ride the VRC or hand off at it?** No parameter says. Finding 1's whole fleet
   symptom depends on the answer, and so does what a forklift mesh should do at a lift shaft.
5. **Is `Ship` a CONS-01 exemption?** Decide before Phase 2.

**The cost side is 100% unverified and no payback can be derived.** Do not produce one.

**One trap that outlives the floor count.** At 2 floors, "fraction of positions above the ground floor" and
"mean lift traversals per pallet" are both exactly 0.500 and coincide by accident. They are 0.667 and 1.000
at 3 floors. Always compute lift demand from traversals.

Report what you ran, what you changed, and what you could not verify.

---

## Why the prompt is shaped this way

It points at `docs/phase1-findings.md` **before** `HANDOFF.md`, which inverts the order every previous
prompt used, because the handoff now actively misleads on two conclusions and a fresh session that reads it
first will absorb them as settled. That inversion is the single most important line in the prompt.

Task 1 exists because the next session after this one will read those files too, and a stale handoff
compounds. It is bounded to editing, with the contradictions enumerated, so it cannot expand into
re-litigating Step E.

Task 2 names the `in_progress` / `complete` mismatch up front because it is a hard blocker that looks like
a five-minute job until the first query returns zero rows, and because the fix is a choice between three
defensible designs rather than a correction.
