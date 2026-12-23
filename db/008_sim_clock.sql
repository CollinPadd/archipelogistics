-- =========================================================================
-- archipelago 008_sim_clock.sql
-- PostgreSQL 16. Forward-only. Run once, after 007_terminal_traffic_share.sql.
--
-- FIXES A LATENT DEFECT THAT WOULD HAVE BEEN FOUND AT THE WORST MOMENT.
--
-- wrk.v_in_flight computes elapsed_fraction from now(). That is exactly
-- right for watching a live system and exactly wrong for everything else
-- this project does:
--
--   * A RENDERER TOUR is not reproducible. The same database, replayed, puts
--     the forklifts somewhere different every time, so a scripted demo
--     cannot be captured twice and a recorded video cannot be regenerated.
--   * A TEST cannot assert a position. Any test over this view is either
--     time-dependent or has to fake its inputs, and faking inputs to a view
--     whose whole job is to derive a position from time tests nothing.
--   * SHEARLINE cannot replay a crash. The harness interrupts an operation
--     and re-runs it; if the view's output depends on wall-clock time, the
--     before and after states differ for a reason that has nothing to do
--     with the interruption being studied. That makes the view useless as
--     an oracle at precisely the moment it would be most wanted.
--
-- The fix is a one-row clock table that the view prefers when it is set and
-- falls back past when it is not. No function and no trigger, per the
-- settled decision of 2026-12-22 - COALESCE over a scalar subquery does the
-- whole job.
--
--   clock row present -> deterministic, replayable, assertable
--   clock row absent  -> now(), i.e. exactly today's behaviour
--
-- So nothing that works today changes, and the capability is there when
-- something needs it. The default is deliberately the LIVE behaviour rather
-- than the frozen one, because a clock silently stuck at an old timestamp
-- would make a live system look frozen, which is a worse failure than a
-- demo being non-reproducible.
-- =========================================================================

BEGIN;

-- Single-row by construction. The boolean primary key with a CHECK that it
-- is true admits exactly one row and needs no trigger to enforce it: a
-- second insert collides on the key, and a row with only_row = false is
-- rejected by the CHECK.
CREATE TABLE ops.sim_clock (
    only_row   boolean PRIMARY KEY DEFAULT true CHECK (only_row),
    now_utc    timestamptz(3) NOT NULL,
    set_by     text NOT NULL,
    set_at_utc timestamptz(3) NOT NULL DEFAULT now(),
    note       text
);

COMMENT ON TABLE ops.sim_clock IS
    'When a row exists, wrk.v_in_flight reads now_utc instead of now(), '
    'making forklift positions deterministic and replayable. Delete the row '
    'to return to live wall-clock behaviour. At most one row, enforced by '
    'the boolean primary key rather than by a trigger.';

CREATE OR REPLACE VIEW wrk.v_in_flight AS
SELECT w.wq_id,
       w.site_id,
       w.task_type,
       w.assigned_user,
       w.hu_id,
       w.qty,
       w.from_slot,
       w.to_slot,
       w.started_utc,
       w.duration_s,
       -- The only change: the clock is now data when data says so. Scalar
       -- subquery returns NULL on an empty table, so COALESCE falls through
       -- to now() and today's behaviour is preserved exactly.
       LEAST(1.0, GREATEST(0.0,
           EXTRACT(epoch FROM COALESCE((SELECT c.now_utc FROM ops.sim_clock c), now()) - w.started_utc)
           / w.duration_s::numeric))::numeric(6,5) AS elapsed_fraction,
       f.x_m AS from_x,
       f.y_m AS from_y,
       f.z_m AS from_z,
       f.px_m AS from_px,
       f.py_m AS from_py,
       f.pz_m AS from_pz,
       t.x_m AS to_x,
       t.y_m AS to_y,
       t.z_m AS to_z,
       t.px_m AS to_px,
       t.py_m AS to_py,
       t.pz_m AS to_pz
FROM   wrk.work_q w
LEFT JOIN loc.slot f ON f.site_id = w.site_id AND f.slot_id = w.from_slot
LEFT JOIN loc.slot t ON t.site_id = w.site_id AND t.slot_id = w.to_slot
WHERE  w.status = 'in_progress' AND w.started_utc IS NOT NULL AND w.duration_s IS NOT NULL;

COMMIT;
