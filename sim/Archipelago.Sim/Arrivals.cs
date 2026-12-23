using System.Text.Json;

namespace Archipelago.Sim;

// =========================================================================
// STEP B — the arrival process.
//
// Until today params/site-01.json described CAPACITY and never described
// LOAD. Eight dock doors at 18 pallets/door-hour is a ceiling; it says
// nothing about how much actually turns up. Every Phase 1 number produced so
// far was therefore a capacity calculation, and running the simulation
// against capacity would have measured the building against itself.
//
// demand.inbound_pallets_per_hour is the load, and it is an ASSUMPTION like
// almost everything else. It is set to 60 against a 144/hour dock ceiling so
// the dock is not the first thing to saturate, which lets the inter-floor
// claim be tested on its own rather than hidden behind a queue at the door.
// =========================================================================

/// <summary>
/// The parameters the simulation reads at run time. Deliberately a thin
/// projection of params/site-01.json rather than a mirror of it: a field
/// appears here only when something executes against it, so an unused
/// parameter cannot quietly look load-bearing.
/// </summary>
public sealed record SiteParams(
    string SiteId,
    double InboundPalletsPerHour,
    int PalletsPerInboundReceipt,
    double OutboundOrdersPerHour,
    int LinesPerOutboundOrder,
    int PalletsPerOutboundLine,
    int RunSeed,
    double ForkliftSpeedMetresPerSecond,
    int PickHandlingSeconds,
    int DropHandlingSeconds,
    // ADDED for Step C. The travel model has to know how many trucks exist.
    // Without that bound every pallet starts moving the instant it appears,
    // and the aisle contention measured is contention in a building with an
    // unbounded fleet.
    int ForkliftCount,
    bool AisleSegmentExclusive,
    double VrcThroughputPerHour,
    double VrcAvailability,
    // ADDED for Step E (the sweep). Three values that have been in
    // params/site-01.json since the first commit and that NO code had ever
    // read, which is exactly why the dock ceiling has only ever been an
    // arithmetic claim — "8 doors x 18 = 144 pallets/hour" — and never a
    // modelled queue that could be measured against the lifts.
    //
    //   DockDoors / PalletsPerDoorHour -> dock.dock_doors, dock.pallets_per_door_hour
    //   VrcCount                       -> inter_floor_transport.vertical_reciprocating_conveyors
    //
    // DEFAULTED, deliberately. A record's positional constructor is a public
    // contract and another agent is writing Costing.cs against this type right
    // now; appending REQUIRED positional parameters would break their file
    // mid-write for no benefit. The defaults are the site-01 values and
    // SiteParams.Load always passes all three explicitly, so a default is
    // never what an actual run computes with.
    int DockDoors = 8,
    double PalletsPerDoorHour = 18,
    int VrcCount = 2)
{
    /// <summary>
    /// The declared dock ceiling, in pallets per hour. This is the number the
    /// README has quoted as "144/hour" since before anything was simulated;
    /// it is derived here rather than written down so that moving either
    /// parameter moves the ceiling.
    /// </summary>
    public double DockCapacityPerHour => DockDoors * PalletsPerDoorHour;

    /// <summary>
    /// Seconds of door occupancy per pallet, which is the dock's service time
    /// once it is modelled as a queue instead of a ceiling.
    ///
    /// READ THE BASIS BEFORE QUOTING ANY DOCK WAIT. The declared basis of
    /// pallets_per_door_hour is "forklift cycle to staging, not to slot", so
    /// the 18/door-hour figure ALREADY contains a handling cycle that this
    /// simulation also models explicitly as pick handling, travel and drop.
    /// Charging both therefore double-counts handling at the door, and every
    /// dock wait this model reports is an UPPER BOUND on a door-only
    /// constraint. Upper bound is the safe direction — it can only make the
    /// dock look like it binds sooner than it really does, so a finding that
    /// the dock does NOT bind is strengthened by the overcharge, not weakened.
    /// </summary>
    public double DockServiceSeconds => PalletsPerDoorHour <= 0
        ? 0
        : 3600.0 / PalletsPerDoorHour;
    public static SiteParams Load(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        var demand = root.GetProperty("demand");
        var mh = root.GetProperty("material_handling");
        var vrc = root.GetProperty("inter_floor_transport");

        return new SiteParams(
            SiteId: root.GetProperty("site").GetProperty("site_id").GetString()!,
            InboundPalletsPerHour: demand.GetProperty("inbound_pallets_per_hour").GetDouble(),
            PalletsPerInboundReceipt: demand.GetProperty("pallets_per_inbound_receipt").GetInt32(),
            OutboundOrdersPerHour: demand.GetProperty("outbound_orders_per_hour").GetDouble(),
            LinesPerOutboundOrder: demand.GetProperty("lines_per_outbound_order").GetInt32(),
            PalletsPerOutboundLine: demand.GetProperty("pallets_per_outbound_line").GetInt32(),
            RunSeed: demand.GetProperty("run_seed").GetInt32(),
            ForkliftSpeedMetresPerSecond: mh.GetProperty("forklift_speed_m_s").GetDouble(),
            PickHandlingSeconds: mh.GetProperty("pick_handling_seconds").GetInt32(),
            DropHandlingSeconds: mh.GetProperty("drop_handling_seconds").GetInt32(),
            ForkliftCount: mh.GetProperty("forklift_count").GetInt32(),
            AisleSegmentExclusive: mh.GetProperty("aisle_segment_exclusive").GetBoolean(),
            VrcThroughputPerHour: vrc.GetProperty("vrc_throughput_pallets_per_hour").GetDouble(),
            VrcAvailability: vrc.GetProperty("vrc_availability").GetDouble(),
            DockDoors: root.GetProperty("dock").GetProperty("dock_doors").GetInt32(),
            PalletsPerDoorHour: root.GetProperty("dock").GetProperty("pallets_per_door_hour").GetDouble(),
            VrcCount: vrc.GetProperty("vertical_reciprocating_conveyors").GetInt32());
    }

    /// <summary>Walks up from the executing assembly to find the repo root.</summary>
    public static string DefaultPath() => Path.Combine(RepoRoot(), "params", "site-01.json");

    /// <summary>
    /// The repo root, found the same way DefaultPath finds it — by walking up
    /// until params/site-01.json appears. Exposed because the sweep has to put
    /// its CSV under out/&lt;site&gt;/ and guessing a relative path from the
    /// process working directory produces files wherever `dotnet run` was
    /// invoked from, which is not the same place twice.
    /// </summary>
    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "params", "site-01.json")))
            dir = dir.Parent;
        if (dir is null)
            throw new FileNotFoundException("could not locate params/site-01.json above " + AppContext.BaseDirectory);
        return dir.FullName;
    }
}

/// <summary>
/// A Poisson arrival process with a seeded generator.
///
/// Poisson is the memoryless default and it is wrong here in a direction
/// worth stating rather than hiding: real arrivals at an island site cluster
/// around ferry landings, so the true process is burstier than this one.
/// A burstier process queues worse at the same mean, so any congestion this
/// model finds is a LOWER BOUND on the congestion the real site would see.
/// That is the safe direction for a finding to be wrong in, and it is the
/// reason the process is named in the parameters instead of assumed.
///
/// The seed is a run parameter and is logged with every run. Changing it is
/// a different experiment, not a different answer.
/// </summary>
public sealed class PoissonArrivals
{
    private readonly Random _rng;
    private readonly double _ratePerSecond;

    public PoissonArrivals(double ratePerHour, int seed)
    {
        if (ratePerHour <= 0) throw new ArgumentOutOfRangeException(nameof(ratePerHour));
        _ratePerSecond = ratePerHour / 3600.0;
        _rng = new Random(seed);
    }

    /// <summary>
    /// Seconds until the next arrival. Exponential inter-arrival times are
    /// what make the counting process Poisson; sampling a count per hour and
    /// spreading it evenly would reproduce the mean and destroy the queueing
    /// behaviour, which is the only reason to simulate at all.
    /// </summary>
    public double NextIntervalSeconds()
    {
        // 1 - NextDouble() so the sample is in (0,1] and never log(0).
        return -Math.Log(1.0 - _rng.NextDouble()) / _ratePerSecond;
    }

    /// <summary>Arrival times, in seconds from zero, across a window.</summary>
    public IEnumerable<double> Within(double windowSeconds)
    {
        var t = 0.0;
        while (true)
        {
            t += NextIntervalSeconds();
            if (t > windowSeconds) yield break;
            yield return t;
        }
    }
}

public sealed record InboundArrival(double AtSeconds, int Pallets);
public sealed record OutboundArrival(double AtSeconds, int Lines, int PalletsPerLine);

/// <summary>Both arrival streams for one run, from one seed.</summary>
public sealed class DemandSchedule
{
    public IReadOnlyList<InboundArrival> Inbound { get; }
    public IReadOnlyList<OutboundArrival> Outbound { get; }
    public int Seed { get; }
    public double WindowHours { get; }

    /// <summary>
    /// True when this schedule is a FIXED BATCH rather than a rate.
    ///
    /// The distinction is not cosmetic. A rate has no total, so every
    /// completion statistic it produces is a function of the horizon; a batch
    /// has a total and no horizon at all, which is why WindowHours is 0 here
    /// and why anything that divides by it has to ask this first.
    /// </summary>
    public bool IsFixedBatch { get; private init; }

    /// <summary>Inbound pallets the batch was asked for; 0 for a rate schedule.</summary>
    public int BatchInboundPallets { get; private init; }

    /// <summary>
    /// The fixed-batch constructor. Private because a batch is built through
    /// <see cref="FixedBatch"/>, which is where the composition rules live.
    /// </summary>
    private DemandSchedule(int seed, IReadOnlyList<InboundArrival> inbound,
                           IReadOnlyList<OutboundArrival> outbound, int batchPallets)
    {
        Seed = seed;
        WindowHours = 0;
        Inbound = inbound;
        Outbound = outbound;
        IsFixedBatch = true;
        BatchInboundPallets = batchPallets;
    }

    /// <summary>
    /// A FIXED AMOUNT of material instead of an open-ended stream.
    ///
    /// WHY THIS EXISTS, because it is the whole point. Against an
    /// oversubscribed lift a Poisson stream has NO STEADY STATE: 742 of the
    /// sweep's 1,035 cells were labelled unstable, every mean wait printed
    /// there is a function of the 8-hour horizon rather than of the building,
    /// and almost nothing can honestly be quoted. A finite batch cannot
    /// produce an unbounded queue, because there is nothing left to arrive.
    /// The question stops being "what is the steady-state wait", which has no
    /// answer at these parameters, and becomes MAKESPAN: given N pallets, when
    /// is the last one stored, what was busiest over that span, and how long
    /// did the queues get. Those always have answers.
    ///
    /// EVERY PALLET IS AVAILABLE AT t = 0. That is the pure fixed-input
    /// reading and it is deliberate: releasing the batch over a window would
    /// smuggle a rate back in through the window length, and the makespan
    /// would then measure the release schedule rather than the building. It
    /// also matches the island story this site is built around — a barge or a
    /// ferry lands its whole load and leaves. ASSUMPTION: nothing in
    /// params/site-01.json states how material presents itself at the door.
    ///
    /// THE SEEDED RNG STILL MATTERS, which is why it is still here. The total
    /// no longer varies with the seed — that is the point — but the ORDER the
    /// work is dispatched in and the COMPOSITION of it (which rack slot each
    /// pallet is bound for, and therefore whether it crosses a lift at all)
    /// both do. Sequence still decides which car saturates and which door
    /// drains last.
    ///
    /// <paramref name="outboundPalletsPerInboundPallet"/> sizes the companion
    /// pick batch. Pass 0 for raw material only. It is NOT optional in the
    /// physics: phase1-findings records that the declared 48 pallets/hour pick
    /// stream alone exceeds one car's capacity, so a batch model that quietly
    /// dropped the picks would report a makespan for a different building.
    /// </summary>
    public static DemandSchedule FixedBatch(
        SiteParams p, int inboundPallets, double outboundPalletsPerInboundPallet, int seed)
    {
        if (inboundPallets < 0)
            throw new ArgumentOutOfRangeException(nameof(inboundPallets), inboundPallets,
                "a batch of negative pallets is not a smaller batch");
        if (outboundPalletsPerInboundPallet < 0)
            throw new ArgumentOutOfRangeException(nameof(outboundPalletsPerInboundPallet),
                outboundPalletsPerInboundPallet, "a negative pick share is not a share");
        if (p.PalletsPerInboundReceipt < 1)
            throw new ArgumentOutOfRangeException(nameof(p), p.PalletsPerInboundReceipt,
                "a receipt of no pallets cannot carry a batch");

        // ---- inbound: full trailers, then whatever is left over.
        //
        // The remainder is carried rather than rounded away. Rounding N up to
        // a whole number of trailers would make the swept batch sizes disagree
        // with the N they are labelled with, and the makespan-per-pallet curve
        // is exactly the thing the batch-size question is about.
        var inbound = new List<InboundArrival>();
        var left = inboundPallets;
        while (left > 0)
        {
            var load = Math.Min(p.PalletsPerInboundReceipt, left);
            inbound.Add(new InboundArrival(0.0, load));
            left -= load;
        }

        // ---- outbound: the companion pick batch, in whole orders plus a
        // short one. Orders are the unit the parameters describe, so the batch
        // is expressed in them rather than in loose pallets.
        var outbound = new List<OutboundArrival>();
        var perLine = Math.Max(1, p.PalletsPerOutboundLine);
        var outLeft = (int)Math.Round(inboundPallets * outboundPalletsPerInboundPallet,
                                      MidpointRounding.AwayFromZero);
        while (outLeft > 0)
        {
            var lines = Math.Min(Math.Max(1, p.LinesPerOutboundOrder),
                                 Math.Max(1, (int)Math.Ceiling(outLeft / (double)perLine)));
            outbound.Add(new OutboundArrival(0.0, lines, perLine));
            outLeft -= lines * perLine;
        }

        return new DemandSchedule(seed, inbound, outbound, inboundPallets);
    }

    public DemandSchedule(SiteParams p, double windowHours)
    {
        Seed = p.RunSeed;
        WindowHours = windowHours;
        var window = windowHours * 3600.0;

        // Receipts, not pallets, are what arrive: a truck turns up with a
        // load. Modelling pallets as independent arrivals would smooth away
        // the lumpiness that makes a dock queue.
        var receiptsPerHour = p.InboundPalletsPerHour / p.PalletsPerInboundReceipt;

        // Two independent streams need two independent generators, or the
        // outbound schedule becomes a deterministic function of the inbound
        // one and varying one varies both.
        var inbound = new PoissonArrivals(receiptsPerHour, p.RunSeed);
        var outbound = new PoissonArrivals(p.OutboundOrdersPerHour, unchecked(p.RunSeed * 31 + 17));

        Inbound = inbound.Within(window)
            .Select(t => new InboundArrival(t, p.PalletsPerInboundReceipt)).ToList();
        Outbound = outbound.Within(window)
            .Select(t => new OutboundArrival(t, p.LinesPerOutboundOrder, p.PalletsPerOutboundLine)).ToList();
    }

    public int InboundPallets => Inbound.Sum(a => a.Pallets);
    public int OutboundPallets => Outbound.Sum(a => a.Lines * a.PalletsPerLine);

    public void PrintSummary(TextWriter w)
    {
        // A batch has no window, so there is no rate to print. Dividing by
        // WindowHours here would print "∞ pallets/h", which is not a smaller
        // version of the truth.
        if (IsFixedBatch)
        {
            w.WriteLine($"fixed batch — seed {Seed}, all material available at t = 0");
            w.WriteLine($"  inbound receipts   {Inbound.Count,6}   pallets {InboundPallets,6}   " +
                        $"(requested {BatchInboundPallets})");
            w.WriteLine($"  outbound orders    {Outbound.Count,6}   pallets {OutboundPallets,6}");
            return;
        }

        w.WriteLine($"demand schedule — seed {Seed}, window {WindowHours:0.#} h");
        w.WriteLine($"  inbound receipts   {Inbound.Count,6}   pallets {InboundPallets,6}   " +
                    $"{InboundPallets / WindowHours,6:0.0} pallets/h");
        w.WriteLine($"  outbound orders    {Outbound.Count,6}   pallets {OutboundPallets,6}   " +
                    $"{OutboundPallets / WindowHours,6:0.0} pallets/h");
    }
}
