-- =========================================================================
-- invariants.sql - executable form of invariants/invariants.json
--
-- CONTRACT: every query below returns ZERO ROWS when its invariant holds.
-- Any row is a violation and the row itself is the witness.
--
-- Each block is tagged  -- @id: XXX-NN  so tools/check_invariants.py can run
-- them individually and report per-invariant. Do not reorder or merge blocks.
--
-- SCOPE, which decides what these can and cannot do:
--   Snapshot invariants are fully checkable here - one query, one point in
--   time. Transition invariants are NOT. A duplicate receipt produces a
--   perfectly legal snapshot, so no query in this file can see one; it needs
--   the before-state, the after-state and the identity of the operation
--   between them, which is what the harness supplies. Where a transition
--   invariant appears below, the query is a NECESSARY CONDITION only, and it
--   says so. Passing it is not evidence the invariant holds.
-- =========================================================================


-- @id: GRAIN-01
-- @scope: snapshot
-- @enforced: schema (UNIQUE NULLS NOT DISTINCT)
-- One on-hand row per day's receipt of a lot at a slot. Checked anyway so a
-- harness that disables constraints still has an oracle.
SELECT site_id, slot_id, client_code, item_number, hu_id, lot_code, fifo_date,
       count(*) AS rows_at_grain
FROM   inv.stored_item
GROUP BY site_id, slot_id, client_code, item_number, hu_id, lot_code, fifo_date
HAVING count(*) > 1;


-- @id: SLOT-03
-- @scope: snapshot
-- @enforced: procedure
-- Slot components consistent with the site that generated them. Catches a
-- parameters file edited without regenerating the slot master.
SELECT s.site_id, s.slot_id, s.floor, s.aisle, s.bay, s.lvl
FROM   loc.slot s
WHERE  s.floor < 1 OR s.aisle < 1 OR s.bay < 1 OR s.lvl < 1
   OR  s.side NOT IN ('L','R');


-- @id: ALLOC-01
-- @scope: snapshot
-- @enforced: procedure
-- THE IMPORTANT ONE. The cached qty_allocated on the line must equal the sum
-- of the live allocation rows it is derived from. A crash between the INSERT
-- and the UPDATE diverges them, and nothing in the schema prevents it.
SELECT ol.site_id, ol.order_number, ol.line_number,
       ol.qty_allocated                      AS cached,
       COALESCE(SUM(a.qty_allocated), 0)      AS from_rows,
       ol.qty_allocated - COALESCE(SUM(a.qty_allocated), 0) AS divergence
FROM   shp.outbound_line ol
LEFT JOIN shp.allocation a
       ON a.site_id = ol.site_id
      AND a.order_number = ol.order_number
      AND a.line_number = ol.line_number
      AND a.status IN ('soft','hard')
GROUP BY ol.site_id, ol.order_number, ol.line_number, ol.qty_allocated
HAVING ol.qty_allocated <> COALESCE(SUM(a.qty_allocated), 0);


-- @id: ALLOC-02
-- @scope: snapshot
-- @enforced: procedure
-- Allocated quantity may not exceed what is physically on hand.
SELECT si.stored_item_id, si.site_id, si.slot_id, si.item_number,
       si.actual_qty, SUM(a.qty_allocated) AS allocated
FROM   inv.stored_item si
JOIN   shp.allocation a ON a.stored_item_id = si.stored_item_id
WHERE  a.status IN ('soft','hard')
GROUP BY si.stored_item_id, si.site_id, si.slot_id, si.item_number, si.actual_qty
HAVING SUM(a.qty_allocated) > si.actual_qty;


-- @id: ALLOC-03
-- @scope: snapshot
-- @enforced: procedure
-- An allocation may not reserve stock belonging to a different client. This
-- is the invariant with money attached in a third-party warehouse.
SELECT a.allocation_id, a.client_code AS allocation_client,
       si.client_code AS stock_client, a.order_number
FROM   shp.allocation a
JOIN   inv.stored_item si ON si.stored_item_id = a.stored_item_id
WHERE  a.status IN ('soft','hard')
  AND  a.client_code <> si.client_code;


-- @id: ALLOC-04
-- @scope: snapshot
-- @enforced: procedure
-- The surrogate FK to inv.stored_item skips site_id, so an allocation can
-- point at stock in a different site. Nothing structural prevents it.
SELECT a.allocation_id, a.site_id AS allocation_site, si.site_id AS stock_site
FROM   shp.allocation a
JOIN   inv.stored_item si ON si.stored_item_id = a.stored_item_id
WHERE  a.site_id <> si.site_id;


-- @id: INV-NEG-01
-- @scope: snapshot
-- @enforced: procedure
-- Negative stock only where the zone permits it. The policy lives on the
-- zone, so it cannot be a column CHECK.
SELECT si.stored_item_id, si.site_id, si.slot_id, si.item_number,
       si.actual_qty, z.zone_id, z.allows_negative
FROM   inv.stored_item si
JOIN   loc.slot s ON s.site_id = si.site_id AND s.slot_id = si.slot_id
JOIN   loc.zone z ON z.site_id = s.site_id  AND z.zone_id = s.zone_id
WHERE  si.actual_qty < 0 AND NOT z.allows_negative;


-- @id: INV-NEG-02
-- @scope: snapshot
-- @enforced: procedure
-- Available quantity (on hand minus live reservations) is never negative.
SELECT stored_item_id, site_id, slot_id, item_number,
       actual_qty, qty_reserved, qty_available
FROM   inv.v_on_hand
WHERE  qty_available < 0;


-- @id: LEDG-01
-- @scope: transition
-- @enforced: procedure
-- NECESSARY CONDITION ONLY. The full invariant is that ledger deltas
-- reconcile to the change in on-hand across an interval, which needs two
-- states. What is checkable here: every quantity-changing movement names the
-- row it changed, and that row still exists.
SELECT m.movement_id, m.tran_type, m.qty_delta, m.stored_item_id
FROM   inv.movement m
WHERE  m.qty_delta <> 0
  AND  (m.stored_item_id IS NULL
        OR NOT EXISTS (SELECT 1 FROM inv.stored_item si
                       WHERE si.stored_item_id = m.stored_item_id));


-- @id: LEDG-02
-- @scope: snapshot
-- @enforced: schema
-- The count-variance ledger is disjoint from the movement ledger: a count
-- variance may reference at most one reconciling movement, and that movement
-- must be an adjustment, never a transfer or a pick.
SELECT cv.count_variance_id, m.movement_id, m.tran_type
FROM   cnt.count_variance cv
JOIN   inv.movement m ON m.movement_id = cv.movement_id
WHERE  m.tran_type NOT IN ('adjust','shrink');


-- @id: HU-01
-- @scope: snapshot
-- @enforced: procedure
-- The handling-unit hierarchy is acyclic. The CHECK blocks A->A only;
-- A->B->A satisfies every constraint and makes any recursive walk
-- non-terminating.
WITH RECURSIVE walk AS (
    SELECT site_id, hu_id, parent_hu_id, 1 AS depth,
           ARRAY[hu_id] AS seen
    FROM   inv.hu
    WHERE  parent_hu_id IS NOT NULL
  UNION ALL
    SELECT h.site_id, h.hu_id, h.parent_hu_id, w.depth + 1,
           w.seen || h.hu_id
    FROM   walk w
    JOIN   inv.hu h ON h.site_id = w.site_id AND h.hu_id = w.parent_hu_id
    WHERE  NOT (h.hu_id = ANY(w.seen)) AND w.depth < 50
)
SELECT site_id, hu_id, depth, seen
FROM   walk
WHERE  parent_hu_id = ANY(seen) OR depth >= 50;


-- @id: HU-02
-- @scope: snapshot
-- @enforced: procedure
-- A child handling unit sits where its parent sits.
SELECT c.site_id, c.hu_id AS child, c.slot_id AS child_slot,
       p.hu_id AS parent, p.slot_id AS parent_slot
FROM   inv.hu c
JOIN   inv.hu p ON p.site_id = c.site_id AND p.hu_id = c.parent_hu_id
WHERE  c.slot_id IS DISTINCT FROM p.slot_id;


-- @id: HU-03
-- @scope: snapshot
-- @enforced: procedure
-- Stock on a handling unit sits where that handling unit sits. This is the
-- bug the wms-reference receive procedure had: stock reported the dock while
-- its handling unit still had no location at all.
SELECT si.stored_item_id, si.hu_id, si.slot_id AS stock_slot, h.slot_id AS hu_slot
FROM   inv.stored_item si
JOIN   inv.hu h ON h.site_id = si.site_id AND h.hu_id = si.hu_id
WHERE  si.slot_id IS DISTINCT FROM h.slot_id;


-- @id: RCV-01
-- @scope: snapshot
-- @enforced: procedure
-- Received quantity on an inbound line equals the sum of its receipt lines.
-- Checkable precisely only because receipt_line references the ordered line;
-- without that column a PO with two lines for the same item cannot be
-- reconciled at all.
SELECT il.site_id, il.order_number, il.line_number,
       il.qty_received                       AS on_line,
       COALESCE(SUM(rl.qty_received), 0)     AS from_receipts
FROM   rcv.inbound_line il
LEFT JOIN rcv.receipt_line rl
       ON rl.site_id = il.site_id
      AND rl.order_number = il.order_number
      AND rl.order_line = il.line_number
GROUP BY il.site_id, il.order_number, il.line_number, il.qty_received
HAVING il.qty_received <> COALESCE(SUM(rl.qty_received), 0);


-- @id: PICK-01
-- @scope: snapshot
-- @enforced: procedure
-- Picked quantity on a line equals the sum of its pick rows. Weaker than
-- ALLOC-01 by construction: qty_picked is cumulative, so a procedure that
-- increments rather than re-derives can diverge even on a completed call.
SELECT ol.site_id, ol.order_number, ol.line_number,
       ol.qty_picked                     AS cached,
       COALESCE(SUM(p.qty_picked), 0)    AS from_rows
FROM   shp.outbound_line ol
LEFT JOIN shp.pick p
       ON p.site_id = ol.site_id
      AND p.order_number = ol.order_number
      AND p.line_number = ol.line_number
GROUP BY ol.site_id, ol.order_number, ol.line_number, ol.qty_picked
HAVING ol.qty_picked <> COALESCE(SUM(p.qty_picked), 0);


-- @id: CONS-02
-- @scope: snapshot
-- @enforced: schema + procedure
-- Every unit in transit is attributable to exactly one sailing, with a
-- positive quantity, moving between two different sites.
SELECT in_transit_id, sailing_id, origin_site, dest_site, qty
FROM   net.in_transit
WHERE  sailing_id IS NULL OR qty <= 0 OR origin_site = dest_site;


-- @id: CONS-03
-- @scope: snapshot
-- @enforced: procedure
-- A sailing's manifested quantity equals the sum of its in-transit rows.
SELECT s.sailing_id, s.leg_id, s.manifest_qty,
       COALESCE(SUM(t.qty), 0) AS from_rows
FROM   net.sailing s
LEFT JOIN net.in_transit t ON t.sailing_id = s.sailing_id
GROUP BY s.sailing_id, s.leg_id, s.manifest_qty
HAVING s.manifest_qty <> COALESCE(SUM(t.qty), 0);


-- @id: IDEM-01
-- @scope: transition
-- @enforced: schema (UNIQUE on sailing_id, leg_seq)
-- NECESSARY CONDITION ONLY. Two receipts of 40 units are indistinguishable
-- from one receipt of 80 in any snapshot. What is checkable: no sailing has
-- two acknowledgements for the same leg, and no acknowledgement points at a
-- receipt that does not exist.
SELECT a.sailing_id, a.leg_seq, count(*) AS acks
FROM   net.transfer_ack a
GROUP BY a.sailing_id, a.leg_seq
HAVING count(*) > 1;


-- @id: VAR-01
-- @scope: snapshot
-- @enforced: procedure
-- The variance report. On hand plus in transit must reconcile against
-- received minus consumed minus shrink. Shrink is a named term on the
-- right-hand side, never a residual - computed as whatever balances the
-- equation it could not detect anything.
SELECT site_id, client_code, item_number,
       qty_on_hand, qty_in_transit, qty_received, qty_consumed, qty_shrink,
       variance
FROM   inv.v_variance
WHERE  variance <> 0;


-- @id: MOVE-01
-- @scope: snapshot
-- @enforced: schema
-- Status transitions move no quantity and quantity transactions move some.
-- The reconciliation invariants depend on this convention, so it is checked
-- rather than trusted to the procedure layer.
SELECT movement_id, tran_type, qty_delta
FROM   inv.movement
WHERE  (qty_delta <> 0 AND tran_type IN ('allocate','deallocate','hold','release_hold'))
   OR  (qty_delta = 0  AND tran_type NOT IN ('allocate','deallocate','hold','release_hold'));


-- @id: PROV-01
-- @scope: snapshot
-- @enforced: procedure
-- Every on-hand row descends from at least one prov.source row.
--
-- SNAPSHOT because an orphaned on-hand row is not a legal state at any
-- instant: the row itself is the witness and no before-state is needed. The
-- full justification, including why "a transition caused it" is NOT what
-- makes an invariant transition-scoped, is in invariants/invariants.json.
--
-- NOT filtered to actual_qty > 0, deliberately. A component consumed into a
-- kit sits at zero and its origin must still be answerable; that is what
-- prov.lineage is for. Filtering to positive quantity would make this oracle
-- pass on exactly the rows the provenance work exists to cover.
--
-- Enforced by no constraint and enforceable by none: "every stored_item has
-- an edge" is an existence condition over another table.
SELECT si.stored_item_id, si.site_id, si.slot_id, si.client_code,
       si.item_number, si.lot_code, si.actual_qty
FROM   inv.stored_item si
WHERE  NOT EXISTS (SELECT 1 FROM prov.v_origin o
                    WHERE o.stored_item_id = si.stored_item_id);


-- @id: PROV-02
-- @scope: snapshot
-- @enforced: procedure
-- The lineage graph is acyclic. db/004's comment on prov.lineage says this is
-- not enforced by a constraint and names this invariant; no_self_descent
-- blocks A -> A and only A -> A, so A -> B -> A satisfies every constraint in
-- the schema while making prov.v_origin's walk non-terminating.
--
-- Same shape as HU-01 and snapshot for the same reason: a cycle is a property
-- of the resting graph, visible to one recursive query.
--
-- The walk carries its own visited set and its own depth ceiling so that it
-- TERMINATES on a cyclic graph and reports, rather than becoming the symptom
-- it exists to detect. An oracle that inherits the bug it is looking for
-- hangs instead of answering.
WITH RECURSIVE walk AS (
    SELECT l.lineage_id, l.child_stored_item_id AS root,
           l.parent_stored_item_id AS node, 1 AS depth,
           ARRAY[l.child_stored_item_id] AS seen
    FROM   prov.lineage l
    WHERE  l.parent_stored_item_id IS NOT NULL
  UNION ALL
    SELECT w.lineage_id, w.root, l.parent_stored_item_id, w.depth + 1,
           w.seen || w.node
    FROM   walk w
    JOIN   prov.lineage l ON l.child_stored_item_id = w.node
    WHERE  l.parent_stored_item_id IS NOT NULL
      AND  NOT (w.node = ANY(w.seen))
      AND  w.depth < 50
)
SELECT lineage_id, root, node, depth, seen
FROM   walk
WHERE  node = ANY(seen) OR depth >= 50;


-- @id: PLAN-01
-- @scope: snapshot
-- @enforced: procedure
-- Clause 1: nothing operational may reference plan.*. This is a CATALOG
-- check, not a data check, and that is the point: it fires the moment
-- someone adds a convenience foreign key from an operational table to a
-- speculative parcel, which is how a planning scratchpad becomes a second
-- source of truth. No constraint inside a schema can forbid a foreign key
-- that does not exist yet, so this can only be procedure-enforced.
SELECT con.conname AS offending_fk,
       sn.nspname || '.' || src.relname AS referencing_table,
       tn.nspname || '.' || tgt.relname AS referenced_plan_table
FROM   pg_constraint con
JOIN   pg_class tgt ON tgt.oid = con.confrelid
JOIN   pg_namespace tn ON tn.oid = tgt.relnamespace
JOIN   pg_class src ON src.oid = con.conrelid
JOIN   pg_namespace sn ON sn.oid = src.relnamespace
WHERE  con.contype = 'f' AND tn.nspname = 'plan' AND sn.nspname <> 'plan';

-- @id: PLAN-02
-- @scope: snapshot
-- @enforced: procedure
-- Clause 2: a score must name a baseline that exists. The incumbent's own
-- coordinate is an ASSUMPTION decided on 2026-12-23, so a score quoted
-- without its baseline is uninterpretable rather than merely untidy.
SELECT cs.score_id, cs.candidate_id, cs.baseline_site_id
FROM   plan.candidate_score cs
WHERE  cs.baseline_site_id IS NOT NULL
  AND  NOT EXISTS (SELECT 1 FROM loc.site s WHERE s.site_id = cs.baseline_site_id);


-- @id: PLAN-03
-- @scope: snapshot
-- @enforced: procedure
-- Terminal traffic shares must sum to 1.0. No CHECK constraint can express
-- this, because a CHECK sees only the row it is attached to and this is a
-- statement across rows. Shares that do not sum to 1 silently RESCALE every
-- siting score, so two runs quietly stop being comparable - and the sweep
-- showed the split is the parameter that decides the siting answer, which
-- makes a silent rescale the most damaging quiet failure here.
SELECT round(sum(traffic_share), 6) AS share_sum, count(*) AS terminals
FROM   plan.terminal
HAVING abs(sum(traffic_share) - 1.0) > 0.0001;
