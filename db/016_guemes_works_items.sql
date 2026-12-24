-- =========================================================================
-- archipelago 016_guemes_works_items.sql
-- PostgreSQL 16. Idempotent.
--
-- The items GUE-01's own procedure chain needs (params/site-gue.json
-- `chain`, docs/site-chain.md). Guemes Island Works is the one site that
-- MAKES something, so its chain is unlike any other warehouse's:
--
--   THE TAP. Drilled oil from Sinclair and Cypress arrives in casks
--   (OIL-CASK, litres). A cask is put on tap like a cask of beer or a drum of
--   fruit puree: a measured draw (OIL-DRAW) comes off it and the remainder
--   stays in the cask, on the tap cell, as on-hand stock the WMS still
--   counts. The draw is cut with DILUENT to a declared ratio into OIL-BLEND.
--
--   THE FACTORY, beside the warehouse. Raw ore (ORE-RAW, db/017) from the
--   Lopez and Orcas yards is smelted into ORE-INGOT; harvested crop
--   (CROP-BULK) from San Juan has its key minerals leached out into a
--   concentrate (MIN-CONC); the ingots are processed with the concentrate
--   into ALLOY-BILLET; the billet and the oil blend make the works' product
--   (GUE-PRODUCT), which ships to Fidalgo for the elevator.
--
-- Every description, shelf life and weight is ASSUMPTION. weight_kg follows
-- db/017's reading: 1 for a KG item, one unit's weight for EA, NULL for
-- litres (density not declared).
-- =========================================================================

BEGIN;

-- Litres. ref.uom had no volume unit until now: every item before the tap
-- was counted, weighed or measured in length. base_qty 1 because L is its
-- own base (nothing converts to it).
INSERT INTO ref.uom (uom, description, base_qty) VALUES ('L', 'litre', 1)
ON CONFLICT (uom) DO NOTHING;

INSERT INTO ref.item (item_number, client_code, description, uom_base,
                      is_lot_tracked, is_serialized, shelf_life_days,
                      velocity_class, weight_kg) VALUES
    ('OIL-CASK',     'ORBL', 'Drilled oil, in a 200 L tapping cask',              'L',  true, false, NULL, 'A', NULL),
    ('OIL-DRAW',     'ORBL', 'Oil drawn off a cask on tap, undiluted',            'L',  true, false,    2, 'A', NULL),
    ('DILUENT',      'ORBL', 'Blending diluent, bulk tote',                       'L',  true, false, NULL, 'B', NULL),
    ('OIL-BLEND',    'ORBL', 'Oil cut with diluent to the declared ratio',        'L',  true, false,   30, 'A', NULL),
    ('CROP-BULK',    'ORBL', 'Graded crop, bulk, for mineral extraction',         'KG', true, false,    7, 'A',    1),
    ('MIN-CONC',     'ORBL', 'Key-mineral concentrate leached from crop',         'KG', true, false, NULL, 'B',    1),
    ('ORE-INGOT',    'ORBL', 'Smelted mineral ingot',                             'KG', true, false, NULL, 'B',    1),
    ('ALLOY-BILLET', 'ORBL', 'Ingot processed with mineral concentrate, billet',  'KG', true, false, NULL, 'B',    1),
    ('GUE-PRODUCT',  'ORBL', 'Guemes Works product: billet part charged with oil blend', 'EA', true, false, NULL, 'C', NULL)
ON CONFLICT (client_code, item_number) DO NOTHING;

COMMIT;
