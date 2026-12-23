-- =========================================================================
-- archipelago 005_kit_and_charge_codes.sql
-- PostgreSQL 16. Forward-only. Run once, after 004_provenance_and_accessorials.sql.
--
-- 001 through 004 are APPLIED. They are never edited; a migration that is
-- already in a database is a historical fact, and editing one means two
-- databases that both claim to be at version 004 and are not. Everything
-- below is additive.
--
-- TWO THINGS, and they are the two halves of the same session:
--
--   1. ops.idempotency gains 'kit'. The Kit operation consumes components
--      and produces a finished good, so it is a seventh keyed operation and
--      the CHECK that enumerates them has to admit it. The CHECK is an
--      enumeration rather than free text for the same reason
--      ref.reason_code is a table: an operation name that is a typo is an
--      operation whose replays are not protected, and nothing would say so.
--
--   2. cost.charge_code is seeded. 004 created the registry and left it
--      empty; a registry with no rows is a foreign key nobody can satisfy.
--
-- WHAT IS DELIBERATELY NOT HERE: rates.
--
-- cost.charge_code carries no rate column and this file adds none. A rate is
-- not a property of a charge type - it is a property of a contract with a
-- carrier at a date, and this project has no carrier contract. Rates
-- therefore live on cost.accessorial.unit_rate, one per charge line, beside
-- the is_verified flag and the rate_basis string that says where the number
-- came from. Putting a rate in this seed would make it look like reference
-- data, which is exactly how an assumption becomes a fact.
--
-- NO FUNCTIONS, NO TRIGGERS. Settled 2026-12-22.
-- =========================================================================

BEGIN;

-- ------------------------------------------------- 1. the kit operation

-- The constraint is dropped and recreated under the SAME name PostgreSQL
-- generated in 002, so pg_constraint looks the way the test suite's
-- ConstraintMatching() helper and any future migration expect. A new name
-- here would leave two spellings of one rule across two databases.
ALTER TABLE ops.idempotency
    DROP CONSTRAINT idempotency_operation_check;

ALTER TABLE ops.idempotency
    ADD CONSTRAINT idempotency_operation_check CHECK (operation IN
        ('create_inbound_order','receive','putaway',
         'pick','ship','issue_bol',
         -- ADDED 005. Kitting is the operation provenance exists for: after
         -- it runs, the components are at zero and the only record of what
         -- the finished good is made of is prov.lineage.
         'kit'));


-- ------------------------------------------- 2. the charge-code registry

-- WHAT THE GEOGRAPHY ACTUALLY IS, because the codes below encode it and a
-- later reader will otherwise assume one ferry system where there are two:
--
--   * Washington State Ferries runs Anacortes to Lopez, Shaw, Orcas and
--     San Juan. Interisland sailings exist. Vehicle space is reservable on
--     most sailings and a commercial trailer is a separate fare class from
--     a car.
--   * The Guemes Island ferry is SKAGIT COUNTY, not WSF. It is a short
--     crossing from the Anacortes waterfront, a small vessel, no
--     reservations, and its capacity is the binding thing about it rather
--     than its crossing time.
--   * Sinclair, Burrows, Waldron, Blakely, Cypress, Decatur, Center and
--     Obstruction have NO scheduled ferry at all. Material from them arrives
--     by charter or landing craft, which is why
--     'inbound_receipt_from_non_ferry_island' is a CONS-01 exemption: the
--     origin is outside the modeled network entirely.
--
-- Those three facts produce three different linehaul codes, and collapsing
-- them into one 'ferry' code would average a county ferry fare against a
-- chartered landing craft and call the result a freight rate.
--
-- basis is the DIMENSION of the quantity, so that amount = qty * unit_rate
-- is dimensionally honest. is_accessorial is false for the categories that
-- are not accessorials, so cost.accessorial can be filtered to the
-- surcharges without pattern-matching on the code string.

INSERT INTO cost.charge_code (charge_code, description, category, basis, is_accessorial) VALUES

    -- ---- linehaul: the move itself -------------------------------------
    ('LH-WSF-TRAILER', 'WSF Anacortes-San Juan Islands, commercial trailer with driver, one sailing',
                                                      'linehaul',    'per_sailing', false),
    ('LH-WSF-DROP',    'WSF Anacortes-San Juan Islands, unaccompanied (dropped) trailer, one sailing',
                                                      'linehaul',    'per_sailing', false),
    ('LH-WSF-INTER',   'WSF interisland sailing, Lopez/Shaw/Orcas/San Juan, trailer with driver',
                                                      'linehaul',    'per_sailing', false),
    ('LH-GUEMES',      'Skagit County Guemes Island ferry, Anacortes-Guemes, vehicle with driver',
                                                      'linehaul',    'per_sailing', false),
    ('LH-CHARTER',     'Chartered landing craft to a non-ferry island (Sinclair, Burrows, Waldron, Blakely, Cypress, Decatur, Center, Obstruction)',
                                                      'linehaul',    'per_sailing', false),
    ('LH-DRAY',        'Mainland drayage, Anacortes terminal to shipper or consignee',
                                                      'linehaul',    'per_pallet',  false),

    -- ---- accessorial: the surcharges the ferry network creates ----------
    -- These are the codes the whole cost model exists to count. A linehaul
    -- rate is a tariff lookup; the accessorials are what makes island
    -- freight cost what it costs, and they are also the ones a spreadsheet
    -- model omits because nobody is billed for them on a line of their own.
    ('AC-FERRY-WAIT',  'Tractor and driver waiting in the ferry holding lot for a sailing',
                                                      'accessorial', 'per_hour',    true),
    ('AC-SAILING-MISS','Sailing missed, load held for the next departure',
                                                      'accessorial', 'flat',        true),
    ('AC-SAILING-CANCEL','Sailing cancelled (weather or vessel), load reloaded to a later sailing',
                                                      'accessorial', 'flat',        true),
    ('AC-RESERVATION', 'WSF vehicle reservation change or no-show penalty',
                                                      'accessorial', 'flat',        true),
    ('AC-DETENTION',   'Detention at origin or destination beyond free time',
                                                      'accessorial', 'per_hour',    true),
    ('AC-TIDAL-WINDOW','Beach or barge landing restricted to a tidal window, standby outside it',
                                                      'accessorial', 'per_hour',    true),
    ('AC-OVERSIZE',    'Over-length or over-height load occupying more than one vehicle space',
                                                      'accessorial', 'per_sailing', true),

    -- ---- handling: labour and equipment touching the pallet -------------
    ('HD-LOADOUT',     'Load out from staging to trailer',
                                                      'handling',    'per_pallet',  false),
    ('HD-RECEIVE',     'Receive and dock-check an inbound pallet',
                                                      'handling',    'per_pallet',  false),
    ('HD-LIFT',        'Inter-floor pallet move on a vertical reciprocating conveyor',
                                                      'handling',    'per_pallet',  false),
    ('HD-BEACH-XFER',  'Transfer between a landing craft and shore at an unimproved beach',
                                                      'handling',    'per_pallet',  false),

    -- ---- storage: time, not motion --------------------------------------
    ('ST-PALLET-DAY',  'Storage, one pallet position, one day',
                                                      'storage',     'per_pallet',  false),
    ('ST-STAGING-HOLD','Staging lane occupied awaiting a sailing',
                                                      'storage',     'per_hour',    true),

    -- ---- production: kitting at the Guemes work area --------------------
    ('PR-KIT-LABOR',   'Kitting station labour',       'production',  'per_hour',    false),
    ('PR-KIT-UNIT',    'Kitting, per finished good produced',
                                                      'production',  'per_unit',    false)

ON CONFLICT (charge_code) DO UPDATE
    SET description    = EXCLUDED.description,
        category       = EXCLUDED.category,
        basis          = EXCLUDED.basis,
        is_accessorial = EXCLUDED.is_accessorial;

COMMENT ON TABLE cost.charge_code IS
    'Charge-type registry, seeded by db/005. Carries NO rate: a rate belongs '
    'to a contract with a carrier at a date, not to a charge type, and lives '
    'on cost.accessorial beside is_verified and rate_basis.';

COMMIT;
