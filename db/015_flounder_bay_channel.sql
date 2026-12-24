-- =========================================================================
-- archipelago 015_flounder_bay_channel.sql
-- PostgreSQL 16. Forward-only. Run once, after 014.
--
-- THE BURROWS BOAT GOES ROUND THE SAND SPIT INTO FLOUNDER BAY. Owner's
-- correction, 2026-12-23: a sand spit closes Flounder Bay off from Burrows
-- Bay, so a boat cannot land on its outer beach, which is where 013 and 014
-- ended the track. In the OpenStreetMap coastline (natural=coastline and the
-- natural=beach spit, fetched 2026-12-23 via Overpass) the spit is attached
-- at its west end, about 48.4924 -122.6887, and free at its east end, about
-- 48.4900 -122.6775; the entrance is the gap past that free end.
--
-- TRACK: A* (tools/route_legs.py, 75 m mask) from the west-shore landing to
-- the outside of the entrance, then HAND-TRACED from the OSM coastline south
-- of the spit, round its east end, through the gap and up the basin to the
-- Skyline Marine Center berths. The 75 m mask cannot resolve a channel that
-- narrow, so that part is drawn, not computed. 4.139 km; crossing at the
-- assumed 10 knots. Depth, tide over the bar and channel marks are not
-- modelled.
-- =========================================================================

BEGIN;

UPDATE net.leg
   SET distance_km = 4.139,
       crossing_minutes = 13.41,
       source_note = 'ASSUMPTION. Burrows Island charter from the west-shore landing by the lighthouse (db/014) round the north of the island, along the outside of the Flounder Bay sand spit, round its east end and up the basin to Skyline Marine Center (db/015). 4.139 km: A* to the bay entrance, hand-traced from the OSM coastline beyond it. Crossing at an assumed 10 knots. Road onward to the county landing is drayage.'
 WHERE leg_id = 'CHTR-BUR-FID';

UPDATE net.leg_attribute_source
   SET value_num = 4.139,
       basis = 'A* by tools/route_legs.py to the outside of the Flounder Bay entrance, then hand-traced from the OpenStreetMap coastline round the sand spit and up the basin (db/015).',
       source_url = 'https://www.openstreetmap.org/#map=16/48.4915/-122.6810'
 WHERE leg_id = 'CHTR-BUR-FID' AND attribute = 'distance_km';

COMMIT;
