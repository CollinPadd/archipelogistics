using Npgsql;

namespace Archipelago.Sim;

/// <summary>
/// The `siting` subcommand. Scores candidate parcels against the incumbent
/// and prints the comparative index.
///
/// Rolls back by default, like every other runner here. Pass --commit to keep
/// the candidates and their scores.
/// </summary>
public static class SitingRun
{
    // Illustrative parcels spread across Fidalgo, chosen to span the range
    // rather than to be real listings. NOT SURVEYED, NOT FOR SALE, NOT
    // CHECKED FOR ZONING - every one lands as 'unassessed', which is the
    // schema default and the point of the default.
    private static readonly (string Label, double Lat, double Lon, string Note)[] Seed =
    {
        ("TERMINAL-ADJACENT", 48.5070, -122.6760,
         "Illustrative. Beside the Ship Harbor terminal. Tests the discontinuity: at this range drayage to WSF is eliminated rather than shortened."),
        ("ANACORTES-INDUSTRIAL", 48.5180, -122.6180,
         "Illustrative. Near the downtown waterfront and the Guemes landing."),
        ("MARCH-POINT", 48.4960, -122.5680,
         "Illustrative. The island's existing heavy-industrial area, and therefore the only one of these with any prior claim to being buildable - but it is refinery land."),
        ("MID-ISLAND", 48.4820, -122.6200,
         "Illustrative. Interior of the island, away from both terminals."),
        ("DECEPTION-PASS-END", 48.4180, -122.6430,
         "Illustrative. The far southern end. Tests the worst case."),
    };

    public static int Execute(string[] args)
    {
        if (args.Contains("--sweep-share")) return SweepShare(args);

        var commit = args.Contains("--commit");
        var circuity = Siting.DefaultCircuity;
        var palletsPerTruck = 6;   // demand.pallets_per_inbound_receipt

        var i = Array.IndexOf(args, "--circuity");
        if (i >= 0 && i + 1 < args.Length) circuity = decimal.Parse(args[i + 1]);

        using var cx = Db.Open();
        using var tx = cx.BeginTransaction();

        Console.WriteLine($"archipelago siting — candidate scoring ({(commit ? "COMMIT" : "ROLLBACK")})");
        Console.WriteLine(new string('-', 92));

        var terminals = Siting.LoadTerminals(cx, tx);
        if (terminals.Count == 0) { Console.Error.WriteLine("no plan.terminal rows; run db/006_siting.sql"); return 2; }

        if (!Siting.SharesSumToOne(terminals, out var shareSum))
            Console.WriteLine($"  !! PLAN-03 VIOLATED: traffic shares sum to {shareSum}, not 1.0. "
                              + "Every score below is silently rescaled.");

        Console.WriteLine("terminals drayage is measured to:");
        foreach (var t in terminals)
            Console.WriteLine($"  {t.TerminalId,-12} {t.Name,-44} share {t.TrafficShare:0.00}  "
                              + $"{(t.IsVerified ? "verified" : "UNVERIFIED")}");

        // ---- the baseline. Scored by the same code path as any candidate.
        string baselineSite;
        double bLat, bLon;
        using (var cmd = new NpgsqlCommand(
            "SELECT site_id, lat, lon FROM loc.site WHERE lat IS NOT NULL AND lon IS NOT NULL ORDER BY site_id LIMIT 1", cx, tx))
        using (var r = cmd.ExecuteReader())
        {
            if (!r.Read())
            {
                Console.Error.WriteLine(
                    "No site has a coordinate. A siting score is a DELTA and a delta needs a baseline.\n" +
                    "Set site.lat/site.lon in params/site-01.json, regenerate and reload.");
                return 2;
            }
            baselineSite = r.GetString(0);
            bLat = (double)r.GetDecimal(1);
            bLon = (double)r.GetDecimal(2);
        }

        var baseRoadKm = Siting.ScoreLegs(cx, tx, terminals, bLat, bLon, null, baselineSite, circuity);
        var baseKmPerPallet = Siting.TruckKmPerPallet(baseRoadKm, palletsPerTruck);

        using (var cmd = new NpgsqlCommand(
            @"INSERT INTO plan.candidate_score
                  (baseline_site_id, truck_km_per_pallet, score_version)
              VALUES (@b, @k, @v)", cx, tx))
        {
            cmd.Parameters.AddWithValue("b", baselineSite);
            cmd.Parameters.AddWithValue("k", baseKmPerPallet);
            cmd.Parameters.AddWithValue("v", Siting.ScoreVersion);
            cmd.ExecuteNonQuery();
        }

        Console.WriteLine($"\nbaseline {baselineSite} at {bLat:0.0000}, {bLon:0.0000} " +
                          $"— {baseRoadKm:0.00} road km to terminals, {baseKmPerPallet:0.0000} truck-km/pallet");
        Console.WriteLine($"road circuity {circuity} (ASSUMPTION), {palletsPerTruck} pallets/truck, round trip\n");

        // ---- the candidates
        var scores = new List<SitingScore>();
        foreach (var (label, lat, lon, note) in Seed)
        {
            long cid;
            using (var cmd = new NpgsqlCommand(
                @"INSERT INTO plan.site_candidate (label, island, lat, lon, fix_quality, note)
                  VALUES (@l, 'Fidalgo', @lat, @lon, 'manual', @n)
                  RETURNING candidate_id", cx, tx))
            {
                cmd.Parameters.AddWithValue("l", label);
                cmd.Parameters.AddWithValue("lat", (decimal)lat);
                cmd.Parameters.AddWithValue("lon", (decimal)lon);
                cmd.Parameters.AddWithValue("n", note);
                cid = (long)cmd.ExecuteScalar()!;
            }

            var roadKm = Siting.ScoreLegs(cx, tx, terminals, lat, lon, cid, null, circuity);
            var kmPerPallet = Siting.TruckKmPerPallet(roadKm, palletsPerTruck);
            var delta = kmPerPallet - baseKmPerPallet;
            var index = baseKmPerPallet == 0 ? (decimal?)null : Math.Round(kmPerPallet / baseKmPerPallet, 4);

            using (var cmd = new NpgsqlCommand(
                @"INSERT INTO plan.candidate_score
                      (candidate_id, truck_km_per_pallet, delta_vs_baseline, siting_index, score_version)
                  VALUES (@c, @k, @d, @i, @v)", cx, tx))
            {
                cmd.Parameters.AddWithValue("c", cid);
                cmd.Parameters.AddWithValue("k", kmPerPallet);
                cmd.Parameters.AddWithValue("d", delta);
                cmd.Parameters.AddWithValue("i", (object?)index ?? DBNull.Value);
                cmd.Parameters.AddWithValue("v", Siting.ScoreVersion);
                cmd.ExecuteNonQuery();
            }
            scores.Add(new SitingScore(cid, null, label, kmPerPallet, delta, index, "unassessed"));
        }

        Console.WriteLine($"{"parcel",-22} {"truck-km/pallet",16} {"delta",10} {"index",8}  feasibility");
        Console.WriteLine(new string('-', 92));
        Console.WriteLine($"{baselineSite + " (baseline)",-22} {baseKmPerPallet,16:0.0000} {"—",10} {"1.0000",8}  incumbent");
        foreach (var s in scores.OrderBy(s => s.TruckKmPerPallet))
            Console.WriteLine($"{s.Label,-22} {s.TruckKmPerPallet,16:0.0000} {s.DeltaVsBaseline,10:+0.0000;-0.0000} " +
                              $"{s.SitingIndex,8:0.0000}  {s.FeasibilityStatus.ToUpperInvariant()}");

        var best = scores.OrderBy(s => s.TruckKmPerPallet).First();
        var worst = scores.OrderByDescending(s => s.TruckKmPerPallet).First();
        Console.WriteLine(new string('-', 92));
        Console.WriteLine($"spread across candidates: {worst.TruckKmPerPallet - best.TruckKmPerPallet:0.0000} truck-km/pallet " +
                          $"({best.Label} to {worst.Label})");
        Console.WriteLine($"SITING INDEX {best.SitingIndex:0.00} vs {baselineSite} — " +
                          $"{Math.Abs(best.DeltaVsBaseline ?? 0):0.00} fewer truck-km per pallet");

        Console.WriteLine("""

            WHAT THIS DOES NOT SAY, and none of it is a rounding concern:
              * It says nothing about THROUGHPUT. Siting cannot move it - the generator never
                sees a coordinate, so the slot master, lift capacities and door count are
                identical at every parcel above. The binding constraint is unaffected.
              * It says nothing about MONEY. No rate exists and the one cost rollup in this
                project is 100% unverified.
              * Every parcel above is UNASSESSED. Zoning, availability, price, utilities,
                grade, wetlands and truck access are all outside the model - and whether the
                building physically fits is the ONLY route from a parcel to throughput, so
                the thing the model cannot see is the thing most likely to matter.
              * Terminal coordinates are UNVERIFIED and the circuity factor is an ASSUMPTION.
            """);

        var legs = Support.Scalar<long>(cx, tx, "SELECT count(*) FROM plan.candidate_leg");
        Console.WriteLine($"\nplan.candidate_leg rows written {legs}, plan.candidate_score {scores.Count + 1}");

        if (commit) { tx.Commit(); Console.WriteLine("COMMITTED."); }
        else { tx.Rollback(); Console.WriteLine("ROLLED BACK. Pass --commit to keep the candidates."); }
        return 0;
    }

    /// <summary>
    /// Sweeps the terminal traffic split and reports which parcel wins at
    /// each point.
    ///
    /// This exists because the split, not the geography, is what decides the
    /// answer. Drayage is measured to two terminals about 5 km apart on
    /// opposite sides of Anacortes. For two destinations the sum of distances
    /// is minimised along the ENTIRE SEGMENT between them, so under an equal
    /// split every parcel on that corridor ties and the tool cannot
    /// discriminate. Break the tie and the ridge collapses toward whichever
    /// terminal carries more traffic. Nobody has counted, so the honest
    /// output is not a winner but the RANGE of splits over which each parcel
    /// wins, plus the split at which the answer flips.
    /// </summary>
    private static int SweepShare(string[] args)
    {
        using var cx = Db.Open();
        using var tx = cx.BeginTransaction();
        var circuity = Siting.DefaultCircuity;
        const int palletsPerTruck = 6;

        var baseTerminals = Siting.LoadTerminals(cx, tx);
        if (baseTerminals.Count != 2)
        {
            Console.Error.WriteLine("share sweep assumes exactly 2 terminals");
            return 2;
        }
        var wsf = baseTerminals.First(t => t.TerminalId == "WSF-ANA");
        var gue = baseTerminals.First(t => t.TerminalId == "GUEMES-ANA");

        double bLat, bLon; string baselineSite;
        using (var cmd = new NpgsqlCommand(
            "SELECT site_id, lat, lon FROM loc.site WHERE lat IS NOT NULL ORDER BY site_id LIMIT 1", cx, tx))
        using (var r = cmd.ExecuteReader())
        {
            if (!r.Read()) { Console.Error.WriteLine("no sited baseline"); return 2; }
            baselineSite = r.GetString(0); bLat = (double)r.GetDecimal(1); bLon = (double)r.GetDecimal(2);
        }

        Console.WriteLine("archipelago siting — TRAFFIC SPLIT SWEEP (read-only, rolls back)");
        Console.WriteLine(new string('-', 100));
        Console.WriteLine("The split is the assumption that decides the answer. Nobody has counted pallet");
        Console.WriteLine("movements by terminal, so this reports the whole range instead of one winner.\n");
        Console.WriteLine($"{"WSF share",10} {"GUEMES",8} {"winner",-22} {"win km/pallet",14} {"baseline",12} {"index",8}");
        Console.WriteLine(new string('-', 100));

        string? prevWinner = null;
        var flips = new List<string>();

        for (var ws = 0.0m; ws <= 1.0001m; ws += 0.05m)
        {
            var share = Math.Round(ws, 2);
            var terms = new List<Terminal>
            {
                gue with { TrafficShare = 1m - share },
                wsf with { TrafficShare = share },
            };

            decimal Score(double la, double lo)
            {
                decimal total = 0m;
                foreach (var t in terms)
                    total += Math.Round((decimal)Geo.HaversineKm(la, lo, t.Lat, t.Lon) * circuity, 4) * t.TrafficShare;
                return Siting.TruckKmPerPallet(total, palletsPerTruck);
            }

            var baseScore = Score(bLat, bLon);
            var ranked = Seed.Select(s => (s.Label, Km: Score(s.Lat, s.Lon)))
                             .OrderBy(x => x.Km).ToList();
            var win = ranked[0];
            var idx = baseScore == 0 ? 0m : Math.Round(win.Km / baseScore, 4);

            if (prevWinner is not null && prevWinner != win.Label)
                flips.Add($"between WSF share {share - 0.05m:0.00} and {share:0.00}: {prevWinner} -> {win.Label}");
            prevWinner = win.Label;

            Console.WriteLine($"{share,10:0.00} {1m - share,8:0.00} {win.Label,-22} {win.Km,14:0.0000} {baseScore,12:0.0000} {idx,8:0.0000}");
        }

        Console.WriteLine(new string('-', 100));
        if (flips.Count == 0)
            Console.WriteLine("NO FLIP across the whole range: the same parcel wins at every split.");
        else
            foreach (var f in flips) Console.WriteLine("FLIP " + f);

        Console.WriteLine("""

            READ THIS BEFORE QUOTING ANY ROW ABOVE:
              * The split is an ASSUMPTION with no count behind it. Per the README the Guemes
                crossing carries the manufacturing flow in BOTH directions, so the right-hand
                side of this table may be the realistic one - which is the opposite end of
                town from where intuition puts a distribution centre.
              * Terminal coordinates are UNVERIFIED and circuity 1.35 is an ASSUMPTION.
              * Throughput is unaffected at every row. Siting cannot move it.
              * Every parcel is UNASSESSED for zoning, access and availability.
            """);

        tx.Rollback();
        return 0;
    }
}
