-- =========================================================================
-- archipelago 014_burrows_west_landing.sql
-- PostgreSQL 16. Forward-only. Run once, after 013.
--
-- THE BURROWS LANDING MOVES TO THE WEST SHORE. An owner's decision, taken
-- 2026-12-23: the boat leaves from the opposite side of the island from
-- Fidalgo, by the Burrows Island Lighthouse at the west point.
--
-- The old position (48.4881, -122.6897) was recorded in 009 as the "Burrows
-- Island centroid" and was not: against the island ring in
-- out/network/geography.json it sits on the north-east horn, in Burrows
-- Pass, 300 m from the Flounder Bay entrance. That is why 013 found a
-- 0.318 km crossing.
--
-- New position 48.4776, -122.7136: the westernmost vertex of the decimated
-- OSM ring, from general geographic knowledge of where the lighthouse
-- stands, approximate to ~200 m. Not a surveyed dock.
--
-- DISTANCE: tools/route_legs.py, same landing override as 013, round the
-- north shore of the island: 2.536 km water-routed, origin snapped 196 m to
-- water; crossing at the assumed 10 knots.
-- =========================================================================

BEGIN;

UPDATE loc.site SET lat = 48.477600, lon = -122.713600 WHERE site_id = 'NFI-BUR';

UPDATE cfg.setting
   SET value_text = 'ASSUMPTION - west point of Burrows Island, by the lighthouse, the side facing away from Fidalgo (owner''s decision 2026-12-23, db/014). Westernmost vertex of the decimated OSM ring, approximate to ~200 m; not a surveyed dock. Replaces 48.4881, -122.6897, which 009 called the centroid but which lay on the north-east horn in Burrows Pass.'
 WHERE site_id = 'NFI-BUR' AND setting_key = 'position_basis';

UPDATE net.leg
   SET distance_km = 2.536,
       crossing_minutes = 8.22,
       source_note = 'ASSUMPTION. Burrows Island charter from the west-shore landing by the lighthouse (db/014) round the north shore to Flounder Bay (Skyline Marine Center) (db/013). Water-routed 2.536 km to the bay entrance; crossing at an assumed 10 knots. Road onward to the county landing is drayage.'
 WHERE leg_id = 'CHTR-BUR-FID';

UPDATE net.leg_attribute_source
   SET value_num = 2.536,
       basis = 'water_routed_astar by tools/route_legs.py from the west-shore landing (db/014), landing override at the Flounder Bay entrance (48.4904, -122.6875); the inner basin is sealed in the 75 m mask.'
 WHERE leg_id = 'CHTR-BUR-FID' AND attribute = 'distance_km';

COMMIT;
