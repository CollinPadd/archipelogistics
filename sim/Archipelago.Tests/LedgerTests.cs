namespace Archipelago.Tests;

// =========================================================================
// LEDG-01: "Every change to on-hand quantity has a corresponding
// movement-ledger row, and the signed deltas reconcile to the change."
//
// One test per operation. After each operation, for every on-hand row in the
// database, sum(inv.movement.qty_delta) per stored_item_id must equal
// inv.stored_item.actual_qty.
//
// SCOPE HONESTY, and it cuts both ways here.
//
// LEDG-01 is transition-scoped: the full statement is about the change across
// an interval, and db/tests/invariants.sql says so in its own block, where
// the query is explicitly labelled a NECESSARY CONDITION ONLY - all it can
// check is that every quantity-changing movement names a row that still
// exists.
//
// These tests are stronger than that query but weaker than the invariant.
// Stronger because the before-state is KNOWN: every stored_item row these
// tests touch is created inside the test transaction by
// Ledger.EnsureStoredItem at zero quantity, so "deltas sum to actual_qty" IS
// the reconciliation of the change, not a coincidence about a resting state.
// Weaker because that argument only holds for rows whose history is entirely
// inside this transaction. For any row that existed before it - which, once
// the simulation commits runs, will be most of them - the same query is a
// necessary condition and nothing more, because an equal-and-opposite pair of
// errors reconciles perfectly.
//
// The honest summary: this suite proves the six operations write a
// reconciling ledger for stock they themselves create, and does not prove
// LEDG-01 for an arbitrary interval. The interval case needs the before-state
// captured at the start of the interval, which is shearline's harness.
//
// The interruption case - ledger row written, seam fires, on-hand update
// never happens - is therefore NOT covered here. Seam.Hook is null in these
// runs. When it is armed, THIS is the query that catches it, which is why the
// query uses a LEFT JOIN (see TxHarness.LedgerMismatches).
// =========================================================================

public sealed class LedgerTests
{
    [Fact]
    public void CreateInboundOrder_LedgerReconciles_LEDG01_WithinTransactionOnly()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        var movementsBefore = h.Scalar<long>("SELECT count(*) FROM inv.movement");
        var onHandRowsBefore = h.Scalar<long>("SELECT count(*) FROM inv.stored_item");
        s.CreateOrder();

        Assert.Equal(0L, h.LedgerMismatches());

        // An inbound order is a statement of intent: nothing has entered the
        // building, so it must write no ledger row and no on-hand row.
        // Asserting this is not padding - an operation that wrote a ledger row
        // here would reconcile fine and still be wrong.
        //
        // Compared against a baseline taken in this transaction rather than
        // against zero: the operational tables happen to be empty today, and a
        // test that silently depends on that starts failing for the wrong
        // reason the first time a simulation run is committed.
        Assert.Equal(0L, h.Scalar<long>("SELECT count(*) FROM inv.movement") - movementsBefore);
        Assert.Equal(0L, h.Scalar<long>("SELECT count(*) FROM inv.stored_item") - onHandRowsBefore);
    }

    [Fact]
    public void Receive_LedgerReconciles_LEDG01_WithinTransactionOnly()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        s.CreateOrder();
        var r = s.Receive();

        Assert.Equal(0L, h.LedgerMismatches());
        AssertReconciles(h, r.StoredItemIds[0], Scenario.Qty);
    }

    [Fact]
    public void Putaway_LedgerReconciles_LEDG01_WithinTransactionOnly()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        var onHandBefore = SiteOnHand(h);
        s.CreateOrder();
        s.Receive();
        var r = s.Putaway();

        Assert.Equal(0L, h.LedgerMismatches());
        // The source row goes to zero and the destination row to 40. Both
        // must reconcile, and the pair must sum to the 40 that was received:
        // a move creates no material.
        AssertReconciles(h, r.FromStoredItemId, 0m);
        AssertReconciles(h, r.ToStoredItemId, Scenario.Qty);
        Assert.Equal(Scenario.Qty, SiteOnHand(h) - onHandBefore);
    }

    [Fact]
    public void Pick_LedgerReconciles_LEDG01_WithinTransactionOnly()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        var onHandBefore = SiteOnHand(h);
        s.CreateOrder();
        s.Receive();
        s.Putaway();
        var r = s.Pick();

        Assert.Equal(0L, h.LedgerMismatches());
        AssertReconciles(h, r.FromStoredItemId, 0m);
        AssertReconciles(h, r.ToStoredItemId, Scenario.Qty);
        Assert.Equal(Scenario.Qty, SiteOnHand(h) - onHandBefore);
    }

    [Fact]
    public void Ship_LedgerReconciles_LEDG01_WithinTransactionOnly()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        var onHandBefore = SiteOnHand(h);
        var ledgerSumBefore = SiteLedgerSum(h);
        s.CreateOrder();
        s.Receive();
        s.Putaway();
        s.Pick();
        s.Ship();

        Assert.Equal(0L, h.LedgerMismatches());
        AssertReconciles(h, s.Picked!.ToStoredItemId, 0m);

        // 40 in, 40 out: the site is empty and the ledger sums to zero.
        // Material left the modeled universe with no destination row, which is
        // what makes shipping look like a conservation break and is why the
        // exemption list is a trust boundary rather than a convenience. See
        // ExemptionTests.
        Assert.Equal(0m, SiteOnHand(h) - onHandBefore);
        Assert.Equal(0m, SiteLedgerSum(h) - ledgerSumBefore);
    }

    [Fact]
    public void IssueBol_LedgerReconciles_LEDG01_WithinTransactionOnly()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        s.RunWholeFlow();

        Assert.Equal(0L, h.LedgerMismatches());

        // MOVE-01, checked here because IssueBol is the operation that would
        // break it: every movement row in the flow moves a quantity, and none
        // of them is a status type.
        Assert.Equal(0L, h.Scalar<long>(
            @"SELECT count(*) FROM inv.movement
               WHERE (qty_delta <> 0 AND tran_type IN ('allocate','deallocate','hold','release_hold'))
                  OR (qty_delta = 0 AND tran_type NOT IN ('allocate','deallocate','hold','release_hold'))"));
    }

    private static decimal SiteOnHand(TxHarness h) => h.Scalar<decimal>(
        "SELECT COALESCE(sum(actual_qty),0) FROM inv.stored_item WHERE site_id=@s",
        ("s", TxHarness.Site));

    private static decimal SiteLedgerSum(TxHarness h) => h.Scalar<decimal>(
        "SELECT COALESCE(sum(qty_delta),0) FROM inv.movement WHERE site_id=@s",
        ("s", TxHarness.Site));

    /// <summary>
    /// The per-row form: this row's deltas sum to this row's quantity, and
    /// it has at least one ledger row. The "at least one" half matters - a
    /// row at zero with no ledger rows reconciles arithmetically and is
    /// precisely the signature of an interruption at the seam.
    /// </summary>
    private static void AssertReconciles(TxHarness h, long storedItemId, decimal expectedQty)
    {
        Assert.Equal(expectedQty, h.Scalar<decimal>(
            "SELECT actual_qty FROM inv.stored_item WHERE stored_item_id=@i", ("i", storedItemId)));
        Assert.Equal(expectedQty, h.Scalar<decimal>(
            "SELECT COALESCE(sum(qty_delta),0) FROM inv.movement WHERE stored_item_id=@i",
            ("i", storedItemId)));
        Assert.True(h.Scalar<long>(
            "SELECT count(*) FROM inv.movement WHERE stored_item_id=@i", ("i", storedItemId)) >= 1,
            $"stored_item {storedItemId} has no movement rows at all");
    }
}
