# Per-site procedure chains (`chain` block in `params/site-*.json`)

Each warehouse runs its own procedure chain. Until 2026-12-23 every site ran the same hard-coded
FID-01 chain (receive alloy + composite → putaway → pick → kit FAB-TANK → ship). Now a site's
parameters file can declare a `chain` block, and `-- timeline --site X` runs it in place of the
legacy chain. If a site has no `chain` block it still runs the legacy chain unchanged.

Each site's chain is **its own**: GUE-01 taps casks, dilutes and refines, while a collection yard
consolidates. The format is shared; the logic declared in it is not.

```jsonc
"chain": {
  "_comment": "why this site's chain looks like this; every number ASSUMPTION unless cited",
  "client": "ORBL",                       // ref.client code (ORBL exists)
  "carrier": "Guemes county ferry",       // free text on the shipment
  "receipts": [                            // each: receive at a dock door -> putaway to a rack slot
    {
      "key": "OIL",                         // referenced by steps[].consume[].from
      "item": "OIL-CASK",                   // must exist in ref.item (add it in a db/NNN migration)
      "qty": 200, "uom": "L",               // uom must equal the item's uom_base
      "lot_prefix": "CASK",
      "entry": "non_ferry_island",          // non_ferry_island | external | production_at_guemes
      "origin_island": "Sinclair",          // required unless entry is production_at_guemes or origin_site is given
      "origin_site": null,
      "label": "drilled oil, one 200 L cask"
    }
  ],
  "steps": [                                // run in order; each is one Kit.Execute (kit_consume/kit_produce + prov.lineage)
    {
      "key": "DRAW",                        // the produced stock's key, usable by later steps
      "procedure": "tap",                   // short verb, shown as the procedure name on the page
      "label": "Tap the cask",              // human title on the page
      "consume": [ { "from": "OIL", "qty": 120 } ],   // qty may be LESS than on hand: partial draw, remainder stays
      "produce": { "item": "OIL-DRAW", "qty": 120, "uom": "L", "lot_prefix": "DRAW" },
      "cell": "FAC-TAP",                   // optional slot_id to produce into (factory cell); default = next free staging slot
      "seconds": 600,                       // duration on the site clock
      "seconds_basis": "ASSUMPTION - ...",
      "check": "what the WMS verifies at this step, one sentence"
    }
  ],
  "ship": { "from": "BLEND", "qty": 1, "label": "load for Fidalgo" }   // picked to a staging lane, shipped, BOL issued
}
```

## Rules the engine enforces

- Every `consume[].from` names a receipt key or an earlier step key. A step's input that sits in a
  different slot than the step's cell is MOVED there first (a `putaway` from its slot to the cell:
  the whole cask or tote moves, the partial draw happens at the cell), and that move is a followed
  forklift trip through the real travel model.
- Quantities are decimals, positive, and cannot exceed what that key still holds.
- `produce.uom` must equal the produced item's `uom_base`. One output per step (Kit's contract).
- Receipts cycle over the site's dock doors; racks are the first N rack slots on the top floor;
  staging positions are taken in order.
- `ship.from` must name a step key; `ship.qty` <= what it holds.

## Factory cells (optional `factory` block, GUE-01 only for now)

`tools/generate_site.py` emits slots `FAC-<id>` in zone `FACTORY` (zone_type `repack`) beyond the far
(north) end of the rack run, each with a path node linked to the north cross-aisle.
Sites without a `factory` block get none.

## Receive-and-hold sites, and the release rule

`steps` may be empty and `ship` omitted (a chain that makes something must still ship it). A
`release` block, `{"after_finished": N, "of_item": "...", "basis": "..."}`, gates the whole chain: the
run is the receipt at the moment the network has finished N of that item. It is exported as the first
procedure-chain entry and shown on the page as a precondition. It is not simulated as a counter.

## Timing

The legacy chain adds trips in time order and checks that earlier trips never move. A factory has
parallel branches, so a site chain is timed as a FIXED POINT instead: every trip runs with its
current arrival, arrivals are recomputed from the run's finishes (a step starts when all its inputs
are at the cell and the cell is free), and that repeats until nothing changes. The export records
`follow.timing = "fixed point"` and the number of runs. GUE-01 converges in 7.

## The seven chains (2026-12-23)

| site | receipts | steps | ships |
|---|---|---|---|
| GUE-01 | 2 oil casks (Sinclair, Cypress), diluent, crop, ore | tap -> dilute -> extract -> smelt -> process -> assemble (factory cells) | GUE-PRODUCT to Fidalgo |
| FID-01 | GUE-PRODUCT, crate kits, purge gas | crate -> build-payload | ELEV-PAYLOAD on the climber |
| LOP-01 | ore from Decatur, Center, Obstruction, Blakely | cross-dock | ORE-RAW |
| SJI-01 | crop from the four farm plots | grade -> consolidate | CROP-BULK |
| ORC-01 | run-of-mine ore from Waldron | screen | ORE-RAW |
| SHW-01 | returned crates, purge gas | kit | CRATE-KIT |
| ORC-02 (N0RD compound) | 20 L OIL-BLEND from GUE-01, released after 36 finished GUE-PRODUCT | none (receive and hold) | nothing |

Open: there is no entry type for an in-network transfer, so receipts from another site use
`external` with `origin_site`; a chain has one `ship`, so FID-01's crop pass-through is not modelled.
