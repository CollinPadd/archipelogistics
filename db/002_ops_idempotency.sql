-- =========================================================================
-- archipelago 002_ops_idempotency.sql
-- PostgreSQL 16. Forward-only. Run once, after 001_schema.sql.
--
-- WHY THIS EXISTS, and why it is a separate file.
--
-- 001_schema.sql has exactly one idempotency mechanism: rcv.receipt.idem_key,
-- a UNIQUE text column. That covers receiving and nothing else. IDEM-02 in
-- invariants/invariants.json is not scoped to receipts - it says "replaying
-- ANY host or inter-site message by its idempotency key produces no second
-- effect" - and the simulation core performs six operations, five of which
-- had nowhere to record a key.
--
-- Without this table the only way to make the other five idempotent is to
-- infer "have I done this already?" from the operational rows themselves,
-- which is exactly the snapshot reasoning that invariants/invariants.json
-- says cannot work: two receipts of 40 units are indistinguishable from one
-- receipt of 80. The key has to be recorded explicitly or the question is
-- unanswerable.
--
-- NO FUNCTIONS, NO TRIGGERS. Per the settled decision of 2026-12-22, the
-- operations live in C# so shearline's interruption seam can sit between the
-- ledger write and the on-hand update, inside the process under test. This
-- file adds a table and nothing else.
-- =========================================================================

BEGIN;

CREATE SCHEMA ops;   -- operational plumbing: idempotency, run identity

COMMENT ON SCHEMA ops IS
    'Operational plumbing. Not business data: nothing here is part of the '
    'inventory record, and dropping it would lose replay protection but no '
    'stock.';

-- One row per externally-keyed operation that has been applied.
--
-- The result payload is stored because the contract is "an operation called
-- twice with the same key returns the FIRST result and writes nothing". A
-- table that only remembered that the key was seen could satisfy "writes
-- nothing" but not "returns the first result", and a caller that gets a
-- different answer on the replay cannot tell a replay from a new operation.
CREATE TABLE ops.idempotency (
    idem_key       text PRIMARY KEY,
    operation      text NOT NULL CHECK (operation IN
                       ('create_inbound_order','receive','putaway',
                        'pick','ship','issue_bol')),
    site_id        text NOT NULL REFERENCES loc.site,
    -- The first result, verbatim, as returned to the first caller.
    result         jsonb NOT NULL,
    -- Diagnostics. Not part of the contract, but the first question after an
    -- interrupted run is always "when, and by whom".
    actor          text NOT NULL,
    first_seen_utc timestamptz(3) NOT NULL DEFAULT now(),
    -- Replay counter. A key that has been replayed many times is a caller
    -- that is retrying and not learning; that is worth being able to see.
    replay_count   integer NOT NULL DEFAULT 0 CHECK (replay_count >= 0)
);

CREATE INDEX ON ops.idempotency (site_id, operation, first_seen_utc);

COMMENT ON COLUMN ops.idempotency.result IS
    'The first caller''s result, returned verbatim on every replay. Changing '
    'it would make a replay indistinguishable from a new operation.';

COMMIT;
