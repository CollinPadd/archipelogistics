using Archipelago.Sim;

using SimOps = Archipelago.Sim;

namespace Archipelago.Tests;

// =========================================================================
// ACCESSORIAL CHARGES, and the discipline that is the whole point of them.
//
// cost.accessorial.is_verified mirrors net.leg.is_verified for the reason the
// brief gives: the 14-month payback is to be DERIVED, not asserted, and a
// payback that only works at one input is a finding rather than a result. The
// mechanism only works if an unsourced rate cannot reach a total unlabelled,
// so these tests assert the labelling, not just the arithmetic.
//
// THE UNCOMFORTABLE RESULT THESE TESTS LOCK IN: every rate this project has
// is unverified, so every total it can produce is 100% unverified. That is
// asserted by value below. It is not a bug and it is not a TODO - it is the
// honest state of a cost model with no tariff, no contract and no wage rate,
// and the test exists so that the day somebody sources a rate, the number
// moves visibly rather than quietly.
//
// The POSITIVE CONTROL is the load-bearing test here: a view that reported
// 100% unverified because it was counting wrongly would look identical to one
// reporting it correctly.
// =========================================================================

public sealed class CostingTests
{
    /// <summary>A shipment with a full set of charge inputs.</summary>
    private static ShipCharges Rich => new(
        Pallets: 3,
        Route: ShipCharges.RouteGuemes,
        FerryWaitHours: 1.5m,
        DetentionHours: 2m,
        StagingHoldHours: 4m,
        SailingMissed: true,
        SailingCancelled: false,
        InterFloorMoves: 3,
        KitUnitsProduced: 0m);

    private static ShipResult ShipWith(TxHarness h, Scenario s, ShipCharges charges)
    {
        s.CreateOrder();
        s.Receive();
        s.Putaway();
        s.Pick();
        return SimOps.Ship.Execute(h.Cx, Guid.NewGuid(), new ShipRequest(
            TxHarness.Site, s.Picked!.ToStoredItemId, Scenario.Qty, s.OutboundOrder, 1,
            TxHarness.Actor, Carrier: "Guemes charter", Charges: charges), h.Tx);
    }

    // ------------------------------------------------------ the wiring

    /// <summary>
    /// Ship posts one charge line per declared input, each attached to the
    /// shipment and to nothing else.
    /// </summary>
    [Fact]
    public void Ship_PostsOneLinePerDeclaredInput_AgainstTheShipment()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        var r = ShipWith(h, s, Rich);

        // loadout, Guemes linehaul, ferry wait, detention, staging hold,
        // missed sailing, lift handling. Not the cancellation, which was not
        // declared: a zero input posts no line, so a rollup cannot read as
        // though an unsourced rate had been applied when nothing was charged.
        Assert.Equal(7, r.ChargeLines);
        Assert.Equal(7L, h.Scalar<long>(
            "SELECT count(*) FROM cost.accessorial WHERE shipment_id=@i", ("i", r.ShipmentId)));
        Assert.Equal(0L, h.Scalar<long>(
            @"SELECT count(*) FROM cost.accessorial
               WHERE shipment_id=@i AND charge_code='AC-SAILING-CANCEL'", ("i", r.ShipmentId)));

        // db/004's attaches_to_exactly_one_parent, verified rather than
        // trusted: a charge hanging off two parents is the failure mode that
        // makes a freight-bill audit take a week.
        Assert.Equal(7L, h.Scalar<long>(
            @"SELECT count(*) FROM cost.accessorial
               WHERE shipment_id=@i AND sailing_id IS NULL AND receipt_id IS NULL",
            ("i", r.ShipmentId)));

        // amount is GENERATED, so it cannot drift from its inputs.
        Assert.Equal(0L, h.Scalar<long>(
            @"SELECT count(*) FROM cost.accessorial
               WHERE shipment_id=@i AND amount <> qty * unit_rate", ("i", r.ShipmentId)));

        // The categories the brief asked to be covered are all represented.
        Assert.Equal(
            new[] { "accessorial", "handling", "linehaul", "storage" },
            h.Strings(
                @"SELECT DISTINCT c.category FROM cost.accessorial a
                    JOIN cost.charge_code c ON c.charge_code = a.charge_code
                   WHERE a.shipment_id=@i ORDER BY 1", ("i", r.ShipmentId)));
    }

    /// <summary>
    /// A shipment with no declared route gets no linehaul line, and the
    /// default still posts the one charge that can be stated without
    /// guessing.
    ///
    /// Guessing a route means guessing a fare, and shp.shipment.sailing_id is
    /// a Phase 2 field that nothing populates. An invented linehaul charge
    /// would be the single largest line on most shipments.
    /// </summary>
    [Fact]
    public void Ship_WithNoDeclaredRoute_PostsNoLinehaulLine()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        var r = ShipWith(h, s, ShipCharges.Default);

        Assert.Equal(1, r.ChargeLines);
        Assert.Equal(0L, h.Scalar<long>(
            @"SELECT count(*) FROM cost.accessorial a
                JOIN cost.charge_code c ON c.charge_code = a.charge_code
               WHERE a.shipment_id=@i AND c.category='linehaul'", ("i", r.ShipmentId)));
        Assert.Equal("HD-LOADOUT", h.Scalar<string>(
            "SELECT charge_code FROM cost.accessorial WHERE shipment_id=@i", ("i", r.ShipmentId)));
    }

    /// <summary>
    /// An undeclared route token throws rather than defaulting to a fare.
    /// Silently charging a WSF rate for an unrecognised route is how a cost
    /// model acquires a number nobody chose.
    /// </summary>
    [Fact]
    public void Ship_WithAnUnknownRoute_Throws_RatherThanPickingAFare()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        var ex = Assert.Throws<InvalidOperationException>(() =>
            ShipWith(h, s, new ShipCharges(Route: "hovercraft")));
        Assert.Contains("no default fare", ex.Message);
    }

    // ------------------------------------------------- the discipline

    /// <summary>
    /// EVERY rate Ship posts is unverified and says so in rate_basis.
    ///
    /// Asserted on the rows in the database, not on the rate card, because the
    /// column is what a later query will read. A rate_basis that read "WSF
    /// commercial tariff, trailer class" against a number this session
    /// invented would survive every other test in this suite.
    /// </summary>
    [Fact]
    public void Ship_EveryRateIsUnverified_AndTheBasisSaysItIsAnAssumption()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        var r = ShipWith(h, s, Rich);

        Assert.Equal(0L, h.Scalar<long>(
            "SELECT count(*) FROM cost.accessorial WHERE shipment_id=@i AND is_verified",
            ("i", r.ShipmentId)));

        // Every basis begins with the word, so grepping for it finds all of
        // them - the same affordance params/site-01.json offers with
        // "Grep for ASSUMPTION before quoting any result from this model".
        Assert.Equal(0L, h.Scalar<long>(
            @"SELECT count(*) FROM cost.accessorial
               WHERE shipment_id=@i AND rate_basis NOT LIKE 'ASSUMPTION%'",
            ("i", r.ShipmentId)));

        // And the card itself, so a future edit that marks one verified is a
        // deliberate act with a source attached rather than a drift.
        Assert.True(RateCard.AllUnverified,
            "a rate on the card is marked verified; if that is intentional, the source " +
            "belongs in its Basis string and this assertion belongs updated with it");
    }

    /// <summary>
    /// cost.v_shipment_cost reports the total AND the unverified share, and
    /// today that share is 100%.
    /// </summary>
    [Fact]
    public void ShipmentRollup_ReportsOneHundredPercentUnverified()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        var r = ShipWith(h, s, Rich);

        var rollup = Cost.ShipmentRollup(h.Cx, h.Tx, r.ShipmentId);
        Assert.NotNull(rollup);
        Assert.Equal(7L, rollup!.ChargeLines);
        Assert.True(rollup.TotalAmount > 0m);
        Assert.Equal(rollup.TotalAmount, rollup.UnverifiedAmount);
        Assert.Equal(100.0m, rollup.UnverifiedPct);

        // The total is the sum of the lines, so the view is not quietly
        // filtering any of them out of the denominator.
        Assert.Equal(
            h.Scalar<decimal>("SELECT sum(amount) FROM cost.accessorial WHERE shipment_id=@i",
                ("i", r.ShipmentId)),
            rollup.TotalAmount);
    }

    /// <summary>
    /// POSITIVE CONTROL FOR THE UNVERIFIED SHARE. The view must report less
    /// than 100% when a rate is actually verified.
    ///
    /// Without this, "unverified_pct = 100.0" is equally consistent with a
    /// view that counts correctly and with one that counts every line as
    /// unverified regardless. The verified line here is marked inside a
    /// transaction that rolls back, and its rate_basis says it is a test
    /// fixture - no fabricated source reaches the database even for the
    /// length of one transaction.
    /// </summary>
    [Fact]
    public void Control_UnverifiedShare_FallsWhenARateIsActuallyVerified()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        var r = ShipWith(h, s, Rich);

        Assert.Equal(100.0m, Cost.ShipmentRollup(h.Cx, h.Tx, r.ShipmentId)!.UnverifiedPct);

        // Verify the single largest line: the Guemes crossing.
        var verifiedAmount = h.Scalar<decimal>(
            @"UPDATE cost.accessorial
                 SET is_verified = true,
                     rate_basis = 'TEST FIXTURE, not a source. Marked verified inside a ' ||
                                  'transaction that rolls back, to prove the view can report ' ||
                                  'less than 100%.'
               WHERE shipment_id = @i AND charge_code = 'LH-GUEMES'
           RETURNING amount", ("i", r.ShipmentId));
        Assert.True(verifiedAmount > 0m);

        var after = Cost.ShipmentRollup(h.Cx, h.Tx, r.ShipmentId)!;
        Assert.True(after.UnverifiedPct < 100.0m,
            "marking a line verified did not move unverified_pct, so the view is not " +
            "discriminating and every 100% it has reported is uninformative");
        Assert.Equal(after.TotalAmount - verifiedAmount, after.UnverifiedAmount);

        // And the arithmetic, to one decimal, the way the view rounds it.
        Assert.Equal(
            Math.Round(100m * after.UnverifiedAmount / after.TotalAmount, 1),
            after.UnverifiedPct);
    }

    /// <summary>
    /// IDEM-02 for the charge lines: replaying Ship with the same key charges
    /// nothing a second time.
    ///
    /// Two charges of $420 look exactly like one charge of $840 in any
    /// snapshot, which is the duplicate-receipt problem wearing a freight
    /// bill's clothes. The census includes cost.accessorial and sum(amount)
    /// precisely so this is checkable.
    /// </summary>
    [Fact]
    public void Ship_Replay_ChargesNothingASecondTime_IDEM02()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        s.CreateOrder();
        s.Receive();
        s.Putaway();
        s.Pick();

        var key = Guid.NewGuid();
        var req = new ShipRequest(
            TxHarness.Site, s.Picked!.ToStoredItemId, Scenario.Qty, s.OutboundOrder, 1,
            TxHarness.Actor, Carrier: "Guemes charter", Charges: Rich);

        var first = SimOps.Ship.Execute(h.Cx, key, req, h.Tx);
        var census = h.Census();
        var second = SimOps.Ship.Execute(h.Cx, key, req, h.Tx);
        var after = h.Census();

        Assert.Equal(census, after);
        Assert.Equal(first.ShipmentId, second.ShipmentId);
        Assert.Equal(first.ChargeLines, second.ChargeLines);
        Assert.Equal(7L, h.Scalar<long>(
            "SELECT count(*) FROM cost.accessorial WHERE shipment_id=@i",
            ("i", first.ShipmentId)));
    }

    // ----------------------------------------------------- the registry

    /// <summary>
    /// The rate card covers exactly the charge codes db/005 seeded.
    ///
    /// A code in the database with no rate is a line RateCard.For refuses to
    /// post, which is the correct failure but a late one. A rate for a code
    /// that does not exist is a foreign-key violation waiting for the first
    /// caller. Both are the same drift and both are caught here.
    /// </summary>
    [Fact]
    public void RateCard_CoversExactlyTheSeededChargeCodes()
    {
        using var h = new TxHarness();
        var inDb = h.Strings("SELECT charge_code FROM cost.charge_code ORDER BY 1");
        var onCard = RateCard.KnownCodes.OrderBy(c => c, StringComparer.Ordinal).ToArray();
        Assert.Equal(inDb, onCard);

        // Every category the task named is present in the registry, and the
        // basis of each code is a real dimension rather than free text - that
        // is what makes amount = qty * unit_rate dimensionally honest instead
        // of a number times another number.
        Assert.Equal(
            new[] { "accessorial", "handling", "linehaul", "production", "storage" },
            h.Strings("SELECT DISTINCT category FROM cost.charge_code ORDER BY 1"));
        Assert.Equal(0L, h.Scalar<long>(
            @"SELECT count(*) FROM cost.charge_code
               WHERE basis NOT IN ('per_sailing','per_pallet','per_hour','per_unit','flat')"));

        // The geography is in the registry, not in a comment: the Guemes
        // crossing is a separate code from the WSF routes because it is a
        // Skagit County ferry and the WSF tariff will never apply to it, and
        // the charter code exists because the non-ferry islands have no
        // scheduled service at all.
        foreach (var code in new[] { "LH-GUEMES", "LH-WSF-TRAILER", "LH-WSF-INTER", "LH-CHARTER" })
            Assert.Equal(1L, h.Scalar<long>(
                "SELECT count(*) FROM cost.charge_code WHERE charge_code=@c", ("c", code)));
    }

    /// <summary>
    /// A charge may not hang off two parents at once. Negative probe for
    /// db/004's attaches_to_exactly_one_parent, because an invariant enforced
    /// by a constraint is only enforced if the constraint is the one you think
    /// it is.
    /// </summary>
    [Fact]
    public void Charge_CannotAttachToTwoParentsAtOnce()
    {
        using var h = new TxHarness();
        var s = new Scenario(h);
        var r = ShipWith(h, s, ShipCharges.Default);

        var receiptId = h.Scalar<long>(
            "SELECT receipt_id FROM rcv.receipt ORDER BY receipt_id DESC LIMIT 1");

        h.Savepoint("two_parents");
        var ex = Assert.Throws<Npgsql.PostgresException>(() => h.Exec(
            @"INSERT INTO cost.accessorial
                  (site_id, shipment_id, receipt_id, charge_code, qty, unit_rate, rate_basis)
              VALUES (@site, @ship, @receipt, 'HD-RECEIVE', 1, 11.00,
                      'ASSUMPTION. Probe row; must not be accepted.')",
            ("site", TxHarness.Site), ("ship", r.ShipmentId), ("receipt", receiptId)));
        Assert.Equal("23514", ex.SqlState);
        Assert.Equal("attaches_to_exactly_one_parent", ex.ConstraintName);
        h.RollbackTo("two_parents");

        // Still only the one legitimate line.
        Assert.Equal(1L, h.Scalar<long>(
            "SELECT count(*) FROM cost.accessorial WHERE shipment_id=@i", ("i", r.ShipmentId)));
    }
}
