# Provenance and accessorial charges

Added 2026-12-23 in `db/004_provenance_and_accessorials.sql`. Two schemas that share one shape, a detail
record attached to a parent event, kept apart because they answer different questions and must never be
joined by accident.

| Schema | Question it answers |
|---|---|
| `prov` | Where did this come from, and can I still answer that after the thing it came from no longer exists |
| `cost` | What did it cost, as charge lines against a shipment, a sailing or a receipt |

---

## Why provenance needs its own tables

The movement ledger is append-only and records that a quantity changed. It does not record **descent**.

After a kit consumes three units of rolled alloy and two of composite prepreg and produces one fabricated
tank section, the ledger shows three honest quantity changes and nothing that says the tank is made of
*those particular units*. Nor is the link recoverable afterwards by correlation: two consumptions of the
same item in the same minute are indistinguishable from each other, which is the same structural blindness
the invariants file already describes for duplicate receipts. **Descent has to be recorded as it happens
or it is gone.**

This matters beyond tidiness. CONS-01 exempts exactly three events, and two of them, inbound receipt from
a non-ferry island and production at Guemes, are precisely the points where material enters the modeled
universe or transforms inside it. An exemption is a trust boundary. A trust boundary with no record of
what crossed it is an unauditable hole. `prov.source` makes each crossing a row that names which exemption
it claimed.

## The shape of the genealogy

`prov.source` is one row per entry event, and its `entry_event` check list is closed, so a new kind of
entry is rejected until someone widens it deliberately. An exemption added to make something pass is a
bug, and a closed list makes widening it a visible act rather than a quiet one.

**Correction, 2026-12-23.** The header comment inside `db/004_provenance_and_accessorials.sql` claims this
list is "the exemption list and nothing else". **That claim is wrong and the migration is already applied,
so the comment stays as a historical record and this is the correction.** The two lists are:

| `prov.source.entry_event` | CONS-01 exemptions |
|---|---|
| inbound receipt from non-ferry island | inbound receipt from non-ferry island |
| production at Guemes | production at Guemes |
| inbound receipt external | consumption |

They differ in both directions, and only one difference is benign. **Consumption is an exit, not an
entry**, so it correctly has no place in a table of entries. But **inbound receipt external is an entry
that CONS-01 does not exempt.** If such a row is ever written, conservation will flag it and the source
row will show why, so nothing goes unaudited, but the two lists are not the same list and no code should
be written as though they were.

This was found by the agent wiring the operations, which **declined to add a fourth exemption to make the
lists match** — correctly, since that is precisely the move this project calls a bug.

`prov.lineage` is the edge. A child on-hand row descends **either** from an external source **or** from a
parent on-hand row, never both and never neither. That constraint is what makes the graph walkable back to
a source row without a special case at the root.

The quantity lives on the **edge**, not the node, because a parent can contribute to several children and
a child can draw on several parents. Putting it on the node would force one of those to be a lie.

`prov.v_origin` is a recursive view that walks the whole thing. Recursive because descent is a directed
acyclic graph of unknown depth: dock to rack to staging is already three hops before anything is consumed,
and each generation of components adds another.

**Acyclicity is not enforced by any constraint.** A cycle is perfectly legal to the database and would
make the recursive view spin, which is why the view carries a depth guard and why the invariant that
checks it has to be a recursive oracle rather than a check constraint.

---

## Why the cost side defaults to unverified

`cost.accessorial` attaches to exactly one parent, enforced by `num_nonnulls`, so a charge cannot be
double counted by hanging off two parents at once. That is the failure mode that turns a freight bill
audit into a week of work.

`amount` is a generated stored column, so the arithmetic cannot drift from its inputs. Same pattern the
count-variance ledger already uses.

The load-bearing column is `is_verified`, which **defaults to false**, mirroring `net.leg.is_verified` and
for the same reason. The brief says the 14-month payback is to be derived rather than asserted, and that a
payback which only works at one specific input is a finding rather than a result. Most transport and
handling rates here are unsourced. An unsourced rate must not silently become a result, so
`cost.v_shipment_cost` reports the unverified share of every total alongside the total itself.

A total that does not say how much of itself is guessed is exactly the thing the brief warns against.

---

## Verified at the schema level, 2026-12-23

Before any operation was wired to these tables, the migration was exercised directly in a rolled-back
transaction: rolled alloy received from Cypress, composite prepreg received from Blakely, the alloy moved
dock to rack, then both consumed into one fabricated tank section and both components driven to zero
quantity.

With the components holding nothing, the recursive walk still returns both origins for the finished good:

| origin island | entry event | component | lot | contributed | depth |
|---|---|---|---|---|---|
| Blakely | inbound receipt from non-ferry island | composite prepreg | LOT-BLK | 2 | 2 |
| Cypress | inbound receipt from non-ferry island | rolled alloy | LOT-CYP | 3 | 3 |

The differing depths are correct and worth noticing: the alloy travelled dock to rack to tank, one hop
further than the composite. The one-ancestor constraint also correctly rejected an edge naming both a
parent and a source, and the whole probe rolled back to zero rows.

**The quantity column is not trustworthy, and this is worse than first thought.** The recursive step
attributes quantity with `LEAST(edge, ancestor)`. Two separate problems:

1. It does not apportion proportionally when one parent lot is split across several children.
2. **Across a unit boundary it is dimensionally meaningless.** Once a kit consumes kilograms of alloy and
   produces an each of finished tank, the minimum is taken across incompatible units. Measured: at depth
   five the tank's alloy contribution reads **1**, meaning the one each that was picked, rather than the
   1,200 kilograms that actually went into it.

**Do not quote `qty_contributed` across a kit.** The column needs weighted apportionment and unit
conversion through `ref.uom.base_qty` before it means anything. The view is always correct about **which**
sources contributed, which is what "show the original source" asks for, and that part is tested. It is
simply wrong about how much.

## Wired and demonstrated, 2026-12-23

Receive writes a source row and a received edge. Putaway and Pick write moved edges. A seventh operation,
Kit, consumes components and produces a finished good, writing consume and produce ledger rows and
consumed edges. Ship posts charge lines. All of it obeys the existing three-step contract, and the seam
has not moved.

**Provenance is written beside the ledger, before the seam. Charges are written after the on-hand
update.** That asymmetry is deliberate and correct: a charge can be re-derived from the shipment later,
whereas a genealogy cannot be re-derived from anything, so an interruption must never be able to land
between the quantity moving and the descent being recorded.

The demonstration: alloy from Sinclair and composite from Blakely, received, put away, picked, then kitted
into one tank and both components driven to zero. Asked after consumption, the walk names both islands at
depth four, and still names them at depth five once the tank is picked to the shipping lane.

Two decisions worth knowing. **Kit writes no source row at all**, because nothing enters the universe at a
kit: it attaches edges to parents that already carry sources, so no trust boundary is crossed and no
exemption is claimed. And **the schema refused to ship a kitted good directly**, because the shipped
within picked constraint requires it be picked to a lane first. The schema was right, which is also what
added the fifth hop.

The charge rollup comes to 962.30 dollars across seven lines and is **100% unverified**. That is the
result, not a placeholder. No ferry tariff, county fare schedule, carrier contract or wage rate was
available, and the parameters file contains nothing monetary, so there was nothing to verify a rate
against. **No payback can be derived from this yet.** Ferry waiting time is flagged as the term most
likely to dominate and therefore the one worth sourcing first.

## What this does not do yet
- `prov.source.sailing_id` and the sailing-attached charge lines are Phase 2. The columns exist now so
  Phase 2 needs no migration, which is the same discipline the rest of the schema follows.
- No cost model exists. These tables are the inputs to one, not the model itself.
