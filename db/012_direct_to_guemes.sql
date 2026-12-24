-- =========================================================================
-- archipelago 012_direct_to_guemes.sql
-- PostgreSQL 16. Forward-only. Run once, after 011.
--
-- SINCLAIR AND CYPRESS NOW SAIL STRAIGHT TO GUEMES. An owner's decision,
-- taken 2026-12-23: the raw material they produce (ore from Cypress, the
-- drilled product from Sinclair) is consumed at the Guemes works, so landing
-- it at Anacortes only to put it back on the county ferry added a terminal
-- touch and a crossing to material that can already see where it is going.
--
--   CHTR-CYP-FID  9.404 km  ->  CHTR-CYP-GUE  4.886 km  (-48%)
--   CHTR-SIN-FID 11.685 km  ->  CHTR-SIN-GUE  7.123 km  (-39%)
--
-- The two Fidalgo legs are RETIRED, not kept beside the new ones: nothing
-- references them (net.sailing and net.leg_attribute_source hold no row for
-- either, checked before this was written), and a leg left in net.leg is a
-- leg the page draws and the planner may choose.
--
-- DISTANCES come from tools/route_legs.py: the same 75 m water mask, A* and
-- line-of-sight simplification as tools/geography.py, run over the island
-- rings already in out/network/geography.json. Positive control: re-routing
-- the two retired legs and CHTR-BUR-FID that way reproduced their stored
-- tracks to within 0.6%. The Guemes end snaps to the nearest water to the
-- GUE-01 centroid, on the island's west shore in Bellingham Channel, 1.2 km
-- from the works; the landside 1.2 km is drayage and is not in distance_km,
-- per the 010 convention.
--
-- CROSSING TIME is the track at 10 knots, the same ASSUMPTION every charter
-- leg in 009 carries. Sailings per day, cost and cancellation rate are copied
-- from the legs they replace. Every number here is unverified.
-- =========================================================================

BEGIN;

INSERT INTO net.leg (leg_id, origin_site, dest_site, mode, distance_km,
                     crossing_minutes, sailings_per_day, fixed_cost, variable_cost,
                     cancellation_rate, is_verified, source_note, distance_basis) VALUES
    ('CHTR-CYP-GUE', 'NFI-CYP', 'GUE-01', 'charter_boat', 4.886, 15.83, 1.00, 0, 0, 0.0800, false,
     'ASSUMPTION, same basis as CHTR-BUR-FID. REPLACES CHTR-CYP-FID (db/012): Cypress ore is consumed at the Guemes works, so it lands there directly instead of at Anacortes. Water-routed 4.886 km to the Guemes west shore; crossing at an assumed 10 knots.',
     'water_routed_astar'),
    ('CHTR-SIN-GUE', 'NFI-SIN', 'GUE-01', 'charter_boat', 7.123, 23.08, 1.00, 0, 0, 0.0800, false,
     'ASSUMPTION, same basis as CHTR-BUR-FID. REPLACES CHTR-SIN-FID (db/012): Sinclair drilled product is consumed at the Guemes works, so it lands there directly, down Bellingham Channel, instead of at Anacortes. Water-routed 7.123 km; crossing at an assumed 10 knots.',
     'water_routed_astar');

INSERT INTO net.leg_attribute_source (leg_id, attribute, value_num, is_verified, basis, source_url) VALUES
    ('CHTR-CYP-GUE', 'route', NULL, false,
     'INVENTED, as every charter leg is. Owner''s decision 2026-12-23 to land Cypress material at the works that consumes it.',
     NULL),
    ('CHTR-SIN-GUE', 'route', NULL, false,
     'INVENTED, as every charter leg is. Owner''s decision 2026-12-23 to land Sinclair material at the works that consumes it.',
     NULL),
    ('CHTR-CYP-GUE', 'distance_km', 4.886, false,
     'water_routed_astar by tools/route_legs.py over the decimated OSM island rings in out/network/geography.json; checked for land crossings against those rings only.',
     NULL),
    ('CHTR-SIN-GUE', 'distance_km', 7.123, false,
     'water_routed_astar by tools/route_legs.py over the decimated OSM island rings in out/network/geography.json; checked for land crossings against those rings only.',
     NULL);

-- Retire the Fidalgo legs. Guarded: if anything has come to reference them
-- since this was written, the DELETE fails on the foreign key and the whole
-- migration rolls back, which is the right outcome.
DELETE FROM net.leg WHERE leg_id IN ('CHTR-CYP-FID', 'CHTR-SIN-FID');

COMMIT;
