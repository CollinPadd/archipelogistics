using Archipelago.Sim;

namespace Archipelago.Tests;

// =========================================================================
// THE LIFT-SELECTION RULES.
//
// These are properties of the rules, not of a run: each one would still have
// to hold if the demand, the fleet or the horizon changed. The measured
// comparison between the rules lives in the `liftrule` subcommand, which
// prints distributions across seeds; a test that asserted "rule 4 beats rule
// 1 by 0.2 of a car" would be pinning one seed's noise.
//
// Two of them are POSITIVE CONTROLS — they prove a detector can fail. A
// zoning map with a hole in it, and a rule handed a graph whose lift servers
// are per EDGE rather than per CAR, both have a silent wrong answer available
// to them (fall back to the router; select between two halves of one hoist),
// and silence is what they must not do.
//
// Every test opens a transaction and rolls it back, like every other test in
// this project. These only SELECT, so the rollback is belt and braces.
// =========================================================================
public sealed class LiftRuleTests
{
    private const string Site = TxHarness.Site;

    /// <summary>
    /// A trip from one slot to another, built the way the workload builder
    /// builds one: unconstrained shortest path on the Job, candidate routes
    /// beside it.
    /// </summary>
    private static Job Trip(long seq, string fromSlot, string toSlot, double at,
                            PathGraph g, SlotNodeMap slots, TravelModel travel,
                            LiftCandidates cand, string? door = null)
    {
        var from = slots.NodeFor(fromSlot);
        var to = slots.NodeFor(toSlot);
        var path = g.ShortestPath(from, to);
        return new Job
        {
            Seq = seq,
            TaskType = door is null ? "pick" : "putaway",
            RefType = door is null ? "outbound" : "inbound",
            RefKey = null,
            FromSlot = fromSlot,
            ToSlot = toSlot,
            ItemNumber = TxHarness.Item,
            Path = path,
            ArrivedAt = at,
            FreeFlowSeconds = travel.FreeFlowSeconds(path),
            DockDoorSlot = door,
            Choice = cand.For(from, to, path),
        };
    }

    private sealed record Fixture(
        PathGraph Graph, SlotNodeMap Slots, TravelModel Travel, LiftCandidates Candidates,
        List<Job> Workload);

    /// <summary>
    /// A deterministic workload that exercises every origin region: eight dock
    /// doors against floor-2 rack slots in all three aisles, plus floor-2
    /// picks down to staging. No RNG — a property test does not need one and a
    /// seeded one would make a failure depend on the seed.
    /// </summary>
    private static Fixture Build(TxHarness h)
    {
        var p = SiteParams.Load(SiteParams.DefaultPath());
        var graph = PathGraph.Load(h.Cx, h.Tx, Site);
        var slots = SlotNodeMap.Load(h.Cx, h.Tx, Site, graph);
        var travel = new TravelModel(p);
        var cand = new LiftCandidates(graph, travel);

        var jobs = new List<Job>();
        long seq = 0;
        double at = 0;
        // Slot ids are not guessed: the ones that exist are read back from the
        // slot master, so a naming change in the generator fails loudly here
        // instead of silently shrinking the fixture.
        var floor2 = SlotsOnFloor(h, 2);
        var stage = StagingSlots(h);
        for (var door = 1; door <= 8; door++)
            for (var k = 0; k < 6; k++)
                jobs.Add(Trip(++seq, $"DOCK-{door:00}", floor2[(door * 7 + k * 13) % floor2.Count],
                              at += 30, graph, slots, travel, cand, $"DOCK-{door:00}"));
        for (var k = 0; k < 48; k++)
            jobs.Add(Trip(++seq, floor2[(k * 29) % floor2.Count], stage[k % stage.Count],
                          at += 30, graph, slots, travel, cand));

        return new Fixture(graph, slots, travel, cand, jobs);
    }

    private static List<string> SlotsOnFloor(TxHarness h, int floor)
    {
        var list = new List<string>();
        using var cmd = new Npgsql.NpgsqlCommand(
            "SELECT slot_id FROM loc.slot WHERE site_id=@s AND floor=@f " +
            "AND zone_id NOT IN ('DOCK','STAGE') ORDER BY slot_id", h.Cx, h.Tx);
        cmd.Parameters.AddWithValue("s", Site);
        cmd.Parameters.AddWithValue("f", floor);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        Assert.NotEmpty(list);
        return list;
    }

    private static List<string> StagingSlots(TxHarness h)
    {
        var list = new List<string>();
        using var cmd = new Npgsql.NpgsqlCommand(
            "SELECT slot_id FROM loc.slot WHERE site_id=@s AND zone_id='STAGE' ORDER BY slot_id",
            h.Cx, h.Tx);
        cmd.Parameters.AddWithValue("s", Site);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        Assert.NotEmpty(list);
        return list;
    }

    private static Scheduler RunWith(Fixture f, ILiftRule rule, int fleet = 6)
    {
        var sch = new Scheduler(f.Travel, fleet, liftPerCar: true, dockServiceSeconds: 0, rule: rule);
        foreach (var j in f.Workload) sch.Submit(j.CloneFresh());
        sch.Run();
        return sch;
    }

    private static Dictionary<char, int> Split(Scheduler sch)
    {
        var d = new Dictionary<char, int>();
        foreach (var j in sch.Completed)
            if (j.ChosenCar != ' ')
                d[j.ChosenCar] = d.GetValueOrDefault(j.ChosenCar) + 1;
        return d;
    }

    private static double Metres(Scheduler sch) =>
        sch.Completed.Sum(j => j.Path.Sum(e => e.LengthM));

    // ------------------------------------------------------------------
    // The graph surgery the rules are built on.

    [Fact]
    public void WithOnlyCar_forces_every_lift_crossing_through_that_car()
    {
        using var h = new TxHarness();
        var f = Build(h);
        foreach (var (car, g) in f.Candidates.PerCar)
        {
            var crossings = 0;
            foreach (var job in f.Workload)
            {
                var path = g.ShortestPath(f.Slots.NodeFor(job.FromSlot), f.Slots.NodeFor(job.ToSlot));
                foreach (var e in path.Where(TravelModel.IsLift))
                {
                    crossings++;
                    Assert.Equal(car, e.FromNode[^1]);
                }
            }
            // A subgraph that quietly disconnected floor 2 would make every
            // trip a same-floor trip and this assertion is what notices.
            Assert.True(crossings > 0, $"VRC{car}'s forced graph produced no lift crossing at all");
        }
    }

    [Fact]
    public void The_candidates_contain_the_unconstrained_shortest_path()
    {
        using var h = new TxHarness();
        var f = Build(h);
        var checkedAny = false;
        foreach (var job in f.Workload.Where(j => j.Choice is not null))
        {
            checkedAny = true;
            // The router's own answer must be one of the options, or the
            // control rule is being compared against routes that were never
            // available to it.
            Assert.Equal(job.Path.Sum(e => e.LengthM), job.Choice!.ShortestLengthM, 6);
        }
        Assert.True(checkedAny);
    }

    [Fact]
    public void Exact_length_ties_are_a_real_and_large_share_of_lift_traffic()
    {
        using var h = new TxHarness();
        var f = Build(h);
        var lift = f.Workload.Where(j => j.Choice is not null).ToList();
        var tied = lift.Count(j => j.Choice!.TiesExactly);
        // The findings page measures 38% of lift-crossing traffic as an exact
        // tie under the declared means. This fixture is not that workload, so
        // the assertion is only that the phenomenon is real and substantial —
        // pinning 0.38 here would pin a different experiment's number.
        Assert.True(tied > 0, "no exact ties at all: finding 2's premise would be false");
        Assert.True((double)tied / lift.Count > 0.10,
            $"only {tied}/{lift.Count} lift trips tie exactly; finding 2 rests on this being large");
    }

    // ------------------------------------------------------------------
    // What each rule is and is not allowed to cost.

    [Fact]
    public void Balanced_tie_break_moves_load_without_moving_a_metre()
    {
        using var h = new TxHarness();
        var f = Build(h);
        var control = RunWith(f, new FirstFoundRule());
        var balanced = RunWith(f, new BalancedTieRule());

        // Same total travel, to the millimetre: a tie-break by definition only
        // ever chooses between equally long routes.
        Assert.Equal(Metres(control), Metres(balanced), 3);

        var a = Split(control);
        var b = Split(balanced);
        Assert.Equal(a.Values.Sum(), b.Values.Sum());
        Assert.True(a.Values.Max() > b.Values.Max(),
            "the balanced tie-break did not reduce the worst car's share at all");
    }

    [Fact]
    public void Least_queue_buys_balance_with_distance_and_the_model_charges_for_it()
    {
        using var h = new TxHarness();
        var f = Build(h);
        var control = RunWith(f, new FirstFoundRule());
        var lq = RunWith(f, new LeastQueueRule());

        // Rule 3 ignores length, so it must be able to pick the longer route —
        // and the measurement must show that as extra metres. A least-queue
        // rule that came out exactly as short as the control would mean the
        // forced per-car routes had collapsed to the same path.
        Assert.True(Metres(lq) > Metres(control) + 1.0,
            "least-queue travelled no further than the control, so it never took a longer route");
        Assert.True(Split(lq).Values.Max() < Split(control).Values.Max(),
            "least-queue did not reduce the worst car's share");
    }

    [Fact]
    public void Static_zoning_sends_every_trip_from_a_region_to_the_same_car()
    {
        using var h = new TxHarness();
        var f = Build(h);
        var cars = f.Candidates.Cars;
        var map = f.Candidates.Modules.ToDictionary(m => m, m => cars[(m - 1) % cars.Count]);
        var sch = RunWith(f, new StaticZoningRule(map));

        foreach (var j in sch.Completed.Where(j => j.Choice is not null))
            Assert.Equal(map[j.Choice!.OriginModule], j.ChosenCar);
    }

    [Fact]
    public void Static_zoning_with_a_hole_throws_instead_of_falling_back()
    {
        // POSITIVE CONTROL. An unmapped region is the one failure this rule
        // can hide: the job keeps whatever route the router produced, so the
        // run would report the CONTROL's behaviour under this rule's name and
        // every number would look plausible.
        using var h = new TxHarness();
        var f = Build(h);
        var cars = f.Candidates.Cars;
        var partial = f.Candidates.Modules.Take(1).ToDictionary(m => m, _ => cars[0]);
        var ex = Assert.Throws<InvalidOperationException>(() => RunWith(f, new StaticZoningRule(partial)));
        Assert.Contains("zoning map", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_rule_requires_one_server_per_physical_car()
    {
        // POSITIVE CONTROL. With one FIFO server per vrc_lift EDGE rather than
        // per car, a rule would be choosing between two halves of the same
        // hoist and its queue depths would be meaningless. At two floors there
        // happens to be one edge per car, so the wrong reading would produce
        // identical numbers today and silently wrong ones the moment floor 3
        // comes back — which is exactly the trap HANDOFF.md warns about.
        using var h = new TxHarness();
        var f = Build(h);
        Assert.Throws<ArgumentException>(() =>
            new Scheduler(f.Travel, 6, liftPerCar: false, dockServiceSeconds: 0,
                          rule: new LeastQueueRule()));
    }

    // ------------------------------------------------------------------
    // Properties the measurement itself depends on.

    [Fact]
    public void Every_lift_crossing_trip_is_assigned_exactly_one_car()
    {
        using var h = new TxHarness();
        var f = Build(h);
        var expected = f.Workload.Count(j => j.Choice is not null);
        foreach (var rule in AllRules(f))
        {
            var sch = RunWith(f, rule);
            Assert.Equal(f.Workload.Count, sch.Completed.Count);
            // Exactly one lift edge per crossing trip at two floors, and the
            // stamped car must agree with the path actually driven.
            foreach (var j in sch.Completed)
            {
                var liftEdges = j.Path.Count(TravelModel.IsLift);
                Assert.Equal(j.ChosenCar == ' ' ? 0 : 1, liftEdges);
                if (liftEdges == 1)
                    Assert.Equal(j.ChosenCar, j.Path.First(TravelModel.IsLift).FromNode[^1]);
            }
            Assert.Equal(expected, Split(sch).Values.Sum());
        }
    }

    [Fact]
    public void Every_rule_is_deterministic_across_identical_runs()
    {
        using var h = new TxHarness();
        var f = Build(h);
        foreach (var rule in AllRules(f))
        {
            var a = RunWith(f, rule);
            var b = RunWith(f, rule);
            Assert.Equal(Split(a), Split(b));
            Assert.Equal(Metres(a), Metres(b), 6);
            Assert.Equal(a.Completed.Sum(j => j.LiftWait), b.Completed.Sum(j => j.LiftWait), 6);
        }
    }

    [Fact]
    public void Least_queue_degenerates_to_round_robin_at_two_identical_cars()
    {
        // THIS TEST FAILED ON ITS FIRST PREMISE AND THE FAILURE WAS THE RESULT.
        //
        // It was written to show that rules 3 and 4 cannot be expressed as a
        // stored column, because their answer depends on the state of the
        // floor at dispatch. Same workload, two fleet sizes, which changes
        // nothing about any task and everything about how deep the lift
        // queues get.
        //
        // The aggregate split came back identical. So did the per-trip
        // sequence: "2121212121..." at a fleet of 2 and at a fleet of 12.
        //
        // Least-queue has DEGENERATED TO STRICT ALTERNATION. With two cars of
        // equal service time, "send it to the shorter queue" always means
        // "send it to the one that did not just get a job", and no amount of
        // queue depth changes that. The rule is not a no-op - it beats the
        // shortest-path control decisively - but in THIS configuration it is
        // behaviourally identical to a round-robin counter.
        //
        // WHY THAT MATTERS: the implementability objection evaporates. A WMS
        // cannot read lift queue depth at dispatch, but any WMS can keep a
        // counter and alternate. The best-performing rule here is the trivially
        // implementable one.
        //
        // THE LIMIT, and it is why this test names its configuration: this
        // holds for TWO IDENTICAL cars. Add a third, make service times
        // differ, or make travel-to-car asymmetric and least-queue and
        // round-robin separate again. Re-run this before reusing the
        // conclusion at another site.
        using var h = new TxHarness();
        var f = Build(h);
        var cars = f.Candidates.Cars;
        var map = f.Candidates.Modules.ToDictionary(m => m, m => cars[(m - 1) % cars.Count]);

        // Static rules are fleet-invariant by construction.
        foreach (var rule in new ILiftRule[] { new FirstFoundRule(), new BalancedTieRule(),
                                               new StaticZoningRule(map) })
            Assert.Equal(Split(RunWith(f, rule, fleet: 2)), Split(RunWith(f, rule, fleet: 12)));

        static string Seq(Scheduler s) =>
            new string(s.Completed.Where(j => j.ChosenCar != ' ').Select(j => j.ChosenCar).ToArray());

        var small = RunWith(new LeastQueueRule(), f, 2);
        var large = RunWith(new LeastQueueRule(), f, 12);

        // Fleet-invariant too, in both aggregate and per-trip order.
        Assert.Equal(Split(small), Split(large));
        Assert.Equal(Seq(small), Seq(large));

        // And the sequence is strict alternation between exactly two cars.
        var seq = Seq(small);
        Assert.True(seq.Length > 20, $"only {seq.Length} lift crossings - too few to characterise");
        Assert.Equal(2, seq.Distinct().Count());
        for (var i = 1; i < seq.Length; i++)
            Assert.True(seq[i] != seq[i - 1],
                $"position {i} repeats car '{seq[i]}' - least-queue is no longer pure alternation here, "
                + "so the round-robin equivalence this test documents has stopped holding");
    }

    private static Scheduler RunWith(ILiftRule rule, Fixture f, int fleet) => RunWith(f, rule, fleet);

    private static IReadOnlyList<ILiftRule> AllRules(Fixture f)
    {
        var cars = f.Candidates.Cars;
        var map = f.Candidates.Modules.ToDictionary(m => m, m => cars[(m - 1) % cars.Count]);
        return new ILiftRule[]
        {
            new FirstFoundRule(),
            new BalancedTieRule(),
            new LeastQueueRule(),
            new LeastExpectedCompletionRule(f.Travel),
            new StaticZoningRule(map),
        };
    }
}
