-- =========================================================================
-- archipelago 006_siting.sql
-- PostgreSQL 16. Forward-only. Run once, after 005_kit_and_charge_codes.sql.
--
-- PRODUCT D: evaluating candidate parcels on Fidalgo as a consolidation site.
--
-- WHAT THIS IS FOR, AND THE RESULT THAT SHAPES IT.
--
-- Siting moves drayage. It provably does not move throughput, and "provably"
-- is not a figure of speech here. tools/generate_site.py reads exactly one
-- file, params/site-01.json, and that file contained no coordinate of any
-- kind until 2026-12-23 - 178 leaf values, not one a position. The slot
-- master, the aisle graph, the path edges, the lift capacities and the dock
-- door count are therefore functions of inputs that cannot see where the
-- building is. Moving the site changes ZERO rows in loc.slot, loc.path_node
-- and loc.path_edge. The empirical test of regenerating at two coordinates
-- and diffing is not merely unrun, it is impossible: there is no coordinate
-- to vary. That makes the structural argument the stronger one, because the
-- dependency does not exist rather than being measured as small.
--
-- The marine legs are invariant too, and for a plainer reason: a vessel
-- departs from a terminal, not from the warehouse. So what siting buys is
-- the truck distance between the warehouse and the terminal, and nothing
-- else. This schema therefore measures drayage and refuses to pretend to
-- measure anything larger.
--
-- THE ONE-WAY RULE, which is the whole design.
--
-- A table of hypothetical sites sitting beside loc.site is exactly the shape
-- of a second source of truth. The rule that prevents it: plan.* may
-- reference operational tables, and NOTHING operational may reference
-- plan.*. A speculative parcel must never be reachable by a foreign key
-- from an inventory record. PLAN-01's first clause is a CATALOG check rather
-- than a data check precisely so it fires the moment someone adds a
-- convenience foreign key, which is how a scratchpad becomes a source of
-- truth.
--
-- NO FUNCTIONS, NO TRIGGERS. Settled 2026-12-22: operations live in C#.
-- =========================================================================

BEGIN;

CREATE SCHEMA plan;

COMMENT ON SCHEMA plan IS
    'Speculative siting. Nothing operational may reference these tables; the '
    'dependency points one way only. See PLAN-01.';


-- Fixed real-world points that drayage is measured TO. Not sites: a ferry
-- terminal holds no inventory and has no slot master. They live in plan
-- because they exist to support planning arithmetic, and putting them in
-- loc.site would make them operational master data they are not.
CREATE TABLE plan.terminal (
    terminal_id   text PRIMARY KEY,
    name          text NOT NULL,
    kind          text NOT NULL CHECK (kind IN
                      ('state_ferry','county_ferry','port','charter_dock')),
    island        text NOT NULL,
    lat           numeric(9,6) NOT NULL,
    lon           numeric(9,6) NOT NULL,
    -- Same discipline as net.leg.is_verified and cost.accessorial.is_verified.
    -- A coordinate that nobody sourced must not silently become a result.
    is_verified   boolean NOT NULL DEFAULT false,
    position_basis text NOT NULL
);

-- A walked parcel. NOT a site, and deliberately has no loc.site row.
CREATE TABLE plan.site_candidate (
    candidate_id   bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    label          text NOT NULL,
    island         text NOT NULL,
    -- numeric(9,6) matching loc.site exactly, so a candidate that is ever
    -- promoted to a real site needs no conversion and loses no precision.
    lat            numeric(9,6) NOT NULL,
    lon            numeric(9,6) NOT NULL,
    fix_quality    text CHECK (fix_quality IN ('none','gps','dgps','rtk','manual')),
    hdop           numeric(6,2),
    observed_utc   timestamptz(3) NOT NULL DEFAULT now(),
    observer_id    text,
    -- THE BUILDABLE ENVELOPE, nullable because a walked parcel may not have
    -- one yet. This is the only route from a parcel to throughput: position
    -- cannot touch it, but GEOMETRY can. A narrow parcel forces a narrower
    -- dock face, and door-to-aisle assignment is the known binding lever -
    -- dock_face_check_m is 29.6 against 16.8 m of storage width, which is
    -- already the source of the door-clustering artefact.
    envelope_length_m  numeric(10,2),
    envelope_width_m   numeric(10,2),
    envelope_bearing_deg numeric(6,2),
    -- The §5A.6 guard made structural. A parcel nobody has checked for
    -- zoning, access, utilities, grade or whether anyone will sell it CANNOT
    -- silently become a recommendation. Logistics may order candidates;
    -- feasibility must filter them first.
    feasibility_status text NOT NULL DEFAULT 'unassessed'
                       CHECK (feasibility_status IN
                           ('unassessed','infeasible','possible','confirmed')),
    feasibility_note   text,
    note           text
);

CREATE INDEX ON plan.site_candidate (island, feasibility_status);

-- Recomputed drayage legs for one candidate.
CREATE TABLE plan.candidate_leg (
    candidate_leg_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    candidate_id  bigint REFERENCES plan.site_candidate,
    -- Null candidate_id means this leg belongs to the BASELINE site rather
    -- than to a candidate, which is how the incumbent is scored by the same
    -- code path instead of by a special case.
    baseline_site_id text REFERENCES loc.site,
    terminal_id   text NOT NULL REFERENCES plan.terminal,
    -- great_circle is an estimate computable on a wearable in microseconds;
    -- routed needs a routing graph and a round trip. Kept distinguishable
    -- rather than averaged, because averaging an estimate with a measurement
    -- produces a number that is neither.
    method        text NOT NULL CHECK (method IN ('great_circle','routed')),
    straight_km   numeric(10,4) NOT NULL CHECK (straight_km >= 0),
    circuity      numeric(6,4) NOT NULL CHECK (circuity >= 1),
    road_km       numeric(10,4) NOT NULL CHECK (road_km >= 0),
    bearing_deg   numeric(6,2),
    is_verified   boolean NOT NULL DEFAULT false,
    computed_utc  timestamptz(3) NOT NULL DEFAULT now(),
    CONSTRAINT leg_belongs_to_exactly_one_subject CHECK (
        num_nonnulls(candidate_id, baseline_site_id) = 1)
);

CREATE INDEX ON plan.candidate_leg (candidate_id) WHERE candidate_id IS NOT NULL;

-- One row per candidate per scoring run.
CREATE TABLE plan.candidate_score (
    score_id      bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    candidate_id  bigint REFERENCES plan.site_candidate,
    baseline_site_id text REFERENCES loc.site,
    -- THE BASELINE IS A STORED COLUMN, NOT AN ASSUMPTION. The incumbent's
    -- position was itself a decision taken on 2026-12-23 and marked
    -- ASSUMPTION, so a score that does not name what it was differenced
    -- against is uninterpretable. PLAN-01's second clause enforces this.
    truck_km_per_pallet numeric(12,6) NOT NULL CHECK (truck_km_per_pallet >= 0),
    delta_vs_baseline   numeric(12,6),
    siting_index        numeric(10,4),
    -- NO MONETARY COLUMN, DELIBERATELY. The cost model is not started and
    -- the one existing rollup is 100% unverified. A currency figure here
    -- would be the project's first unverified number with no is_verified
    -- near it. Distance is reported; money happens in cost.* where
    -- unverified-share reporting already exists.
    score_version text NOT NULL,
    param_sha256_12 text,
    scored_utc    timestamptz(3) NOT NULL DEFAULT now(),
    CONSTRAINT score_belongs_to_exactly_one_subject CHECK (
        num_nonnulls(candidate_id, baseline_site_id) = 1)
);

CREATE INDEX ON plan.candidate_score (candidate_id, scored_utc);

COMMENT ON COLUMN plan.candidate_score.siting_index IS
    'Dimensionless, candidate truck-km per pallet divided by the baseline''s. '
    'Below 1.0 is better than the incumbent. Quoted with its baseline or not '
    'at all.';


-- The two Anacortes-area terminals drayage is measured to. Both unverified:
-- these came from general geographic knowledge, not from a WSDOT or Skagit
-- County source, and are approximate to roughly 100 m.
INSERT INTO plan.terminal (terminal_id, name, kind, island, lat, lon, is_verified, position_basis) VALUES
    ('WSF-ANA',  'Anacortes (Ship Harbor) WSF terminal', 'state_ferry',  'Fidalgo', 48.507200, -122.678700, false,
     'ASSUMPTION - approximate to ~100 m, from general geographic knowledge. NOT sourced from WSDOT. Serves Lopez, Shaw, Orcas and San Juan.'),
    ('GUEMES-ANA','Guemes Island ferry landing, downtown Anacortes', 'county_ferry', 'Fidalgo', 48.517200, -122.610700, false,
     'ASSUMPTION - approximate to ~100 m, from general geographic knowledge. NOT sourced from Skagit County. This is a DIFFERENT terminal from Ship Harbor and at least one public coordinate aggregator conflates the two; they are roughly 5 km apart.');

COMMIT;
