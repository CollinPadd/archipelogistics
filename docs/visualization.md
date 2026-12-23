# Visualization architecture — one continuous zoom, four tiers

The intended experience: hover over a site, zoom in until individual forklifts are moving pallets between
slots, zoom out until boats are crossing between island docks, keep going until the consolidated payload
leaves by elevator.

Two things decide the architecture. One is a hard arithmetic limit. The other is the project's own rule.

---

## 1. The limit: one coordinate space cannot hold this

The span from a pallet face to the elevator counterweight is **7.9 orders of magnitude**. A 32-bit float
carries about 7 decimal digits. One coordinate space therefore cannot represent both ends, and the failure
mode is not a crash — it is silent positional quantisation.

| Tier | Extent | float32 resolution at that distance |
|---|---|---|
| Pallet | 1.2 m | sub-micron |
| Forklift aisle | 3.4 m | sub-micron |
| Warehouse | 64 m | sub-micron |
| Site + dock apron | 300 m | 0.02 mm |
| Anacortes–Guemes crossing | 900 m | 0.05 mm |
| Anacortes–Orcas | 30 km | 1.8 mm |
| **Full island network** | **50 km** | **3.0 mm** |
| GEO anchor | 35,786 km | **2.13 m** |
| Elevator + counterweight | 100,000 km | **5.96 m** |

**The entire island network is fine in single precision.** Three millimetres at the widest separation is far
below anything that matters. The precision problem does not exist at any terrestrial scale in this project,
which is worth knowing because it is the opposite of the usual advice.

**The orbital tier breaks it.** At 2.13 m per representable step at GEO, a forklift rendered in the same
space as the anchor would jitter in multi-metre jumps.

### The fix: a unit change at the tier boundary, not a double-precision build

The usual answers are a floating origin or recompiling the engine for 64-bit positions. Neither is needed:

- **Terrestrial scene — unit is the metre.** Pallets, forklifts, racks, docks, boats, the whole 50 km
  network. float32 is comfortable with four orders of magnitude to spare.
- **Orbital scene — unit is the kilometre.** The anchor, the tether, the climbers, the payload. At km-units
  the counterweight resolves to 5.96 m, which is irrelevant on a 100,000 km structure and precise enough for
  anything rendered there.
- **The camera hands off between the two scenes** at roughly the 100 km mark, where the terrestrial scene
  has become a textured patch and the orbital scene's ribbon becomes visible. Nothing is rendered in both.

This keeps a stock engine build and keeps every scene in the precision range it is good at. The cost is that
one transition in the zoom is a scene swap rather than a continuous dolly, and it has to be art-directed to
read as continuous — a cloud layer, an atmospheric fade, a brief cut. That is a presentation problem with
known solutions, and it is much cheaper than fighting the number system.

---

## 2. The rule: every visible thing is a ledger record

The architecture rule says the WMS data model is authoritative and the 3D model is a renderer over it. At
multiple zoom tiers that rule gets sharper, not weaker:

> **No entity in the scene has state that the data model does not have.** The renderer is a pure function of
> (ledger state, simulation time).

| What you see | What it actually is | Position derived from |
|---|---|---|
| A pallet sitting in a rack | `inv.stored_item` row | its slot's floor/aisle/bay/level/position |
| A forklift carrying a pallet | `wrk.work_q` row in `in_progress` | interpolated along the aisle graph from `location_from` to `location_to`, by elapsed fraction of the task's modeled duration |
| An empty forklift repositioning | `wrk.work_q` row in `assigned`, not yet started | interpolated toward `location_from` |
| A pallet on a lift between decks | a work-queue row whose from/to cross a floor boundary | interpolated along the VRC shaft |
| A boat crossing | `net.in_transit` row carrying a `sailing_id` | interpolated along the leg by elapsed fraction of crossing time |
| A boat at a dock | `net.sailing` in loading/unloading state | the dock's position |
| Cargo staged for launch | consolidated outbound at Fidalgo | the staging lane's footprint |
| A climber on the tether | an orbital-tier transit record | interpolated along the ribbon |

Three consequences, all of them good:

**No animation system needs inventing.** Movement is interpolation between two ledger states. Nothing has a
velocity, a path-follower, or a state machine of its own; it has a record and a clock.

**The scene is exactly reconstructible.** Pause, dump the database, reload it, and the scene is identical.
There is no view state to persist, so there is no view state to get out of sync.

**The visualization becomes a debugger for the invariants.** This is the part worth building deliberately.
A `CONS-01` violation — cargo decremented at origin with no in-transit row written — renders as *a boat
carrying nothing while the origin dock is short*. An `IDEM-01` violation renders as *the same sailing
unloading twice*. A conservation failure that a snapshot oracle structurally cannot see becomes something a
person watching the scene notices immediately, because the eye is good at "where did that go".

That is a real argument for the renderer beyond presentation: when shearline crashes the simulation
mid-transition, the corruption it finds should be **watchable**. Render the witness.

---

## 3. What Phase 1 still needs for the forklift tier

Three additions, all of which obey the architecture rule — generated from slot data, never hand-authored.

**An aisle graph.** Forklifts need a path, and the path must be derived from the slot master: aisle
centrelines from the aisle module geometry, cross-aisle connections at each end, VRC nodes at their
declared positions, dock and staging nodes from the dock parameters. Nodes and edges are computed from
`params/site-01.json`; nothing is drawn by hand. If a parameter changes, the graph regenerates with the
racks.

**A travel-time model.** `wrk.work_q` already carries `location_from` and `location_to`, which is the hard
part. What is missing is duration: horizontal travel at a declared speed, vertical mast time per level,
fixed pick/place times, and VRC cycle time from the parameters. All of it data, all of it a candidate for
the sensitivity analysis.

**Task occupancy.** Two forklifts cannot be in the same aisle segment at the same time if the aisle is single
width — which is itself a throughput constraint and a candidate for the binding one. Worth modeling, because
if aisle congestion binds before the lifts do, the current Phase 1 prediction is wrong.

## 4. Time, which is the fourth axis of the zoom

The tiers have different natural clocks, and watching a boat at forklift speed is watching nothing:

| Tier | Natural event duration | Suggested playback |
|---|---|---|
| Forklift | 60–120 s per task | 1× to 5× |
| Site | a shift, 8 h | 60× |
| Network | a sailing, 20–60 min; a day of sailings | 300× |
| Orbital | a climb, hours to days | 3,000× |

**Couple playback rate to zoom level** rather than exposing it as a separate control. One simulation clock,
one authoritative event ordering; only the rate at which it is observed changes. This matters for
correctness as well as comfort — if each tier ran its own clock the ledgers could not reconcile, and
reconciliation is the entire point of the project.

## 5. Deliberately deferred

- Any attempt at a continuous dolly through the scene swap. Art-direct the handoff instead.
- Terrain fidelity. The islands need correct relative position and rough coastline, not bathymetry.
- Interior detail below the pallet. No cartons, no labels, no operators as characters.
- The elevator's engineering. It is a destination with a cadence and a payload mass limit, not a structure
  to be simulated. Its parameters belong in the economics model, not the renderer.
