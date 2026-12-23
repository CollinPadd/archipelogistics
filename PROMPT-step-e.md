# Paste this into a fresh session to run Step E

Everything a fresh session needs is on disk. Nothing below requires reconstructing a prior conversation.
Copy the block between the lines.

---

Read `C:\Users\colli\OneDrive\Desktop\archipelago\HANDOFF.md` first, then `README.md` in the same folder.
Do not re-derive anything recorded there as settled. I want **Step E**, and only Step E.

**Environment, all live and working:**

- PostgreSQL 16.9 is running on `127.0.0.1:5433`. DSN `postgresql://postgres:archipelago-dev@127.0.0.1:5433/archipelago`, also set as `ARCHIPELAGO_DSN`. If it is down, start it per `docs/local-postgres.md` — it is not a Windows service and does not survive a reboot.
- `psql` is at `C:\Users\colli\tools\pg16\bin\psql.exe`, password `archipelago-dev`.
- .NET SDK 10. The projects target `net10.0` — do not change that, shearline targets it too.
- Godot 4.8 at `C:\Users\colli\tools\godot\Godot_v4.8-stable_win64_console.exe`.

**What already works, so do not rebuild it:**

```
dotnet run --project sim/Archipelago.Sim                      # six-operation smoke flow, rolls back
dotnet run --project sim/Archipelago.Sim -- travel --hours 8  # travel model, lift and aisle queues
dotnet run --project sim/Archipelago.Sim -- sweep --help      # seed and parameter sweep
cd sim/Archipelago.Tests && dotnet test                       # 45 tests, all roll back
python tools/check_invariants.py --dsn "%ARCHIPELAGO_DSN%"    # 22 invariant blocks
```

**Your deliverable is one file: `docs/phase1-findings.md`.** One page. Part 4 of the definition of done,
which is "what the simulation revealed that was not designed into it". That page is the Phase 1 gate.

**Run the simulation yourself and quote only numbers you produced.** The site changed to 2 floors on
2026-12-23 and every figure published before that was measured at 3 floors. Re-run before quoting. Treat
anything in the docs as a claim to re-verify, not a result to copy.

**Five constraints on what the page may claim. These are the point of the exercise.**

1. **One run of one seed cannot measure a mean.** Realized inbound at the declared configuration has a
   40.9% spread across seeds. The declared `run_seed` happens to sit near the bottom of that range. Use
   at least 20 seeds and report spread, not a single number.
2. **Most configurations are unstable**, meaning a queue grows without bound and every mean wait is a
   function of the simulated horizon rather than a steady state. The sweep labels these. **Do not quote a
   wait from an unstable cell as the site's performance.** Say which figures are steady-state and which
   are transients.
3. **Separate what the simulation revealed from what was computed by arithmetic.** Part 4 asks only for
   the former. A result that was implied by the parameters is not a finding.
4. **If nothing surprised you, say so plainly** and name which parameter to move next. That is a valid
   and useful outcome. Do not manufacture a finding.
5. **Mark every unsourced input `ASSUMPTION`.** The cost side is currently 100% unverified and no payback
   can be derived from it yet. Say that rather than producing a number.

**Three things are already known and should be tested rather than assumed:** aisle congestion does not
bind and is not close; the lifts bind distributionally rather than in aggregate, because six of the eight
dock doors attach to one cross node; and at 2 floors the whole site is balanced to within about 6%, which
makes `pallets_per_door_hour` the highest-value thing to measure. Confirm or overturn each.

**One trap, stated explicitly.** At 2 floors, "fraction of positions above the ground floor" and "mean
lift traversals per pallet" are both exactly 0.500 and coincide by accident. They are 0.667 and 1.000 at
3 floors, and reading one as the other is the error that made an earlier published figure wrong by 1.5×.
Always compute lift demand from traversals.

**Also open, and worth a line each in the findings if they bear on your conclusions:** whether the dock
door clustering is real or an artefact of the generator's door-to-module arithmetic; whether a forklift
rides the lift or hands off at it, which no parameter states; and `truck_turn_minutes: 45`, which is
unconsumed and would imply a 64 pallets/hour dock ceiling rather than 144 if modelled.

Report what you ran, what you found, and what you could not verify.

---

## Why the prompt is shaped this way

It points at `HANDOFF.md` rather than inlining it, so the context cost is a file read the session would
do anyway. It names the five constraints explicitly because those are the ones a fresh session cannot
infer and would otherwise violate by quoting a single-seed transient as a result. And it states the
two-floor coincidence up front because that is the single most likely way a capable model gets this
wrong confidently.
