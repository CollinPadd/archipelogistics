using Archipelago.Sim;

namespace Archipelago.Tests;

// =========================================================================
// THE EDGE TRACE, added so the site drill-down could draw a forklift at a
// real instant instead of apportioning a total.
//
// It instruments a model whose figures are already published, so the first
// test here is the one that earns the right to have added it at all: a run
// WITH the trace and a run WITHOUT it must agree on every number, to the bit.
// If that ever stops holding, every figure in docs/phase1-findings.md
// produced after this change is suspect, and the test says so rather than
// leaving someone to find it.
//
// The rest are properties of the trace as a DESCRIPTION OF TIME. They would
// have to hold at any demand, any fleet and any horizon, which is why none of
// them asserts a measured wait.
//
// These tests only SELECT from the database - the graph, the slot map and the
// parameters - and the scheduler is pure in-memory. The transaction and its
// rollback are belt and braces, as in LiftRuleTests.
// =========================================================================
public sealed class TimelineTests
{
    private const string Site = TxHarness.Site;
    private const double Hours = 0.5;

    private sealed record Fixture(
        SiteParams P, PathGraph Graph, SlotNodeMap Slots, TravelModel Travel, List<Job> Workload);

    private static Fixture Build(TxHarness h)
    {
        var p = SiteParams.Load(SiteParams.DefaultPath());
        var graph = PathGraph.Load(h.Cx, h.Tx, Site);
        var slots = SlotNodeMap.Load(h.Cx, h.Tx, Site, graph);
        var travel = new TravelModel(p);
        var workload = TravelRun.BuildWorkload(
            p, new DemandSchedule(p, Hours), graph, slots, travel,
            TravelRun.LoadSlots(h.Cx, h.Tx, Site, "s.zone_id NOT IN ('DOCK','STAGE')"),
            TravelRun.LoadSlots(h.Cx, h.Tx, Site, "s.zone_id = 'DOCK'"),
            TravelRun.LoadSlots(h.Cx, h.Tx, Site, "s.zone_id = 'STAGE'"),
            balanceTies: false);
        return new Fixture(p, graph, slots, travel, workload);
    }

    private static Scheduler RunOnce(Fixture f, bool trace)
    {
        var sch = new Scheduler(f.Travel, f.P.ForkliftCount, liftPerCar: true, f.P.DockServiceSeconds);
        foreach (var template in f.Workload)
        {
            var job = template.CloneFresh();
            if (trace) job.Trace = new List<Job.EdgePass>();
            sch.Submit(job);
        }
        sch.Run();
        return sch;
    }

    /// <summary>
    /// THE ONE THAT MATTERS. Tracing must be observationally inert.
    ///
    /// Exact equality, not a tolerance: the two runs execute the same
    /// arithmetic in the same order over the same inputs, so the only honest
    /// expectation is bit-identical doubles. A tolerance here would hide
    /// precisely the kind of drift it exists to catch.
    /// </summary>
    [Fact]
    public void Tracing_does_not_move_a_single_number()
    {
        using var h = new TxHarness();
        var f = Build(h);

        var plain = RunOnce(f, trace: false).Completed.OrderBy(j => j.Seq).ToList();
        var traced = RunOnce(f, trace: true).Completed.OrderBy(j => j.Seq).ToList();

        Assert.Equal(plain.Count, traced.Count);
        Assert.NotEmpty(plain);
        for (var i = 0; i < plain.Count; i++)
        {
            var a = plain[i];
            var b = traced[i];
            Assert.Equal(a.Seq, b.Seq);
            Assert.Equal(a.StartedAt, b.StartedAt);
            Assert.Equal(a.FinishedAt, b.FinishedAt);
            Assert.Equal(a.TruckWait, b.TruckWait);
            Assert.Equal(a.DockWait, b.DockWait);
            Assert.Equal(a.AisleWait, b.AisleWait);
            Assert.Equal(a.LiftWait, b.LiftWait);
            Assert.Equal(a.LiftService, b.LiftService);
            Assert.Equal(a.LiftEdges, b.LiftEdges);
            Assert.Equal(a.AisleEdges, b.AisleEdges);
            Assert.Equal(a.ChosenCar, b.ChosenCar);
            Assert.Null(a.Trace);
            Assert.NotNull(b.Trace);
        }
    }

    /// <summary>
    /// Every edge driven is traced exactly once, in the order it was driven.
    /// The drill-down indexes the route by the pass's position, so a missing
    /// or reordered pass would put a forklift on the wrong corridor while
    /// still looking entirely plausible.
    /// </summary>
    [Fact]
    public void Every_driven_edge_is_traced_once_and_in_order()
    {
        using var h = new TxHarness();
        var f = Build(h);
        var jobs = RunOnce(f, trace: true).Completed;

        Assert.NotEmpty(jobs);
        foreach (var j in jobs)
        {
            var trace = j.Trace!;
            Assert.Equal(j.Path.Count, trace.Count);
            for (var i = 0; i < trace.Count; i++)
            {
                Assert.Equal(i, trace[i].EdgeIndex);
                Assert.Equal(j.Path[i].Kind, trace[i].Kind);
                Assert.True(trace[i].ExitSeconds >= trace[i].EnterSeconds);
                if (i > 0)
                    Assert.True(trace[i].EnterSeconds >= trace[i - 1].ExitSeconds,
                        $"trip {j.Seq} entered edge {i} before it left edge {i - 1}");
            }
        }
    }

    /// <summary>
    /// The trace accounts for the whole task and for nothing more than the
    /// task: handling at each end, the time on each edge, and the gaps in
    /// between, which are the queue waits the servers charged independently.
    ///
    /// This is the identity the drill-down rests on. If it fails, the page is
    /// drawing a forklift at an instant the model never put it at.
    /// </summary>
    [Fact]
    public void Trace_reconciles_to_the_task_duration_and_to_the_recorded_waits()
    {
        using var h = new TxHarness();
        var f = Build(h);
        var jobs = RunOnce(f, trace: true).Completed;

        Assert.NotEmpty(jobs);
        foreach (var j in jobs)
        {
            var trace = j.Trace!;

            // The task ends exactly one drop-handling after the last edge.
            Assert.Equal(j.FinishedAt, trace[^1].ExitSeconds + f.Travel.DropHandling, 9);

            // Pick handling happens before the first edge is even asked for.
            Assert.True(trace[0].EnterSeconds >= j.StartedAt + f.Travel.PickHandling - 1e-9);

            // Gaps are queue waits, and they add up to what the servers
            // charged. Two independent accountings of the same seconds.
            var gaps = trace[0].EnterSeconds - (j.StartedAt + f.Travel.PickHandling);
            for (var i = 1; i < trace.Count; i++)
                gaps += trace[i].EnterSeconds - trace[i - 1].ExitSeconds;
            Assert.Equal(j.AisleWait + j.LiftWait, gaps, 9);

            // Holds plus handling plus waits is the whole task and no more.
            var holds = trace.Sum(t => t.ExitSeconds - t.EnterSeconds);
            Assert.Equal(j.FinishedAt - j.StartedAt,
                f.Travel.PickHandling + f.Travel.DropHandling + holds + gaps, 9);
        }
    }

    /// <summary>
    /// Only a contended resource can be queued for. An open-floor edge - the
    /// dock apron, a cross aisle, the staging link, the approach to a lift
    /// car - is traversed and never held, so a trace that marked one as queued
    /// would be inviting the page to draw a forklift waiting at a place where
    /// nothing can wait.
    /// </summary>
    [Fact]
    public void Only_lift_and_exclusive_aisle_edges_are_queued_for()
    {
        using var h = new TxHarness();
        var f = Build(h);
        var jobs = RunOnce(f, trace: true).Completed;

        var queuedKinds = jobs.SelectMany(j => j.Trace!)
            .Where(t => t.Queued).Select(t => t.Kind).Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.NotEmpty(queuedKinds);
        Assert.All(queuedKinds, k => Assert.True(k is "vrc_lift" or "aisle", $"'{k}' is not a contended resource"));

        var openKinds = jobs.SelectMany(j => j.Trace!)
            .Where(t => !t.Queued).Select(t => t.Kind).Distinct().ToList();
        Assert.All(openKinds, k => Assert.True(k is not "vrc_lift", "a lift traversal was not held"));
    }

    /// <summary>
    /// POSITIVE CONTROL for the page's floor logic. The drill-down decides
    /// which floor to draw a truck on from the floors of the nodes either side
    /// of the edge it is on, so a lift edge has to be the ONLY kind whose two
    /// endpoints are on different floors. If any other kind spanned floors,
    /// the plan would teleport a forklift between decks with no lift involved
    /// and nothing on screen would look wrong.
    /// </summary>
    [Fact]
    public void A_lift_edge_is_the_only_edge_that_changes_floor()
    {
        using var h = new TxHarness();
        var f = Build(h);

        var spanning = f.Graph.AllEdges
            .Where(e => f.Graph.FloorOf(e.FromNode) != f.Graph.FloorOf(e.ToNode))
            .ToList();
        Assert.NotEmpty(spanning);
        Assert.All(spanning, e => Assert.Equal("vrc_lift", e.Kind));

        // And the converse: a lift edge never fails to change floor.
        Assert.All(f.Graph.AllEdges.Where(TravelModel.IsLift),
            e => Assert.NotEqual(f.Graph.FloorOf(e.FromNode), f.Graph.FloorOf(e.ToNode)));
    }

    /// <summary>
    /// The fleet bound is visible in the trace, which is what makes the plan's
    /// forklift count honest: at no instant may more trips be between their
    /// start and their finish than there are trucks to drive them.
    /// </summary>
    [Fact]
    public void Never_more_trips_in_flight_than_there_are_trucks()
    {
        using var h = new TxHarness();
        var f = Build(h);
        var jobs = RunOnce(f, trace: true).Completed;

        var edges = jobs.Select(j => (T: j.StartedAt, D: 1))
            .Concat(jobs.Select(j => (T: j.FinishedAt, D: -1)))
            .OrderBy(e => e.T).ThenBy(e => e.D)     // a finish at t frees the truck for a start at t
            .ToList();
        var live = 0; var peak = 0;
        foreach (var e in edges) { live += e.D; peak = Math.Max(peak, live); }

        Assert.True(peak <= f.P.ForkliftCount,
            $"{peak} trips were in flight at once against a fleet of {f.P.ForkliftCount}");
        Assert.True(peak > 0);
    }
}
