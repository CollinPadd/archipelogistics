using Npgsql;

namespace Archipelago.Sim;

// =========================================================================
// ACCESSORIAL CHARGES.
//
// THE RULE THIS FILE IS BUILT AROUND, and it is not a style preference:
//
//   EVERY RATE BELOW IS UNVERIFIED, AND SAYS SO IN THE DATA.
//
// cost.accessorial.is_verified defaults to false and carries a NOT NULL
// rate_basis for the same reason net.leg.is_verified does: the brief says
// the 14-month payback is to be DERIVED, not asserted, and that a payback
// which only works at one input is a finding rather than a result. An
// unsourced number that reaches a total unlabelled is indistinguishable from
// a sourced one, and the total then looks rigorous and is fiction.
//
// No WSF tariff, no Skagit County fare schedule, no carrier contract and no
// labour rate was available to this session. params/site-01.json contains no
// wage, no fuel price and no fare - it describes capacity and demand and
// nothing monetary. So there is nothing here to verify a rate against, and
// the honest consequence is that cost.v_shipment_cost reports 100%
// unverified for every shipment this code produces.
//
// That is a RESULT, not a gap to be filled in with plausible numbers. The
// rate_basis strings below are deliberately written so that nobody reading a
// charge line can mistake it for a quoted fare: each one begins with
// ASSUMPTION and says what would have to be obtained to replace it. Writing
// "WSF commercial tariff, trailer class" against a number this session
// invented would be the single most damaging thing it could do, because it
// would survive every test and every review.
//
// WHAT IS LEGITIMATELY DERIVED, as opposed to assumed: the QUANTITIES. The
// number of pallets loaded out, the hours a trailer waited for a sailing and
// the number of finished goods produced all come from the simulation, which
// is a model whose assumptions are declared in params/site-01.json. The
// dimensional split in cost.charge_code.basis is what keeps the two apart:
// amount = qty * unit_rate, with a modeled qty and an assumed rate.
// =========================================================================

/// <summary>
/// The charge codes seeded by db/005. Constants so a typo is a compile error
/// rather than a foreign-key violation at run time; the authoritative list is
/// the table.
/// </summary>
public static class ChargeCodes
{
    public const string WsfTrailer = "LH-WSF-TRAILER";
    public const string WsfDrop = "LH-WSF-DROP";
    public const string WsfInterisland = "LH-WSF-INTER";
    public const string GuemesFerry = "LH-GUEMES";
    public const string Charter = "LH-CHARTER";
    public const string Drayage = "LH-DRAY";

    public const string FerryWait = "AC-FERRY-WAIT";
    public const string SailingMissed = "AC-SAILING-MISS";
    public const string SailingCancelled = "AC-SAILING-CANCEL";
    public const string ReservationPenalty = "AC-RESERVATION";
    public const string Detention = "AC-DETENTION";
    public const string TidalWindow = "AC-TIDAL-WINDOW";
    public const string Oversize = "AC-OVERSIZE";

    public const string LoadOut = "HD-LOADOUT";
    public const string ReceiveHandling = "HD-RECEIVE";
    public const string LiftHandling = "HD-LIFT";
    public const string BeachTransfer = "HD-BEACH-XFER";

    public const string StoragePalletDay = "ST-PALLET-DAY";
    public const string StagingHold = "ST-STAGING-HOLD";

    public const string KitLabor = "PR-KIT-LABOR";
    public const string KitUnit = "PR-KIT-UNIT";
}

/// <summary>
/// A rate, with its provenance attached. <see cref="IsVerified"/> and
/// <see cref="Basis"/> travel with the number everywhere it goes, which is
/// the only arrangement under which a total can report what fraction of
/// itself is guessed.
/// </summary>
public sealed record Rate(string ChargeCode, decimal UnitRate, bool IsVerified, string Basis);

/// <summary>
/// The default rate card. EVERY ENTRY IS UNVERIFIED.
///
/// The magnitudes are chosen to be the right order of magnitude for
/// commercial trucking and small-ferry work, so that a run produces a total
/// that is arithmetically exercisable. They are not quotes. The point of the
/// card is to make the cost model runnable while making it impossible to
/// quote, which is exactly the state the brief describes the payback as
/// being in until somebody sources the inputs.
/// </summary>
public static class RateCard
{
    private const string Unsourced =
        "ASSUMPTION. No tariff, contract or published fare was consulted; " +
        "this session had no source for it. ";

    private static readonly Dictionary<string, Rate> Default = new(StringComparer.Ordinal)
    {
        // ---- linehaul -------------------------------------------------
        [ChargeCodes.WsfTrailer] = new(ChargeCodes.WsfTrailer, 420.00m, false,
            Unsourced + "Placeholder for one Anacortes-San Juan Islands sailing with a " +
            "commercial trailer and driver. Replace with the WSF commercial vehicle " +
            "tariff for the applicable length class and the current fuel surcharge."),

        [ChargeCodes.WsfDrop] = new(ChargeCodes.WsfDrop, 310.00m, false,
            Unsourced + "Placeholder for an unaccompanied trailer on the same route, " +
            "assumed cheaper than accompanied because no driver crosses. The direction " +
            "of that difference is an assumption too."),

        [ChargeCodes.WsfInterisland] = new(ChargeCodes.WsfInterisland, 165.00m, false,
            Unsourced + "Placeholder for an interisland sailing (Lopez/Shaw/Orcas/San Juan). " +
            "Replace with the WSF interisland fare; note that interisland fares are not " +
            "a simple fraction of the mainland fare."),

        [ChargeCodes.GuemesFerry] = new(ChargeCodes.GuemesFerry, 38.00m, false,
            Unsourced + "Placeholder for one Guemes crossing with a vehicle and driver. " +
            "This is a SKAGIT COUNTY ferry, not WSF, so the WSF tariff does not apply to " +
            "it even once that tariff is obtained. Replace with the county fare schedule."),

        [ChargeCodes.Charter] = new(ChargeCodes.Charter, 1450.00m, false,
            Unsourced + "Placeholder for one chartered landing-craft run to a non-ferry " +
            "island. Charter pricing is per-job and negotiated, so a single number here is " +
            "a stand-in for a distribution, not for a tariff line. Expect this to be the " +
            "term the payback is most sensitive to."),

        [ChargeCodes.Drayage] = new(ChargeCodes.Drayage, 46.00m, false,
            Unsourced + "Placeholder for mainland drayage per pallet between the Anacortes " +
            "terminal and a shipper. Replace with a local cartage quote."),

        // ---- accessorial ----------------------------------------------
        [ChargeCodes.FerryWait] = new(ChargeCodes.FerryWait, 95.00m, false,
            Unsourced + "Placeholder for a tractor and driver standing in the holding lot, " +
            "per hour. Should be derived from a wage rate plus equipment ownership cost; " +
            "params/site-01.json declares neither, so there is nothing to derive it from " +
            "yet. THIS IS THE CHARGE THE FERRY NETWORK ACTUALLY CREATES and the one most " +
            "likely to dominate, so it is also the one most worth sourcing first."),

        [ChargeCodes.SailingMissed] = new(ChargeCodes.SailingMissed, 240.00m, false,
            Unsourced + "Placeholder for a missed sailing held to the next departure. The " +
            "real cost is the wait, which is already charged by AC-FERRY-WAIT, plus a " +
            "re-handling penalty; double-counting the wait here is a live risk and is " +
            "why this is a flat code rather than an hourly one."),

        [ChargeCodes.SailingCancelled] = new(ChargeCodes.SailingCancelled, 575.00m, false,
            Unsourced + "Placeholder for a weather or vessel cancellation requiring the " +
            "load to be reloaded onto a later sailing. The FREQUENCY matters more than the " +
            "rate and is also unsourced: net.leg.is_verified exists because cancellation " +
            "rates are a Phase 2 input nobody has supplied."),

        [ChargeCodes.ReservationPenalty] = new(ChargeCodes.ReservationPenalty, 85.00m, false,
            Unsourced + "Placeholder for a WSF reservation change or no-show penalty. The " +
            "penalty structure is published and this number is not it."),

        [ChargeCodes.Detention] = new(ChargeCodes.Detention, 75.00m, false,
            Unsourced + "Placeholder for detention beyond free time, per hour. Free time " +
            "itself is a contract term and is not modeled at all."),

        [ChargeCodes.TidalWindow] = new(ChargeCodes.TidalWindow, 110.00m, false,
            Unsourced + "Placeholder for standby outside a workable tidal window at a beach " +
            "landing. The tide is deterministic and predictable; the cost of waiting for it " +
            "is not modeled, and neither is the window."),

        [ChargeCodes.Oversize] = new(ChargeCodes.Oversize, 190.00m, false,
            Unsourced + "Placeholder for a load occupying more than one vehicle space on a " +
            "sailing. On a capacity-constrained small vessel the real cost may be the " +
            "displaced load rather than the surcharge."),

        // ---- handling ---------------------------------------------------
        [ChargeCodes.LoadOut] = new(ChargeCodes.LoadOut, 12.50m, false,
            Unsourced + "Placeholder for loading one pallet out of staging. Should be " +
            "derived from labor.loaders_per_shift, labor.productive_fraction and a wage " +
            "rate; the first two are in params/site-01.json and marked ASSUMPTION, the " +
            "wage rate is absent entirely."),

        [ChargeCodes.ReceiveHandling] = new(ChargeCodes.ReceiveHandling, 11.00m, false,
            Unsourced + "Placeholder for receiving and dock-checking one inbound pallet. " +
            "Same derivation gap as HD-LOADOUT."),

        [ChargeCodes.LiftHandling] = new(ChargeCodes.LiftHandling, 4.75m, false,
            Unsourced + "Placeholder for one inter-floor VRC move. The QUANTITY here is " +
            "well founded - Step C measured inter-floor crossings against a 34.04/h " +
            "capacity per lift - but the cost per crossing is not."),

        [ChargeCodes.BeachTransfer] = new(ChargeCodes.BeachTransfer, 31.00m, false,
            Unsourced + "Placeholder for a landing-craft-to-shore transfer at an " +
            "unimproved beach. Assumed several times the cost of a dock loadout because " +
            "there is no dock; the multiple is itself an assumption."),

        // ---- storage -----------------------------------------------------
        [ChargeCodes.StoragePalletDay] = new(ChargeCodes.StoragePalletDay, 1.35m, false,
            Unsourced + "Placeholder for one pallet position for one day. In a payback " +
            "calculation this is the term that scales with dwell time, so the sensitivity " +
            "of the payback to it is a question the model can answer and this number cannot."),

        [ChargeCodes.StagingHold] = new(ChargeCodes.StagingHold, 2.80m, false,
            Unsourced + "Placeholder for a staging lane occupied awaiting a sailing, per " +
            "hour. There are 66 staging positions; whether occupying one has an " +
            "opportunity cost at all depends on whether staging is ever the constraint, " +
            "which Step C did not measure."),

        // ---- production ---------------------------------------------------
        [ChargeCodes.KitLabor] = new(ChargeCodes.KitLabor, 88.00m, false,
            Unsourced + "Placeholder for a kitting station hour. params/site-01.json " +
            "declares kitting.stations = 4 and kits_per_station_hour = 6, both ASSUMPTION, " +
            "and no cost for either."),

        [ChargeCodes.KitUnit] = new(ChargeCodes.KitUnit, 26.00m, false,
            Unsourced + "Placeholder for consumables and scrap per finished good. Should " +
            "come from a bill of materials with a yield; no BOM exists."),
    };

    /// <summary>The default (unverified) rate for a charge code.</summary>
    public static Rate For(string chargeCode) =>
        Default.TryGetValue(chargeCode, out var r)
            ? r
            : throw new InvalidOperationException(
                $"no rate for charge code '{chargeCode}'. Add it to RateCard with an " +
                "honest rate_basis, or do not post the line: a charge line with an " +
                "invented rate and no basis is the failure cost.accessorial.is_verified " +
                "exists to prevent.");

    /// <summary>Every code the card knows, for the test that asserts it covers db/005.</summary>
    public static IReadOnlyCollection<string> KnownCodes => Default.Keys;

    /// <summary>
    /// True when every rate on the card is unverified. Asserted by the test
    /// suite: if a rate is ever marked verified, that must be a deliberate
    /// edit accompanied by the source, not a drift.
    /// </summary>
    public static bool AllUnverified => Default.Values.All(r => !r.IsVerified);
}

/// <summary>
/// The cost inputs for one <see cref="Ship"/> call.
///
/// <para>These are QUANTITIES, which the simulation knows, as opposed to
/// rates, which it does not. Defaults are all zero except
/// <see cref="Pallets"/>, which defaults to 1 because the arrival process in
/// params/site-01.json is denominated in pallets and the work queue already
/// treats one move as one pallet - so one Ship call is one pallet unless the
/// caller says otherwise. That is a declared modelling choice, not a rate.</para>
///
/// <para><see cref="Route"/> defaults to null, meaning "no sailing has been
/// declared for this shipment", and NO linehaul line is posted in that case.
/// Guessing which boat a shipment crossed on would be guessing which fare
/// applies, and shp.shipment.sailing_id is a Phase 2 field that nothing
/// populates yet.</para>
/// </summary>
public sealed record ShipCharges(
    int Pallets = 1,
    string? Route = null,
    decimal FerryWaitHours = 0m,
    decimal DetentionHours = 0m,
    decimal StagingHoldHours = 0m,
    bool SailingMissed = false,
    bool SailingCancelled = false,
    int InterFloorMoves = 0,
    decimal KitUnitsProduced = 0m)
{
    public static ShipCharges Default { get; } = new();

    /// <summary>Route tokens, mapped to a linehaul charge code by Ship.</summary>
    public const string RouteWsf = "wsf";
    public const string RouteWsfDrop = "wsf_drop";
    public const string RouteWsfInterisland = "wsf_interisland";
    public const string RouteGuemes = "guemes";
    public const string RouteCharter = "charter";
    public const string RouteDrayage = "dray";

    /// <summary>
    /// The linehaul code this route implies, or null when the route is not
    /// declared. Unknown tokens throw rather than defaulting: silently
    /// charging a WSF fare for an unrecognised route is how a cost model
    /// acquires a number nobody chose.
    /// </summary>
    public string? LinehaulCode() => Route switch
    {
        null => null,
        RouteWsf => ChargeCodes.WsfTrailer,
        RouteWsfDrop => ChargeCodes.WsfDrop,
        RouteWsfInterisland => ChargeCodes.WsfInterisland,
        RouteGuemes => ChargeCodes.GuemesFerry,
        RouteCharter => ChargeCodes.Charter,
        RouteDrayage => ChargeCodes.Drayage,
        _ => throw new InvalidOperationException(
            $"unknown route '{Route}'. Add it to ShipCharges.LinehaulCode with the " +
            "charge code it implies; there is no default fare."),
    };
}

/// <summary>One row of <c>cost.v_shipment_cost</c>.</summary>
public sealed record ShipmentCost(
    string SiteId, long ShipmentId, decimal TotalAmount, decimal UnverifiedAmount,
    decimal UnverifiedPct, long ChargeLines, string Currency);

public static class Cost
{
    /// <summary>
    /// Posts one charge line against exactly one parent.
    ///
    /// <c>attaches_to_exactly_one_parent</c> in db/004 enforces the "exactly
    /// one" with num_nonnulls, so a charge cannot be double-counted by
    /// hanging off a shipment and a sailing at the same time. The amount
    /// column is GENERATED and is deliberately not passed: the arithmetic
    /// cannot drift from its inputs if the inputs are the only thing stored.
    /// </summary>
    public static long Post(
        NpgsqlConnection cx, NpgsqlTransaction tx, string siteId, Rate rate, decimal qty,
        long? shipmentId = null, long? sailingId = null, long? receiptId = null,
        string? note = null)
    {
        using var cmd = new NpgsqlCommand(
            @"INSERT INTO cost.accessorial
                  (site_id, shipment_id, sailing_id, receipt_id, charge_code,
                   qty, unit_rate, is_verified, rate_basis, note)
              VALUES (@site, @ship, @sail, @receipt, @code, @qty, @unit, @ver, @basis, @note)
              RETURNING accessorial_id", cx, tx);
        cmd.Parameters.AddWithValue("site", siteId);
        cmd.Parameters.AddWithValue("ship", (object?)shipmentId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("sail", (object?)sailingId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("receipt", (object?)receiptId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("code", rate.ChargeCode);
        cmd.Parameters.AddWithValue("qty", qty);
        cmd.Parameters.AddWithValue("unit", rate.UnitRate);
        cmd.Parameters.AddWithValue("ver", rate.IsVerified);
        cmd.Parameters.AddWithValue("basis", rate.Basis);
        cmd.Parameters.AddWithValue("note", (object?)note ?? DBNull.Value);
        return (long)cmd.ExecuteScalar()!;
    }

    /// <summary>
    /// Posts the charge lines a shipment incurs, and returns how many it
    /// wrote. Called from <see cref="Ship"/>.
    ///
    /// A zero quantity posts no line. cost.accessorial permits qty = 0, but a
    /// zero-amount line is noise in a rollup and, worse, it would make
    /// unverified_pct read as though an unsourced rate had been applied when
    /// nothing was charged.
    /// </summary>
    public static int ForShipment(
        NpgsqlConnection cx, NpgsqlTransaction tx, string siteId, long shipmentId,
        ShipCharges charges, string? note = null)
    {
        var lines = 0;

        // Handling: the pallets actually loaded out. A modeled quantity.
        if (charges.Pallets > 0)
        {
            Post(cx, tx, siteId, RateCard.For(ChargeCodes.LoadOut), charges.Pallets,
                 shipmentId: shipmentId, note: note);
            lines++;
        }

        // Linehaul: only when a route has been declared. See ShipCharges.
        var linehaul = charges.LinehaulCode();
        if (linehaul is not null)
        {
            // per_sailing codes are charged once; LH-DRAY is per_pallet.
            var qty = linehaul == ChargeCodes.Drayage ? charges.Pallets : 1m;
            Post(cx, tx, siteId, RateCard.For(linehaul), qty,
                 shipmentId: shipmentId, note: note);
            lines++;
        }

        // The accessorials proper. Every one of these is a consequence of the
        // network being a ferry network, and every one is the kind of charge
        // a spreadsheet model omits because it never appears on a line of its
        // own on an invoice.
        if (charges.FerryWaitHours > 0)
        {
            Post(cx, tx, siteId, RateCard.For(ChargeCodes.FerryWait), charges.FerryWaitHours,
                 shipmentId: shipmentId, note: note);
            lines++;
        }
        if (charges.DetentionHours > 0)
        {
            Post(cx, tx, siteId, RateCard.For(ChargeCodes.Detention), charges.DetentionHours,
                 shipmentId: shipmentId, note: note);
            lines++;
        }
        if (charges.StagingHoldHours > 0)
        {
            Post(cx, tx, siteId, RateCard.For(ChargeCodes.StagingHold), charges.StagingHoldHours,
                 shipmentId: shipmentId, note: note);
            lines++;
        }
        if (charges.SailingMissed)
        {
            Post(cx, tx, siteId, RateCard.For(ChargeCodes.SailingMissed), 1m,
                 shipmentId: shipmentId, note: note);
            lines++;
        }
        if (charges.SailingCancelled)
        {
            Post(cx, tx, siteId, RateCard.For(ChargeCodes.SailingCancelled), 1m,
                 shipmentId: shipmentId, note: note);
            lines++;
        }
        if (charges.InterFloorMoves > 0)
        {
            Post(cx, tx, siteId, RateCard.For(ChargeCodes.LiftHandling), charges.InterFloorMoves,
                 shipmentId: shipmentId, note: note);
            lines++;
        }
        if (charges.KitUnitsProduced > 0)
        {
            Post(cx, tx, siteId, RateCard.For(ChargeCodes.KitUnit), charges.KitUnitsProduced,
                 shipmentId: shipmentId, note: note);
            lines++;
        }

        return lines;
    }

    /// <summary>
    /// The rollup from <c>cost.v_shipment_cost</c>: the total AND the share
    /// of it that rests on an unsourced rate. Returns null when the shipment
    /// has no charge lines.
    ///
    /// The view exposes unverified_pct rather than leaving it to be computed
    /// by a caller, because a caller that forgets to compute it quotes a
    /// bare total, and a bare total is the thing the brief warns against.
    /// </summary>
    public static ShipmentCost? ShipmentRollup(
        NpgsqlConnection cx, NpgsqlTransaction? tx, long shipmentId)
    {
        using var cmd = new NpgsqlCommand(
            @"SELECT site_id, shipment_id, total_amount,
                     COALESCE(unverified_amount, 0), COALESCE(unverified_pct, 0),
                     charge_lines, currency
                FROM cost.v_shipment_cost
               WHERE shipment_id = @id", cx, tx);
        cmd.Parameters.AddWithValue("id", shipmentId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new ShipmentCost(
            r.GetString(0), r.GetInt64(1), r.GetDecimal(2), r.GetDecimal(3),
            r.GetDecimal(4), r.GetInt64(5), r.GetString(6));
    }

    /// <summary>
    /// Every charge line on a shipment, newest last, for printing a rollup
    /// that shows its working rather than only its total.
    /// </summary>
    public static IReadOnlyList<(string Code, string Category, string Basis, decimal Qty,
                                 decimal UnitRate, decimal Amount, bool IsVerified)>
        ShipmentLines(NpgsqlConnection cx, NpgsqlTransaction? tx, long shipmentId)
    {
        using var cmd = new NpgsqlCommand(
            @"SELECT a.charge_code, c.category, c.basis, a.qty, a.unit_rate,
                     a.amount, a.is_verified
                FROM cost.accessorial a
                JOIN cost.charge_code c ON c.charge_code = a.charge_code
               WHERE a.shipment_id = @id
               ORDER BY c.category, a.charge_code, a.accessorial_id", cx, tx);
        cmd.Parameters.AddWithValue("id", shipmentId);
        using var r = cmd.ExecuteReader();
        var rows = new List<(string, string, string, decimal, decimal, decimal, bool)>();
        while (r.Read())
            rows.Add((r.GetString(0), r.GetString(1), r.GetString(2), r.GetDecimal(3),
                      r.GetDecimal(4), r.GetDecimal(5), r.GetBoolean(6)));
        return rows;
    }
}
