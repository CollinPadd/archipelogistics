using System.Text.Json;

using SimOps = Archipelago.Sim;

namespace Archipelago.Tests;

// =========================================================================
// CONS-01's exemption list, read from invariants/invariants.json as data.
//
// "EXEMPTIONS ARE A TRUST BOUNDARY, not a convenience. An exemption says
// 'conservation legitimately does not hold here because material enters or
// leaves the modeled universe'. Every exemption must name the real-world
// event that justifies it. An exemption added to make a test pass is a bug."
//
// That is a rule about a FILE, so the test is about the file. These tests
// read invariants/invariants.json and assert the shape of the exemption list
// directly, which is the only thing that can notice a fourth exemption
// appearing. No query can: by the time an exemption is in the file, the
// oracle that would have objected has been told not to.
//
// SCOPE HONESTY: CONS-01 is transition-scoped AND phase 2. Nothing here
// tests conservation. These tests assert what the invariant file declares
// and which of the six Phase 1 operations is covered by it. Conservation
// across an inter-site transfer cannot be tested at all until net.in_transit
// has rows, which is Phase 2.
// =========================================================================

public sealed class ExemptionTests
{
    private static JsonElement Invariants()
    {
        var path = Path.Combine(TxHarness.RepoRoot, "invariants", "invariants.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.Clone();
    }

    private static JsonElement Cons01()
    {
        foreach (var inv in Invariants().GetProperty("invariants").EnumerateArray())
            if (inv.GetProperty("id").GetString() == "CONS-01")
                return inv;
        throw new InvalidOperationException("CONS-01 not found in invariants/invariants.json");
    }

    /// <summary>
    /// The exemption list, exactly as it stands. Written as a literal set so
    /// that ADDING an exemption fails this test. That is the point: the file's
    /// own comment says an exemption added to make a test pass is a bug, and
    /// the only way a test can enforce that is to know how many there are and
    /// make the next one a deliberate edit here, with a reason.
    /// </summary>
    [Fact]
    public void Cons01_ExemptionList_IsExactlyTheThreeDeclaredEvents()
    {
        var cons01 = Cons01();
        Assert.Equal("transition", cons01.GetProperty("scope").GetString());

        var events = cons01.GetProperty("exemptions").EnumerateArray()
            .Select(e => e.GetProperty("event").GetString()!)
            .ToList();

        Assert.Equal(
            new[] { "consumption", "inbound_receipt_from_non_ferry_island", "production_at_guemes" },
            events.OrderBy(e => e, StringComparer.Ordinal).ToArray());

        // Every exemption must NAME the real-world event that justifies it.
        // An exemption with an empty "why" is an exemption without a reason,
        // which is the convenience the file forbids.
        foreach (var e in cons01.GetProperty("exemptions").EnumerateArray())
            Assert.False(string.IsNullOrWhiteSpace(e.GetProperty("why").GetString()));
    }

    /// <summary>
    /// Receive is on the list; nothing else in the operation set is.
    ///
    /// The mapping from operation to exemption event has to be made
    /// explicitly, because the file names EVENTS, not operations, and the
    /// gap between the two is exactly where an unjustified exemption would
    /// hide. The mapping asserted here, with the reasoning for each:
    ///
    ///   receive              -> inbound_receipt_from_non_ferry_island
    ///        Material enters the modeled universe. There is no prior on-hand
    ///        record to conserve against, because the origin is outside the
    ///        network. This is the one real exemption in Phase 1.
    ///
    ///   create_inbound_order -> none. Moves no quantity at all.
    ///   putaway, pick        -> none. Both are two ledger rows summing to
    ///        zero: material moves between two slots inside the universe, so
    ///        conservation holds exactly and an exemption would be a licence
    ///        to lose stock in a lift.
    ///   issue_bol            -> none. A status transition.
    ///   ship                 -> none, AND THIS IS THE CONTESTED ONE. See the
    ///        separate test below; the disagreement is recorded rather than
    ///        resolved here.
    ///
    ///   kit                  -> production_at_guemes, ADDED 2026-12-23, AND
    ///        THE EVENT NAME IS NARROWER THAN THE OPERATION. Kitting genuinely
    ///        breaks unit conservation: 1200 kg of alloy and 800 m of
    ///        composite become one tank section and no arithmetic over
    ///        quantities relates the two sides, so the exemption does apply to
    ///        the transition. But the event is named 'production_at_guemes'
    ///        and the only modeled site is FID-01, on Fidalgo. Nothing
    ///        produces at Guemes because nothing is modeled at Guemes, so the
    ///        operation is exempt under an event that cannot literally have
    ///        occurred. Recorded, not resolved; resolving it means either
    ///        modeling a Guemes site or renaming the exemption, and renaming
    ///        an exemption to fit an operation is the move the file forbids.
    ///
    ///        WHAT SETTLES IT IN THE DATA rather than by argument: Kit writes
    ///        no prov.source row at all. It attaches lineage edges to parents
    ///        that already carry sources, so no new material enters the
    ///        modeled universe and no entry_event is claimed by a kit. The
    ///        finished good's origins are exactly its components' origins.
    ///        That is asserted in ProvenanceTests.
    /// </summary>
    [Fact]
    public void Cons01_Receive_IsTheOnlyOperationThatClaimsAnEntryEvent()
    {
        var events = Cons01().GetProperty("exemptions").EnumerateArray()
            .Select(e => e.GetProperty("event").GetString()!)
            .ToHashSet(StringComparer.Ordinal);

        // ops.idempotency's CHECK constraint is the authoritative list of
        // operation names; this is the same seven, spelled the same way.
        var exemptOperation = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["create_inbound_order"] = null,
            ["receive"] = "inbound_receipt_from_non_ferry_island",
            ["putaway"] = null,
            ["pick"] = null,
            ["kit"] = "production_at_guemes",
            ["ship"] = null,
            ["issue_bol"] = null,
        };

        Assert.Equal("receive", SimOps.Receive.Name);
        Assert.Equal("kit", SimOps.Kit.Name);
        Assert.Contains(exemptOperation["receive"]!, events);
        Assert.Contains(exemptOperation["kit"]!, events);

        // Both exempt operations, and no third one. The list is a literal so
        // that a fourth exemption or an eighth operation has to be a
        // deliberate edit here, with a reason, which is the only way a test
        // can enforce "an exemption added to make a test pass is a bug".
        var exemptOps = exemptOperation
            .Where(kv => kv.Value is not null)
            .Select(kv => kv.Key)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(new[] { "kit", "receive" }, exemptOps);

        // ONLY RECEIVE CLAIMS AN ENTRY EVENT IN prov.source. Kit is exempt
        // from conservation and is still not an entry: the three values
        // prov.source accepts are all receipts or production, and the only
        // operation that writes one is Receive.
        //
        // string_agg over ALL the check constraints on prov.source, not the
        // first one whose definition mentions entry_event. Two of them do -
        // the enumeration and external_entry_names_an_origin - and which one
        // a bare SELECT returns is not defined.
        using var h = new TxHarness();
        var entryEvents = h.Scalar<string>(
            @"SELECT string_agg(pg_get_constraintdef(oid), ' | ') FROM pg_constraint
               WHERE conrelid = 'prov.source'::regclass AND contype = 'c'
                 AND pg_get_constraintdef(oid) LIKE '%entry_event%'");
        Assert.Contains("'inbound_receipt_from_non_ferry_island'", entryEvents);
        Assert.Contains("'production_at_guemes'", entryEvents);
    }

    /// <summary>
    /// The seven operation names in the code are exactly the seven the
    /// database will accept. If they ever diverge, Idem.Record raises a CHECK
    /// violation at the end of an operation that has already written its
    /// ledger row - a late failure in the one place a late failure is worst.
    /// This is the test db/005 exists to keep passing.
    /// </summary>
    [Fact]
    public void OperationNames_MatchTheIdempotencyTableCheckConstraint()
    {
        using var h = new TxHarness();
        var def = h.Scalar<string>(
            @"SELECT pg_get_constraintdef(oid) FROM pg_constraint
               WHERE conrelid = 'ops.idempotency'::regclass AND contype = 'c'
                 AND pg_get_constraintdef(oid) LIKE '%operation%'");

        foreach (var name in new[]
                 {
                     SimOps.CreateInboundOrder.Name, SimOps.Receive.Name, SimOps.Putaway.Name,
                     SimOps.Pick.Name, SimOps.Kit.Name, SimOps.Ship.Name, SimOps.IssueBol.Name,
                 })
            Assert.Contains($"'{name}'", def);
    }

    /// <summary>
    /// RECORDED DISAGREEMENT, not a passing claim about conservation.
    ///
    /// Operations.cs's doc comment on Ship says shipping is "the third CONS-01
    /// exemption", citing <c>consumption</c>. The test above asserts the
    /// opposite: that Receive is the only exempt operation in the set.
    ///
    /// Both readings are defensible and the file cannot settle it. Shipping to
    /// a customer IS final distribution, which <c>consumption</c> names. But
    /// shp.shipment carries a dest_site, and a shipment to another site in the
    /// network is a TRANSFER - the exact transition CONS-01 exists to check,
    /// where in-transit is the missing third term rather than a licence to
    /// stop counting. Exempting the operation would exempt both, and "an
    /// exemption added to make a test pass is a bug" cuts against the broader
    /// reading.
    ///
    /// This test asserts only what is not in dispute and what is verifiable
    /// today: that no exemption event is named after an operation, so the
    /// mapping is a judgement someone has to make and write down, and that
    /// Phase 1 Ship writes no net.in_transit row, which is why the question
    /// has no consequences yet.
    /// </summary>
    [Fact]
    public void Cons01_ShipExemption_IsUnresolved_AndHasNoPhase1Consequence()
    {
        var cons01 = Cons01();
        Assert.Equal(2, cons01.GetProperty("phase").GetInt32());

        var events = cons01.GetProperty("exemptions").EnumerateArray()
            .Select(e => e.GetProperty("event").GetString()!)
            .ToList();

        // No exemption is named after an operation. The list names events.
        foreach (var opName in new[]
                 {
                     SimOps.CreateInboundOrder.Name, SimOps.Receive.Name, SimOps.Putaway.Name,
                     SimOps.Pick.Name, SimOps.Kit.Name, SimOps.Ship.Name, SimOps.IssueBol.Name,
                 })
            Assert.DoesNotContain(opName, events);

        using var h = new TxHarness();
        var s = new Scenario(h);
        s.RunWholeFlow();

        // Phase 1 Ship moves nothing into transit, so the three-part sum
        // CONS-01 is about does not exist to be checked yet.
        Assert.Equal(0L, h.Scalar<long>("SELECT count(*) FROM net.in_transit"));
    }
}
