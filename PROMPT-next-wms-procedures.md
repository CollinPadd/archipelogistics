# Paste this into a fresh session

Everything needed is on disk. Copy the block between the lines.

---

Read `C:\Users\Collen\archipelogistics\docs\site-drilldown.md` first, then `HANDOFF.md` and
`docs/phase1-findings.md`. Where they disagree, the findings page wins. Paths inside `HANDOFF.md` and the
older `PROMPT-*.md` files say `C:\Users\colli\OneDrive\Desktop\archipelago`. That was the laptop; on this
desktop the repo is `C:\Users\Collen\archipelogistics`.

**The task: back to the page itself (`viz-macro/index.html`). When a site is opened, the drill-down should
show the WMS procedures moving material through it, so a viewer can follow what happens to stock.** Today
the 2D site plan draws forklifts from `out/<site>/timeline.json`, but the procedures aren't readable as a
sequence: you see motion, not "this was received, put away, picked, kitted, shipped".

What "done" looks like:

1. **The procedure chain is visible and in order.** `timeline.json` already carries `procedure_chain`
   (steps: receive → putaway → pick → kit → ship → origin, each with a `detail` line), plus `ledger`
   (16 `inv.movement` rows: tran_type, item, lot, from/to slot, qty), `lineage` (9 parent/child rows) and
   `probes` (in-flight work-queue snapshots). Drive the UI from these. Invent nothing; if a number isn't in
   the data, the page says it is missing.
2. **Follow one load at a time.** What made the concept video readable was following a single coloured
   item with numbered captions. Do the same on the page: pick a lot (for example RAW-ALLOY into DOCK-01),
   highlight it in its own colour on the plan, and step through its procedures. Show a numbered step
   label, the slot it moves from and to, and the ledger row that records it. Other traffic stays visible
   but dimmed.
3. **Controls:** play/pause, step forward/back through the chain, and a lot/item picker. The
   time scrub that's already on the page should stay in sync with the step shown.
4. **Kit and lineage:** when kitting combines lots, show the parents feeding the child (from
   `lineage`) so the transformation is visible, not just a relabel.
5. **Both sites work:** FID-01 (2 floors, 2 lifts) and LOP-01 (1 floor, no lifts). A floor-2 putaway
   has to show the lift hop.

Keep what already works: the network chart, site click-through, `-- timeline` export and rollback, and the
style tokens in `viz-macro/style.js`. Write up what changed in `docs/site-drilldown.md`, and add a
dated note to `HANDOFF.md`.

## Environment (desktop, all installed and verified 2026-12-23)

- Repo `C:\Users\Collen\archipelogistics` (GitHub `CollinPadd/archipelogistics`, private, branch `main`).
- PostgreSQL 16 **Windows service** `postgresql-x64-16` on `127.0.0.1:5433`, so it starts by itself after a
  reboot. DSN `postgresql://postgres:archipelago-dev@127.0.0.1:5433/archipelago`. `ARCHIPELAGO_DSN` and
  `PGPASSWORD` are set at user level, and `C:\Program Files\PostgreSQL\16\bin` is on the user PATH.
  (`tools/geography.py` and `tools/layout_sweep.py` still hard-code the laptop's psql path; fix them if
  you touch those files.)
- .NET SDK 10.0.405, Python 3.14 (pglast, psycopg), Blender 5.3.1, git. No Node, no Godot on this machine.
- Serve over HTTP: `python -m http.server 8732`, then `http://127.0.0.1:8732/viz-macro/index.html#site=FID-01`.

Verified state (re-run it before trusting any number):

```
python tools\check_invariants.py --dsn %ARCHIPELAGO_DSN%     # 25 blocks, 0 violated
cd sim\Archipelago.Tests && dotnet test                        # 103 passed
dotnet run --project sim\Archipelago.Sim -- timeline           # reconciles 0.000000 s, nothing persisted
dotnet run --project sim\Archipelago.Sim -- timeline --site LOP-01
```

Database build order on an empty DB (009 needs FID-01 to exist): migrations `db\001`–`008`, then
`tools\generate_site.py` + `tools\load_site.py` for `params\site-01.json` and `params\site-lop.json`,
then `db\009`–`011`, then both `out\<site>\load.sql` again (they're idempotent).

## Left uncommitted from the last session

The story-cut concept video: `video\story_common.py`, `story0_origins.py` (mining on Cypress, drilling on
Sinclair, farming on San Juan), `story1_warehouse.py`, `story2_ferry.py`, `story3_network.py`,
`story4_orbit.py` and `story_assemble.py` produce `video\archipelago-story.mp4` (about 43 s). Also uncommitted: the ROOT path fix in `shot3`/`shot4`, the quality bumps in `shot1`–`shot4`,
the re-rendered `video\archipelago-15s.mp4`, and `.blend` files. Ask the owner whether to commit them
(probably excluding `video\frames\`) before starting. The video isn't part of this task.
