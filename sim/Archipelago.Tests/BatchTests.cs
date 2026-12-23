using Archipelago.Sim;

namespace Archipelago.Tests;

// =========================================================================
// THE FIXED-INPUT BATCH MODEL, under test.
//
// What is worth asserting here is not "the numbers are these numbers" — they
// move with the parameters and pinning them would make the suite a snapshot
// of one afternoon. What is worth asserting is the set of PROPERTIES that
// make a batch model answerable where the streaming model was not:
//
//   * the total is exact and seed-independent. That is the entire reason for
//     the change. Poisson arrivals missed their declared mean by 11% in one
//     8-hour window and by 40.9% across 24 seeds; a batch of N pallets is N
//     pallets in every seed or the model has not done the one thing it exists
//     to do.
//   * the seed still moves the ORDER and the COMPOSITION. A fixed total that
//     also fixed the route choice would be a single deterministic run wearing
//     24 seeds' clothes, and reporting a distribution over it would be
//     reporting a distribution over nothing.
//   * every job completes. A finite workload must drain; if it does not, the
//     makespan is a truncation and not a measurement.
//   * no utilisation exceeds 1. The sweep could print utilisations over 100%
//     because it divided busy time by a chosen window. Measured against the
//     makespan that is arithmetically impossible, and a test says so.
//   * the makespan is at least every resource's own busy time. That is the
//     floor the critical-path claim rests on.
//
// Every test rolls back, like every other test in this suite. These read the
// path graph and write nothing at all, so the rollback is belt and braces.
// =========================================================================

public sealed class FixedBatchScheduleTests
{
    private static SiteParams Params() => SiteParams.Load(SiteParams.DefaultPath());

    /// <summary>
    /// THE HEADLINE PROPERTY. Twenty seeds, one requested total, twenty exact
    /// matches.
    ///
    /// This is the test that distinguishes the batch model from the thing it
    /// replaces. The Poisson schedule at the same declared load produced
    /// 49.5 to 74.25 pallets/hour across 24 seeds — the project's own measured
    /// 40.9% spread. If a fixed batch wobbled by even one pallet, every
    /// makespan-per-pallet figure would carry that wobble and the change would
    /// have bought nothing.
    /// </summary>
    [Fact]
    public void FixedBatchDeliversExactlyTheRequestedPalletsInEverySeed()
    {
        var p = Params();
        for (var s = 0; s < 20; s++)
        {
            var b = DemandSchedule.FixedBatch(p, 480, 0.8, p.RunSeed + s);
            Assert.True(b.IsFixedBatch);
            Assert.Equal(480, b.InboundPallets);
            Assert.Equal(480, b.BatchInboundPallets);
        }
    }

    /// <summary>
    /// A batch has no window, so there is no rate and WindowHours must not be
    /// used as one. A non-zero window here would make every "per hour" figure
    /// in the report divide by a number nobody chose.
    /// </summary>
    [Fact]
    public void FixedBatchHasNoWindowAndArrivesEntirelyAtTimeZero()
    {
        var b = DemandSchedule.FixedBatch(Params(), 120, 0.8, 1);
        Assert.Equal(0.0, b.WindowHours);
        Assert.All(b.Inbound, a => Assert.Equal(0.0, a.AtSeconds));
        Assert.All(b.Outbound, a => Assert.Equal(0.0, a.AtSeconds));
    }

    /// <summary>
    /// Trailer composition: full loads plus a short last one, and the
    /// remainder carried rather than rounded away. Rounding N up to whole
    /// trailers would make a swept batch size disagree with its own label,
    /// which is exactly the axis the knee question is measured on.
    /// </summary>
    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(59)]
    [InlineData(480)]
    [InlineData(1728)]
    public void InboundIsWholeTrailersPlusTheRemainder(int pallets)
    {
        var p = Params();
        var b = DemandSchedule.FixedBatch(p, pallets, 0, 1);
        Assert.Equal(pallets, b.InboundPallets);
        Assert.Equal((int)Math.Ceiling(pallets / (double)p.PalletsPerInboundReceipt), b.Inbound.Count);
        Assert.All(b.Inbound, a => Assert.InRange(a.Pallets, 1, p.PalletsPerInboundReceipt));
    }

    /// <summary>
    /// A pick share of zero is raw material only — the owner's question in its
    /// narrowest reading — and it has to produce NO outbound work rather than
    /// a little.
    /// </summary>
    [Fact]
    public void PickShareOfZeroProducesNoOutboundWork()
    {
        var b = DemandSchedule.FixedBatch(Params(), 480, 0, 1);
        Assert.Empty(b.Outbound);
        Assert.Equal(0, b.OutboundPallets);
    }

    /// <summary>
    /// The companion pick batch lands on the requested size, up to one line's
    /// worth of granularity.
    ///
    /// NOT exact equality, and the reason is in the units: an order is
    /// lines x pallets_per_line pallets, so a target that is not a multiple of
    /// pallets_per_line cannot be hit exactly without emitting a half pallet.
    /// The assertion is therefore the honest one — never short, and over by
    /// less than one line — rather than an equality that would only hold for
    /// the batch sizes that happen to divide.
    /// </summary>
    [Theory]
    [InlineData(480, 0.8)]
    [InlineData(101, 0.8)]
    [InlineData(60, 0.5)]
    [InlineData(1728, 1.0)]
    public void OutboundBatchLandsOnTheRequestedShare(int pallets, double share)
    {
        var p = Params();
        var b = DemandSchedule.FixedBatch(p, pallets, share, 1);
        var target = (int)Math.Round(pallets * share, MidpointRounding.AwayFromZero);
        Assert.InRange(b.OutboundPallets, target, target + p.PalletsPerOutboundLine - 1);
    }

    [Fact]
    public void NegativeBatchAndNegativeShareAreRefused()
    {
        var p = Params();
        Assert.Throws<ArgumentOutOfRangeException>(() => DemandSchedule.FixedBatch(p, -1, 0.8, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => DemandSchedule.FixedBatch(p, 10, -0.1, 1));
    }

    /// <summary>
    /// THE TWO MODELS SIDE BY SIDE, which is the clearest single statement of
    /// what the change bought.
    ///
    /// The Poisson path still works and is still reachable — the streaming
    /// question ("can the site sustain this rate indefinitely") is a different
    /// question, not a retired one, and a change that silently broke it would
    /// delete an answer rather than add one. Over twenty seeds it produces
    /// twenty different totals from one declared rate. The batch path over the
    /// same twenty seeds produces one total, exactly as requested. That is the
    /// difference between a quantity you can quote and one you cannot.
    /// </summary>
    [Fact]
    public void ARateHasNoFixedTotalAndABatchDoes()
    {
        var p = Params();
        var poisson = new DemandSchedule(p, 8.0);
        Assert.False(poisson.IsFixedBatch);
        Assert.Equal(8.0, poisson.WindowHours);
        Assert.True(poisson.Inbound.Count > 0);

        var rateTotals = new HashSet<int>();
        var batchTotals = new HashSet<int>();
        for (var s = 0; s < 20; s++)
        {
            rateTotals.Add(new DemandSchedule(p with { RunSeed = p.RunSeed + s }, 8.0).InboundPallets);
            batchTotals.Add(DemandSchedule.FixedBatch(p, 480, 0.8, p.RunSeed + s).InboundPallets);
        }

        Assert.True(rateTotals.Count > 1,
            "the Poisson path returned one total across 20 seeds, which would mean the arrival " +
            "process has stopped being random");
        Assert.Single(batchTotals);
        Assert.Equal(480, batchTotals.Single());
    }
}

/// <summary>
/// The model itself, run against the live path graph.
///
/// Small batches on purpose: these assert PROPERTIES, and a property that
/// holds at N = 60 and fails at N = 480 would be a property about batch size,
/// which the sweep measures separately. The run numbers belong in the report,
/// not in an assertion that would pin this afternoon's parameters.
/// </summary>
public sealed class BatchModelTests
{
    private const int Pallets = 60;

    private sealed record Fixture(
        SiteParams P, PathGraph Graph, SlotNodeMap Slots, TravelModel Travel,
        List<string> Rack, List<string> Dock, List<string> Stage);

    private static Fixture Load(TxHarness h)
    {
        var p = SiteParams.Load(SiteParams.DefaultPath());
        var graph = PathGraph.Load(h.Cx, h.Tx, TxHarness.Site);
        var slots = SlotNodeMap.Load(h.Cx, h.Tx, TxHarness.Site, graph);
        return new Fixture(
            p, graph, slots, new TravelModel(p),
            TravelRunSlots(h, "s.zone_id NOT IN ('DOCK','STAGE')"),
            TravelRunSlots(h, "s.zone_id = 'DOCK'"),
            TravelRunSlots(h, "s.zone_id = 'STAGE'"));
    }

    /// <summary>
    /// TravelRun.LoadSlots is internal, so the tests read the same three pools
    /// with the same query shape. One query, written once here, rather than
    /// three scattered literals.
    /// </summary>
    private static List<string> TravelRunSlots(TxHarness h, string predicate) =>
        h.Strings($"SELECT s.slot_id FROM loc.slot s WHERE s.site_id = '{TxHarness.Site}' " +
                  $"AND {predicate} ORDER BY s.slot_id").ToList();

    private static BatchRep Run(Fixture f, int seed, bool dock = true, double picks = 0.8)
    {
        var cfg = new BatchConfig(Pallets, picks, f.P.ForkliftCount, f.P.VrcCount, dock);
        return BatchModel.RunOne(cfg, f.P, f.Graph, f.Slots, f.Travel,
                                 f.Rack, f.Dock, f.Stage, seed);
    }

    /// <summary>
    /// A FINITE WORKLOAD DRAINS. Every job completes, the makespan is finite,
    /// and the run terminates — which is precisely what an oversubscribed
    /// server fed by a Poisson stream does not do. If this ever fails, the
    /// reported makespan is a truncation rather than a measurement.
    /// </summary>
    [Fact]
    public void EveryJobInAFixedBatchCompletes()
    {
        using var h = new TxHarness();
        var f = Load(h);
        var r = Run(f, f.P.RunSeed);

        Assert.Equal(r.Jobs, r.Completed);
        Assert.True(r.MakespanInbound > 0);
        Assert.True(double.IsFinite(r.MakespanInbound));
        Assert.True(r.MakespanAll >= r.MakespanInbound);
        h.Rollback();
    }

    /// <summary>
    /// UTILISATION CANNOT EXCEED 1 when it is measured against the makespan.
    ///
    /// The sweep printed utilisations above 100% because it divided busy time
    /// by an arrival window it had chosen, and a queue that drained past the
    /// window overran it. A batch has no chosen window, so busy/span is a
    /// fraction by construction — and the point of asserting it is that this
    /// is the property that makes the figure quotable at all.
    /// </summary>
    [Fact]
    public void NoResourceUtilisationExceedsOneOverTheMakespan()
    {
        using var h = new TxHarness();
        var f = Load(h);
        var r = Run(f, f.P.RunSeed);

        Assert.All(r.Resources, x => Assert.InRange(x.Utilisation, 0.0, 1.0 + 1e-9));
        Assert.InRange(r.FleetUtilisation, 0.0, 1.0 + 1e-9);
        Assert.InRange(r.UtilLeaderUtilisation, 0.0, 1.0 + 1e-9);
        h.Rollback();
    }

    /// <summary>
    /// THE FLOOR THE CRITICAL-PATH CLAIM RESTS ON. One server does one pallet
    /// at a time, so the makespan can never be shorter than any single
    /// resource's own busy time. The report quotes "the makespan is the worst
    /// car's work queue"; this is the inequality that makes that sentence
    /// meaningful rather than a coincidence of one run.
    /// </summary>
    [Fact]
    public void MakespanIsAtLeastEveryResourcesOwnBusyTime()
    {
        using var h = new TxHarness();
        var f = Load(h);
        var r = Run(f, f.P.RunSeed);

        Assert.All(r.Resources, x => Assert.True(
            x.BusySeconds <= r.MakespanAll + 1e-6,
            $"{x.Kind}:{x.Key} was busy {x.BusySeconds:0.0} s inside a {r.MakespanAll:0.0} s makespan"));
        h.Rollback();
    }

    /// <summary>
    /// Same seed, same answer. The run seed is a parameter of the experiment,
    /// so two runs of one seed that disagreed would make every distribution in
    /// the report unreproducible.
    /// </summary>
    [Fact]
    public void TheSameSeedProducesTheSameMakespan()
    {
        using var h = new TxHarness();
        var f = Load(h);
        var a = Run(f, 4242);
        var b = Run(f, 4242);

        Assert.Equal(a.MakespanInbound, b.MakespanInbound, 6);
        Assert.Equal(a.FirstStoredSeconds, b.FirstStoredSeconds, 6);
        Assert.Equal(a.LiftCrossings, b.LiftCrossings, 6);
        h.Rollback();
    }

    /// <summary>
    /// THE SEED STILL MATTERS, WHICH IS WHY DISTRIBUTIONS ARE STILL REPORTED.
    ///
    /// A fixed total fixes the amount of work and nothing else: the dispatch
    /// order and the destination slots both still move, so the makespan still
    /// has a spread. If this failed — if every seed gave one answer — then
    /// reporting "mean +/- sd over 24 seeds" would be reporting a spread of
    /// zero dressed up as a measurement, and one run would do.
    /// </summary>
    [Fact]
    public void DifferentSeedsStillMoveTheAnswerEvenThoughTheTotalIsFixed()
    {
        using var h = new TxHarness();
        var f = Load(h);
        var makespans = new List<double>();
        for (var s = 0; s < 6; s++) makespans.Add(Run(f, f.P.RunSeed + s).MakespanInbound);

        Assert.True(makespans.Distinct().Count() > 1,
            "every seed produced an identical makespan, so the seeded order and composition are " +
            "not reaching the model and a distribution over seeds would be a distribution over one run");
        h.Rollback();
    }

    /// <summary>
    /// Raw material only is strictly less work than raw material plus picks,
    /// so it must finish sooner. Obvious, and worth pinning: the companion
    /// pick batch is derived from declared parameters and a sign error in that
    /// derivation would be invisible in every other assertion here.
    /// </summary>
    [Fact]
    public void DroppingThePickBatchShortensTheMakespan()
    {
        using var h = new TxHarness();
        var f = Load(h);
        var withPicks = Run(f, f.P.RunSeed, picks: 0.8);
        var rawOnly = Run(f, f.P.RunSeed, picks: 0.0);

        Assert.True(rawOnly.Jobs < withPicks.Jobs);
        Assert.True(rawOnly.MakespanInbound < withPicks.MakespanInbound);
        h.Rollback();
    }

    /// <summary>
    /// THE LIFT QUEUE IS CAPPED BY THE FLEET, not by demand.
    ///
    /// phase1-findings' first finding, independently reproduced under a fixed
    /// input: with six trucks and the truck riding the car, at most five
    /// pallets can be waiting for a lift however much material is on the
    /// floor. It is asserted here because it is the clearest case in the whole
    /// project of a queue statistic that measures a parameter rather than the
    /// building — and the moment the hand-off-at-the-lift question is settled
    /// the other way, this test should fail and be rewritten, not deleted.
    /// </summary>
    [Fact]
    public void TheLiftQueueCannotExceedTheFleetMinusOne()
    {
        using var h = new TxHarness();
        var f = Load(h);
        var r = Run(f, f.P.RunSeed);

        Assert.All(r.Resources.Where(x => x.Kind == "lift"),
            x => Assert.True(x.MaxQueue <= f.P.ForkliftCount - 1,
                $"lift {x.Key} queued {x.MaxQueue} with a fleet of {f.P.ForkliftCount}"));
        h.Rollback();
    }

    /// <summary>
    /// The batch model reads the graph and writes nothing. Asserted against
    /// the three operational tables the hand-off names, inside the test's own
    /// transaction.
    /// </summary>
    [Fact]
    public void TheBatchModelWritesNoOperationalRows()
    {
        using var h = new TxHarness();
        var f = Load(h);
        Run(f, f.P.RunSeed);

        Assert.Equal(0L, h.Scalar<long>("SELECT count(*) FROM inv.movement"));
        Assert.Equal(0L, h.Scalar<long>("SELECT count(*) FROM inv.stored_item"));
        Assert.Equal(0L, h.Scalar<long>("SELECT count(*) FROM wrk.work_q"));
        h.Rollback();
    }
}

/// <summary>
/// The distribution helper. Small, and worth testing because every number the
/// batch report quotes passes through it.
/// </summary>
public sealed class BatchStatsTests
{
    [Fact]
    public void MeanSdRangeAndCvAreTheTextbookValues()
    {
        var d = BatchStats.Of(new[] { 2.0, 4.0, 4.0, 4.0, 5.0, 5.0, 7.0, 9.0 });
        Assert.Equal(5.0, d.Mean, 9);
        // Sample sd (n-1) of that set is sqrt(32/7) = 2.138..., not the
        // population 2.0. The report estimates the spread of the PROCESS, not
        // of these eight numbers, so n-1 is the right denominator.
        Assert.Equal(Math.Sqrt(32.0 / 7.0), d.Sd, 9);
        Assert.Equal(2.0, d.Min, 9);
        Assert.Equal(9.0, d.Max, 9);
        Assert.Equal(8, d.N);
        Assert.Equal(d.Sd / d.Mean, d.Cv, 9);
        Assert.Equal(7.0 / 5.0, d.RangeFraction, 9);
    }

    [Fact]
    public void AnEmptySetAndASingleValueDoNotDivideByZero()
    {
        var empty = BatchStats.Of(Array.Empty<double>());
        Assert.Equal(0, empty.N);
        Assert.Equal(0.0, empty.Cv);
        Assert.Equal(0.0, empty.RangeFraction);

        var one = BatchStats.Of(new[] { 3.0 });
        Assert.Equal(1, one.N);
        Assert.Equal(0.0, one.Sd);
        Assert.Equal(0.0, one.Cv);
    }

    [Fact]
    public void PercentileIsTheNearestRankAndClampsAtBothEnds()
    {
        var a = new[] { 1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 7.0, 8.0, 9.0, 10.0 };
        Assert.Equal(10.0, BatchStats.Percentile(a, 0.95), 9);
        Assert.Equal(5.0, BatchStats.Percentile(a, 0.5), 9);
        Assert.Equal(1.0, BatchStats.Percentile(a, 0.0), 9);
        Assert.Equal(0.0, BatchStats.Percentile(Array.Empty<double>(), 0.5), 9);
    }
}
