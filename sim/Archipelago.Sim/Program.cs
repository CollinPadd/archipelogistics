using Npgsql;

namespace Archipelago.Sim;

/// <summary>
/// Smoke run: the Phase 1 flow once, end to end, then every operation
/// replayed with the SAME idempotency key to prove the replay has no second
/// effect.
///
/// It rolls back by default. A smoke run that leaves rows behind is only
/// repeatable once, and the first thing anyone does with it is run it twice.
/// Pass --commit to keep the result.
///
/// This is NOT the test suite. That is Step D, in Archipelago.Tests, with
/// assertions instead of printed numbers.
/// </summary>
public static class Program
{
    private const string Site = "FID-01";
    private const string Client = "ORBL";
    private const string Item = "CONSUM-GAS";
    private const string Uom = "EA";
    private const string Actor = "sim/smoke";

    public static int Main(string[] args)
    {
        // Subcommand dispatch. `dotnet run --project Archipelago.Sim` with no
        // arguments still runs the smoke flow and still has to exit 0 — that
        // is the one behaviour Step C was forbidden to break — so the travel
        // model is reachable only by naming it.
        if (args.Length > 0 && args[0] == "travel")
            return TravelRun.Execute(args[1..]);
        if (args.Length > 0 && args[0] == "rules")
            return LiftRuleRun.Execute(args[1..]);
        if (args.Length > 0 && args[0] == "siting")
            return SitingRun.Execute(args[1..]);

        // Step E. `sweep` replicates every parameter cell across many seeds and
        // reports distributions, because Step B already proved that one run of
        // one seed cannot measure a mean: it measured 53.3 pallets/h against a
        // declared 60 with nothing wrong at all. It is a named subcommand for
        // the same reason `travel` is — the no-argument smoke run is the one
        // behaviour this project is forbidden to break.
        if (args.Length > 0 && args[0] == "sweep")
            return Sweep.Execute(args[1..]);

        // The fixed-input batch model, and the provenance demonstration. Both
        // files were written complete by agents that were forbidden to touch
        // this one and both carried a comment asking for the subcommand to be
        // wired here; until it was, neither could be run at all.
        if (args.Length > 0 && args[0] == "batch")
            return BatchRun.Execute(args[1..]);
        if (args.Length > 0 && args[0] == "provenance")
            return ProvenanceDemo.Execute(args[1..]);

        // The site drill-down export. Writes out/<site>/timeline.json for the
        // network chart to replay, and deliberately has no --commit: see the
        // header of TimelineRun.cs for the decision that is.
        if (args.Length > 0 && args[0] == "timeline")
            return TimelineRun.Execute(args[1..]);

        // The weather layer. Scenario in, baseline-vs-weather schedule out,
        // to out/weather/. Reads loc.site and net.leg and writes nothing to
        // the database: weather is scenario input, not ledger data.
        if (args.Length > 0 && args[0] == "weather")
            return WeatherRun.Execute(args[1..]);

        var commit = args.Contains("--commit");
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss");

        using var cx = Db.Open();
        using var tx = cx.BeginTransaction();

        Console.WriteLine($"archipelago simulation core — smoke run ({(commit ? "COMMIT" : "ROLLBACK")})");
        Console.WriteLine(new string('-', 68));

        var before = Support.Scalar<long>(cx, tx, "SELECT count(*) FROM inv.movement");
        var seamBefore = Seam.Crossings;

        // ---------------------------------------------------------- 1
        var k1 = Guid.NewGuid();
        var order = $"IN-{stamp}";
        var r1 = CreateInboundOrder.Execute(cx, k1, new CreateInboundOrderRequest(
            Site, order, Client, "raw_material", Actor,
            new[] { new OrderLine(Item, 40m, Uom) },
            OriginSite: null, ExpectedDate: today), tx);
        Console.WriteLine($"1 CreateInboundOrder  order={r1.OrderNumber} lines={r1.LineCount}");

        // ---------------------------------------------------------- 2
        var k2 = Guid.NewGuid();
        var r2 = Receive.Execute(cx, k2, new ReceiveRequest(
            Site, Client, "DOCK-01", Actor,
            new[] { new ReceiveLine(Item, 40m, Uom, today, LotCode: $"L{stamp}", OrderLine: 1) },
            OrderNumber: order), tx);
        var dockSid = r2.StoredItemIds[0];
        Console.WriteLine($"2 Receive             receipt={r2.ReceiptId} stored_item={dockSid} @DOCK-01 qty=40");

        // ---------------------------------------------------------- 3
        // A floor-2 slot on purpose: 67% of putaways need a lift, and the
        // whole inter-floor finding depends on that being the normal path.
        var k3 = Guid.NewGuid();
        var rackSlot = Support.Scalar<string>(cx, tx,
            "SELECT slot_id FROM loc.slot WHERE site_id=@s AND floor=2 ORDER BY slot_id LIMIT 1",
            ("s", Site));
        var r3 = Putaway.Execute(cx, k3, new PutawayRequest(
            Site, dockSid, rackSlot, 40m, Actor), tx);
        Console.WriteLine($"3 Putaway             DOCK-01 -> {rackSlot} stored_item={r3.ToStoredItemId} wq={r3.WorkQueueId}");

        // ---------------------------------------------------------- 4
        var k4 = Guid.NewGuid();
        var outOrder = $"OUT-{stamp}";
        Support.EnsureOutboundOrder(cx, tx, Site, outOrder, Client, Item, 40m, Uom);
        var r4 = Pick.Execute(cx, k4, new PickRequest(
            Site, r3.ToStoredItemId, "STG-01-01", 40m, outOrder, 1, Actor), tx);
        Console.WriteLine($"4 Pick                {rackSlot} -> STG-01-01 pick={r4.PickId} wq={r4.WorkQueueId}");

        // ---------------------------------------------------------- 5
        var k5 = Guid.NewGuid();
        var r5 = Ship.Execute(cx, k5, new ShipRequest(
            Site, r4.ToStoredItemId, 40m, outOrder, 1, Actor, Carrier: "Guemes charter"), tx);
        Console.WriteLine($"5 Ship                shipment={r5.ShipmentId} line={r5.ShipmentLineId} qty=40");

        // ---------------------------------------------------------- 6
        var k6 = Guid.NewGuid();
        var r6 = IssueBol.Execute(cx, k6, new IssueBolRequest(
            Site, r5.ShipmentId, $"BOL-{stamp}", Actor), tx);
        Console.WriteLine($"6 IssueBol            bol={r6.BolNumber}");

        var afterFirst = Support.Scalar<long>(cx, tx, "SELECT count(*) FROM inv.movement");
        Console.WriteLine(new string('-', 68));
        Console.WriteLine($"ledger rows written   {afterFirst - before}");
        Console.WriteLine($"seam crossings        {Seam.Crossings - seamBefore}");

        // --------------------------------------------- replay, same keys
        Console.WriteLine("\nreplaying all six with the SAME idempotency keys");
        CreateInboundOrder.Execute(cx, k1, new CreateInboundOrderRequest(
            Site, order, Client, "raw_material", Actor,
            new[] { new OrderLine(Item, 40m, Uom) }, null, today), tx);
        Receive.Execute(cx, k2, new ReceiveRequest(
            Site, Client, "DOCK-01", Actor,
            new[] { new ReceiveLine(Item, 40m, Uom, today, LotCode: $"L{stamp}", OrderLine: 1) },
            OrderNumber: order), tx);
        Putaway.Execute(cx, k3, new PutawayRequest(Site, dockSid, rackSlot, 40m, Actor), tx);
        Pick.Execute(cx, k4, new PickRequest(
            Site, r3.ToStoredItemId, "STG-01-01", 40m, outOrder, 1, Actor), tx);
        Ship.Execute(cx, k5, new ShipRequest(
            Site, r4.ToStoredItemId, 40m, outOrder, 1, Actor, Carrier: "Guemes charter"), tx);
        IssueBol.Execute(cx, k6, new IssueBolRequest(Site, r5.ShipmentId, $"BOL-{stamp}", Actor), tx);

        var afterReplay = Support.Scalar<long>(cx, tx, "SELECT count(*) FROM inv.movement");
        Console.WriteLine($"ledger rows after replay  {afterReplay - before}  " +
                          (afterReplay == afterFirst ? "UNCHANGED — IDEM-02 holds"
                                                     : "CHANGED — IDEM-02 VIOLATED"));

        // ---------------------------------------- LEDG-01 reconciliation
        //
        // LEFT JOIN, not JOIN. The first version of this used an inner join
        // and therefore could not see an on-hand row with NO ledger rows at
        // all - which is exactly the signature it exists to catch, and
        // exactly what an interruption at Seam.Here would leave behind if the
        // ordering were ever reversed. Against planted state the inner-join
        // form reported 1 mismatch where the correct form reports 2. Found by
        // the Step D positive control, which is the entire argument for
        // having a test that proves the detector can fail.
        var ledgerMismatch = Support.Scalar<long>(cx, tx,
            @"SELECT count(*) FROM (
                SELECT si.stored_item_id
                  FROM inv.stored_item si
                  LEFT JOIN inv.movement m ON m.stored_item_id = si.stored_item_id
                 GROUP BY si.stored_item_id, si.actual_qty
                HAVING COALESCE(sum(m.qty_delta), 0) <> si.actual_qty) q");
        Console.WriteLine($"LEDG-01 mismatches        {ledgerMismatch}  " +
                          (ledgerMismatch == 0 ? "ledger reconciles to on-hand" : "LEDGER DOES NOT RECONCILE"));

        var netQty = Support.Scalar<decimal>(cx, tx,
            "SELECT COALESCE(sum(actual_qty),0) FROM inv.stored_item WHERE site_id=@s", ("s", Site));
        Console.WriteLine($"on-hand at {Site}       {netQty}  (40 received, 40 shipped, so zero is correct)");

        if (commit) { tx.Commit(); Console.WriteLine("\nCOMMITTED."); }
        else { tx.Rollback(); Console.WriteLine("\nROLLED BACK. Nothing persisted; pass --commit to keep it."); }

        var ok = afterReplay == afterFirst && ledgerMismatch == 0;
        return ok ? 0 : 1;
    }
}
