using Npgsql;

namespace Archipelago.Sim;

// =========================================================================
// THE OPERATIONS, in flow order:
//   CreateInboundOrder -> Receive -> Putaway -> Pick -> [Kit] -> Ship -> IssueBol
//
// SEVEN since 2026-12-23. Kit is optional in the flow - most material is
// picked and shipped as itself - but it is the operation after which the
// ledger can no longer answer where anything came from, which is why
// provenance was built at the same time.
//
// Every operation that changes inv.stored_item.actual_qty does exactly three
// things, in this order, inside one transaction:
//   (1) insert the inv.movement row, with stored_item_id set
//   (2) Seam.Here(...)  <- shearline interrupts here
//   (3) update on-hand, then record the idempotency key
//
// A MOVE IS TWO LEDGER ROWS, NOT ONE. inv.movement carries the constraint
// quantity_types_move_something, which forbids qty_delta = 0 on a 'putaway',
// 'move', 'pick' or 'ship' row. So moving 40 units from slot A to slot B is
// -40 against A's on-hand row and +40 against B's, not one row with a from
// and a to and a zero. That is the schema forcing the right shape: LEDG-01
// reconciles per stored_item_id, and a single net-zero row would make the
// reconciliation vacuous for exactly the operation most likely to lose stock.
//
// -------------------------------------------------------------------------
// ADDED 2026-12-23: PROVENANCE, and a SEVENTH operation, Kit.
//
// Every operation that creates or moves stock now also records DESCENT, in
// prov.source and prov.lineage. The write happens in step (1), beside the
// ledger and BEFORE the seam, for the reason db/004's header gives: the
// ledger records that a quantity changed and never records what became what,
// and the link is not recoverable afterwards by correlation, because two
// consumptions of the same item in the same minute are indistinguishable.
// An interruption after the quantity moved but before the genealogy was
// written would destroy the answer permanently; an interruption at the seam,
// with the genealogy already written, leaves a reconstructible state. The
// full argument is in Provenance.cs.
//
// THE SEAM HAS NOT MOVED. It is still between the ledger write and the
// on-hand update, crossed exactly once per quantity-changing operation.
// Provenance joins the LEDGER's side of it because provenance is a statement
// about the event. Accessorial charges (Ship) join the on-hand update's side
// because a charge is a consequence of the operation having completed, and
// because a charge can be re-derived from the shipment while a genealogy
// cannot be re-derived from anything.
// =========================================================================

public sealed record OrderLine(string ItemNumber, decimal Qty, string Uom);

public sealed record CreateInboundOrderRequest(
    string SiteId, string OrderNumber, string ClientCode, string OrderType,
    string Actor, IReadOnlyList<OrderLine> Lines,
    string? OriginSite = null, DateOnly? ExpectedDate = null);

public sealed record CreateInboundOrderResult(string OrderNumber, int LineCount);

public static class CreateInboundOrder
{
    public const string Name = "create_inbound_order";

    public static CreateInboundOrderResult Execute(
        NpgsqlConnection cx, Guid idemKey, CreateInboundOrderRequest req,
        NpgsqlTransaction? joinTx = null)
        => Tx.Run(cx, joinTx, tx =>
    {
        var prior = Idem.Lookup<CreateInboundOrderResult>(cx, tx, idemKey);
        if (prior is not null) return prior;

        using (var cmd = new NpgsqlCommand(
            @"INSERT INTO rcv.inbound_order
                  (site_id, order_number, client_code, order_type, origin_site, expected_date)
              VALUES (@site, @ord, @client, @type, @origin, @exp)", cx, tx))
        {
            cmd.Parameters.AddWithValue("site", req.SiteId);
            cmd.Parameters.AddWithValue("ord", req.OrderNumber);
            cmd.Parameters.AddWithValue("client", req.ClientCode);
            cmd.Parameters.AddWithValue("type", req.OrderType);
            cmd.Parameters.AddWithValue("origin", (object?)req.OriginSite ?? DBNull.Value);
            cmd.Parameters.AddWithValue("exp", (object?)req.ExpectedDate ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }

        for (var i = 0; i < req.Lines.Count; i++)
        {
            var line = req.Lines[i];
            using var cmd = new NpgsqlCommand(
                @"INSERT INTO rcv.inbound_line
                      (site_id, order_number, line_number, client_code, item_number,
                       qty_expected, uom)
                  VALUES (@site, @ord, @ln, @client, @item, @qty, @uom)", cx, tx);
            cmd.Parameters.AddWithValue("site", req.SiteId);
            cmd.Parameters.AddWithValue("ord", req.OrderNumber);
            cmd.Parameters.AddWithValue("ln", i + 1);
            cmd.Parameters.AddWithValue("client", req.ClientCode);
            cmd.Parameters.AddWithValue("item", line.ItemNumber);
            cmd.Parameters.AddWithValue("qty", line.Qty);
            cmd.Parameters.AddWithValue("uom", line.Uom);
            cmd.ExecuteNonQuery();
        }

        // No quantity moved, so no ledger row and no seam. An inbound order is
        // a statement of intent; nothing has entered the building.
        var result = new CreateInboundOrderResult(req.OrderNumber, req.Lines.Count);
        Idem.Record(cx, tx, idemKey, Name, req.SiteId, req.Actor, result);
        return result;
    });
}

// -------------------------------------------------------------- Receive

public sealed record ReceiveLine(
    string ItemNumber, decimal Qty, string Uom, DateOnly FifoDate,
    string? LotCode = null, string? HuId = null, int? OrderLine = null);

public sealed record ReceiveRequest(
    string SiteId, string ClientCode, string DockSlot, string Actor,
    IReadOnlyList<ReceiveLine> Lines, string? OrderNumber = null,
    string ReasonCode = "RCV-OK",
    // ADDED 2026-12-23. Which CONS-01 exemption this entry claims, and where
    // the material actually came from. Optional so that callers written
    // before provenance existed still compile and still run; those callers
    // get SourceDeclaration.Undeclared, which records an entry whose origin
    // was NOT NAMED as a visible row rather than as a missing one. See
    // SourceDeclaration.UndeclaredOrigin.
    SourceDeclaration? Source = null);

public sealed record ReceiveResult(
    long ReceiptId, IReadOnlyList<long> StoredItemIds,
    // ADDED 2026-12-23. One prov.source row per received line, in line order.
    // Carried on the result because it is part of the first result an
    // idempotent replay must return: a caller that received back a different
    // source id on a replay could not tell a replay from a new entry.
    IReadOnlyList<long>? SourceIds = null);

/// <summary>
/// Material enters the modeled universe here. This is one of the three events
/// named as exemptions on CONS-01 in invariants/invariants.json, and it is an
/// exemption precisely because there is no prior on-hand record to conserve
/// against.
///
/// <para>ADDED 2026-12-23: the exemption is now a ROW. Every received line
/// writes a prov.source naming the entry event it claims, plus a
/// prov.lineage edge with relation 'received' that roots the new stock on
/// that source. An exemption is a trust boundary, and db/004's header states
/// the consequence of leaving one unrecorded: "a trust boundary with no
/// record of what crossed it is an unauditable hole".</para>
/// </summary>
public static class Receive
{
    public const string Name = "receive";

    public static ReceiveResult Execute(
        NpgsqlConnection cx, Guid idemKey, ReceiveRequest req,
        NpgsqlTransaction? joinTx = null)
        => Tx.Run(cx, joinTx, tx =>
    {
        var prior = Idem.Lookup<ReceiveResult>(cx, tx, idemKey);
        if (prior is not null) return prior;

        long receiptId;
        using (var cmd = new NpgsqlCommand(
            @"INSERT INTO rcv.receipt
                  (site_id, order_number, client_code, dock_slot, status, actor, idem_key)
              VALUES (@site, @ord, @client, @dock, 'received', @actor, @key)
              RETURNING receipt_id", cx, tx))
        {
            cmd.Parameters.AddWithValue("site", req.SiteId);
            cmd.Parameters.AddWithValue("ord", (object?)req.OrderNumber ?? DBNull.Value);
            cmd.Parameters.AddWithValue("client", req.ClientCode);
            cmd.Parameters.AddWithValue("dock", req.DockSlot);
            cmd.Parameters.AddWithValue("actor", req.Actor);
            // The schema's own idempotency column, carried as well as the
            // ops.idempotency row. Belt and braces on purpose: this one is a
            // database constraint and survives the application being wrong.
            cmd.Parameters.AddWithValue("key", idemKey.ToString());
            receiptId = (long)cmd.ExecuteScalar()!;
        }

        var ids = new List<long>();
        var sourceIds = new List<long>();
        var decl = req.Source ?? SourceDeclaration.Undeclared;
        for (var i = 0; i < req.Lines.Count; i++)
        {
            var line = req.Lines[i];

            using (var cmd = new NpgsqlCommand(
                @"INSERT INTO rcv.receipt_line
                      (receipt_id, line_number, order_number, order_line, site_id,
                       client_code, item_number, hu_id, lot_code, fifo_date,
                       qty_received, uom)
                  VALUES (@r, @ln, @ord, @oln, @site, @client, @item, @hu, @lot,
                          @fifo, @qty, @uom)", cx, tx))
            {
                cmd.Parameters.AddWithValue("r", receiptId);
                cmd.Parameters.AddWithValue("ln", i + 1);
                cmd.Parameters.AddWithValue("ord", (object?)req.OrderNumber ?? DBNull.Value);
                cmd.Parameters.AddWithValue("oln", (object?)line.OrderLine ?? DBNull.Value);
                cmd.Parameters.AddWithValue("site", req.SiteId);
                cmd.Parameters.AddWithValue("client", req.ClientCode);
                cmd.Parameters.AddWithValue("item", line.ItemNumber);
                cmd.Parameters.AddWithValue("hu", (object?)line.HuId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("lot", (object?)line.LotCode ?? DBNull.Value);
                cmd.Parameters.AddWithValue("fifo", line.FifoDate);
                cmd.Parameters.AddWithValue("qty", line.Qty);
                cmd.Parameters.AddWithValue("uom", line.Uom);
                cmd.ExecuteNonQuery();
            }

            // (0) the row the ledger will name, created at zero quantity
            var sid = Ledger.EnsureStoredItem(cx, tx, req.SiteId, req.DockSlot,
                req.ClientCode, line.ItemNumber, line.HuId, line.LotCode,
                line.FifoDate, line.Uom);

            // (1) ledger first
            var movementId = Ledger.Append(cx, tx, "receipt", req.SiteId, sid, req.ClientCode,
                line.ItemNumber, line.Qty, line.Uom, req.Actor,
                toSlot: req.DockSlot, huId: line.HuId, lotCode: line.LotCode,
                reasonCode: req.ReasonCode, orderNumber: req.OrderNumber,
                receiptId: receiptId);

            // (1b) PROVENANCE, beside the ledger and before the seam.
            //
            // The source row names which CONS-01 exemption this entry claims;
            // the lineage edge roots the new stock on it. The edge carries
            // movement_id so genealogy and quantity can be reconciled against
            // each other instead of being two separate beliefs about the same
            // event - which is what db/004 says the column is for.
            var sourceId = Prov.RecordSource(cx, tx, req.SiteId, decl, req.ClientCode,
                line.ItemNumber, line.Qty, line.Uom, req.Actor,
                lotCode: line.LotCode, receiptId: receiptId);
            Prov.LinkToSource(cx, tx, req.SiteId, sid, sourceId,
                LineageRelation.Received, line.Qty, movementId);
            sourceIds.Add(sourceId);

            // (2) the seam
            Seam.Here(Name);

            // (3) on-hand follows the ledger
            Ledger.ApplyQty(cx, tx, sid, line.Qty);
            ids.Add(sid);

            if (req.OrderNumber is not null && line.OrderLine is not null)
            {
                using var cmd = new NpgsqlCommand(
                    @"UPDATE rcv.inbound_line
                         SET qty_received = qty_received + @q,
                             status = CASE WHEN qty_received + @q >= qty_expected
                                           THEN 'closed' ELSE 'partial' END
                       WHERE site_id = @site AND order_number = @ord AND line_number = @ln",
                    cx, tx);
                cmd.Parameters.AddWithValue("q", line.Qty);
                cmd.Parameters.AddWithValue("site", req.SiteId);
                cmd.Parameters.AddWithValue("ord", req.OrderNumber);
                cmd.Parameters.AddWithValue("ln", line.OrderLine.Value);
                cmd.ExecuteNonQuery();
            }
        }

        var result = new ReceiveResult(receiptId, ids, sourceIds);
        Idem.Record(cx, tx, idemKey, Name, req.SiteId, req.Actor, result);
        return result;
    });
}

// -------------------------------------------------------------- Putaway

public sealed record PutawayRequest(
    string SiteId, long FromStoredItemId, string ToSlot, decimal Qty, string Actor,
    string ReasonCode = "PUT-OK", int? DurationSeconds = null);

public sealed record PutawayResult(
    long FromStoredItemId, long ToStoredItemId, long WorkQueueId, decimal Qty);

public static class Putaway
{
    public const string Name = "putaway";

    public static PutawayResult Execute(
        NpgsqlConnection cx, Guid idemKey, PutawayRequest req,
        NpgsqlTransaction? joinTx = null)
        => Tx.Run(cx, joinTx, tx =>
    {
        var prior = Idem.Lookup<PutawayResult>(cx, tx, idemKey);
        if (prior is not null) return prior;

        var src = StoredItem.Read(cx, tx, req.FromStoredItemId);

        var toSid = Ledger.EnsureStoredItem(cx, tx, req.SiteId, req.ToSlot,
            src.ClientCode, src.ItemNumber, src.HuId, src.LotCode, src.FifoDate, src.Uom);

        // A work-queue row so the renderer has a forklift to draw. duration_s
        // is a placeholder until Step C computes it from the path graph.
        long wqId;
        using (var cmd = new NpgsqlCommand(
            @"INSERT INTO wrk.work_q
                  (site_id, task_type, status, item_number, from_slot, to_slot,
                   hu_id, qty, ref_type, started_utc, duration_s, completed_utc)
              VALUES (@site, 'putaway', 'complete', @item, @from, @to, @hu, @qty,
                      'inbound', now(), @dur, now())
              RETURNING wq_id", cx, tx))
        {
            cmd.Parameters.AddWithValue("site", req.SiteId);
            cmd.Parameters.AddWithValue("item", src.ItemNumber);
            cmd.Parameters.AddWithValue("from", src.SlotId);
            cmd.Parameters.AddWithValue("to", req.ToSlot);
            cmd.Parameters.AddWithValue("hu", (object?)src.HuId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("qty", req.Qty);
            cmd.Parameters.AddWithValue("dur", req.DurationSeconds ?? 90);
            wqId = (long)cmd.ExecuteScalar()!;
        }

        // (1) both ledger rows before either quantity moves
        Ledger.Append(cx, tx, "putaway", req.SiteId, req.FromStoredItemId, src.ClientCode,
            src.ItemNumber, -req.Qty, src.Uom, req.Actor, fromSlot: src.SlotId,
            toSlot: req.ToSlot, huId: src.HuId, lotCode: src.LotCode,
            reasonCode: req.ReasonCode, wqId: wqId);
        var toMovementId = Ledger.Append(cx, tx, "putaway", req.SiteId, toSid, src.ClientCode,
            src.ItemNumber, req.Qty, src.Uom, req.Actor, fromSlot: src.SlotId,
            toSlot: req.ToSlot, huId: src.HuId, lotCode: src.LotCode,
            reasonCode: req.ReasonCode, wqId: wqId);

        // (1b) PROVENANCE. A move creates a NEW on-hand row at the
        // destination grain, and that row's origin is only answerable through
        // the row it came from. Without this edge the chain breaks at the
        // first putaway and every later question about origin is unanswerable
        // for stock that never left the dock.
        //
        // The edge is attached to the POSITIVE ledger row: the descent is the
        // arrival of quantity at the child, not its departure from the parent.
        Prov.LinkToParent(cx, tx, req.SiteId, toSid, req.FromStoredItemId,
            LineageRelation.Moved, req.Qty, toMovementId);

        // (2) the seam. An interruption here leaves both ledger rows written
        // and neither quantity moved: stock is visibly in two places in the
        // ledger and in one place on hand.
        Seam.Here(Name);

        // (3)
        Ledger.ApplyQty(cx, tx, req.FromStoredItemId, -req.Qty);
        Ledger.ApplyQty(cx, tx, toSid, req.Qty);

        var result = new PutawayResult(req.FromStoredItemId, toSid, wqId, req.Qty);
        Idem.Record(cx, tx, idemKey, Name, req.SiteId, req.Actor, result);
        return result;
    });
}

// ----------------------------------------------------------------- Pick

public sealed record PickRequest(
    string SiteId, long FromStoredItemId, string ToStagingSlot, decimal Qty,
    string OrderNumber, int LineNumber, string Actor,
    string ReasonCode = "PICK-OK", int? DurationSeconds = null);

public sealed record PickResult(
    long PickId, long FromStoredItemId, long ToStoredItemId, long WorkQueueId, decimal Qty);

public static class Pick
{
    public const string Name = "pick";

    public static PickResult Execute(
        NpgsqlConnection cx, Guid idemKey, PickRequest req,
        NpgsqlTransaction? joinTx = null)
        => Tx.Run(cx, joinTx, tx =>
    {
        var prior = Idem.Lookup<PickResult>(cx, tx, idemKey);
        if (prior is not null) return prior;

        var src = StoredItem.Read(cx, tx, req.FromStoredItemId);

        var toSid = Ledger.EnsureStoredItem(cx, tx, req.SiteId, req.ToStagingSlot,
            src.ClientCode, src.ItemNumber, src.HuId, src.LotCode, src.FifoDate, src.Uom);

        long wqId;
        using (var cmd = new NpgsqlCommand(
            @"INSERT INTO wrk.work_q
                  (site_id, task_type, status, item_number, from_slot, to_slot,
                   hu_id, qty, ref_type, ref_key, started_utc, duration_s, completed_utc)
              VALUES (@site, 'pick', 'complete', @item, @from, @to, @hu, @qty,
                      'outbound', @ref, now(), @dur, now())
              RETURNING wq_id", cx, tx))
        {
            cmd.Parameters.AddWithValue("site", req.SiteId);
            cmd.Parameters.AddWithValue("item", src.ItemNumber);
            cmd.Parameters.AddWithValue("from", src.SlotId);
            cmd.Parameters.AddWithValue("to", req.ToStagingSlot);
            cmd.Parameters.AddWithValue("hu", (object?)src.HuId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("qty", req.Qty);
            cmd.Parameters.AddWithValue("ref", req.OrderNumber);
            cmd.Parameters.AddWithValue("dur", req.DurationSeconds ?? 120);
            wqId = (long)cmd.ExecuteScalar()!;
        }

        long pickId;
        using (var cmd = new NpgsqlCommand(
            @"INSERT INTO shp.pick
                  (site_id, order_number, line_number, slot_id, item_number,
                   qty_to_pick, qty_picked, status)
              VALUES (@site, @ord, @ln, @slot, @item, @qty, @qty, 'complete')
              RETURNING pick_id", cx, tx))
        {
            cmd.Parameters.AddWithValue("site", req.SiteId);
            cmd.Parameters.AddWithValue("ord", req.OrderNumber);
            cmd.Parameters.AddWithValue("ln", req.LineNumber);
            cmd.Parameters.AddWithValue("slot", src.SlotId);
            cmd.Parameters.AddWithValue("item", src.ItemNumber);
            cmd.Parameters.AddWithValue("qty", req.Qty);
            pickId = (long)cmd.ExecuteScalar()!;
        }

        // (1)
        Ledger.Append(cx, tx, "pick", req.SiteId, req.FromStoredItemId, src.ClientCode,
            src.ItemNumber, -req.Qty, src.Uom, req.Actor, fromSlot: src.SlotId,
            toSlot: req.ToStagingSlot, huId: src.HuId, lotCode: src.LotCode,
            reasonCode: req.ReasonCode, orderNumber: req.OrderNumber, wqId: wqId);
        var toMovementId = Ledger.Append(cx, tx, "pick", req.SiteId, toSid, src.ClientCode,
            src.ItemNumber, req.Qty, src.Uom, req.Actor, fromSlot: src.SlotId,
            toSlot: req.ToStagingSlot, huId: src.HuId, lotCode: src.LotCode,
            reasonCode: req.ReasonCode, orderNumber: req.OrderNumber, wqId: wqId);

        // (1b) PROVENANCE, for the same reason as Putaway: a pick to staging
        // is a move, and the staged row's origin is only answerable through
        // the rack row it came from. The relation is 'moved' and not
        // 'kit_consumed' - nothing has been consumed, the material has
        // changed location and is still itself.
        Prov.LinkToParent(cx, tx, req.SiteId, toSid, req.FromStoredItemId,
            LineageRelation.Moved, req.Qty, toMovementId);

        // (2)
        Seam.Here(Name);

        // (3)
        Ledger.ApplyQty(cx, tx, req.FromStoredItemId, -req.Qty);
        Ledger.ApplyQty(cx, tx, toSid, req.Qty);

        using (var cmd = new NpgsqlCommand(
            @"UPDATE shp.outbound_line
                 SET qty_picked = qty_picked + @q, status = 'picked'
               WHERE site_id = @site AND order_number = @ord AND line_number = @ln",
            cx, tx))
        {
            cmd.Parameters.AddWithValue("q", req.Qty);
            cmd.Parameters.AddWithValue("site", req.SiteId);
            cmd.Parameters.AddWithValue("ord", req.OrderNumber);
            cmd.Parameters.AddWithValue("ln", req.LineNumber);
            cmd.ExecuteNonQuery();
        }

        var result = new PickResult(pickId, req.FromStoredItemId, toSid, wqId, req.Qty);
        Idem.Record(cx, tx, idemKey, Name, req.SiteId, req.Actor, result);
        return result;
    });
}

// ----------------------------------------------------------------- Ship

public sealed record ShipRequest(
    string SiteId, long FromStoredItemId, decimal Qty, string OrderNumber,
    int LineNumber, string Actor, long? ShipmentId = null,
    string? DestSite = null, string? Carrier = null, string ReasonCode = "SHIP-OK",
    // ADDED 2026-12-23. The cost QUANTITIES for this shipment - pallets,
    // ferry wait hours, whether a sailing was missed. Optional, defaulting to
    // ShipCharges.Default, which posts the one line that can be stated
    // without guessing: the loadout handling charge for one pallet. No
    // linehaul line is posted unless a route is declared, because guessing
    // the route is guessing the fare. See Costing.cs.
    ShipCharges? Charges = null);

public sealed record ShipResult(
    long ShipmentId, long ShipmentLineId, decimal Qty,
    // ADDED 2026-12-23. How many cost.accessorial lines this call posted, so
    // a replay returns the same answer rather than appearing to have charged
    // nothing the second time.
    int ChargeLines = 0);

/// <summary>
/// Material leaves the modeled universe here, which is why shipping is the
/// third CONS-01 exemption. The on-hand row is decremented and there is no
/// destination row: the counterpart is the shipment, not another slot.
///
/// <para>ADDED 2026-12-23: Ship also posts the shipment's charge lines into
/// cost.accessorial. The charges go AFTER the on-hand update, on the far
/// side of the seam from provenance, and the asymmetry is deliberate: a
/// charge is a consequence of the shipment having completed and can be
/// re-derived from the shipment afterwards, whereas a genealogy cannot be
/// re-derived from anything and therefore has to be written before the
/// interruption point.</para>
///
/// <para>EVERY RATE IT POSTS IS UNVERIFIED and says so in rate_basis. No
/// tariff was available to this session and
/// cost.v_shipment_cost.unverified_pct will read 100.0 for every shipment it
/// produces. That is the honest state of the cost model, not a placeholder
/// to be quietly improved by inventing fares.</para>
/// </summary>
public static class Ship
{
    public const string Name = "ship";

    public static ShipResult Execute(
        NpgsqlConnection cx, Guid idemKey, ShipRequest req,
        NpgsqlTransaction? joinTx = null)
        => Tx.Run(cx, joinTx, tx =>
    {
        var prior = Idem.Lookup<ShipResult>(cx, tx, idemKey);
        if (prior is not null) return prior;

        var src = StoredItem.Read(cx, tx, req.FromStoredItemId);

        var shipmentId = req.ShipmentId;
        if (shipmentId is null)
        {
            using var cmd = new NpgsqlCommand(
                @"INSERT INTO shp.shipment (site_id, dest_site, carrier, staging_slot, status)
                  VALUES (@site, @dest, @carrier, @slot, 'loading')
                  RETURNING shipment_id", cx, tx);
            cmd.Parameters.AddWithValue("site", req.SiteId);
            cmd.Parameters.AddWithValue("dest", (object?)req.DestSite ?? DBNull.Value);
            cmd.Parameters.AddWithValue("carrier", (object?)req.Carrier ?? DBNull.Value);
            cmd.Parameters.AddWithValue("slot", src.SlotId);
            shipmentId = (long)cmd.ExecuteScalar()!;
        }

        long shipmentLineId;
        using (var cmd = new NpgsqlCommand(
            @"INSERT INTO shp.shipment_line
                  (shipment_id, site_id, order_number, line_number, hu_id, qty_shipped)
              VALUES (@s, @site, @ord, @ln, @hu, @qty)
              RETURNING shipment_line_id", cx, tx))
        {
            cmd.Parameters.AddWithValue("s", shipmentId.Value);
            cmd.Parameters.AddWithValue("site", req.SiteId);
            cmd.Parameters.AddWithValue("ord", req.OrderNumber);
            cmd.Parameters.AddWithValue("ln", req.LineNumber);
            cmd.Parameters.AddWithValue("hu", (object?)src.HuId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("qty", req.Qty);
            shipmentLineId = (long)cmd.ExecuteScalar()!;
        }

        // (1)
        Ledger.Append(cx, tx, "ship", req.SiteId, req.FromStoredItemId, src.ClientCode,
            src.ItemNumber, -req.Qty, src.Uom, req.Actor, fromSlot: src.SlotId,
            huId: src.HuId, lotCode: src.LotCode, reasonCode: req.ReasonCode,
            orderNumber: req.OrderNumber);

        // (2)
        Seam.Here(Name);

        // (3)
        Ledger.ApplyQty(cx, tx, req.FromStoredItemId, -req.Qty);

        using (var cmd = new NpgsqlCommand(
            @"UPDATE shp.outbound_line
                 SET qty_shipped = qty_shipped + @q, status = 'shipped'
               WHERE site_id = @site AND order_number = @ord AND line_number = @ln",
            cx, tx))
        {
            cmd.Parameters.AddWithValue("q", req.Qty);
            cmd.Parameters.AddWithValue("site", req.SiteId);
            cmd.Parameters.AddWithValue("ord", req.OrderNumber);
            cmd.Parameters.AddWithValue("ln", req.LineNumber);
            cmd.ExecuteNonQuery();
        }

        // (4) ACCESSORIAL CHARGES, against the shipment.
        //
        // Posted inside the same transaction and under the same idempotency
        // key as the quantity change, so a replay cannot charge twice: the
        // key is checked at the top of this method and the replay returns
        // before reaching any write at all. Charging twice for one sailing is
        // the cost-model equivalent of a duplicate receipt, and it is just as
        // invisible in a snapshot - two charges of $420 look exactly like one
        // charge of $840.
        var charges = req.Charges ?? ShipCharges.Default;
        var chargeLines = Cost.ForShipment(cx, tx, req.SiteId, shipmentId.Value, charges,
            note: $"order {req.OrderNumber} line {req.LineNumber}");

        var result = new ShipResult(shipmentId.Value, shipmentLineId, req.Qty, chargeLines);
        Idem.Record(cx, tx, idemKey, Name, req.SiteId, req.Actor, result);
        return result;
    });
}

// ------------------------------------------------------------------ Kit

public sealed record KitComponent(long FromStoredItemId, decimal Qty);

public sealed record KitRequest(
    string SiteId, IReadOnlyList<KitComponent> Components,
    string ProducedItem, decimal ProducedQty, string ProducedUom,
    string ToSlot, string Actor,
    string? ProducedLotCode = null, string? ProducedHuId = null,
    DateOnly? ProducedFifoDate = null, int? DurationSeconds = null);

public sealed record KitResult(
    long ProducedStoredItemId, long WorkQueueId, decimal ProducedQty,
    IReadOnlyList<long> ConsumedStoredItemIds, IReadOnlyList<long> LineageIds);

/// <summary>
/// THE OPERATION PROVENANCE EXISTS FOR.
///
/// <para>Kit consumes components and produces a finished good. It is the
/// second CONS-01 exemption, <c>production_at_guemes</c>: "Components are
/// consumed and a finished good is created. Unit count legitimately does not
/// conserve; the BOM relationship conserves instead." 1200 kg of alloy and
/// 800 m of composite become one tank section, and no arithmetic over
/// quantities can relate the two sides.</para>
///
/// <para>AFTER THIS RUNS THE COMPONENTS ARE AT ZERO. The movement ledger
/// then contains three honest quantity changes - two kit_consume rows and
/// one kit_produce row - and nothing whatsoever that says the tank is made
/// of those particular units. db/004's header is explicit that the link is
/// not recoverable by correlation afterwards: two consumptions of the same
/// item in the same minute are indistinguishable, which is the same
/// structural blindness the invariants file describes for duplicate
/// receipts. So Kit writes <c>kit_consumed</c> lineage edges from the
/// produced row to each component row, in step (1) beside the ledger, and
/// prov.v_origin can then still name the island each component came from
/// when the component rows hold nothing at all.</para>
///
/// <para>IT OBEYS THE SAME THREE-STEP CONTRACT as every other
/// quantity-changing operation: all ledger rows first, then
/// <c>Seam.Here("kit")</c> exactly once, then every on-hand update, then the
/// idempotency key. One seam crossing for the whole kit, not one per
/// component - the kit is one transition, and an interruption partway
/// through the components would be an interruption in the middle of step
/// (3), which is the same class of partial state the seam already models.</para>
///
/// <para>NO REASON CODE. ref.reason_code's seed has codes for receipt,
/// putaway, pick, ship and adjustment and none for production. Passing one
/// of those would be mislabelling the movement; inventing a seed row here
/// would be putting reference data in an operation. The column is nullable
/// and is left null until someone adds production reason codes
/// deliberately.</para>
/// </summary>
public static class Kit
{
    public const string Name = "kit";

    public static KitResult Execute(
        NpgsqlConnection cx, Guid idemKey, KitRequest req,
        NpgsqlTransaction? joinTx = null)
        => Tx.Run(cx, joinTx, tx =>
    {
        var prior = Idem.Lookup<KitResult>(cx, tx, idemKey);
        if (prior is not null) return prior;

        if (req.Components.Count == 0)
            throw new InvalidOperationException(
                "a kit with no components produces material from nothing, which is not " +
                "production - it is the conservation break CONS-01 exists to catch. " +
                "Use Receive for material entering the modeled universe.");

        // Read every component before writing anything. The produced row's
        // client is taken from the components rather than from the request,
        // because kitting one client's stock into another client's finished
        // good is a transfer of ownership wearing a production operation's
        // clothes, and in a third-party warehouse that is the failure with
        // money attached (the same one ALLOC-03 guards for allocations).
        // This is a PRECONDITION on the arguments, in the same class as
        // IssueBol's "shipment not found", not an invariant check: the
        // invariant files remain the only place a check lives.
        var sources = req.Components
            .Select(c => (Component: c, Row: StoredItem.Read(cx, tx, c.FromStoredItemId)))
            .ToList();

        var clientCode = sources[0].Row.ClientCode;
        foreach (var (_, row) in sources)
        {
            if (row.ClientCode != clientCode)
                throw new InvalidOperationException(
                    $"components belong to two clients ({clientCode} and {row.ClientCode}); " +
                    "kitting across clients would convert one client's stock into another's.");
            if (row.SiteId != req.SiteId)
                throw new InvalidOperationException(
                    $"component stored_item {row.StoredItemId} is at site {row.SiteId}, " +
                    $"not {req.SiteId}; a kit does not reach across sites.");
        }

        var fifo = req.ProducedFifoDate ?? DateOnly.FromDateTime(DateTime.UtcNow);

        // (0) the produced row, at zero quantity, for the same reason every
        // other operation creates it first: inv.movement.stored_item_id is a
        // foreign key, so the row the ledger names must exist before the
        // ledger can name it, and a row with no quantity is not a quantity
        // change.
        var producedSid = Ledger.EnsureStoredItem(cx, tx, req.SiteId, req.ToSlot,
            clientCode, req.ProducedItem, req.ProducedHuId, req.ProducedLotCode,
            fifo, req.ProducedUom);

        // A work-queue row so the kitting station is visible to the renderer
        // and so the operation has a duration like every other one. ref_type
        // is left null: wrk.work_q's CHECK offers inbound, outbound, count
        // and sailing, and a kit is none of those.
        long wqId;
        using (var cmd = new NpgsqlCommand(
            @"INSERT INTO wrk.work_q
                  (site_id, task_type, status, item_number, from_slot, to_slot,
                   hu_id, qty, started_utc, duration_s, completed_utc)
              VALUES (@site, 'kit', 'complete', @item, @from, @to, @hu, @qty,
                      now(), @dur, now())
              RETURNING wq_id", cx, tx))
        {
            cmd.Parameters.AddWithValue("site", req.SiteId);
            cmd.Parameters.AddWithValue("item", req.ProducedItem);
            cmd.Parameters.AddWithValue("from", sources[0].Row.SlotId);
            cmd.Parameters.AddWithValue("to", req.ToSlot);
            cmd.Parameters.AddWithValue("hu", (object?)req.ProducedHuId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("qty", req.ProducedQty);
            // kitting.kits_per_station_hour is 6 in params/site-01.json, which
            // is 600 s per kit. ASSUMPTION there, so ASSUMPTION here.
            cmd.Parameters.AddWithValue("dur", req.DurationSeconds ?? 600);
            wqId = (long)cmd.ExecuteScalar()!;
        }

        // ---------------------------------------------------------- (1)
        // EVERY ledger row before ANY quantity moves. The consume rows are
        // negative against the components, the produce row is positive
        // against the finished good, and the two sides do not balance - that
        // is the exemption, stated in the data rather than asserted in a
        // comment.
        var consumeMovements = new List<(long StoredItemId, decimal Qty, long MovementId)>();
        foreach (var (component, row) in sources)
        {
            var mid = Ledger.Append(cx, tx, "kit_consume", req.SiteId, row.StoredItemId,
                row.ClientCode, row.ItemNumber, -component.Qty, row.Uom, req.Actor,
                fromSlot: row.SlotId, toSlot: req.ToSlot, huId: row.HuId,
                lotCode: row.LotCode, wqId: wqId,
                note: $"consumed into {req.ProducedItem}");
            consumeMovements.Add((row.StoredItemId, component.Qty, mid));
        }

        var produceMovementId = Ledger.Append(cx, tx, "kit_produce", req.SiteId, producedSid,
            clientCode, req.ProducedItem, req.ProducedQty, req.ProducedUom, req.Actor,
            toSlot: req.ToSlot, huId: req.ProducedHuId, lotCode: req.ProducedLotCode,
            wqId: wqId,
            note: $"produced from {req.Components.Count} component row(s)");

        // --------------------------------------------------------- (1b)
        // PROVENANCE. This is the write the whole exercise is about.
        //
        // One edge per component, child = the finished good, parent = the
        // component row, relation 'kit_consumed', qty_contributed = the
        // quantity that went in. The quantity is on the EDGE because a
        // component can feed several kits and a kit draws on several
        // components; db/004 puts it there so that neither of those has to be
        // a lie.
        //
        // After step (3) below, the parent rows hold zero. The edges do not
        // care: prov.v_origin walks child -> parent -> ... -> prov.source and
        // never joins to actual_qty, so the answer survives the material not
        // doing so.
        var lineageIds = new List<long>();
        foreach (var (storedItemId, qty, movementId) in consumeMovements)
        {
            var lid = Prov.LinkToParent(cx, tx, req.SiteId, producedSid, storedItemId,
                LineageRelation.KitConsumed, qty, movementId);
            if (lid > 0) lineageIds.Add(lid);
        }

        // ---------------------------------------------------------- (2)
        // The seam, ONCE, for the whole kit. An interruption here leaves
        // every ledger row and every lineage edge written and no quantity
        // moved: the components are still on hand, the finished good is at
        // zero, and LEDG-01 reports one mismatch per row involved. That is
        // reconstructible. The reverse ordering would leave a finished good
        // whose components had vanished with no record of having become it,
        // which is not.
        Seam.Here(Name);

        // ---------------------------------------------------------- (3)
        foreach (var (storedItemId, qty, _) in consumeMovements)
            Ledger.ApplyQty(cx, tx, storedItemId, -qty);
        Ledger.ApplyQty(cx, tx, producedSid, req.ProducedQty);

        var result = new KitResult(
            producedSid, wqId, req.ProducedQty,
            consumeMovements.Select(m => m.StoredItemId).ToList(), lineageIds);
        Idem.Record(cx, tx, idemKey, Name, req.SiteId, req.Actor, result);
        return result;
    });
}

// ------------------------------------------------------------- IssueBol

public sealed record IssueBolRequest(
    string SiteId, long ShipmentId, string BolNumber, string Actor);

public sealed record IssueBolResult(long ShipmentId, string BolNumber);

/// <summary>
/// Assigns the bill of lading and closes the shipment. No quantity changes,
/// therefore NO LEDGER ROW AND NO SEAM: inv.movement carries the constraint
/// status_types_move_nothing, and a 'ship' row with qty_delta = 0 is rejected
/// by quantity_types_move_something. A status transition is not a quantity
/// change, and the schema refuses to let the two be conflated.
/// </summary>
public static class IssueBol
{
    public const string Name = "issue_bol";

    public static IssueBolResult Execute(
        NpgsqlConnection cx, Guid idemKey, IssueBolRequest req,
        NpgsqlTransaction? joinTx = null)
        => Tx.Run(cx, joinTx, tx =>
    {
        var prior = Idem.Lookup<IssueBolResult>(cx, tx, idemKey);
        if (prior is not null) return prior;

        using (var cmd = new NpgsqlCommand(
            @"UPDATE shp.shipment
                 SET bol_number = @bol, status = 'shipped', shipped_utc = now()
               WHERE shipment_id = @id AND site_id = @site", cx, tx))
        {
            cmd.Parameters.AddWithValue("bol", req.BolNumber);
            cmd.Parameters.AddWithValue("id", req.ShipmentId);
            cmd.Parameters.AddWithValue("site", req.SiteId);
            if (cmd.ExecuteNonQuery() != 1)
                throw new InvalidOperationException(
                    $"shipment {req.ShipmentId} not found at site {req.SiteId}");
        }

        var result = new IssueBolResult(req.ShipmentId, req.BolNumber);
        Idem.Record(cx, tx, idemKey, Name, req.SiteId, req.Actor, result);
        return result;
    });
}

// ----------------------------------------------------------------- read

public sealed record StoredItemRow(
    long StoredItemId, string SiteId, string SlotId, string ClientCode,
    string ItemNumber, string? HuId, string? LotCode, DateOnly FifoDate,
    decimal ActualQty, string Uom);

public static class StoredItem
{
    public static StoredItemRow Read(NpgsqlConnection cx, NpgsqlTransaction tx, long id)
    {
        using var cmd = new NpgsqlCommand(
            @"SELECT stored_item_id, site_id, slot_id, client_code, item_number,
                     hu_id, lot_code, fifo_date, actual_qty, uom
                FROM inv.stored_item WHERE stored_item_id = @id", cx, tx);
        cmd.Parameters.AddWithValue("id", id);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) throw new InvalidOperationException($"stored_item {id} not found");
        return new StoredItemRow(
            r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
            r.IsDBNull(5) ? null : r.GetString(5),
            r.IsDBNull(6) ? null : r.GetString(6),
            r.GetFieldValue<DateOnly>(7), r.GetDecimal(8), r.GetString(9));
    }
}
