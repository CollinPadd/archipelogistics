-- =========================================================================
-- archipelago 004_provenance_and_accessorials.sql
-- PostgreSQL 16. Forward-only. Run once, after 003_seed_ref.sql.
--
-- Two additions that share one shape: a detail record attached to a parent
-- event. They are separate schemas because they answer different questions
-- and must never be joined by accident.
--
--   prov.*  WHERE DID THIS COME FROM, and can I still answer that after it
--           has been consumed into something else.
--   cost.*  WHAT DID IT COST, as charge lines against a shipment, a sailing
--           or a receipt.
--
-- WHY PROVENANCE NEEDS ITS OWN TABLES.
--
-- inv.movement is append-only and records that a quantity changed. It does
-- NOT record descent. After kit_consume takes 3 of RAW-ALLOY and 2 of
-- RAW-COMP and kit_produce emits 1 FAB-TANK, the ledger shows three honest
-- quantity changes and nothing that says the tank is made of those
-- particular units. The link is not recoverable afterwards by correlation
-- either: two consumptions of the same item in the same minute are
-- indistinguishable, which is the same structural blindness the project's
-- own invariants file describes for duplicate receipts. Descent has to be
-- recorded as it happens or it is gone.
--
-- This matters beyond tidiness. CONS-01 exempts exactly three events, and
-- two of them - inbound receipt from a non-ferry island, and production at
-- Guemes - are precisely the points where material enters or transforms.
-- An exemption is a trust boundary, and a trust boundary with no record of
-- what crossed it is an unauditable hole. prov.source makes each crossing a
-- row that names which exemption it claimed.
--
-- NO FUNCTIONS, NO TRIGGERS. Settled 2026-12-22: operations live in C# so
-- shearline's seam stays inside the process under test. Tables and views.
-- =========================================================================

BEGIN;

CREATE SCHEMA prov;   -- material genealogy
CREATE SCHEMA cost;   -- charge lines

COMMENT ON SCHEMA prov IS
    'Material genealogy. Answers "where did this come from" after the thing '
    'it came from no longer exists.';
COMMENT ON SCHEMA cost IS
    'Charge lines against shipments, sailings and receipts. Feeds the Phase 2 '
    'cost model. Nothing here is inventory.';


-- ---------------------------------------------------------------- prov --

-- WHERE MATERIAL ENTERED THE MODELED UNIVERSE.
--
-- One row per entry event. entry_event names the CONS-01 exemption the entry
-- is claiming, and the CHECK list is deliberately the exemption list from
-- invariants/invariants.json and nothing else: if a fourth kind of entry
-- ever appears, this constraint rejects it until someone adds the exemption
-- deliberately. An exemption added to make something pass is a bug, so the
-- schema makes adding one a visible act.
CREATE TABLE prov.source (
    source_id     bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    site_id       text NOT NULL REFERENCES loc.site,
    entry_event   text NOT NULL CHECK (entry_event IN
                      ('inbound_receipt_from_non_ferry_island',
                       'production_at_guemes',
                       'inbound_receipt_external')),
    -- Where it actually came from. origin_island is free text because the
    -- non-ferry islands are not modeled as sites: material originates there
    -- and the island is outside the network, which is exactly why the
    -- receipt is exempt.
    origin_island text,
    origin_site   text REFERENCES loc.site,
    receipt_id    bigint REFERENCES rcv.receipt,
    sailing_id    bigint REFERENCES net.sailing,   -- Phase 2
    client_code   text NOT NULL REFERENCES ref.client,
    item_number   text NOT NULL,
    lot_code      text,
    qty_entered   numeric(18,4) NOT NULL CHECK (qty_entered > 0),
    uom           text NOT NULL REFERENCES ref.uom,
    entered_utc   timestamptz(3) NOT NULL DEFAULT now(),
    actor         text NOT NULL,
    -- An external receipt must name where it came from; production need not,
    -- because its inputs are named by prov.lineage instead.
    CONSTRAINT external_entry_names_an_origin CHECK (
        entry_event = 'production_at_guemes'
        OR origin_island IS NOT NULL OR origin_site IS NOT NULL),
    FOREIGN KEY (client_code, item_number) REFERENCES ref.item (client_code, item_number)
);

CREATE INDEX ON prov.source (site_id, item_number, entered_utc);
CREATE INDEX ON prov.source (receipt_id) WHERE receipt_id IS NOT NULL;

-- THE GENEALOGY EDGE.
--
-- A child on-hand row descends either from an external source or from a
-- parent on-hand row. Exactly one, never both and never neither - that is
-- what makes the graph walkable all the way back to a prov.source row
-- without a special case at the root.
--
-- qty_contributed is on the EDGE, not on the node, because a parent can
-- contribute to several children and a child can draw on several parents.
-- Putting the quantity on the node would force one of those to be a lie.
CREATE TABLE prov.lineage (
    lineage_id            bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    site_id               text NOT NULL REFERENCES loc.site,
    child_stored_item_id  bigint NOT NULL REFERENCES inv.stored_item,
    parent_stored_item_id bigint REFERENCES inv.stored_item,
    source_id             bigint REFERENCES prov.source,
    relation              text NOT NULL CHECK (relation IN
                              ('received','moved','kit_consumed','split','transfer_in')),
    qty_contributed       numeric(18,4) NOT NULL CHECK (qty_contributed > 0),
    -- The ledger row that caused this edge, so genealogy and quantity can be
    -- reconciled against each other instead of being two separate beliefs.
    movement_id           bigint REFERENCES inv.movement,
    created_utc           timestamptz(3) NOT NULL DEFAULT now(),
    CONSTRAINT exactly_one_ancestor CHECK (
        (parent_stored_item_id IS NULL) <> (source_id IS NULL)),
    CONSTRAINT no_self_descent CHECK (
        parent_stored_item_id IS DISTINCT FROM child_stored_item_id)
);

CREATE INDEX ON prov.lineage (child_stored_item_id);
CREATE INDEX ON prov.lineage (parent_stored_item_id) WHERE parent_stored_item_id IS NOT NULL;
CREATE INDEX ON prov.lineage (source_id) WHERE source_id IS NOT NULL;

COMMENT ON TABLE prov.lineage IS
    'Directed acyclic genealogy. Walk child -> parent to a prov.source row. '
    'Acyclicity is NOT enforced by a constraint - see PROV-02 in the '
    'invariants, which is why it needs a recursive oracle.';


-- ---------------------------------------------------------------- cost --

-- Charge types. A registry rather than free text, for the same reason
-- ref.reason_code is one: a cost model that sums over spellings of
-- "detention" is a cost model that quietly undercounts.
CREATE TABLE cost.charge_code (
    charge_code   text PRIMARY KEY,
    description   text NOT NULL,
    category      text NOT NULL CHECK (category IN
                      ('linehaul','accessorial','handling','storage','production')),
    -- What the quantity means, so amount = qty * unit_rate is dimensionally
    -- honest instead of a number times another number.
    basis         text NOT NULL CHECK (basis IN
                      ('per_sailing','per_pallet','per_hour','per_unit','flat')),
    is_accessorial boolean NOT NULL DEFAULT true
);

-- CHARGE LINES.
--
-- Attached to exactly one parent: a shipment, a sailing, or a receipt.
-- num_nonnulls enforces that, so a charge cannot be double-counted by
-- hanging off two parents at once - which is the failure mode that makes a
-- freight bill audit take a week.
CREATE TABLE cost.accessorial (
    accessorial_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    site_id        text NOT NULL REFERENCES loc.site,
    shipment_id    bigint REFERENCES shp.shipment,
    sailing_id     bigint REFERENCES net.sailing,
    receipt_id     bigint REFERENCES rcv.receipt,
    charge_code    text NOT NULL REFERENCES cost.charge_code,
    qty            numeric(18,4) NOT NULL CHECK (qty >= 0),
    unit_rate      numeric(18,4) NOT NULL CHECK (unit_rate >= 0),
    -- Generated, so the arithmetic cannot drift from its inputs. The same
    -- pattern as cnt.count_variance.qty_variance.
    amount         numeric(18,4) GENERATED ALWAYS AS (qty * unit_rate) STORED,
    currency       text NOT NULL DEFAULT 'USD' CHECK (length(currency) = 3),
    -- THE SAME DISCIPLINE AS net.leg.is_verified, and for the same reason.
    -- The brief says the 14-month payback is to be DERIVED, not asserted,
    -- and that a payback which only works at one input is a finding rather
    -- than a result. An unsourced rate must not silently become a result, so
    -- it defaults to unverified and the cost model is expected to report
    -- what fraction of its total is unverified.
    is_verified    boolean NOT NULL DEFAULT false,
    rate_basis     text NOT NULL,
    incurred_utc   timestamptz(3) NOT NULL DEFAULT now(),
    note           text,
    CONSTRAINT attaches_to_exactly_one_parent CHECK (
        num_nonnulls(shipment_id, sailing_id, receipt_id) = 1)
);

CREATE INDEX ON cost.accessorial (site_id, charge_code, incurred_utc);
CREATE INDEX ON cost.accessorial (shipment_id) WHERE shipment_id IS NOT NULL;
CREATE INDEX ON cost.accessorial (sailing_id) WHERE sailing_id IS NOT NULL;

COMMENT ON COLUMN cost.accessorial.is_verified IS
    'False until the rate is sourced. The cost model must report the '
    'unverified share of any total it quotes.';


-- --------------------------------------------------------------- views --

-- The provenance answer, in one query: for every on-hand row, every external
-- source it descends from and how much each contributed.
--
-- Recursive because descent is a DAG of unknown depth: dock -> rack ->
-- staging is three hops before anything is even consumed, and a kitted item
-- adds one per component generation.
CREATE RECURSIVE VIEW prov.v_origin (
    stored_item_id, site_id, source_id, entry_event, origin_island,
    origin_site, source_item_number, source_lot_code, qty_contributed, depth
) AS
    -- Base: an edge that names an external source directly.
    SELECT l.child_stored_item_id, l.site_id, s.source_id, s.entry_event,
           s.origin_island, s.origin_site, s.item_number, s.lot_code,
           l.qty_contributed, 1
    FROM   prov.lineage l
    JOIN   prov.source s ON s.source_id = l.source_id
    WHERE  l.source_id IS NOT NULL
  UNION ALL
    -- Step: an edge to a parent inherits the parent's origins.
    SELECT l.child_stored_item_id, l.site_id, o.source_id, o.entry_event,
           o.origin_island, o.origin_site, o.source_item_number, o.source_lot_code,
           LEAST(l.qty_contributed, o.qty_contributed), o.depth + 1
    FROM   prov.lineage l
    -- Unqualified on purpose. CREATE RECURSIVE VIEW expands into a
    -- WITH RECURSIVE whose CTE is named without a schema, so a
    -- schema-qualified self-reference does not resolve.
    JOIN   v_origin o ON o.stored_item_id = l.parent_stored_item_id
    WHERE  l.parent_stored_item_id IS NOT NULL
      AND  o.depth < 20;   -- cycle guard; PROV-02 reports any row that hits it

-- Cost rollup per shipment, with the unverified share exposed rather than
-- buried. A total that does not say how much of itself is guessed is the
-- thing the brief warns against.
CREATE VIEW cost.v_shipment_cost AS
SELECT a.site_id,
       a.shipment_id,
       sum(a.amount)                                         AS total_amount,
       sum(a.amount) FILTER (WHERE NOT a.is_verified)        AS unverified_amount,
       round(100.0 * COALESCE(sum(a.amount) FILTER (WHERE NOT a.is_verified), 0)
             / NULLIF(sum(a.amount), 0), 1)                  AS unverified_pct,
       count(*)                                              AS charge_lines,
       a.currency
FROM   cost.accessorial a
WHERE  a.shipment_id IS NOT NULL
GROUP  BY a.site_id, a.shipment_id, a.currency;

COMMIT;
