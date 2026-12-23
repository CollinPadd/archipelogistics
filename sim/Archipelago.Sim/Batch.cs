using System.Globalization;

namespace Archipelago.Sim;

// =========================================================================
// THE FIXED-INPUT BATCH MODEL.
//
// Every number this project has published about waiting is conditional on a
// horizon. phase1-findings records why: arrivals are a Poisson stream at a
// rate, the declared cell oversubscribes a lift car at 1.240 of capacity in
// 24 of 24 seeds, and an oversubscribed server fed by an endless stream has
// no steady state at all. 742 of 1,035 swept cells were labelled unstable.
// Their mean waits are printed in parentheses because they measure the
// 8-hour window, not the building. "The mean lift wait is 126.6 s" is not a
// property of this warehouse; it is a property of how long the simulation was
// left running.
//
// A FIXED INPUT DISSOLVES THAT. N pallets is a finite amount of work. A
// finite amount of work cannot produce an unbounded queue, because after the
// last pallet there is nothing further to arrive, so every queue drains and
// every statistic terminates. The questions change shape:
//
//   instead of   "what is the steady-state wait"      (no answer at these parameters)
//   ask          "what is the makespan for N pallets" (always has one)
//                "which resource was the last constraint"
//                "what was each resource's utilisation over that span"
//                "how long did the queues actually get"
//                "when was the first pallet stored"
//
// Those are quotable. They are also the questions an operations manager
// actually asks about a barge landing, which is the shape of demand this
// site's own story implies.
//
// WHAT IS GIVEN UP, said plainly: a batch model cannot answer "can the site
// sustain 60 pallets/hour indefinitely". It answers "how long does a given
// amount take and what held it up". Both readings of the building are
// legitimate and they are different questions; this file does not pretend
// the streaming model was wrong, only that it was asking something that has
// no answer here.
// =========================================================================

// WHY THE TYPES BELOW ARE PUBLIC WHERE Sweep.cs'S EQUIVALENTS ARE INTERNAL.
// Archipelago.Tests has no InternalsVisibleTo and Archipelago.Sim.csproj is
// not this session's file to edit, so an internal model is a model whose
// results no test can assert on. Given the choice between a tidy access
// modifier and a checkable one, this project's own rules pick checkable: the
// whole argument of its test suite is that "every oracle returned zero rows"
// is also what a broken oracle returns.

/// <summary>
/// One batch configuration. Everything that can be varied without rebuilding
/// the path graph.
/// </summary>
public sealed record BatchConfig(
    int InboundPallets,
    double PickShare,
    int Fleet,
    int VrcCars,
    bool DockModelled)
{
    public override string ToString() =>
        $"N={InboundPallets} picks={PickShare:0.##} f={Fleet} vrc={VrcCars} " +
        $"dock={(DockModelled ? "on" : "off")}";
}

/// <summary>One resource's behaviour over one batch, measured against the makespan.</summary>
public sealed record ResourceStat(
    string Key, string Kind, double BusySeconds, double Utilisation,
    int MaxQueue, int Grants, int Blocked, double TotalWaitSeconds, double MaxWaitSeconds);

/// <summary>
/// One replication: one seed of one configuration.
///
/// MakespanAll and MakespanInbound are both kept and both reported. The
/// owner's question is about raw material — "given N pallets, how long until
/// the last one is processed" — which is the inbound figure. The companion
/// pick batch runs concurrently and competes for the same lift, so the whole
/// span is what the site was actually occupied for. Quoting only one of the
/// two would either hide the picks or answer a different question.
/// </summary>
public sealed record BatchRep(
    int Seed,
    int Jobs,
    int InboundJobs,
    int Completed,
    double MakespanAll,
    double MakespanInbound,
    double FirstStoredSeconds,
    double LiftCrossings,
    int LiftCrossingTrips,
    double MeanCycleSeconds,
    double MeanFreeFlowSeconds,
    string UtilLeaderKey,
    double UtilLeaderUtilisation,
    string TailCriticalComponent,
    double TailCriticalSeconds,
    double TailTotalSeconds,
    double FleetUtilisation,
    int FleetMaxQueue,
    double LiftMaxUtilisation,
    string LiftMaxKey,
    int LiftMaxQueue,
    double DockMaxUtilisation,
    int DockMaxQueue,
    double AisleMaxUtilisation,
    int AisleMaxQueue,
    IReadOnlyList<ResourceStat> Resources)
{
    /// <summary>Pallets of raw material per hour of makespan — the quotable throughput.</summary>
    public double InboundPalletsPerHour(int pallets) =>
        MakespanInbound <= 0 ? 0 : pallets / (MakespanInbound / 3600.0);

    /// <summary>Seconds of makespan per pallet of raw material. The linearity test.</summary>
    public double SecondsPerPallet(int pallets) =>
        pallets <= 0 ? 0 : MakespanInbound / pallets;
}

/// <summary>
/// Builds and executes one fixed-input batch.
///
/// IT OWNS NO PHYSICS. The graph, the shortest paths, the queues, the fleet
/// and the scheduler are all Step C's, unchanged, reached through
/// <see cref="TravelRun.BuildWorkload"/> and <see cref="TravelRun.Run"/>. A
/// second copy of the travel model would be two models that agree today and
/// disagree the first time either is touched, and the whole value of the
/// batch question is that it is the SAME building measured a different way.
/// The only thing this file adds to the workload is the dispatch order.
/// </summary>
public static class BatchModel
{
    /// <summary>
    /// Runs one batch at one seed and measures it.
    ///
    /// <paramref name="shuffleOrder"/> permutes the dispatch order with the
    /// run seed. It matters because every job in a fixed batch arrives at
    /// t = 0, so the scheduler's (time, insertion) tie-break reduces to pure
    /// insertion order and the queue discipline would otherwise be "whatever
    /// order BuildWorkload emitted" — all 80 trailers' pallets first, then
    /// every pick. That is a dispatch policy, not a neutral default, and it
    /// would make the lift load profile an artefact of a loop order. Shuffling
    /// makes the policy "arbitrary", says so, and lets the seed move it.
    /// </summary>
    public static BatchRep RunOne(
        BatchConfig cfg, SiteParams p, PathGraph graph, SlotNodeMap slots, TravelModel travel,
        List<string> rackSlots, List<string> dockSlots, List<string> stageSlots,
        int seed, bool shuffleOrder = true)
    {
        var schedule = DemandSchedule.FixedBatch(p, cfg.InboundPallets, cfg.PickShare, seed);

        // The slot RNG inside BuildWorkload is seeded from RunSeed, so the
        // COMPOSITION of the batch — which rack slot each pallet is bound for,
        // and therefore whether it crosses a lift — moves with the seed even
        // though the total does not.
        var seeded = p with { RunSeed = seed };
        var jobs = TravelRun.BuildWorkload(
            seeded, schedule, graph, slots, travel,
            rackSlots, dockSlots, stageSlots, balanceTies: false);

        if (shuffleOrder) Shuffle(jobs, unchecked(seed * 1103515245 + 12345));

        var dockSeconds = cfg.DockModelled ? p.DockServiceSeconds : 0.0;
        var sch = TravelRun.Run(jobs, travel, cfg.Fleet, perCar: true, dockServiceSeconds: dockSeconds);
        return Measure(cfg, sch, jobs.Count, seed);
    }

    /// <summary>
    /// Fisher–Yates, in place, from a seeded generator. Not Random.Shuffle,
    /// because the generator has to be the seeded one and the permutation has
    /// to be reproducible from the seed alone.
    /// </summary>
    private static void Shuffle(List<Job> jobs, int seed)
    {
        var rng = new Random(seed);
        for (var i = jobs.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (jobs[i], jobs[j]) = (jobs[j], jobs[i]);
        }
    }

    /// <summary>
    /// Turns a finished scheduler into the batch answers.
    ///
    /// UTILISATION IS AGAINST THE MAKESPAN, not against a horizon, and that is
    /// the single reason these numbers are quotable where the sweep's were
    /// not. The sweep had to divide busy time by an arrival window it had
    /// chosen, which produced utilisations over 100% whenever a queue drained
    /// past the window. A batch has no chosen window: the span is the span the
    /// work took, so busy/span is a fraction by construction and cannot exceed
    /// one.
    /// </summary>
    private static BatchRep Measure(BatchConfig cfg, Scheduler sch, int jobs, int seed)
    {
        var done = sch.Completed;
        if (done.Count == 0)
            throw new InvalidOperationException(
                "a fixed batch completed no jobs; a finite workload must drain, so this is a bug " +
                "in the model rather than a property of the building");

        var inbound = done.Where(j => j.RefType == "inbound").ToList();
        var makespanAll = done.Max(j => j.FinishedAt);
        var makespanInbound = inbound.Count == 0 ? makespanAll : inbound.Max(j => j.FinishedAt);

        // Time to first pallet STORED, which is a putaway landing in a rack
        // slot. Not the first job of any kind: a pick completing says nothing
        // about whether raw material has started to flow.
        var firstStored = inbound.Count == 0 ? 0 : inbound.Min(j => j.FinishedAt);

        var resources = sch.Servers
            .Select(s => new ResourceStat(
                s.Key, s.Kind, s.TotalBusySeconds, s.Utilisation(makespanAll),
                s.MaxQueueLength, s.Grants, s.Blocked, s.TotalWaitSeconds, s.MaxWaitSeconds))
            .OrderByDescending(r => r.Utilisation)
            .ToList();

        var fleetUtil = sch.Fleet.Size > 0 ? sch.Fleet.Utilisation(makespanAll) : 0.0;

        // ---- the utilisation leader: the resource that was busiest over the
        // span. This is the CAPACITY-critical resource. The fleet competes for
        // the title on equal terms, because phase1-findings' first finding is
        // precisely that the bounded fleet, not the lift, is where the
        // instability shows up.
        var leaderKey = "none";
        var leaderUtil = 0.0;
        foreach (var r in resources)
            if (r.Utilisation > leaderUtil) { leaderUtil = r.Utilisation; leaderKey = r.Kind + ":" + r.Key; }
        if (sch.Fleet.Size > 0 && fleetUtil > leaderUtil)
        {
            leaderUtil = fleetUtil;
            leaderKey = $"fleet:{sch.Fleet.Size} trucks";
        }

        // ---- the critical path, in the literal sense: take the pallet that
        // finished LAST and decompose its own elapsed time. Whatever dominates
        // that one pallet's history is what the makespan was actually waiting
        // for. A utilisation table says which resource was busiest; this says
        // what the last pallet was stuck behind, and the two can disagree —
        // when they do, that disagreement is the finding.
        var tail = inbound.Count > 0
            ? inbound.OrderByDescending(j => j.FinishedAt).First()
            : done.OrderByDescending(j => j.FinishedAt).First();
        var service = Math.Max(0.0, tail.FinishedAt - tail.ArrivedAt - tail.TotalWait);
        var components = new (string Name, double Seconds)[]
        {
            ("dock queue", tail.DockWait),
            ("fleet queue", tail.TruckWait),
            ("lift queue", tail.LiftWait),
            ("aisle queue", tail.AisleWait),
            ("service (handling+travel+lift cycle)", service),
        };
        var worst = components[0];
        foreach (var c in components) if (c.Seconds > worst.Seconds) worst = c;

        var lifts = resources.Where(r => r.Kind == "lift").ToList();
        var docks = resources.Where(r => r.Kind == "dock").ToList();
        var aisles = resources.Where(r => r.Kind == "aisle").ToList();

        return new BatchRep(
            Seed: seed,
            Jobs: jobs,
            InboundJobs: inbound.Count,
            Completed: done.Count,
            MakespanAll: makespanAll,
            MakespanInbound: makespanInbound,
            FirstStoredSeconds: firstStored,
            LiftCrossings: lifts.Sum(r => r.Grants),
            LiftCrossingTrips: done.Count(j => j.LiftEdges > 0),
            MeanCycleSeconds: done.Average(j => j.CycleSeconds),
            MeanFreeFlowSeconds: done.Average(j => j.FreeFlowSeconds),
            UtilLeaderKey: leaderKey,
            UtilLeaderUtilisation: leaderUtil,
            TailCriticalComponent: worst.Name,
            TailCriticalSeconds: worst.Seconds,
            TailTotalSeconds: tail.FinishedAt - tail.ArrivedAt,
            FleetUtilisation: fleetUtil,
            FleetMaxQueue: sch.Fleet.MaxQueueLength,
            LiftMaxUtilisation: lifts.Count == 0 ? 0 : lifts.Max(r => r.Utilisation),
            LiftMaxKey: lifts.Count == 0 ? "none" : lifts.OrderByDescending(r => r.Utilisation).First().Key,
            LiftMaxQueue: lifts.Count == 0 ? 0 : lifts.Max(r => r.MaxQueue),
            DockMaxUtilisation: docks.Count == 0 ? 0 : docks.Max(r => r.Utilisation),
            DockMaxQueue: docks.Count == 0 ? 0 : docks.Max(r => r.MaxQueue),
            AisleMaxUtilisation: aisles.Count == 0 ? 0 : aisles.Max(r => r.Utilisation),
            AisleMaxQueue: aisles.Count == 0 ? 0 : aisles.Max(r => r.MaxQueue),
            Resources: resources);
    }
}

/// <summary>
/// A distribution over seeds: mean, sample sd, range, coefficient of
/// variation.
///
/// It is a distribution and never a single number because this project has
/// already measured a 40.9% spread in realized inbound across 24 seeds, and
/// the declared run_seed came 4th lowest of 24. A fixed batch removes the
/// spread in the TOTAL but not in the ORDER or the COMPOSITION, so the spread
/// has to be re-measured rather than assumed away.
///
/// Named BatchDist rather than Dist because Sweep.cs already has an internal
/// Dist in this assembly and is being edited by another agent right now;
/// colliding with it would break their file, and depending on it would couple
/// this one to a type somebody else is free to change.
/// </summary>
public readonly record struct BatchDist(
    double Mean, double Sd, double Min, double Max, int N)
{
    public double Cv => Mean == 0 ? 0 : Sd / Mean;

    /// <summary>Spread as a fraction of the mean, the way the 40.9% figure was computed.</summary>
    public double RangeFraction => Mean == 0 ? 0 : (Max - Min) / Mean;

    /// <summary>
    /// mean +/- sd [min .. max]. ASCII "+/-" rather than the sign, because the
    /// Windows console this runs on is cp1252 and renders U+00B1 as a
    /// replacement character; Sweep.cs prints "+/-" for the same reason.
    /// </summary>
    public string Fmt(string f = "0.0") =>
        $"{Mean.ToString(f, CultureInfo.InvariantCulture)} +/- {Sd.ToString(f, CultureInfo.InvariantCulture)} " +
        $"[{Min.ToString(f, CultureInfo.InvariantCulture)} .. {Max.ToString(f, CultureInfo.InvariantCulture)}]";
}

public static class BatchStats
{
    public static BatchDist Of(IEnumerable<double> values)
    {
        var a = values.ToArray();
        if (a.Length == 0) return new BatchDist(0, 0, 0, 0, 0);
        var mean = a.Average();
        // Sample sd (n-1). With 20+ replications the difference from the
        // population form is small, but the quantity being estimated is the
        // spread of the process and not of these particular seeds.
        var sd = a.Length < 2
            ? 0
            : Math.Sqrt(a.Sum(v => (v - mean) * (v - mean)) / (a.Length - 1));
        return new BatchDist(mean, sd, a.Min(), a.Max(), a.Length);
    }

    public static double Percentile(IEnumerable<double> values, double q)
    {
        var a = values.ToArray();
        if (a.Length == 0) return 0;
        Array.Sort(a);
        var i = (int)Math.Ceiling(q * a.Length) - 1;
        return a[Math.Clamp(i, 0, a.Length - 1)];
    }
}
