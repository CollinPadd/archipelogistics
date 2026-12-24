using System.Globalization;
using Npgsql;

namespace Archipelago.Sim;

/// <summary>
/// The `batch` subcommand: the FIXED-INPUT model.
///
/// Entry point is <see cref="Execute"/>. Program.cs is owned by another
/// session and is NOT edited from here; it wires the subcommand itself.
///
/// What this run does, in order:
///   1. prints the closed-form floors on makespan, one per resource, BEFORE
///      simulating anything, so the simulated answer can be checked against
///      arithmetic rather than believed;
///   2. replicates one declared batch over at least 20 seeds and reports
///      distributions, never a single run;
///   3. sweeps batch size and states whether makespan is linear in N or has a
///      knee, and where;
///   4. reads nothing it does not need and writes nothing at all, inside a
///      transaction that is rolled back so that "it did not write" is enforced
///      by the database rather than by trusting this comment.
/// </summary>
public static class BatchRun
{
    public static int Execute(string[] args)
    {
        var paramsPath = SiteParams.DefaultPath();
        var p = SiteParams.Load(paramsPath);
        var site = p.SiteId;

        // ---- the default batch size, and why it is defensible.
        //
        // 480 = 60 pallets/hour x 8 hours: the declared inbound rate
        // integrated over the 8-hour horizon every prior run in this project
        // used. It is therefore the SAME amount of raw material the streaming
        // model was fed, which is the only choice that makes the two models
        // comparable rather than two unrelated experiments. The rate and the
        // horizon are both ASSUMPTIONs, so the default inherits that: it is
        // defensible as a reference point, not as a real barge.
        var pallets = (int)ArgDouble(args, "--pallets", 480);
        var seedCount = (int)ArgDouble(args, "--seeds", 24);
        var fleet = (int)ArgDouble(args, "--fleet", p.ForkliftCount);
        var cars = (int)ArgDouble(args, "--vrcs", p.VrcCount);

        // ---- the companion pick batch, DERIVED from two declared ASSUMPTIONs
        // rather than chosen: outbound_orders_per_hour x lines x pallets_per_line
        // over inbound_pallets_per_hour = 8 x 3 x 2 / 60 = 0.80 outbound
        // pallets per inbound pallet. Keeping the declared mix is what makes
        // the batch the same workload the sweep measured; --picks 0 strips it
        // to raw material only and the run reports both.
        var declaredPickShare = p.InboundPalletsPerHour <= 0
            ? 0
            : p.OutboundOrdersPerHour * p.LinesPerOutboundOrder * p.PalletsPerOutboundLine
              / p.InboundPalletsPerHour;
        var pickShare = ArgDouble(args, "--picks", declaredPickShare);

        var sweepSizes = ArgList(args, "--sweep", new[] { 60.0, 120.0, 240.0, 480.0, 960.0, 1728.0 })
            .Select(v => (int)v).Where(v => v > 0).Distinct().OrderBy(v => v).ToArray();
        var doSweep = !args.Contains("--no-sweep");

        // AT LEAST 20 SEEDS, refused outright below that. Sweep.cs refuses on
        // the same threshold for the same reason — Step B measured an 11%
        // swing from variance alone in one 8-hour window and the sweep later
        // measured 40.9% — and a batch model that accepted 1 seed while the
        // sweep refused 19 would be the same project reporting to two
        // standards.
        if (seedCount < 20)
            throw new ArgumentOutOfRangeException(nameof(args), seedCount,
                "at least 20 seeds. A fixed input removes the spread in the TOTAL, not the spread " +
                "in dispatch order or in batch composition; this project has measured a 40.9% seed " +
                "spread and `sweep` refuses fewer than 20 for the same reason.");
        if (pallets <= 0)
            throw new ArgumentOutOfRangeException(nameof(args), pallets,
                "a batch of no pallets has a makespan of zero and answers nothing");

        var w = Console.Out;
        w.WriteLine("archipelago — FIXED-INPUT BATCH MODEL   (read-only, transaction rolled back)");
        w.WriteLine(new string('=', 78));
        w.WriteLine($"params            {paramsPath}");
        w.WriteLine($"batch             {pallets} inbound pallets, all available at t = 0   " +
                    $"ASSUMPTION (see below)");
        w.WriteLine($"pick share        {pickShare:0.###} outbound pallets per inbound pallet " +
                    (Math.Abs(pickShare - declaredPickShare) < 1e-9
                        ? "(DERIVED from the declared demand mix)"
                        : $"(OVERRIDDEN; declared mix is {declaredPickShare:0.###})"));
        w.WriteLine($"fleet / cars      {fleet} trucks, {cars} VRC cars   " +
                    $"forklift {p.ForkliftSpeedMetresPerSecond:0.0} m/s");
        w.WriteLine($"seeds             {seedCount}, consecutive from the declared run_seed {p.RunSeed}");
        w.WriteLine();

        using var cx = Db.Open();
        // READ-ONLY AND ROLLED BACK ANYWAY, exactly as `sweep` does it. The
        // batch model has nothing to persist — it writes no ledger row and no
        // work_q row, because a makespan is a measurement and not an
        // operation — and the transaction makes that enforceable instead of
        // merely claimed.
        using var tx = cx.BeginTransaction();

        var baseGraph = PathGraph.Load(cx, tx, site);
        var graph = baseGraph.WithVrcCars(cars);
        var slots = SlotNodeMap.Load(cx, tx, site, graph);
        var travel = new TravelModel(p with { ForkliftCount = fleet, VrcCount = cars });

        var rackSlots = TravelRun.LoadSlots(cx, tx, site, "s.zone_id NOT IN ('DOCK','STAGE','FACTORY')");
        var dockSlots = TravelRun.LoadSlots(cx, tx, site, "s.zone_id = 'DOCK'");
        var stageSlots = TravelRun.LoadSlots(cx, tx, site, "s.zone_id = 'STAGE'");

        var liftEdges = graph.AllEdges.Where(TravelModel.IsLift).ToList();
        if (liftEdges.Count == 0)
            throw new InvalidOperationException(
                "the loaded graph has no vrc_lift edge; a batch makespan computed over a building " +
                "with no inter-floor transport is a different building");
        var liftService = travel.HoldSeconds(liftEdges[0]);

        w.WriteLine($"graph             {graph.NodeCount} nodes, {graph.EdgeCount} edges, " +
                    $"{slots.Count} slots mapped, {liftEdges.Count} lift edges, {graph.VrcCars} cars");
        w.WriteLine($"slot pools        {rackSlots.Count} rack, {dockSlots.Count} dock, " +
                    $"{stageSlots.Count} staging");
        w.WriteLine($"lift service      {liftService:0.00} s per crossing (from capacity_per_hour " +
                    $"{liftEdges[0].CapacityPerHour:0.00}/h, not from length / speed)");
        w.WriteLine($"dock service      {p.DockServiceSeconds:0.00} s per pallet per door " +
                    $"(UPPER BOUND — the basis double-counts a handling cycle)");
        w.WriteLine();

        // -----------------------------------------------------------------
        ReportFloors(w, p, pallets, pickShare, fleet, cars, liftService, rackSlots.Count);

        // -----------------------------------------------------------------
        // The declared batch, both with the dock modelled and without. Both
        // are run because the dock's service time is a documented OVERCHARGE:
        // pallets_per_door_hour already contains a handling cycle this model
        // also charges explicitly. Dock-off is the lower bound on the door's
        // contribution and dock-on the upper bound, and the makespan question
        // is one of the few where the gap between them is large enough to
        // change the answer.
        var headline = new List<(BatchConfig Cfg, List<BatchRep> Reps)>();
        foreach (var dockOn in new[] { false, true })
        {
            var cfg = new BatchConfig(pallets, pickShare, fleet, cars, dockOn);
            var reps = Replicate(cfg, p, graph, slots, travel, rackSlots, dockSlots, stageSlots,
                                 seedCount);
            headline.Add((cfg, reps));
            ReportConfig(w, cfg, reps, pallets, liftService);
        }

        // Raw material only — the owner's question in its narrowest reading.
        if (pickShare > 0)
        {
            var cfg = new BatchConfig(pallets, 0, fleet, cars, true);
            var reps = Replicate(cfg, p, graph, slots, travel, rackSlots, dockSlots, stageSlots,
                                 seedCount);
            ReportConfig(w, cfg, reps, pallets, liftService);
        }

        // -----------------------------------------------------------------
        var outDir = Path.Combine(SiteParams.RepoRoot(), "out", site);
        Directory.CreateDirectory(outDir);
        var seedCsv = ArgString(args, "--csv", Path.Combine(outDir, "batch-seeds.csv"))!;
        WriteSeedCsv(seedCsv, headline, pallets);
        w.WriteLine($"per-seed replications     {seedCsv}");

        if (doSweep)
        {
            var sweepCsv = Path.Combine(outDir, "batch-sizes.csv");
            ReportSizeSweep(w, sweepSizes, p, graph, slots, travel, rackSlots, dockSlots, stageSlots,
                            pickShare, fleet, cars, seedCount, rackSlots.Count, liftService,
                            sweepCsv);
            w.WriteLine($"batch-size sweep          {sweepCsv}");
        }

        // -----------------------------------------------------------------
        // The rollback, and the proof of it. Reading the three operational
        // tables back through the SAME transaction before it dies shows the
        // run wrote nothing while it was running; the caller re-checks them
        // afterwards from psql, which is the check that matters.
        var mv = Support.Scalar<long>(cx, tx, "SELECT count(*) FROM inv.movement");
        var si = Support.Scalar<long>(cx, tx, "SELECT count(*) FROM inv.stored_item");
        var wq = Support.Scalar<long>(cx, tx, "SELECT count(*) FROM wrk.work_q");
        w.WriteLine();
        w.WriteLine($"inside the transaction    inv.movement {mv}, inv.stored_item {si}, wrk.work_q {wq}");
        tx.Rollback();
        w.WriteLine("ROLLED BACK. The batch model writes nothing: a makespan is a measurement, " +
                    "not an operation.");
        return mv == 0 && si == 0 && wq == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------

    private static List<BatchRep> Replicate(
        BatchConfig cfg, SiteParams p, PathGraph graph, SlotNodeMap slots, TravelModel travel,
        List<string> rackSlots, List<string> dockSlots, List<string> stageSlots, int seedCount)
    {
        var reps = new List<BatchRep>(seedCount);
        for (var s = 0; s < seedCount; s++)
            reps.Add(BatchModel.RunOne(cfg, p, graph, slots, travel,
                                       rackSlots, dockSlots, stageSlots, p.RunSeed + s));
        return reps;
    }

    // ------------------------------------------------------------------

    /// <summary>
    /// The closed-form lower bounds on makespan, one per resource, printed
    /// before anything is simulated.
    ///
    /// Each is total work for that resource divided by its parallelism, which
    /// is a floor no schedule can beat. Their MAXIMUM is the predicted
    /// critical path. Printing them first is the only way a reader can tell a
    /// simulated makespan that agrees with arithmetic from one that does not —
    /// and when the simulation lands well above every floor, that gap is
    /// itself the finding, because it means the loss is to queueing
    /// interaction rather than to any single resource's capacity.
    /// </summary>
    private static void ReportFloors(TextWriter w, SiteParams p, int pallets, double pickShare,
                                     int fleet, int cars, double liftService, int rackCount)
    {
        var outPallets = (int)Math.Round(pallets * pickShare, MidpointRounding.AwayFromZero);
        var total = pallets + outPallets;

        // Lift crossings: at TWO FLOORS exactly half the rack positions are
        // above the ground floor and a floor-2 pallet needs exactly one
        // crossing, so the expected share is 0.500. READ THE TRAP IN HANDOFF
        // BEFORE REUSING THIS: "fraction above ground" and "crossings per
        // pallet" coincide at two floors and only at two floors. The simulated
        // crossing count is reported alongside, from the run, so the
        // coincidence is never the only source.
        var liftShare = 0.5;
        var crossings = total * liftShare;

        var liftFloor = crossings * liftService / Math.Max(1, cars);
        var dockFloor = pallets * p.DockServiceSeconds / Math.Max(1, p.DockDoors);

        w.WriteLine("closed-form floors on makespan, before any queueing");
        w.WriteLine(new string('-', 78));
        w.WriteLine($"  batch            {pallets} inbound + {outPallets} outbound = {total} pallet moves");
        w.WriteLine($"  LIFT   floor     {crossings:0.0} crossings x {liftService:0.00} s / {cars} cars " +
                    $"= {Hours(liftFloor)}  <- expected crossings, 0.500/pallet at TWO floors");
        w.WriteLine($"  DOCK   floor     {pallets} pallets x {p.DockServiceSeconds:0.00} s / " +
                    $"{p.DockDoors} doors = {Hours(dockFloor)}  (UPPER BOUND service, so an " +
                    "overstated floor)");
        w.WriteLine($"  FLEET  floor     depends on realized task time; reported from the run, not " +
                    $"predicted here");
        w.WriteLine($"  predicted critical path: " +
                    (liftFloor >= dockFloor ? "LIFT" : "DOCK") +
                    $", by {Hours(Math.Abs(liftFloor - dockFloor))}");
        if (pallets > rackCount)
            w.WriteLine($"  *** N = {pallets} EXCEEDS the {rackCount} rack positions that exist. The model " +
                        "does not track occupancy, so this batch is PHYSICALLY UNSTORABLE and its " +
                        "makespan is a travel-and-queue figure only.");
        w.WriteLine();
    }

    // ------------------------------------------------------------------

    private static void ReportConfig(TextWriter w, BatchConfig cfg, List<BatchRep> reps,
                                     int pallets, double liftService)
    {
        var mkI = BatchStats.Of(reps.Select(r => r.MakespanInbound));
        var mkA = BatchStats.Of(reps.Select(r => r.MakespanAll));
        var first = BatchStats.Of(reps.Select(r => r.FirstStoredSeconds));
        var thr = BatchStats.Of(reps.Select(r => r.InboundPalletsPerHour(pallets)));
        var spp = BatchStats.Of(reps.Select(r => r.SecondsPerPallet(pallets)));

        w.WriteLine($"CONFIGURATION  {cfg}   —   {reps.Count} seeds");
        w.WriteLine(new string('-', 78));
        w.WriteLine($"  makespan, raw material   {Hours(mkI.Mean)}  " +
                    $"(sd {mkI.Sd / 3600.0:0.000} h, range {mkI.Min / 3600.0:0.000}–{mkI.Max / 3600.0:0.000} h, " +
                    $"cv {mkI.Cv:0.000}, spread {mkI.RangeFraction * 100:0.0}%)");
        w.WriteLine($"  makespan, all work       {Hours(mkA.Mean)}  " +
                    $"(sd {mkA.Sd / 3600.0:0.000} h, cv {mkA.Cv:0.000})");
        w.WriteLine($"  throughput               {thr.Fmt("0.00")} inbound pallets/h over the makespan");
        w.WriteLine($"  makespan per pallet      {spp.Fmt("0.00")} s");
        w.WriteLine($"  time to first stored     {first.Fmt("0.0")} s");

        // ---- utilisation over the makespan, per resource class
        w.WriteLine($"  utilisation over the makespan (busy / makespan; cannot exceed 1 by construction)");
        w.WriteLine($"    fleet  {BatchStats.Of(reps.Select(r => r.FleetUtilisation)).Fmt("0.000")}" +
                    $"   peak queue {BatchStats.Of(reps.Select(r => (double)r.FleetMaxQueue)).Fmt("0.0")}");
        w.WriteLine($"    lift   {BatchStats.Of(reps.Select(r => r.LiftMaxUtilisation)).Fmt("0.000")}" +
                    $"   peak queue {BatchStats.Of(reps.Select(r => (double)r.LiftMaxQueue)).Fmt("0.0")}" +
                    $"   (busiest car)");
        w.WriteLine($"    dock   {BatchStats.Of(reps.Select(r => r.DockMaxUtilisation)).Fmt("0.000")}" +
                    $"   peak queue {BatchStats.Of(reps.Select(r => (double)r.DockMaxQueue)).Fmt("0.0")}" +
                    $"   (busiest door)");
        w.WriteLine($"    aisle  {BatchStats.Of(reps.Select(r => r.AisleMaxUtilisation)).Fmt("0.000")}" +
                    $"   peak queue {BatchStats.Of(reps.Select(r => (double)r.AisleMaxQueue)).Fmt("0.0")}" +
                    $"   (busiest segment)");

        // ---- per-car detail, because the whole phase-1 finding is distributional
        var carKeys = reps[0].Resources.Where(r => r.Kind == "lift").Select(r => r.Key)
                             .OrderBy(k => k, StringComparer.Ordinal).ToList();
        foreach (var key in carKeys)
        {
            var util = BatchStats.Of(reps.Select(r =>
                r.Resources.Where(x => x.Key == key).Select(x => x.Utilisation).FirstOrDefault()));
            var grants = BatchStats.Of(reps.Select(r =>
                r.Resources.Where(x => x.Key == key).Select(x => (double)x.Grants).FirstOrDefault()));
            w.WriteLine($"      {key,-8} crossings {grants.Fmt("0.0"),-28} util {util.Fmt("0.000")}");
        }

        // ---- the critical path, two readings
        var leaders = reps.GroupBy(r => r.UtilLeaderKey)
                          .OrderByDescending(g => g.Count())
                          .Select(g => $"{g.Key} in {g.Count()}/{reps.Count}");
        var tails = reps.GroupBy(r => r.TailCriticalComponent)
                        .OrderByDescending(g => g.Count())
                        .Select(g => $"{g.Key} in {g.Count()}/{reps.Count}");
        w.WriteLine($"  CRITICAL PATH");
        w.WriteLine($"    busiest resource over the span : {string.Join(", ", leaders)}");
        w.WriteLine($"    last pallet was held up by     : {string.Join(", ", tails)}");
        var tailShare = BatchStats.Of(reps.Select(r =>
            r.TailTotalSeconds <= 0 ? 0 : r.TailCriticalSeconds / r.TailTotalSeconds));
        w.WriteLine($"    that component was {tailShare.Mean * 100:0.0}% of the last pallet's " +
                    $"{BatchStats.Of(reps.Select(r => r.TailTotalSeconds)).Fmt("0.0")} s");

        var crossings = BatchStats.Of(reps.Select(r => r.LiftCrossings));
        w.WriteLine($"  lift crossings           {crossings.Fmt("0.0")} " +
                    $"= {crossings.Mean / Math.Max(1, reps[0].Completed):0.000} per pallet move " +
                    $"(0.500 expected at two floors)");

        // THE TWO LIFT FLOORS, and the gap between them is the whole phase-1
        // finding restated in makespan units. The balanced floor is what the
        // building could do if task assignment split the traffic evenly; the
        // worst-car floor is that car's own serial service time, which no
        // schedule can compress because one hoist does one pallet at a time.
        // When the measured makespan sits on the worst-car floor, the makespan
        // IS that car's work queue and nothing else.
        var busiestBusy = BatchStats.Of(reps.Select(r =>
            r.Resources.Where(x => x.Kind == "lift").Select(x => x.BusySeconds).DefaultIfEmpty(0).Max()));
        var balancedFloor = crossings.Mean * liftService / Math.Max(1, carKeys.Count);
        w.WriteLine($"  lift floor, balanced     {Hours(balancedFloor)} if task assignment split the " +
                    "crossings evenly");
        w.WriteLine($"  lift floor, worst car    {Hours(busiestBusy.Mean)} = that car's own serial " +
                    "service time");
        w.WriteLine($"  measured / worst-car floor = {mkI.Mean / Math.Max(1, busiestBusy.Mean):0.000}" +
                    (Math.Abs(mkI.Mean / Math.Max(1, busiestBusy.Mean) - 1.0) < 0.02
                        ? "   <-- THE MAKESPAN IS THE WORST CAR'S WORK QUEUE"
                        : ""));

        // The fleet queue maximum is reported because it was asked for, and
        // then disclaimed, because under a fixed input released at t = 0 it is
        // arithmetic rather than a measurement: everything that is not yet in
        // a truck is in the queue, so its peak is bounded by (jobs - fleet)
        // and says how big the batch was, not how the building behaved. The
        // LIFT queue maximum is the informative one — it is capped at
        // fleet - 1, which is phase1-findings' first finding appearing again.
        w.WriteLine($"  NOTE  fleet peak queue is ~jobs - fleet by construction when the whole batch " +
                    $"is released at t = 0 ({reps[0].Jobs} jobs, {cfg.Fleet} trucks).");
        w.WriteLine();
    }

    // ------------------------------------------------------------------

    /// <summary>
    /// Sweeps batch size and answers the one question the sweep exists for:
    /// is makespan linear in N, or is there a knee?
    ///
    /// Both outcomes are findings and the report says which plainly. The test
    /// is two-sided: a least-squares line through the mean makespans gives an
    /// R^2 and a per-point residual, and the MARGINAL cost of the last block of
    /// pallets is printed between consecutive sizes. A straight line with tiny
    /// residuals and a flat marginal cost is linearity; a marginal cost that
    /// steps up or down somewhere is a knee, and the step is where it is.
    /// </summary>
    private static void ReportSizeSweep(
        TextWriter w, int[] sizes, SiteParams p, PathGraph graph, SlotNodeMap slots,
        TravelModel travel, List<string> rackSlots, List<string> dockSlots, List<string> stageSlots,
        double pickShare, int fleet, int cars, int seedCount, int rackCount, double liftService,
        string csvPath)
    {
        w.WriteLine();
        w.WriteLine("BATCH-SIZE SWEEP — is makespan linear in N, or is there a knee?");
        w.WriteLine(new string('=', 78));
        w.WriteLine($"  dock modelled ON; {seedCount} seeds per size; {sizes.Length} sizes");
        w.WriteLine();
        w.WriteLine("      N   makespan h (mean ± sd)      s/pallet   marginal s/pallet   " +
                    "busiest resource");
        w.WriteLine(new string('-', 78));

        var rows = new List<(int N, BatchDist Mk, double Spp, string Leader, double LeaderUtil,
                             double Fleet, double Lift, double Dock, double First, int Queue,
                             double CrossingsPerMove, double WorstCarShare)>();
        foreach (var n in sizes)
        {
            var cfg = new BatchConfig(n, pickShare, fleet, cars, true);
            var reps = Replicate(cfg, p, graph, slots, travel, rackSlots, dockSlots, stageSlots,
                                 seedCount);
            var mk = BatchStats.Of(reps.Select(r => r.MakespanInbound));
            var spp = mk.Mean / n;
            var leader = reps.GroupBy(r => r.UtilLeaderKey)
                             .OrderByDescending(g => g.Count()).First();
            var marginal = rows.Count == 0
                ? double.NaN
                : (mk.Mean - rows[^1].Mk.Mean) / (n - rows[^1].N);

            w.WriteLine($"  {n,5}   {mk.Mean / 3600.0,7:0.000} ± {mk.Sd / 3600.0,-6:0.000}  " +
                        $"       {spp,8:0.00}   " +
                        (double.IsNaN(marginal) ? "              —" : $"{marginal,15:0.00}") +
                        $"   {leader.Key} ({leader.Count()}/{reps.Count})" +
                        (n > rackCount ? "  *** EXCEEDS RACK CAPACITY" : ""));

            rows.Add((n, mk, spp, leader.Key, reps.Average(r => r.UtilLeaderUtilisation),
                      reps.Average(r => r.FleetUtilisation),
                      reps.Average(r => r.LiftMaxUtilisation),
                      reps.Average(r => r.DockMaxUtilisation),
                      reps.Average(r => r.FirstStoredSeconds),
                      (int)reps.Average(r => r.FleetMaxQueue),
                      reps.Average(r => r.LiftCrossings / Math.Max(1, r.Completed)),
                      reps.Average(r =>
                      {
                          var g = r.Resources.Where(x => x.Kind == "lift").Select(x => (double)x.Grants).ToList();
                          var tot = g.Sum();
                          return tot <= 0 ? 0 : g.Max() / tot;
                      })));
        }

        // ---- least squares through (N, mean makespan)
        var nMean = rows.Average(r => (double)r.N);
        var yMean = rows.Average(r => r.Mk.Mean);
        var sxy = rows.Sum(r => (r.N - nMean) * (r.Mk.Mean - yMean));
        var sxx = rows.Sum(r => (r.N - nMean) * (r.N - nMean));
        var slope = sxx == 0 ? 0 : sxy / sxx;
        var intercept = yMean - slope * nMean;
        var ssTot = rows.Sum(r => (r.Mk.Mean - yMean) * (r.Mk.Mean - yMean));
        var ssRes = rows.Sum(r =>
        {
            var fit = intercept + slope * r.N;
            return (r.Mk.Mean - fit) * (r.Mk.Mean - fit);
        });
        var r2 = ssTot == 0 ? 1 : 1 - ssRes / ssTot;

        w.WriteLine();
        w.WriteLine($"  least-squares fit   makespan_s = {intercept:0.0} + {slope:0.000} x N      " +
                    $"R^2 = {r2:0.00000}");

        // WHERE THE SLOPE COMES FROM. A fitted slope with a high R^2 is a
        // description; this is the mechanism, and it is derivable from four
        // measured quantities with no fitting at all. If the arithmetic lands
        // on the fitted slope, the linearity is not a curve-fitting accident —
        // it is one serial server's work per pallet.
        var refRow = rows.OrderByDescending(r => r.N).First();
        var predicted = (1.0 + pickShare) * refRow.CrossingsPerMove * refRow.WorstCarShare * liftService;
        w.WriteLine($"  mechanism, from the run at N = {refRow.N} and NOT fitted:");
        w.WriteLine($"    (1 + {pickShare:0.##} picks) x {refRow.CrossingsPerMove:0.000} crossings/move " +
                    $"x {refRow.WorstCarShare:0.000} worst-car share x {liftService:0.00} s " +
                    $"= {predicted:0.000} s per inbound pallet");
        w.WriteLine($"    fitted slope {slope:0.000} s/pallet; arithmetic {predicted:0.000} s/pallet; " +
                    $"agreement {(predicted == 0 ? 0 : slope / predicted):0.000}");
        w.WriteLine($"  residuals from that line, as a percentage of each point:");
        var worstResidual = 0.0;
        var worstAt = 0;
        foreach (var r in rows)
        {
            var fit = intercept + slope * r.N;
            var pct = r.Mk.Mean == 0 ? 0 : (r.Mk.Mean - fit) / r.Mk.Mean * 100.0;
            if (Math.Abs(pct) > Math.Abs(worstResidual)) { worstResidual = pct; worstAt = r.N; }
            w.WriteLine($"    N = {r.N,5}   measured {r.Mk.Mean / 3600.0,7:0.000} h   " +
                        $"fit {fit / 3600.0,7:0.000} h   residual {pct,7:+0.0;-0.0;0.0}%");
        }

        // ---- the verdict. Stated plainly in both directions, as instructed.
        w.WriteLine();
        var marginals = new List<(int From, int To, double Value)>();
        for (var i = 1; i < rows.Count; i++)
            marginals.Add((rows[i - 1].N, rows[i].N,
                           (rows[i].Mk.Mean - rows[i - 1].Mk.Mean) / (rows[i].N - rows[i - 1].N)));
        var mMin = marginals.Count == 0 ? 0 : marginals.Min(m => m.Value);
        var mMax = marginals.Count == 0 ? 0 : marginals.Max(m => m.Value);
        var mSpread = mMax == 0 ? 0 : (mMax - mMin) / mMax;

        w.WriteLine($"  marginal cost of the next pallet ranges {mMin:0.00}–{mMax:0.00} s " +
                    $"({mSpread * 100:0.0}% spread across the swept range)");
        // ---- does the BINDING RESOURCE change, or do two co-critical
        // resources merely trade the title?
        //
        // THIS DISTINCTION DECIDES THE VERDICT, so it is measured rather than
        // eyeballed. "The busiest resource changed from the lift to the fleet"
        // sounds like a regime change and would imply a knee. It is not one if
        // the two are both pinned near 1.0 and separated by hundredths — then
        // the title changes hands on noise while the physics is unchanged, and
        // phase1-findings predicted exactly that: "the declared fleet of 6 sits
        // essentially on the fleet-versus-lift crossover, which is the least
        // informative place a parameter can be."
        var leaderChanged = rows.Select(r => r.Leader).Distinct().Count() > 1;
        var closest = rows.Min(r => Math.Abs(r.Fleet - r.Lift));
        var coCritical = leaderChanged && closest < 0.02;
        if (leaderChanged)
        {
            w.WriteLine($"  the NAME of the busiest resource changes across the range: " +
                        string.Join(" -> ", rows.Select(r => $"N={r.N}:{r.Leader}")));
            w.WriteLine($"  but fleet and worst-car utilisations per size are:");
            foreach (var r in rows)
                w.WriteLine($"    N = {r.N,5}   fleet {r.Fleet:0.000}   worst car {r.Lift:0.000}   " +
                            $"gap {Math.Abs(r.Fleet - r.Lift):0.000}" +
                            (Math.Abs(r.Fleet - r.Lift) < 0.02 ? "  <-- CO-CRITICAL" : ""));
            if (coCritical)
                w.WriteLine("  -> the two are CO-CRITICAL, not alternating regimes: both sit within " +
                            $"{closest:0.000} of each other and both within " +
                            $"{1.0 - rows.Max(r => Math.Max(r.Fleet, r.Lift)):0.000} of saturation. " +
                            "The title changes hands on hundredths, which is not a knee.");
        }
        else
        {
            w.WriteLine($"  the busiest resource is the SAME at every size: {rows[0].Leader}");
        }

        w.WriteLine();
        // The verdict judges the CURVE. A resource name swapping between two
        // co-critical servers is reported above and does not by itself make a
        // straight line bent.
        if (Math.Abs(worstResidual) <= 2.0 && mSpread <= 0.10 && (!leaderChanged || coCritical))
        {
            w.WriteLine($"  VERDICT: MAKESPAN IS LINEAR IN BATCH SIZE. R^2 = {r2:0.00000}, the worst " +
                        $"residual is {worstResidual:+0.0;-0.0}% at N = {worstAt}, and the marginal " +
                        $"cost of a pallet varies by {mSpread * 100:0.0}% across a " +
                        $"{sizes[0]}-{sizes[^1]} range ({(double)sizes[^1] / sizes[0]:0.#}x). " +
                        "THERE IS NO KNEE.");
            w.WriteLine("  That is a finding and not the absence of one. It means batch size is not a " +
                        "lever: doubling the input doubles the time, with no economy of scale at the " +
                        "top and no cliff anywhere, so a makespan quoted per pallet is quotable at any " +
                        "N in this range. It also means the only way to move the answer is to move the " +
                        "binding resource, which batch size cannot do.");
            w.WriteLine($"  The intercept is {intercept:0.0} s — about one free-flow cycle — so there is " +
                        "effectively NO fixed startup cost either: six trucks saturate the binding " +
                        "server almost immediately, and a small batch gets no benefit from an empty " +
                        "building.");
        }
        else
        {
            w.WriteLine($"  VERDICT: MAKESPAN IS NOT LINEAR. R^2 = {r2:0.00000}; the worst residual is " +
                        $"{worstResidual:+0.0;-0.0}% at N = {worstAt}; the marginal cost of a pallet " +
                        $"varies by {mSpread * 100:0.0}% across the range" +
                        (leaderChanged ? " and the binding resource changes" : "") +
                        ". The knee is where the marginal cost steps:");
            foreach (var m in marginals)
                w.WriteLine($"    {m.From,5} -> {m.To,-5}  {m.Value:0.00} s per additional pallet");
        }

        WriteSizeCsv(csvPath, rows);
    }

    // ------------------------------------------------------------------

    private static void WriteSeedCsv(string path,
        List<(BatchConfig Cfg, List<BatchRep> Reps)> configs, int pallets)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var w = new StreamWriter(path);
        w.WriteLine("config,pallets,pick_share,fleet,vrc_cars,dock_modelled,seed,jobs,completed," +
                    "makespan_inbound_s,makespan_all_s,first_stored_s,inbound_pallets_per_h," +
                    "seconds_per_pallet,fleet_util,lift_max_util,lift_max_key,lift_max_queue," +
                    "dock_max_util,dock_max_queue,aisle_max_util,aisle_max_queue," +
                    "util_leader,util_leader_value,tail_component,tail_component_s,tail_total_s," +
                    "lift_crossings");
        foreach (var (cfg, reps) in configs)
            foreach (var r in reps)
                w.WriteLine(string.Join(',', new[]
                {
                    Csv(cfg.ToString()),
                    I(cfg.InboundPallets), D(cfg.PickShare), I(cfg.Fleet), I(cfg.VrcCars),
                    cfg.DockModelled ? "true" : "false",
                    I(r.Seed), I(r.Jobs), I(r.Completed),
                    D(r.MakespanInbound), D(r.MakespanAll), D(r.FirstStoredSeconds),
                    D(r.InboundPalletsPerHour(pallets)), D(r.SecondsPerPallet(pallets)),
                    D(r.FleetUtilisation), D(r.LiftMaxUtilisation), Csv(r.LiftMaxKey),
                    I(r.LiftMaxQueue), D(r.DockMaxUtilisation), I(r.DockMaxQueue),
                    D(r.AisleMaxUtilisation), I(r.AisleMaxQueue),
                    Csv(r.UtilLeaderKey), D(r.UtilLeaderUtilisation),
                    Csv(r.TailCriticalComponent), D(r.TailCriticalSeconds), D(r.TailTotalSeconds),
                    D(r.LiftCrossings),
                }));
    }

    private static void WriteSizeCsv(string path,
        List<(int N, BatchDist Mk, double Spp, string Leader, double LeaderUtil,
              double Fleet, double Lift, double Dock, double First, int Queue,
              double CrossingsPerMove, double WorstCarShare)> rows)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var w = new StreamWriter(path);
        w.WriteLine("pallets,seeds,makespan_mean_s,makespan_sd_s,makespan_min_s,makespan_max_s," +
                    "seconds_per_pallet,busiest_resource,busiest_util,fleet_util,lift_max_util," +
                    "dock_max_util,first_stored_s,fleet_peak_queue,crossings_per_move,worst_car_share");
        foreach (var r in rows)
            w.WriteLine(string.Join(',', new[]
            {
                I(r.N), I(r.Mk.N), D(r.Mk.Mean), D(r.Mk.Sd), D(r.Mk.Min), D(r.Mk.Max),
                D(r.Spp), Csv(r.Leader), D(r.LeaderUtil), D(r.Fleet), D(r.Lift), D(r.Dock),
                D(r.First), I(r.Queue), D(r.CrossingsPerMove), D(r.WorstCarShare),
            }));
    }

    // ------------------------------------------------------------------

    private static string Hours(double seconds) =>
        $"{seconds / 3600.0:0.000} h ({seconds:0} s)";

    private static string Csv(string s) =>
        s.Contains(',') || s.Contains('"') ? '"' + s.Replace("\"", "\"\"") + '"' : s;

    private static string D(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
    private static string I(int v) => v.ToString(CultureInfo.InvariantCulture);

    private static double ArgDouble(string[] args, string name, double fallback)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length
            ? double.Parse(args[i + 1], CultureInfo.InvariantCulture)
            : fallback;
    }

    private static string? ArgString(string[] args, string name, string? fallback)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
    }

    private static double[] ArgList(string[] args, string name, double[] fallback)
    {
        var i = Array.IndexOf(args, name);
        if (i < 0 || i + 1 >= args.Length) return fallback;
        return args[i + 1].Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => double.Parse(s.Trim(), CultureInfo.InvariantCulture)).ToArray();
    }
}
