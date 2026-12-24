using System.Globalization;
using System.Text;
using Npgsql;

namespace Archipelago.Sim;

// =========================================================================
// THE `liftrule` SUBCOMMAND — five lift-selection rules, measured against
// each other on the same workload.
//
// ENTRY POINT: LiftRuleRun.Execute(string[] args).
// Program.cs is owned by another session, so the dispatch line is NOT added
// here. To wire it up, one line beside the existing `travel` / `sweep` ones:
//
//     if (args.Length > 0 && args[0] == "liftrule")
//         return LiftRuleRun.Execute(args[1..]);
//
// WHY THIS IS A SEPARATE RUN AND NOT A SWEEP AXIS. The sweep varies
// parameters of the BUILDING and the demand. A selection rule is not a
// parameter: rules 3 and 4 cannot be evaluated at all by the sweep's
// architecture, because the sweep decides every route when it builds the
// workload and a least-queue rule has nothing to read at that point. The
// decision had to move into the event loop, which is what Scheduler's rule
// hook does.
//
// THE PAIRING IS THE EXPERIMENT. All five rules run against the IDENTICAL
// workload for a given seed — same arrivals, same slots, same doors — so a
// difference between two rules is the rule and cannot be Poisson variance.
// Without that pairing, the 40.9% seed spread the sweep measured would
// swamp everything here.
//
// NOTHING IS WRITTEN. One transaction, SELECTs only, rolled back, and the
// operational tables are counted from a SECOND connection afterwards so the
// claim is checked rather than asserted.
// =========================================================================

/// <summary>One (configuration, rule, seed) reduced to the numbers the comparison needs.</summary>
internal sealed record RuleRep(
    string ConfigKey,
    string RuleKey,
    int Seed,
    int Trips,
    int LiftTrips,
    int Completed,
    // Assignment, not completion. See Job.ChosenCar for why that distinction
    // is the whole correctness of the offered-load number.
    IReadOnlyDictionary<char, int> AssignedPerCar,
    double WorstCarShare,
    double RhoLiftWorst,
    double RhoDockMax,
    double RhoAisleMax,
    double RhoFleet,
    double LiftWaitMeanPerLiftTrip,
    double LiftWaitP95PerLiftTrip,
    double LiftWaitPerTripAll,
    double DockWaitPerTrip,
    double TruckWaitPerTrip,
    double MeanCycleSeconds,
    double P95CycleSeconds,
    double MakespanHours,
    double TotalPathMetres,
    double DriftSecondsPerHour)
{
    public double RhoMax => Math.Max(Math.Max(RhoLiftWorst, RhoDockMax), Math.Max(RhoAisleMax, RhoFleet));
    public bool UnstableCapacity => RhoMax >= 1.0;
    public bool DriftExceedsMean(double hours) =>
        MeanCycleSeconds > 0 && DriftSecondsPerHour * hours > MeanCycleSeconds;
}

/// <summary>One configuration: a demand level, a fleet, and whether it is stable.</summary>
internal sealed record RuleConfig(
    string Key,
    string Description,
    double InboundPalletsPerHour,
    double OutboundOrdersPerHour,
    int FleetSize);

public static class LiftRuleRun
{
    /// <summary>
    /// Runs the five-rule comparison. Rolls back; writes two CSVs under
    /// out/&lt;site&gt;/.
    /// </summary>
    public static int Execute(string[] args)
    {
        var hours = ArgDouble(args, "--hours", 8.0);
        var seedCount = (int)ArgDouble(args, "--seeds", 24);
        var label = ArgString(args, "--label", "main")!;

        if (seedCount < 20)
            throw new ArgumentOutOfRangeException(nameof(args), seedCount,
                "at least 20 seeds. The sweep measured a 40.9% spread in realized inbound from Poisson " +
                "variance alone; fewer replications than that cannot separate a rule from the noise.");

        var paramsPath = SiteParams.DefaultPath();
        var baseParams = SiteParams.Load(paramsPath);
        var site = baseParams.SiteId;

        using var cx = Db.Open();
        using var tx = cx.BeginTransaction();

        var graph = PathGraph.Load(cx, tx, site);
        var slots = SlotNodeMap.Load(cx, tx, site, graph);
        var rackSlots = TravelRun.LoadSlots(cx, tx, site, "s.zone_id NOT IN ('DOCK','STAGE','FACTORY')");
        var dockSlots = TravelRun.LoadSlots(cx, tx, site, "s.zone_id = 'DOCK'");
        var stageSlots = TravelRun.LoadSlots(cx, tx, site, "s.zone_id = 'STAGE'");

        var travel = new TravelModel(baseParams);
        var lifts = graph.AllEdges.Where(TravelModel.IsLift).ToList();
        if (lifts.Count == 0)
            throw new InvalidOperationException("no vrc_lift edges: there is no lift to select");
        var liftService = travel.HoldSeconds(lifts[0]);
        foreach (var e in lifts)
            if (Math.Abs(travel.HoldSeconds(e) - liftService) > 1e-6)
                throw new InvalidOperationException(
                    "the vrc_lift edges no longer share one capacity_per_hour; one service time " +
                    "would average two different machines and every rule's score would be wrong");

        var candidates = new LiftCandidates(graph, travel);

        var w = Console.Out;
        w.WriteLine("archipelago LIFT-SELECTION RULE comparison — acting on docs/phase1-findings.md finding 2");
        w.WriteLine(new string('=', 108));
        w.WriteLine($"params             {paramsPath}   (READ ONLY; every demand override below is in memory)");
        w.WriteLine($"site               {site}   graph {graph.NodeCount} nodes / {graph.EdgeCount} edges / " +
                    $"{graph.VrcCars} VRC cars   {slots.Count} slots mapped");
        w.WriteLine($"true metres only   x_m / y_m / z_m from loc.path_node; px/py/pz are never read");
        w.WriteLine($"lift service       {F(liftService)} s/pallet from loc.path_edge.capacity_per_hour " +
                    $"= {F(3600.0 / liftService)} pallets/h per car");
        w.WriteLine($"cars               {string.Join(", ", candidates.Cars.Select(c => "VRC" + c))}   " +
                    $"origin regions {string.Join(", ", candidates.Modules.Select(m => "A" + m))}");
        w.WriteLine($"horizon            {F(hours)} h arrival window, {seedCount} seeds " +
                    $"({baseParams.RunSeed}..{baseParams.RunSeed + seedCount - 1}), paired across rules");
        w.WriteLine($"dock               modelled as a per-door FIFO queue at " +
                    $"{F(baseParams.DockServiceSeconds)} s/pallet (pallets_per_door_hour " +
                    $"{baseParams.PalletsPerDoorHour:0.#}), as the sweep does");
        w.WriteLine();

        ReportGeometry(w, candidates, travel, graph);

        // ---------------------------------------------------------------
        // THE CONFIGURATIONS. The first is the one the conclusions come from
        // and the only one in which a rule can be compared honestly.
        var declaredOutbound = baseParams.OutboundOrdersPerHour;
        var stableInbound = ArgDouble(args, "--inbound", 30.0);
        var scale = stableInbound / baseParams.InboundPalletsPerHour;

        var configs = new List<RuleConfig>
        {
            new("stable", $"STABLE CELL — inbound {stableInbound:0.#}/h with the pick stream scaled by the " +
                          $"same factor ({declaredOutbound * scale:0.##} orders/h = " +
                          $"{declaredOutbound * scale * baseParams.LinesPerOutboundOrder * baseParams.PalletsPerOutboundLine:0.#} " +
                          "pallets/h), declared fleet",
                stableInbound, declaredOutbound * scale, baseParams.ForkliftCount),
            new("stable-unbounded",
                "STABLE CELL, FLEET BOUND REMOVED — the same demand with forklift_count = 0, which " +
                "unmasks the lift queue finding 1 showed the six-truck fleet caps at five",
                stableInbound, declaredOutbound * scale, 0),
            new("declared", "DECLARED CELL — inbound 60/h, pick stream 48/h, declared fleet. " +
                            "UNSTABLE in the findings page at 24/24 seeds; included only so the rules can be " +
                            "compared where the project's own headline number lives, and every figure from it " +
                            "is a horizon artefact",
                baseParams.InboundPalletsPerHour, declaredOutbound, baseParams.ForkliftCount),
        };

        var allReps = new List<RuleRep>();
        var configRules = new Dictionary<string, List<ILiftRule>>(StringComparer.Ordinal);

        foreach (var cfg in configs)
        {
            w.WriteLine(new string('=', 108));
            w.WriteLine($"CONFIGURATION '{cfg.Key}' — {cfg.Description}");
            w.WriteLine(new string('=', 108));

            var cfgParams = baseParams with
            {
                InboundPalletsPerHour = cfg.InboundPalletsPerHour,
                OutboundOrdersPerHour = cfg.OutboundOrdersPerHour,
                ForkliftCount = cfg.FleetSize,
            };

            // ---- static zoning is CALIBRATED, on a seed that is not in the
            // evaluation set, and then held fixed. A map re-fitted per seed
            // would be a planner who had already seen the week it is planning.
            var calSeed = baseParams.RunSeed - 1;
            var calWorkload = TravelRun.BuildWorkload(
                cfgParams with { RunSeed = calSeed },
                new DemandSchedule(cfgParams with { RunSeed = calSeed }, hours),
                graph, slots, travel, rackSlots, dockSlots, stageSlots,
                balanceTies: false, candidates);
            var zoning = CalibrateZoning(w, calWorkload, candidates, calSeed, liftService, hours);

            var rules = new List<ILiftRule>
            {
                new FirstFoundRule(),
                new BalancedTieRule(),
                new LeastQueueRule(),
                new LeastExpectedCompletionRule(travel),
                new StaticZoningRule(zoning),
            };
            configRules[cfg.Key] = rules;

            for (var s = 0; s < seedCount; s++)
            {
                var seed = baseParams.RunSeed + s;
                var p = cfgParams with { RunSeed = seed };
                var schedule = new DemandSchedule(p, hours);
                var workload = TravelRun.BuildWorkload(
                    p, schedule, graph, slots, travel, rackSlots, dockSlots, stageSlots,
                    balanceTies: false, candidates);

                foreach (var rule in rules)
                {
                    var sch = TravelRun.Run(workload, travel, cfg.FleetSize, perCar: true,
                                            dockServiceSeconds: p.DockServiceSeconds, rule: rule);
                    allReps.Add(Reduce(cfg, rule, p, workload, sch, travel, liftService, hours));
                }
            }

            ReportConfig(w, cfg, rules, allReps.Where(r => r.ConfigKey == cfg.Key).ToList(),
                         hours, liftService, candidates.Cars);
        }

        // ---------------------------------------------------------------
        var outDir = Path.Combine(SiteParams.RepoRoot(), "out", site);
        Directory.CreateDirectory(outDir);
        var repCsv = Path.Combine(outDir, $"liftrule-{label}-seeds.csv");
        var ruleCsv = Path.Combine(outDir, $"liftrule-{label}-rules.csv");
        WriteRepCsv(repCsv, allReps, candidates.Cars);
        WriteRuleCsv(ruleCsv, configs, configRules, allReps, hours, candidates.Cars);
        w.WriteLine($"per-seed CSV       {repCsv}");
        w.WriteLine($"per-rule CSV       {ruleCsv}");

        tx.Rollback();
        w.WriteLine();
        w.WriteLine("ROLLED BACK. The run issued SELECTs only; the rollback is belt and braces.");
        VerifyOperationalTablesEmpty(w, site);
        return 0;
    }

    // ------------------------------------------------------------------

    /// <summary>
    /// The geometry the rules operate on, printed before any run so the
    /// routing arithmetic in docs/phase1-findings.md can be checked against
    /// the graph this process actually loaded.
    /// </summary>
    private static void ReportGeometry(TextWriter w, LiftCandidates cand, TravelModel travel, PathGraph g)
    {
        w.WriteLine("THE GEOMETRY THE RULES SEE — forced per-car routes over the live graph");
        w.WriteLine(new string('-', 108));
        foreach (var (car, _) in cand.PerCar)
        {
            var apron = g.AllEdges.First(e => TravelModel.IsLift(e) && e.FromNode[^1] == car);
            w.WriteLine($"  VRC{car}: lift edge {apron.FromNode} -> {apron.ToNode}, {F(apron.LengthM)} m, " +
                        $"cap {F(apron.CapacityPerHour ?? 0)}/h, service {F(travel.HoldSeconds(apron))} s");
        }
        w.WriteLine("  origin region of each dock door, read off loc.path_edge.kind = 'apron':");
        var doors = g.Nodes.Where(n => n.NodeId.StartsWith("DOCK", StringComparison.Ordinal))
                           .OrderBy(n => n.NodeId, StringComparer.Ordinal).ToList();
        foreach (var grp in doors.GroupBy(d => cand.ModuleOf(d.NodeId)).OrderBy(x => x.Key))
            w.WriteLine($"    A{grp.Key}: {grp.Count()} door(s)  {string.Join(" ", grp.Select(d => d.NodeId))}");
        w.WriteLine();
    }

    /// <summary>
    /// Enumerates every assignment of origin regions to cars and picks one, by
    /// the only two criteria a planner has before the floor is running:
    /// balance the worst car's offered traversals, then take the shorter total
    /// travel. Printed in full, so the choice is visible rather than asserted.
    /// </summary>
    private static Dictionary<int, char> CalibrateZoning(
        TextWriter w, List<Job> calWorkload, LiftCandidates cand, int calSeed,
        double liftService, double hours)
    {
        var modules = cand.Modules;
        var cars = cand.Cars;
        var liftJobs = calWorkload.Where(j => j.Choice is not null).ToList();
        var flatMetres = calWorkload.Where(j => j.Choice is null).Sum(j => j.Path.Sum(e => e.LengthM));

        var total = (int)Math.Pow(cars.Count, modules.Count);
        var rows = new List<(Dictionary<int, char> Map, double WorstShare, double Metres)>();
        for (var code = 0; code < total; code++)
        {
            var map = new Dictionary<int, char>();
            var rest = code;
            foreach (var m in modules) { map[m] = cars[rest % cars.Count]; rest /= cars.Count; }

            var per = cars.ToDictionary(c => c, _ => 0);
            var metres = flatMetres;
            foreach (var j in liftJobs)
            {
                var car = map[j.Choice!.OriginModule];
                per[car]++;
                metres += j.Choice.Routes.First(r => r.Car == car).LengthM;
            }
            var sum = per.Values.Sum();
            rows.Add((map, sum == 0 ? 0 : (double)per.Values.Max() / sum, metres));
        }

        var best = rows.OrderBy(r => r.WorstShare).ThenBy(r => r.Metres).First();

        w.WriteLine($"  STATIC ZONING, calibrated on seed {calSeed} — NOT one of the evaluation seeds");
        w.WriteLine($"  {liftJobs.Count} lift-crossing trips in the calibration workload. " +
                    "Every assignment of region to car, scored on offered balance then on metres:");
        foreach (var r in rows.OrderBy(x => x.WorstShare).ThenBy(x => x.Metres))
            w.WriteLine($"    {string.Join(" ", r.Map.OrderBy(kv => kv.Key).Select(kv => $"A{kv.Key}->VRC{kv.Value}")),-36} " +
                        $"worst car {r.WorstShare,6:0.000}  offered {r.WorstShare * liftJobs.Count * liftService / (hours * 3600.0),6:0.000} " +
                        $"of capacity  travel {r.Metres / 1000.0,8:0.0} km" +
                        (ReferenceEquals(r.Map, best.Map) ? "   <== CHOSEN" : ""));
        w.WriteLine();
        return best.Map;
    }

    // ------------------------------------------------------------------

    private static RuleRep Reduce(RuleConfig cfg, ILiftRule rule, SiteParams p,
                                  List<Job> workload, Scheduler sch, TravelModel travel,
                                  double liftService, double hours)
    {
        var horizon = hours * 3600.0;
        var done = sch.Completed;

        // ---- ASSIGNMENT. Every job completes — the scheduler drains its event
        // queue past the arrival window — so this covers the whole generated
        // workload and is an OFFERED load, not a throughput.
        var assigned = new Dictionary<char, int>();
        foreach (var j in done)
            if (j.ChosenCar != ' ')
                assigned[j.ChosenCar] = assigned.GetValueOrDefault(j.ChosenCar) + 1;
        var traversals = assigned.Values.Sum();
        var worstShare = traversals == 0 ? 0 : (double)assigned.Values.Max() / traversals;
        var rhoLift = traversals == 0 ? 0 : assigned.Values.Max() * liftService / horizon;

        // ---- the other servers, for the stability verdict. Dock counts come
        // from the workload's doors and are rule-independent; aisle and fleet
        // are computed over the REALIZED paths, because a rule that reroutes
        // changes both.
        var dockOffered = new Dictionary<string, int>(StringComparer.Ordinal);
        var aisleOffered = new Dictionary<string, double>(StringComparer.Ordinal);
        var truckSeconds = 0.0;
        foreach (var j in done)
        {
            truckSeconds += j.FreeFlowSeconds;
            if (j.DockDoorSlot is not null)
                dockOffered[j.DockDoorSlot] = dockOffered.GetValueOrDefault(j.DockDoorSlot) + 1;
            foreach (var e in j.Path)
                if (travel.IsExclusiveAisle(e))
                    aisleOffered[e.SegmentKey] =
                        aisleOffered.GetValueOrDefault(e.SegmentKey) + travel.HoldSeconds(e);
        }
        var rhoDock = p.DockServiceSeconds <= 0 || dockOffered.Count == 0
            ? 0 : dockOffered.Values.Max() * p.DockServiceSeconds / horizon;
        var rhoAisle = aisleOffered.Count == 0 ? 0 : aisleOffered.Values.Max() / horizon;
        var rhoFleet = cfg.FleetSize <= 0 ? 0 : truckSeconds / (cfg.FleetSize * horizon);

        var liftTripWaits = done.Where(j => j.LiftEdges > 0).Select(j => j.LiftWait).ToArray();
        Array.Sort(liftTripWaits);

        return new RuleRep(
            ConfigKey: cfg.Key,
            RuleKey: rule.Key,
            Seed: p.RunSeed,
            Trips: workload.Count,
            LiftTrips: workload.Count(j => j.Choice is not null),
            Completed: done.Count,
            AssignedPerCar: assigned,
            WorstCarShare: worstShare,
            RhoLiftWorst: rhoLift,
            RhoDockMax: rhoDock,
            RhoAisleMax: rhoAisle,
            RhoFleet: rhoFleet,
            LiftWaitMeanPerLiftTrip: liftTripWaits.Length == 0 ? 0 : liftTripWaits.Average(),
            LiftWaitP95PerLiftTrip: Stats.SortedQuantile(liftTripWaits, 0.95),
            LiftWaitPerTripAll: done.Count == 0 ? 0 : done.Sum(j => j.LiftWait) / done.Count,
            DockWaitPerTrip: done.Count == 0 ? 0 : done.Sum(j => j.DockWait) / done.Count,
            TruckWaitPerTrip: done.Count == 0 ? 0 : done.Sum(j => j.TruckWait) / done.Count,
            MeanCycleSeconds: done.Count == 0 ? 0 : done.Average(j => j.CycleSeconds),
            P95CycleSeconds: Stats.Quantile(done.Select(j => j.CycleSeconds), 0.95),
            MakespanHours: done.Count == 0 ? 0 : done.Max(j => j.FinishedAt) / 3600.0,
            TotalPathMetres: done.Sum(j => j.Path.Sum(e => e.LengthM)),
            DriftSecondsPerHour: Stats.Slope(
                done.Select(j => j.ArrivedAt / 3600.0).ToList(),
                done.Select(j => j.CycleSeconds).ToList()));
    }

    // ------------------------------------------------------------------

    private static void ReportConfig(TextWriter w, RuleConfig cfg, List<ILiftRule> rules,
                                     List<RuleRep> reps, double hours, double liftService,
                                     IReadOnlyList<char> cars)
    {
        var control = reps.Where(r => r.RuleKey == "first-found").ToList();
        var controlMetres = Stats.Mean(control.Select(r => r.TotalPathMetres));
        var controlLift = Stats.Mean(control.Select(r => r.LiftWaitMeanPerLiftTrip));
        var controlMakespan = Stats.Mean(control.Select(r => r.MakespanHours));

        var byRule = rules.ToDictionary(x => x.Key, x => reps.Where(r => r.RuleKey == x.Key).ToList());
        var anyUnstable = reps.Any(r => r.UnstableCapacity);

        w.WriteLine();
        w.WriteLine($"  trips per seed     {Stats.Mean(reps.Select(r => (double)r.Trips)):0.0} " +
                    $"({Stats.Mean(reps.Select(r => (double)r.LiftTrips)):0.0} cross a lift, " +
                    $"{Stats.Mean(reps.Select(r => (double)r.LiftTrips / Math.Max(1, r.Trips))):0.0%})");
        w.WriteLine($"  every generated trip completes in every replication: " +
                    $"{(reps.All(r => r.Completed == r.Trips) ? "YES — the offered-load figures below cover the whole workload"
                                                              : "NO — offered load is undercounted, DO NOT QUOTE")}");
        w.WriteLine($"  fleet              " + (cfg.FleetSize == 0
            ? "UNBOUNDED (forklift_count = 0)"
            : $"{cfg.FleetSize} trucks"));
        if (anyUnstable)
        {
            w.WriteLine("  *** AT LEAST ONE SEED IS STRUCTURALLY OVERSUBSCRIBED IN THIS CONFIGURATION. ***");
            w.WriteLine("  *** Every wait and makespan below is a function of the 8 h horizon, not of the  ***");
            w.WriteLine("  *** building. They are shown in parentheses and must not be quoted as steady    ***");
            w.WriteLine("  *** state. Only the offered-load and split columns mean anything here.          ***");
        }
        w.WriteLine();

        w.WriteLine($"  {"rule",-32} {"stab",-9} {"worst rho",10} {"sd",6} {"split",-13} " +
                    $"{"lift wait",10} {"p95",9} {"makespan",9} {"cycle",9} {"travel km",10} {"vs ctl",8}");
        w.WriteLine("  " + new string('-', 134));

        foreach (var rule in rules)
        {
            var rr = byRule[rule.Key];
            var rho = Dist.Of(rr.Select(r => r.RhoLiftWorst));
            var liftW = Dist.Of(rr.Select(r => r.LiftWaitMeanPerLiftTrip));
            var p95 = Dist.Of(rr.Select(r => r.LiftWaitP95PerLiftTrip));
            var mk = Dist.Of(rr.Select(r => r.MakespanHours));
            var cyc = Dist.Of(rr.Select(r => r.MeanCycleSeconds));
            var km = Dist.Of(rr.Select(r => r.TotalPathMetres / 1000.0));
            var unstableSeeds = rr.Count(r => r.UnstableCapacity);
            var driftSeeds = rr.Count(r => !r.UnstableCapacity && r.DriftExceedsMean(hours));
            var stab = unstableSeeds == rr.Count ? "UNSTABLE"
                     : unstableSeeds > 0 ? $"UNST {unstableSeeds}/{rr.Count}"
                     : driftSeeds > 0 ? "DRIFT"
                     : "stable";
            var unst = unstableSeeds > 0;
            var o = unst ? "(" : " ";
            var c = unst ? ")" : " ";

            // The split, per car, averaged over seeds. This is the number
            // finding 2 is about: 0.786 / 0.214 is the control's measured
            // imbalance and 0.500 / 0.500 is what balance would look like.
            var split = string.Join("/", cars.Select(car =>
                Stats.Mean(rr.Select(r =>
                {
                    var tot = r.AssignedPerCar.Values.Sum();
                    return tot == 0 ? 0 : (double)r.AssignedPerCar.GetValueOrDefault(car) / tot;
                })).ToString("0.000", CultureInfo.InvariantCulture)));

            w.WriteLine($"  {Short(rule),-32} {stab,-9} {rho.Mean,10:0.000} {rho.Sd,6:0.000} {split,-13} " +
                        $"{o}{liftW.Mean,8:0.0}{c} {o}{p95.Mean,7:0.0}{c} " +
                        $"{o}{mk.Mean,7:0.00}{c} {o}{cyc.Mean,7:0.0}{c} " +
                        $"{km.Mean,10:0.0} {(controlMetres <= 0 ? 0 : km.Mean * 1000.0 / controlMetres - 1),8:+0.0%;-0.0%; 0.0%}");
        }
        w.WriteLine("  " + new string('-', 134));
        w.WriteLine("  worst rho = worst car's ASSIGNED traversals x service / horizon. 1.000 is the point a car");
        w.WriteLine("  has no steady state. split = each car's share of assigned traversals, averaged over seeds.");
        w.WriteLine("  lift wait / p95 are seconds per LIFT-CROSSING trip; makespan is when the last pallet landed.");
        w.WriteLine();

        // ---- the paired per-seed comparison, which is what makes the
        // differences above attributable to the rule rather than to variance.
        w.WriteLine("  PAIRED AGAINST THE CONTROL, SEED BY SEED (same arrivals, same slots, same doors)");
        foreach (var rule in rules.Where(r => r.Key != "first-found"))
        {
            var rr = byRule[rule.Key];
            var pairedRho = new List<double>();
            var pairedLift = new List<double>();
            var pairedMk = new List<double>();
            var wins = 0;
            foreach (var r in rr)
            {
                var ctl = control.First(x => x.Seed == r.Seed);
                pairedRho.Add(r.RhoLiftWorst - ctl.RhoLiftWorst);
                pairedLift.Add(r.LiftWaitMeanPerLiftTrip - ctl.LiftWaitMeanPerLiftTrip);
                pairedMk.Add(r.MakespanHours - ctl.MakespanHours);
                if (r.RhoLiftWorst < ctl.RhoLiftWorst - 1e-12) wins++;
            }
            w.WriteLine($"    {Short(rule),-32} d(worst rho) {Stats.Mean(pairedRho),7:+0.000;-0.000} " +
                        $"in {wins}/{rr.Count} seeds better   " +
                        $"d(lift wait) {Stats.Mean(pairedLift),8:+0.0;-0.0} s   " +
                        $"d(makespan) {Stats.Mean(pairedMk),6:+0.00;-0.00} h");
        }
        w.WriteLine();

        // ---- how much of the best rule's benefit the crude option captures.
        var bestKey = rules.Select(r => r.Key)
            .OrderBy(k => Stats.Mean(byRule[k].Select(r => r.RhoLiftWorst))).First();
        var ctlRho = Stats.Mean(control.Select(r => r.RhoLiftWorst));
        var bestRho = Stats.Mean(byRule[bestKey].Select(r => r.RhoLiftWorst));
        var zoneRho = Stats.Mean(byRule["static-zoning"].Select(r => r.RhoLiftWorst));
        var ecdRho = Stats.Mean(byRule["least-ecd"].Select(r => r.RhoLiftWorst));
        if (ctlRho - bestRho > 1e-12)
        {
            w.WriteLine($"  best rule on worst-car load: {bestKey}   " +
                        $"control {ctlRho:0.000} -> {bestRho:0.000}");
            w.WriteLine($"  static zoning captures {(ctlRho - zoneRho) / (ctlRho - bestRho):0.0%} of that reduction " +
                        $"({ctlRho:0.000} -> {zoneRho:0.000})");
            w.WriteLine($"  least-expected-completion vs static zoning on worst-car load: " +
                        $"{ecdRho:0.000} vs {zoneRho:0.000}  " +
                        $"= {(zoneRho - ecdRho),0:+0.000;-0.000} ({(zoneRho == 0 ? 0 : (zoneRho - ecdRho) / zoneRho):+0.0%;-0.0%})");
        }
        else
        {
            w.WriteLine("  no rule reduced the worst car's offered load below the control's in this configuration.");
        }

        _ = controlLift; _ = controlMakespan; _ = liftService;
        w.WriteLine();
    }

    private static string Short(ILiftRule r) =>
        r.Key + (r.IsDynamic ? " [dynamic]" : " [static]");

    // ------------------------------------------------------------------

    /// <summary>
    /// Counts the operational tables from a SECOND connection after the
    /// rollback, because "this run did not write" is a claim the database
    /// should settle rather than this file.
    /// </summary>
    private static void VerifyOperationalTablesEmpty(TextWriter w, string site)
    {
        var tables = new[]
        {
            "wrk.work_q", "inv.movement", "inv.stored_item", "ops.idempotency",
            "rcv.inbound_order", "rcv.receipt", "rcv.receipt_line",
            "shp.outbound_order", "shp.pick", "shp.shipment", "shp.shipment_line",
            "shp.allocation", "inv.hu",
        };
        using var cx = Db.Open();
        var all = 0L;
        w.WriteLine("operational tables AFTER the rollback, counted on a fresh connection:");
        foreach (var t in tables)
        {
            using var cmd = new NpgsqlCommand($"SELECT count(*) FROM {t}", cx);
            var n = (long)cmd.ExecuteScalar()!;
            all += n;
            w.WriteLine($"  {t,-22} {n,8}");
        }
        w.WriteLine(all == 0
            ? $"  TOTAL 0 rows — nothing persisted for {site}."
            : $"  TOTAL {all} rows — SOMETHING PERSISTED. Investigate before quoting this run.");
    }

    // ------------------------------------------------------------------

    private static void WriteRepCsv(string path, List<RuleRep> reps, IReadOnlyList<char> cars)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', new[]
        {
            "config", "rule", "seed", "trips", "lift_trips", "completed",
        }.Concat(cars.Select(c => $"assigned_vrc{c}")).Concat(new[]
        {
            "worst_car_share", "rho_lift_worst", "rho_dock_max", "rho_aisle_max", "rho_fleet",
            "lift_wait_mean_per_lift_trip_s", "lift_wait_p95_per_lift_trip_s", "lift_wait_per_trip_s",
            "dock_wait_per_trip_s", "fleet_wait_per_trip_s", "cycle_mean_s", "cycle_p95_s",
            "makespan_h", "total_path_m", "drift_s_per_h", "unstable_capacity",
        })));
        foreach (var r in reps)
            sb.AppendLine(string.Join(',', new[]
            {
                r.ConfigKey, r.RuleKey, r.Seed.ToString(CultureInfo.InvariantCulture),
                r.Trips.ToString(CultureInfo.InvariantCulture),
                r.LiftTrips.ToString(CultureInfo.InvariantCulture),
                r.Completed.ToString(CultureInfo.InvariantCulture),
            }.Concat(cars.Select(c => r.AssignedPerCar.GetValueOrDefault(c)
                        .ToString(CultureInfo.InvariantCulture)))
             .Concat(new[]
            {
                N(r.WorstCarShare), N(r.RhoLiftWorst), N(r.RhoDockMax), N(r.RhoAisleMax), N(r.RhoFleet),
                N(r.LiftWaitMeanPerLiftTrip), N(r.LiftWaitP95PerLiftTrip), N(r.LiftWaitPerTripAll),
                N(r.DockWaitPerTrip), N(r.TruckWaitPerTrip), N(r.MeanCycleSeconds), N(r.P95CycleSeconds),
                N(r.MakespanHours), N(r.TotalPathMetres), N(r.DriftSecondsPerHour),
                r.UnstableCapacity ? "1" : "0",
            })));
        File.WriteAllText(path, sb.ToString());
    }

    private static void WriteRuleCsv(string path, List<RuleConfig> configs,
                                     Dictionary<string, List<ILiftRule>> configRules,
                                     List<RuleRep> reps, double hours, IReadOnlyList<char> cars)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',',
            "config", "fleet", "rule", "dynamic", "seeds", "stability", "unstable_seeds",
            "worst_rho_mean", "worst_rho_sd", "worst_car_share_mean", "split",
            "lift_wait_mean_s", "lift_wait_sd_s", "lift_wait_p95_mean_s",
            "makespan_mean_h", "makespan_sd_h", "cycle_mean_s", "travel_km_mean",
            "travel_vs_control_pct", "drift_mean_s_per_h"));
        foreach (var cfg in configs)
        {
            var cr = reps.Where(r => r.ConfigKey == cfg.Key).ToList();
            var ctlM = Stats.Mean(cr.Where(r => r.RuleKey == "first-found").Select(r => r.TotalPathMetres));
            foreach (var rule in configRules[cfg.Key])
            {
                var rr = cr.Where(r => r.RuleKey == rule.Key).ToList();
                var rho = Dist.Of(rr.Select(r => r.RhoLiftWorst));
                var lw = Dist.Of(rr.Select(r => r.LiftWaitMeanPerLiftTrip));
                var mk = Dist.Of(rr.Select(r => r.MakespanHours));
                var km = Dist.Of(rr.Select(r => r.TotalPathMetres / 1000.0));
                var unst = rr.Count(r => r.UnstableCapacity);
                var drift = rr.Count(r => !r.UnstableCapacity && r.DriftExceedsMean(hours));
                var split = string.Join("|", cars.Select(car => Stats.Mean(rr.Select(r =>
                {
                    var tot = r.AssignedPerCar.Values.Sum();
                    return tot == 0 ? 0 : (double)r.AssignedPerCar.GetValueOrDefault(car) / tot;
                })).ToString("0.000", CultureInfo.InvariantCulture)));
                sb.AppendLine(string.Join(',',
                    cfg.Key, cfg.FleetSize, rule.Key, rule.IsDynamic ? 1 : 0, rr.Count,
                    unst == rr.Count ? "UNSTABLE" : unst > 0 ? "UNSTABLE-PARTIAL" : drift > 0 ? "DRIFTING" : "stable",
                    unst, N(rho.Mean), N(rho.Sd),
                    N(Stats.Mean(rr.Select(r => r.WorstCarShare))), split,
                    N(lw.Mean), N(lw.Sd), N(Stats.Mean(rr.Select(r => r.LiftWaitP95PerLiftTrip))),
                    N(mk.Mean), N(mk.Sd), N(Stats.Mean(rr.Select(r => r.MeanCycleSeconds))),
                    N(km.Mean), N(ctlM <= 0 ? 0 : (km.Mean * 1000.0 / ctlM - 1) * 100.0),
                    N(Stats.Mean(rr.Select(r => r.DriftSecondsPerHour)))));
            }
        }
        File.WriteAllText(path, sb.ToString());
    }

    private static string N(double v) =>
        double.IsNaN(v) || double.IsInfinity(v) ? "" : v.ToString("0.####", CultureInfo.InvariantCulture);

    private static string F(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);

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
