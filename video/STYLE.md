# archipelago — 15-second concept video. Shared spec for all four shots.

Purpose: a short attention-getter that points at the real page (`viz-macro/index.html`). It is NOT a
working model and must not claim to be one. Everything is a stylised illustration of the concept:
warehouse floor → island boat → archipelago network → the elevator to orbit.

## Hard facts every shot uses

| | |
|---|---|
| Blender | `C:\Program Files\Blender Foundation\Blender 5.3\blender.exe` — run headless: `blender -b --python <script>` |
| Engine | `BLENDER_EEVEE` (that is the exact enum id in 5.3). If EEVEE fails headless, fall back to `BLENDER_WORKBENCH` and say so |
| Output | PNG frames, **1920×1080, 30 fps**, RGB, to `video/frames/shotN/####.png` |
| Length | **each shot is 120 frames = 4 s** (shot 4 is 90 frames = 3 s). Total 450 = 15 s |
| Motion | one continuous camera move per shot, no cuts inside a shot, eased (bezier) — never linear starts/stops |
| Also save | `video/shotN.blend` so the scene can be reopened |

## Palette — the page's own dark-theme tokens. Use these and nothing else

| role | hex | Blender linear-ish RGB |
|---|---|---|
| background / sky / deep water | `#0c1116` | (0.004, 0.007, 0.011) |
| surface / land | `#243039` | (0.018, 0.031, 0.043) |
| land edge / mid | `#3a4a56` | (0.044, 0.073, 0.095) |
| ink (text, light lines) | `#e7edf3` | (0.79, 0.84, 0.89) |
| accent (routes, highlights, stock) | `#4bb3e8` | (0.07, 0.45, 0.80) |
| state ferry | `#7aa5ff` | (0.20, 0.38, 1.00) |
| county ferry / putaway | `#4ecb9a` | (0.07, 0.60, 0.32) |
| charter / pick / staging | `#f0ac5a` | (0.88, 0.41, 0.10) |
| warning / lift car / tether | `#f0bf6a` | (0.88, 0.52, 0.14) |

Emission materials for anything "live" (forklifts, vessels, routes, the tether), matte dark materials for
structure. Slight bloom is fine. No photoreal textures. Flat, graphic, legible at phone size.

## Source data — read it, do not type it

- `out/FID-01/timeline.json` — slot master in **true metres** (`geometry.slots`, columns in
  `geometry.slot_columns`), path graph (`geometry.nodes`, `geometry.edges`), and `tasks` with `route`
  (node indices) and `passes` (`[edge_index, enter_s, exit_s, kind, queued]`). Forklifts move along
  these. Dock doors are zone `DOCK`, staging is `STAGE`, racks are `RACK-*`/`PICK-*`.
- `out/network/geography.json` — `islands[]` with coordinate rings (lat/lon), `sites[]`, `terminals[]`,
  `routes[]` with `waypoints` (lat/lon) and `mode` (`state_ferry|county_ferry|charter_boat`).
- Site FID-01 is at 48.511 N, 122.64 W on Fidalgo; GUE-01 at 48.547 N, 122.64 W on Guemes.
- Project lat/lon with a simple local equirectangular: x = (lon − lon0)·cos(lat0)·111.32 km,
  y = (lat − lat0)·110.57 km, lat0 = 48.58, lon0 = −122.84. Use **1 Blender unit = 1 km** for shots 2–4
  and **1 Blender unit = 1 m** for shot 1.

## Continuity — each shot starts where the previous one ended

| shot | starts | ends |
|---|---|---|
| 1 warehouse | low, inside an aisle, forklifts passing, racks either side | camera has risen above the racks, looking down at the whole floor, dock doors and staging visible |
| 2 island | looking down at the building from above (building = a small dark box with a lit roof outline at the FID-01 coordinate) | camera has pulled up and back; Fidalgo and Guemes both in frame; a lit boat is halfway across the Guemes channel |
| 3 archipelago | Fidalgo/Guemes in frame, boat mid-channel | the whole archipelago in frame, every island, routes glowing, vessels moving, camera has started to tilt up toward the horizon |
| 4 orbit | wide archipelago, tilting up | pulled far back: Earth's curvature, the tether rising from Fidalgo to a node, then the end card |

## End card (last 2 s of shot 4, composited in the scene or as a plane)

Text, ink colour on background:
```
Archipelago VesselWatch
warehouse floor  →  island boat  →  orbit
viz-macro/index.html  ·  every number read from the data, nothing typed
```

## Rules

- No invented statistics on screen. No numbers at all except in the end card line above.
- Keep polygon counts moderate; render time per frame should be a few seconds at most.
- Before reporting done: open at least two rendered frames (first and last) and LOOK at them. A black or
  empty frame is a failure, not a render.
- Report: frame count written, mean render time, which engine actually rendered, and anything you
  simplified.
