-- =========================================================================
-- archipelago 013_burrows_flounder_bay.sql
-- PostgreSQL 16. Forward-only. Run once, after 012.
--
-- BURROWS LANDS AT FLOUNDER BAY. An owner's decision, taken 2026-12-23. The
-- Burrows Island charter used to sail round Fidalgo Head to the Anacortes
-- waterfront (7.167 km, db/011). Burrows Island sits across Burrows Pass from
-- Flounder Bay, home of Skyline Marine Center (48.4947, -122.6834; marina
-- position from https://www.predictwind.com/marinas/united-states/washington/skyline-marine-center),
-- so the boat crosses to the bay and the material goes on by road.
--
-- The leg keeps its id and its dest_site (FID-01): the landing is a point on
-- the leg's route, not a new site, and the network keeps its 14 legs. The
-- road from the marina to the county ferry landing is drayage, modelled in
-- params/network-ops.json, and is not in distance_km, per the 010 convention.
--
-- DISTANCE: tools/route_legs.py with the landing override
-- "@48.4904,-122.6875". The 75 m mask seals the inner marina basin (its
-- entrance channel is narrower than one cell plus the 75 m margin), so the
-- track ends at the bay entrance, about 700 m short of the berths. 0.318 km
-- water-routed; crossing at the assumed 10 knots of every charter leg.
-- =========================================================================

BEGIN;

UPDATE net.leg
   SET distance_km = 0.318,
       crossing_minutes = 1.03,
       distance_basis = 'water_routed_astar',
       source_note = 'ASSUMPTION. Burrows Island charter to Flounder Bay (Skyline Marine Center), owner''s decision 2026-12-23 (db/013); previously round Fidalgo Head to Anacortes, 7.167 km. Water-routed 0.318 km across Burrows Pass to the bay entrance; crossing at an assumed 10 knots. Road onward to the county landing is drayage.'
 WHERE leg_id = 'CHTR-BUR-FID';

INSERT INTO net.leg_attribute_source (leg_id, attribute, value_num, is_verified, basis, source_url) VALUES
    ('CHTR-BUR-FID', 'distance_km', 0.318, false,
     'water_routed_astar by tools/route_legs.py, landing override at the Flounder Bay entrance (48.4904, -122.6875); the inner basin is sealed in the 75 m mask.',
     'https://www.predictwind.com/marinas/united-states/washington/skyline-marine-center')
ON CONFLICT (leg_id, attribute) DO UPDATE
   SET value_num = EXCLUDED.value_num, basis = EXCLUDED.basis, source_url = EXCLUDED.source_url;

COMMIT;
