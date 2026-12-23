-- =========================================================================
-- archipelago 011_osm_routed_distances.sql
-- PostgreSQL 16. Forward-only. Run once, after 010.
--
-- GENERATED from out/network/geography.json. Do not hand-edit the numbers;
-- regenerate instead, so a distance in this file always matches the polyline
-- that produced it.
--
-- WHAT db/010 GOT WRONG, AND HOW IT WAS FOUND.
--
-- 010 settled on 'great_circle_site_to_site' as the convention for charter
-- legs and a hand-traced polyline for the ferries. Drawing the result over a
-- real chart and testing it against OSM coastline showed the straight-line
-- convention is not merely imprecise - it is impossible.
--
--   ALL 14 straight site-to-site lines sail through land.
--
-- That was proved by a positive control: the validator was pointed at the
-- straight lines first, and named the islands each one crosses. Anacortes to
-- Friday Harbor goes through Decatur and Lopez. Anacortes to Orcas, Shaw and
-- Lopez all cross Blakely. The county crossing goes through both Fidalgo and
-- Guemes. A convention under which every single leg is impossible is not a
-- convention, it is a placeholder.
--
-- WHAT REPLACES IT.
--
--   osm_ferry_way      - the sailed track, from OSM route=ferry ways, which
--                        are contributors' tracings of the real routes and
--                        carry object ids. Used for the state and county
--                        ferries.
--   water_routed_astar - A* over a 75 m water mask rasterised from OSM
--                        coastline, then line-of-sight simplified. Used for
--                        the charter legs, which have no published route
--                        because no operator exists. UNSOURCED and flagged.
--
-- Every final polyline was tested against the full raw coastline, 2,241 ways
-- and 75,333 segments, independently of the rings used to plan them. None
-- crosses land.
--
-- THREE CORRECTIONS THE ROUTING EXPOSED, all of which change a conclusion:
--
-- 1. CHTR-BUR-FID was understated by 61%. Its straight line ran THROUGH
--    Fidalgo; a boat must round Shannon Point and come up Guemes Channel.
--    This matters beyond the number: the seeded justification for routing
--    Burrows to Fidalgo rather than Lopez compared 6.659 km against
--    17.015 km, and the 6.659 was itself a through-land figure. THE ROUTING
--    DECISION RESTS ON A DISTANCE THAT CANNOT BE SAILED and should be
--    re-taken on water distance. Not changed here - that needs the owner.
--
-- 2. CHTR-WAL-ORC was understated by 28%. Its straight line crosses Orcas.
--    The real path runs down President Channel, around the west end, and
--    through Wasp Passage.
--
-- 3. The county crossing was overstated by 46%, and the note defending it
--    does not survive its own arithmetic. That note claimed 1.840 km is
--    within 6% of the county's published 0.7-mile run. 0.7 mi is 1.127 km,
--    so 1.840 is 63% OVER it, not 6%. OSM dock-to-dock is 1.000 km, which is
--    11% under. The 0.7-mile claim itself was not independently sourced.
--
-- TERMINAL COORDINATES ARE NOW SOURCED, which makes them the first verified
-- spatial data in this project. All seven are OSM amenity=ferry_terminal
-- nodes with ids. The Guemes county landing had been wrong by 973 m, almost
-- entirely in longitude, which is part of why its leg read long.
--
-- STILL NOT VERIFIED: crossing_minutes is untouched and remains ASSUMPTION;
-- charter routes are navigable only in the sense of not being on land, since
-- depth, rocks, current and traffic separation are not modelled; and site
-- coordinates remain island centroids rather than real landings.
-- =========================================================================

BEGIN;

ALTER TABLE net.leg DROP CONSTRAINT IF EXISTS leg_distance_basis_check;
ALTER TABLE net.leg DROP CONSTRAINT IF EXISTS net_leg_distance_basis_check;

DO $$
DECLARE c text;
BEGIN
  SELECT conname INTO c FROM pg_constraint
   WHERE conrelid = 'net.leg'::regclass AND contype = 'c'
     AND pg_get_constraintdef(oid) ILIKE '%distance_basis%';
  IF c IS NOT NULL THEN EXECUTE format('ALTER TABLE net.leg DROP CONSTRAINT %I', c); END IF;
END $$;

ALTER TABLE net.leg ADD CONSTRAINT leg_distance_basis_check
    CHECK (distance_basis IN ('great_circle_site_to_site','terminal_to_terminal',
                              'sailed_track_traced','osm_ferry_way','water_routed_astar'));

-- Terminal coordinates, now OSM-sourced and verified.
UPDATE plan.terminal SET lat = 48.519070, lon = -122.623605,
       is_verified = true,
       position_basis = 'SOURCED OSM node/243582118 amenity=ferry_terminal. Replaces an approximate coordinate.'
 WHERE terminal_id = 'CTY-ANA';
UPDATE plan.terminal SET lat = 48.528025, lon = -122.624664,
       is_verified = true,
       position_basis = 'SOURCED OSM node/2198540170 amenity=ferry_terminal. Replaces an approximate coordinate.'
 WHERE terminal_id = 'CTY-GUE';
UPDATE plan.terminal SET lat = 48.507375, lon = -122.677500,
       is_verified = true,
       position_basis = 'SOURCED OSM node/2937923212 amenity=ferry_terminal. Replaces an approximate coordinate.'
 WHERE terminal_id = 'WSF-ANA';
UPDATE plan.terminal SET lat = 48.570843, lon = -122.883081,
       is_verified = true,
       position_basis = 'SOURCED OSM node/30181971 amenity=ferry_terminal. Replaces an approximate coordinate.'
 WHERE terminal_id = 'WSF-LOP';
UPDATE plan.terminal SET lat = 48.597296, lon = -122.943609,
       is_verified = true,
       position_basis = 'SOURCED OSM node/1068783337 amenity=ferry_terminal. Replaces an approximate coordinate.'
 WHERE terminal_id = 'WSF-ORC';
UPDATE plan.terminal SET lat = 48.584669, lon = -122.929769,
       is_verified = true,
       position_basis = 'SOURCED OSM node/30168895 amenity=ferry_terminal. Replaces an approximate coordinate.'
 WHERE terminal_id = 'WSF-SHW';
UPDATE plan.terminal SET lat = 48.535678, lon = -123.013985,
       is_verified = true,
       position_basis = 'SOURCED OSM node/30180953 amenity=ferry_terminal. Replaces an approximate coordinate.'
 WHERE terminal_id = 'WSF-SJI';

-- Leg distances, from the routed polylines.
UPDATE net.leg SET distance_km = 4.845, distance_basis = 'water_routed_astar' WHERE leg_id = 'CHTR-BLK-LOP';
UPDATE net.leg SET distance_km = 7.167, distance_basis = 'water_routed_astar' WHERE leg_id = 'CHTR-BUR-FID';
UPDATE net.leg SET distance_km = 10.081, distance_basis = 'water_routed_astar' WHERE leg_id = 'CHTR-CEN-LOP';
UPDATE net.leg SET distance_km = 9.404, distance_basis = 'water_routed_astar' WHERE leg_id = 'CHTR-CYP-FID';
UPDATE net.leg SET distance_km = 9.597, distance_basis = 'water_routed_astar' WHERE leg_id = 'CHTR-DEC-LOP';
UPDATE net.leg SET distance_km = 4.926, distance_basis = 'water_routed_astar' WHERE leg_id = 'CHTR-OBS-LOP';
UPDATE net.leg SET distance_km = 11.685, distance_basis = 'water_routed_astar' WHERE leg_id = 'CHTR-SIN-FID';
UPDATE net.leg SET distance_km = 17.007, distance_basis = 'water_routed_astar' WHERE leg_id = 'CHTR-WAL-ORC';
UPDATE net.leg SET distance_km = 1.000, distance_basis = 'osm_ferry_way' WHERE leg_id = 'CTY-FID-GUE';
UPDATE net.leg SET distance_km = 1.000, distance_basis = 'osm_ferry_way' WHERE leg_id = 'CTY-GUE-FID';
UPDATE net.leg SET distance_km = 18.702, distance_basis = 'osm_ferry_way' WHERE leg_id = 'WSF-LOP-FID';
UPDATE net.leg SET distance_km = 23.908, distance_basis = 'osm_ferry_way' WHERE leg_id = 'WSF-ORC-FID';
UPDATE net.leg SET distance_km = 22.883, distance_basis = 'osm_ferry_way' WHERE leg_id = 'WSF-SHW-FID';
UPDATE net.leg SET distance_km = 30.568, distance_basis = 'osm_ferry_way' WHERE leg_id = 'WSF-SJI-FID';

COMMIT;

-- The Guemes county landing, missed by the id mapping on the first pass.
-- plan.terminal calls it GUEMES-ANA; geography.json calls it CTY-ANA. It is
-- the Anacortes-side dock of the Guemes crossing, OSM node/243582118, and it
-- had been 973 m out, almost entirely in longitude. Drayage to it feeds the
-- siting score, so this moves a result.
BEGIN;
UPDATE plan.terminal
   SET lat = 48.519070, lon = -122.623605, is_verified = true,
       position_basis = 'SOURCED OSM node/243582118 amenity=ferry_terminal, '
                        'Anacortes dock of the Guemes Island Ferry. Replaces a '
                        'coordinate that was 973 m out, almost all of it longitude.'
 WHERE terminal_id = 'GUEMES-ANA';
COMMIT;
