using Npgsql;

namespace Archipelago.Sim;

// =========================================================================
// PRODUCT D — siting. Scores a candidate parcel against the incumbent.
//
// WHAT THIS MEASURES, AND WHAT IT REFUSES TO MEASURE.
//
// Drayage, and only drayage. Siting cannot move throughput: the generator
// reads one parameters file, that file contained no coordinate at all until
// 2026-12-23, and the slot master, aisle graph, path edges and lift
// capacities are functions of it. The code that produces the throughput
// number cannot see where the building is, so moving the building changes
// none of it. The marine legs are invariant for a plainer reason still - a
// vessel departs from a terminal, not from a warehouse.
//
// So the honest product is a drayage optimiser, and this file is careful to
// be exactly that and nothing grander.
//
// NO MONEY. plan.candidate_score has no monetary column and this code
// computes none. The cost model does not exist and the only cost rollup in
// the project is 100% unverified. Converting truck-km into dollars needs one
// number nobody has sourced, and putting a currency figure on a field device
// with no is_verified anywhere near it is how an assumption becomes a quoted
// result. Distance is reported. Money happens in cost.* where
// unverified-share reporting already lives.
// =========================================================================

public sealed record Terminal(
    string TerminalId, string Name, double Lat, double Lon, bool IsVerified,
    // The fraction of pallet movements routed through this terminal.
    // THIS IS THE ASSUMPTION THAT DECIDES THE ANSWER - see the header of
    // db/007. Under an equal split the two-terminal sum is flat along the
    // whole corridor between the terminals and the tool cannot discriminate
    // at all; break the tie and the ridge collapses toward the heavier one.
    decimal TrafficShare);

public sealed record Candidate(
    long CandidateId, string Label, double Lat, double Lon, string FeasibilityStatus);

public sealed record SitingScore(
    long? CandidateId, string? BaselineSiteId, string Label,
    decimal TruckKmPerPallet, decimal? DeltaVsBaseline, decimal? SitingIndex,
    string FeasibilityStatus);

/// <summary>
/// Great-circle distance and bearing.
///
/// HAVERSINE, NOT THE SPHERICAL LAW OF COSINES, and the reason is numerical
/// rather than stylistic. The law of cosines loses catastrophically to
/// cancellation at short separations - it is already about 1% wrong at a
/// metre, which is exactly the scale a parcel survey works at. Haversine is
/// a sum of squares with no cancellation and stays accurate down to
/// centimetres.
///
/// The known trap, carried over from the Rattle work on this project: the
/// intermediate term can exceed 1.0 for near-antipodal inputs, which makes
/// asin(sqrt(a)) return NaN. A bare "this never returns NaN" claim is false
/// in binary64.
///
/// MEASURED 2026-12-23, and it refines that earlier note. a > 1.0 is NOT
/// sufficient for a NaN: sqrt rounds a one-ulp excess straight back to
/// exactly 1.0, and asin(1.0) is pi/2. The term must exceed 1.0 by TWO ulps
/// before sqrt still returns something out of domain. Over 400,000
/// near-antipodal samples, 5.65% produced a > 1.0 but only 0.007% produced
/// sqrt(a) > 1.0 - the hazard is real but about 800x rarer than the earlier
/// framing implied, because that framing conflated the two conditions.
/// SitingTests pins both halves.
///
/// The clamp stays: 0.007% of a large number is not zero and the cost is two
/// comparisons. It is sound ONLY because every input here is a parcel and a
/// terminal on or near the same island, nowhere near antipodal. If this is
/// ever reused for the orbital tier the clamp must become a precondition
/// instead - a clamp hides the problem where a precondition makes it a type
/// error.
/// </summary>
public static class Geo
{
    public const double EarthRadiusKm = 6371.0088;   // IUGG mean radius

    public static double HaversineKm(double lat1, double lon1, double lat2, double lon2)
    {
        var p1 = DegToRad(lat1);
        var p2 = DegToRad(lat2);
        var dp = DegToRad(lat2 - lat1);
        var dl = DegToRad(lon2 - lon1);

        var sdp = Math.Sin(dp / 2);
        var sdl = Math.Sin(dl / 2);
        var a = sdp * sdp + Math.Cos(p1) * Math.Cos(p2) * sdl * sdl;

        // See the class comment. Sound at island scale, unsound in general.
        if (a > 1.0) a = 1.0;
        if (a < 0.0) a = 0.0;

        return 2.0 * EarthRadiusKm * Math.Asin(Math.Sqrt(a));
    }

    public static double InitialBearingDeg(double lat1, double lon1, double lat2, double lon2)
    {
        var p1 = DegToRad(lat1);
        var p2 = DegToRad(lat2);
        var dl = DegToRad(lon2 - lon1);
        var y = Math.Sin(dl) * Math.Cos(p2);
        var x = Math.Cos(p1) * Math.Sin(p2) - Math.Sin(p1) * Math.Cos(p2) * Math.Cos(dl);
        var brg = RadToDeg(Math.Atan2(y, x));
        return (brg + 360.0) % 360.0;
    }

    private static double DegToRad(double d) => d * Math.PI / 180.0;
    private static double RadToDeg(double r) => r * 180.0 / Math.PI;
}

public static class Siting
{
    public const string ScoreVersion = "siting-1.0";

    /// <summary>
    /// Road circuity: straight-line distance multiplied up to approximate
    /// road distance. An ASSUMPTION, and the single largest source of error
    /// in every number this file produces. It is surfaced beside every
    /// result rather than buried, because on Fidalgo the real factor varies
    /// sharply with where you are - the island has water on three sides and
    /// one bridge, so some parcels have a far worse ratio than others and a
    /// single constant cannot capture that. True routing needs a routing
    /// graph and a round trip; this is the wearable-computable estimate.
    /// </summary>
    public const decimal DefaultCircuity = 1.35m;

    public static IReadOnlyList<Terminal> LoadTerminals(NpgsqlConnection cx, NpgsqlTransaction tx)
    {
        var list = new List<Terminal>();
        using var cmd = new NpgsqlCommand(
            "SELECT terminal_id, name, lat, lon, is_verified, traffic_share FROM plan.terminal ORDER BY terminal_id", cx, tx);
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new Terminal(r.GetString(0), r.GetString(1),
                (double)r.GetDecimal(2), (double)r.GetDecimal(3), r.GetBoolean(4), r.GetDecimal(5)));
        return list;
    }

    /// <summary>
    /// Scores one subject - either a candidate parcel or the baseline site -
    /// writing one plan.candidate_leg per terminal and returning the total
    /// road kilometres. Exactly one of candidateId and baselineSiteId is set;
    /// the schema enforces it, so the incumbent is scored by the same code
    /// path as every candidate rather than by a special case.
    /// </summary>
    public static decimal ScoreLegs(
        NpgsqlConnection cx, NpgsqlTransaction tx, IReadOnlyList<Terminal> terminals,
        double lat, double lon, long? candidateId, string? baselineSiteId, decimal circuity)
    {
        decimal totalRoadKm = 0m;
        foreach (var t in terminals)
        {
            var straight = (decimal)Geo.HaversineKm(lat, lon, t.Lat, t.Lon);
            var bearing = (decimal)Geo.InitialBearingDeg(lat, lon, t.Lat, t.Lon);
            var road = Math.Round(straight * circuity, 4);
            // WEIGHTED by the share of pallet movements that use this
            // terminal. An unweighted sum silently asserts a 50/50 split,
            // which is the assumption that was deciding the answer before
            // anyone declared it.
            totalRoadKm += road * t.TrafficShare;

            using var cmd = new NpgsqlCommand(
                @"INSERT INTO plan.candidate_leg
                      (candidate_id, baseline_site_id, terminal_id, method,
                       straight_km, circuity, road_km, bearing_deg, is_verified)
                  VALUES (@cid, @bsid, @tid, 'great_circle', @s, @c, @r, @b, false)", cx, tx);
            cmd.Parameters.AddWithValue("cid", (object?)candidateId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("bsid", (object?)baselineSiteId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("tid", t.TerminalId);
            cmd.Parameters.AddWithValue("s", Math.Round(straight, 4));
            cmd.Parameters.AddWithValue("c", circuity);
            cmd.Parameters.AddWithValue("r", road);
            cmd.Parameters.AddWithValue("b", Math.Round(bearing, 2));
            cmd.ExecuteNonQuery();
        }
        return totalRoadKm;
    }

    /// <summary>
    /// Truck-kilometres per pallet.
    ///
    /// Round trip, because the truck comes back. Divided by the pallets it
    /// carries, because that is the unit the rest of the project reasons in
    /// and a per-day figure is uninterpretable while standing in a field.
    /// </summary>
    public static decimal TruckKmPerPallet(decimal totalRoadKm, int palletsPerTruck)
        => Math.Round(totalRoadKm * 2m / palletsPerTruck, 6);

    /// <summary>
    /// Shares must sum to 1.0 or every score is silently rescaled and the
    /// comparison between runs stops meaning anything. No CHECK constraint
    /// can see across rows, so this is PLAN-03 and it is procedure-enforced.
    /// </summary>
    public static bool SharesSumToOne(IReadOnlyList<Terminal> terminals, out decimal sum)
    {
        sum = terminals.Aggregate(0m, (a, t) => a + t.TrafficShare);
        return Math.Abs(sum - 1.0m) < 0.0001m;
    }
}
