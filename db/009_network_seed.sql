-- =========================================================================
-- archipelago 009_network_seed.sql
-- PostgreSQL 16. Forward-only. Run once, after 008_sim_clock.sql.
--
-- PHASE 2, THE NETWORK. Before this file net.vessel, net.leg, net.sailing,
-- net.in_transit and net.transfer_ack were all empty - the schema for the
-- network had existed since 001 and had never held a single row.
--
-- WHAT THIS FILE SEEDS, AND WHAT IT DELIBERATELY DOES NOT.
--
-- Seeded: loc.site rows for every island in the network, net.vessel rows for
-- the boats, and net.leg rows for every movement the README's flow implies.
-- That is the STRUCTURE, and structure is reference data.
--
-- NOT seeded: net.sailing, net.in_transit and net.transfer_ack. Those are
-- the ledger, not the structure, and a seeded ledger row is a fabricated
-- transition. CONS-03 requires net.sailing.manifest_qty to equal the sum of
-- its net.in_transit rows; a seed can satisfy that by construction without
-- any operation ever having run, which is exactly the shape of a test that
-- passes because it was written to. Those three tables get their first rows
-- from a C# operation, and until then ExemptionTests' assertion that
-- net.in_transit is empty stays true.
--
-- NO FUNCTIONS, NO TRIGGERS. Settled 2026-12-22: operations live in C#.
--
-- -------------------------------------------------------------------------
-- THE FLOW, from README.md, which is what the leg set has to express:
--
--   raw material originates on non-ferry islands
--     -> chartered boat to the ferry-served islands
--     -> Washington State Ferries to Fidalgo (consolidation)
--     -> Skagit County ferry to Guemes (manufacture)
--     -> Skagit County ferry back to Fidalgo (distribution)
--
-- Four mode families, and they are NOT interchangeable. The state ferry is a
-- large vehicle ferry on a scheduled multi-stop route; the county ferry is a
-- 21-vehicle boat crossing 0.7 mile with a SOURCED 10,000 lb GVWR per-vehicle
-- load restriction; the charter boats do not exist yet in any form.
--
-- -------------------------------------------------------------------------
-- WHY EVERY net.leg.is_verified IS false, including the legs whose crossing
-- time and vessel capacity came from the operator.
--
-- is_verified is ONE flag over a row carrying seven numbers: distance,
-- crossing time, sailings per day, fixed cost, variable cost, cancellation
-- rate, and (via net.vessel) capacity. fixed_cost and variable_cost are 0 on
-- every row because the cost model does not exist, and the pallet capacity
-- of every vessel is a conversion from a sourced VEHICLE count by an
-- unsourced pallets-per-vehicle factor. So no row can honestly be true, and
-- a row-level flag cannot say "the crossing time is from Skagit County but
-- the capacity is a guess".
--
-- That is a real limitation of the 001 design rather than a complaint about
-- it, and the fix is additive: net.leg_attribute_source and
-- net.vessel_attribute_source below record provenance PER ATTRIBUTE, so the
-- sourced facts are not thrown away by being averaged into one false flag.
-- The row-level flag stays false, which is the safe direction.
--
-- -------------------------------------------------------------------------
-- ONE ORDERING HAZARD, WRITTEN DOWN BECAUSE IT IS INVISIBLE.
--
-- sim/Archipelago.Sim/SitingRun.cs selects the siting BASELINE with
--
--     SELECT site_id, lat, lon FROM loc.site
--     WHERE lat IS NOT NULL AND lon IS NOT NULL ORDER BY site_id LIMIT 1
--
-- which was unambiguous while FID-01 was the only site with a coordinate.
-- Every site_id below therefore sorts AFTER 'FID-01' on purpose - GUE-01,
-- LOP-01, NFI-*, ORC-01, SHW-01, SJI-01 - so the incumbent stays the
-- incumbent. A site called 'BLK-01' would have silently become the siting
-- baseline and every index in docs/siting.md would have been differenced
-- against an island. The naming is load-bearing and should not be the fix:
-- the baseline belongs behind role = 'consolidation_and_distribution', and
-- that is a change to a file this migration does not own. NetworkTests pins
-- the current behaviour so the hazard cannot return unnoticed.
-- =========================================================================

BEGIN;


-- =========================================================================
-- 1. SITES
--
-- Coordinates are approximate, from general geographic knowledge, and are
-- NOT surveyed. The ferry-served sites are placed AT their ferry landing,
-- because a collection yard that is not at the landing invents a drayage leg
-- nobody specified. The non-ferry sites are placed at the island centroid,
-- because no dock position is known for any of them - which means every
-- charter leg length carries the island's own radius as error.
--
-- loc.site has no is_verified column and no basis column. Rather than alter
-- a table eight migrations deep, each basis is recorded as a cfg.setting row
-- at the bottom of this file, using the typed-configuration table 001
-- already provides.
--
-- THE NON-FERRY ISLANDS ARE MODELLED AS SITES, and that contradicts a
-- comment in db/004. prov.source.origin_island says the non-ferry islands
-- "are not modeled as sites: material originates there and the island is
-- outside the network". But net.leg.origin_site is NOT NULL REFERENCES
-- loc.site, so a charter leg FROM a non-ferry island is unrepresentable
-- unless the island is a site - and 001's role CHECK already contains
-- 'origin', which exists for nothing else. The schema anticipated this and
-- the 004 comment did not. Resolved in favour of the schema.
--
-- THE CONSEQUENCE NEEDS THE OWNER, and it is not cosmetic. If a non-ferry
-- island is a modelled site then material leaving it is a TRANSFER, which
-- CONS-01 checks, rather than an entry into the modelled universe, which the
-- exemption 'inbound_receipt_from_non_ferry_island' says it is. Both cannot
-- be true. No row here forces the question, because no operation has run -
-- but the first Phase 2 receipt does, and "an exemption added to make a test
-- pass is a bug" cuts in whichever direction the owner rules.
-- =========================================================================

INSERT INTO loc.site (site_id, name, island, role, lat, lon, is_active) VALUES
    -- Ferry-served islands. Washington State Ferries serve exactly these four
    -- from Anacortes, which is the one fact about the route that needs no
    -- source: it is in the brief and on the terminal.
    ('GUE-01', 'Guemes Island Works',            'Guemes',   'manufacture', 48.528000, -122.612000, true),
    ('LOP-01', 'Lopez Island collection yard',   'Lopez',    'collection',  48.570300, -122.884600, true),
    ('ORC-01', 'Orcas Island collection yard',   'Orcas',    'collection',  48.597500, -122.944400, true),
    ('SHW-01', 'Shaw Island collection yard',    'Shaw',     'collection',  48.584700, -122.929700, true),
    ('SJI-01', 'Friday Harbor collection yard',  'San Juan', 'collection',  48.535400, -123.014100, true),

    -- The eight non-ferry islands the brief names. Judgment on "the rest" is
    -- recorded in docs/network.md and is a judgment to EXCLUDE: Stuart,
    -- Johns, Henry, Spieden, Patos, Sucia, Matia and Clark are state park,
    -- private, or have no freight origin; Samish, Vendovi and Lummi sit
    -- outside the Anacortes collection basin or belong to another county's
    -- ferry system. None of that is sourced either, and it is a scoping
    -- decision rather than a measurement.
    ('NFI-BLK', 'Blakely Island landing',     'Blakely',     'origin', 48.582200, -122.816900, true),
    ('NFI-BUR', 'Burrows Island landing',     'Burrows',     'origin', 48.488100, -122.689700, true),
    ('NFI-CEN', 'Center Island landing',      'Center',      'origin', 48.491400, -122.831100, true),
    ('NFI-CYP', 'Cypress Island landing',     'Cypress',     'origin', 48.582200, -122.703300, true),
    ('NFI-DEC', 'Decatur Island landing',     'Decatur',     'origin', 48.510800, -122.812500, true),
    ('NFI-OBS', 'Obstruction Island landing', 'Obstruction', 'origin', 48.595800, -122.825600, true),
    ('NFI-SIN', 'Sinclair Island landing',    'Sinclair',    'origin', 48.613600, -122.688600, true),
    ('NFI-WAL', 'Waldron Island landing',     'Waldron',     'origin', 48.703300, -123.029200, true)
ON CONFLICT (site_id) DO NOTHING;


-- =========================================================================
-- 2. VESSELS
--
-- net.vessel.capacity_units has no unit column. IT IS PALLETS here, because
-- pallets are the unit every other capacity in this project is in, and a
-- capacity in vehicles sitting in the same column as a capacity in pallets
-- is the units mix-up that already cost this project its headline number
-- once (an inbound dock ceiling compared against a total-pallet lift
-- ceiling, README correction 2).
--
-- EVERY PALLET FIGURE BELOW IS AN UPPER BOUND, and the direction matters.
-- The vehicle counts are sourced. The conversion to pallets assumes the
-- whole boat is available to this network, which it is not: these are public
-- ferries carrying residents, commuters and freight that is not ours. An
-- upper bound on vessel capacity can only make the marine legs look like
-- they do NOT bind, so "the ferry is not the constraint" MUST NOT be quoted
-- from this seed. The README's instruction is "do not assume it is the
-- ferry" - it is not an instruction to assume it is not.
-- =========================================================================

INSERT INTO net.vessel (vessel_id, name, mode, capacity_units, operator) VALUES
    ('VSL-WSF-SUPER',   'MV Yakima (Super class), Anacortes / San Juan Islands',
                        'state_ferry',  180.0000, 'Washington State Ferries (WSDOT Ferries Division)'),
    ('VSL-WSF-OLYMPIC', 'MV Samish (Olympic class), Anacortes / San Juan Islands',
                        'state_ferry',  180.0000, 'Washington State Ferries (WSDOT Ferries Division)'),
    ('VSL-GUEMES',      'MV Guemes, Anacortes / Guemes Island',
                        'county_ferry',  42.0000, 'Skagit County Public Works, Ferry Division'),
    ('VSL-CHARTER-01',  'Chartered landing craft (hypothetical, no operator under contract)',
                        'charter_boat',   8.0000, 'none - not contracted, not identified, not quoted')
ON CONFLICT (vessel_id) DO NOTHING;


-- =========================================================================
-- 3. LEGS
--
-- distance_km is the GREAT-CIRCLE separation between the two ends of the
-- marine crossing, which is not the same as the two site coordinates:
--
--   * a vessel departs from a TERMINAL, not from a warehouse (docs/siting.md
--     makes the same point about why siting cannot move the marine legs), so
--     every leg touching FID-01 is measured from the relevant Anacortes
--     terminal in plan.terminal - WSF-ANA for state_ferry legs, GUEMES-ANA
--     for the county ferry and for the direct charters.
--   * the drayage between FID-01 and that terminal is plan.candidate_leg's
--     job and is deliberately NOT included here, or it would be counted
--     twice.
--
-- The consequence is that net.leg.distance_km CANNOT be recomputed from
-- loc.site.lat/lon alone. Network.cs recomputes it with the terminal
-- substitution and COMPARES against the stored value rather than trusting
-- either; a drift means someone moved a site and did not revisit the legs.
-- Comparing two independent derivations is the lesson from the slot-count
-- bug ("a validator that recomputes rather than compares is not a
-- validator") applied in the only direction that works here.
--
-- A GREAT CIRCLE IS NOT A SAILING ROUTE. Several of these straight lines
-- cross land - Orcas to Anacortes passes over Blakely Island - so every
-- marine distance here UNDERSTATES the route. No marine circuity factor is
-- applied, because inventing a second unsourced constant to correct a first
-- one produces a number that looks routed and is not.
-- =========================================================================

INSERT INTO net.leg (leg_id, origin_site, dest_site, mode, distance_km,
                     crossing_minutes, sailings_per_day, fixed_cost, variable_cost,
                     cancellation_rate, is_verified, source_note) VALUES

    -- ---- collection: non-ferry island -> ferry-served island, by charter.
    -- Hub assignment is by nearest ferry-served landing, computed rather than
    -- chosen; see docs/network.md for the table of distances it was decided on.
    ('CHTR-BLK-LOP', 'NFI-BLK', 'LOP-01', 'charter_boat',  5.153, 16.69, 1.00, 0, 0, 0.0800, false,
     'ASSUMPTION. Charter service does not exist: no operator, no vessel, no schedule, no quote. Distance is great-circle island-centroid to Lopez landing, so it carries the island radius as error. Crossing time is distance at an assumed 10 knots. Sailings/day is a modelled service level, not a schedule. Cancellation 8% is a guess for a small boat in Rosario Strait with no weather series consulted.'),
    ('CHTR-CEN-LOP', 'NFI-CEN', 'LOP-01', 'charter_boat',  9.617, 31.16, 1.00, 0, 0, 0.0800, false,
     'ASSUMPTION, same basis as CHTR-BLK-LOP.'),
    ('CHTR-DEC-LOP', 'NFI-DEC', 'LOP-01', 'charter_boat',  8.482, 27.48, 1.00, 0, 0, 0.0800, false,
     'ASSUMPTION, same basis as CHTR-BLK-LOP.'),
    ('CHTR-OBS-LOP', 'NFI-OBS', 'LOP-01', 'charter_boat',  5.184, 16.79, 1.00, 0, 0, 0.0800, false,
     'ASSUMPTION, same basis as CHTR-BLK-LOP.'),
    ('CHTR-WAL-ORC', 'NFI-WAL', 'ORC-01', 'charter_boat', 13.312, 43.13, 1.00, 0, 0, 0.0800, false,
     'ASSUMPTION, same basis as CHTR-BLK-LOP. Waldron is the one island whose nearest hub is Orcas rather than Lopez (13.312 km against 15.078 km to Shaw).'),

    -- ---- collection: the three islands that do NOT go via a ferry island.
    -- A JUDGMENT, and a departure from the README's flow, taken on distance
    -- and stated rather than hidden. Sinclair, Burrows and Cypress lie in
    -- Fidalgo's own waters and are nearer the Anacortes waterfront than any
    -- ferry-served landing - Burrows by 2.6x. Routing them out to Lopez and
    -- back aboard a state ferry would add a leg, a transshipment and a WSF
    -- crossing to material that can already see the destination.
    ('CHTR-BUR-FID', 'NFI-BUR', 'FID-01', 'charter_boat',  6.659, 21.57, 1.00, 0, 0, 0.0800, false,
     'ASSUMPTION, same basis as CHTR-BLK-LOP. DEPARTS FROM THE README FLOW: direct to the Anacortes waterfront rather than via a ferry-served island, because Burrows is 6.659 km from Anacortes against 17.015 km to the Lopez landing. The alternative CHTR-BUR-LOP is not seeded; it is the declared-flow variant and docs/network.md reports the derived split both ways.'),
    ('CHTR-CYP-FID', 'NFI-CYP', 'FID-01', 'charter_boat',  9.935, 32.19, 1.00, 0, 0, 0.0800, false,
     'ASSUMPTION, same basis as CHTR-BUR-FID. Cypress is 9.935 km from Anacortes against 13.404 km to Lopez.'),
    ('CHTR-SIN-FID', 'NFI-SIN', 'FID-01', 'charter_boat', 12.156, 39.38, 1.00, 0, 0, 0.0800, false,
     'ASSUMPTION, same basis as CHTR-BUR-FID. Sinclair is 12.156 km from Anacortes against 15.198 km to Lopez.'),

    -- ---- consolidation: ferry-served island -> Fidalgo, Washington State
    -- Ferries, eastbound. Measured island landing to WSF-ANA (Ship Harbor).
    --
    -- sailings_per_day is UNSOURCED and uniform across all four islands on
    -- purpose. The WSDOT schedule page was fetched twice and no countable
    -- timetable could be extracted from it, so rather than differentiate the
    -- four islands with invented numbers - Shaw genuinely receives fewer
    -- calls than Lopez - all four carry the same assumed figure and say so.
    -- Fake differentiation looks more researched than a uniform guess and is
    -- not.
    --
    -- crossing_minutes is the largest soft spot in this block. Sailings call
    -- at the four islands in VARYING ORDER, so there is no constant
    -- Anacortes-to-Lopez time at all; the figure here is a scheduled-order
    -- estimate and WSDOT's own route page gives only "1-2 hours" for
    -- Anacortes to Friday Harbor, which brackets the 75 used here.
    --
    -- cancellation_rate 0.014 is the complement of WSDOT's published 98.6%
    -- of scheduled sailings completed in 2025. That figure IS sourced and is
    -- SYSTEM-WIDE across all routes; applying it to this route is the
    -- assumption. A secondary news report puts cancellations on the
    -- Anacortes / San Juan Islands route near 12% in a staffing-crisis year.
    -- The two differ by about 8x and nothing here resolves them, which is
    -- precisely why the row stays unverified.
    ('WSF-LOP-FID', 'LOP-01', 'FID-01', 'state_ferry', 16.704, 45.00, 6.00, 0, 0, 0.0140, false,
     'MIXED. Route and the four served islands: brief/terminal, not in doubt. Distance: great-circle Lopez landing to WSF-ANA, understates the sailed route, both endpoints are ~100 m assumptions. Crossing time: ASSUMPTION, order-dependent, see the block comment. Sailings/day: ASSUMPTION, WSDOT timetable could not be extracted. Cancellation: 1 - 0.986 from WSDOT 2025 performance, system-wide and extrapolated to this route. Costs: zero because no cost model exists.'),
    ('WSF-SHW-FID', 'SHW-01', 'FID-01', 'state_ferry', 20.388, 55.00, 6.00, 0, 0, 0.0140, false,
     'MIXED, same basis as WSF-LOP-FID. Shaw receives fewer calls than this uniform figure implies; the difference is unsourced so it is not modelled.'),
    ('WSF-ORC-FID', 'ORC-01', 'FID-01', 'state_ferry', 21.984, 60.00, 6.00, 0, 0, 0.0140, false,
     'MIXED, same basis as WSF-LOP-FID. The great circle for this leg crosses Blakely Island, so the understatement is not marginal.'),
    ('WSF-SJI-FID', 'SJI-01', 'FID-01', 'state_ferry', 24.900, 75.00, 6.00, 0, 0, 0.0140, false,
     'MIXED, same basis as WSF-LOP-FID. 75 minutes sits inside WSDOT''s own "1-2 hours" for Anacortes to Friday Harbor, which is the only crossing time on this route with any published range at all.'),

    -- ---- manufacture: Fidalgo -> Guemes and back, Skagit County ferry.
    -- TWO LEGS, not one. The crossing is traversed in both directions by
    -- different material - components out, finished goods back - and the
    -- counts differ the moment manufacture is not unit-preserving. A single
    -- bidirectional leg would make the terminal-share derivation below
    -- impossible to state, which is the whole reason the direction is
    -- modelled rather than averaged.
    --
    -- Distance 1.057 km is GUEMES-ANA to the Guemes landing. Skagit County
    -- and secondary sources put the run at about 0.7 mile = 1.127 km, so the
    -- two agree to 6% - which is the only independent corroboration any
    -- coordinate in this project has ever had. Crossing time 5 minutes is
    -- the county's own figure; 1.057 km at an assumed 8 knots is 4.28
    -- minutes, agreeing to 15% without being used.
    ('CTY-FID-GUE', 'FID-01', 'GUE-01', 'county_ferry', 1.057, 5.00, 16.00, 0, 0, 0.0050, false,
     'MIXED, and the best-sourced leg here. Operator, route and 21-vehicle / 99-passenger vessel with a 10,000 lb GVWR per-vehicle load restriction: skagitcountywa.gov, the county''s own page. 16 departures/day from Anacortes: counted from the county''s published non-peak Mon-Thu timetable, not hand-verified. 5-minute crossing: Wikipedia and several secondary sources, NOT found on the county page. Distance: great-circle between two ~100 m coordinate assumptions, corroborated by the county''s 0.7-mile run length to 6%. Cancellation 0.5%: NO SOURCE. The county runs 365 days a year, but this is a SINGLE-VESSEL route with no relief boat, so an outage is total rather than partial and a mean rate is the wrong shape for it. Costs: zero, no cost model.'),
    ('CTY-GUE-FID', 'GUE-01', 'FID-01', 'county_ferry', 1.057, 5.00, 16.00, 0, 0, 0.0050, false,
     'MIXED, same basis as CTY-FID-GUE. This is the RETURN leg, finished goods back to Fidalgo for distribution. It is the leg that makes the county landing a two-touch terminal and the state ferry terminal a one-touch terminal, which is the whole of the traffic-share derivation.')
ON CONFLICT (leg_id) DO NOTHING;


-- =========================================================================
-- 4. PER-ATTRIBUTE PROVENANCE
--
-- net.leg.is_verified is one boolean over seven numbers, so it can only ever
-- say "not all of this is sourced". These two tables say WHICH, and they
-- exist because the alternative is throwing away the sourced facts: the
-- 21-vehicle capacity and the 10,000 lb GVWR limit on the Guemes boat came
-- from the county itself and are the most consequential numbers in Phase 2.
--
-- Same discipline as net.leg.is_verified and cost.accessorial.is_verified,
-- one level finer. Nothing operational references these tables and they
-- reference nothing in plan.*, so PLAN-01 is unaffected in both directions.
-- =========================================================================

CREATE TABLE net.leg_attribute_source (
    leg_id       text NOT NULL REFERENCES net.leg,
    attribute    text NOT NULL CHECK (attribute IN
                     ('distance_km','crossing_minutes','sailings_per_day',
                      'fixed_cost','variable_cost','cancellation_rate','route')),
    value_num    numeric(18,6),
    is_verified  boolean NOT NULL DEFAULT false,
    basis        text NOT NULL,
    source_url   text,
    checked_utc  timestamptz(3) NOT NULL DEFAULT now(),
    PRIMARY KEY (leg_id, attribute)
);

COMMENT ON TABLE net.leg_attribute_source IS
    'Provenance per attribute, because net.leg.is_verified is one flag over '
    'seven numbers and cannot say that the crossing time came from the '
    'operator while the capacity is a conversion by an unsourced factor.';

CREATE TABLE net.vessel_attribute_source (
    vessel_id    text NOT NULL REFERENCES net.vessel,
    attribute    text NOT NULL CHECK (attribute IN
                     ('vehicle_capacity','passenger_capacity','max_vehicle_gvwr_lb',
                      'pallets_per_vehicle','capacity_units','service_days_per_year')),
    value_num    numeric(18,6),
    is_verified  boolean NOT NULL DEFAULT false,
    basis        text NOT NULL,
    source_url   text,
    checked_utc  timestamptz(3) NOT NULL DEFAULT now(),
    PRIMARY KEY (vessel_id, attribute)
);

-- The sourced facts. is_verified = true ONLY where the figure is stated on
-- the operating agency's own page. A count extracted from a timetable, a
-- figure from Wikipedia or a secondary aggregator, and anything derived by
-- multiplication all stay false - including figures that are probably right.
INSERT INTO net.vessel_attribute_source (vessel_id, attribute, value_num, is_verified, basis, source_url) VALUES
    ('VSL-GUEMES', 'vehicle_capacity', 21, true,
     'SOURCED. Skagit County Public Works describes the MV Guemes as a 21-vehicle, 99-passenger diesel ferry in service since 1979, operating 365 days a year.',
     'https://www.skagitcountywa.gov/services/roads-and-transportation/ferry/'),
    ('VSL-GUEMES', 'passenger_capacity', 99, true,
     'SOURCED, same page. Wikipedia says 100; the county says 99. The county wins.',
     'https://www.skagitcountywa.gov/services/roads-and-transportation/ferry/'),
    ('VSL-GUEMES', 'max_vehicle_gvwr_lb', 10000, true,
     'SOURCED, and it is the most consequential number in Phase 2. The county states a load restriction of "5 tons, 10,000 pounds, GVWR, per vehicle". A tractor-trailer cannot ride this boat. Neither can a loaded box truck. Every pallet crossing to Guemes crosses in a vehicle under 10,000 lb GVWR.',
     'https://www.skagitcountywa.gov/services/roads-and-transportation/ferry/'),
    ('VSL-GUEMES', 'pallets_per_vehicle', 2, false,
     'ASSUMPTION. A 10,000 lb GVWR van or light truck has roughly 3,000-4,500 lb of payload; at a ~1,200 lb pallet that is 2 to 3. Two is used. NOT SOURCED and not measured - the project has no pallet weight either, so this is an assumption resting on an assumption.',
     NULL),
    ('VSL-GUEMES', 'capacity_units', 42, false,
     'DERIVED UPPER BOUND = 21 sourced vehicle slots x 2 assumed pallets. Assumes the entire public ferry is available to this network, which it is not. Unsafe direction: it can only make the county crossing look like it does not bind.',
     NULL),
    ('VSL-WSF-SUPER', 'vehicle_capacity', 144, false,
     'SECONDARY. MV Yakima is described as 1,195 passengers and 144 vehicles, max 30 commercial. Not taken from WSDOT''s own vessel page, so it stays false.',
     'https://en.wikipedia.org/wiki/MV_Yakima'),
    ('VSL-WSF-SUPER', 'capacity_units', 180, false,
     'DERIVED UPPER BOUND = 30 commercial vehicle spaces x 6 pallets per truck (params demand.pallets_per_inbound_receipt). Both factors are unverified and the result assumes every commercial slot on the boat is ours.',
     NULL),
    ('VSL-WSF-OLYMPIC', 'vehicle_capacity', 144, false,
     'SECONDARY. MV Samish, Olympic class, 1,500 passengers and 144 vehicles (max 34 tall). No commercial-vehicle count was found for this class, so the pallet figure below reuses the Super class assumption and is weaker still.',
     'https://en.wikipedia.org/wiki/MV_Samish'),
    ('VSL-WSF-OLYMPIC', 'capacity_units', 180, false,
     'DERIVED UPPER BOUND, same arithmetic as VSL-WSF-SUPER and with one more missing input: no commercial-vehicle count was found for the Olympic class at all.',
     NULL),
    ('VSL-CHARTER-01', 'capacity_units', 8, false,
     'INVENTED. There is no charter operator, no vessel, no quote and no deck plan. Eight pallets is a plausible small landing craft and nothing more. It is in the data so the structure is complete, not because it is believed.',
     NULL)
ON CONFLICT (vessel_id, attribute) DO NOTHING;

INSERT INTO net.leg_attribute_source (leg_id, attribute, value_num, is_verified, basis, source_url) VALUES
    ('CTY-FID-GUE', 'route', NULL, true,
     'SOURCED. The Guemes Island ferry is operated by Skagit County Public Works, Ferry Division, from downtown Anacortes, 365 days a year.',
     'https://www.skagitcountywa.gov/services/roads-and-transportation/ferry/'),
    ('CTY-FID-GUE', 'sailings_per_day', 16, false,
     'COUNTED, NOT VERIFIED. The county''s published schedule shows 16 departures from Anacortes Mon-Thu in both the peak and non-peak seasons, 17 on Friday, 15 Saturday, 13 Sunday non-peak. Counted off the timetable rather than stated as a figure, so it stays false; and a weekday count is the wrong statistic for a route whose weekend service differs by 20%.',
     'https://www.skagitcountywa.gov/services/roads-and-transportation/ferry/ferry-schedule-and-rates/'),
    ('CTY-FID-GUE', 'crossing_minutes', 5, false,
     'SECONDARY. Five minutes is given by Wikipedia and repeated by several aggregators; it was NOT found on the county''s own pages. Independent check: 1.057 km at an assumed 8 knots is 4.28 minutes, which agrees to 15% and was not used to set the value.',
     'https://en.wikipedia.org/wiki/Guemes_Island_ferry'),
    ('CTY-FID-GUE', 'distance_km', 1.057, false,
     'DERIVED from two ~100 m coordinate assumptions, and the only coordinate claim in this project with independent corroboration: the published run length of about 0.7 mile is 1.127 km, 6% above this.',
     'https://en.wikipedia.org/wiki/Guemes_Island_ferry'),
    ('CTY-FID-GUE', 'cancellation_rate', 0.005, false,
     'NO SOURCE. Worse, a mean rate is the wrong shape: this is a single-vessel route with no relief boat, so the real distribution is near-zero most days and total for the duration of any outage. A Bernoulli rate per sailing cannot represent that.',
     NULL),
    ('WSF-LOP-FID', 'route', NULL, true,
     'SOURCED, and also in the brief. Washington State Ferries serve Lopez, Shaw, Orcas and Friday Harbor from Anacortes on one multi-stop route.',
     'https://en.wikipedia.org/wiki/Anacortes%E2%80%93San_Juan_Islands_ferry'),
    ('WSF-LOP-FID', 'cancellation_rate', 0.014, false,
     'EXTRAPOLATED FROM A SOURCED FIGURE. WSDOT states it completed 98.6% of all scheduled sailings in 2025, with cancellations falling from 2,620 to 2,222. That is system-wide across all routes; applying it to this one is the assumption. A secondary report puts this route near 12% in a staffing-crisis year, an 8x disagreement that nothing here resolves.',
     'https://wsdot.wa.gov/about/news/2026/state-ferry-ridership-rises-nearly-1-million-2025-full-domestic-service-returns-cancellations-plunge'),
    ('WSF-LOP-FID', 'sailings_per_day', 6, false,
     'ASSUMPTION. The WSDOT schedule page was fetched twice and returned no countable timetable, so no per-island sailing count was obtained. The same figure is used for all four islands deliberately; differentiating them without a source would look researched and would not be.',
     'https://www.wsdot.com/ferries/schedule/ScheduleDetailByRoute.aspx?schedrouteid=1874'),
    ('WSF-LOP-FID', 'crossing_minutes', 45, false,
     'ASSUMPTION, and structurally shaky: sailings call at the four islands in varying order, so there is no single Anacortes-to-Lopez time. WSDOT''s route page publishes a range only for Anacortes to Friday Harbor, "1-2 hours".',
     'https://en.wikipedia.org/wiki/Anacortes%E2%80%93San_Juan_Islands_ferry'),
    ('CHTR-BUR-FID', 'route', NULL, false,
     'INVENTED. No charter service exists between any non-ferry island and anywhere. The leg exists so the flow is representable; its every number is a placeholder and the hub assignment is a judgment on great-circle distance, recorded in docs/network.md.',
     NULL)
ON CONFLICT (leg_id, attribute) DO NOTHING;


-- =========================================================================
-- 5. SITE POSITION PROVENANCE
--
-- loc.site has lat/lon and no basis column, so the basis goes in the typed
-- configuration table 001 already provides rather than into an ALTER eight
-- migrations deep. One row per site, including FID-01, whose coordinate was
-- itself a deliberate mid-corridor assumption taken on 2026-12-23.
-- =========================================================================

INSERT INTO cfg.setting (site_id, setting_key, data_type, value_text, description) VALUES
    ('FID-01', 'position_basis', 'text',
     'ASSUMPTION - chosen deliberately mid-corridor between the two Anacortes terminals on 2026-12-23 so it does not bias candidates, approximate to ~100 m, not surveyed. See docs/siting.md.',
     'Provenance of loc.site.lat/lon. See docs/network.md.'),
    ('GUE-01', 'position_basis', 'text',
     'ASSUMPTION - near the Guemes Island ferry landing on the south shore, from general geographic knowledge, approximate to ~500 m. Corroborated only indirectly: the implied crossing of 1.057 km is within 6% of the published 0.7-mile run.',
     'Provenance of loc.site.lat/lon. See docs/network.md.'),
    ('LOP-01', 'position_basis', 'text',
     'ASSUMPTION - the Lopez Island (Upright Head) ferry landing, from general geographic knowledge, approximate to ~500 m. Not sourced from WSDOT.',
     'Provenance of loc.site.lat/lon. See docs/network.md.'),
    ('ORC-01', 'position_basis', 'text',
     'ASSUMPTION - Orcas Landing, from general geographic knowledge, approximate to ~500 m. Not sourced from WSDOT.',
     'Provenance of loc.site.lat/lon. See docs/network.md.'),
    ('SHW-01', 'position_basis', 'text',
     'ASSUMPTION - the Shaw Island landing, from general geographic knowledge, approximate to ~500 m. Not sourced from WSDOT.',
     'Provenance of loc.site.lat/lon. See docs/network.md.'),
    ('SJI-01', 'position_basis', 'text',
     'ASSUMPTION - the Friday Harbor terminal, San Juan Island, from general geographic knowledge, approximate to ~500 m. Not sourced from WSDOT.',
     'Provenance of loc.site.lat/lon. See docs/network.md.'),
    ('NFI-BLK', 'position_basis', 'text',
     'ASSUMPTION - Blakely Island centroid, not a dock. No dock position is known, so every charter leg from here carries the island radius (~2 km) as error.',
     'Provenance of loc.site.lat/lon. See docs/network.md.'),
    ('NFI-BUR', 'position_basis', 'text',
     'ASSUMPTION - Burrows Island centroid, not a dock. Island radius ~1 km as error.',
     'Provenance of loc.site.lat/lon. See docs/network.md.'),
    ('NFI-CEN', 'position_basis', 'text',
     'ASSUMPTION - Center Island centroid, not a dock. Island radius <1 km as error.',
     'Provenance of loc.site.lat/lon. See docs/network.md.'),
    ('NFI-CYP', 'position_basis', 'text',
     'ASSUMPTION - Cypress Island centroid, not a dock. Island radius ~3 km as error, the largest of the eight.',
     'Provenance of loc.site.lat/lon. See docs/network.md.'),
    ('NFI-DEC', 'position_basis', 'text',
     'ASSUMPTION - Decatur Island centroid, not a dock. Island radius ~1.5 km as error.',
     'Provenance of loc.site.lat/lon. See docs/network.md.'),
    ('NFI-OBS', 'position_basis', 'text',
     'ASSUMPTION - Obstruction Island centroid, not a dock. Island radius <1 km as error.',
     'Provenance of loc.site.lat/lon. See docs/network.md.'),
    ('NFI-SIN', 'position_basis', 'text',
     'ASSUMPTION - Sinclair Island centroid, not a dock. Island radius ~1.5 km as error.',
     'Provenance of loc.site.lat/lon. See docs/network.md.'),
    ('NFI-WAL', 'position_basis', 'text',
     'ASSUMPTION - Waldron Island centroid, not a dock. Island radius ~2 km as error.',
     'Provenance of loc.site.lat/lon. See docs/network.md.')
ON CONFLICT (site_id, setting_key) DO NOTHING;


-- =========================================================================
-- 6. THE TERMINAL TRAFFIC SHARE, DERIVED
--
-- db/007 declared plan.terminal.traffic_share = 0.5 each and said in its own
-- header that nobody had counted. docs/siting.md then found that the siting
-- answer FLIPS between 0.45 and 0.50 - the declared value sits exactly on its
-- own tipping point, and under the equal split siting is worth 0.1% while
-- under any lopsided split it is worth 75-93%.
--
-- The split does not need a real-world count. It is derivable from the leg
-- structure above, because the flow passes each terminal a KNOWN NUMBER OF
-- TIMES: material enters through the state ferry terminal once and crosses
-- the county landing twice, out to Guemes and back.
--
-- This table holds the derivation rather than a verdict. It is NOT applied to
-- plan.terminal: that column is the owner's declared parameter and
-- overwriting it from here would do exactly what db/007 was written to stop -
-- a number arriving in a result without a decision. PLAN-03 also constrains
-- the shares to sum to 1 across plan.terminal, and SitingTests pins both
-- terminals at 0.5, so changing them is a deliberate act with a blast radius,
-- not a migration's business. docs/network.md gives the one-line UPDATE.
--
-- Network.cs computes these rows. The table is created empty on purpose: a
-- seeded derivation is indistinguishable from a seeded assumption, and the
-- point of this one is that it is COMPUTED from the legs.
-- =========================================================================

CREATE TABLE plan.terminal_share_derivation (
    derivation_id  bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    scenario       text NOT NULL,
    terminal_id    text NOT NULL REFERENCES plan.terminal,
    -- The three inputs. Only the first is read off the leg structure; the
    -- other two are not in the structure at all and are the reason this is a
    -- table of scenarios rather than a single number.
    wsf_entry_fraction   numeric(6,4) NOT NULL
                         CHECK (wsf_entry_fraction BETWEEN 0 AND 1),
    manufacture_yield    numeric(6,4) NOT NULL CHECK (manufacture_yield >= 0),
    distribution_via_wsf numeric(6,4) NOT NULL
                         CHECK (distribution_via_wsf BETWEEN 0 AND 1),
    -- Terminal touches per pallet of raw material entering the network.
    movements_per_raw_pallet numeric(10,4) NOT NULL
                         CHECK (movements_per_raw_pallet >= 0),
    derived_share  numeric(6,4) NOT NULL CHECK (derived_share BETWEEN 0 AND 1),
    -- Carried beside the derived figure so a row is self-contained. A derived
    -- share quoted without the declared one it disagrees with is the same
    -- mistake as a siting score quoted without its baseline (PLAN-02).
    declared_share numeric(6,4) NOT NULL CHECK (declared_share BETWEEN 0 AND 1),
    -- Stays false. The derivation is sound arithmetic over an UNVERIFIED
    -- flow: no pallet movement has ever been counted, no operation has
    -- written a net.sailing row, and two of the three inputs are not
    -- observable in the structure at all.
    is_verified    boolean NOT NULL DEFAULT false,
    basis          text NOT NULL,
    derivation_version text NOT NULL,
    derived_utc    timestamptz(3) NOT NULL DEFAULT now(),
    UNIQUE (scenario, terminal_id, derivation_version)
);

COMMENT ON TABLE plan.terminal_share_derivation IS
    'Terminal traffic share derived from the net.leg structure rather than '
    'counted. One row per scenario per terminal. Never written to '
    'plan.terminal by code: applying a derived split to the declared '
    'parameter is the owner''s decision, and the siting answer flips on it.';

COMMIT;
