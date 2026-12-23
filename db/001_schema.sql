-- =========================================================================
-- archipelago 001_schema.sql
-- PostgreSQL 16. Forward-only. Run once against an empty database.
--
-- FORKED from wms-reference on 2026-12-22, deliberately, and ported from
-- T-SQL to PostgreSQL. The fork is not a copy: wms-reference exists to give
-- recovered tools a target and is shaped by a T-SQL linter and a T-SQL
-- statement gate. Neither applies here, so the only argument for SQL Server
-- went away and this uses an actually open-source engine.
--
-- What came across from that schema, because it was right:
--   * site_id on every operational table, part of every natural key
--   * client_code on everything holding goods - third-party logistics is the
--     normal case, and stock is never fungible across owners
--   * allocation as ROWS, not a column, so a reservation can name both sides
--   * readable transaction types, not a numeric code registry
--   * typed configuration, not generic c1..c5 columns
--   * an append-only movement ledger
--
-- What is new here, from the brief:
--   * net.* - the three-part inter-site ledger with sailing identity
--   * cnt.* - a count-variance ledger DISJOINT from the movement ledger
--   * loc.slot - the slot master, LOADED FROM the geometry generator, which
--     is what makes the data model authoritative over the 3D scene
--
-- Invariant ids in comments refer to invariants/invariants.json. Anything
-- marked procedure_only there has no constraint here on purpose.
-- =========================================================================

BEGIN;

CREATE SCHEMA ref;   -- master data
CREATE SCHEMA loc;   -- sites, zones, slots
CREATE SCHEMA inv;   -- on-hand and the movement ledger
CREATE SCHEMA rcv;   -- inbound
CREATE SCHEMA shp;   -- outbound
CREATE SCHEMA wrk;   -- work queue
CREATE SCHEMA net;   -- inter-site network (Phase 2; declared now so Phase 2
                     -- needs no migration, per the brief)
CREATE SCHEMA cnt;   -- cycle counting (deferred; same reason)
CREATE SCHEMA cfg;   -- configuration and taxonomy


-- ----------------------------------------------------------------- ref --

CREATE TABLE ref.client (
    client_code  text PRIMARY KEY,
    name         text NOT NULL,
    is_active    boolean NOT NULL DEFAULT true
);

CREATE TABLE ref.uom (
    uom          text PRIMARY KEY,
    description  text NOT NULL,
    -- UOM-01: every quantity converts to the item's base unit. A network that
    -- moves material between sites in different units and reconciles
    -- conservation in raw counts balances incorrectly and looks correct.
    base_qty     numeric(18,4) NOT NULL CHECK (base_qty > 0)
);

CREATE TABLE ref.item (
    item_number     text NOT NULL,
    client_code     text NOT NULL REFERENCES ref.client,
    description     text NOT NULL,
    uom_base        text NOT NULL REFERENCES ref.uom,
    is_lot_tracked  boolean NOT NULL DEFAULT false,
    is_serialized   boolean NOT NULL DEFAULT false,
    shelf_life_days integer,
    -- velocity class: deferred slotting optimisation needs it, and adding a
    -- column later means backfilling every row. Null = unclassified.
    velocity_class  text CHECK (velocity_class IN ('A','B','C')),
    weight_kg       numeric(18,4),
    created_utc     timestamptz(3) NOT NULL DEFAULT now(),
    PRIMARY KEY (client_code, item_number)
);

CREATE TABLE ref.reason_code (
    reason_code   text PRIMARY KEY,
    description   text NOT NULL,
    applies_to    text NOT NULL,
    requires_note boolean NOT NULL DEFAULT false
);


-- ----------------------------------------------------------------- loc --

CREATE TABLE loc.site (
    site_id     text PRIMARY KEY,
    name        text NOT NULL,
    island      text NOT NULL,
    role        text NOT NULL CHECK (role IN
                    ('collection','consolidation','manufacture',
                     'consolidation_and_distribution','origin')),
    -- Real coordinates. The renderer may exaggerate; nothing that computes a
    -- distance, a crossing time or a cost may read anything but these.
    lat         numeric(9,6),
    lon         numeric(9,6),
    is_active   boolean NOT NULL DEFAULT true
);

CREATE TABLE loc.zone (
    site_id         text NOT NULL REFERENCES loc.site,
    zone_id         text NOT NULL,
    zone_type       text NOT NULL CHECK (zone_type IN
                        ('pick','reserve','staging','dock','fork','kitting','repack')),
    allows_mixed    boolean NOT NULL DEFAULT false,
    allows_negative boolean NOT NULL DEFAULT false,
    PRIMARY KEY (site_id, zone_id)
);

-- THE SLOT MASTER. Populated by tools/generate_site.py from params/*.json.
-- SLOT-01: if a slot is not here it does not exist, nothing can be in it, and
-- the renderer draws nothing for it. This table IS the architecture rule.
CREATE TABLE loc.slot (
    site_id       text NOT NULL,
    slot_id       text NOT NULL,
    zone_id       text NOT NULL,
    floor         integer NOT NULL CHECK (floor >= 1),
    aisle         integer NOT NULL CHECK (aisle >= 1),
    side          text    NOT NULL CHECK (side IN ('L','R')),
    bay           integer NOT NULL CHECK (bay >= 1),
    lvl           integer NOT NULL CHECK (lvl >= 1),
    position      text    NOT NULL,
    -- True metres. The simulation computes with these.
    x_m           numeric(10,4) NOT NULL,
    y_m           numeric(10,4) NOT NULL,
    z_m           numeric(10,4) NOT NULL,
    -- Presentation metres, carrying the exaggeration. DRAWING ONLY.
    px_m          numeric(10,4) NOT NULL,
    py_m          numeric(10,4) NOT NULL,
    pz_m          numeric(10,4) NOT NULL,
    capacity      integer NOT NULL DEFAULT 1 CHECK (capacity >= 1),
    is_pick_face  boolean NOT NULL DEFAULT false,
    -- deferred slotting: replenish when the pick face drops below this
    replen_trigger numeric(18,4),
    PRIMARY KEY (site_id, slot_id),
    FOREIGN KEY (site_id, zone_id) REFERENCES loc.zone (site_id, zone_id),
    -- SLOT-03 partial: components unique within a site. Catches a generator
    -- that emits two slots at the same physical address.
    UNIQUE (site_id, floor, aisle, side, bay, lvl, position)
);

CREATE INDEX ON loc.slot (site_id, is_pick_face) WHERE is_pick_face;
CREATE INDEX ON loc.slot (site_id, floor);

-- Derived from the slot master by the same generator. Forklift pathing.
CREATE TABLE loc.path_node (
    site_id text NOT NULL REFERENCES loc.site,
    node_id text NOT NULL,
    kind    text NOT NULL CHECK (kind IN
                ('aisle','cross','vrc','dock','staging','kitting')),
    floor   integer NOT NULL,
    x_m     numeric(10,4) NOT NULL,
    y_m     numeric(10,4) NOT NULL,
    z_m     numeric(10,4) NOT NULL,
    PRIMARY KEY (site_id, node_id)
);

CREATE TABLE loc.path_edge (
    site_id   text NOT NULL,
    from_node text NOT NULL,
    to_node   text NOT NULL,
    kind      text NOT NULL,
    length_m  numeric(10,3) NOT NULL CHECK (length_m > 0),
    -- FLOW-01: a lift edge has a throughput ceiling; an aisle edge has one
    -- too once congestion is modeled. Null = unconstrained.
    capacity_per_hour numeric(10,2),
    PRIMARY KEY (site_id, from_node, to_node),
    FOREIGN KEY (site_id, from_node) REFERENCES loc.path_node (site_id, node_id),
    FOREIGN KEY (site_id, to_node)   REFERENCES loc.path_node (site_id, node_id)
);


-- ----------------------------------------------------------------- inv --

CREATE TABLE inv.hu (
    site_id      text NOT NULL REFERENCES loc.site,
    hu_id        text NOT NULL,
    parent_hu_id text,
    hu_type      text NOT NULL DEFAULT 'pallet',
    status       text NOT NULL DEFAULT 'open'
                     CHECK (status IN ('open','closed','in_transit','shipped','consumed')),
    slot_id      text,
    created_utc  timestamptz(3) NOT NULL DEFAULT now(),
    PRIMARY KEY (site_id, hu_id),
    FOREIGN KEY (site_id, parent_hu_id) REFERENCES inv.hu (site_id, hu_id),
    FOREIGN KEY (site_id, slot_id) REFERENCES loc.slot (site_id, slot_id),
    -- HU-01 partial: blocks A->A. A->B->A is NOT blocked by any constraint;
    -- see the recursive check in the invariants.
    CHECK (parent_hu_id IS DISTINCT FROM hu_id)
);

CREATE INDEX ON inv.hu (site_id, parent_hu_id) WHERE parent_hu_id IS NOT NULL;

-- The on-hand grain.
--
-- fifo_date is date + a SEPARATE clock column, not a timestamp in the key.
-- This is the one deliberate departure from wms-reference, and it fixes the
-- defect that schema was built to demonstrate: putting a timestamp in the
-- uniqueness key means a ghost row created a millisecond apart SATISFIES the
-- constraint. The business grain is "a day's receipt of a lot at a slot", so
-- the key holds a date and the clock time is non-key metadata.
CREATE TABLE inv.stored_item (
    stored_item_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    site_id        text NOT NULL,
    slot_id        text NOT NULL,
    client_code    text NOT NULL,
    item_number    text NOT NULL,
    hu_id          text,
    lot_code       text,
    fifo_date      date NOT NULL,
    received_utc   timestamptz(3) NOT NULL DEFAULT now(),  -- clock, non-key
    actual_qty     numeric(18,4) NOT NULL,
    uom            text NOT NULL REFERENCES ref.uom,
    status         text NOT NULL DEFAULT 'A' CHECK (status IN ('A','H','U')),
    updated_utc    timestamptz(3) NOT NULL DEFAULT now(),
    FOREIGN KEY (site_id, slot_id)            REFERENCES loc.slot (site_id, slot_id),
    FOREIGN KEY (client_code, item_number)    REFERENCES ref.item (client_code, item_number),
    FOREIGN KEY (site_id, hu_id)              REFERENCES inv.hu (site_id, hu_id),
    -- Negative stock is a zone policy, so it cannot be a column CHECK. But a
    -- blanket floor is still worth having: nothing legitimately goes below
    -- this, and without it the policy is enforced nowhere at all.
    CONSTRAINT actual_qty_floor CHECK (actual_qty >= -1000000),
    -- GRAIN-01: one row per day's receipt of a lot at a slot.
    --
    -- NULLS NOT DISTINCT is load-bearing and is a PORTING FIX. hu_id and
    -- lot_code are both nullable, and that is the COMMON case - loose,
    -- non-lot-tracked stock has neither. PostgreSQL treats NULLs as DISTINCT
    -- in a unique constraint by default, so without this clause two identical
    -- rows of loose stock at the same slot on the same day do not collide and
    -- GRAIN-01 is unenforced for exactly the inventory most likely to be
    -- duplicated. SQL Server treats NULLs as equal, so the T-SQL original
    -- this was ported from behaved correctly and the port silently did not.
    -- Requires PostgreSQL 15+.
    UNIQUE NULLS NOT DISTINCT
        (site_id, slot_id, client_code, item_number, hu_id, lot_code, fifo_date)
);

CREATE INDEX ON inv.stored_item (site_id, item_number, status)
    INCLUDE (slot_id, actual_qty, fifo_date);
CREATE INDEX ON inv.stored_item (site_id, item_number, fifo_date) WHERE status = 'A';
CREATE INDEX ON inv.stored_item (site_id, hu_id) WHERE hu_id IS NOT NULL;

-- THE MOVEMENT LEDGER. Append-only: insert only, never update, never delete.
--
-- stored_item_id is NOT NULL for any quantity change. wms-reference omitted
-- it and the consequence was that a harness corrupting one row among several
-- at the same item and slot could not be caught by ANY reconciliation the
-- schema permitted. LEDG-01 depends on this column existing.
CREATE TABLE inv.movement (
    movement_id    bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    tran_type      text NOT NULL CHECK (tran_type IN
                       ('receipt','putaway','move','pick','adjust',
                        'allocate','deallocate','ship','kit_consume',
                        'kit_produce','hold','release_hold','transfer_out',
                        'transfer_in','shrink')),
    tran_utc       timestamptz(3) NOT NULL DEFAULT now(),
    site_id        text NOT NULL REFERENCES loc.site,
    stored_item_id bigint REFERENCES inv.stored_item,
    client_code    text REFERENCES ref.client,
    item_number    text,
    from_slot      text,
    to_slot        text,
    hu_id          text,
    lot_code       text,
    qty_delta      numeric(18,4) NOT NULL,
    uom            text REFERENCES ref.uom,
    reason_code    text REFERENCES ref.reason_code,
    sailing_id     bigint,          -- set for transfer_out / transfer_in
    order_number   text,
    receipt_id     bigint,
    wq_id          bigint,
    actor          text NOT NULL,
    note           text,
    -- A status transition is not a quantity change. Tying the two together
    -- means the reconciliation invariants can trust the sign convention
    -- instead of trusting the procedure layer to have followed one.
    CONSTRAINT status_types_move_nothing CHECK (
        qty_delta = 0 OR tran_type NOT IN
            ('allocate','deallocate','hold','release_hold')),
    CONSTRAINT quantity_types_move_something CHECK (
        qty_delta <> 0 OR tran_type IN
            ('allocate','deallocate','hold','release_hold')),
    -- Any quantity change must name the row it changed.
    CONSTRAINT quantity_change_names_its_row CHECK (
        qty_delta = 0 OR stored_item_id IS NOT NULL)
);

CREATE INDEX ON inv.movement (site_id, item_number, tran_utc);
CREATE INDEX ON inv.movement (stored_item_id, tran_utc);
CREATE INDEX ON inv.movement (sailing_id) WHERE sailing_id IS NOT NULL;


-- ----------------------------------------------------------------- cnt --
-- LEDG-02: the count-variance ledger is DISJOINT from the movement ledger.
-- Mixing them means a count variance inflates throughput statistics and a
-- recount reads as a transfer. Deferred feature, schema present now.

CREATE TABLE cnt.count_task (
    count_task_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    site_id       text NOT NULL REFERENCES loc.site,
    slot_id       text NOT NULL,
    status        text NOT NULL DEFAULT 'open'
                      CHECK (status IN ('open','counted','recount','closed','cancelled')),
    is_blind      boolean NOT NULL DEFAULT true,
    pass_number   integer NOT NULL DEFAULT 1 CHECK (pass_number >= 1),
    assigned_to   text,
    created_utc   timestamptz(3) NOT NULL DEFAULT now(),
    closed_utc    timestamptz(3),
    FOREIGN KEY (site_id, slot_id) REFERENCES loc.slot (site_id, slot_id)
);

CREATE TABLE cnt.count_variance (
    count_variance_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    count_task_id  bigint NOT NULL REFERENCES cnt.count_task,
    stored_item_id bigint REFERENCES inv.stored_item,
    item_number    text NOT NULL,
    qty_system     numeric(18,4) NOT NULL,
    qty_counted    numeric(18,4) NOT NULL,
    qty_variance   numeric(18,4) GENERATED ALWAYS AS (qty_counted - qty_system) STORED,
    counted_utc    timestamptz(3) NOT NULL DEFAULT now(),
    counted_by     text NOT NULL,
    -- the movement row that reconciled it, if one was posted
    movement_id    bigint REFERENCES inv.movement
);


-- ----------------------------------------------------------------- rcv --

CREATE TABLE rcv.inbound_order (
    site_id       text NOT NULL REFERENCES loc.site,
    order_number  text NOT NULL,
    client_code   text NOT NULL REFERENCES ref.client,
    order_type    text NOT NULL CHECK (order_type IN
                      ('standard','transfer_in','return','raw_material')),
    status        text NOT NULL DEFAULT 'open'
                      CHECK (status IN ('open','in_progress','closed','cancelled')),
    origin_site   text REFERENCES loc.site,   -- null for outside-network origin
    expected_date date,
    created_utc   timestamptz(3) NOT NULL DEFAULT now(),
    PRIMARY KEY (site_id, order_number)
);

CREATE TABLE rcv.inbound_line (
    site_id      text NOT NULL,
    order_number text NOT NULL,
    line_number  integer NOT NULL,
    client_code  text NOT NULL,
    item_number  text NOT NULL,
    qty_expected numeric(18,4) NOT NULL CHECK (qty_expected >= 0),
    qty_received numeric(18,4) NOT NULL DEFAULT 0 CHECK (qty_received >= 0),
    uom          text NOT NULL REFERENCES ref.uom,
    status       text NOT NULL DEFAULT 'open'
                     CHECK (status IN ('open','partial','closed','cancelled')),
    PRIMARY KEY (site_id, order_number, line_number),
    FOREIGN KEY (site_id, order_number) REFERENCES rcv.inbound_order (site_id, order_number),
    FOREIGN KEY (client_code, item_number) REFERENCES ref.item (client_code, item_number)
);

CREATE TABLE rcv.receipt (
    receipt_id   bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    site_id      text NOT NULL REFERENCES loc.site,
    order_number text,
    client_code  text NOT NULL REFERENCES ref.client,
    dock_slot    text,
    status       text NOT NULL DEFAULT 'open'
                     CHECK (status IN ('open','received','putaway','cancelled')),
    received_utc timestamptz(3) NOT NULL DEFAULT now(),
    actor        text NOT NULL,
    -- IDEM-02: a receipt against the same external key may not be applied
    -- twice. NULLs stay DISTINCT here on purpose, unlike the grain constraint
    -- on inv.stored_item: a receipt with no idempotency key is legitimate and
    -- many of them must be able to coexist. NULLS NOT DISTINCT would allow
    -- exactly one keyless receipt ever.
    idem_key     text UNIQUE,
    FOREIGN KEY (site_id, order_number) REFERENCES rcv.inbound_order (site_id, order_number),
    FOREIGN KEY (site_id, dock_slot)    REFERENCES loc.slot (site_id, slot_id)
);

CREATE TABLE rcv.receipt_line (
    receipt_line_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    receipt_id    bigint NOT NULL REFERENCES rcv.receipt,
    line_number   integer NOT NULL,
    -- RCV-01 needs this: without a reference to the ordered line, a PO with
    -- two lines for the same item cannot be reconciled. Nullable because a
    -- blind receipt has no order.
    order_number  text,
    order_line    integer,
    site_id       text NOT NULL,
    client_code   text NOT NULL,
    item_number   text NOT NULL,
    hu_id         text,
    lot_code      text,
    fifo_date     date NOT NULL,
    qty_received  numeric(18,4) NOT NULL CHECK (qty_received > 0),
    uom           text NOT NULL REFERENCES ref.uom,
    UNIQUE (receipt_id, line_number),
    FOREIGN KEY (site_id, order_number, order_line)
        REFERENCES rcv.inbound_line (site_id, order_number, line_number),
    FOREIGN KEY (client_code, item_number) REFERENCES ref.item (client_code, item_number)
);

CREATE INDEX ON rcv.receipt_line (receipt_id) INCLUDE (item_number, qty_received);


-- ----------------------------------------------------------------- shp --

CREATE TABLE shp.outbound_order (
    site_id      text NOT NULL REFERENCES loc.site,
    order_number text NOT NULL,
    client_code  text NOT NULL REFERENCES ref.client,
    order_type   text NOT NULL DEFAULT 'standard' CHECK (order_type IN
                     ('standard','transfer_out','kit','return','launch')),
    status       text NOT NULL DEFAULT 'open' CHECK (status IN
                     ('open','allocated','released','picking','staged',
                      'loaded','shipped','cancelled')),
    dest_site    text REFERENCES loc.site,
    ship_date    date,
    priority     integer NOT NULL DEFAULT 50,
    created_utc  timestamptz(3) NOT NULL DEFAULT now(),
    PRIMARY KEY (site_id, order_number)
);

CREATE TABLE shp.outbound_line (
    site_id       text NOT NULL,
    order_number  text NOT NULL,
    line_number   integer NOT NULL,
    client_code   text NOT NULL,
    item_number   text NOT NULL,
    qty_ordered   numeric(18,4) NOT NULL CHECK (qty_ordered > 0),
    -- Derived from shp.allocation rows. ALLOC-01 asserts they agree; this
    -- column is a cache and the rows are the truth.
    qty_allocated numeric(18,4) NOT NULL DEFAULT 0 CHECK (qty_allocated >= 0),
    qty_picked    numeric(18,4) NOT NULL DEFAULT 0 CHECK (qty_picked >= 0),
    qty_shipped   numeric(18,4) NOT NULL DEFAULT 0 CHECK (qty_shipped >= 0),
    uom           text NOT NULL REFERENCES ref.uom,
    status        text NOT NULL DEFAULT 'open' CHECK (status IN
                      ('open','allocated','picking','picked','shipped','cancelled')),
    PRIMARY KEY (site_id, order_number, line_number),
    FOREIGN KEY (site_id, order_number) REFERENCES shp.outbound_order (site_id, order_number),
    FOREIGN KEY (client_code, item_number) REFERENCES ref.item (client_code, item_number),
    CONSTRAINT shipped_within_picked CHECK (qty_shipped <= qty_picked)
);

-- Allocation as rows. A quantity column cannot say what stock is reserved
-- FOR, so releasing one order means recomputing every other order's claim.
CREATE TABLE shp.allocation (
    allocation_id  bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    site_id        text NOT NULL,
    order_number   text NOT NULL,
    line_number    integer NOT NULL,
    stored_item_id bigint NOT NULL REFERENCES inv.stored_item,
    -- ALLOC-04: the surrogate FK above skips site_id, so ownership and site
    -- agreement are carried explicitly and checked by the procedure layer.
    client_code    text NOT NULL REFERENCES ref.client,
    qty_allocated  numeric(18,4) NOT NULL CHECK (qty_allocated > 0),
    status         text NOT NULL DEFAULT 'soft'
                       CHECK (status IN ('soft','hard','released','cancelled')),
    allocated_utc  timestamptz(3) NOT NULL DEFAULT now(),
    FOREIGN KEY (site_id, order_number, line_number)
        REFERENCES shp.outbound_line (site_id, order_number, line_number)
);

CREATE INDEX ON shp.allocation (site_id, order_number, line_number)
    INCLUDE (qty_allocated) WHERE status IN ('soft','hard');
CREATE INDEX ON shp.allocation (stored_item_id) WHERE status IN ('soft','hard');

CREATE TABLE shp.pick (
    pick_id       bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    site_id       text NOT NULL,
    order_number  text NOT NULL,
    line_number   integer NOT NULL,
    allocation_id bigint REFERENCES shp.allocation,
    slot_id       text NOT NULL,
    item_number   text NOT NULL,
    qty_to_pick   numeric(18,4) NOT NULL CHECK (qty_to_pick > 0),
    qty_picked    numeric(18,4) NOT NULL DEFAULT 0 CHECK (qty_picked >= 0),
    status        text NOT NULL DEFAULT 'ready' CHECK (status IN
                      ('ready','in_progress','short','complete','cancelled')),
    FOREIGN KEY (site_id, order_number, line_number)
        REFERENCES shp.outbound_line (site_id, order_number, line_number),
    FOREIGN KEY (site_id, slot_id) REFERENCES loc.slot (site_id, slot_id)
);

CREATE INDEX ON shp.pick (allocation_id) WHERE allocation_id IS NOT NULL;
CREATE INDEX ON shp.pick (site_id, status, slot_id);

CREATE TABLE shp.shipment (
    shipment_id  bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    site_id      text NOT NULL REFERENCES loc.site,
    bol_number   text,
    dest_site    text REFERENCES loc.site,
    carrier      text,
    staging_slot text,
    status       text NOT NULL DEFAULT 'staging'
                     CHECK (status IN ('staging','loading','shipped','cancelled')),
    shipped_utc  timestamptz(3),
    sailing_id   bigint,
    -- NULLs DISTINCT on purpose: several shipments can sit in 'staging' with
    -- no BOL assigned, and they are not duplicates of each other.
    UNIQUE (site_id, bol_number),
    FOREIGN KEY (site_id, staging_slot) REFERENCES loc.slot (site_id, slot_id)
);

CREATE TABLE shp.shipment_line (
    shipment_line_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    shipment_id  bigint NOT NULL REFERENCES shp.shipment,
    site_id      text NOT NULL,
    order_number text NOT NULL,
    line_number  integer NOT NULL,
    hu_id        text,
    qty_shipped  numeric(18,4) NOT NULL CHECK (qty_shipped > 0),
    FOREIGN KEY (site_id, order_number, line_number)
        REFERENCES shp.outbound_line (site_id, order_number, line_number)
);


-- ----------------------------------------------------------------- wrk --

CREATE TABLE wrk.work_q (
    wq_id         bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    site_id       text NOT NULL REFERENCES loc.site,
    task_type     text NOT NULL CHECK (task_type IN
                      ('pick','putaway','move','count','adjust',
                       'replenish','kit','load','unload')),
    status        text NOT NULL DEFAULT 'ready' CHECK (status IN
                      ('ready','assigned','in_progress','complete','cancelled')),
    priority      integer NOT NULL DEFAULT 50,
    assigned_user text,
    item_number   text,
    from_slot     text,
    to_slot       text,
    hu_id         text,
    qty           numeric(18,4),
    ref_type      text CHECK (ref_type IN ('inbound','outbound','count','sailing')),
    ref_key       text,
    -- The renderer reads these two to place a forklift: position is
    -- interpolated between from_slot and to_slot by elapsed fraction of
    -- (started_utc .. started_utc + duration). No view state anywhere.
    started_utc   timestamptz(3),
    duration_s    integer CHECK (duration_s > 0),
    created_utc   timestamptz(3) NOT NULL DEFAULT now(),
    completed_utc timestamptz(3),
    FOREIGN KEY (site_id, from_slot) REFERENCES loc.slot (site_id, slot_id),
    FOREIGN KEY (site_id, to_slot)   REFERENCES loc.slot (site_id, slot_id)
);

CREATE INDEX ON wrk.work_q (site_id, status, task_type, priority);
CREATE INDEX ON wrk.work_q (site_id, status) WHERE status = 'in_progress';


-- ----------------------------------------------------------------- net --
-- Phase 2. Declared now because the brief requires that adding the network
-- needs no migration.

CREATE TABLE net.vessel (
    vessel_id      text PRIMARY KEY,
    name           text NOT NULL,
    mode           text NOT NULL CHECK (mode IN
                       ('state_ferry','county_ferry','charter_boat',
                        'barge','truck','elevator_climber')),
    capacity_units numeric(18,4) NOT NULL CHECK (capacity_units > 0),
    operator       text
);

CREATE TABLE net.leg (
    leg_id            text PRIMARY KEY,
    origin_site       text NOT NULL REFERENCES loc.site,
    dest_site         text NOT NULL REFERENCES loc.site,
    mode              text NOT NULL,
    distance_km       numeric(10,3) NOT NULL CHECK (distance_km > 0),
    crossing_minutes  numeric(10,2) NOT NULL CHECK (crossing_minutes > 0),
    sailings_per_day  numeric(6,2)  NOT NULL CHECK (sailings_per_day > 0),
    fixed_cost        numeric(14,4) NOT NULL DEFAULT 0,
    variable_cost     numeric(14,6) NOT NULL DEFAULT 0,
    cancellation_rate numeric(5,4)  NOT NULL DEFAULT 0
                          CHECK (cancellation_rate BETWEEN 0 AND 1),
    -- Every number above is an assumption until sourced. The flag is in the
    -- schema so an unverified parameter cannot silently become a result.
    is_verified       boolean NOT NULL DEFAULT false,
    source_note       text,
    CHECK (origin_site <> dest_site)
);

CREATE TABLE net.sailing (
    sailing_id    bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    leg_id        text NOT NULL REFERENCES net.leg,
    vessel_id     text REFERENCES net.vessel,
    scheduled_utc timestamptz(3) NOT NULL,
    departed_utc  timestamptz(3),
    arrived_utc   timestamptz(3),
    status        text NOT NULL DEFAULT 'scheduled' CHECK (status IN
                      ('scheduled','loading','sailing','arrived',
                       'unloading','closed','cancelled')),
    manifest_qty  numeric(18,4) NOT NULL DEFAULT 0,
    -- NULLS NOT DISTINCT: vessel_id is nullable (a scheduled sailing may have
    -- no vessel assigned yet) and two unassigned sailings on the same leg at
    -- the same time are a duplicate, not two sailings.
    UNIQUE NULLS NOT DISTINCT (leg_id, scheduled_utc, vessel_id)
);

-- CONS-02: in-transit is a FIRST-CLASS RECORD with a sailing identity, never
-- a status flag on an inventory line. A flag cannot answer "which boat is it
-- on" and cannot survive the boat being cancelled.
CREATE TABLE net.in_transit (
    in_transit_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    sailing_id    bigint NOT NULL REFERENCES net.sailing,
    origin_site   text NOT NULL REFERENCES loc.site,
    dest_site     text NOT NULL REFERENCES loc.site,
    client_code   text NOT NULL REFERENCES ref.client,
    item_number   text NOT NULL,
    lot_code      text,
    fifo_date     date,
    hu_id         text,
    qty           numeric(18,4) NOT NULL CHECK (qty > 0),
    uom           text NOT NULL REFERENCES ref.uom,
    dispatched_utc timestamptz(3) NOT NULL DEFAULT now(),
    received_utc   timestamptz(3),
    shipment_id    bigint REFERENCES shp.shipment,
    CHECK (origin_site <> dest_site)
);

CREATE INDEX ON net.in_transit (sailing_id);
CREATE INDEX ON net.in_transit (dest_site) WHERE received_utc IS NULL;

-- IDEM-01: acknowledging a sailing twice produces exactly ONE receipt. The
-- unique constraint is the defence, not application logic, because a sender
-- that does not get an ack WILL resend.
CREATE TABLE net.transfer_ack (
    transfer_ack_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    sailing_id    bigint NOT NULL REFERENCES net.sailing,
    leg_seq       integer NOT NULL DEFAULT 1,
    receipt_id    bigint REFERENCES rcv.receipt,
    acked_utc     timestamptz(3) NOT NULL DEFAULT now(),
    actor         text NOT NULL,
    UNIQUE (sailing_id, leg_seq)
);


-- ----------------------------------------------------------------- cfg --

CREATE TABLE cfg.setting (
    site_id     text NOT NULL REFERENCES loc.site,
    setting_key text NOT NULL,
    data_type   text NOT NULL CHECK (data_type IN ('text','number','flag')),
    value_text  text,
    value_num   numeric(18,4),
    value_flag  boolean,
    description text NOT NULL,
    updated_utc timestamptz(3) NOT NULL DEFAULT now(),
    PRIMARY KEY (site_id, setting_key),
    CHECK (
        (data_type = 'text'   AND value_text IS NOT NULL AND value_num IS NULL AND value_flag IS NULL) OR
        (data_type = 'number' AND value_num  IS NOT NULL AND value_text IS NULL AND value_flag IS NULL) OR
        (data_type = 'flag'   AND value_flag IS NOT NULL AND value_text IS NULL AND value_num  IS NULL))
);

CREATE TABLE cfg.error_code (
    error_code       text PRIMARY KEY,
    category         text NOT NULL,
    severity         text NOT NULL CHECK (severity IN ('info','warn','error','fatal')),
    message_template text NOT NULL,
    log_minimum      text NOT NULL
);


-- --------------------------------------------------------------- views --

-- What the renderer reads for the pallet tier.
CREATE VIEW inv.v_on_hand AS
SELECT si.stored_item_id, si.site_id, si.slot_id, si.client_code,
       si.item_number, si.lot_code, si.fifo_date, si.actual_qty, si.uom, si.status,
       s.floor, s.aisle, s.side, s.bay, s.lvl, s.position,
       s.x_m, s.y_m, s.z_m, s.px_m, s.py_m, s.pz_m,
       COALESCE(a.qty_reserved, 0)                 AS qty_reserved,
       si.actual_qty - COALESCE(a.qty_reserved, 0) AS qty_available
FROM   inv.stored_item si
JOIN   loc.slot s ON s.site_id = si.site_id AND s.slot_id = si.slot_id
LEFT JOIN LATERAL (
         SELECT SUM(al.qty_allocated) AS qty_reserved
         FROM   shp.allocation al
         WHERE  al.stored_item_id = si.stored_item_id
           AND  al.status IN ('soft','hard')
       ) a ON true;

-- VAR-01, the variance report, from day one rather than added when the
-- numbers stop matching. Shrink is a named term, not a residual: computed as
-- whatever balances the equation, it could never detect anything.
CREATE VIEW inv.v_variance AS
WITH onhand AS (
    SELECT site_id, client_code, item_number, SUM(actual_qty) AS qty
    FROM inv.stored_item GROUP BY 1,2,3),
transit AS (
    SELECT dest_site AS site_id, client_code, item_number, SUM(qty) AS qty
    FROM net.in_transit WHERE received_utc IS NULL GROUP BY 1,2,3),
ledger AS (
    SELECT site_id, client_code, item_number,
           SUM(qty_delta) FILTER (WHERE tran_type IN ('receipt','transfer_in','kit_produce')) AS received,
           -SUM(qty_delta) FILTER (WHERE tran_type IN ('ship','transfer_out','kit_consume')) AS consumed,
           -SUM(qty_delta) FILTER (WHERE tran_type = 'shrink') AS shrink
    FROM inv.movement GROUP BY 1,2,3)
SELECT COALESCE(o.site_id, t.site_id, l.site_id)         AS site_id,
       COALESCE(o.client_code, t.client_code, l.client_code) AS client_code,
       COALESCE(o.item_number, t.item_number, l.item_number) AS item_number,
       COALESCE(o.qty, 0)        AS qty_on_hand,
       COALESCE(t.qty, 0)        AS qty_in_transit,
       COALESCE(l.received, 0)   AS qty_received,
       COALESCE(l.consumed, 0)   AS qty_consumed,
       COALESCE(l.shrink, 0)     AS qty_shrink,
       (COALESCE(o.qty,0) + COALESCE(t.qty,0))
         - (COALESCE(l.received,0) - COALESCE(l.consumed,0) - COALESCE(l.shrink,0))
                                 AS variance
FROM onhand o
FULL JOIN transit t USING (site_id, client_code, item_number)
FULL JOIN ledger  l USING (site_id, client_code, item_number);

-- What the renderer reads for the forklift tier: tasks in flight, with the
-- elapsed fraction that places the model between from_slot and to_slot.
CREATE VIEW wrk.v_in_flight AS
SELECT w.wq_id, w.site_id, w.task_type, w.assigned_user, w.hu_id, w.qty,
       w.from_slot, w.to_slot, w.started_utc, w.duration_s,
       LEAST(1.0, GREATEST(0.0,
           EXTRACT(EPOCH FROM (now() - w.started_utc)) / w.duration_s))::numeric(6,5)
           AS elapsed_fraction,
       f.x_m AS from_x, f.y_m AS from_y, f.z_m AS from_z,
       f.px_m AS from_px, f.py_m AS from_py, f.pz_m AS from_pz,
       t.x_m AS to_x,   t.y_m AS to_y,   t.z_m AS to_z,
       t.px_m AS to_px, t.py_m AS to_py, t.pz_m AS to_pz
FROM   wrk.work_q w
LEFT JOIN loc.slot f ON f.site_id = w.site_id AND f.slot_id = w.from_slot
LEFT JOIN loc.slot t ON t.site_id = w.site_id AND t.slot_id = w.to_slot
WHERE  w.status = 'in_progress' AND w.started_utc IS NOT NULL AND w.duration_s IS NOT NULL;

COMMIT;
