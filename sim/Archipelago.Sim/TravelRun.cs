using System.Globalization;
using Npgsql;

namespace Archipelago.Sim;

/// <summary>
/// Step C: travel time, the lift queue, and the aisle-congestion count.
///
/// This is the run that turns "aisle congestion is an uncounted candidate"
/// into a number. It does not touch inventory and writes no ledger row,
/// because moving a pallet across a floor is not a quantity change — the
/// quantity never leaves the stored item. It writes work-queue rows only, and
/// rolls them back unless told otherwise.
///
/// WHAT THE SCHEMA CANNOT HOLD: wrk.work_q has a single duration_s column and
/// a trip has four durations worth distinguishing — travel, handling, lift
/// wait and aisle wait. duration_s therefore carries the TOTAL task duration,
/// which is the honest reading of "how long did this task take", and the
/// breakdown is reported to the console and, with --csv, to a file. Splitting
/// it would need columns that db/001_schema.sql does not have, and the
/// handoff forbids editing that file; this is reported rather than worked
/// around.
/// </summary>
public static class TravelRun
{
    private const string Item = "CONSUM-GAS";

    /// <summary>
    /// Set once from params.site.site_id, then used for every query. A travel
    /// model that hard-codes the site would read one site's graph and label it
    /// with another's name the moment a second site exists.
    /// </summary>
    private static string Site = "FID-01";

    /// <summary>
    /// Service time of one lift, read off the capacity_per_hour column in
    /// ReportStaticFacts rather than written down here. If the four lift edges
    /// ever stop agreeing, that is a data change the report must show, not a
    /// constant this file quietly keeps believing.
    /// </summary>
    private static double LiftServiceSeconds;

    public static int Execute(string[] args)
    {
        var hours = ArgDouble(args, "--hours", 8.0);
        var commit = args.Contains("--commit");
        var csvPath = ArgString(args, "--csv", null);

        // Step B already wrote the parameter reader and the Poisson process.
        // Reusing them rather than writing a second copy is not tidiness: two
        // readers of the same file drift, and the day they disagree the
        // simulation is running on two different sets of parameters while
        // printing one seed.
        var paramsPath = SiteParams.DefaultPath();
        var p = SiteParams.Load(paramsPath);
        Site = p.SiteId;

        using var cx = Db.Open();
        using var tx = cx.BeginTransaction();

        var graph = PathGraph.Load(cx, tx, Site);
        var slots = SlotNodeMap.Load(cx, tx, Site, graph);
        var travel = new TravelModel(p);

        Console.WriteLine($"archipelago travel-time model — Step C ({(commit ? "COMMIT" : "ROLLBACK")})");
        Console.WriteLine(new string('=', 76));
        Console.WriteLine($"params            {paramsPath}");
        Console.WriteLine($"forklift speed    {F(p.ForkliftSpeedMetresPerSecond)} m/s   " +
                          $"handling {F(p.PickHandlingSeconds)}s pick + {F(p.DropHandlingSeconds)}s drop");
        Console.WriteLine($"fleet             {p.ForkliftCount} trucks    " +
                          $"aisle_segment_exclusive = {p.AisleSegmentExclusive}");
        Console.WriteLine($"graph             {graph.NodeCount} nodes, {graph.EdgeCount} edges " +
                          $"(undirected), {slots.Count} slots mapped");
        Console.WriteLine($"seed              {p.RunSeed}   horizon {F(hours)} h");
        Console.WriteLine();

        ReportStaticFacts(graph, travel);

        // --------------------------------------------------------------
        // Slot pools. Rack slots are taken uniformly, which reproduces the
        // 67%-above-ground split as a consequence of the slot master rather
        // than by asserting it: 1728 of 2592 positions are on floors 2 and 3.
        var rackSlots = LoadSlots(cx, tx, Site, "s.zone_id NOT IN ('DOCK','STAGE','FACTORY')");
        var dockSlots = LoadSlots(cx, tx, Site, "s.zone_id = 'DOCK'");
        var stageSlots = LoadSlots(cx, tx, Site, "s.zone_id = 'STAGE'");
        Console.WriteLine($"slot pools        {rackSlots.Count} rack/pick, {dockSlots.Count} dock, " +
                          $"{stageSlots.Count} staging");

        var demand = new DemandSchedule(p, hours);
        demand.PrintSummary(Console.Out);
        var jobs = BuildWorkload(p, demand, graph, slots, travel,
            rackSlots, dockSlots, stageSlots, balanceTies: false);
        var balanced = BuildWorkload(p, demand, graph, slots, travel,
            rackSlots, dockSlots, stageSlots, balanceTies: true);
        var liftTrips = jobs.Count(j => j.Path.Any(TravelModel.IsLift));
        Console.WriteLine($"trips generated   {jobs.Count}  " +
                          $"({jobs.Count(j => j.TaskType == "putaway")} putaway, " +
                          $"{jobs.Count(j => j.TaskType == "pick")} pick); " +
                          $"{liftTrips} cross a lift ({Pct(liftTrips, jobs.Count)})");
        // Identical lengths, different lifts: the proof that the tie-break
        // moves load without moving a single metre of travel.
        Console.WriteLine($"                  total path length identical under both tie-breaks: " +
                          $"{F(jobs.Sum(j => j.Path.Sum(e => e.LengthM)))} m vs " +
                          $"{F(balanced.Sum(j => j.Path.Sum(e => e.LengthM)))} m");
        Console.WriteLine();

        // --------------------------------------------------------------
        // Four scenarios, same workload. The two axes are both places where
        // the literal reading of the handoff and the physical building
        // disagree, and running all four is cheaper than arguing about which
        // reading is right.
        var scenarios = new (string Label, int Fleet, bool PerCar, bool Balanced)[]
        {
            ($"A  four lift servers, fleet {p.ForkliftCount}, first-found tie-break  (AS SPECIFIED)",
                p.ForkliftCount, false, false),
            ("B  four lift servers, unbounded fleet, first-found tie-break",
                0, false, false),
            ($"C  two lift cars, fleet {p.ForkliftCount}, first-found tie-break",
                p.ForkliftCount, true, false),
            ("D  two lift cars, unbounded fleet, first-found tie-break",
                0, true, false),
            ($"E  four lift servers, fleet {p.ForkliftCount}, BALANCED tie-break",
                p.ForkliftCount, false, true),
            ("F  four lift servers, unbounded fleet, BALANCED tie-break",
                0, false, true),
            ("G  two lift cars, unbounded fleet, BALANCED tie-break",
                0, true, true),
        };

        Scheduler? primary = null;
        foreach (var (label, fleet, perCar, bal) in scenarios)
        {
            var sch = Run(bal ? balanced : jobs, travel, fleet, perCar);
            Report(label, sch, hours * 3600.0);
            primary ??= sch;
        }

        // --------------------------------------------------------------
        var wrote = WriteWorkQueue(cx, tx, primary!);
        Console.WriteLine($"wrk.work_q rows written   {wrote}");
        var check = Support.Scalar<long>(cx, tx,
            "SELECT count(*) FROM wrk.work_q WHERE site_id=@s AND status='complete'", ("s", Site));
        var durSum = Support.Scalar<long>(cx, tx,
            "SELECT COALESCE(sum(duration_s),0) FROM wrk.work_q WHERE site_id=@s", ("s", Site));
        Console.WriteLine($"read back from the db     {check} rows, duration_s sum {durSum} s " +
                          $"({F(durSum / 3600.0)} truck-hours)");

        if (csvPath is not null)
        {
            WriteCsv(csvPath, primary!);
            Console.WriteLine($"per-trip breakdown        {csvPath}");
        }

        if (commit) { tx.Commit(); Console.WriteLine("\nCOMMITTED."); }
        else { tx.Rollback(); Console.WriteLine("\nROLLED BACK. Pass --commit to keep the work_q rows."); }

        return 0;
    }

    // ------------------------------------------------------------------
    // Static arithmetic, printed before any simulation, so that a reader can
    // check the simulated numbers against the closed form.

    private static void ReportStaticFacts(PathGraph graph, TravelModel travel)
    {
        var lifts = graph.AllEdges.Where(TravelModel.IsLift).ToList();
        var service = travel.HoldSeconds(lifts[0]);
        foreach (var e in lifts)
            if (Math.Abs(travel.HoldSeconds(e) - service) > 1e-6)
                throw new InvalidOperationException(
                    "the four vrc_lift edges no longer share one capacity_per_hour; " +
                    "the single-service-time reporting below would average two different lifts");
        LiftServiceSeconds = service;
        Console.WriteLine("static arithmetic, before any queueing");
        Console.WriteLine(new string('-', 76));
        foreach (var e in lifts)
            Console.WriteLine($"  lift {e.FromNode,-8} -> {e.ToNode,-8} " +
                              $"length {F(e.LengthM)} m  cap {F(e.CapacityPerHour ?? 0)}/h  " +
                              $"service {F(travel.HoldSeconds(e))} s");
        Console.WriteLine($"  one lift at 100% busy therefore passes {F(3600.0 / service)} pallets/hour");

        var aisle = graph.AllEdges.Where(travel.IsExclusiveAisle).ToList();
        var holds = aisle.Select(travel.HoldSeconds).ToList();
        Console.WriteLine($"  {aisle.Count} exclusive aisle segments, hold " +
                          $"{F(holds.Min())}–{F(holds.Max())} s each " +
                          $"(= length / forklift_speed_m_s)");
        Console.WriteLine($"  one segment at 100% busy passes {F(3600.0 / holds.Max())}–" +
                          $"{F(3600.0 / holds.Min())} trucks/hour");
        Console.WriteLine("  -> a segment's ceiling is ~30x a lift's before anything is simulated;");
        Console.WriteLine("     the question is whether the traffic concentrates enough to reach it.");
        Console.WriteLine();
    }

    // ------------------------------------------------------------------

    /// <summary>
    /// Slot ids for one zone class, in ordinal order.
    ///
    /// The site is a PARAMETER, not the file-static field, because the sweep
    /// calls this too and a helper that silently reads a mutable static would
    /// read one site's slots and label them with whatever name the last run
    /// happened to set.
    /// </summary>
    internal static List<string> LoadSlots(NpgsqlConnection cx, NpgsqlTransaction tx,
                                           string siteId, string predicate)
    {
        var list = new List<string>();
        using var cmd = new NpgsqlCommand(
            $"SELECT s.slot_id FROM loc.slot s WHERE s.site_id = @s AND {predicate} ORDER BY s.slot_id",
            cx, tx);
        cmd.Parameters.AddWithValue("s", siteId);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    /// <summary>
    /// The workload: Step B's demand schedule turned into trips.
    ///
    /// Inbound arrives in bursts of pallets_per_inbound_receipt because a
    /// truck is one receipt: six pallets hit the dock at one instant and then
    /// queue for trucks. A smoothed arrival of one pallet every 60 s would
    /// have the same mean and almost no contention, which is precisely the
    /// error this step exists to avoid.
    ///
    /// Slot choice uses a THIRD generator, seeded from the run seed but
    /// distinct from the two arrival streams, so that changing the horizon
    /// does not reshuffle which slots are visited. Rack slots are drawn
    /// uniformly, which reproduces the 67%-above-ground split as a consequence
    /// of the slot master rather than by asserting it: 1728 of 2592 positions
    /// are on floors 2 and 3.
    ///
    /// The SAME job list is handed to every scenario. Re-rolling per scenario
    /// would make the four runs four different experiments and the differences
    /// between them unattributable.
    /// </summary>
    internal static List<Job> BuildWorkload(
        SiteParams p, DemandSchedule demand, PathGraph graph, SlotNodeMap slots,
        TravelModel travel, List<string> rackSlots, List<string> dockSlots,
        List<string> stageSlots, bool balanceTies, LiftCandidates? candidates = null)
    {
        var rng = new Random(unchecked(p.RunSeed * 7919 + 101));
        var jobs = new List<Job>();
        long seq = 0;

        // ---- inbound: each receipt becomes N putaway trips, dock door to rack
        var receiptNo = 0;
        foreach (var arrival in demand.Inbound)
        {
            receiptNo++;
            var door = dockSlots[receiptNo % dockSlots.Count];
            for (var i = 0; i < arrival.Pallets; i++)
            {
                var dest = rackSlots[rng.Next(rackSlots.Count)];
                jobs.Add(MakeJob(++seq, "putaway", "inbound", $"IN-{receiptNo:0000}",
                    door, dest, arrival.AtSeconds, graph, slots, travel,
                    balanceTies ? (seq % 2 == 0 ? '1' : '2') : ' ', candidates,
                    // The door is recorded ON THE JOB so a dock-aware run can
                    // queue on it. A dock-blind run ignores the field, so the
                    // SAME workload serves both and any difference between them
                    // is attributable to the dock and to nothing else.
                    dockDoorSlot: door));
            }
        }

        // ---- outbound: each order becomes lines x pallets pick trips
        var orderNo = 0;
        var stagePos = 0;
        foreach (var arrival in demand.Outbound)
        {
            orderNo++;
            for (var line = 0; line < arrival.Lines; line++)
            {
                for (var i = 0; i < arrival.PalletsPerLine; i++)
                {
                    var src = rackSlots[rng.Next(rackSlots.Count)];
                    var dest = stageSlots[stagePos++ % stageSlots.Count];
                    jobs.Add(MakeJob(++seq, "pick", "outbound", $"OUT-{orderNo:0000}",
                        src, dest, arrival.AtSeconds, graph, slots, travel,
                        balanceTies ? (seq % 2 == 0 ? '1' : '2') : ' ', candidates));
                }
            }
        }

        jobs.Sort((a, b) => a.ArrivedAt.CompareTo(b.ArrivedAt) is var c && c != 0
            ? c : a.Seq.CompareTo(b.Seq));
        return jobs;
    }

    /// <summary>
    /// <paramref name="candidates"/> is the lift-selection routing table, or
    /// null for the Step C workload. When present, every lift-crossing trip
    /// also carries the per-car routes a selection rule chooses between; the
    /// PATH ON THE JOB IS STILL THE UNCONSTRAINED SHORTEST ONE, so a workload
    /// built with candidates and run with no rule attached behaves exactly as
    /// one built without them. That is what makes rule 1 the control rather
    /// than a reimplementation of it.
    /// </summary>
    internal static Job MakeJob(long seq, string taskType, string refType, string refKey,
        string fromSlot, string toSlot, double at, PathGraph graph, SlotNodeMap slots,
        TravelModel travel, char preferCar, LiftCandidates? candidates = null,
        string? dockDoorSlot = null, string? item = null)
    {
        var fromNode = slots.NodeFor(fromSlot);
        var toNode = slots.NodeFor(toSlot);
        var path = graph.ShortestPath(fromNode, toNode, preferCar);
        return new Job
        {
            Choice = candidates?.For(fromNode, toNode, path),
            Seq = seq,
            TaskType = taskType,
            RefType = refType,
            RefKey = refKey,
            FromSlot = fromSlot,
            ToSlot = toSlot,
            // The site timeline's followed lot names its real item; every other
            // caller leaves it null and gets the workload's item, unchanged.
            ItemNumber = item ?? Item,
            Path = path,
            ArrivedAt = at,
            FreeFlowSeconds = travel.FreeFlowSeconds(path),
            DockDoorSlot = dockDoorSlot,
        };
    }

    /// <summary>
    /// Runs one scenario over a FRESH copy of the jobs. Job carries mutable
    /// scheduler state, so reusing the instances across scenarios would make
    /// the second run start from the first run's end state.
    ///
    /// The copy is <see cref="Job.CloneFresh"/> rather than a field-by-field
    /// literal here: the sweep needs the same copy, and two hand-written
    /// copies are one place for a newly added field to be dropped from one run
    /// and kept in the other, which is a difference between scenarios that is
    /// not a finding.
    /// </summary>
    internal static Scheduler Run(List<Job> template, TravelModel travel, int fleet, bool perCar,
                                  double dockServiceSeconds = 0, ILiftRule? rule = null)
    {
        var sch = new Scheduler(travel, fleet, perCar, dockServiceSeconds, rule);
        foreach (var j in template) sch.Submit(j.CloneFresh());
        sch.Run();
        return sch;
    }

    /// <summary>
    /// Reports one scenario.
    ///
    /// Utilisation is measured against the SPAN the run actually occupied, not
    /// against the 8-hour horizon the work arrived over. When a server is
    /// oversubscribed its queue drains long after the last pallet appears, and
    /// dividing its busy time by the arrival window produces utilisations over
    /// 100% — which is arithmetically meaningless and reads like a bug rather
    /// than like the saturation it is caused by. The saturation is reported
    /// separately and explicitly, as offered arrivals per hour against the
    /// capacity row, because that is the number that says whether a queue is
    /// long or unbounded.
    /// </summary>
    private static void Report(string label, Scheduler sch, double horizon)
    {
        var done = sch.Completed;
        var span = Math.Max(horizon, done.Count == 0 ? horizon : done.Max(j => j.FinishedAt));
        var lifts = sch.Servers.Where(s => s.Kind == "lift").OrderBy(s => s.Key).ToList();
        var aisles = sch.Servers.Where(s => s.Kind == "aisle").ToList();

        Console.WriteLine(label);
        Console.WriteLine(new string('-', 76));
        Console.WriteLine($"  trips completed      {done.Count}   " +
                          $"last landed at {F(span / 3600.0)} h against an {F(horizon / 3600.0)} h arrival window");
        Console.WriteLine($"  free-flow cycle      mean {F(done.Average(j => j.FreeFlowSeconds))} s " +
                          "(handling + travel + lift service, no queueing at all)");
        Console.WriteLine($"  actual task          mean {F(done.Average(j => j.TaskSeconds))} s, " +
                          $"p95 {F(Pctl(done.Select(j => j.TaskSeconds), 0.95))} s, " +
                          $"max {F(done.Max(j => j.TaskSeconds))} s");
        Console.WriteLine($"  pallet-to-landed     mean {F(done.Average(j => j.CycleSeconds))} s " +
                          "(adds the wait for a truck to come free)");

        // ---- lifts
        var liftTrips = done.Where(j => j.LiftEdges > 0).ToList();
        Console.WriteLine($"  LIFT   crossings {lifts.Sum(s => s.Grants),6}   " +
                          $"blocked {lifts.Sum(s => s.Blocked),6}   " +
                          $"total wait {F(lifts.Sum(s => s.TotalWaitSeconds) / 3600.0),9} h   " +
                          $"max {F(lifts.Max(s => s.MaxWaitSeconds)),9} s");
        if (liftTrips.Count > 0)
            Console.WriteLine($"         per lift-crossing trip: mean wait " +
                              $"{F(liftTrips.Average(j => j.LiftWait))} s, " +
                              $"p95 {F(Pctl(liftTrips.Select(j => j.LiftWait), 0.95))} s, " +
                              $"max {F(liftTrips.Max(j => j.LiftWait))} s");
        foreach (var s in lifts)
        {
            var offered = s.Grants / (horizon / 3600.0);
            var capacity = 3600.0 / LiftServiceSeconds;
            Console.WriteLine($"         {s.Key,-18} offered {F(offered),6}/h vs cap {F(capacity)}/h " +
                              $"= {Pct(offered / capacity),7}   util {Pct(s.Utilisation(span)),7}   " +
                              $"peak queue {s.MaxQueueLength,4}   mean wait {F(s.MeanWaitPerGrant),9} s" +
                              (offered > capacity ? "   <-- OVERSUBSCRIBED, queue is unbounded" : ""));
        }

        // ---- aisles
        var aisleBlocked = aisles.Sum(s => s.Blocked);
        Console.WriteLine($"  AISLE  crossings {aisles.Sum(s => s.Grants),6}   " +
                          $"blocked {aisleBlocked,6}   " +
                          $"total wait {F(aisles.Sum(s => s.TotalWaitSeconds) / 3600.0),9} h   " +
                          $"max {F(aisles.Count == 0 ? 0 : aisles.Max(s => s.MaxWaitSeconds)),9} s");
        Console.WriteLine($"         segments touched {aisles.Count(s => s.Grants > 0)} of {aisles.Count}, " +
                          $"busiest utilisation " +
                          $"{Pct(aisles.Count == 0 ? 0 : aisles.Max(s => s.Utilisation(span)))}");
        foreach (var s in aisles.OrderByDescending(x => x.TotalWaitSeconds).ThenByDescending(x => x.Grants).Take(3))
            Console.WriteLine($"         {s.Key,-24} util {Pct(s.Utilisation(span)),7}  " +
                              $"crossings {s.Grants,5}  blocked {s.Blocked,5}  " +
                              $"total wait {F(s.TotalWaitSeconds),8} s");

        // ---- fleet, reported but NOT part of the lift-vs-aisle question
        if (sch.Fleet.Size > 0)
            Console.WriteLine($"  FLEET  {sch.Fleet.Size} trucks   util {Pct(sch.Fleet.Utilisation(span))}   " +
                              $"blocked {sch.Fleet.Blocked}   " +
                              $"total wait {F(sch.Fleet.TotalWaitSeconds / 3600.0)} h   " +
                              $"max {F(sch.Fleet.MaxWaitSeconds)} s   peak queue {sch.Fleet.MaxQueueLength}");
        else
            Console.WriteLine("  FLEET  unbounded by parameter (upper bound on aisle contention)");

        // ---- the question Step C exists to answer
        var lw = lifts.Sum(s => s.TotalWaitSeconds);
        var aw = aisles.Sum(s => s.TotalWaitSeconds);
        var liftPerTrip = done.Count == 0 ? 0 : lw / done.Count;
        var aislePerTrip = done.Count == 0 ? 0 : aw / done.Count;
        Console.WriteLine($"  VERDICT  per trip: {F(liftPerTrip)} s of lift wait vs " +
                          $"{F(aislePerTrip)} s of aisle wait  ->  " +
                          (aw > lw ? "AISLES bind first" : "LIFTS bind first"));
        Console.WriteLine();
    }

    // ------------------------------------------------------------------

    /// <summary>
    /// One wrk.work_q row per trip. status 'complete', because the run is a
    /// completed measurement and not a live queue; started/completed are the
    /// simulated instants mapped onto a real epoch so the renderer's
    /// elapsed_fraction arithmetic stays meaningful.
    /// </summary>
    private static int WriteWorkQueue(NpgsqlConnection cx, NpgsqlTransaction tx, Scheduler sch)
    {
        var epoch = DateTime.UtcNow;
        var n = 0;
        using var cmd = new NpgsqlCommand(
            @"INSERT INTO wrk.work_q
                  (site_id, task_type, status, item_number, from_slot, to_slot, qty,
                   ref_type, ref_key, started_utc, duration_s, completed_utc)
              VALUES (@site, @tt, 'complete', @item, @from, @to, 1,
                      @ref_type, @ref_key, @start, @dur, @done)", cx, tx);
        cmd.Parameters.Add("site", NpgsqlTypes.NpgsqlDbType.Text);
        cmd.Parameters.Add("tt", NpgsqlTypes.NpgsqlDbType.Text);
        cmd.Parameters.Add("item", NpgsqlTypes.NpgsqlDbType.Text);
        cmd.Parameters.Add("from", NpgsqlTypes.NpgsqlDbType.Text);
        cmd.Parameters.Add("to", NpgsqlTypes.NpgsqlDbType.Text);
        cmd.Parameters.Add("ref_type", NpgsqlTypes.NpgsqlDbType.Text);
        cmd.Parameters.Add("ref_key", NpgsqlTypes.NpgsqlDbType.Text);
        cmd.Parameters.Add("start", NpgsqlTypes.NpgsqlDbType.TimestampTz);
        cmd.Parameters.Add("dur", NpgsqlTypes.NpgsqlDbType.Integer);
        cmd.Parameters.Add("done", NpgsqlTypes.NpgsqlDbType.TimestampTz);
        cmd.Prepare();

        foreach (var j in sch.Completed)
        {
            // duration_s is CHECK (> 0) and an integer: a sub-second task is
            // one second, not zero. Nothing here is sub-second, but a rounded
            // zero would fail the constraint rather than quietly storing a
            // lie, and the clamp says which of the two was intended.
            var dur = Math.Max(1, (int)Math.Round(j.TaskSeconds));
            cmd.Parameters["site"].Value = Site;
            cmd.Parameters["tt"].Value = j.TaskType;
            cmd.Parameters["item"].Value = j.ItemNumber;
            cmd.Parameters["from"].Value = j.FromSlot;
            cmd.Parameters["to"].Value = j.ToSlot;
            cmd.Parameters["ref_type"].Value = j.RefType;
            cmd.Parameters["ref_key"].Value = (object?)j.RefKey ?? DBNull.Value;
            cmd.Parameters["start"].Value = epoch.AddSeconds(j.StartedAt);
            cmd.Parameters["dur"].Value = dur;
            cmd.Parameters["done"].Value = epoch.AddSeconds(j.FinishedAt);
            cmd.ExecuteNonQuery();
            n++;
        }
        return n;
    }

    private static void WriteCsv(string path, Scheduler sch)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var w = new StreamWriter(path);
        w.WriteLine("seq,task_type,ref_key,from_slot,to_slot,edges,aisle_edges,lift_edges," +
                    "arrived_s,started_s,finished_s,free_flow_s,task_s,cycle_s," +
                    "truck_wait_s,aisle_wait_s,lift_wait_s,lift_service_s");
        foreach (var j in sch.Completed.OrderBy(j => j.Seq))
            w.WriteLine(string.Join(',', new[]
            {
                j.Seq.ToString(CultureInfo.InvariantCulture), j.TaskType, j.RefKey ?? "",
                j.FromSlot, j.ToSlot,
                j.Path.Count.ToString(CultureInfo.InvariantCulture),
                j.AisleEdges.ToString(CultureInfo.InvariantCulture),
                j.LiftEdges.ToString(CultureInfo.InvariantCulture),
                F(j.ArrivedAt), F(j.StartedAt), F(j.FinishedAt), F(j.FreeFlowSeconds),
                F(j.TaskSeconds), F(j.CycleSeconds),
                F(j.TruckWait), F(j.AisleWait), F(j.LiftWait), F(j.LiftService),
            }));
    }

    // ------------------------------------------------------------------

    private static double Pctl(IEnumerable<double> values, double q)
    {
        var a = values.ToArray();
        if (a.Length == 0) return 0;
        Array.Sort(a);
        var i = (int)Math.Ceiling(q * a.Length) - 1;
        return a[Math.Clamp(i, 0, a.Length - 1)];
    }

    private static string F(double v) =>
        double.IsInfinity(v) ? "inf" : v.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Pct(double fraction) =>
        (fraction * 100.0).ToString("0.0", CultureInfo.InvariantCulture) + "%";

    private static string Pct(int n, int of) =>
        of == 0 ? "0.0%" : Pct((double)n / of);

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
