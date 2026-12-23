-- =========================================================================
-- archipelago 003_seed_ref.sql
-- PostgreSQL 16. Idempotent. Run after 002_ops_idempotency.sql.
--
-- Reference master data, without which no operation can execute: every
-- quantity-bearing table references ref.item and ref.uom, and ref.item
-- references ref.client.
--
-- This is SEED, not fixture. It is the smallest set of clients, units and
-- items that lets the Phase 1 flow run end to end. It is deliberately NOT
-- test data: the test suite creates and rolls back its own rows. Anything
-- here is something a real site would also have.
--
-- UOM-01: every quantity converts to the item's base unit. base_qty is that
-- conversion factor, expressed in the base unit of the item. A network that
-- moves material between sites in different units and reconciles in raw
-- counts balances incorrectly and looks correct, so the factor is data and
-- not a constant in code.
-- =========================================================================

BEGIN;

INSERT INTO ref.uom (uom, description, base_qty) VALUES
    ('EA',     'each',                            1),
    ('CS',     'case of 12 each',                12),
    ('PL',     'pallet of 48 cases',            576),
    ('KG',     'kilogram',                        1),
    ('M',      'metre',                           1)
ON CONFLICT (uom) DO UPDATE
    SET description = EXCLUDED.description, base_qty = EXCLUDED.base_qty;

INSERT INTO ref.client (client_code, name, is_active) VALUES
    ('ARCH', 'Archipelago Logistics (own stock)', true),
    ('ORBL', 'Orbital Launch Services',           true)
ON CONFLICT (client_code) DO UPDATE
    SET name = EXCLUDED.name, is_active = EXCLUDED.is_active;

-- Items. velocity_class is populated because slot_optimization is a deferred
-- feature that must not require a backfill, per params.deferred_but_designed_for.
INSERT INTO ref.item (item_number, client_code, description, uom_base,
                      is_lot_tracked, is_serialized, shelf_life_days,
                      velocity_class, weight_kg) VALUES
    ('RAW-ALLOY',  'ORBL', 'Aluminium-lithium stock, rolled',  'KG', true,  false, NULL, 'A', 1100),
    ('RAW-COMP',   'ORBL', 'Carbon composite prepreg roll',    'M',  true,  false,  180, 'B',  420),
    ('FAB-TANK',   'ORBL', 'Fabricated tank section',          'EA', true,  true,  NULL, 'C',  900),
    ('CONSUM-GAS', 'ORBL', 'Inert purge gas cylinder',         'EA', false, false, NULL, 'A',   75),
    ('PACK-CRATE', 'ARCH', 'Returnable shipping crate',        'EA', false, false, NULL, 'C',   35)
ON CONFLICT (client_code, item_number) DO UPDATE
    SET description = EXCLUDED.description, uom_base = EXCLUDED.uom_base,
        is_lot_tracked = EXCLUDED.is_lot_tracked,
        velocity_class = EXCLUDED.velocity_class;

-- Reason codes. requires_note is true wherever the code alone does not say
-- what happened - an adjustment with no explanation is a number nobody can
-- audit later.
INSERT INTO ref.reason_code (reason_code, description, applies_to, requires_note) VALUES
    ('RCV-OK',     'Received as expected',              'receipt',    false),
    ('RCV-OVER',   'Received more than ordered',        'receipt',    true),
    ('RCV-SHORT',  'Received less than ordered',        'receipt',    true),
    ('RCV-DAMAGE', 'Received damaged, quarantined',     'receipt',    true),
    ('PUT-OK',     'Putaway to assigned slot',          'putaway',    false),
    ('PUT-ALT',    'Putaway to alternate slot',         'putaway',    true),
    ('PICK-OK',    'Picked as allocated',               'pick',       false),
    ('PICK-SHORT', 'Short pick, stock not at slot',     'pick',       true),
    ('SHIP-OK',    'Shipped against BOL',               'ship',       false),
    ('ADJ-COUNT',  'Adjustment from cycle count',       'adjustment', true),
    ('ADJ-SHRINK', 'Shrink, cause unknown',             'adjustment', true)
ON CONFLICT (reason_code) DO UPDATE
    SET description = EXCLUDED.description, applies_to = EXCLUDED.applies_to,
        requires_note = EXCLUDED.requires_note;

COMMIT;
