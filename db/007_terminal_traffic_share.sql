-- =========================================================================
-- archipelago 007_terminal_traffic_share.sql
-- PostgreSQL 16. Forward-only. Run once, after 006_siting.sql.
--
-- WHY THIS EXISTS: an assumption was doing more work than the thing being
-- measured, and it was invisible.
--
-- The siting scorer summed drayage to both terminals and divided by pallets.
-- That silently weights the two terminals EQUALLY. Nothing anywhere declared
-- that, no parameter carried it, and it is almost certainly wrong - but more
-- importantly it is the single assumption that decides the answer.
--
-- The geometry is why. Drayage is measured to two terminals about 5 km apart
-- on opposite sides of Anacortes, and for two destinations the sum of
-- distances is minimised along the ENTIRE SEGMENT between them, not at a
-- point. So under equal weighting every parcel on that corridor scores the
-- same and the tool cannot discriminate at all. Break the tie and the ridge
-- collapses toward whichever terminal carries more traffic. The weighting is
-- therefore not a refinement of the answer, it IS the answer.
--
-- What the network actually does, from the README: material consolidates at
-- Fidalgo from the ferry-served islands, which arrive through the state
-- ferry terminal at Ship Harbor; then crosses to Guemes for manufacture and
-- RETURNS to Fidalgo for distribution, which is the county crossing twice.
-- A plausible reading is that Guemes carries more pallet movements than
-- Ship Harbor, which would pull siting to the opposite end of town from
-- where intuition puts it. That reading is NOT encoded here, because nobody
-- has counted. The default stays equal and visibly unsourced.
--
-- PLAN-03 exists because a share set that does not sum to 1 silently
-- rescales every score, and no CHECK constraint can see across rows.
-- =========================================================================

BEGIN;

ALTER TABLE plan.terminal
    ADD COLUMN traffic_share numeric(6,4) NOT NULL DEFAULT 0.5
        CHECK (traffic_share >= 0 AND traffic_share <= 1),
    ADD COLUMN traffic_share_basis text NOT NULL
        DEFAULT 'ASSUMPTION - equal split, nobody has counted pallet movements by terminal';

COMMENT ON COLUMN plan.terminal.traffic_share IS
    'Fraction of pallet movements routed through this terminal. Must sum to '
    '1.0 across terminals; see PLAN-03, which no CHECK can enforce because '
    'it is a statement across rows. This is the assumption that decides the '
    'siting answer, so it is a column with a basis rather than a constant.';

-- Stated explicitly rather than left to the column default, so the basis
-- string says what it is for each terminal rather than repeating a generic one.
UPDATE plan.terminal SET
    traffic_share = 0.5,
    traffic_share_basis =
      'ASSUMPTION - equal split. The San Juan inbound stream arrives through here, '
      'but nobody has counted pallet movements by terminal. Sweep this before quoting a siting result.'
WHERE terminal_id = 'WSF-ANA';

UPDATE plan.terminal SET
    traffic_share = 0.5,
    traffic_share_basis =
      'ASSUMPTION - equal split, and this is the one most likely to be too LOW. Per the README the '
      'Guemes crossing carries the manufacturing flow in BOTH directions - out to Guemes and back to '
      'Fidalgo for distribution - so it may carry more pallet movements than the state ferry terminal. '
      'Nobody has counted. If it does dominate, the siting answer moves to the opposite end of town.'
WHERE terminal_id = 'GUEMES-ANA';

COMMIT;
