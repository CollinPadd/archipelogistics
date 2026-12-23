namespace Archipelago.Tests;

// =========================================================================
// IDEM-02: "Replaying any host or inter-site message by its idempotency key
// produces no second effect."
//
// One test per operation. Each runs the operation, takes a census of every
// operational table, runs the SAME operation again with the SAME key, takes a
// second census, and asserts the two are identical.
//
// SCOPE HONESTY. IDEM-02 is transition-scoped. Nothing in db/tests/
// invariants.sql can see a violation, because two receipts of 40 units
// produce a snapshot indistinguishable from one receipt of 80. These tests
// are NOT snapshot checks: they hold the before-state and the after-state in
// the same transaction and compare them across a known operation, which is
// exactly the before/after/identity triple the invariants file says a
// transition invariant needs. Within one transaction, for the keys and rows
// it creates, this is the real check rather than a necessary condition.
//
// WHAT IT STILL DOES NOT COVER: a replay that arrives after the first
// transaction COMMITTED, in a different process, concurrently. The primary
// key on ops.idempotency is what makes that case safe (Idem.Lookup documents
// why SELECT ... FOR UPDATE alone does not), and proving it needs two
// processes and a crash - which is shearline's job, not this suite's.
//
// The cumulative-increment columns are the sharp end of these tests.
// shp.outbound_line.qty_picked and .qty_shipped are written with
// "SET qty_picked = qty_picked + @q". A replay that got past the key check
// would double them, and no row count anywhere would change.
// =========================================================================

public sealed class IdempotencyTests
{
    private static void AssertSameCensus(
        IReadOnlyDictionary<string, decimal> before,
        IReadOnlyDictionary<string, decimal> after)
    {
        foreach (var (k, v) in before)
            Assert.Equal(v, after[k]);
        Assert.Equal(before.Count, after.Count);
    }

    [Fact]
    public void CreateInboundOrder_ReplayWithSameKey_OneSetOfEffects_IDEM02()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);

        var first = s.CreateOrder();
        var census = h.Census();
        var second = s.CreateOrder();          // same key: this IS the replay
        AssertSameCensus(census, h.Census());

        // The contract is "returns the FIRST result", not merely "writes
        // nothing". A caller that gets a different answer cannot tell a
        // replay from a new operation.
        Assert.Equal(first, second);

        Assert.Equal(1L, h.Scalar<long>(
            "SELECT count(*) FROM rcv.inbound_order WHERE site_id=@s AND order_number=@o",
            ("s", TxHarness.Site), ("o", s.InboundOrder)));
        Assert.Equal(1L, h.Scalar<long>(
            "SELECT count(*) FROM rcv.inbound_line WHERE site_id=@s AND order_number=@o",
            ("s", TxHarness.Site), ("o", s.InboundOrder)));
        Assert.Equal(1, s.ReplayCount(s.KeyCreateInboundOrder));
    }

    [Fact]
    public void Receive_ReplayWithSameKey_OneSetOfEffects_IDEM02()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        s.CreateOrder();

        var first = s.Receive();
        var census = h.Census();
        var second = s.Receive();
        AssertSameCensus(census, h.Census());

        // ReceiveResult carries an IReadOnlyList, and record equality on a
        // list member is reference equality, so compare the parts.
        Assert.Equal(first.ReceiptId, second.ReceiptId);
        Assert.Equal(first.StoredItemIds, second.StoredItemIds);

        // rcv.receipt.idem_key is the schema's own idempotency column, a
        // UNIQUE text. Belt and braces with ops.idempotency on purpose: this
        // one survives the application being wrong.
        Assert.Equal(1L, h.Scalar<long>(
            "SELECT count(*) FROM rcv.receipt WHERE idem_key=@k", ("k", s.KeyReceive.ToString())));
        Assert.Equal(1L, h.Scalar<long>(
            "SELECT count(*) FROM rcv.receipt_line WHERE receipt_id=@r", ("r", first.ReceiptId)));
        Assert.Equal(1L, h.Scalar<long>(
            "SELECT count(*) FROM inv.movement WHERE receipt_id=@r", ("r", first.ReceiptId)));

        // 40, not 80. The quantity is the effect that matters.
        Assert.Equal(Scenario.Qty, h.Scalar<decimal>(
            "SELECT actual_qty FROM inv.stored_item WHERE stored_item_id=@i",
            ("i", first.StoredItemIds[0])));

        // rcv.inbound_line.qty_received is also a cumulative increment.
        Assert.Equal(Scenario.Qty, h.Scalar<decimal>(
            @"SELECT qty_received FROM rcv.inbound_line
               WHERE site_id=@s AND order_number=@o AND line_number=1",
            ("s", TxHarness.Site), ("o", s.InboundOrder)));
        Assert.Equal(1, s.ReplayCount(s.KeyReceive));
    }

    [Fact]
    public void Putaway_ReplayWithSameKey_OneSetOfEffects_IDEM02()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        s.CreateOrder();
        s.Receive();

        var first = s.Putaway();
        var census = h.Census();
        var second = s.Putaway();
        AssertSameCensus(census, h.Census());
        Assert.Equal(first, second);

        Assert.Equal(1L, h.Scalar<long>(
            @"SELECT count(*) FROM wrk.work_q
               WHERE site_id=@s AND task_type='putaway' AND to_slot=@to",
            ("s", TxHarness.Site), ("to", s.RackSlot)));

        // TWO ledger rows, not one: a move is -40 against the source row and
        // +40 against the destination row. inv.movement's
        // quantity_types_move_something constraint forbids the single
        // net-zero row, which is the schema forcing the shape that makes
        // LEDG-01 non-vacuous for exactly the operation most likely to lose
        // stock.
        Assert.Equal(2L, h.Scalar<long>(
            "SELECT count(*) FROM inv.movement WHERE wq_id=@w", ("w", first.WorkQueueId)));

        Assert.Equal(0m, h.Scalar<decimal>(
            "SELECT actual_qty FROM inv.stored_item WHERE stored_item_id=@i",
            ("i", first.FromStoredItemId)));
        Assert.Equal(Scenario.Qty, h.Scalar<decimal>(
            "SELECT actual_qty FROM inv.stored_item WHERE stored_item_id=@i",
            ("i", first.ToStoredItemId)));
        Assert.Equal(1, s.ReplayCount(s.KeyPutaway));
    }

    [Fact]
    public void Pick_ReplayWithSameKey_OneSetOfEffects_IDEM02()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        s.CreateOrder();
        s.Receive();
        s.Putaway();

        var first = s.Pick();
        var census = h.Census();
        var second = s.Pick();
        AssertSameCensus(census, h.Census());
        Assert.Equal(first, second);

        Assert.Equal(1L, h.Scalar<long>(
            @"SELECT count(*) FROM shp.pick
               WHERE site_id=@s AND order_number=@o AND line_number=1",
            ("s", TxHarness.Site), ("o", s.OutboundOrder)));
        Assert.Equal(2L, h.Scalar<long>(
            "SELECT count(*) FROM inv.movement WHERE wq_id=@w", ("w", first.WorkQueueId)));

        // The cumulative increment. A second apply would read 80 here with
        // every row count still correct.
        Assert.Equal(Scenario.Qty, h.Scalar<decimal>(
            @"SELECT qty_picked FROM shp.outbound_line
               WHERE site_id=@s AND order_number=@o AND line_number=1",
            ("s", TxHarness.Site), ("o", s.OutboundOrder)));
        Assert.Equal(1, s.ReplayCount(s.KeyPick));
    }

    [Fact]
    public void Ship_ReplayWithSameKey_OneSetOfEffects_IDEM02()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        s.CreateOrder();
        s.Receive();
        s.Putaway();
        s.Pick();

        var first = s.Ship();
        var census = h.Census();
        var second = s.Ship();
        AssertSameCensus(census, h.Census());
        Assert.Equal(first, second);

        // Ship creates the shipment when none is supplied. A replay that got
        // through would create a SECOND shipment, which the census would see
        // - this asserts the specific row as well, because a census equality
        // failure says "something changed" and this says what.
        Assert.Equal(1L, h.Scalar<long>(
            "SELECT count(*) FROM shp.shipment WHERE shipment_id=@i", ("i", first.ShipmentId)));
        Assert.Equal(1L, h.Scalar<long>(
            "SELECT count(*) FROM shp.shipment_line WHERE shipment_id=@i", ("i", first.ShipmentId)));
        Assert.Equal(1L, h.Scalar<long>(
            @"SELECT count(*) FROM inv.movement
               WHERE tran_type='ship' AND order_number=@o", ("o", s.OutboundOrder)));
        Assert.Equal(Scenario.Qty, h.Scalar<decimal>(
            @"SELECT qty_shipped FROM shp.outbound_line
               WHERE site_id=@s AND order_number=@o AND line_number=1",
            ("s", TxHarness.Site), ("o", s.OutboundOrder)));

        // Shipped out of staging, so staging is empty.
        Assert.Equal(0m, h.Scalar<decimal>(
            "SELECT actual_qty FROM inv.stored_item WHERE stored_item_id=@i",
            ("i", s.Picked!.ToStoredItemId)));
        Assert.Equal(1, s.ReplayCount(s.KeyShip));
    }

    [Fact]
    public void IssueBol_ReplayWithSameKey_OneSetOfEffects_IDEM02()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        s.CreateOrder();
        s.Receive();
        s.Putaway();
        s.Pick();
        s.Ship();

        // Census taken BEFORE the first call as well as between the two,
        // because IssueBol's distinguishing property is that it writes no
        // ledger row at all: a status transition is not a quantity change,
        // and inv.movement's status_types_move_nothing /
        // quantity_types_move_something pair makes the conflation
        // unrepresentable.
        var ledgerBefore = h.Scalar<long>("SELECT count(*) FROM inv.movement");

        var first = s.IssueBol();
        var census = h.Census();
        var second = s.IssueBol();
        AssertSameCensus(census, h.Census());
        Assert.Equal(first, second);

        Assert.Equal(ledgerBefore, h.Scalar<long>("SELECT count(*) FROM inv.movement"));
        Assert.Equal(1L, h.Scalar<long>(
            @"SELECT count(*) FROM shp.shipment
               WHERE shipment_id=@i AND bol_number=@b AND status='shipped'",
            ("i", s.Shipped!.ShipmentId), ("b", first.BolNumber)));
        Assert.Equal(1, s.ReplayCount(s.KeyIssueBol));
    }
}
