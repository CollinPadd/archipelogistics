# viz — site renderer (mock)

A Godot 4 project that builds the site scene **entirely from the slot master**. There is no hand-authored
geometry here and there must never be any: if a slot is not in the data, it is not in the scene.

## Run it

```
python tools/generate_site.py params/site-01.json     # emits out/FID-01/
# then open viz/project.godot in Godot 4.3+ and press F5
```

Controls: left-drag to orbit, wheel to zoom, `F` to reframe.

**Requires Godot 4.3 or newer.** `Vector3.min()` / `.max()` arrived in 4.2, and the scene file is
`format=3`. It will not open in Godot 3.

## What it actually does

| | |
|---|---|
| Reads | `../out/FID-01/slots.csv` and `../out/FID-01/aisle_graph.json`, resolved from the project directory |
| Draws | 2,592 pallet slabs in **one** `MultiMesh` — individual nodes would be 2,592 draw calls |
| Colours | by floor (1 blue, 2 green, 3 amber), pick faces lightened |
| Draws | the aisle graph as lines; lift edges in red, floor travel in slate |
| Camera | orbit, framed automatically from the slot bounds |

Coordinate mapping is `(px, pz, py)` → Godot `(x, y-up, z)`, because Godot is Y-up and the generator emits
Z-up.

## The split, again

`slots.csv` carries two positions per slot. `x/y/z` are true metres and are what the simulation computes
with. `px/py/pz` carry the presentation exaggeration. **This renderer draws `px/py/pz` and nothing else
may.** Flip `USE_PRESENTATION` at the top of `SiteRenderer.gd` to see the building at true scale, or
regenerate with `--true-scale`.

Measured effect at the current 2-floor parameters: **29.4 m presented against 13.4 m true, i.e. 2.19×** — not the 3× the multiplier suggests, because the multiplier applies to floor-to-floor
separation rather than to level heights inside a floor.

**Read this ratio from `out/<site>/manifest.json`, never from this sentence.** It was 2.5× at three
floors and is 2.19× at two, and the typed figure had already drifted once before anyone noticed. The
one string whose entire job is honesty about scale is the worst possible thing to hardcode.

## What this is not

This is a mock. It proves the data path and the architecture rule, and that is all it proves.

Absent, in rough order of what would add most:

- **Pallets.** Slots are drawn whether or not anything is in them. Needs the `inv.v_on_hand` feed, at which
  point an empty slot and an occupied one should look different.
- **Forklifts.** The schema has `wrk.v_in_flight` with an `elapsed_fraction` specifically so a forklift is a
  position interpolated between two slots, with no view state of its own. Nothing consumes it yet.
- **Rack structure.** Uprights and beams are not drawn, only the pallet positions. Those are derivable from
  the same bay arithmetic.
- **Boats, docks, the network tier, the elevator tier, the scene handoff, any LOD.** See
  `docs/visualization.md` for how the tiers are meant to be split and why the orbital tier needs its own
  unit.
- **Any connection to a database.** It reads CSV. Once PostgreSQL holds `loc.slot`, the CSV becomes a load
  artifact rather than the source of truth, and this should read the view instead.

## Verified, and not verified

The data path is verified: every column `SiteRenderer.gd` reads exists in the emitted CSV, all 2,592 rows
parse, all 207 graph edges have both endpoints present, and the coordinate mapping produces sensible
bounds.

**First opened 2026-12-22 in Godot 4.8 stable** (`C:\Users\colli\tools\godot`, see `../docs/local-postgres.md`).
`--import` succeeded without rewriting `project.godot`. Headless, `_ready` built a 2,592-instance
`MultiMesh` and a 207-edge line mesh and framed the camera at the slot-bound centre. Windowed, it rendered
on the GPU; the frame is in `../docs/img/first-frame-2026-12-23-2floors.png`.

Not yet done: nobody has orbited it interactively, and `USE_PRESENTATION = false` has not been exercised.
Note for anyone probing headless: `MultiMesh.get_instance_transform()` returns zeros there because the
dummy rendering server stores no buffers. That is not a bug in this script.
