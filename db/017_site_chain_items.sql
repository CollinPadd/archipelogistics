-- =========================================================================
-- archipelago 017_site_chain_items.sql
-- PostgreSQL 16. Idempotent. Independent of db/016 (GUE-01's chain items).
--
-- Items the collection yards' and Fidalgo's procedure chains need
-- (docs/site-chain.md, the `chain` block in params/site-*.json). Until
-- 2026-12-23 every site ran FID-01's hard-coded tank-kitting chain, so
-- ref.item only held that chain's five items. Each site now declares its own
-- chain and every item a chain names must exist here, with uom_base equal
-- to the uom the chain declares.
--
-- What each item is FOR, and which chain hands it to which:
--   CROP-FIELD    SJI-01 receives it from the four San Juan farm plots,
--                 ungraded; grades it into CROP-BULK (defined in db/016).
--   ORE-RUN       ORC-01 receives it from the Waldron pit unscreened
--                 (Waldron is off-grid, so no screen at the pit -
--                 ASSUMPTION); ORC-01 screens it into ORE-RAW.
--   ORE-RAW       screened raw ore. LOP-01 receives it from Decatur, Center,
--                 Obstruction and Blakely and consolidates it; ORC-01 makes
--                 it from ORE-RUN. Both yards SHIP ORE-RAW, so it is what
--                 GUE-01 receives and smelts into ORE-INGOT (db/016).
--                 Collection yards do not smelt.
--   PAYLOAD-CRATE returnable elevator payload crate. ORBL-owned on purpose:
--                 PACK-CRATE (003) belongs to ARCH, and Kit refuses to mix
--                 clients' stock in one kit, so an ORBL payload cannot be
--                 crated in an ARCH crate.
--   CRATE-KIT     SHW-01's product: an inspected PAYLOAD-CRATE with one
--                 CONSUM-GAS cylinder strapped in. FID-01 consumes it.
--   CRATED-ITEM   FID-01 intermediate: GUE-PRODUCT in its crate, not yet
--                 purged.
--   ELEV-PAYLOAD  FID-01's product: the crated, purged, sealed payload that
--                 rides the climber.
--
-- weight_kg: 003 sets RAW-ALLOY (uom KG) to 1100, which reads as a pallet
-- weight, not a per-kilogram weight; the column's unit is not documented.
-- For KG items here it is 1 (a kilogram of base unit), for EA items it is
-- the weight of one each. ASSUMPTION throughout; reported as an open
-- question rather than resolved by copying 003's convention.
-- Every description and number below is ASSUMPTION.
-- =========================================================================

BEGIN;

INSERT INTO ref.item (item_number, client_code, description, uom_base,
                      is_lot_tracked, is_serialized, shelf_life_days,
                      velocity_class, weight_kg) VALUES
    ('CROP-FIELD',    'ORBL', 'Field crop, ungraded, as harvested',            'KG', true,  false,    7, 'A',    1),
    ('ORE-RUN',       'ORBL', 'Run-of-mine ore, unscreened',                   'KG', true,  false, NULL, 'B',    1),
    ('ORE-RAW',       'ORBL', 'Raw ore, screened, unsmelted',                  'KG', true,  false, NULL, 'A',    1),
    ('PAYLOAD-CRATE', 'ORBL', 'Returnable elevator payload crate',             'EA', false, false, NULL, 'C',   60),
    ('CRATE-KIT',     'ORBL', 'Inspected payload crate with purge cylinder',   'EA', true,  false, NULL, 'C',  135),
    ('CRATED-ITEM',   'ORBL', 'Finished item in payload crate, not purged',    'EA', true,  false, NULL, 'C', NULL),
    ('ELEV-PAYLOAD',  'ORBL', 'Elevator payload, crated, purged and sealed',   'EA', true,  false, NULL, 'C', NULL)
ON CONFLICT (client_code, item_number) DO NOTHING;

COMMIT;
