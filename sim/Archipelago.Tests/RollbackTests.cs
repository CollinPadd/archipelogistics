using Archipelago.Sim;

namespace Archipelago.Tests;

// =========================================================================
// The discipline the whole suite rests on, tested rather than assumed.
//
// "Each test opens a transaction, runs operations, asserts, and ROLLS BACK so
// no test leaves a row behind." Every other test in this project is only
// trustworthy if that is true, so it gets its own test - counted from a
// SECOND CONNECTION, because a transaction asking itself whether it committed
// is not evidence.
// =========================================================================

public sealed class RollbackTests
{
    private static readonly string[] OperationalTables =
    [
        "inv.stored_item", "inv.movement",
        "rcv.inbound_order", "rcv.inbound_line", "rcv.receipt", "rcv.receipt_line",
        "shp.outbound_order", "shp.outbound_line", "shp.allocation",
        "shp.pick", "shp.shipment", "shp.shipment_line",
        "wrk.work_q", "ops.idempotency",
        // ADDED 2026-12-23: provenance and cost are operational tables too.
        // A rollback test that did not count them would stop proving anything
        // about the rows the new operations write, while still passing.
        "prov.source", "prov.lineage", "cost.accessorial",
    ];

    private static Dictionary<string, long> Counts(Npgsql.NpgsqlConnection cx)
    {
        var d = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var t in OperationalTables)
            d[t] = TxHarness.Scalar<long>(cx, null, $"SELECT count(*) FROM {t}");
        return d;
    }

    [Fact]
    public void WholeFlow_InATransaction_LeavesNothingBehind()
    {
        using var observer = Db.Open();
        var before = Counts(observer);

        long rowsWrittenInside;
        using (var h = new TxHarness())
        {
            var s = new Scenario(h);
            s.RunWholeFlow();

            // The work really happened: if this were zero the rollback would
            // be proving nothing.
            rowsWrittenInside = h.Scalar<long>("SELECT count(*) FROM inv.movement");
            Assert.True(rowsWrittenInside > before["inv.movement"],
                "the flow wrote no ledger rows, so this test cannot prove a rollback");

            // READ COMMITTED: the observer connection cannot see any of it
            // while the transaction is open. This is also what makes the
            // suite safe to run against the development database at all.
            Assert.Equal(before, Counts(observer));

            h.Rollback();
        }

        Assert.Equal(before, Counts(observer));
    }

    /// <summary>
    /// The seam exists and is crossed exactly where the three-step ordering
    /// says it is: once per quantity-changing operation, and not at all for
    /// the two that change no quantity.
    ///
    /// This is not an invariant from the file. It is the precondition for
    /// every invariant that depends on an interruption being possible at the
    /// right place: when shearline arms Seam.Hook, the number of places it can
    /// cut is the number counted here. A seam that was never crossed would
    /// make the whole harness a no-op and nothing else would notice.
    /// </summary>
    [Fact]
    public void Seam_IsCrossedOncePerQuantityChangingStep()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);

        var at0 = Seam.Crossings;
        s.CreateOrder();
        Assert.Equal(0, Seam.Crossings - at0);      // intent only

        var at1 = Seam.Crossings;
        s.Receive();
        Assert.Equal(1, Seam.Crossings - at1);      // one receive line

        var at2 = Seam.Crossings;
        s.Putaway();
        Assert.Equal(1, Seam.Crossings - at2);      // one seam, two ledger rows

        var at3 = Seam.Crossings;
        s.Pick();
        Assert.Equal(1, Seam.Crossings - at3);

        var at4 = Seam.Crossings;
        s.Ship();
        Assert.Equal(1, Seam.Crossings - at4);

        var at5 = Seam.Crossings;
        s.IssueBol();
        Assert.Equal(0, Seam.Crossings - at5);      // status transition only

        // A replay crosses no seam: it returns the recorded result before
        // reaching any ledger write.
        var at6 = Seam.Crossings;
        s.Receive();
        Assert.Equal(0, Seam.Crossings - at6);

        // Seam.Hook is null throughout. These tests exercise the seam's
        // location, not its effect; arming it is shearline's job.
        Assert.Null(Seam.Hook);
    }
}
