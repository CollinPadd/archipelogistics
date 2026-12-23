# Paste this into a fresh session

Everything needed is on disk. Copy the block between the lines.

---

Read `C:\Users\colli\OneDrive\Desktop\archipelago\docs\phase1-findings.md` first, then `HANDOFF.md`,
then `docs/siting.md` and `docs/modeling-swarm.md`. Where any two disagree, the findings page wins and
`HANDOFF.md` carries a banner saying so.

**The task: make the network chart interactive, so clicking a site opens it and shows its warehouse
procedures running underneath.** Today the chart animates vessels between sites but a site is an inert
dot. It should open to reveal receive, putaway, pick, kit and ship happening at that site, driven by the
real operations rather than by invented motion.

## Environment, all live

- PostgreSQL 16.9 on `127.0.0.1:5433`. DSN `postgresql://postgres:archipelago-dev@127.0.0.1:5433/archipelago`.
  **Export `ARCHIPELAGO_DSN` yourself.** Not a service; start it per `docs/local-postgres.md` after a reboot.
- `psql` at `C:\Users\colli\tools\pg16\bin\psql.exe`, password `archipelago-dev`. Its `\copy` needs a Windows path.
- .NET SDK 10, projects target `net10.0` — do not change it, `../shearline` targets it too.
- Godot 4.8 at `C:\Users\colli\tools\godot\Godot_v4.8-stable_win64_console.exe` (the `_console` build).
- Node is NOT installed. Python 3.14 and Edge are. Serve pages over HTTP; `file://` blocks fetch and imports.

## What already works — do not rebuild it

```
dotnet run --project sim/Archipelago.Sim                      # 7 operations end to end, rolls back
dotnet run --project sim/Archipelago.Sim -- rules             # lift-rule comparison, 24 seeds
dotnet run --project sim/Archipelago.Sim -- travel --hours 8  # travel model, lift and aisle queues
dotnet run --project sim/Archipelago.Sim -- sweep --help      # seed and parameter sweep
dotnet run --project sim/Archipelago.Sim -- siting            # parcel scoring
cd sim/Archipelago.Tests && dotnet test                       # 97 tests, all roll back
python tools/check_invariants.py --dsn "%ARCHIPELAGO_DSN%"    # 25 invariant blocks, 0 violated
python -m http.server 8732 --directory <repo> # then /viz-macro/index.html
```

Two sites are loaded: **FID-01** (1,728 rack slots, 2 floors, 2 lifts) and **LOP-01** (144 slots, 1 floor,
0 lifts), both generated from the same template by `tools/generate_site.py`. `params/site-lop.json` is the
worked example of instantiating a new site.

## THE DECISION THIS TASK TURNS ON, make it before writing code

Everything in this project **rolls back by design**. The page is a static artifact and cannot hold a
database connection. So "procedures rolling in the background" needs a source, and there are two:

1. **Commit a named run.** Let the simulation write a real run to the database and have the page read an
   export of it. Gives genuine rows that invariants can be checked against. Costs the rollback-always
   discipline, so it needs a run identity and a way to drop one cleanly.
2. **Export an event log without committing.** The run stays in a transaction and writes a JSON timeline
   on its way through. Keeps the discipline intact and the page replays the log, exactly as the vessels
   already replay crossing times.

**Option 2 is the better fit and I would start there**, but it is the owner's call and he has not been
asked. Say which you chose and why.

**`db/008_sim_clock.sql` was built for exactly this** and is the thing that makes either option work:
`wrk.v_in_flight` computes `elapsed_fraction` from `ops.sim_clock` when a row exists and from `now()`
when it does not. With the clock set, forklift positions are deterministic and replayable; without it
they drift with the wall clock and no capture can be reproduced. Use it.

## What a site drill-down should show

`wrk.v_in_flight` already yields a forklift as a position interpolated between two slots with no view
state of its own. `inv.movement` is the append-only ledger. `prov.lineage` answers where a pallet came
from, and still answers it after the pallet has been consumed into a kit. Those three are the feed.

The warehouse interior renderer is `viz/` (Godot 4, GDScript, reads CSV). **It draws pallet positions and
no rack structure, which is why it reads as slabs floating in a void** — the owner said so directly and
he was right. `viz/Structure.gd` exists as a first attempt at decks, uprights and beams and is **not
wired in**; `viz/TourDirector.gd` is a 695-line spacebar tour that parses but has never run. Decide
whether the drill-down is the Godot scene or a 2D plan view in the web page. A 2D plan driven by real
rows will probably beat a 3D scene that is not yet legible.

## Standing rules, which are not negotiable

- **The data model is authoritative; any render is a view over it.** Geometry comes from the slot master.
- **True metres only.** `x_m/y_m/z_m`. Anything reading `px_m/py_m/pz_m` may not produce a quotable number.
- **Read it, do not type it.** Four separate bugs this project has had were a typed number that should
  have been read from the data: a stale watermark, a hardcoded screenshot caption, a corridor fixture,
  and a scale key. Captions must be assembled from values loaded at runtime.
- **No PL/pgSQL functions, no triggers.** Operations live in C# so shearline's seam stays in-process.
- **Mark every unsourced value `ASSUMPTION`;** `is_verified` defaults false and stays false.
- Migrations are forward-only. `db/011` is the latest. Do not edit an applied one.
- Run it and report no number you did not produce.

## Open questions that still need the owner

1. **Is the dock door clustering real or a generator artefact?** Six of eight doors attach to one cross
   node, and it reproduces at LOP-01 at a quarter scale, so it is structural in the template. It is the
   least-settled thing in the project and it underpins the lift finding.
2. **Which dock parameter is real?** `pallets_per_door_hour: 18` and `truck_turn_minutes: 45` disagree by
   2.25×. The generator prints this contradiction on every run.
3. **Does a forklift ride the lift or hand off at it?** Unstated, and fleet utilisation depends on it.
4. **Is `Ship` a CONS-01 exemption?** Unresolved; no Phase 1 consequence yet.
5. **What demand is the elevator actually serving?** One site already produces about 1,400× current world
   annual launch mass. Nothing inside the building matters until this number exists.
