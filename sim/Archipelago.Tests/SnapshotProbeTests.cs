using Npgsql;

using Archipelago.Sim;

namespace Archipelago.Tests;

// =========================================================================
// THE FIVE NEGATIVE PROBES, made repeatable.
//
// On 2026-12-22 these five were run by hand, in one transaction, and each
// behaved as predicted. A probe run once by hand is evidence about that
// evening; HANDOFF.md says so itself ("the five probes above are the only
// evidence the oracle detects anything, and they were run by hand"). These
// are the same five as tests.
//
// WHY A NEGATIVE PROBE IS THE ONLY USEFUL TEST OF AN ORACLE. All 20 blocks in
// db/tests/invariants.sql return zero rows against the current database. Zero
// rows is also what a query returns when it is looking at the wrong column, is
// filtered to nothing, or has a typo in a join. An oracle that has never
// returned a witness has not been tested; it has been executed.
//
// Each probe plants the violation it is supposed to catch, runs the ORACLE
// QUERY AS WRITTEN in db/tests/invariants.sql, and asserts the planted row
// comes back as the witness. Then the transaction rolls back.
//
// WHERE A CONSTRAINT IS IN THE WAY, it is dropped INSIDE the transaction and
// restored by the rollback - PostgreSQL DDL is transactional, which is the
// property that makes this safe at all. Two of the probes then re-open a
// SEPARATE connection after the rollback and assert the constraint is back,
// because "the rollback restored it" is exactly the kind of claim that is
// easy to assume and expensive to be wrong about.
// =========================================================================

public sealed class SnapshotProbeTests
{
    // The GRAIN-01 oracle, copied verbatim from db/tests/invariants.sql.
    // Verbatim on purpose: a paraphrase tests the paraphrase.
    private const string Grain01Oracle = @"
        SELECT site_id, slot_id, client_code, item_number, hu_id, lot_code, fifo_date,
               count(*) AS rows_at_grain
        FROM   inv.stored_item
        GROUP BY site_id, slot_id, client_code, item_number, hu_id, lot_code, fifo_date
        HAVING count(*) > 1";

    private const string Slot03Oracle = @"
        SELECT s.site_id, s.slot_id, s.floor, s.aisle, s.bay, s.lvl
        FROM   loc.slot s
        WHERE  s.floor < 1 OR s.aisle < 1 OR s.bay < 1 OR s.lvl < 1
           OR  s.side NOT IN ('L','R')";

    private const string InvNeg01Oracle = @"
        SELECT si.stored_item_id, si.site_id, si.slot_id, si.item_number,
               si.actual_qty, z.zone_id, z.allows_negative
        FROM   inv.stored_item si
        JOIN   loc.slot s ON s.site_id = si.site_id AND s.slot_id = si.slot_id
        JOIN   loc.zone z ON z.site_id = s.site_id  AND z.zone_id = s.zone_id
        WHERE  si.actual_qty < 0 AND NOT z.allows_negative";

    /// <summary>
    /// Inserts one row of loose stock - hu_id and lot_code both NULL, which is
    /// the COMMON case for a non-lot-tracked item - straight into
    /// inv.stored_item.
    ///
    /// Deliberately NOT via Ledger.EnsureStoredItem: that method carries
    /// ON CONFLICT ... DO UPDATE, so it would absorb the duplicate and the
    /// probe would prove nothing about the constraint.
    /// </summary>
    private static void InsertLooseStock(TxHarness h, string slot, decimal qty)
        => h.Exec(
            @"INSERT INTO inv.stored_item
                  (site_id, slot_id, client_code, item_number, hu_id, lot_code,
                   fifo_date, actual_qty, uom)
              VALUES (@site, @slot, @client, @item, NULL, NULL, DATE '2026-12-22', @qty, @uom)",
            ("site", TxHarness.Site), ("slot", slot), ("client", TxHarness.Client),
            ("item", TxHarness.Item), ("qty", qty), ("uom", TxHarness.Uom));

    // ------------------------------------------------------- probe (1)

    /// <summary>
    /// PROBE 1. Two identical rows of loose stock must collide.
    ///
    /// This is the porting bug from HANDOFF.md: PostgreSQL treats NULLs as
    /// DISTINCT in a unique constraint and SQL Server treats them as equal, so
    /// the grain constraint ported verbatim left GRAIN-01 unenforced for
    /// exactly the stock most likely to be duplicated. The fix is
    /// UNIQUE NULLS NOT DISTINCT. This test fails if that clause is ever
    /// dropped, and it would have passed silently before the fix only if it
    /// asserted the oracle instead of the constraint - which is why it asserts
    /// the SQLSTATE and the constraint name.
    /// </summary>
    [Fact]
    public void Probe1_DuplicateLooseStock_HitsTheGrain01UniqueConstraint()
    {
        using var h = new TxHarness();

        // Found by what the definition says, not by its truncated
        // auto-generated name. This assertion alone is worth having: it proves
        // the NULLS NOT DISTINCT clause is actually in the live catalogue and
        // not just in the .sql file.
        var grain = h.ConstraintMatching("inv.stored_item", "NULLS NOT DISTINCT");

        InsertLooseStock(h, Scenario.DockSlot, 40m);

        // The second insert aborts the transaction, so the attempt is wrapped
        // in a savepoint and the transaction survives to be rolled back
        // cleanly by the harness.
        h.Savepoint("dup");
        var ex = Assert.Throws<PostgresException>(() => InsertLooseStock(h, Scenario.DockSlot, 40m));
        h.RollbackTo("dup");

        Assert.Equal(PostgresErrorCodes.UniqueViolation, ex.SqlState);   // 23505
        Assert.Equal(grain, ex.ConstraintName);
        Assert.Equal("stored_item", ex.TableName);

        // One row survived, which is the invariant's actual content.
        Assert.Equal(1L, h.Scalar<long>(
            @"SELECT count(*) FROM inv.stored_item
               WHERE site_id=@s AND slot_id=@l AND hu_id IS NULL AND lot_code IS NULL",
            ("s", TxHarness.Site), ("l", Scenario.DockSlot)));
    }

    // ------------------------------------------------------- probe (2)

    /// <summary>
    /// PROBE 2. With the constraint dropped, the GRAIN-01 oracle returns the
    /// duplicate as a witness.
    ///
    /// This is the half that tests the ORACLE rather than the schema, and it
    /// is the reason the oracle exists at all: db/tests/invariants.sql says
    /// GRAIN-01 is checked anyway "so a harness that disables constraints
    /// still has an oracle", and shearline's harness is exactly such a
    /// harness.
    /// </summary>
    [Fact]
    public void Probe2_Grain01Oracle_ReturnsTheDuplicate_WhenTheConstraintIsDropped()
    {
        var grain = ProbeWithConstraintDropped("inv.stored_item", "NULLS NOT DISTINCT", h =>
        {
            // Clean before: the oracle finds nothing at this grain.
            Assert.Equal(0L, CountOracleRows(h, Grain01Oracle));

            InsertLooseStock(h, Scenario.DockSlot, 40m);
            InsertLooseStock(h, Scenario.DockSlot, 40m);   // no longer rejected

            using var cmd = new NpgsqlCommand(Grain01Oracle, h.Cx, h.Tx);
            using var r = cmd.ExecuteReader();
            Assert.True(r.Read(), "GRAIN-01 oracle returned no witness for a planted duplicate");

            // The witness names the grain, and the count is the duplication.
            Assert.Equal(TxHarness.Site, r.GetString(0));
            Assert.Equal(Scenario.DockSlot, r.GetString(1));
            Assert.True(r.IsDBNull(4), "hu_id should be NULL: this is the loose-stock case");
            Assert.True(r.IsDBNull(5), "lot_code should be NULL: this is the loose-stock case");
            Assert.Equal(2L, r.GetInt64(7));
            Assert.False(r.Read(), "exactly one witness expected");
        });

        Assert.False(string.IsNullOrEmpty(grain));
    }

    // ------------------------------------------------------- probe (3)

    /// <summary>
    /// PROBE 3. A negative quantity in a reserve zone, caught by INV-NEG-01
    /// and by NOTHING ELSE.
    ///
    /// No constraint drop is needed, and that is the whole point: negative
    /// stock is a ZONE POLICY (loc.zone.allows_negative), so it cannot be a
    /// column CHECK. inv.stored_item.actual_qty_floor stops -1000001 and
    /// nothing nearer. The insert below succeeds against a fully constrained
    /// schema, which is the demonstration: this invariant is
    /// <c>procedure_only</c> and the oracle is the only thing that can see it.
    /// </summary>
    [Fact]
    public void Probe3_NegativeQtyInReserveZone_CaughtByInvNeg01_NoConstraintSeesIt()
    {
        using var h = new TxHarness();

        // A reserve zone that forbids negatives. Asserted rather than assumed:
        // the probe is meaningless against a zone with allows_negative = true.
        var rackSlot = h.Scalar<string>(
            @"SELECT s.slot_id FROM loc.slot s
                JOIN loc.zone z ON z.site_id = s.site_id AND z.zone_id = s.zone_id
               WHERE s.site_id = @s AND z.zone_type = 'reserve' AND NOT z.allows_negative
               ORDER BY s.slot_id LIMIT 1", ("s", TxHarness.Site));
        Assert.False(string.IsNullOrEmpty(rackSlot));

        Assert.Equal(0L, CountOracleRows(h, InvNeg01Oracle));

        // Succeeds. Nothing in the schema objects.
        InsertLooseStock(h, rackSlot, -5m);

        using var cmd = new NpgsqlCommand(InvNeg01Oracle, h.Cx, h.Tx);
        using (var r = cmd.ExecuteReader())
        {
            Assert.True(r.Read(), "INV-NEG-01 returned no witness for negative stock in a reserve zone");
            Assert.Equal(rackSlot, r.GetString(2));
            Assert.Equal(-5m, r.GetDecimal(4));
            Assert.False(r.GetBoolean(6), "the witness zone must be one that forbids negatives");
            Assert.False(r.Read(), "exactly one witness expected");
        }

        // The blanket floor is a backstop and only a backstop: it rejects a
        // quantity no real error would produce and permits every quantity a
        // real error would.
        h.Savepoint("floor");
        var ex = Assert.Throws<PostgresException>(() => InsertLooseStock(h, Scenario.StagingSlot, -1000001m));
        h.RollbackTo("floor");
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
        Assert.Equal("actual_qty_floor", ex.ConstraintName);
    }

    // ------------------------------------------------------- probe (4)

    /// <summary>
    /// PROBE 4. With the floor CHECK dropped, SLOT-03 catches floor = 0.
    ///
    /// SLOT-03 is the invariant that notices params/site-01.json being edited
    /// without regenerating the slot master. The CHECK on loc.slot.floor
    /// catches the crude version; the oracle has to catch it when a harness
    /// has the constraint off, or when a future generator writes a floor the
    /// parameters do not declare.
    /// </summary>
    [Fact]
    public void Probe4_Slot03Oracle_CatchesFloorZero_WhenTheFloorCheckIsDropped()
    {
        ProbeWithConstraintDropped("loc.slot", "floor >= 1", h =>
        {
            Assert.Equal(0L, CountOracleRows(h, Slot03Oracle));

            // A slot the generator could never have emitted. Every other
            // column is well-formed, so the oracle has to catch it on floor
            // alone rather than on something incidental.
            h.Exec(
                @"INSERT INTO loc.slot
                      (site_id, slot_id, zone_id, floor, aisle, side, bay, lvl, position,
                       x_m, y_m, z_m, px_m, py_m, pz_m, capacity, is_pick_face)
                  VALUES (@s, 'PROBE-FLOOR-0', 'RACK-F1', 0, 1, 'L', 1, 1, 'A',
                          0, 0, 0, 0, 0, 0, 1, false)",
                ("s", TxHarness.Site));

            using var cmd = new NpgsqlCommand(Slot03Oracle, h.Cx, h.Tx);
            using var r = cmd.ExecuteReader();
            Assert.True(r.Read(), "SLOT-03 returned no witness for floor = 0");
            Assert.Equal("PROBE-FLOOR-0", r.GetString(1));
            Assert.Equal(0, r.GetInt32(2));
            Assert.False(r.Read(), "exactly one witness expected");
        });
    }

    // ------------------------------------------------------- probe (5)

    /// <summary>
    /// PROBE 5. inv.v_on_hand and its LEFT JOIN LATERAL execute with real
    /// rows.
    ///
    /// The LATERAL join was one of the four predicted schema failures that did
    /// not happen, and on 2026-12-22 it was exercised with real rows for the
    /// first time. A view that has only ever been SELECTed from an empty table
    /// has proved that it parses.
    ///
    /// This probe gives the lateral subquery something to actually sum, by
    /// allocating against the stock. The allocation is written WITH the
    /// matching shp.outbound_line.qty_allocated update, so the state it
    /// creates does not violate ALLOC-01 - a probe that plants an unrelated
    /// violation to test a different invariant makes the next failure
    /// ambiguous.
    /// </summary>
    [Fact]
    public void Probe5_VOnHand_WithItsLateralJoin_ExecutesWithRealRows()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        s.CreateOrder();
        s.Receive();
        s.Putaway();

        var sid = s.PutAway!.ToStoredItemId;

        // The view with NO allocation: the lateral returns no row, the LEFT
        // JOIN keeps the stock, and COALESCE turns the absent sum into 0.
        // That null-handling is the half of a LEFT JOIN LATERAL that a parse
        // check cannot reach.
        using (var cmd = new NpgsqlCommand(
            @"SELECT actual_qty, qty_reserved, qty_available, floor
                FROM inv.v_on_hand WHERE stored_item_id = @i", h.Cx, h.Tx))
        {
            cmd.Parameters.AddWithValue("i", sid);
            using var r = cmd.ExecuteReader();
            Assert.True(r.Read(), "inv.v_on_hand returned no row for stock that exists");
            Assert.Equal(Scenario.Qty, r.GetDecimal(0));
            Assert.Equal(0m, r.GetDecimal(1));
            Assert.Equal(Scenario.Qty, r.GetDecimal(2));
            Assert.Equal(2, r.GetInt32(3));   // the join to loc.slot resolved
        }

        // Now give the lateral something to sum.
        Support.EnsureOutboundOrder(h.Cx, h.Tx, TxHarness.Site, s.OutboundOrder,
            TxHarness.Client, TxHarness.Item, Scenario.Qty, TxHarness.Uom);
        h.Exec(
            @"INSERT INTO shp.allocation
                  (site_id, order_number, line_number, stored_item_id, client_code,
                   qty_allocated, status)
              VALUES (@s, @o, 1, @i, @c, 15, 'soft')",
            ("s", TxHarness.Site), ("o", s.OutboundOrder), ("i", sid), ("c", TxHarness.Client));
        h.Exec(
            @"UPDATE shp.outbound_line SET qty_allocated = 15
               WHERE site_id=@s AND order_number=@o AND line_number=1",
            ("s", TxHarness.Site), ("o", s.OutboundOrder));

        using (var cmd = new NpgsqlCommand(
            @"SELECT actual_qty, qty_reserved, qty_available
                FROM inv.v_on_hand WHERE stored_item_id = @i", h.Cx, h.Tx))
        {
            cmd.Parameters.AddWithValue("i", sid);
            using var r = cmd.ExecuteReader();
            Assert.True(r.Read());
            Assert.Equal(Scenario.Qty, r.GetDecimal(0));
            Assert.Equal(15m, r.GetDecimal(1));         // the LATERAL summed
            Assert.Equal(Scenario.Qty - 15m, r.GetDecimal(2));
        }

        // INV-NEG-02 reads qty_available from this view, so it is only
        // meaningful once the view computes it from real rows. 25 >= 0.
        Assert.Equal(0L, h.Scalar<long>(
            "SELECT count(*) FROM inv.v_on_hand WHERE qty_available < 0"));

        // ALLOC-01, the invariant this probe was careful not to trip.
        Assert.Equal(0L, h.Scalar<long>(
            @"SELECT count(*) FROM (
                SELECT ol.site_id FROM shp.outbound_line ol
                LEFT JOIN shp.allocation a
                       ON a.site_id = ol.site_id AND a.order_number = ol.order_number
                      AND a.line_number = ol.line_number AND a.status IN ('soft','hard')
                 GROUP BY ol.site_id, ol.order_number, ol.line_number, ol.qty_allocated
                HAVING ol.qty_allocated <> COALESCE(SUM(a.qty_allocated), 0)) q"));
    }

    // ------------------------------------------------------- machinery

    private static long CountOracleRows(TxHarness h, string oracle)
        => h.Scalar<long>($"SELECT count(*) FROM ({oracle}) oracle");

    /// <summary>
    /// Drops a constraint inside a transaction, runs the probe, rolls back,
    /// and then VERIFIES FROM A SEPARATE CONNECTION that the constraint is
    /// back. Returns the constraint name.
    ///
    /// The separate connection is the part that matters. Checking from inside
    /// the rolled-back transaction's own connection would be checking the
    /// claim against itself.
    /// </summary>
    private static string ProbeWithConstraintDropped(
        string table, string definitionContains, Action<TxHarness> probe)
    {
        string name;
        using (var h = new TxHarness())
        {
            name = h.ConstraintMatching(table, definitionContains);
            h.Exec($"ALTER TABLE {table} DROP CONSTRAINT {name}");
            Assert.False(TxHarness.ConstraintExists(h.Cx, h.Tx, table, name),
                "the constraint should be gone inside this transaction");

            probe(h);

            h.Rollback();
        }

        using var fresh = Db.Open();
        Assert.True(TxHarness.ConstraintExists(fresh, null, table, name),
            $"{table}.{name} did not come back after the rollback");
        return name;
    }
}
