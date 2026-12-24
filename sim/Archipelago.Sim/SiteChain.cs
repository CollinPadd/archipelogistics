using System.Globalization;
using System.Text.Json;
using Npgsql;

namespace Archipelago.Sim;

/// <summary>
/// PER-SITE PROCEDURE CHAINS. A site's parameters file may declare a
/// <c>chain</c> block (format: docs/site-chain.md) and the timeline export then
/// runs THAT chain in place of the legacy FID-01 kit. GUE-01 taps casks of
/// drilled oil, dilutes them and runs a factory beside the warehouse; a
/// collection yard consolidates. The engine is shared; what each site does is
/// declared in its own file.
///
/// <para>Two halves, as with the legacy chain. <see cref="TimeChain"/> drives
/// the chain's forklift moves through the travel model among the background
/// traffic, so every move has the model's time; <see cref="RunSiteChain"/>
/// executes the real operations (Receive, Putaway, Kit, Pick, Ship, IssueBol)
/// against the schema inside the export's rolled-back transaction, so every
/// ledger row and lineage edge is genuine.</para>
///
/// <para><b>Timing is a fixed point, not a causal append.</b> The legacy chain
/// adds trips in time order and checks that earlier trips do not move. A
/// factory has parallel branches (the cask is tapped while the crop is being
/// extracted), so a later-declared trip can start earlier than an
/// earlier-declared one. Instead every trip is run with its current arrival
/// time, the arrivals are recomputed from the finishes the run produced, and
/// that repeats until no arrival changes. The schedule exported is one in which
/// every dependency holds against the very run it was measured in.</para>
/// </summary>
public static partial class TimelineRun
{
    // ------------------------------------------------------------- spec
    private sealed record RcptSpec(string Key, string Item, decimal Qty, string Uom, string LotPrefix,
        string Entry, string? OriginIsland, string? OriginSite, string Label);
    private sealed record ConsSpec(string From, decimal Qty);
    private sealed record StepSpec(string Key, string Procedure, string Label, List<ConsSpec> Consume,
        string ProdItem, decimal ProdQty, string ProdUom, string ProdLot, string? Cell,
        double Seconds, string? Basis, string? Check);
    private sealed record ShipSpec(string From, decimal Qty, string Label);
    /// <summary>A gate on the whole chain: it runs only once the network has finished this many of an item.</summary>
    private sealed record ReleaseSpec(int AfterFinished, string OfItem, string? Basis, string? Label);
    private sealed record ChainSpec(string Client, string Carrier, string? Comment,
        List<RcptSpec> Receipts, List<StepSpec> Steps, ShipSpec? Ship, ReleaseSpec? Release);

    private static ChainSpec? ReadChain(string paramsPath)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(paramsPath));
        if (!doc.RootElement.TryGetProperty("chain", out var c) || c.ValueKind != JsonValueKind.Object) return null;
        static string S(JsonElement e, string k, string? dflt = null) =>
            e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! :
            dflt ?? throw new InvalidOperationException($"chain: missing \"{k}\"");
        static string? SN(JsonElement e, string k) =>
            e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static decimal D(JsonElement e, string k) =>
            e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal()
            : throw new InvalidOperationException($"chain: missing number \"{k}\"");

        var receipts = c.GetProperty("receipts").EnumerateArray().Select(r =>
        {
            var entry = S(r, "entry", "non_ferry_island") switch
            {
                "non_ferry_island" => EntryEvent.NonFerryIsland,
                "external" => EntryEvent.External,
                "production_at_guemes" => EntryEvent.ProductionAtGuemes,
                var x => throw new InvalidOperationException($"chain: unknown entry \"{x}\""),
            };
            return new RcptSpec(S(r, "key"), S(r, "item"), D(r, "qty"), S(r, "uom"),
                S(r, "lot_prefix", S(r, "key")), entry, SN(r, "origin_island"), SN(r, "origin_site"),
                S(r, "label", S(r, "item")));
        }).ToList();
        var steps = c.GetProperty("steps").EnumerateArray().Select(s =>
        {
            var p = s.GetProperty("produce");
            return new StepSpec(S(s, "key"), S(s, "procedure"), S(s, "label", S(s, "procedure")),
                s.GetProperty("consume").EnumerateArray().Select(x => new ConsSpec(S(x, "from"), D(x, "qty"))).ToList(),
                S(p, "item"), D(p, "qty"), S(p, "uom"), S(p, "lot_prefix", S(s, "key")),
                SN(s, "cell"), (double)D(s, "seconds"), SN(s, "seconds_basis"), SN(s, "check"));
        }).ToList();
        // A receive-and-hold warehouse (the Orcas N0RD compound) has no steps
        // and no ship: what it takes in stays on its books.
        ShipSpec? ship = c.TryGetProperty("ship", out var sh) && sh.ValueKind == JsonValueKind.Object
            ? new ShipSpec(S(sh, "from"), D(sh, "qty"), S(sh, "label", "ship")) : null;
        ReleaseSpec? release = c.TryGetProperty("release", out var rl) && rl.ValueKind == JsonValueKind.Object
            ? new ReleaseSpec((int)D(rl, "after_finished"), S(rl, "of_item"), SN(rl, "basis"), SN(rl, "label")) : null;
        var spec = new ChainSpec(S(c, "client", "ORBL"), S(c, "carrier", "network charter"), SN(c, "_comment"),
            receipts, steps, ship, release);

        // The rules docs/site-chain.md states, checked before anything runs.
        var held = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var r in receipts)
        {
            if (r.Qty <= 0) throw new InvalidOperationException($"chain: receipt {r.Key} qty must be positive");
            if (!held.TryAdd(r.Key, r.Qty)) throw new InvalidOperationException($"chain: key {r.Key} declared twice");
            if (r.Entry != EntryEvent.ProductionAtGuemes && r.OriginIsland is null && r.OriginSite is null)
                throw new InvalidOperationException($"chain: receipt {r.Key} names no origin_island or origin_site");
        }
        foreach (var s in steps)
        {
            if (s.Consume.Count == 0) throw new InvalidOperationException($"chain: step {s.Key} consumes nothing");
            foreach (var x in s.Consume)
            {
                if (!held.TryGetValue(x.From, out var q))
                    throw new InvalidOperationException($"chain: step {s.Key} consumes {x.From}, which is not declared before it");
                if (x.Qty <= 0 || x.Qty > q)
                    throw new InvalidOperationException($"chain: step {s.Key} takes {x.Qty} of {x.From}, which holds {q}");
                held[x.From] = q - x.Qty;
            }
            if (s.Seconds <= 0) throw new InvalidOperationException($"chain: step {s.Key} needs positive seconds");
            if (!held.TryAdd(s.Key, s.ProdQty)) throw new InvalidOperationException($"chain: key {s.Key} declared twice");
        }
        if (spec.Ship is { } sp)
        {
            if (!held.TryGetValue(sp.From, out var shq) || steps.All(s => s.Key != sp.From))
                throw new InvalidOperationException($"chain: ship.from {sp.From} must name a step");
            if (sp.Qty <= 0 || sp.Qty > shq)
                throw new InvalidOperationException($"chain: ship.qty {sp.Qty} exceeds the {shq} that {sp.From} holds");
        }
        if (spec.Ship is null && steps.Count > 0)
            throw new InvalidOperationException("chain: a chain that makes something must ship it");
        if (spec.Release is { AfterFinished: <= 0 })
            throw new InvalidOperationException("chain: release.after_finished must be positive");
        return spec;
    }

    // ------------------------------------------------------------- plan
    /// <summary>One forklift move of the chain, before and after timing.</summary>
    private sealed record ChainTrip(int N, string Kind, string Key, string Item, string From, string To,
        string? Door, int? Step);

    private sealed record SitePlan(
        ChainSpec Spec, string[] Doors, string[] Racks, string[] Cells, string ShipSlot,
        List<ChainTrip> Trips);

    private static SitePlan PlanSiteChain(NpgsqlConnection cx, NpgsqlTransaction tx, string site,
        ChainSpec spec, List<string> dockSlots, List<string> stageSlots)
    {
        if (dockSlots.Count == 0) throw new InvalidOperationException($"{site} has no dock door");
        var topFloor = Support.Scalar<int>(cx, tx, "SELECT max(floor) FROM loc.slot WHERE site_id=@s", ("s", site));
        var racks = Slots(cx, tx,
            "SELECT slot_id FROM loc.slot WHERE site_id=@s AND floor=@f AND zone_id LIKE 'RACK%' ORDER BY slot_id LIMIT @n",
            ("s", site), ("f", topFloor), ("n", spec.Receipts.Count));
        if (racks.Count < spec.Receipts.Count)
            throw new InvalidOperationException($"{site} has {racks.Count} rack slots on floor {topFloor}, the chain needs {spec.Receipts.Count}");
        var allSlots = new HashSet<string>(Slots(cx, tx, "SELECT slot_id FROM loc.slot WHERE site_id=@s", ("s", site)),
            StringComparer.Ordinal);

        var stage = new Queue<string>(stageSlots);
        string NextStage() => stage.Count > 0 ? stage.Dequeue()
            : throw new InvalidOperationException($"{site} ran out of staging positions for the chain");

        var doors = spec.Receipts.Select((_, i) => dockSlots[i % dockSlots.Count]).ToArray();
        var cells = spec.Steps.Select(s =>
        {
            if (s.Cell is null) return NextStage();
            if (!allSlots.Contains(s.Cell))
                throw new InvalidOperationException($"chain step {s.Key} names cell {s.Cell}, which is not a slot at {site}");
            return s.Cell;
        }).ToArray();
        var shipSlot = spec.Ship is null ? "" : NextStage();

        var trips = new List<ChainTrip>();
        var at = new Dictionary<string, string>(StringComparer.Ordinal);
        var item = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < spec.Receipts.Count; i++)
        {
            var r = spec.Receipts[i];
            trips.Add(new ChainTrip(trips.Count + 1, "putaway", r.Key, r.Item, doors[i], racks[i], doors[i], null));
            at[r.Key] = racks[i]; item[r.Key] = r.Item;
        }
        for (var s = 0; s < spec.Steps.Count; s++)
        {
            var st = spec.Steps[s];
            foreach (var x in st.Consume)
                if (at[x.From] != cells[s])
                {
                    trips.Add(new ChainTrip(trips.Count + 1, "move", x.From, item[x.From], at[x.From], cells[s], null, s));
                    at[x.From] = cells[s];
                }
            at[st.Key] = cells[s]; item[st.Key] = st.ProdItem;
        }
        if (spec.Ship is { } sp)
            trips.Add(new ChainTrip(trips.Count + 1, "pick", sp.From, item[sp.From], at[sp.From], shipSlot, null, null));
        return new SitePlan(spec, doors, racks.ToArray(), cells, shipSlot, trips);
    }

    // ------------------------------------------------------------- time
    private sealed record StepTime(double Start, double End);

    /// <summary>
    /// Arrival time of every chain trip and start/end of every step, from the
    /// finishes of one run. Pure: the fixed point iterates this.
    /// </summary>
    private static (double[] Arrive, StepTime[] Steps, double ShipReady) Derive(
        SitePlan plan, double followAt, Func<int, double> finish)
    {
        var spec = plan.Spec;
        var arrive = new double[plan.Trips.Count];
        var ready = new Dictionary<string, double>(StringComparer.Ordinal);
        var cellFree = new Dictionary<string, double>(StringComparer.Ordinal);
        var steps = new StepTime[spec.Steps.Count];
        foreach (var t in plan.Trips.Where(t => t.Kind == "putaway"))
        {
            arrive[t.N - 1] = followAt;
            ready[t.Key] = finish(t.N);
        }
        for (var s = 0; s < spec.Steps.Count; s++)
        {
            var st = spec.Steps[s];
            foreach (var t in plan.Trips.Where(t => t.Kind == "move" && t.Step == s))
            {
                arrive[t.N - 1] = ready[t.Key];
                ready[t.Key] = finish(t.N);
            }
            var start = st.Consume.Max(x => ready[x.From]);
            if (cellFree.TryGetValue(plan.Cells[s], out var free)) start = Math.Max(start, free);
            var end = start + st.Seconds;
            steps[s] = new StepTime(start, end);
            cellFree[plan.Cells[s]] = end;
            // A partial draw leaves the remainder where it is, available
            // again once the step that drew from it is finished.
            foreach (var x in st.Consume) ready[x.From] = end;
            ready[st.Key] = end;
        }
        if (spec.Ship is null) return (arrive, steps, ready.Values.DefaultIfEmpty(followAt).Max());
        var ship = plan.Trips[^1];
        arrive[ship.N - 1] = ready[spec.Ship.From];
        return (arrive, steps, ready[spec.Ship.From]);
    }

    // ------------------------------------------------------------- operations
    private sealed record SiteChainResult(ChainResult Chain, long[] KitWq, Dictionary<int, long> TripWq);

    private static SiteChainResult RunSiteChain(NpgsqlConnection cx, NpgsqlTransaction tx, string site,
        SitePlan plan, StepTime[] times, TextWriter w)
    {
        var spec = plan.Spec;
        const string actor = "sim/timeline";
        var client = spec.Client;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var seamBefore = Seam.Crossings;
        var sid = new Dictionary<string, long>(StringComparer.Ordinal);
        var qty = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var uom = new Dictionary<string, string>(StringComparer.Ordinal);
        var tripWq = new Dictionary<int, long>();
        var putWq = new List<long>(); var moveWq = new List<long>();

        // receive and put away
        var rcvDetail = new List<string>();
        for (var i = 0; i < spec.Receipts.Count; i++)
        {
            var r = spec.Receipts[i];
            var ord = $"TL-IN-{r.Key}-{stamp}";
            CreateInboundOrder.Execute(cx, Guid.NewGuid(), new CreateInboundOrderRequest(
                site, ord, client, "raw_material", actor,
                [new OrderLine(r.Item, r.Qty, r.Uom)], ExpectedDate: today), tx);
            var rcv = Receive.Execute(cx, Guid.NewGuid(), new ReceiveRequest(
                site, client, plan.Doors[i], actor,
                [new ReceiveLine(r.Item, r.Qty, r.Uom, today, LotCode: $"{r.LotPrefix}-{stamp}", OrderLine: 1)],
                OrderNumber: ord,
                Source: new SourceDeclaration(r.Entry, OriginIsland: r.OriginIsland, OriginSite: r.OriginSite)), tx);
            var put = Putaway.Execute(cx, Guid.NewGuid(), new PutawayRequest(
                site, rcv.StoredItemIds[0], plan.Racks[i], r.Qty, actor), tx);
            sid[r.Key] = put.ToStoredItemId; qty[r.Key] = r.Qty; uom[r.Key] = r.Uom;
            tripWq[plan.Trips.First(t => t.Kind == "putaway" && t.Key == r.Key).N] = put.WorkQueueId;
            putWq.Add(put.WorkQueueId);
            rcvDetail.Add($"{F((double)r.Qty)} {r.Uom} {r.Item} at {plan.Doors[i]} ({r.Label}" +
                          (r.OriginIsland is not null ? $", from {r.OriginIsland}" : r.OriginSite is not null ? $", from {r.OriginSite}" : "") + ")");
        }

        var steps = new List<object>();
        if (spec.Release is { } rel)
            steps.Add(new { procedure = "release", label = rel.Label ?? "Release rule",
                detail = $"released only after the network has finished {rel.AfterFinished} {rel.OfItem}; " +
                         "this run is the receipt at the moment that count is reached",
                check = $"count of finished {rel.OfItem} >= {rel.AfterFinished} before the inbound order is released ({rel.Basis ?? "ASSUMPTION"})",
                after_finished = rel.AfterFinished, of_item = rel.OfItem,
                wq = Array.Empty<long>() });
        steps.AddRange(new List<object>
        {
            new { procedure = "receive", label = "Receive", detail = string.Join("; ", rcvDetail),
                  check = "each receipt line posts against its inbound order with a declared origin (prov.source)",
                  wq = Array.Empty<long>() },
        });

        // steps
        var kitWq = new long[spec.Steps.Count];
        var stepEntries = new List<object>();
        var moveDetail = new List<string>();
        var at = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < spec.Receipts.Count; i++) at[spec.Receipts[i].Key] = plan.Racks[i];
        for (var s = 0; s < spec.Steps.Count; s++)
        {
            var st = spec.Steps[s];
            var cell = plan.Cells[s];
            foreach (var trip in plan.Trips.Where(t => t.Kind == "move" && t.Step == s))
            {
                var mv = Putaway.Execute(cx, Guid.NewGuid(), new PutawayRequest(
                    site, sid[trip.Key], cell, qty[trip.Key], actor), tx);
                sid[trip.Key] = mv.ToStoredItemId;
                tripWq[trip.N] = mv.WorkQueueId; moveWq.Add(mv.WorkQueueId);
                moveDetail.Add($"{trip.Key} {trip.From} -> {cell}");
                at[trip.Key] = cell;
            }
            var kit = Kit.Execute(cx, Guid.NewGuid(), new KitRequest(
                site,
                st.Consume.Select(x => new KitComponent(sid[x.From], x.Qty)).ToList(),
                ProducedItem: st.ProdItem, ProducedQty: st.ProdQty, ProducedUom: st.ProdUom,
                ToSlot: cell, Actor: actor, ProducedLotCode: $"{st.ProdLot}-{stamp}", ProducedFifoDate: today,
                DurationSeconds: (int)Math.Round(st.Seconds)), tx);
            foreach (var x in st.Consume) qty[x.From] -= x.Qty;
            sid[st.Key] = kit.ProducedStoredItemId; qty[st.Key] = st.ProdQty; uom[st.Key] = st.ProdUom;
            at[st.Key] = cell;
            kitWq[s] = kit.WorkQueueId;
            var left = st.Consume.Where(x => qty[x.From] > 0)
                .Select(x => $"{F((double)qty[x.From])} {uom[x.From]} of {x.From} stays at {cell}").ToList();
            stepEntries.Add(new
            {
                procedure = st.Procedure,
                label = st.Label,
                key = st.Key,
                cell,
                detail = string.Join(" + ", st.Consume.Select(x => $"{F((double)x.Qty)} {uom[x.From]} {x.From}")) +
                         $" -> {F((double)st.ProdQty)} {st.ProdUom} {st.ProdItem} at {cell}; {kit.LineageIds.Count} lineage edges" +
                         (left.Count > 0 ? "; " + string.Join("; ", left) : ""),
                check = st.Check ?? "kit_consume rows equal the declared draw; kit_produce posts the output; one lineage edge per input",
                seconds = st.Seconds,
                seconds_basis = st.Basis,
                start_s = Math.Round(times[s].Start, 3),
                end_s = Math.Round(times[s].End, 3),
                wq = new[] { kit.WorkQueueId },
            });
        }
        steps.Add(new { procedure = "putaway", label = "Put away",
            detail = $"{spec.Receipts.Count} receipts dock -> rack {string.Join(", ", plan.Racks)}",
            check = "each move posts -qty at the dock and +qty at the rack, netting to zero",
            wq = putWq.ToArray() });
        if (moveWq.Count > 0)
            steps.Add(new { procedure = "move", label = "Move to the cell",
                detail = string.Join("; ", moveDetail),
                check = "each move nets to zero; the whole cask or tote moves, a partial draw happens at the cell",
                wq = moveWq.ToArray() });
        var n = steps.Count;
        foreach (var e in stepEntries) steps.Add(e);

        // ship (a receive-and-hold site has none)
        string prodItem; long tracedSid;
        if (spec.Ship is { } shp)
        {
        var from = shp.From;
        prodItem = spec.Steps.First(s => s.Key == from).ProdItem;
        var outK = $"TL-OUT-{from}-{stamp}";
        Support.EnsureOutboundOrder(cx, tx, site, outK, client, prodItem, shp.Qty, uom[from]);
        var pick = Pick.Execute(cx, Guid.NewGuid(), new PickRequest(
            site, sid[from], plan.ShipSlot, shp.Qty, outK, 1, actor), tx);
        tripWq[plan.Trips[^1].N] = pick.WorkQueueId;
        var ship = Ship.Execute(cx, Guid.NewGuid(), new ShipRequest(
            site, pick.ToStoredItemId, shp.Qty, outK, 1, actor, Carrier: spec.Carrier), tx);
        var bol = IssueBol.Execute(cx, Guid.NewGuid(), new IssueBolRequest(
            site, ship.ShipmentId, $"BOL-{stamp}", actor), tx);
        steps.Add(new { procedure = "ship", label = shp.Label,
            detail = $"{F((double)shp.Qty)} {uom[from]} {prodItem} {at[from]} -> {plan.ShipSlot}, order {outK}, " +
                     $"shipment {ship.ShipmentId}, BOL {bol.BolNumber}, {spec.Carrier}",
            check = "picked quantity covers the shipped quantity (shp.outbound_line CHECK); a BOL is cut",
            wq = new[] { pick.WorkQueueId } });

            tracedSid = sid[from];
        }
        else
        {
            var last = spec.Receipts[^1];
            prodItem = last.Item; tracedSid = sid[last.Key];
            steps.Add(new { procedure = "hold", label = "Hold on the books",
                detail = string.Join("; ", spec.Receipts.Select(r => $"{F((double)qty[r.Key])} {r.Uom} {r.Item} held at {at[r.Key]}")),
                check = "on-hand equals the receipt: nothing consumed, nothing shipped; the lot keeps its lineage to where it was made",
                wq = Array.Empty<long>() });
        }
        var (ledger, lineage) = ReadBooks(cx, tx, site);
        var origins = Prov.Origins(cx, tx, tracedSid);
        var islands = origins.Select(o => o.OriginIsland ?? o.OriginSite).Where(s => s is not null)
            .Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();
        steps.Add(new
        {
            procedure = "origin",
            label = "Origin",
            detail = $"prov.v_origin names {islands.Count} origin(s) for {prodItem} after its inputs were drawn down: " +
                     string.Join(", ", islands),
            check = "every on-hand row descends from a declared source (PROV-01) through an acyclic lineage (PROV-02)",
            wq = Array.Empty<long>(),
        });

        w.WriteLine($"site chain        {spec.Receipts.Count} receipts, {spec.Steps.Count} steps " +
                    $"({string.Join(" -> ", spec.Steps.Select(s => s.Procedure))}), {(spec.Ship is null ? "holds" : "ship")} {prodItem}; " +
                    $"{ledger.Count} inv.movement rows, {lineage.Count} prov.lineage edges; origins: {string.Join(", ", islands)}");
        _ = n;
        return new SiteChainResult(new ChainResult(ledger, lineage, steps, (int)(Seam.Crossings - seamBefore)), kitWq, tripWq);
    }

    private static (List<object> Ledger, List<object> Lineage) ReadBooks(NpgsqlConnection cx, NpgsqlTransaction tx, string site)
    {
        var ledger = new List<object>();
        using (var cmd = new NpgsqlCommand(
            @"SELECT movement_id, tran_type, item_number, lot_code, from_slot, to_slot,
                     qty_delta, uom, order_number, actor, reason_code, wq_id, stored_item_id
                FROM inv.movement WHERE site_id = @s ORDER BY movement_id", cx, tx))
        {
            cmd.Parameters.AddWithValue("s", site);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                ledger.Add(new
                {
                    movement_id = r.GetInt64(0),
                    tran_type = r.GetString(1),
                    item_number = r.IsDBNull(2) ? (string?)null : r.GetString(2),
                    lot_code = r.IsDBNull(3) ? (string?)null : r.GetString(3),
                    from_slot = r.IsDBNull(4) ? (string?)null : r.GetString(4),
                    to_slot = r.IsDBNull(5) ? (string?)null : r.GetString(5),
                    qty_delta = (double)r.GetDecimal(6),
                    uom = r.IsDBNull(7) ? (string?)null : r.GetString(7),
                    order_number = r.IsDBNull(8) ? (string?)null : r.GetString(8),
                    actor = r.GetString(9),
                    reason_code = r.IsDBNull(10) ? (string?)null : r.GetString(10),
                    wq_id = r.IsDBNull(11) ? (long?)null : r.GetInt64(11),
                    stored_item_id = r.IsDBNull(12) ? (long?)null : r.GetInt64(12),
                });
        }
        var lineage = new List<object>();
        using (var cmd = new NpgsqlCommand(
            @"SELECT lineage_id, child_stored_item_id, parent_stored_item_id, relation, qty_contributed
                FROM prov.lineage WHERE site_id = @s ORDER BY lineage_id", cx, tx))
        {
            cmd.Parameters.AddWithValue("s", site);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                lineage.Add(new
                {
                    lineage_id = r.GetInt64(0),
                    child = r.GetInt64(1),
                    parent = r.IsDBNull(2) ? (long?)null : r.GetInt64(2),
                    relation = r.GetString(3),
                    qty = (double)r.GetDecimal(4),
                });
        }
        return (ledger, lineage);
    }
}
