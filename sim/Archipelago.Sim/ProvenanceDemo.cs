using System.Globalization;
using Npgsql;

namespace Archipelago.Sim;

// =========================================================================
// THE HEADLINE DEMONSTRATION.
//
// Material from TWO DIFFERENT NAMED ISLANDS is received, put away, picked,
// and kitted into ONE finished good. The components are then at zero. And
// prov.v_origin still names both originating islands for that finished good.
//
// That last sentence is the whole deliverable, and it is a claim about a
// question that the movement ledger alone cannot answer. After the kit, the
// ledger holds three honest quantity changes and nothing that relates the
// tank to the particular units it is made of; db/004's header explains why
// the relation is not recoverable afterwards by correlation either. If the
// genealogy was not written as the consumption happened, the answer is gone.
//
// ENTRY POINT: ProvenanceDemo.Execute(string[] args).
// Program.cs is owned by another worker and is NOT touched by this file. Wire
// it in there with a subcommand, e.g.
//     if (args.Length > 0 && args[0] == "provenance")
//         return ProvenanceDemo.Execute(args[1..]);
//
// It ROLLS BACK by default, like the smoke run, for the same reason: a
// demonstration that leaves rows behind is repeatable exactly once. Pass
// --commit to keep the result.
// =========================================================================

public static class ProvenanceDemo
{
    private const string Site = "FID-01";
    private const string Client = "ORBL";
    private const string Actor = "sim/provenance-demo";

    // The two origins. Both are on the non-ferry list named in CONS-01's
    // first exemption, so both receipts legitimately claim
    // 'inbound_receipt_from_non_ferry_island': the islands are outside the
    // modeled network, which is exactly why there is no prior on-hand record
    // to conserve against.
    private const string IslandA = "Sinclair";
    private const string IslandB = "Blakely";

    private const decimal AlloyQty = 1200m;   // KG
    private const decimal CompositeQty = 800m;   // M
    private const decimal TankQty = 1m;     // EA

    public static int Execute(string[] args)
    {
        var commit = args.Contains("--commit");
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);

        using var cx = Db.Open();
        using var tx = cx.BeginTransaction();

        Line();
        Console.WriteLine($"archipelago — PROVENANCE AFTER CONSUMPTION  ({(commit ? "COMMIT" : "ROLLBACK")})");
        Console.WriteLine("two islands in, one finished good out, origins still answerable");
        Line();

        // Two rack slots on floor 2. Floor 2 on purpose: 67% of positions are
        // above the ground floor, so the ordinary path takes a lift, and the
        // lineage chain therefore has a real move in it rather than a
        // dock-to-staging shortcut.
        var rackSlots = Slots(cx, tx,
            "SELECT slot_id FROM loc.slot WHERE site_id=@s AND floor=2 ORDER BY slot_id LIMIT 2");
        var rackA = rackSlots[0];
        var rackB = rackSlots[1];

        // -------------------------------------------------- 1. receive

        var inA = $"PD-IN-A-{stamp}";
        var inB = $"PD-IN-B-{stamp}";
        CreateInboundOrder.Execute(cx, Guid.NewGuid(), new CreateInboundOrderRequest(
            Site, inA, Client, "raw_material", Actor,
            [new OrderLine("RAW-ALLOY", AlloyQty, "KG")], ExpectedDate: today), tx);
        CreateInboundOrder.Execute(cx, Guid.NewGuid(), new CreateInboundOrderRequest(
            Site, inB, Client, "raw_material", Actor,
            [new OrderLine("RAW-COMP", CompositeQty, "M")], ExpectedDate: today), tx);

        var lotA = $"ALLOY-{stamp}";
        var lotB = $"COMP-{stamp}";

        var recvA = Receive.Execute(cx, Guid.NewGuid(), new ReceiveRequest(
            Site, Client, "DOCK-01", Actor,
            [new ReceiveLine("RAW-ALLOY", AlloyQty, "KG", today, LotCode: lotA, OrderLine: 1)],
            OrderNumber: inA,
            Source: new SourceDeclaration(EntryEvent.NonFerryIsland, OriginIsland: IslandA)), tx);

        var recvB = Receive.Execute(cx, Guid.NewGuid(), new ReceiveRequest(
            Site, Client, "DOCK-03", Actor,
            [new ReceiveLine("RAW-COMP", CompositeQty, "M", today, LotCode: lotB, OrderLine: 1)],
            OrderNumber: inB,
            Source: new SourceDeclaration(EntryEvent.NonFerryIsland, OriginIsland: IslandB)), tx);

        Console.WriteLine($"1 RECEIVE  {AlloyQty,8:0.##} KG RAW-ALLOY  lot {lotA}");
        Console.WriteLine($"           from {IslandA,-12} entry_event={EntryEvent.NonFerryIsland}");
        Console.WriteLine($"           receipt={recvA.ReceiptId} stored_item={recvA.StoredItemIds[0]} prov.source={recvA.SourceIds![0]}");
        Console.WriteLine($"  RECEIVE  {CompositeQty,8:0.##} M  RAW-COMP   lot {lotB}");
        Console.WriteLine($"           from {IslandB,-12} entry_event={EntryEvent.NonFerryIsland}");
        Console.WriteLine($"           receipt={recvB.ReceiptId} stored_item={recvB.StoredItemIds[0]} prov.source={recvB.SourceIds![0]}");

        // -------------------------------------------------- 2. putaway

        var putA = Putaway.Execute(cx, Guid.NewGuid(), new PutawayRequest(
            Site, recvA.StoredItemIds[0], rackA, AlloyQty, Actor), tx);
        var putB = Putaway.Execute(cx, Guid.NewGuid(), new PutawayRequest(
            Site, recvB.StoredItemIds[0], rackB, CompositeQty, Actor), tx);

        Console.WriteLine();
        Console.WriteLine($"2 PUTAWAY  DOCK-01 -> {rackA}   stored_item {putA.FromStoredItemId} -> {putA.ToStoredItemId}");
        Console.WriteLine($"  PUTAWAY  DOCK-03 -> {rackB}   stored_item {putB.FromStoredItemId} -> {putB.ToStoredItemId}");

        // ----------------------------------------------------- 3. pick

        var outA = $"PD-OUT-A-{stamp}";
        var outB = $"PD-OUT-B-{stamp}";
        Support.EnsureOutboundOrder(cx, tx, Site, outA, Client, "RAW-ALLOY", AlloyQty, "KG");
        Support.EnsureOutboundOrder(cx, tx, Site, outB, Client, "RAW-COMP", CompositeQty, "M");

        var pickA = Pick.Execute(cx, Guid.NewGuid(), new PickRequest(
            Site, putA.ToStoredItemId, "STG-01-01", AlloyQty, outA, 1, Actor), tx);
        var pickB = Pick.Execute(cx, Guid.NewGuid(), new PickRequest(
            Site, putB.ToStoredItemId, "STG-01-02", CompositeQty, outB, 1, Actor), tx);

        Console.WriteLine();
        Console.WriteLine($"3 PICK     {rackA} -> STG-01-01   stored_item {pickA.FromStoredItemId} -> {pickA.ToStoredItemId}");
        Console.WriteLine($"  PICK     {rackB} -> STG-01-02   stored_item {pickB.FromStoredItemId} -> {pickB.ToStoredItemId}");

        // ------------------------------------------------------ 4. kit

        var tankLot = $"TANK-{stamp}";
        var kit = Kit.Execute(cx, Guid.NewGuid(), new KitRequest(
            Site,
            [new KitComponent(pickA.ToStoredItemId, AlloyQty),
             new KitComponent(pickB.ToStoredItemId, CompositeQty)],
            ProducedItem: "FAB-TANK", ProducedQty: TankQty, ProducedUom: "EA",
            ToSlot: "STG-02-01", Actor: Actor,
            ProducedLotCode: tankLot, ProducedFifoDate: today), tx);

        Console.WriteLine();
        Console.WriteLine($"4 KIT      consume {AlloyQty:0.##} KG + {CompositeQty:0.##} M");
        Console.WriteLine($"           produce {TankQty:0.##} EA FAB-TANK lot {tankLot} at STG-02-01");
        Console.WriteLine($"           stored_item={kit.ProducedStoredItemId}  lineage edges={kit.LineageIds.Count}");

        // ------------------------- 5. the components are gone --------

        Console.WriteLine();
        Line();
        Console.WriteLine("THE COMPONENTS ARE NOW AT ZERO. The ledger records three honest quantity");
        Console.WriteLine("changes and nothing that says the tank is made of these particular units.");
        Line();
        Console.WriteLine($"{"stored_item",-12} {"item",-11} {"lot",-22} {"slot",-12} {"on_hand",12}");
        foreach (var sid in new[] { pickA.ToStoredItemId, pickB.ToStoredItemId, kit.ProducedStoredItemId })
        {
            var row = StoredItem.Read(cx, tx, sid);
            Console.WriteLine($"{sid,-12} {row.ItemNumber,-11} {row.LotCode ?? "",-22} {row.SlotId,-12} {row.ActualQty,12:0.####} {row.Uom}");
        }

        Console.WriteLine();
        Console.WriteLine("inv.movement rows written by the kit:");
        PrintQuery(cx, tx,
            @"SELECT tran_type, item_number, lot_code, qty_delta, uom
                FROM inv.movement
               WHERE tran_type IN ('kit_consume','kit_produce') AND wq_id = @wq
               ORDER BY movement_id",
            ("wq", kit.WorkQueueId));

        // ------------------------- 6. THE ANSWER ----------------------

        Console.WriteLine();
        Line();
        Console.WriteLine($"prov.v_origin FOR stored_item {kit.ProducedStoredItemId} (FAB-TANK {tankLot})");
        Console.WriteLine("asked AFTER the components were consumed to zero");
        Line();

        var origins = Prov.Origins(cx, tx, kit.ProducedStoredItemId);
        Console.WriteLine($"{"origin_island",-14} {"entry_event",-40} {"source_item",-11} {"lot",-22} {"qty",10} {"depth",6}");
        foreach (var o in origins)
            Console.WriteLine($"{o.OriginIsland ?? "(none)",-14} {o.EntryEvent,-40} {o.SourceItemNumber,-11} " +
                              $"{o.SourceLotCode ?? "",-22} {o.QtyContributed,10:0.##} {o.Depth,6}");

        var islands = origins.Select(o => o.OriginIsland).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();
        Console.WriteLine();
        Console.WriteLine($"=> {origins.Count} origin row(s), {islands.Count} distinct island(s): {string.Join(", ", islands)}");
        Console.WriteLine($"=> both named: {(islands.Contains(IslandA) && islands.Contains(IslandB) ? "YES" : "NO")}");
        Console.WriteLine($"=> deepest walk: {(origins.Count == 0 ? 0 : origins.Max(o => o.Depth))} hops " +
                          "(received -> moved -> moved -> kit_consumed)");

        // ------------------------- 7. the oracles ---------------------

        Console.WriteLine();
        Line();
        Console.WriteLine("ORACLES, run against this state");
        Line();
        Console.WriteLine($"PROV-01 (every on-hand row descends from a source)  violations = {Prov.Prov01Violations(cx, tx)}");
        Console.WriteLine($"PROV-02 (lineage graph is acyclic)                  violations = {Prov.Prov02Violations(cx, tx)}");
        Console.WriteLine($"LEDG-01 (ledger deltas reconcile to on-hand)        mismatches = " +
                          Support.Scalar<long>(cx, tx,
                              @"SELECT count(*) FROM (
                                  SELECT si.stored_item_id FROM inv.stored_item si
                                    LEFT JOIN inv.movement m ON m.stored_item_id = si.stored_item_id
                                   GROUP BY si.stored_item_id, si.actual_qty
                                  HAVING COALESCE(sum(m.qty_delta),0) <> si.actual_qty) q"));
        Console.WriteLine($"seam crossings so far this process                  = {Seam.Crossings}");

        // ------------------------- 8. the cost rollup -----------------

        var outTank = $"PD-OUT-T-{stamp}";
        Support.EnsureOutboundOrder(cx, tx, Site, outTank, Client, "FAB-TANK", TankQty, "EA");

        // THE FINISHED GOOD IS PICKED BEFORE IT IS SHIPPED, and the schema
        // insisted on it. shp.outbound_line carries the CHECK
        // shipped_within_picked, so shipping a kitted good straight out of the
        // kitting lane raises 23514: qty_picked is still zero because nothing
        // picked it. That is the schema being right - a finished good that was
        // never picked was never confirmed to exist at a shipping lane - and
        // it adds a fifth lineage hop, which is a better test of the walk than
        // the four the headline used.
        var pickTank = Pick.Execute(cx, Guid.NewGuid(), new PickRequest(
            Site, kit.ProducedStoredItemId, "STG-01-03", TankQty, outTank, 1, Actor), tx);

        Console.WriteLine();
        Console.WriteLine($"5 PICK     STG-02-01 -> STG-01-03   stored_item {pickTank.FromStoredItemId} -> {pickTank.ToStoredItemId}");
        Console.WriteLine("           origins after a FIFTH hop, from the row that will actually ship:");
        foreach (var o in Prov.Origins(cx, tx, pickTank.ToStoredItemId))
            Console.WriteLine($"           {o.OriginIsland,-12} {o.SourceItemNumber,-11} qty {o.QtyContributed,8:0.##}  depth {o.Depth}");

        // The cost INPUTS are quantities the simulation knows. The RATES they
        // multiply are not sourced, and every charge line says so.
        var ship = Ship.Execute(cx, Guid.NewGuid(), new ShipRequest(
            Site, pickTank.ToStoredItemId, TankQty, outTank, 1, Actor,
            Carrier: "WSF commercial, Anacortes departure",
            Charges: new ShipCharges(
                Pallets: 1,
                Route: ShipCharges.RouteWsf,
                FerryWaitHours: 2.5m,
                StagingHoldHours: 6m,
                SailingMissed: true,
                InterFloorMoves: 2,
                KitUnitsProduced: TankQty)), tx);

        Console.WriteLine();
        Line();
        Console.WriteLine($"ACCESSORIAL ROLLUP — shipment {ship.ShipmentId}, {ship.ChargeLines} charge line(s)");
        Line();
        Console.WriteLine($"{"charge_code",-18} {"category",-12} {"basis",-12} {"qty",8} {"rate",10} {"amount",11}  verified");
        foreach (var l in Cost.ShipmentLines(cx, tx, ship.ShipmentId))
            Console.WriteLine($"{l.Code,-18} {l.Category,-12} {l.Basis,-12} {l.Qty,8:0.##} {l.UnitRate,10:0.00} " +
                              $"{l.Amount,11:0.00}  {(l.IsVerified ? "yes" : "NO")}");

        var rollup = Cost.ShipmentRollup(cx, tx, ship.ShipmentId);
        if (rollup is not null)
        {
            Console.WriteLine();
            Console.WriteLine($"cost.v_shipment_cost: total {rollup.TotalAmount:0.00} {rollup.Currency}, " +
                              $"unverified {rollup.UnverifiedAmount:0.00} = {rollup.UnverifiedPct:0.0}%");
            Console.WriteLine("=> EVERY rate above is an ASSUMPTION. No WSF tariff, no Skagit County fare");
            Console.WriteLine("   schedule, no carrier contract and no wage rate was available, and");
            Console.WriteLine("   params/site-01.json contains nothing monetary. A total that is 100%");
            Console.WriteLine("   unverified is not a cost; it is a model waiting for its inputs, and the");
            Console.WriteLine("   brief's 14-month payback cannot be derived from it yet.");
        }

        // ---------------------------------------------------- 9. end

        Console.WriteLine();
        Line();
        if (commit)
        {
            tx.Commit();
            Console.WriteLine("COMMITTED. Run tools/check_invariants.py --dsn to validate the state.");
        }
        else
        {
            tx.Rollback();
            Console.WriteLine("ROLLED BACK. Nothing above survives; re-run it as many times as you like.");
        }
        Line();
        return 0;
    }

    // ------------------------------------------------------- helpers

    private static void Line() => Console.WriteLine(new string('-', 78));

    private static List<string> Slots(NpgsqlConnection cx, NpgsqlTransaction tx, string sql)
    {
        using var cmd = new NpgsqlCommand(sql, cx, tx);
        cmd.Parameters.AddWithValue("s", Site);
        using var r = cmd.ExecuteReader();
        var slots = new List<string>();
        while (r.Read()) slots.Add(r.GetString(0));
        return slots;
    }

    private static void PrintQuery(NpgsqlConnection cx, NpgsqlTransaction tx, string sql,
                                   params (string Name, object Value)[] ps)
    {
        using var cmd = new NpgsqlCommand(sql, cx, tx);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        using var r = cmd.ExecuteReader();
        var widths = Enumerable.Range(0, r.FieldCount).Select(i => Math.Max(12, r.GetName(i).Length + 1)).ToArray();
        Console.WriteLine(string.Join(" ", Enumerable.Range(0, r.FieldCount)
            .Select(i => r.GetName(i).PadRight(widths[i]))));
        while (r.Read())
            Console.WriteLine(string.Join(" ", Enumerable.Range(0, r.FieldCount)
                .Select(i => (r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "")
                             .PadRight(widths[i]))));
    }
}
