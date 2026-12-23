using System.Globalization;
using Npgsql;

using Archipelago.Sim;

// Unambiguous name for the operation classes. Scenario has a method per
// operation (Receive(), Putaway(), ...) with the same name as the static
// class it calls, so the call sites below qualify the type.
using SimOps = Archipelago.Sim;

namespace Archipelago.Tests;

// =========================================================================
// THE RULE THIS WHOLE PROJECT IS BUILT AROUND: every test opens a
// transaction, runs operations against the REAL schema, asserts, and ROLLS
// BACK. No test leaves a row behind, so the suite is repeatable without a
// teardown step, without a truncate, and without a separate test database
// that would then be a different database from the one that is wrong.
//
// There are no mocks and no in-memory fake. The invariants under test are
// properties of PostgreSQL constraints, of PostgreSQL's NULLS NOT DISTINCT
// semantics, and of a LATERAL join - a fake would have to reimplement the
// three things most likely to be the bug.
//
// WHY PARALLELISATION IS OFF, and it is not a performance concession:
// four of the five snapshot probes ALTER TABLE ... DROP CONSTRAINT inside
// their transaction. That takes an ACCESS EXCLUSIVE lock on inv.stored_item
// or loc.slot and holds it until rollback. Any other test transaction
// touching those tables would block behind it, and xUnit's default is to run
// test collections in parallel. The failure mode would be an intermittent
// timeout that looks like a flaky test and is actually correct locking.
// =========================================================================

/// <summary>
/// One connection, one transaction, rolled back on dispose.
///
/// The transaction is handed to the operations as <c>joinTx</c>, which
/// <see cref="Tx.Run"/> joins rather than opening its own - that parameter
/// exists precisely so the test suite can wrap a whole flow in one
/// transaction it controls.
/// </summary>
public sealed class TxHarness : IDisposable
{
    public NpgsqlConnection Cx { get; }
    public NpgsqlTransaction Tx { get; }
    private bool _done;

    public const string Site = "FID-01";
    public const string Client = "ORBL";
    /// <summary>
    /// CONSUM-GAS is <c>is_lot_tracked = false</c> in ref.item, so the natural
    /// grain for it has hu_id and lot_code both NULL. That is the case the
    /// GRAIN-01 porting bug silently un-enforced, so it is the case the happy
    /// path should exercise too, not only the probes.
    /// </summary>
    public const string Item = "CONSUM-GAS";
    public const string Uom = "EA";
    public const string Actor = "tests/stepD";

    public TxHarness()
    {
        // Db.Open() reads ARCHIPELAGO_DSN. If it is unset every test in this
        // project fails with Db.Open's own message, which names the variable
        // and the file the local value lives in. That is the right failure:
        // a test suite that silently skips when the database is missing
        // reports success for a run that proved nothing.
        Cx = Db.Open();
        Tx = Cx.BeginTransaction();
    }

    /// <summary>
    /// Rolls back early, for the probes that then need to verify from a
    /// SEPARATE connection that a constraint they dropped is back. Safe to
    /// call twice; <see cref="Dispose"/> calls it.
    /// </summary>
    public void Rollback()
    {
        if (_done) return;
        _done = true;
        Tx.Rollback();
    }

    public void Dispose()
    {
        Rollback();
        Tx.Dispose();
        Cx.Dispose();
    }

    // ------------------------------------------------------------ sql

    public T Scalar<T>(string sql, params (string Name, object Value)[] ps)
        => Scalar<T>(Cx, Tx, sql, ps);

    public static T Scalar<T>(NpgsqlConnection cx, NpgsqlTransaction? tx, string sql,
                              params (string Name, object Value)[] ps)
    {
        using var cmd = new NpgsqlCommand(sql, cx, tx);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        var o = cmd.ExecuteScalar();
        return o is null or DBNull
            ? default!
            : (T)Convert.ChangeType(o, typeof(T), CultureInfo.InvariantCulture)!;
    }

    /// <summary>
    /// A single text column as an array, for asserting a SET of values rather
    /// than a count. A count of 5 categories is satisfied by five wrong ones.
    /// </summary>
    public string[] Strings(string sql, params (string Name, object Value)[] ps)
    {
        using var cmd = new NpgsqlCommand(sql, Cx, Tx);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        using var r = cmd.ExecuteReader();
        var rows = new List<string>();
        while (r.Read()) rows.Add(r.GetString(0));
        return [.. rows];
    }

    public int Exec(string sql, params (string Name, object Value)[] ps)
    {
        using var cmd = new NpgsqlCommand(sql, Cx, Tx);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        return cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// A named savepoint, so a test can deliberately provoke a constraint
    /// violation and keep using the transaction afterwards. Without this the
    /// first expected error aborts the transaction and every later statement
    /// returns 25P02 instead of the thing under test.
    /// </summary>
    public void Savepoint(string name) => Exec($"SAVEPOINT {name}");

    public void RollbackTo(string name) => Exec($"ROLLBACK TO SAVEPOINT {name}");

    // ------------------------------------------------- effect counting

    /// <summary>
    /// Counts every operational table plus total on-hand quantity. Two
    /// censuses taken either side of a replay must be identical: that is what
    /// "exactly one set of effects" means in practice, and counting only the
    /// table the operation obviously writes would miss a second effect
    /// landing somewhere else.
    ///
    /// ops.idempotency row count is included; its replay_count column is
    /// deliberately NOT, because bumping it is the one write a replay is
    /// allowed to perform (Idem.Lookup documents why). The replay counter is
    /// asserted separately, by value.
    /// </summary>
    public IReadOnlyDictionary<string, decimal> Census()
    {
        string[] tables =
        [
            "inv.stored_item", "inv.movement", "inv.hu",
            "rcv.inbound_order", "rcv.inbound_line", "rcv.receipt", "rcv.receipt_line",
            "shp.outbound_order", "shp.outbound_line", "shp.allocation",
            "shp.pick", "shp.shipment", "shp.shipment_line",
            "wrk.work_q", "ops.idempotency",
            // ADDED 2026-12-23. A replay that wrote a second prov.source row,
            // a second lineage edge or a second charge line would be a second
            // effect in a table this census could not see, and every IDEM-02
            // test would have gone on passing. A census is only as strong as
            // its table list, which is an argument for extending it with every
            // table an operation learns to write.
            "prov.source", "prov.lineage", "cost.accessorial",
        ];

        var census = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var t in tables)
            census[t] = Scalar<decimal>($"SELECT count(*) FROM {t}");

        // Not a row count, and that is the point. A second effect that
        // replaced a row rather than adding one would leave every count equal
        // and the quantity wrong.
        census["sum(actual_qty)"] = Scalar<decimal>(
            "SELECT COALESCE(sum(actual_qty), 0) FROM inv.stored_item");
        census["sum(qty_delta)"] = Scalar<decimal>(
            "SELECT COALESCE(sum(qty_delta), 0) FROM inv.movement");
        // Same argument for money: a second charge line that replaced rather
        // than added would leave the count equal and the total wrong.
        census["sum(amount)"] = Scalar<decimal>(
            "SELECT COALESCE(sum(amount), 0) FROM cost.accessorial");
        return census;
    }

    /// <summary>
    /// LEDG-01, as far as a query inside one transaction can take it.
    /// Returns the number of on-hand rows whose movement deltas do not sum to
    /// their quantity. Zero is the only acceptable answer.
    ///
    /// LEFT JOIN, not the inner join the smoke run in Program.cs uses. An
    /// inner join cannot see an on-hand row with NO movement rows at all,
    /// which is exactly the shape an interruption at the seam would leave if
    /// the seam were on the other side of the ledger write. Dropping rows
    /// from the population you are reconciling is how a reconciliation
    /// reports clean.
    /// </summary>
    public long LedgerMismatches() => Scalar<long>(
        @"SELECT count(*) FROM (
            SELECT si.stored_item_id
              FROM inv.stored_item si
              LEFT JOIN inv.movement m ON m.stored_item_id = si.stored_item_id
             GROUP BY si.stored_item_id, si.actual_qty
            HAVING COALESCE(sum(m.qty_delta), 0) <> si.actual_qty) q");

    // -------------------------------------------- constraint discovery

    /// <summary>
    /// Finds a constraint by what its definition SAYS rather than by its
    /// auto-generated name. The GRAIN-01 unique constraint is unnamed in
    /// db/001_schema.sql, so PostgreSQL called it
    /// stored_item_site_id_slot_id_client_code_item_number_hu_id_l_key -
    /// truncated at 63 characters. Hard-coding that string would make these
    /// tests break if a column were ever added to the grain, which is a
    /// change the tests should survive, while NOT breaking if the clause that
    /// matters were removed, which is the change they exist to catch.
    /// </summary>
    public string ConstraintMatching(string table, string definitionContains)
    {
        var name = Scalar<string>(
            @"SELECT c.conname
                FROM pg_constraint c
               WHERE c.conrelid = @t::regclass
                 AND pg_get_constraintdef(c.oid) LIKE '%' || @needle || '%'",
            ("t", table), ("needle", definitionContains));
        Assert.False(string.IsNullOrEmpty(name),
            $"no constraint on {table} whose definition contains '{definitionContains}'");
        return name;
    }

    public static bool ConstraintExists(NpgsqlConnection cx, NpgsqlTransaction? tx,
                                       string table, string name)
        => Scalar<long>(cx, tx,
               @"SELECT count(*) FROM pg_constraint
                  WHERE conrelid = @t::regclass AND conname = @n",
               ("t", table), ("n", name)) == 1;

    // --------------------------------------------------- repo location

    private static string? _repoRoot;

    /// <summary>
    /// The repository root, found by walking up from the test binary until a
    /// directory holds both invariants/invariants.json and db/001_schema.sql.
    /// A relative path from bin/Debug/net10.0 would be correct exactly until
    /// someone changed the output path.
    /// </summary>
    public static string RepoRoot
    {
        get
        {
            if (_repoRoot is not null) return _repoRoot;
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "invariants", "invariants.json")) &&
                    File.Exists(Path.Combine(dir.FullName, "db", "001_schema.sql")))
                    return _repoRoot = dir.FullName;
                dir = dir.Parent;
            }
            throw new InvalidOperationException(
                "repository root not found above " + AppContext.BaseDirectory);
        }
    }
}

/// <summary>
/// One run of the Phase 1 flow, with the idempotency keys held so a stage can
/// be replayed with the SAME key.
///
/// Each method calls the operation once per invocation. Calling a method
/// twice IS the replay under test: same key, same request, and the second
/// call must return the first result and write nothing.
///
/// Order numbers carry a unique suffix. Every test rolls back, so a fixed
/// number would collide with nothing - but a suffix means a failing test can
/// be reproduced by hand with --commit without colliding with the row the
/// previous attempt left.
/// </summary>
public sealed class Scenario
{
    private readonly TxHarness _h;
    private readonly DateOnly _today = DateOnly.FromDateTime(DateTime.UtcNow);

    public string InboundOrder { get; }
    public string OutboundOrder { get; }

    public Guid KeyCreateInboundOrder { get; } = Guid.NewGuid();
    public Guid KeyReceive { get; } = Guid.NewGuid();
    public Guid KeyPutaway { get; } = Guid.NewGuid();
    public Guid KeyPick { get; } = Guid.NewGuid();
    public Guid KeyShip { get; } = Guid.NewGuid();
    public Guid KeyIssueBol { get; } = Guid.NewGuid();

    public const string DockSlot = "DOCK-01";
    public const string StagingSlot = "STG-01-01";
    public const decimal Qty = 40m;

    public string RackSlot { get; }

    public ReceiveResult? Received { get; private set; }
    public PutawayResult? PutAway { get; private set; }
    public PickResult? Picked { get; private set; }
    public ShipResult? Shipped { get; private set; }

    public Scenario(TxHarness h)
    {
        _h = h;
        var suffix = Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        InboundOrder = $"T-IN-{suffix}";
        OutboundOrder = $"T-OUT-{suffix}";

        // Floor 2 on purpose: 67% of positions are above the ground floor and
        // the inter-floor finding depends on that being the ordinary path,
        // so the ordinary test path should take a lift too.
        RackSlot = _h.Scalar<string>(
            "SELECT slot_id FROM loc.slot WHERE site_id=@s AND floor=2 ORDER BY slot_id LIMIT 1",
            ("s", TxHarness.Site));
    }

    public CreateInboundOrderResult CreateOrder() =>
        CreateInboundOrder.Execute(_h.Cx, KeyCreateInboundOrder,
            new CreateInboundOrderRequest(
                TxHarness.Site, InboundOrder, TxHarness.Client, "raw_material",
                TxHarness.Actor, [new OrderLine(TxHarness.Item, Qty, TxHarness.Uom)],
                OriginSite: null, ExpectedDate: _today),
            _h.Tx);

    public ReceiveResult Receive()
    {
        var r = SimOps.Receive.Execute(_h.Cx, KeyReceive, new ReceiveRequest(
            TxHarness.Site, TxHarness.Client, DockSlot, TxHarness.Actor,
            [new ReceiveLine(TxHarness.Item, Qty, TxHarness.Uom, _today,
                             LotCode: null, HuId: null, OrderLine: 1)],
            OrderNumber: InboundOrder), _h.Tx);
        Received = r;
        return r;
    }

    public PutawayResult Putaway()
    {
        var r = SimOps.Putaway.Execute(_h.Cx, KeyPutaway, new PutawayRequest(
            TxHarness.Site, Received!.StoredItemIds[0], RackSlot, Qty, TxHarness.Actor),
            _h.Tx);
        PutAway = r;
        return r;
    }

    public PickResult Pick()
    {
        Support.EnsureOutboundOrder(_h.Cx, _h.Tx, TxHarness.Site, OutboundOrder,
            TxHarness.Client, TxHarness.Item, Qty, TxHarness.Uom);
        var r = SimOps.Pick.Execute(_h.Cx, KeyPick, new PickRequest(
            TxHarness.Site, PutAway!.ToStoredItemId, StagingSlot, Qty,
            OutboundOrder, 1, TxHarness.Actor), _h.Tx);
        Picked = r;
        return r;
    }

    public ShipResult Ship()
    {
        var r = SimOps.Ship.Execute(_h.Cx, KeyShip, new ShipRequest(
            TxHarness.Site, Picked!.ToStoredItemId, Qty, OutboundOrder, 1,
            TxHarness.Actor, Carrier: "Guemes charter"), _h.Tx);
        Shipped = r;
        return r;
    }

    public IssueBolResult IssueBol() =>
        SimOps.IssueBol.Execute(_h.Cx, KeyIssueBol, new IssueBolRequest(
            TxHarness.Site, Shipped!.ShipmentId, $"BOL-{InboundOrder}", TxHarness.Actor),
            _h.Tx);

    /// <summary>Runs every stage once, in flow order.</summary>
    public void RunWholeFlow()
    {
        CreateOrder();
        Receive();
        Putaway();
        Pick();
        Ship();
        IssueBol();
    }

    /// <summary>The replay count the key recorded, for asserting by value.</summary>
    public int ReplayCount(Guid key) => _h.Scalar<int>(
        "SELECT replay_count FROM ops.idempotency WHERE idem_key = @k", ("k", key.ToString()));
}
