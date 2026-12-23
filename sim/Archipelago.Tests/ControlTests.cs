using Archipelago.Sim;

namespace Archipelago.Tests;

// =========================================================================
// POSITIVE CONTROLS for the two transition checks.
//
// SnapshotProbeTests exists because an oracle that has never returned a
// witness has not been tested. The same objection applies to the assertions
// in IdempotencyTests and LedgerTests: they pass, and a test that cannot fail
// also passes. A census comparison that compared the wrong thing, or a
// reconciliation query filtered to nothing, would report exactly what these
// did on their first run.
//
// So each detector is pointed at a deliberately broken transition and must
// catch it:
//   - the census must see a second effect when idempotency is bypassed
//   - the ledger reconciliation must see on-hand moved without a ledger row,
//     which is the exact shape an interruption at Seam.Here would leave
//
// Both breakages are produced WITHOUT touching Operations.cs: the first by
// handing the operation a different key, the second by calling
// Ledger.ApplyQty directly, which is what the three-step sequence does at
// step (3) and what an interruption at step (2) would prevent.
// =========================================================================

public sealed class ControlTests
{
    /// <summary>
    /// CONTROL FOR IDEM-02. Receive the same material twice under two
    /// DIFFERENT keys. This is not a replay - it is two genuine receipts - and
    /// the census must change, the ledger must gain a row, and the quantity
    /// must double.
    ///
    /// This is also the concrete form of the sentence the invariants file is
    /// built around: "two receipts of 40 units are indistinguishable from one
    /// receipt of 80". Note what the assertions below have to use to tell them
    /// apart - the receipt count and the ops.idempotency rows, never the
    /// quantity. The quantity is 80 either way.
    /// </summary>
    [Fact]
    public void Control_SecondEffectIsDetected_WhenTheIdempotencyKeyDiffers()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        s.CreateOrder();
        var first = s.Receive();

        var census = h.Census();

        // A second receipt with its own key. Same slot, same item, same lot
        // (NULL), same fifo_date - so it lands on the SAME stored_item row via
        // Ledger.EnsureStoredItem's ON CONFLICT, and the only visible
        // difference is the quantity and the extra receipt.
        var second = Receive.Execute(h.Cx, Guid.NewGuid(), new ReceiveRequest(
            TxHarness.Site, TxHarness.Client, Scenario.DockSlot, TxHarness.Actor,
            [new ReceiveLine(TxHarness.Item, Scenario.Qty, TxHarness.Uom,
                             DateOnly.FromDateTime(DateTime.UtcNow),
                             LotCode: null, HuId: null, OrderLine: 1)],
            OrderNumber: s.InboundOrder), h.Tx);

        var after = h.Census();

        // The detector used by every IDEM-02 test must notice. If this
        // assertion ever fails, those tests are measuring nothing.
        Assert.NotEqual(census["inv.movement"], after["inv.movement"]);
        Assert.NotEqual(census["rcv.receipt"], after["rcv.receipt"]);
        Assert.NotEqual(census["sum(actual_qty)"], after["sum(actual_qty)"]);

        Assert.NotEqual(first.ReceiptId, second.ReceiptId);
        Assert.Equal(first.StoredItemIds[0], second.StoredItemIds[0]);
        Assert.Equal(Scenario.Qty * 2, h.Scalar<decimal>(
            "SELECT actual_qty FROM inv.stored_item WHERE stored_item_id=@i",
            ("i", first.StoredItemIds[0])));

        // And the ledger still reconciles, which is the uncomfortable part:
        // the duplicate is a legal snapshot. LEDG-01 cannot see it, VAR-01
        // cannot see it, and the only record that there were two transitions
        // rather than one is rcv.receipt and ops.idempotency.
        Assert.Equal(0L, h.LedgerMismatches());
    }

    /// <summary>
    /// CONTROL FOR LEDG-01, and a dry run of the interruption itself.
    ///
    /// Ledger.ApplyQty is step (3) of the three-step sequence. Calling it
    /// without step (1) produces on-hand quantity with no ledger row behind
    /// it - the mirror image of what an interruption at Seam.Here would leave,
    /// and the thing LEDG-01 exists to detect. The reconciliation must report
    /// exactly one mismatching row.
    ///
    /// The mirror image, not the real thing, because the real interruption
    /// leaves the LEDGER row and loses the QUANTITY. Both are caught by the
    /// same query - the sum stops matching either way - and only one of them
    /// can be produced here without a crash. Producing the real one is
    /// shearline's job; this proves the oracle that will judge it works.
    /// </summary>
    [Fact]
    public void Control_LedgerMismatchIsDetected_WhenOnHandMovesWithNoLedgerRow()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        s.CreateOrder();
        var r = s.Receive();

        Assert.Equal(0L, h.LedgerMismatches());

        // Step (3) with no step (1). No constraint prevents this; that is why
        // LEDG-01 is enforced_by procedure_only.
        Ledger.ApplyQty(h.Cx, h.Tx, r.StoredItemIds[0], 7m);

        Assert.Equal(1L, h.LedgerMismatches());
        Assert.Equal(Scenario.Qty + 7m, h.Scalar<decimal>(
            "SELECT actual_qty FROM inv.stored_item WHERE stored_item_id=@i",
            ("i", r.StoredItemIds[0])));
        Assert.Equal(Scenario.Qty, h.Scalar<decimal>(
            "SELECT sum(qty_delta) FROM inv.movement WHERE stored_item_id=@i",
            ("i", r.StoredItemIds[0])));

        // The LEFT JOIN half: an on-hand row with NO ledger rows at all is
        // also a mismatch, and the inner-join form of this query in
        // Program.cs's smoke run would report it as clean.
        h.Exec(
            @"INSERT INTO inv.stored_item
                  (site_id, slot_id, client_code, item_number, hu_id, lot_code,
                   fifo_date, actual_qty, uom)
              VALUES (@site, @slot, @client, @item, NULL, 'ORPHAN', DATE '2026-12-22', 3, @uom)",
            ("site", TxHarness.Site), ("slot", Scenario.StagingSlot),
            ("client", TxHarness.Client), ("item", TxHarness.Item), ("uom", TxHarness.Uom));

        Assert.Equal(2L, h.LedgerMismatches());
        Assert.Equal(1L, h.Scalar<long>(
            @"SELECT count(*) FROM (
                SELECT si.stored_item_id
                  FROM inv.stored_item si
                  JOIN inv.movement m ON m.stored_item_id = si.stored_item_id
                 GROUP BY si.stored_item_id, si.actual_qty
                HAVING sum(m.qty_delta) <> si.actual_qty) q"));
    }
}
