using System.Text.Json;

using Archipelago.Sim;

using SimOps = Archipelago.Sim;

namespace Archipelago.Tests;

// =========================================================================
// PROV-01 and PROV-02, and the question the provenance work exists to answer:
// after the components are gone, can the finished good still name the islands
// its material came from?
//
// Every test rolls back, like the rest of the suite.
//
// WHAT THESE TESTS CAN AND CANNOT ESTABLISH, said up front rather than
// discovered later:
//
//   They CAN establish that the recorded genealogy answers the origin
//   question after consumption, and that the two oracles return zero against
//   a correct flow and a witness against a broken one.
//
//   They CANNOT establish that the recorded genealogy is the TRUE genealogy.
//   A kit that consumed lot A and recorded lot B satisfies PROV-01 perfectly,
//   and nothing in a snapshot distinguishes it. That is the transition-scoped
//   companion invariant named in invariants/invariants.json as PROV-03 and it
//   is not written. Saying so here is cheaper than someone inferring it from
//   a green test run.
//
// THE POSITIVE CONTROLS ARE THE IMPORTANT TESTS. "Every oracle returned zero
// rows" is also what a broken oracle returns, and PROV-02 in particular is a
// recursive query that could silently return nothing forever.
// =========================================================================

public sealed class ProvenanceTests
{
    // Two islands from CONS-01's non-ferry list, so both receipts legitimately
    // claim the same exemption and the test is about descent rather than about
    // the exemption list.
    private const string IslandA = "Sinclair";
    private const string IslandB = "Blakely";

    private const decimal AlloyQty = 1200m;
    private const decimal CompositeQty = 800m;

    /// <summary>
    /// The two-island kit flow, as a reusable fixture: receive from two
    /// islands, put away, pick, kit into one FAB-TANK.
    ///
    /// Not folded into <see cref="Scenario"/> because Scenario models the
    /// single-item Phase 1 happy path that the Step D tests assert against,
    /// and widening it would change the meaning of twenty-five existing tests
    /// to add two.
    /// </summary>
    private sealed class KitFlow
    {
        private readonly TxHarness _h;
        private readonly DateOnly _today = DateOnly.FromDateTime(DateTime.UtcNow);
        private readonly string _suffix = Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();

        public string LotA { get; }
        public string LotB { get; }
        public string TankLot { get; }
        public Guid KeyKit { get; } = Guid.NewGuid();

        public ReceiveResult ReceivedA { get; private set; } = null!;
        public ReceiveResult ReceivedB { get; private set; } = null!;
        public PutawayResult PutA { get; private set; } = null!;
        public PutawayResult PutB { get; private set; } = null!;
        public PickResult PickA { get; private set; } = null!;
        public PickResult PickB { get; private set; } = null!;
        public KitResult? Kitted { get; private set; }

        public KitFlow(TxHarness h)
        {
            _h = h;
            LotA = $"ALLOY-{_suffix}";
            LotB = $"COMP-{_suffix}";
            TankLot = $"TANK-{_suffix}";
        }

        /// <summary>Receive, putaway and pick both components. No kit yet.</summary>
        public void UpToStaging()
        {
            var racks = Racks();

            ReceivedA = SimOps.Receive.Execute(_h.Cx, Guid.NewGuid(), new ReceiveRequest(
                TxHarness.Site, TxHarness.Client, "DOCK-01", TxHarness.Actor,
                [new ReceiveLine("RAW-ALLOY", AlloyQty, "KG", _today, LotCode: LotA)],
                Source: new SourceDeclaration(EntryEvent.NonFerryIsland, OriginIsland: IslandA)),
                _h.Tx);

            ReceivedB = SimOps.Receive.Execute(_h.Cx, Guid.NewGuid(), new ReceiveRequest(
                TxHarness.Site, TxHarness.Client, "DOCK-03", TxHarness.Actor,
                [new ReceiveLine("RAW-COMP", CompositeQty, "M", _today, LotCode: LotB)],
                Source: new SourceDeclaration(EntryEvent.NonFerryIsland, OriginIsland: IslandB)),
                _h.Tx);

            PutA = SimOps.Putaway.Execute(_h.Cx, Guid.NewGuid(), new PutawayRequest(
                TxHarness.Site, ReceivedA.StoredItemIds[0], racks[0], AlloyQty,
                TxHarness.Actor), _h.Tx);
            PutB = SimOps.Putaway.Execute(_h.Cx, Guid.NewGuid(), new PutawayRequest(
                TxHarness.Site, ReceivedB.StoredItemIds[0], racks[1], CompositeQty,
                TxHarness.Actor), _h.Tx);

            var outA = $"KF-OUT-A-{_suffix}";
            var outB = $"KF-OUT-B-{_suffix}";
            Support.EnsureOutboundOrder(_h.Cx, _h.Tx, TxHarness.Site, outA, TxHarness.Client,
                "RAW-ALLOY", AlloyQty, "KG");
            Support.EnsureOutboundOrder(_h.Cx, _h.Tx, TxHarness.Site, outB, TxHarness.Client,
                "RAW-COMP", CompositeQty, "M");

            PickA = SimOps.Pick.Execute(_h.Cx, Guid.NewGuid(), new PickRequest(
                TxHarness.Site, PutA.ToStoredItemId, "STG-01-01", AlloyQty, outA, 1,
                TxHarness.Actor), _h.Tx);
            PickB = SimOps.Pick.Execute(_h.Cx, Guid.NewGuid(), new PickRequest(
                TxHarness.Site, PutB.ToStoredItemId, "STG-01-02", CompositeQty, outB, 1,
                TxHarness.Actor), _h.Tx);
        }

        /// <summary>Consume both components into one finished good.</summary>
        public KitResult DoKit()
        {
            var r = SimOps.Kit.Execute(_h.Cx, KeyKit, new KitRequest(
                TxHarness.Site,
                [new KitComponent(PickA.ToStoredItemId, AlloyQty),
                 new KitComponent(PickB.ToStoredItemId, CompositeQty)],
                ProducedItem: "FAB-TANK", ProducedQty: 1m, ProducedUom: "EA",
                ToSlot: "STG-02-01", Actor: TxHarness.Actor,
                ProducedLotCode: TankLot, ProducedFifoDate: _today), _h.Tx);
            Kitted = r;
            return r;
        }

        private List<string> Racks()
        {
            using var cmd = new Npgsql.NpgsqlCommand(
                "SELECT slot_id FROM loc.slot WHERE site_id=@s AND floor=2 ORDER BY slot_id LIMIT 2",
                _h.Cx, _h.Tx);
            cmd.Parameters.AddWithValue("s", TxHarness.Site);
            using var r = cmd.ExecuteReader();
            var slots = new List<string>();
            while (r.Read()) slots.Add(r.GetString(0));
            return slots;
        }
    }

    // ------------------------------------------------------ the writes

    /// <summary>
    /// Receive records which CONS-01 exemption the entry claimed, and roots
    /// the new stock on it with a 'received' edge.
    ///
    /// The exemption is a trust boundary and this row is what makes the
    /// crossing auditable. Asserting the entry_event by value, not merely that
    /// a row exists, is the point: a source row that claimed the wrong
    /// exemption would satisfy PROV-01 and misrepresent the boundary.
    /// </summary>
    [Fact]
    public void Receive_WritesASourceRowNamingTheExemption_AndARootEdge()
    {
        using var h = new TxHarness();
        var f = new KitFlow(h);
        f.UpToStaging();

        var sid = f.ReceivedA.StoredItemIds[0];
        var sourceId = f.ReceivedA.SourceIds![0];

        Assert.Equal(EntryEvent.NonFerryIsland, h.Scalar<string>(
            "SELECT entry_event FROM prov.source WHERE source_id=@i", ("i", sourceId)));
        Assert.Equal(IslandA, h.Scalar<string>(
            "SELECT origin_island FROM prov.source WHERE source_id=@i", ("i", sourceId)));
        Assert.Equal(AlloyQty, h.Scalar<decimal>(
            "SELECT qty_entered FROM prov.source WHERE source_id=@i", ("i", sourceId)));

        // The receipt is named by the source row, so "what came in under this
        // exemption" and "which receipt was it" are one join apart.
        Assert.Equal(f.ReceivedA.ReceiptId, h.Scalar<long>(
            "SELECT receipt_id FROM prov.source WHERE source_id=@i", ("i", sourceId)));

        // The root edge: names the source, names no parent. db/004's
        // exactly_one_ancestor is what makes the walk terminate at a source
        // without a special case.
        Assert.Equal(1L, h.Scalar<long>(
            @"SELECT count(*) FROM prov.lineage
               WHERE child_stored_item_id=@c AND source_id=@s
                 AND parent_stored_item_id IS NULL AND relation='received'",
            ("c", sid), ("s", sourceId)));

        // The edge names the ledger row that caused it, so genealogy and
        // quantity can be reconciled rather than believed separately.
        Assert.Equal(1L, h.Scalar<long>(
            @"SELECT count(*) FROM prov.lineage l
                JOIN inv.movement m ON m.movement_id = l.movement_id
               WHERE l.child_stored_item_id=@c AND m.tran_type='receipt'
                 AND m.qty_delta = l.qty_contributed",
            ("c", sid)));
    }

    /// <summary>
    /// A caller that names no origin still gets a source row, carrying the
    /// literal 'UNDECLARED'.
    ///
    /// This is the deliberate choice recorded in SourceDeclaration: skipping
    /// the row would make PROV-01 unsatisfiable for that stock and would hide
    /// the gap, while a value that cannot be mistaken for an island makes the
    /// gap countable. The smoke run and the Step D scenario both take this
    /// path, so it is the path most of the suite exercises.
    /// </summary>
    [Fact]
    public void Receive_WithNoDeclaration_StillWritesASource_MarkedUndeclared()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        s.CreateOrder();
        var r = s.Receive();

        Assert.NotNull(r.SourceIds);
        Assert.Single(r.SourceIds!);
        Assert.Equal(SourceDeclaration.UndeclaredOrigin, h.Scalar<string>(
            "SELECT origin_island FROM prov.source WHERE source_id=@i", ("i", r.SourceIds![0])));
        Assert.Equal(EntryEvent.External, h.Scalar<string>(
            "SELECT entry_event FROM prov.source WHERE source_id=@i", ("i", r.SourceIds![0])));
        Assert.Equal(0L, Prov.Prov01Violations(h.Cx, h.Tx));
    }

    /// <summary>
    /// Putaway and Pick each add a 'moved' edge from the new destination row
    /// to the row it came from.
    ///
    /// Without these the chain breaks at the first move and origin becomes
    /// unanswerable for any stock that ever left the dock - which is all of
    /// it. The relation is 'moved' and not 'kit_consumed' because nothing has
    /// been consumed: the material has changed location and is still itself.
    /// </summary>
    [Fact]
    public void PutawayAndPick_AddMovedEdges_KeepingTheChainWalkable()
    {
        using var h = new TxHarness();
        var f = new KitFlow(h);
        f.UpToStaging();

        foreach (var (child, parent) in new[]
                 {
                     (f.PutA.ToStoredItemId, f.PutA.FromStoredItemId),
                     (f.PutB.ToStoredItemId, f.PutB.FromStoredItemId),
                     (f.PickA.ToStoredItemId, f.PickA.FromStoredItemId),
                     (f.PickB.ToStoredItemId, f.PickB.FromStoredItemId),
                 })
            Assert.Equal(1L, h.Scalar<long>(
                @"SELECT count(*) FROM prov.lineage
                   WHERE child_stored_item_id=@c AND parent_stored_item_id=@p
                     AND source_id IS NULL AND relation='moved'",
                ("c", child), ("p", parent)));

        // Three hops from the staged row back to the island: received, moved,
        // moved. The walk reaches the source and names one island.
        var origins = Prov.Origins(h.Cx, h.Tx, f.PickA.ToStoredItemId);
        Assert.Single(origins);
        Assert.Equal(IslandA, origins[0].OriginIsland);
        Assert.Equal(3, origins[0].Depth);
    }

    // ------------------------------------------- THE DELIVERABLE ------

    /// <summary>
    /// THE TEST THE WHOLE EXERCISE IS FOR.
    ///
    /// Material from two different named islands is received, put away,
    /// picked and kitted into one finished good. The components are then at
    /// zero. prov.v_origin must still name BOTH islands for the finished good.
    ///
    /// The assertion on the components being at zero is not decoration. If
    /// they still held stock, the test would pass for an implementation that
    /// looked the answer up through the live balance, which is exactly the
    /// implementation that fails in production the first time something is
    /// actually consumed.
    /// </summary>
    [Fact]
    public void Kit_OriginsSurviveConsumption_BothIslandsStillNamed()
    {
        using var h = new TxHarness();
        var f = new KitFlow(h);
        f.UpToStaging();
        var kit = f.DoKit();

        // The components are gone.
        Assert.Equal(0m, h.Scalar<decimal>(
            "SELECT actual_qty FROM inv.stored_item WHERE stored_item_id=@i",
            ("i", f.PickA.ToStoredItemId)));
        Assert.Equal(0m, h.Scalar<decimal>(
            "SELECT actual_qty FROM inv.stored_item WHERE stored_item_id=@i",
            ("i", f.PickB.ToStoredItemId)));
        Assert.Equal(1m, h.Scalar<decimal>(
            "SELECT actual_qty FROM inv.stored_item WHERE stored_item_id=@i",
            ("i", kit.ProducedStoredItemId)));

        // The ledger recorded three honest quantity changes and nothing that
        // relates the tank to these particular units.
        Assert.Equal(2L, h.Scalar<long>(
            "SELECT count(*) FROM inv.movement WHERE tran_type='kit_consume' AND wq_id=@w",
            ("w", kit.WorkQueueId)));
        Assert.Equal(1L, h.Scalar<long>(
            "SELECT count(*) FROM inv.movement WHERE tran_type='kit_produce' AND wq_id=@w",
            ("w", kit.WorkQueueId)));

        // AND THE ANSWER SURVIVES.
        var origins = Prov.Origins(h.Cx, h.Tx, kit.ProducedStoredItemId);
        var islands = origins.Select(o => o.OriginIsland).ToHashSet(StringComparer.Ordinal);

        Assert.Equal(2, origins.Count);
        Assert.Contains(IslandA, islands);
        Assert.Contains(IslandB, islands);

        // Both arrived through the same exemption, four hops back:
        // received -> moved -> moved -> kit_consumed.
        Assert.All(origins, o => Assert.Equal(EntryEvent.NonFerryIsland, o.EntryEvent));
        Assert.All(origins, o => Assert.Equal(4, o.Depth));

        // And the source item numbers and lots are the ones that went in, so
        // the answer is specific enough to be actionable in a recall rather
        // than merely true.
        Assert.Equal(
            new[] { "RAW-ALLOY", "RAW-COMP" },
            origins.Select(o => o.SourceItemNumber).OrderBy(s => s, StringComparer.Ordinal).ToArray());
        Assert.Equal(
            new[] { f.LotA, f.LotB }.OrderBy(s => s, StringComparer.Ordinal).ToArray(),
            origins.Select(o => o.SourceLotCode!).OrderBy(s => s, StringComparer.Ordinal).ToArray());

        Assert.Equal(0L, Prov.Prov01Violations(h.Cx, h.Tx));
        Assert.Equal(0L, Prov.Prov02Violations(h.Cx, h.Tx));
        Assert.Equal(0L, h.LedgerMismatches());
    }

    /// <summary>
    /// Kit claims no entry event: it writes no prov.source row at all.
    ///
    /// This is what settles, in the data, the question ExemptionTests records
    /// about kitting being exempt from CONS-01 under an event named for an
    /// island nothing is modeled at. Conservation of unit COUNT does not hold
    /// across a kit, but nothing enters the modeled universe, so no trust
    /// boundary is crossed and no exemption is claimed by the row.
    /// </summary>
    [Fact]
    public void Kit_ClaimsNoEntryEvent_BecauseNothingEntersTheUniverse()
    {
        using var h = new TxHarness();
        var f = new KitFlow(h);
        f.UpToStaging();
        var sourcesBefore = h.Scalar<long>("SELECT count(*) FROM prov.source");

        var kit = f.DoKit();

        Assert.Equal(sourcesBefore, h.Scalar<long>("SELECT count(*) FROM prov.source"));
        Assert.Equal(2L, h.Scalar<long>(
            @"SELECT count(*) FROM prov.lineage
               WHERE child_stored_item_id=@c AND relation='kit_consumed'
                 AND source_id IS NULL AND parent_stored_item_id IS NOT NULL",
            ("c", kit.ProducedStoredItemId)));
    }

    // ----------------------------------------------- the contract -----

    /// <summary>
    /// Kit obeys the same three-step contract as every other
    /// quantity-changing operation: all ledger rows, then the seam exactly
    /// once, then all on-hand updates.
    ///
    /// ONE crossing for the whole kit, not one per component. A kit is one
    /// transition; an interruption partway through the components would be an
    /// interruption inside step (3), which is the same class of partial state
    /// the seam already models.
    /// </summary>
    [Fact]
    public void Kit_CrossesTheSeamExactlyOnce_AndAReplayCrossesNone()
    {
        using var h = new TxHarness();
        var f = new KitFlow(h);
        f.UpToStaging();

        var at0 = Seam.Crossings;
        f.DoKit();
        Assert.Equal(1, Seam.Crossings - at0);

        // A replay returns the recorded result before reaching any write.
        var at1 = Seam.Crossings;
        f.DoKit();
        Assert.Equal(0, Seam.Crossings - at1);

        Assert.Null(Seam.Hook);
    }

    /// <summary>
    /// IDEM-02 for Kit: the same key twice produces exactly one set of
    /// effects, counted across every operational table including the three
    /// provenance and cost tables added with it.
    /// </summary>
    [Fact]
    public void Kit_Replay_HasNoSecondEffect_IDEM02()
    {
        using var h = new TxHarness();
        var f = new KitFlow(h);
        f.UpToStaging();
        var first = f.DoKit();

        var census = h.Census();
        var second = f.DoKit();
        var after = h.Census();

        Assert.Equal(census, after);
        Assert.Equal(first.ProducedStoredItemId, second.ProducedStoredItemId);
        Assert.Equal(first.WorkQueueId, second.WorkQueueId);
        Assert.Equal(first.LineageIds, second.LineageIds);
        Assert.Equal(1, h.Scalar<int>(
            "SELECT replay_count FROM ops.idempotency WHERE idem_key=@k",
            ("k", f.KeyKit.ToString())));
        Assert.Equal("kit", h.Scalar<string>(
            "SELECT operation FROM ops.idempotency WHERE idem_key=@k",
            ("k", f.KeyKit.ToString())));
    }

    /// <summary>
    /// LEDG-01 for Kit, as far as a query inside one transaction can take it:
    /// every row's movement deltas sum to its quantity, and the two sides of
    /// the kit do NOT balance - which is the exemption, visible in the data.
    /// </summary>
    [Fact]
    public void Kit_LedgerReconciles_AndDeliberatelyDoesNotConserve()
    {
        using var h = new TxHarness();
        var f = new KitFlow(h);
        var ledgerBefore = h.Scalar<decimal>(
            "SELECT COALESCE(sum(qty_delta),0) FROM inv.movement WHERE site_id=@s",
            ("s", TxHarness.Site));
        f.UpToStaging();
        var kit = f.DoKit();

        Assert.Equal(0L, h.LedgerMismatches());

        // 1200 KG + 800 M in, 1 EA out. The ledger sum over the whole flow is
        // 1 unit, not zero, and no arithmetic over mixed units could make it
        // zero. CONS-01's second exemption says the BOM relationship conserves
        // instead; CONS-05 is named there as the check and does not exist yet.
        var ledgerAfter = h.Scalar<decimal>(
            "SELECT COALESCE(sum(qty_delta),0) FROM inv.movement WHERE site_id=@s",
            ("s", TxHarness.Site));
        Assert.Equal(1m, ledgerAfter - ledgerBefore);

        Assert.Equal(1m, h.Scalar<decimal>(
            "SELECT COALESCE(sum(qty_delta),0) FROM inv.movement WHERE stored_item_id=@i",
            ("i", kit.ProducedStoredItemId)));
    }

    // --------------------------------------------- POSITIVE CONTROLS --

    /// <summary>
    /// POSITIVE CONTROL FOR PROV-01. The oracle must return a witness for an
    /// on-hand row with no ancestor.
    ///
    /// Produced by inserting a stored_item row directly, which is what a
    /// repair script, a bulk load or an operation that forgot its provenance
    /// write would leave. No constraint prevents it - that is why PROV-01 is
    /// enforced_by procedure_only - so if this assertion ever fails, every
    /// "PROV-01 holds" result in this suite is measuring nothing.
    /// </summary>
    [Fact]
    public void Control_Prov01_DetectsAnOnHandRowWithNoSource()
    {
        using var h = new TxHarness();
        var f = new KitFlow(h);
        f.UpToStaging();
        f.DoKit();

        Assert.Equal(0L, Prov.Prov01Violations(h.Cx, h.Tx));

        h.Exec(
            @"INSERT INTO inv.stored_item
                  (site_id, slot_id, client_code, item_number, hu_id, lot_code,
                   fifo_date, actual_qty, uom)
              VALUES (@site, 'STG-01-09', @client, 'CONSUM-GAS', NULL, 'NO-PROVENANCE',
                      DATE '2026-12-23', 5, 'EA')",
            ("site", TxHarness.Site), ("client", TxHarness.Client));

        Assert.Equal(1L, Prov.Prov01Violations(h.Cx, h.Tx));

        // A ZERO-QUANTITY orphan is a violation too. This is the half a
        // quantity filter would have hidden, and it is the half that matters:
        // a consumed component sits at zero and its origin must still be
        // answerable.
        h.Exec(
            @"INSERT INTO inv.stored_item
                  (site_id, slot_id, client_code, item_number, hu_id, lot_code,
                   fifo_date, actual_qty, uom)
              VALUES (@site, 'STG-01-10', @client, 'CONSUM-GAS', NULL, 'NO-PROVENANCE-ZERO',
                      DATE '2026-12-23', 0, 'EA')",
            ("site", TxHarness.Site), ("client", TxHarness.Client));

        Assert.Equal(2L, Prov.Prov01Violations(h.Cx, h.Tx));
    }

    /// <summary>
    /// POSITIVE CONTROL FOR PROV-02, and a termination test.
    ///
    /// A -> B -> A satisfies every constraint in db/004: no_self_descent
    /// blocks only A -> A, and exactly_one_ancestor is happy with two edges
    /// that each name a parent. The oracle must report it, and - just as
    /// important - must TERMINATE while doing so. If the visited set or the
    /// depth ceiling were missing, this test would hang rather than fail,
    /// which is why it is written as a test at all: a hang in CI is a signal,
    /// a silently vacuous recursive query is not.
    ///
    /// The cycle is built by hand because no operation can produce one: every
    /// operation attaches a NEW child to an EXISTING parent, and a row cannot
    /// be created after its own descendant. PROV-02 is therefore a check on
    /// future operations and on repair scripts, which is exactly the kind of
    /// invariant that has to exist before it is needed.
    /// </summary>
    [Fact]
    public void Control_Prov02_DetectsACycle_AndTheOracleTerminates()
    {
        using var h = new TxHarness();
        var f = new KitFlow(h);
        f.UpToStaging();

        Assert.Equal(0L, Prov.Prov02Violations(h.Cx, h.Tx));

        var a = f.PickA.ToStoredItemId;
        var b = f.PickB.ToStoredItemId;

        // A descends from B, and B descends from A.
        h.Exec(
            @"INSERT INTO prov.lineage
                  (site_id, child_stored_item_id, parent_stored_item_id, relation, qty_contributed)
              VALUES (@site, @a, @b, 'split', 1), (@site, @b, @a, 'split', 1)",
            ("site", TxHarness.Site), ("a", a), ("b", b));

        var violations = Prov.Prov02Violations(h.Cx, h.Tx);
        Assert.True(violations > 0,
            "PROV-02 returned no witness for an A -> B -> A cycle, so every zero this " +
            "oracle has ever reported is uninformative");

        // The self-edge the schema DOES catch, for contrast: the control
        // above would be uninteresting if the constraint had caught the cycle
        // too, because then PROV-02 would be redundant rather than necessary.
        h.Savepoint("self_edge");
        var ex = Assert.Throws<Npgsql.PostgresException>(() => h.Exec(
            @"INSERT INTO prov.lineage
                  (site_id, child_stored_item_id, parent_stored_item_id, relation, qty_contributed)
              VALUES (@site, @a, @a, 'split', 1)",
            ("site", TxHarness.Site), ("a", a)));
        Assert.Equal("23514", ex.SqlState);
        Assert.Equal("no_self_descent", ex.ConstraintName);
        h.RollbackTo("self_edge");
    }

    // ------------------------------------------- the files, as data --

    /// <summary>
    /// Rule 3: "Invariants are declarative data in invariants/invariants.json,
    /// executable in db/tests/invariants.sql. Application code must contain no
    /// check that is not in those files."
    ///
    /// Prov.Prov01Violations and Prov.Prov02Violations are checks that run in
    /// application code, so this test asserts they are declared in both files,
    /// with the scope recorded and justified. Without it the two oracles would
    /// be exactly the kind of check the rule exists to forbid.
    /// </summary>
    [Fact]
    public void ProvInvariants_AreDeclaredInBothInvariantFiles_WithJustifiedScope()
    {
        var jsonPath = Path.Combine(TxHarness.RepoRoot, "invariants", "invariants.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));

        foreach (var id in new[] { "PROV-01", "PROV-02" })
        {
            var inv = doc.RootElement.GetProperty("invariants").EnumerateArray()
                .FirstOrDefault(i => i.GetProperty("id").GetString() == id);
            Assert.True(inv.ValueKind == JsonValueKind.Object,
                $"{id} is not declared in invariants/invariants.json");

            // Snapshot, because one query at one point in time produces a
            // witness. The reasoning is in the file; the test asserts the file
            // actually carries it rather than leaving the field bare.
            Assert.Equal("snapshot", inv.GetProperty("scope").GetString());
            Assert.Equal("procedure_only", inv.GetProperty("enforced_by").GetString());
            Assert.True(inv.GetProperty("scope_justification").GetArrayLength() > 5,
                $"{id} has no written justification for its scope");
        }

        // And the executable form, @id-tagged so check_invariants.py can run
        // it individually.
        var sql = File.ReadAllText(
            Path.Combine(TxHarness.RepoRoot, "db", "tests", "invariants.sql"));
        Assert.Contains("-- @id: PROV-01", sql);
        Assert.Contains("-- @id: PROV-02", sql);
        Assert.Contains("-- @scope: snapshot", sql);
    }
}
