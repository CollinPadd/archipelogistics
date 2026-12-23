using System.Globalization;
using System.Text;
using Npgsql;

namespace Archipelago.Sim;

// =========================================================================
// STEP E — THE SWEEP. Why this file exists.
//
// Step B measured a realized rate of 53.3 pallets/hour in one eight-hour
// window against a declared mean of 60. Nothing was wrong. That is an 11%
// swing from Poisson variance alone, and it means a single run of a single
// seed CANNOT MEASURE A MEAN — so every number Step C produced from one seed
// at one demand is a sample, not a result, and the project already knew it.
//
// Step C then produced a finding bigger than the step: at the declared
// parameters one VRC car is offered 152.8% of its capacity. A server over
// 100% has no steady state. Its queue grows linearly for as long as the run
// lasts, so its mean wait is a function of the HORIZON and not of the
// building. Running that configuration for 16 hours instead of 8 roughly
// doubles the reported mean wait, and nothing about the site has changed.
//
// This harness therefore does three things, and the third is the point:
//
//   1. Replicates every cell across many SEEDS and reports a distribution —
//      mean, median, p95, min, max and the spread — because a number without
//      a spread is not a result.
//   2. Sweeps a parameter GRID, overriding SiteParams in memory with `with`
//      expressions. params/site-01.json is never written. Every override is
//      logged.
//   3. DETECTS AND LABELS INSTABILITY PER CELL, and refuses to present an
//      unstable cell's waits as if they had converged. Quoting a transient as
//      a steady state is the exact failure this project exists to avoid, and
//      it would be very easy to commit here: an unstable cell produces large,
//      tidy-looking, highly reproducible numbers.
//
// NOTHING IN HERE WRITES TO THE DATABASE. It opens one transaction, issues
// SELECTs for the path graph and the slot master, and rolls back. The
// measurement is a property of the parameters, not of any stored row, so a
// sweep that left rows behind would be changing the thing it measures.
// =========================================================================

/// <summary>One point in the parameter grid. Equality is structural, which is what makes it a key.</summary>
internal sealed record Cell(
    double DemandPalletsPerHour,
    int ForkliftCount,
    int VrcCars,
    double ForkliftSpeedMetresPerSecond,
    double PalletsPerDoorHour)
{
    public string Label =>
        $"d={DemandPalletsPerHour,5:0.#} f={ForkliftCount,2} vrc={VrcCars} " +
        $"v={ForkliftSpeedMetresPerSecond:0.0} pph={PalletsPerDoorHour:0.#}";
}

/// <summary>
/// One seed's run inside one cell.
///
/// Both the offered-load ratios and the drift slope are carried per
/// replication rather than only per cell, because instability is a property of
/// a RUN: at a demand near saturation some seeds tip over and some do not, and
/// a cell that is unstable for 6 of 24 seeds is a different statement from one
/// that is unstable for all 24. Averaging the flag away would hide exactly
/// that.
/// </summary>
internal sealed record Rep(
    int Seed,
    int Trips,
    int LiftTrips,
    int Completed,
    double RealizedInboundPerHour,
    // The OUTBOUND stream, measured rather than assumed, because it is the
    // reason the demand axis does not mean what it looks like it means.
    // demand.outbound_orders_per_hour is 8, at 3 lines of 2 pallets, so 48
    // pallets/hour of pick traffic crosses the same lifts as the inbound
    // putaways — and unless --scale-outbound is passed it stays at 48 while
    // inbound_pallets_per_hour is swept. A cell labelled "d=10" therefore
    // offers 58 pallets/hour to the lifts, not 10, and a reader who is not
    // told that will read the demand axis as total site load.
    double RealizedOutboundPerHour,
    int LiftTraversals,
    // The worst car's share of all lift traversals. The Step C finding is
    // DISTRIBUTIONAL — the aggregate lift capacity is adequate and one car
    // still saturates — so the share is the number that converts an aggregate
    // ceiling into the throughput the site can actually reach.
    double WorstCarShare,
    double MeanTaskSeconds,
    double MedianTaskSeconds,
    double P95TaskSeconds,
    double MaxTaskSeconds,
    double MeanCycleSeconds,
    double LiftWaitPerTrip,
    double AisleWaitPerTrip,
    double DockWaitPerTrip,
    double TruckWaitPerTrip,
    double RhoLiftMax,
    string RhoLiftMaxKey,
    double RhoDockMax,
    double RhoAisleMax,
    double RhoFleet,
    double DrainHours,
    double DriftSecondsPerHour)
{
    /// <summary>
    /// STRUCTURAL instability: some single server is offered at least as much
    /// work as it can do.
    ///
    /// Computed from the OFFERED load — how many times the generated workload
    /// traverses each server — and never from how many times the server
    /// actually ran. That distinction is the whole correctness of this
    /// detector. With a bounded fleet of 6 trucks at most 6 pallets can be in
    /// flight, so at most 6 jobs can ever be queued at a lift; a saturated lift
    /// then shows a SHORT queue and a completion count capped by throughput,
    /// and a ratio computed from completions can never exceed 1.0 no matter how
    /// oversubscribed the machine is. The queue that actually grows without
    /// bound in that world is the fleet's. Measuring offered load instead makes
    /// the detector independent of where the back-pressure happens to pile up.
    /// </summary>
    public bool UnstableCapacity => RhoMax >= 1.0;

    public double RhoMax => Math.Max(Math.Max(RhoLiftMax, RhoDockMax),
                                     Math.Max(RhoAisleMax, RhoFleet));

    /// <summary>
    /// EMPIRICAL instability: the queue was still growing when the run ended.
    ///
    /// The slope of per-trip cycle time against arrival time. In a stable
    /// system this is ~0 after warm-up — a pallet arriving in hour 7 waits
    /// about as long as one arriving in hour 1. In an oversubscribed one the
    /// queue is a ramp, so the slope is large and positive and the mean is
    /// simply the ramp's midpoint, which is an artefact of where the run was
    /// stopped.
    ///
    /// The threshold is self-scaling rather than a magic constant: the drift
    /// accumulated across the horizon is compared against the mean itself. If
    /// the trend over the run exceeds the mean, the mean IS the trend.
    /// </summary>
    public bool DriftExceedsMean(double hours) =>
        MeanCycleSeconds > 0 && DriftSecondsPerHour * hours > MeanCycleSeconds;

    /// <summary>
    /// The queue had not drained when the arrival window closed. Weaker than
    /// the other two and reported for cross-checking, not for classification:
    /// a stable system with a long mean wait also overruns a little.
    /// </summary>
    public bool Overran(double hours) => DrainHours > hours * 1.25;
}

/// <summary>
/// One cell's results across every seed. Holds the reps rather than
/// pre-aggregated numbers, so a question the summary did not anticipate can be
/// answered without rerunning.
/// </summary>
internal sealed class CellResult
{
    public required Cell Cell { get; init; }
    public required List<Rep> Reps { get; init; }
    public required double Hours { get; init; }

    public int UnstableCapacitySeeds => Reps.Count(r => r.UnstableCapacity);
    public int DriftSeeds => Reps.Count(r => r.DriftExceedsMean(Hours));

    /// <summary>
    /// The verdict a reader is allowed to act on.
    ///
    /// UNSTABLE as soon as ANY seed is structurally oversubscribed, not when a
    /// majority is. A cell where 3 of 24 seeds tip over is a cell whose mean
    /// wait is partly made of transients, and averaging it with the 21 that did
    /// not converge is how a horizon-dependent number gets quoted as a
    /// steady-state one.
    /// </summary>
    public string Stability =>
        UnstableCapacitySeeds == Reps.Count ? "UNSTABLE"
        : UnstableCapacitySeeds > 0 ? "UNSTABLE-PARTIAL"
        : DriftSeeds > 0 ? "DRIFTING"
        : "stable";

    public bool IsStable => Stability == "stable";

    /// <summary>
    /// Which resource class absorbs the most waiting per trip. Only meaningful
    /// for a stable cell; in an unstable one the answer is "whichever one is
    /// oversubscribed", and the magnitude is a property of the horizon.
    /// </summary>
    public string BindingResource
    {
        get
        {
            var pairs = new (string Name, double Wait)[]
            {
                ("lift", Stats.Mean(Reps.Select(r => r.LiftWaitPerTrip))),
                ("dock", Stats.Mean(Reps.Select(r => r.DockWaitPerTrip))),
                ("aisle", Stats.Mean(Reps.Select(r => r.AisleWaitPerTrip))),
                ("fleet", Stats.Mean(Reps.Select(r => r.TruckWaitPerTrip))),
            };
            var best = pairs.MaxBy(x => x.Wait);
            return best.Wait <= 1e-9 ? "none" : best.Name;
        }
    }

    public Dist Lift => Dist.Of(Reps.Select(r => r.LiftWaitPerTrip));
    public Dist Dock => Dist.Of(Reps.Select(r => r.DockWaitPerTrip));
    public Dist Aisle => Dist.Of(Reps.Select(r => r.AisleWaitPerTrip));
    public Dist Truck => Dist.Of(Reps.Select(r => r.TruckWaitPerTrip));
    public Dist Task => Dist.Of(Reps.Select(r => r.MeanTaskSeconds));
    public Dist Cycle => Dist.Of(Reps.Select(r => r.MeanCycleSeconds));
    public Dist Realized => Dist.Of(Reps.Select(r => r.RealizedInboundPerHour));
    public Dist Drain => Dist.Of(Reps.Select(r => r.DrainHours));
    public Dist RhoLift => Dist.Of(Reps.Select(r => r.RhoLiftMax));
    public Dist RhoDock => Dist.Of(Reps.Select(r => r.RhoDockMax));
    public Dist RhoAisle => Dist.Of(Reps.Select(r => r.RhoAisleMax));
    public Dist RhoFleet => Dist.Of(Reps.Select(r => r.RhoFleet));
    public Dist Drift => Dist.Of(Reps.Select(r => r.DriftSecondsPerHour));
}

/// <summary>
/// A distribution, which is the only form in which this harness reports a
/// number. Carrying the spread beside the mean is not a nicety: Step B's 11%
/// swing came from variance alone, so a mean with no spread beside it cannot
/// be distinguished from noise.
/// </summary>
internal readonly record struct Dist(
    int N, double Mean, double Median, double P95, double Min, double Max, double Sd)
{
    public static Dist Of(IEnumerable<double> values)
    {
        var a = values.ToArray();
        if (a.Length == 0) return new Dist(0, 0, 0, 0, 0, 0, 0);
        Array.Sort(a);
        var mean = a.Average();
        // Sample standard deviation (n-1): these are replications drawn from a
        // process, not the whole population of possible runs, and with 20-30
        // seeds the difference between n and n-1 is visible.
        var sd = a.Length < 2 ? 0 : Math.Sqrt(a.Sum(v => (v - mean) * (v - mean)) / (a.Length - 1));
        return new Dist(a.Length, mean, Stats.SortedQuantile(a, 0.50),
                        Stats.SortedQuantile(a, 0.95), a[0], a[^1], sd);
    }

    /// <summary>Coefficient of variation — the spread in units of the mean, which is how big a spread actually reads.</summary>
    public double Cv => Mean == 0 ? 0 : Sd / Mean;

    public string Compact =>
        $"{Mean,9:0.0} +/-{Sd,8:0.0}  [{Min,8:0.0} .. {Max,8:0.0}]  med {Median,8:0.0}  p95 {P95,8:0.0}";
}

internal static class Stats
{
    public static double Mean(IEnumerable<double> v)
    {
        var a = v.ToArray();
        return a.Length == 0 ? 0 : a.Average();
    }

    public static double SortedQuantile(double[] sorted, double q)
    {
        if (sorted.Length == 0) return 0;
        var i = (int)Math.Ceiling(q * sorted.Length) - 1;
        return sorted[Math.Clamp(i, 0, sorted.Length - 1)];
    }

    public static double Quantile(IEnumerable<double> v, double q)
    {
        var a = v.ToArray();
        Array.Sort(a);
        return SortedQuantile(a, q);
    }

    /// <summary>
    /// Least-squares slope of y on x. Used for the drift detector; returns 0
    /// rather than NaN when every x is the same, which happens when a cell
    /// completes one trip.
    /// </summary>
    public static double Slope(IReadOnlyList<double> x, IReadOnlyList<double> y)
    {
        if (x.Count < 2) return 0;
        double mx = x.Average(), my = y.Average(), num = 0, den = 0;
        for (var i = 0; i < x.Count; i++)
        {
            var dx = x[i] - mx;
            num += dx * (y[i] - my);
            den += dx * dx;
        }
        return den <= 1e-12 ? 0 : num / den;
    }
}

/// <summary>
/// The `sweep` subcommand.
/// </summary>
public static class Sweep
{
    public static int Execute(string[] args)
    {
        var hours = ArgDouble(args, "--hours", 8.0);
        var seedCount = (int)ArgDouble(args, "--seeds", 24);
        var demands = ArgList(args, "--demand", new[] { 30.0, 60.0, 90.0, 120.0 });
        var forklifts = ArgList(args, "--forklifts", new[] { 4.0, 6.0, 8.0 }).Select(v => (int)v).ToArray();
        var vrcs = ArgList(args, "--vrcs", new[] { 1.0, 2.0, 3.0 }).Select(v => (int)v).ToArray();
        var speeds = ArgList(args, "--speeds", new[] { 1.6, 2.2, 2.8 });
        var doorRates = ArgList(args, "--door-rates", new[] { 18.0 });
        var label = ArgString(args, "--label", "main")!;
        var quiet = args.Contains("--quiet");

        // The demand axis names inbound_pallets_per_hour, and the outbound
        // stream is a SEPARATE declared parameter. Left alone, it stays at 48
        // pallets/hour at every point on the inbound axis, so the lifts never
        // see less than 48 x the lift-crossing share no matter how far inbound
        // is turned down — and the low end of the axis measures the pick
        // stream, not the demand being swept. --scale-outbound scales the
        // outbound order rate by the same factor as inbound so the axis means
        // "site load". Both readings are legitimate and they answer different
        // questions, so neither is the default's secret: the run prints which
        // one it used.
        var scaleOutbound = args.Contains("--scale-outbound");

        if (seedCount < 20)
            throw new ArgumentOutOfRangeException(nameof(args), seedCount,
                "at least 20 seeds per cell. Step B measured an 11% swing from Poisson variance " +
                "alone in one 8-hour window; fewer replications than that cannot separate a " +
                "parameter effect from the noise the project has already measured.");

        var paramsPath = SiteParams.DefaultPath();
        var baseParams = SiteParams.Load(paramsPath);
        var site = baseParams.SiteId;

        var outDir = Path.Combine(SiteParams.RepoRoot(), "out", site);
        Directory.CreateDirectory(outDir);
        var cellCsv = ArgString(args, "--csv", Path.Combine(outDir, $"sweep-{label}-cells.csv"))!;
        var repCsv = ArgString(args, "--seed-csv", Path.Combine(outDir, $"sweep-{label}-seeds.csv"))!;

        using var cx = Db.Open();
        // READ-ONLY, AND ROLLED BACK ANYWAY. The transaction exists so that
        // "the sweep did not write" is enforced by the database rather than by
        // reading this file and believing it.
        using var tx = cx.BeginTransaction();

        var baseGraph = PathGraph.Load(cx, tx, site);
        var rackSlots = TravelRun.LoadSlots(cx, tx, site, "s.zone_id NOT IN ('DOCK','STAGE')");
        var dockSlots = TravelRun.LoadSlots(cx, tx, site, "s.zone_id = 'DOCK'");
        var stageSlots = TravelRun.LoadSlots(cx, tx, site, "s.zone_id = 'STAGE'");

        var liftService = LiftServiceSeconds(baseGraph);

        var w = Console.Out;
        w.WriteLine($"archipelago sweep '{label}' — Step E, distributions not single numbers");
        w.WriteLine(new string('=', 100));
        w.WriteLine($"params file        {paramsPath}   (READ ONLY — every override below is in memory)");
        w.WriteLine($"site               {site}   graph {baseGraph.NodeCount} nodes / " +
                    $"{baseGraph.EdgeCount} edges / {baseGraph.VrcCars} VRC cars as built");
        w.WriteLine($"slot pools         {rackSlots.Count} rack, {dockSlots.Count} dock, {stageSlots.Count} staging");
        w.WriteLine($"horizon            {hours:0.#} h arrival window per replication");
        w.WriteLine($"seeds per cell     {seedCount}, consecutive from the declared run_seed {baseParams.RunSeed}");
        w.WriteLine($"lift service       {liftService:0.00} s/pallet from loc.path_edge.capacity_per_hour " +
                    $"= {3600.0 / liftService:0.00} pallets/h per car");
        w.WriteLine();

        // ---------------------------------------------------------------
        // EVERY OVERRIDE, LOGGED. The declared value is printed beside the
        // swept values so a reader can see which cell is the real building and
        // which cells are hypotheses. Four of the five axes override an
        // ASSUMPTION; none of them edits the file.
        w.WriteLine("parameter overrides applied in memory via `SiteParams with` — params/site-01.json UNCHANGED");
        w.WriteLine(new string('-', 100));
        LogAxis(w, "demand.inbound_pallets_per_hour", baseParams.InboundPalletsPerHour, demands, "ASSUMPTION");
        LogAxis(w, "material_handling.forklift_count", baseParams.ForkliftCount,
                forklifts.Select(v => (double)v), "ASSUMPTION");
        LogAxis(w, "inter_floor_transport.vertical_reciprocating_conveyors", baseParams.VrcCount,
                vrcs.Select(v => (double)v), "declared; 1 and 3 are SYNTHESISED graphs, see PathGraph.WithVrcCars");
        LogAxis(w, "material_handling.forklift_speed_m_s", baseParams.ForkliftSpeedMetresPerSecond,
                speeds, "standard (2.0-2.5 m/s)");
        LogAxis(w, "dock.pallets_per_door_hour", baseParams.PalletsPerDoorHour, doorRates, "ASSUMPTION");
        w.WriteLine($"  dock.dock_doors                                 = {baseParams.DockDoors} (not swept) " +
                    $"-> declared ceiling {baseParams.DockCapacityPerHour:0.#} pallets/h");
        w.WriteLine($"  demand.outbound_orders_per_hour                 = {baseParams.OutboundOrdersPerHour,8:0.###} " +
                    $"x {baseParams.LinesPerOutboundOrder} lines x {baseParams.PalletsPerOutboundLine} pallets = " +
                    $"{baseParams.OutboundOrdersPerHour * baseParams.LinesPerOutboundOrder * baseParams.PalletsPerOutboundLine:0.#} pallets/h of pick traffic");
        w.WriteLine(scaleOutbound
            ? "                                                    SCALED with the inbound axis (--scale-outbound): the demand axis is total site load"
            : "                                                    HELD CONSTANT at the declared value: the demand axis is INBOUND ONLY, and the lifts never see less than this");
        w.WriteLine();
        w.WriteLine("  MODEL CHANGE, declared: the dock is a QUEUE in this harness and was not one in Step C.");
        w.WriteLine("  Each door is a FIFO server at 3600/pallets_per_door_hour s per pallet, held before a");
        w.WriteLine("  forklift is requested. pallets_per_door_hour's own basis is \"forklift cycle to staging\",");
        w.WriteLine("  which this model ALSO charges as pick/travel/drop, so dock waits here are an UPPER BOUND.");
        w.WriteLine("  That is the safe direction: it can only make the dock bind sooner than it really would.");
        w.WriteLine();

        // ---------------------------------------------------------------
        var cells = new List<CellResult>();
        var started = DateTime.UtcNow;

        foreach (var vrc in vrcs)
        {
            // One graph per car count, reused across every other axis: the
            // Dijkstra cache is per instance, and rebuilding it per cell would
            // dominate the run time without changing a single route.
            var graph = baseGraph.WithVrcCars(vrc);
            var slotMap = SlotNodeMap.Load(cx, tx, site, graph);

            foreach (var speed in speeds)
            {
                // Speed changes edge hold times and therefore free-flow
                // duration, so the travel model is rebuilt here and the
                // workload below it.
                var speedParams = baseParams with { ForkliftSpeedMetresPerSecond = speed };
                var travel = new TravelModel(speedParams);

                foreach (var demand in demands)
                {
                    for (var s = 0; s < seedCount; s++)
                    {
                        var seed = baseParams.RunSeed + s;
                        var p = speedParams with
                        {
                            InboundPalletsPerHour = demand,
                            RunSeed = seed,
                            OutboundOrdersPerHour = scaleOutbound
                                ? baseParams.OutboundOrdersPerHour * demand / baseParams.InboundPalletsPerHour
                                : baseParams.OutboundOrdersPerHour,
                        };
                        var schedule = new DemandSchedule(p, hours);

                        // Built ONCE per (vrc, speed, demand, seed) and handed
                        // to every fleet size and door rate. Re-rolling it per
                        // cell would make two cells two different experiments
                        // and any difference between them unattributable.
                        var workload = TravelRun.BuildWorkload(
                            p, schedule, graph, slotMap, travel,
                            rackSlots, dockSlots, stageSlots, balanceTies: false);

                        foreach (var fleet in forklifts)
                        {
                            foreach (var pph in doorRates)
                            {
                                var cell = new Cell(demand, fleet, vrc, speed, pph);
                                var cellParams = p with
                                {
                                    ForkliftCount = fleet,
                                    PalletsPerDoorHour = pph,
                                    VrcCount = vrc,
                                };
                                var rep = RunOne(cell, cellParams, travel, workload, hours, liftService);
                                Accumulate(cells, cell, rep, hours);
                            }
                        }
                    }
                }
            }
        }

        var elapsed = (DateTime.UtcNow - started).TotalSeconds;
        var totalRuns = cells.Sum(c => c.Reps.Count);
        w.WriteLine($"{cells.Count} cells x {seedCount} seeds = {totalRuns} replications in {elapsed:0.0} s");
        w.WriteLine();

        if (!quiet) ReportCells(w, cells, hours);
        ReportStabilityLedger(w, cells, hours);
        ReportCrossovers(w, cells, baseParams, liftService, hours);

        WriteCellCsv(cellCsv, cells, hours, label);
        WriteRepCsv(repCsv, cells, label);
        w.WriteLine($"per-cell CSV       {cellCsv}");
        w.WriteLine($"per-seed CSV       {repCsv}");

        // ---------------------------------------------------------------
        tx.Rollback();
        w.WriteLine();
        w.WriteLine("ROLLED BACK. The sweep issued SELECTs only; the rollback is belt and braces.");
        return 0;
    }

    // ------------------------------------------------------------------
    // One replication.

    /// <summary>
    /// Runs one (cell, seed) and reduces it to a <see cref="Rep"/>.
    ///
    /// liftPerCar: TRUE, and this is a modelling commitment, not a flag left on
    /// by accident. loc.path_edge holds four vrc_lift rows — two per car, one
    /// per floor transition — and treating them as four independent servers
    /// lets one physical car lift a pallet from floor 1 to 2 and another from
    /// 2 to 3 at the same instant, which a single car cannot do. Step C ran
    /// both readings; the 152.8% oversubscription that makes this whole
    /// harness necessary is the per-car reading, and the per-car reading is
    /// the one that matches the machine.
    /// </summary>
    private static Rep RunOne(Cell cell, SiteParams p, TravelModel travel,
                              List<Job> workload, double hours, double liftService)
    {
        var horizon = hours * 3600.0;
        var dockService = p.DockServiceSeconds;

        // ---- offered load, computed from the WORKLOAD and not from the run.
        // See Rep.UnstableCapacity for why this distinction decides whether
        // the instability detector works at all.
        var liftOffered = new Dictionary<string, int>(StringComparer.Ordinal);
        var dockOffered = new Dictionary<string, int>(StringComparer.Ordinal);
        var aisleOffered = new Dictionary<string, double>(StringComparer.Ordinal);
        var truckSecondsDemanded = 0.0;

        foreach (var j in workload)
        {
            truckSecondsDemanded += j.FreeFlowSeconds;
            if (j.DockDoorSlot is not null)
                dockOffered[j.DockDoorSlot] = dockOffered.GetValueOrDefault(j.DockDoorSlot) + 1;
            foreach (var e in j.Path)
            {
                if (TravelModel.IsLift(e))
                {
                    var car = "VRC" + e.FromNode[^1];
                    liftOffered[car] = liftOffered.GetValueOrDefault(car) + 1;
                }
                else if (travel.IsExclusiveAisle(e))
                {
                    aisleOffered[e.SegmentKey] =
                        aisleOffered.GetValueOrDefault(e.SegmentKey) + travel.HoldSeconds(e);
                }
            }
        }

        var rhoLiftMax = 0.0;
        var rhoLiftKey = "none";
        foreach (var (car, n) in liftOffered)
        {
            var rho = n * liftService / horizon;
            if (rho > rhoLiftMax) { rhoLiftMax = rho; rhoLiftKey = car; }
        }
        var liftTraversals = liftOffered.Values.Sum();
        var worstCarShare = liftTraversals == 0 ? 0 : (double)liftOffered.Values.Max() / liftTraversals;
        var rhoDockMax = dockService <= 0 || dockOffered.Count == 0
            ? 0
            : dockOffered.Values.Max() * dockService / horizon;
        var rhoAisleMax = aisleOffered.Count == 0 ? 0 : aisleOffered.Values.Max() / horizon;
        // Free-flow seconds is the IRREDUCIBLE truck time per trip (handling +
        // travel + lift service), so this is a LOWER bound on fleet load: a
        // truck that waits at a lift is still held, and that waiting is not
        // counted here. An understated fleet load can only make the fleet look
        // less like the binding constraint than it is, which is the direction
        // that does not manufacture a finding.
        var rhoFleet = p.ForkliftCount <= 0 ? 0 : truckSecondsDemanded / (p.ForkliftCount * horizon);

        // ---- the run itself
        var sch = TravelRun.Run(workload, travel, p.ForkliftCount, perCar: true,
                                dockServiceSeconds: dockService);
        var done = sch.Completed;

        var taskSeconds = done.Select(j => j.TaskSeconds).ToArray();
        Array.Sort(taskSeconds);

        // ---- drift: cycle time against arrival time, in hours
        var xs = done.Select(j => j.ArrivedAt / 3600.0).ToList();
        var ys = done.Select(j => j.CycleSeconds).ToList();

        var inboundPallets = workload.Count(j => j.RefType == "inbound");

        return new Rep(
            Seed: p.RunSeed,
            Trips: workload.Count,
            LiftTrips: workload.Count(j => j.Path.Any(TravelModel.IsLift)),
            Completed: done.Count,
            RealizedInboundPerHour: inboundPallets / hours,
            RealizedOutboundPerHour: (workload.Count - inboundPallets) / hours,
            LiftTraversals: liftTraversals,
            WorstCarShare: worstCarShare,
            MeanTaskSeconds: taskSeconds.Length == 0 ? 0 : taskSeconds.Average(),
            MedianTaskSeconds: Stats.SortedQuantile(taskSeconds, 0.50),
            P95TaskSeconds: Stats.SortedQuantile(taskSeconds, 0.95),
            MaxTaskSeconds: taskSeconds.Length == 0 ? 0 : taskSeconds[^1],
            MeanCycleSeconds: done.Count == 0 ? 0 : done.Average(j => j.CycleSeconds),
            LiftWaitPerTrip: done.Count == 0 ? 0 : done.Sum(j => j.LiftWait) / done.Count,
            AisleWaitPerTrip: done.Count == 0 ? 0 : done.Sum(j => j.AisleWait) / done.Count,
            DockWaitPerTrip: done.Count == 0 ? 0 : done.Sum(j => j.DockWait) / done.Count,
            TruckWaitPerTrip: done.Count == 0 ? 0 : done.Sum(j => j.TruckWait) / done.Count,
            RhoLiftMax: rhoLiftMax,
            RhoLiftMaxKey: rhoLiftKey,
            RhoDockMax: rhoDockMax,
            RhoAisleMax: rhoAisleMax,
            RhoFleet: rhoFleet,
            DrainHours: done.Count == 0 ? 0 : done.Max(j => j.FinishedAt) / 3600.0,
            DriftSecondsPerHour: Stats.Slope(xs, ys));
    }

    private static void Accumulate(List<CellResult> cells, Cell cell, Rep rep, double hours)
    {
        var existing = cells.FirstOrDefault(c => c.Cell == cell);
        if (existing is null)
        {
            cells.Add(new CellResult { Cell = cell, Reps = new List<Rep> { rep }, Hours = hours });
            return;
        }
        existing.Reps.Add(rep);
    }

    private static double LiftServiceSeconds(PathGraph g)
    {
        var lifts = g.AllEdges.Where(TravelModel.IsLift).ToList();
        if (lifts.Count == 0)
            throw new InvalidOperationException("no vrc_lift edges; there is no inter-floor model to sweep");
        var caps = lifts.Select(e => e.CapacityPerHour ?? throw new InvalidOperationException(
            $"vrc_lift {e.FromNode}->{e.ToNode} has NULL capacity_per_hour; " +
            "the service time cannot be derived and must not be assumed")).Distinct().ToList();
        if (caps.Count != 1)
            throw new InvalidOperationException(
                "the vrc_lift edges no longer share one capacity_per_hour; a single service time " +
                "would average two different machines");
        return 3600.0 / caps[0];
    }

    // ------------------------------------------------------------------
    // Reporting.

    private static void ReportCells(TextWriter w, List<CellResult> cells, double hours)
    {
        w.WriteLine("PER-CELL DISTRIBUTIONS ACROSS SEEDS — seconds of wait per trip");
        w.WriteLine("Each number is mean +/- sample sd over the seeds, with [min .. max].");
        w.WriteLine("A cell marked UNSTABLE has at least one seed where some server is offered >= 100% of");
        w.WriteLine("its capacity. Its waits are NOT steady-state values and are shown in parentheses as a");
        w.WriteLine("reminder that they scale with the horizon, not with the building.");
        w.WriteLine(new string('-', 100));
        w.WriteLine($"{"cell",-34} {"stability",-17} {"bind",-6} " +
                    $"{"lift s",9} {"+/- sd",7} {"dock s",9} {"aisle s",8} {"fleet s",9} " +
                    $"{"rho_max",8} {"drain h",8}");
        w.WriteLine(new string('-', 100));

        foreach (var c in cells
                     .OrderBy(c => c.Cell.VrcCars)
                     .ThenBy(c => c.Cell.ForkliftSpeedMetresPerSecond)
                     .ThenBy(c => c.Cell.ForkliftCount)
                     .ThenBy(c => c.Cell.DemandPalletsPerHour))
        {
            var lift = c.Lift;
            var open = c.IsStable ? ' ' : '(';
            var close = c.IsStable ? ' ' : ')';
            w.WriteLine($"{c.Cell.Label,-34} {c.Stability,-17} {c.BindingResource,-6} " +
                        $"{open}{lift.Mean,8:0.0}{close}{lift.Sd,7:0.0} " +
                        $"{c.Dock.Mean,9:0.0} {c.Aisle.Mean,8:0.00} {c.Truck.Mean,9:0.0} " +
                        $"{c.RhoMaxMean(),8:0.000} {c.Drain.Mean,8:0.00}");
        }
        w.WriteLine();
        _ = hours;
    }

    /// <summary>
    /// The instability ledger. Printed separately and before any crossover,
    /// because a crossover computed across unstable cells is a crossover
    /// between two horizon artefacts.
    /// </summary>
    private static void ReportStabilityLedger(TextWriter w, List<CellResult> cells, double hours)
    {
        var unstable = cells.Where(c => c.UnstableCapacitySeeds > 0).ToList();
        var drifting = cells.Where(c => c.UnstableCapacitySeeds == 0 && c.DriftSeeds > 0).ToList();
        var stable = cells.Where(c => c.IsStable).ToList();

        w.WriteLine("STABILITY LEDGER — which cells may have their waits quoted at all");
        w.WriteLine(new string('-', 100));
        w.WriteLine($"  stable (every seed converged)         {stable.Count,4} of {cells.Count}");
        w.WriteLine($"  DRIFTING (no server over 100%, but    {drifting.Count,4} of {cells.Count}");
        w.WriteLine("           the queue was still growing)");
        w.WriteLine($"  UNSTABLE (a server offered >= 100%)   {unstable.Count,4} of {cells.Count}");
        w.WriteLine();
        w.WriteLine("  Detector 1, structural: offered traversals x service time / horizon, per server,");
        w.WriteLine("  computed from the generated workload so a bounded fleet cannot mask it.");
        w.WriteLine("  Detector 2, empirical: least-squares slope of cycle time against arrival time.");
        w.WriteLine($"  A cell drifts when that slope x {hours:0.#} h exceeds the mean cycle time itself.");
        w.WriteLine();

        if (unstable.Count > 0)
        {
            w.WriteLine("  the oversubscribed cells, and what is oversubscribed in them:");
            foreach (var c in unstable
                         .OrderByDescending(c => c.RhoMaxMean())
                         .Take(16))
            {
                var worst = Worst(c);
                w.WriteLine($"    {c.Cell.Label,-34} {c.Stability,-17} worst rho {c.RhoMaxMean(),6:0.000} " +
                            $"on {worst,-6} seeds affected {c.UnstableCapacitySeeds}/{c.Reps.Count}  " +
                            $"drift {c.Drift.Mean,8:0.0} s per simulated hour  drain {c.Drain.Mean,6:0.0} h");
            }
            if (unstable.Count > 16) w.WriteLine($"    ... and {unstable.Count - 16} more; see the CSV");
            w.WriteLine();
        }

        // The headline check: is the DECLARED configuration one of them?
        w.WriteLine("  THE DECLARED CONFIGURATION, checked explicitly:");
        var declared = cells.FirstOrDefault(c =>
            Math.Abs(c.Cell.DemandPalletsPerHour - 60) < 1e-9 &&
            c.Cell.ForkliftCount == 6 && c.Cell.VrcCars == 2 &&
            Math.Abs(c.Cell.ForkliftSpeedMetresPerSecond - 2.2) < 1e-9 &&
            Math.Abs(c.Cell.PalletsPerDoorHour - 18) < 1e-9);
        if (declared is null)
            w.WriteLine("    not in this grid (d=60 f=6 vrc=2 v=2.2 pph=18 was not swept)");
        else
        {
            w.WriteLine($"    {declared.Cell.Label}  ->  {declared.Stability}");
            w.WriteLine($"    worst offered load {declared.RhoMaxMean():0.000} on {Worst(declared)} " +
                        $"({declared.UnstableCapacitySeeds}/{declared.Reps.Count} seeds oversubscribed)");
            w.WriteLine($"    lift wait/trip {declared.Lift.Compact}");
            w.WriteLine($"    drift {declared.Drift.Mean:0.0} s of cycle time per simulated hour of arrival; " +
                        $"drain {declared.Drain.Mean:0.0} h against a {hours:0.#} h window");
            w.WriteLine("    => these waits are a function of the horizon. They are not a steady state and");
            w.WriteLine("       must not be quoted as the site's performance.");
        }
        w.WriteLine();
    }

    private static string Worst(CellResult c)
    {
        var pairs = new (string Name, double Rho)[]
        {
            ("lift", c.RhoLift.Mean), ("dock", c.RhoDock.Mean),
            ("aisle", c.RhoAisle.Mean), ("fleet", c.RhoFleet.Mean),
        };
        return pairs.MaxBy(x => x.Rho).Name;
    }

    /// <summary>
    /// THE CROSSOVERS. This is what the task is actually for: the project's
    /// standing claim is that the site is "balanced within a factor of 1.4 at a
    /// number nobody has measured", and this section measures the numbers.
    ///
    /// Two kinds of answer are reported for each, deliberately:
    ///
    ///   * CAPACITY crossover — closed form, from the capacity rows and the
    ///     measured fraction of trips that actually cross a lift. Exact, and
    ///     independent of horizon, seed and queueing.
    ///   * WAIT crossover — where the swept grid shows one resource absorbing
    ///     more waiting per trip than another. Bracketed between adjacent grid
    ///     points and linearly interpolated inside the bracket, and labelled as
    ///     interpolated, because a crossover reported to three figures from a
    ///     grid of four points is a false precision.
    ///
    /// When the two disagree, the capacity form is the one to trust and the
    /// disagreement is the finding.
    /// </summary>
    private static void ReportCrossovers(TextWriter w, List<CellResult> cells,
                                         SiteParams p, double liftService, double hours)
    {
        w.WriteLine("CROSSOVER POINTS");
        w.WriteLine(new string('=', 100));

        var liftFraction = Stats.Mean(cells.Select(c =>
            c.Reps.Count == 0 ? 0 : c.Reps.Average(r => (double)r.LiftTrips / Math.Max(1, r.Trips))));
        // TRAVERSALS per trip, not the fraction of trips that touch a lift.
        // This is the correction described below and it is 1.5x the number the
        // project has been using.
        var traversalsPerTrip = Stats.Mean(cells.Select(c =>
            c.Reps.Count == 0 ? 0 : c.Reps.Average(r => (double)r.LiftTraversals / Math.Max(1, r.Trips))));
        var perCar = 3600.0 / liftService;

        w.WriteLine("1. THE DOCK AGAINST THE LIFTS — and a correction to the standing claim");
        w.WriteLine(new string('-', 100));
        w.WriteLine($"   fraction of trips that touch a lift at all        {liftFraction,6:0.000}");
        w.WriteLine($"   LIFT TRAVERSALS PER TRIP                          {traversalsPerTrip,6:0.000}  " +
                    "<-- this is what consumes a car");
        w.WriteLine($"   one VRC car                                       {perCar,6:0.00} traversals/h " +
                    "(loc.path_edge.capacity_per_hour)");
        w.WriteLine($"   dock, as declared                                 {p.DockDoors} doors x " +
                    $"{p.PalletsPerDoorHour:0.#} = {p.DockCapacityPerHour:0.#} inbound pallets/h");
        w.WriteLine();
        w.WriteLine("   THE CORRECTION. The project's 1.41x figure is built on \"67% of positions are above");
        w.WriteLine("   the ground floor\", i.e. 0.667 lift moves per pallet. That counts a floor-3 pallet as");
        w.WriteLine("   ONE lift move. It is TWO: F1->F2 and then F2->F3, and loc.path_edge has four separate");
        w.WriteLine("   vrc_lift rows precisely because of that. loc.slot holds 864 rack positions on each of");
        w.WriteLine("   three floors, so the average is (0 + 1 + 2)/3 = 1.000 traversals per pallet, and the");
        w.WriteLine($"   workload measures {traversalsPerTrip:0.000}. The lift demand per pallet is therefore " +
                    $"{traversalsPerTrip / liftFraction:0.00}x");
        w.WriteLine("   what has been assumed, and every lift-vs-dock number derived from 0.667 is too kind");
        w.WriteLine("   to the lifts by that factor. Both readings are printed below so the gap is visible.");
        w.WriteLine();
        foreach (var cars in cells.Select(c => c.Cell.VrcCars).Distinct().OrderBy(v => v))
        {
            var liftCap = cars * perCar;
            // In TOTAL pallets/h: a car is consumed by traversals, and the
            // workload generates traversalsPerTrip of them per pallet moved.
            var liftCeilingCorrect = liftCap / traversalsPerTrip;
            var liftCeilingReadme = liftCap / liftFraction;
            var dockCeiling = p.DockCapacityPerHour;
            w.WriteLine($"   {cars} car(s)  lift ceiling {liftCeilingCorrect,6:0.0} total pallets/h " +
                        $"(the 0.667 reading would say {liftCeilingReadme,6:0.0})");
            w.WriteLine($"             balance factor dock:lift = " +
                        $"{dockCeiling / liftCeilingCorrect,5:0.000}x  " +
                        $"(the 0.667 reading would say {dockCeiling / liftCeilingReadme,5:0.000}x)");
            w.WriteLine($"             binding resource flips at pallets_per_door_hour = " +
                        $"{liftCeilingCorrect / p.DockDoors,5:0.00}   " +
                        $"(the 0.667 reading would say {liftCeilingReadme / p.DockDoors,5:0.00})   " +
                        $"declared {p.PalletsPerDoorHour:0.#} -> " +
                        $"{(p.PalletsPerDoorHour > liftCeilingCorrect / p.DockDoors ? "LIFTS bind" : "DOCK binds")}");
        }
        w.WriteLine();

        // ---------------------------------------------------------------
        // The same question asked two ways the closed form above does not
        // answer, both of which change the number materially.
        var outbound = Stats.Mean(cells.Select(c => c.Realized.Mean > 0
            ? Stats.Mean(c.Reps.Select(r => r.RealizedOutboundPerHour))
            : 0));
        w.WriteLine("1a. THE SAME CROSSOVER WITH BOTH STREAMS COUNTED");
        w.WriteLine(new string('-', 100));
        w.WriteLine($"   The dock only handles INBOUND. The lifts handle inbound putaway AND outbound picks,");
        w.WriteLine($"   and the pick stream is {outbound:0.0} pallets/h (from demand.outbound_orders_per_hour = " +
                    $"{p.OutboundOrdersPerHour:0.#} x {p.LinesPerOutboundOrder} lines x " +
                    $"{p.PalletsPerOutboundLine} pallets). Comparing a dock ceiling in inbound pallets/h");
        w.WriteLine("   against a lift ceiling in TOTAL pallets/h — which is what the project's standing");
        w.WriteLine("   1.41x claim does — overstates how much inbound the lifts can absorb.");
        foreach (var cars in cells.Select(c => c.Cell.VrcCars).Distinct().OrderBy(v => v))
        {
            var liftCap = cars * perCar;
            var inboundAtLiftSaturation = liftCap / traversalsPerTrip - outbound;
            // A NEGATIVE answer is not a formatting problem, it is the result:
            // the pick stream on its own already exceeds what the lifts can
            // pass, so there is no inbound rate at all — including zero — at
            // which that configuration has a steady state.
            w.WriteLine(inboundAtLiftSaturation <= 0
                ? $"   {cars} car(s): the PICK STREAM ALONE ({outbound:0.0} pallets/h) exceeds the lift ceiling " +
                  $"({liftCap / traversalsPerTrip:0.0}/h). No inbound rate, including zero, is stable."
                : $"   {cars} car(s): lifts saturate at INBOUND {inboundAtLiftSaturation,6:0.0} pallets/h " +
                  $"with the pick stream running; dock at {p.DockCapacityPerHour:0.#}  " +
                  $"-> {p.DockCapacityPerHour / inboundAtLiftSaturation:0.00}x apart");
        }
        w.WriteLine();

        // ---------------------------------------------------------------
        w.WriteLine("1b. WHAT THE SITE CAN ACTUALLY REACH — the aggregate ceiling is not available");
        w.WriteLine(new string('-', 100));
        var share = Stats.Mean(cells.Select(c => Stats.Mean(c.Reps.Select(r => r.WorstCarShare))));
        w.WriteLine("   The Step C finding is distributional, so the aggregate ceiling is a number the");
        w.WriteLine("   building cannot use: the first car to reach 100% stops the flow while the others");
        w.WriteLine("   are still idle. Measured share of lift traversals taken by the WORST-LOADED car,");
        w.WriteLine("   per car count, with the routing as specified (shortest path by length_m, no");
        w.WriteLine("   balancing tie-break):");
        foreach (var cars in cells.Select(c => c.Cell.VrcCars).Distinct().OrderBy(v => v))
        {
            var grp = cells.Where(c => c.Cell.VrcCars == cars).ToList();
            var sh = Stats.Mean(grp.Select(c => Stats.Mean(c.Reps.Select(r => r.WorstCarShare))));
            var even = 1.0 / cars;
            var tpt = Stats.Mean(grp.Select(c => Stats.Mean(c.Reps.Select(
                r => (double)r.LiftTraversals / Math.Max(1, r.Trips)))));
            // The worst car saturates when (total pallets/h) x traversals per
            // trip x that car's share = perCar. That is the real throughput
            // limit, and it is well below the aggregate.
            var effective = perCar / (tpt * sh);
            var aggregate = cars * perCar / tpt;
            w.WriteLine($"   {cars} car(s): worst car takes {sh:0.000} of traversals against an even " +
                        $"{even:0.000}  ({sh / even:0.00}x its fair share)");
            w.WriteLine($"             -> EFFECTIVE site ceiling {effective,6:0.0} total pallets/h, against an " +
                        $"aggregate {aggregate,6:0.0}  ({1 - effective / aggregate:0.0%} of the lift fleet is unusable)");
        }
        _ = share;
        w.WriteLine();

        w.WriteLine("2. THE FLEET AGAINST THE LIFTS — where the trucks start to bind");
        w.WriteLine(new string('-', 100));
        ReportAxisCrossover(w, cells,
            axis: c => c.Cell.ForkliftCount,
            axisName: "forklift_count",
            groupBy: c => (c.Cell.DemandPalletsPerHour, c.Cell.VrcCars, c.Cell.ForkliftSpeedMetresPerSecond),
            a: c => c.Truck.Mean, aName: "fleet",
            b: c => c.Lift.Mean, bName: "lift");

        // Only when the axis was actually swept. Printing "no crossing" for an
        // axis of one point would read like a measurement.
        if (cells.Select(c => c.Cell.PalletsPerDoorHour).Distinct().Count() > 1)
        {
            w.WriteLine("2b. THE DOCK AGAINST THE LIFTS — measured, along the pallets_per_door_hour axis");
            w.WriteLine(new string('-', 100));
            w.WriteLine("   The empirical counterpart to crossover 1. Where this brackets the closed form,");
            w.WriteLine("   two independent methods agree; where it does not, the queueing is nonlinear and");
            w.WriteLine("   the closed form is the capacity statement, not the wait statement.");
            ReportAxisCrossover(w, cells,
                axis: c => c.Cell.PalletsPerDoorHour,
                axisName: "pallets_per_door_hour",
                groupBy: c => (c.Cell.DemandPalletsPerHour, c.Cell.VrcCars, c.Cell.ForkliftCount),
                a: c => c.Lift.Mean, aName: "lift",
                b: c => c.Dock.Mean, bName: "dock");
        }

        w.WriteLine("3. THE DEMAND AT WHICH EACH CONFIGURATION LOSES ITS STEADY STATE");
        w.WriteLine(new string('-', 100));
        w.WriteLine("   The honest version of 'at what demand does it bind': the demand above which the");
        w.WriteLine("   worst-loaded single server is offered 100% of its capacity, so that no mean wait");
        w.WriteLine("   above it is a steady-state value at all. Interpolated between grid points on");
        w.WriteLine("   offered load, which is exactly linear in demand, so the interpolation is not an");
        w.WriteLine("   approximation here.");
        w.WriteLine();
        foreach (var g in cells
                     .GroupBy(c => (c.Cell.VrcCars, c.Cell.ForkliftCount, c.Cell.ForkliftSpeedMetresPerSecond))
                     .OrderBy(g => g.Key.VrcCars).ThenBy(g => g.Key.ForkliftCount)
                     .ThenBy(g => g.Key.ForkliftSpeedMetresPerSecond))
        {
            var pts = g.OrderBy(c => c.Cell.DemandPalletsPerHour).ToList();
            var d = InterpolateThreshold(
                pts.Select(c => c.Cell.DemandPalletsPerHour).ToList(),
                pts.Select(c => c.RhoMaxMean()).ToList(), 1.0);
            var worstAt = pts.Count == 0 ? "n/a" : Worst(pts[^1]);
            w.WriteLine($"   vrc={g.Key.VrcCars} fleet={g.Key.ForkliftCount,2} v={g.Key.ForkliftSpeedMetresPerSecond:0.0}  " +
                        (d is null
                            ? $"no crossing inside the swept demand range; worst rho at the top of the range " +
                              $"{pts[^1].RhoMaxMean():0.000} on {worstAt}"
                            : $"loses steady state at {d:0.0} pallets/h (limited by {Worst(pts.First(c => c.RhoMaxMean() >= 1.0 || c == pts[^1]))})"));
        }
        w.WriteLine();

        w.WriteLine("4. THE BINDING RESOURCE ACROSS THE GRID — stable cells only");
        w.WriteLine(new string('-', 100));
        var stableCells = cells.Where(c => c.IsStable).ToList();
        if (stableCells.Count == 0)
        {
            w.WriteLine("   NONE. Every cell in this grid is either oversubscribed or still draining, and that");
            w.WriteLine("   is itself the finding: no configuration in the swept range has waits that may be");
            w.WriteLine("   quoted as the site's performance.");
        }
        else
        {
            foreach (var g in stableCells.GroupBy(c => c.BindingResource).OrderByDescending(g => g.Count()))
                w.WriteLine($"   {g.Key,-6} binds in {g.Count(),4} of {stableCells.Count} stable cells");
            w.WriteLine();
            w.WriteLine("   worst stable cell by lift wait per trip:");
            var worst = stableCells.MaxBy(c => c.Lift.Mean)!;
            w.WriteLine($"     {worst.Cell.Label}   lift {worst.Lift.Compact}");
            w.WriteLine($"     spread across seeds: cv {worst.Lift.Cv:0.000} " +
                        "— this is the number that says a single seed cannot measure this cell");
        }
        w.WriteLine();
        _ = hours;
    }

    /// <summary>
    /// Finds, per group, the first point along an axis where metric
    /// <paramref name="a"/> overtakes metric <paramref name="b"/>, and
    /// interpolates inside the bracket.
    /// </summary>
    private static void ReportAxisCrossover<TKey>(
        TextWriter w, List<CellResult> cells,
        Func<CellResult, double> axis, string axisName,
        Func<CellResult, TKey> groupBy,
        Func<CellResult, double> a, string aName,
        Func<CellResult, double> b, string bName)
    {
        foreach (var g in cells.GroupBy(groupBy).OrderBy(g => g.Key!.ToString(), StringComparer.Ordinal))
        {
            var pts = g.OrderBy(axis).ToList();
            var xs = pts.Select(axis).ToList();
            var diff = pts.Select(c => a(c) - b(c)).ToList();
            var x = InterpolateThreshold(xs, diff, 0.0);

            var unstableNote = pts.Any(c => !c.IsStable)
                ? $"  [{pts.Count(c => !c.IsStable)}/{pts.Count} points UNSTABLE — the comparison below is between two horizon artefacts]"
                : "";

            if (x is null)
            {
                var dom = diff[0] > 0 ? aName : bName;
                w.WriteLine($"   {g.Key,-34} no crossing in the swept {axisName}; {dom} dominates throughout " +
                            $"({aName} {a(pts[0]),8:0.0} -> {a(pts[^1]),8:0.0} s vs {bName} " +
                            $"{b(pts[0]),8:0.0} -> {b(pts[^1]),8:0.0} s){unstableNote}");
            }
            else
            {
                // WHICH SIDE IS WHICH. "A overtakes B at x" is ambiguous when
                // the axis can run either way: fleet wait FALLS as trucks are
                // added, so the fleet dominates BELOW the crossing and the
                // lifts above it. Naming the sides explicitly is the
                // difference between a usable answer and a backwards one.
                var lowSide = diff[0] > 0 ? aName : bName;
                var highSide = diff[0] > 0 ? bName : aName;
                w.WriteLine($"   {g.Key,-34} crossover at {axisName} ~ {x,6:0.00}: " +
                            $"{lowSide} binds below it, {highSide} above " +
                            $"(interpolated inside the bracket){unstableNote}");
            }
        }
        w.WriteLine();
    }

    /// <summary>
    /// The x at which a monotone-ish series of y crosses a threshold, by linear
    /// interpolation inside the first bracketing pair. Returns null when the
    /// series never crosses inside the swept range — which is a real answer and
    /// is reported as one, rather than being extrapolated into a number that
    /// looks measured.
    /// </summary>
    private static double? InterpolateThreshold(IReadOnlyList<double> x, IReadOnlyList<double> y, double t)
    {
        for (var i = 1; i < x.Count; i++)
        {
            var y0 = y[i - 1] - t;
            var y1 = y[i] - t;
            if (y0 == 0) return x[i - 1];
            if (y0 < 0 == y1 < 0) continue;
            var frac = y0 / (y0 - y1);
            return x[i - 1] + frac * (x[i] - x[i - 1]);
        }
        return null;
    }

    // ------------------------------------------------------------------
    // CSV.

    private static void WriteCellCsv(string path, List<CellResult> cells, double hours, string label)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',',
            "sweep_label", "horizon_h", "seeds",
            "demand_pallets_per_h", "forklift_count", "vrc_cars", "forklift_speed_m_s", "pallets_per_door_h",
            "stability", "unstable_seeds", "drift_seeds", "binding_resource", "limiting_server",
            "rho_max_mean", "rho_lift_mean", "rho_lift_max", "rho_dock_mean", "rho_aisle_mean", "rho_fleet_mean",
            "lift_wait_mean_s", "lift_wait_sd_s", "lift_wait_median_s", "lift_wait_p95_s",
            "lift_wait_min_s", "lift_wait_max_s", "lift_wait_cv",
            "dock_wait_mean_s", "dock_wait_sd_s", "dock_wait_min_s", "dock_wait_max_s",
            "aisle_wait_mean_s", "aisle_wait_sd_s",
            "fleet_wait_mean_s", "fleet_wait_sd_s", "fleet_wait_min_s", "fleet_wait_max_s",
            "task_mean_s", "task_sd_s", "task_median_s", "task_p95_s", "task_min_s", "task_max_s",
            "cycle_mean_s", "cycle_sd_s", "cycle_min_s", "cycle_max_s",
            "realized_inbound_mean_per_h", "realized_inbound_sd_per_h",
            "realized_inbound_min_per_h", "realized_inbound_max_per_h",
            "realized_outbound_mean_per_h", "lift_traversals_mean", "worst_car_share_mean",
            "drain_mean_h", "drain_max_h", "drift_mean_s_per_h", "trips_mean"));

        foreach (var c in cells
                     .OrderBy(c => c.Cell.VrcCars)
                     .ThenBy(c => c.Cell.ForkliftSpeedMetresPerSecond)
                     .ThenBy(c => c.Cell.ForkliftCount)
                     .ThenBy(c => c.Cell.DemandPalletsPerHour)
                     .ThenBy(c => c.Cell.PalletsPerDoorHour))
        {
            var lift = c.Lift; var dock = c.Dock; var aisle = c.Aisle; var truck = c.Truck;
            var task = c.Task; var cyc = c.Cycle; var real = c.Realized;
            sb.AppendLine(string.Join(',',
                label, N(hours), c.Reps.Count,
                N(c.Cell.DemandPalletsPerHour), c.Cell.ForkliftCount, c.Cell.VrcCars,
                N(c.Cell.ForkliftSpeedMetresPerSecond), N(c.Cell.PalletsPerDoorHour),
                c.Stability, c.UnstableCapacitySeeds, c.DriftSeeds, c.BindingResource, Worst(c),
                N(c.RhoMaxMean()), N(c.RhoLift.Mean), N(c.RhoLift.Max), N(c.RhoDock.Mean),
                N(c.RhoAisle.Mean), N(c.RhoFleet.Mean),
                N(lift.Mean), N(lift.Sd), N(lift.Median), N(lift.P95), N(lift.Min), N(lift.Max), N(lift.Cv),
                N(dock.Mean), N(dock.Sd), N(dock.Min), N(dock.Max),
                N(aisle.Mean), N(aisle.Sd),
                N(truck.Mean), N(truck.Sd), N(truck.Min), N(truck.Max),
                N(task.Mean), N(task.Sd), N(task.Median), N(task.P95), N(task.Min), N(task.Max),
                N(cyc.Mean), N(cyc.Sd), N(cyc.Min), N(cyc.Max),
                N(real.Mean), N(real.Sd), N(real.Min), N(real.Max),
                N(Stats.Mean(c.Reps.Select(r => r.RealizedOutboundPerHour))),
                N(Stats.Mean(c.Reps.Select(r => (double)r.LiftTraversals))),
                N(Stats.Mean(c.Reps.Select(r => r.WorstCarShare))),
                N(c.Drain.Mean), N(c.Drain.Max), N(c.Drift.Mean), N(Stats.Mean(c.Reps.Select(r => (double)r.Trips)))));
        }
        File.WriteAllText(path, sb.ToString());
    }

    /// <summary>
    /// Every individual replication. Written because a per-cell summary cannot
    /// be re-examined: if someone later doubts the spread, the raw seeds have to
    /// still be there or the sweep has to be rerun, and a rerun is not evidence
    /// about the first run.
    /// </summary>
    private static void WriteRepCsv(string path, List<CellResult> cells, string label)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',',
            "sweep_label", "demand_pallets_per_h", "forklift_count", "vrc_cars",
            "forklift_speed_m_s", "pallets_per_door_h", "seed",
            "trips", "lift_trips", "completed", "realized_inbound_per_h",
            "realized_outbound_per_h", "lift_traversals", "worst_car_share",
            "lift_wait_per_trip_s", "dock_wait_per_trip_s", "aisle_wait_per_trip_s", "fleet_wait_per_trip_s",
            "task_mean_s", "task_median_s", "task_p95_s", "task_max_s", "cycle_mean_s",
            "rho_lift_max", "rho_lift_worst_car", "rho_dock_max", "rho_aisle_max", "rho_fleet",
            "drain_h", "drift_s_per_h", "unstable_capacity"));
        foreach (var c in cells)
            foreach (var r in c.Reps.OrderBy(r => r.Seed))
                sb.AppendLine(string.Join(',',
                    label, N(c.Cell.DemandPalletsPerHour), c.Cell.ForkliftCount, c.Cell.VrcCars,
                    N(c.Cell.ForkliftSpeedMetresPerSecond), N(c.Cell.PalletsPerDoorHour), r.Seed,
                    r.Trips, r.LiftTrips, r.Completed, N(r.RealizedInboundPerHour),
                    N(r.RealizedOutboundPerHour), r.LiftTraversals, N(r.WorstCarShare),
                    N(r.LiftWaitPerTrip), N(r.DockWaitPerTrip), N(r.AisleWaitPerTrip), N(r.TruckWaitPerTrip),
                    N(r.MeanTaskSeconds), N(r.MedianTaskSeconds), N(r.P95TaskSeconds), N(r.MaxTaskSeconds),
                    N(r.MeanCycleSeconds),
                    N(r.RhoLiftMax), r.RhoLiftMaxKey, N(r.RhoDockMax), N(r.RhoAisleMax), N(r.RhoFleet),
                    N(r.DrainHours), N(r.DriftSecondsPerHour), r.UnstableCapacity ? 1 : 0));
        File.WriteAllText(path, sb.ToString());
    }

    private static string N(double v) =>
        double.IsNaN(v) || double.IsInfinity(v) ? "" : v.ToString("0.####", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------
    // Argument parsing.

    private static void LogAxis(TextWriter w, string name, double declared,
                                IEnumerable<double> values, string basis)
    {
        var list = values.ToList();
        var swept = string.Join(", ", list.Select(v => v.ToString("0.###", CultureInfo.InvariantCulture)));
        var includesDeclared = list.Any(v => Math.Abs(v - declared) < 1e-9);
        w.WriteLine($"  {name,-47} = {declared,8:0.###} [{basis}]");
        w.WriteLine($"  {"",-47}   swept over: {swept}" +
                    (includesDeclared ? "   (declared value included)"
                                      : "   (!! declared value NOT in the sweep)"));
    }

    private static double[] ArgList(string[] args, string name, double[] fallback)
    {
        var i = Array.IndexOf(args, name);
        if (i < 0 || i + 1 >= args.Length) return fallback;
        return args[i + 1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
    }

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
}

internal static class CellResultExtensions
{
    /// <summary>
    /// The mean across seeds of each seed's worst offered load. Mean of the
    /// maxima, not the max of the means: the question is "how overloaded does
    /// the worst server get in a typical run", and taking the max of
    /// per-server means would first average away the imbalance that is the
    /// entire Step C finding.
    /// </summary>
    public static double RhoMaxMean(this CellResult c) => Stats.Mean(c.Reps.Select(r => r.RhoMax));
}
