-- =========================================================================
-- archipelago 010_leg_distance_consistency.sql
-- PostgreSQL 16. Forward-only. Run once, after 009_network_seed.sql.
--
-- A PICTURE FOUND A DATA DEFECT, WHICH IS THE WHOLE ARGUMENT FOR DRAWING IT.
--
-- net.leg names two SITES and carries one distance. Drawing those legs as
-- straight lines on a real chart made it obvious the lines and the numbers
-- disagreed: 9 of 14 legs were off by more than 50 m, and all four state
-- ferry legs were short by about 2.5 km.
--
-- 2.5 km is not noise. It is the distance from FID-01 to the Ship Harbor
-- ferry terminal. The ferry legs had been measured TERMINAL to TERMINAL, the
-- charter legs SITE to SITE, and the county crossing as a channel width. All
-- three are defensible; mixing them in one unlabelled column is not, because
-- a distance that sometimes contains the drayage and sometimes does not
-- cannot be summed, and the cost model will eventually sum it.
--
-- THEN THE CHART SHOWED SOMETHING BETTER. OpenStreetMap carries the actual
-- ferry tracks, and they do not fly straight - they leave Guemes Channel,
-- cross Rosario Strait, thread THATCHER PASS between Blakely and Decatur,
-- run up Upright Channel to Lopez and Shaw, through Harney Channel to Orcas
-- and out via Wasp Passage and San Juan Channel to Friday Harbor. A straight
-- line between terminals sails through Blakely Island.
--
-- Traced against that chart, the real track is 4% longer than the straight
-- line for Lopez, Shaw and Orcas, and 24% longer for Friday Harbor, which
-- rounds the bottom of San Juan Channel. Those are the distances set below.
--
-- THE CONVENTION, now recorded on every row in distance_basis:
--   sailed_track_traced        - polyline along navigable water (ferry legs)
--   great_circle_site_to_site  - straight line (charter legs; small boats
--                                run closer to direct, and no track was
--                                traced for them)
-- Warehouse-to-terminal drayage is deliberately NOT in here. It is already
-- modelled in plan.candidate_leg, and modelling it twice is how it gets
-- counted twice.
--
-- STILL UNVERIFIED. A traced track is better than a straight line and is
-- still not a published route. Crossing times are untouched and remain
-- ASSUMPTION. is_verified stays false on every row.
-- =========================================================================

BEGIN;

ALTER TABLE net.leg
    ADD COLUMN distance_basis text NOT NULL
        DEFAULT 'great_circle_site_to_site'
        CHECK (distance_basis IN
            ('great_circle_site_to_site','terminal_to_terminal','sailed_track_traced'));

COMMENT ON COLUMN net.leg.distance_basis IS
    'Which convention distance_km uses. Before db/010 three conventions were '
    'mixed in one column with nothing recording which. Drayage is never '
    'included; it lives in plan.candidate_leg.';

-- GUE-01 had been seeded into Guemes Channel rather than onto Guemes Island:
-- its latitude put it south of the shoreline. Moved onto the island. Still an
-- ASSUMPTION, approximate to a few hundred metres, no parcel identified.
UPDATE loc.site SET lat = 48.547000, lon = -122.640000 WHERE site_id = 'GUE-01';

-- Ferry legs: the traced sailed track.
UPDATE net.leg SET distance_km = 17.404, distance_basis = 'sailed_track_traced' WHERE leg_id = 'WSF-LOP-FID';
UPDATE net.leg SET distance_km = 21.107, distance_basis = 'sailed_track_traced' WHERE leg_id = 'WSF-SHW-FID';
UPDATE net.leg SET distance_km = 22.930, distance_basis = 'sailed_track_traced' WHERE leg_id = 'WSF-ORC-FID';
UPDATE net.leg SET distance_km = 30.804, distance_basis = 'sailed_track_traced' WHERE leg_id = 'WSF-SJI-FID';
UPDATE net.leg SET distance_km =  1.840, distance_basis = 'sailed_track_traced' WHERE leg_id IN ('CTY-FID-GUE','CTY-GUE-FID');

-- Charter legs: recomputed site-to-site so at least the convention is one
-- thing, and labelled as the straight line it is. Haversine inline; no
-- PL/pgSQL function, per the settled decision of 2026-12-22.
WITH gcd AS (
    SELECT l.leg_id,
           2 * 6371.0088 * asin(sqrt(
               power(sin(radians(b.lat - a.lat) / 2), 2)
             + cos(radians(a.lat)) * cos(radians(b.lat))
             * power(sin(radians(b.lon - a.lon) / 2), 2))) AS km
    FROM   net.leg l
    JOIN   loc.site a ON a.site_id = l.origin_site
    JOIN   loc.site b ON b.site_id = l.dest_site
    WHERE  l.mode = 'charter_boat'
)
UPDATE net.leg l
   SET distance_km = round(gcd.km::numeric, 3),
       distance_basis = 'great_circle_site_to_site'
  FROM gcd
 WHERE gcd.leg_id = l.leg_id;

COMMIT;
