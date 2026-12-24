using System.Globalization;
using System.Text.Json;
using Npgsql;

namespace Archipelago.Sim;

/// <summary>
/// THE SITE DRILL-DOWN EXPORT. `dotnet run --project Archipelago.Sim -- timeline`
///
/// <para>Writes <c>out/&lt;site&gt;/timeline.json</c>: one replayable window of
/// one site's operations, for the network chart's site drill-down to animate.
/// The chart could already move vessels between sites; a site itself was an
/// inert dot. This is the feed that opens it.</para>
///
/// <para><b>THE DECISION THIS FILE IS THE ANSWER TO.</b> A static page cannot
/// hold a database connection, so "procedures running underneath" needs a
/// source, and there were two: commit a named run and let the page read it, or
/// export an event log and let the page replay it. <b>This is the event log,
/// and nothing here commits.</b> The whole run lives in one transaction that is
/// rolled back, and the process re-counts the operational tables on a fresh
/// connection afterwards to prove it. There is deliberately no
/// <c>--commit</c> flag: the rollback-always discipline is the reason every
/// number this project publishes can be reproduced, and a page that is pretty
/// is not worth a discipline that is load-bearing. The cost is that the page
/// replays a capture rather than reading live rows, which is exactly what it
/// already does for the vessels.</para>
///
/// <para><b>WHAT MAKES THE CAPTURE REPRODUCIBLE</b> is <c>db/008</c>'s
/// <c>ops.sim_clock</c>. With a clock row set, <c>wrk.v_in_flight</c> computes
/// <c>elapsed_fraction</c> from the clock instead of <c>now()</c>, so a
/// forklift's position is a function of the data and not of when the exporter
/// happened to run. This file stages the model's own schedule into
/// <c>wrk.work_q</c>, sets the clock to three instants inside the window, and
/// reads the view back at each one. Those reads are exported as PROBES, and the
/// page checks its own interpolation against them and says so on screen. The
/// render is then falsifiable rather than merely plausible.</para>
///
/// <para><b>TWO FEEDS, LABELLED, NOT BLENDED.</b> Motion comes from the travel
/// model — real routes over <c>loc.path_edge</c>, real queueing at the lift
/// cars and the dock doors, under the lift-selection rule
/// <c>params/*.json</c> declares. Procedure events come from the real
/// operations executing against the real schema, so the feed shows genuine
/// <c>inv.movement</c> tran_types including <c>kit_consume</c> and
/// <c>kit_produce</c>, and genuine <c>prov.lineage</c> edges. The travel model
/// writes no ledger row by design and the operations compute no path by
/// design; this file does not pretend otherwise, and the export keeps them in
/// separate arrays so the page can say which is which.</para>
/// </summary>
public static partial class TimelineRun
{
    public const string Contract = "archipelago.site-timeline/1";

    /// <summary>Tolerance for every reconciliation below, in seconds.</summary>
    private const double Eps = 1e-6;

    /// <summary>
    /// The followed lot's trips are numbered from here, far above any workload
    /// sequence, so they sort after the background on every tie and can be
    /// told apart from it without a flag on <see cref="Job"/>.
    /// </summary>
    private const long FollowSeq = 1_000_000;

    /// <summary>The kit's duration as params declares it, or null with the reason it is missing.</summary>
    private sealed record KitTime(double? Seconds, double? KitsPerStationHour, string? Basis, string Note);

    private sealed record FollowResult(
        List<Job> Trips, long[] WqIds, List<object> Probes, double At,
        double KitStart, double KitEnd, KitTime Kit, double ShipAt, ChainPlan Plan,
        string[] Doors, List<object>? Kits, int Reruns, string Timing);

    public static int Execute(string[] args)
    {
        var hours = ArgDouble(args, "--hours", 2.0);
        var paramsPath = ResolveParams(ArgString(args, "--site", null), ArgString(args, "--params", null));
        var declared = SiteParams.Load(paramsPath);
        var site = declared.SiteId;

        // Demand defaults to the DECLARED parameters, not to a cell picked for
        // a pretty picture. The findings page labels the declared cell unstable
        // under the OLD first-found tie-break; under the rule the parameters
        // now declare it is not, and the worst-car load this run measures is
        // reported below rather than assumed either way.
        var inbound = ArgDouble(args, "--inbound", declared.InboundPalletsPerHour);
        var scale = inbound / declared.InboundPalletsPerHour;
        // THE DOCK PARAMETER, OVERRIDABLE IN MEMORY AND NEVER IN THE FILE.
        //
        // params/site-01.json carries two dock numbers that the generator
        // prints as a contradiction on every run: pallets_per_door_hour 18 and
        // truck_turn_minutes 45. They are not the same quantity. A turn is
        // fixed time plus handling; a handling rate is the handling alone. With
        // pallets_per_inbound_receipt pallets on the trailer the two reconcile,
        // and the EFFECTIVE door capacity is a turn, not a handling rate. Pass
        // --pph to measure the site at the effective figure; the declared value
        // is still the default, because changing a declared parameter from a
        // command line argument would make every run a different site.
        var pph = ArgDouble(args, "--pph", declared.PalletsPerDoorHour);
        var p = declared with
        {
            InboundPalletsPerHour = inbound,
            OutboundOrdersPerHour = declared.OutboundOrdersPerHour * scale,
            PalletsPerDoorHour = pph,
            // One run of one seed cannot measure a mean - Step B measured a
            // 40.9% spread in realized inbound from Poisson variance alone. The
            // export is a capture of ONE seed by its nature, so the seed is at
            // least nameable, and any claim made from a single timeline run has
            // to be replicated across seeds before it is a finding.
            RunSeed = (int)ArgDouble(args, "--seed", declared.RunSeed),
        };

        using var cx = Db.Open();
        using var tx = cx.BeginTransaction();

        var graph = PathGraph.Load(cx, tx, site);
        var slotNodes = SlotNodeMap.Load(cx, tx, site, graph);
        var travel = new TravelModel(p);

        var w = Console.Out;
        w.WriteLine($"archipelago SITE TIMELINE export — {site}  (ROLLBACK, no --commit exists)");
        w.WriteLine(new string('=', 92));
        w.WriteLine($"params            {paramsPath}");
        w.WriteLine($"site              {graph.NodeCount} path nodes, {graph.EdgeCount} edges, " +
                    $"{graph.VrcCars} VRC cars, {slotNodes.Count} slots mapped");
        w.WriteLine($"demand            inbound {F(inbound)}/h, outbound {F(p.OutboundOrdersPerHour)} orders/h " +
                    $"(scale {F(scale)} on the declared cell), seed {p.RunSeed}, horizon {F(hours)} h");
        w.WriteLine($"true metres only  x_m / y_m / z_m; px/py/pz are never read by this file");
        w.WriteLine($"dock              {p.DockDoors} doors at {F(p.PalletsPerDoorHour)}/door-h " +
                    $"= {F(p.DockServiceSeconds)} s/pallet" +
                    (Math.Abs(pph - declared.PalletsPerDoorHour) > 1e-9
                        ? $"   (OVERRIDDEN from the declared {F(declared.PalletsPerDoorHour)}; params unchanged)"
                        : ""));

        // ------------------------------------------------- lift rule
        var zoning = ReadZoning(paramsPath);
        var liftPerCar = graph.VrcCars > 0;
        LiftCandidates? candidates = null;
        ILiftRule? rule = null;
        string ruleKey, ruleName;
        if (liftPerCar && zoning.Count > 0)
        {
            candidates = new LiftCandidates(graph, travel);
            var zrule = new StaticZoningRule(zoning);
            rule = zrule;
            ruleKey = zrule.Key;
            ruleName = zrule.Name;
        }
        else
        {
            ruleKey = liftPerCar ? "first-found" : "none";
            ruleName = liftPerCar
                ? "shortest path, first-found tie-break — params declared no zoning"
                : "none: this site has no lift, so there is no car to select";
        }
        w.WriteLine($"lift rule         {ruleKey} — {ruleName}");
        w.WriteLine();

        // ------------------------------------------------- the workload
        var rackSlots = TravelRun.LoadSlots(cx, tx, site, "s.zone_id NOT IN ('DOCK','STAGE','FACTORY')");
        var dockSlots = TravelRun.LoadSlots(cx, tx, site, "s.zone_id = 'DOCK'");
        var stageSlots = TravelRun.LoadSlots(cx, tx, site, "s.zone_id = 'STAGE'");
        var demand = new DemandSchedule(p, hours);
        var workload = TravelRun.BuildWorkload(p, demand, graph, slotNodes, travel,
            rackSlots, dockSlots, stageSlots, balanceTies: false, candidates);

        var horizonSeconds = hours * 3600.0;

        // The scheduler is built here rather than through TravelRun.Run because
        // the trace has to be attached to the CLONE that is actually run. Every
        // other argument is what `travel` and `rules` pass.
        Scheduler RunWith(List<Job> extra)
        {
            var s = new Scheduler(travel, p.ForkliftCount, liftPerCar, p.DockServiceSeconds, rule);
            foreach (var template in workload.Concat(extra))
            {
                var job = template.CloneFresh();
                job.Trace = new List<Job.EdgePass>();
                s.Submit(job);
            }
            s.Run();
            return s;
        }

        // ------------------------------------- the followed lot
        //
        // THE PROCEDURE CHAIN HAD NO CLOCK. It runs against the schema and
        // writes genuine ledger rows, but the operations compute no path and
        // no time, so a page that wanted to show "this lot was received, put
        // away, picked, kitted, shipped" on the plan had nothing to place it
        // with except invention. So the chain's own forklift moves are driven
        // through THIS run, as real trips among the background traffic: they
        // queue at the same doors, wait for the same fleet and ride the same
        // lift cars, and their times are the model's and nobody else's.
        //
        // Dependencies are respected by construction. A putaway cannot start
        // before its pallet is off the trailer, a pick not before the putaway
        // lands, the kit not before both picks, the pick to the shipping lane
        // not before the kit. The run is repeated once per link, each time
        // adding the next trips at the instant the previous ones finished; in
        // a discrete-event run a job arriving at t cannot change anything
        // before t, so the earlier trips must come out IDENTICAL, and that is
        // checked by exact equality rather than assumed.
        var spec = ReadChain(paramsPath);
        var followAt = ArgDouble(args, "--follow-at", horizonSeconds * 0.25);
        var kit = ReadKitSeconds(paramsPath);
        Job Follow(long n, string type, string refType, string refKey, string item,
                   string from, string to, double at, string? door = null) =>
            TravelRun.MakeJob(FollowSeq + n, type, refType, refKey, from, to, at, graph, slotNodes, travel,
                ' ', candidates, dockDoorSlot: door, item: item);
        static Job Done(Scheduler s, long seq) => s.Completed.Single(j => j.Seq == seq);

        ChainPlan plan; SitePlan? splan = null; StepTime[]? stimes = null;
        Scheduler sch; double kitStart, kitEnd; int reruns;
        if (spec is null)
        {
        plan = PlanChain(cx, tx, site, dockSlots, stageSlots);
        var extra = new List<Job>
        {
            Follow(1, "putaway", "inbound", "FOLLOW-A", "RAW-ALLOY", plan.DoorA, plan.RackA, followAt, plan.DoorA),
            Follow(2, "putaway", "inbound", "FOLLOW-B", "RAW-COMP", plan.DoorB, plan.RackB, followAt, plan.DoorB),
        };
        var s1 = RunWith(extra);
        extra.Add(Follow(3, "pick", "outbound", "FOLLOW-A", "RAW-ALLOY", plan.RackA, plan.StgA,
            Done(s1, FollowSeq + 1).FinishedAt));
        extra.Add(Follow(4, "pick", "outbound", "FOLLOW-B", "RAW-COMP", plan.RackB, plan.StgB,
            Done(s1, FollowSeq + 2).FinishedAt));
        var s2 = RunWith(extra);
        kitStart = Math.Max(Done(s2, FollowSeq + 3).FinishedAt, Done(s2, FollowSeq + 4).FinishedAt);
        kitEnd = kitStart + (kit.Seconds ?? 0);
        extra.Add(Follow(5, "pick", "outbound", "FOLLOW-K", "FAB-TANK", plan.StgKit, plan.StgShip, kitEnd));
        sch = RunWith(extra);

        foreach (var (before, after, upto) in new[] { (s1, s2, 2), (s2, sch, 4) })
            for (var n = 1; n <= upto; n++)
            {
                var a = Done(before, FollowSeq + n);
                var b = Done(after, FollowSeq + n);
                if (a.StartedAt != b.StartedAt || a.FinishedAt != b.FinishedAt || a.DockWait != b.DockWait ||
                    a.TruckWait != b.TruckWait || a.LiftWait != b.LiftWait || a.AisleWait != b.AisleWait)
                    { return Fail(w, $"followed trip {n} moved when a later trip was added: the run is not causal " +
                                   "and the followed lot's times cannot be trusted"); }
            }

        reruns = 3;
        }
        else
        {
            // THIS SITE DECLARES ITS OWN CHAIN (params `chain`, docs/site-chain.md).
            // Timed as a fixed point: see SiteChain.cs for why a causal append
            // cannot time parallel factory branches.
            splan = PlanSiteChain(cx, tx, site, spec, dockSlots, stageSlots);
            var topF = Support.Scalar<int>(cx, tx, "SELECT max(floor) FROM loc.slot WHERE site_id=@s", ("s", site));
            plan = new ChainPlan(topF, splan.Doors[0], splan.Doors[Math.Min(1, splan.Doors.Length - 1)],
                splan.Racks[0], splan.Racks[Math.Min(1, splan.Racks.Length - 1)],
                splan.Racks[0], splan.Racks[0], splan.Cells.Length > 0 ? splan.Cells[0] : splan.Racks[0],
                splan.ShipSlot.Length > 0 ? splan.ShipSlot : splan.Racks[0]);
            var arrive = Enumerable.Repeat(followAt, splan.Trips.Count).ToArray();
            Scheduler? last = null; StepTime[]? st = null; var it = 0; var converged = false;
            for (it = 1; it <= 40 && !converged; it++)
            {
                var ex = splan.Trips.Select(t => Follow(t.N, t.Kind == "pick" ? "pick" : "putaway",
                    t.Kind == "pick" ? "outbound" : "inbound", $"FOLLOW-{t.Key}", t.Item, t.From, t.To,
                    arrive[t.N - 1], t.Door)).ToList();
                var run = RunWith(ex);
                last = run;
                var d = Derive(splan, followAt, n => Done(run, FollowSeq + n).FinishedAt);
                st = d.Steps;
                converged = d.Arrive.Zip(arrive).All(q => Math.Abs(q.First - q.Second) < 1e-9);
                arrive = d.Arrive;
            }
            if (!converged)
                return Fail(w, "the site chain's trip times did not reach a fixed point in 40 runs");
            sch = last!; stimes = st!; reruns = it - 1;
            kitStart = stimes.Length > 0 ? stimes[0].Start : followAt;
            kitEnd = stimes.Length > 0 ? stimes[^1].End : followAt;
            w.WriteLine($"site chain timing fixed point after {reruns} runs of the travel model; " +
                        string.Join(", ", spec.Steps.Select((x, i) => $"{x.Procedure} {F(stimes[i].Start)}-{F(stimes[i].End)} s")));
        }

        var all = sch.Completed.OrderBy(j => j.StartedAt).ThenBy(j => j.Seq).ToList();
        var jobs = all.Where(j => j.Seq < FollowSeq).ToList();
        var followed = all.Where(j => j.Seq >= FollowSeq).OrderBy(j => j.Seq).ToList();
        var shipAt = followed[^1].FinishedAt;
        var drain = all.Count == 0 ? 0 : all.Max(j => j.FinishedAt);
        w.WriteLine($"followed lot      {followed.Count} trips through the same run from t+{F(followAt)} s " +
                    $"({string.Join(", ", followed.Select(j => $"{j.TaskType} {j.FromSlot}->{j.ToSlot}"))}); " +
                    $"kit {F(kitStart)}-{F(kitEnd)} s, shipped at {F(shipAt)} s; " + (splan is null ? "earlier trips identical on every re-run" : $"times are a fixed point of {reruns} runs"));
        w.WriteLine($"trips             {jobs.Count} completed " +
                    $"({jobs.Count(j => j.TaskType == "putaway")} putaway, {jobs.Count(j => j.TaskType == "pick")} pick); " +
                    $"last finishes at {F(drain / 3600.0)} h against a {F(hours)} h arrival window");

        // ------------------------------------- reconcile the trace
        //
        // The trace is a SECOND accounting of the same run, so it can disagree
        // with the first and that is the point of exporting it. Three identities
        // have to hold for every single trip, or the waypoints the page draws
        // are not the instants the model computed.
        var worstTail = 0.0; var worstWait = 0.0; var worstHead = 0.0;
        foreach (var j in all)
        {
            var trace = j.Trace ?? throw new InvalidOperationException($"trip {j.Seq} ran untraced");
            if (trace.Count != j.Path.Count)
                return Fail(w, $"trip {j.Seq} drove {j.Path.Count} edges but traced {trace.Count}");

            // A trip between two positions of ONE staging lane drives no edge:
            // the lane is one path node. It is still a forklift trip, charged a
            // truck and both handlings, and that is all it can be charged.
            if (trace.Count == 0)
            {
                var bare = Math.Abs(j.FinishedAt - (j.StartedAt + travel.PickHandling + travel.DropHandling));
                worstTail = Math.Max(worstTail, bare);
                if (j.AisleWait + j.LiftWait > 0)
                    return Fail(w, $"trip {j.Seq} drove no edge but was charged a queue wait");
                continue;
            }

            // (1) the last edge is left exactly DropHandling before the finish
            var tail = Math.Abs(j.FinishedAt - (trace[^1].ExitSeconds + travel.DropHandling));
            worstTail = Math.Max(worstTail, tail);

            // (2) the first edge is entered no earlier than the handling allows
            var head = (trace[0].EnterSeconds) - (j.StartedAt + travel.PickHandling);
            if (head < -Eps) return Fail(w, $"trip {j.Seq} entered its first edge before pick handling finished");
            worstHead = Math.Max(worstHead, head);

            // (3) the gaps between consecutive passes ARE the queue waits, and
            // they have to add up to what the servers charged independently.
            var gaps = head;
            for (var i = 1; i < trace.Count; i++) gaps += trace[i].EnterSeconds - trace[i - 1].ExitSeconds;
            worstWait = Math.Max(worstWait, Math.Abs(gaps - (j.AisleWait + j.LiftWait)));

            // (4) the dock hold, where there is one, ends exactly when the wait
            // for a truck begins.
            if (j.DockDoorSlot is not null && p.DockServiceSeconds > 0)
            {
                var holdEnd = j.ArrivedAt + j.DockWait + p.DockServiceSeconds;
                if (Math.Abs(holdEnd - (j.StartedAt - j.TruckWait)) > 1e-6)
                    return Fail(w, $"trip {j.Seq} dock hold does not meet the fleet wait");
            }
            else if (Math.Abs(j.StartedAt - (j.ArrivedAt + j.TruckWait)) > 1e-6)
            {
                return Fail(w, $"trip {j.Seq} started somewhere other than arrival plus the fleet wait");
            }
        }
        w.WriteLine($"trace reconciles  drop-handling residual {worstTail:0.000000} s, " +
                    $"queue-wait residual {worstWait:0.000000} s over {all.Sum(j => j.Trace!.Count)} edge passes");
        if (worstTail > Eps || worstWait > 1e-6)
            return Fail(w, "the trace and the servers disagree about where the time went");

        // ------------------------------------- offered load per car
        var carLoad = new Dictionary<char, double>();
        if (liftPerCar)
        {
            var liftService = travel.HoldSeconds(graph.AllEdges.First(TravelModel.IsLift));
            var span = Math.Max(drain, horizonSeconds);
            // Over EVERY trip the cars carried, the followed lot's included:
            // the cars carried them, so they are offered load.
            foreach (var g in all.Where(j => j.ChosenCar != ' ').GroupBy(j => j.ChosenCar))
                carLoad[g.Key] = g.Count() * liftService / span;
            foreach (var kv in carLoad.OrderBy(k => k.Key))
                w.WriteLine($"  VRC{kv.Key} offered load   {kv.Value:0.000} of capacity " +
                            $"({all.Count(j => j.ChosenCar == kv.Key)} traversals over {F(span / 3600.0)} h)");
        }

        // ------------------------------------- what the servers actually did
        //
        // The cars are not the only contended resource in the run and reading
        // only their column is how finding 1 says a lift shortage gets reported
        // as a forklift shortage. Every server is measured, by kind, against
        // the span the run occupied.
        var span2 = Math.Max(drain, horizonSeconds);
        var servers = new List<object>();
        foreach (var srv in sch.Servers.OrderByDescending(x => x.Utilisation(span2)))
            servers.Add(new
            {
                key = srv.Key,
                kind = srv.Kind,
                utilisation = Math.Round(srv.Utilisation(span2), 4),
                grants = srv.Grants,
                mean_wait_s = Math.Round(srv.MeanWaitPerGrant, 3),
                max_queue = srv.MaxQueueLength,
            });
        var byKind = sch.Servers.GroupBy(x => x.Kind)
            .Select(gp => new
            {
                kind = gp.Key,
                servers = gp.Count(),
                worst_utilisation = Math.Round(gp.Max(x => x.Utilisation(span2)), 4),
                worst_key = gp.OrderByDescending(x => x.Utilisation(span2)).First().Key,
                mean_wait_s = Math.Round(gp.Sum(x => x.TotalWaitSeconds) / Math.Max(1, gp.Sum(x => x.Grants)), 3),
                max_queue = gp.Max(x => x.MaxQueueLength),
            })
            .OrderByDescending(x => x.worst_utilisation).ToList();
        w.WriteLine();
        w.WriteLine("busiest server of each kind, over the span the run occupied " +
                    $"({F(span2 / 3600.0)} h)");
        foreach (var kd in byKind)
            w.WriteLine($"  {kd.kind,-6} {kd.worst_key,-22} utilisation {kd.worst_utilisation,7:0.000}   " +
                        $"peak queue {kd.max_queue,3}   mean wait {kd.mean_wait_s,8:0.00} s   " +
                        $"({kd.servers} server{(kd.servers == 1 ? "" : "s")})");
        if (byKind.Count > 0)
            w.WriteLine($"  BINDS: {byKind[0].kind} " +
                        (byKind[0].worst_utilisation >= 1.0
                            ? "— and it is oversubscribed, so its queue has no steady state"
                            : "— every server is under 1.0, so every queue is bounded"));
        w.WriteLine();

        // ------------------------------------- stage the schedule into wrk.work_q
        //
        // The model's own trips, written as real rows, so that wrk.v_in_flight
        // — not this file — is what says where a forklift is.
        var wqIds = new long[jobs.Count];
        var anchor = new DateTime(2027, 1, 1, 6, 0, 0, DateTimeKind.Utc);
        using (var cmd = new NpgsqlCommand(
            @"INSERT INTO wrk.work_q
                  (site_id, task_type, status, item_number, from_slot, to_slot, qty,
                   ref_type, ref_key, started_utc, duration_s)
              VALUES (@site, @type, 'complete', @item, @from, @to, 1,
                      @reft, @refk, @start, @dur)
              RETURNING wq_id", cx, tx))
        {
            cmd.Parameters.Add("site", NpgsqlTypes.NpgsqlDbType.Text);
            cmd.Parameters.Add("type", NpgsqlTypes.NpgsqlDbType.Text);
            cmd.Parameters.Add("item", NpgsqlTypes.NpgsqlDbType.Text);
            cmd.Parameters.Add("from", NpgsqlTypes.NpgsqlDbType.Text);
            cmd.Parameters.Add("to", NpgsqlTypes.NpgsqlDbType.Text);
            cmd.Parameters.Add("reft", NpgsqlTypes.NpgsqlDbType.Text);
            cmd.Parameters.Add("refk", NpgsqlTypes.NpgsqlDbType.Text);
            cmd.Parameters.Add("start", NpgsqlTypes.NpgsqlDbType.TimestampTz);
            cmd.Parameters.Add("dur", NpgsqlTypes.NpgsqlDbType.Integer);
            cmd.Prepare();
            for (var i = 0; i < jobs.Count; i++)
            {
                var j = jobs[i];
                cmd.Parameters["site"].Value = site;
                cmd.Parameters["type"].Value = j.TaskType;
                cmd.Parameters["item"].Value = j.ItemNumber;
                cmd.Parameters["from"].Value = j.FromSlot;
                cmd.Parameters["to"].Value = j.ToSlot;
                cmd.Parameters["reft"].Value = j.RefType;
                cmd.Parameters["refk"].Value = (object?)j.RefKey ?? DBNull.Value;
                cmd.Parameters["start"].Value = anchor.AddSeconds(j.StartedAt);
                // duration_s is an INTEGER column. The rounding is the page's
                // too: it interpolates from this stored integer, not from the
                // model's double, so the page and the view agree by
                // construction instead of by luck.
                cmd.Parameters["dur"].Value = Math.Max(1, (int)Math.Round(j.FinishedAt - j.StartedAt));
                wqIds[i] = (long)cmd.ExecuteScalar()!;
            }
        }
        w.WriteLine($"staged            {jobs.Count} wrk.work_q rows at anchor {anchor:yyyy-MM-dd HH:mm:ss}Z");

        // ------------------------------------- the probes
        var probes = new List<object>();
        foreach (var frac in new[] { 0.25, 0.5, 0.75 })
        {
            var at = anchor.AddSeconds(horizonSeconds * frac);
            // Which rows are in flight is decided by the clock, by one UPDATE
            // over the stored times. Nothing is hand-picked.
            Exec(cx, tx,
                @"UPDATE wrk.work_q SET status = CASE
                      WHEN started_utc <= @t AND started_utc + (duration_s * interval '1 second') > @t
                      THEN 'in_progress' ELSE 'complete' END
                   WHERE site_id = @s", ("t", at), ("s", site));
            Exec(cx, tx, "DELETE FROM ops.sim_clock");
            Exec(cx, tx,
                @"INSERT INTO ops.sim_clock (now_utc, set_by, note)
                  VALUES (@t, 'sim/timeline', 'site drill-down capture; rolled back with the run')",
                ("t", at));

            var rows = new List<object>();
            using (var cmd = new NpgsqlCommand(
                @"SELECT wq_id, task_type, from_slot, to_slot, elapsed_fraction,
                         from_x, from_y, from_z, to_x, to_y, to_z, duration_s
                    FROM wrk.v_in_flight WHERE site_id = @s ORDER BY wq_id", cx, tx))
            {
                cmd.Parameters.AddWithValue("s", site);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    rows.Add(new
                    {
                        wq_id = r.GetInt64(0),
                        task_type = r.GetString(1),
                        from_slot = r.GetString(2),
                        to_slot = r.GetString(3),
                        elapsed_fraction = (double)r.GetDecimal(4),
                        // Interpolated here from the view's own columns, in true
                        // metres, exactly as the page will do it.
                        x_m = Lerp(r, 5, 8, (double)r.GetDecimal(4)),
                        y_m = Lerp(r, 6, 9, (double)r.GetDecimal(4)),
                        z_m = Lerp(r, 7, 10, (double)r.GetDecimal(4)),
                        duration_s = r.GetInt32(11),
                    });
            }
            probes.Add(new { at_s = Math.Round(horizonSeconds * frac, 3), clock_utc = at, in_flight = rows.Count, rows });
            w.WriteLine($"probe t+{horizonSeconds * frac / 3600.0:0.00} h   " +
                        $"wrk.v_in_flight returns {rows.Count} forklifts at clock {at:HH:mm:ss}Z");
        }
        Exec(cx, tx, "DELETE FROM ops.sim_clock");
        Exec(cx, tx, "UPDATE wrk.work_q SET status = 'complete' WHERE site_id = @s", ("s", site));

        // ------------------------------------- the procedure chain
        SiteChainResult? sres = null;
        ChainResult chain;
        if (splan is null) chain = RunProcedureChain(cx, tx, site, plan, w);
        else { sres = RunSiteChain(cx, tx, site, splan, stimes!, w); chain = sres.Chain; }

        // ------------------------------------- tie the followed trips to the ledger
        //
        // Each followed trip is matched to the work-queue row the OPERATION
        // wrote for the same move, by tran_type and both slots, and the match
        // has to be exactly one row or the export stops. The page then joins a
        // trip to its ledger rows on wq_id and nothing else.
        var followWq = new long[followed.Count];
        for (var i = 0; i < followed.Count; i++)
        {
            var j = followed[i];
            var ids = new List<long>();
            using (var cmd = new NpgsqlCommand(
                @"SELECT DISTINCT wq_id FROM inv.movement
                   WHERE site_id = @s AND tran_type = @t AND from_slot = @f AND to_slot = @to AND wq_id IS NOT NULL", cx, tx))
            {
                cmd.Parameters.AddWithValue("s", site);
                cmd.Parameters.AddWithValue("t", j.TaskType);
                cmd.Parameters.AddWithValue("f", j.FromSlot);
                cmd.Parameters.AddWithValue("to", j.ToSlot);
                using var r = cmd.ExecuteReader();
                while (r.Read()) ids.Add(r.GetInt64(0));
            }
            if (ids.Count != 1)
                return Fail(w, $"followed trip {j.TaskType} {j.FromSlot}->{j.ToSlot} matches {ids.Count} ledger work-queue rows, not one");
            followWq[i] = ids[0];
        }

        // The operations stamped their work-queue rows with now() and a
        // placeholder duration. Overwrite them with the model's instants, so
        // the followed lot is in wrk.work_q exactly as the background is, and
        // ask the view where each one is at the middle of its trip. A page
        // that draws the followed lot somewhere else is wrong, and it can tell.
        for (var i = 0; i < followed.Count; i++)
            Exec(cx, tx, "UPDATE wrk.work_q SET started_utc = @st, duration_s = @d WHERE wq_id = @id",
                ("st", anchor.AddSeconds(followed[i].StartedAt)),
                ("d", Math.Max(1, (int)Math.Round(followed[i].FinishedAt - followed[i].StartedAt))),
                ("id", followWq[i]));
        var followProbes = new List<object>();
        for (var i = 0; i < followed.Count; i++)
        {
            var j = followed[i];
            // At the instant the trip ENTERS ITS LAST EDGE: a time the model
            // produced and the page did not choose, so the fraction the view
            // returns is not 0.5 by construction. A trip that drives no edge
            // (one staging lane) is probed at its midpoint, the only instant
            // it has.
            var dur = Math.Max(1, (int)Math.Round(j.FinishedAt - j.StartedAt));
            var atS = j.Trace!.Count > 0 ? j.Trace[^1].EnterSeconds : j.StartedAt + dur / 2.0;
            var at = anchor.AddSeconds(atS);
            Exec(cx, tx,
                @"UPDATE wrk.work_q SET status = CASE
                      WHEN started_utc <= @t AND started_utc + (duration_s * interval '1 second') > @t
                      THEN 'in_progress' ELSE 'complete' END
                   WHERE site_id = @s", ("t", at), ("s", site));
            Exec(cx, tx, "DELETE FROM ops.sim_clock");
            Exec(cx, tx,
                @"INSERT INTO ops.sim_clock (now_utc, set_by, note)
                  VALUES (@t, 'sim/timeline', 'followed-lot probe; rolled back with the run')", ("t", at));
            using var cmd = new NpgsqlCommand(
                @"SELECT elapsed_fraction, from_x, from_y, from_z, to_x, to_y, to_z
                    FROM wrk.v_in_flight WHERE wq_id = @id", cx, tx);
            cmd.Parameters.AddWithValue("id", followWq[i]);
            using var r = cmd.ExecuteReader();
            if (!r.Read())
                return Fail(w, $"wrk.v_in_flight does not return followed trip wq_id {followWq[i]} while it is in flight");
            var ef = (double)r.GetDecimal(0);
            followProbes.Add(new
            {
                wq_id = followWq[i],
                at_s = Math.Round(atS, 3),
                clock_utc = at,
                elapsed_fraction = ef,
                x_m = Lerp(r, 1, 4, ef), y_m = Lerp(r, 2, 5, ef), z_m = Lerp(r, 3, 6, ef),
            });
        }
        Exec(cx, tx, "DELETE FROM ops.sim_clock");
        Exec(cx, tx, "UPDATE wrk.work_q SET status = 'complete' WHERE site_id = @s", ("s", site));
        w.WriteLine($"followed probes   wrk.v_in_flight returned all {followProbes.Count} followed trips as each entered its last edge " +
                    $"(wq_id {string.Join(", ", followWq)})");

        List<object>? kits = null;
        if (splan is not null && sres is not null)
            kits = splan.Spec.Steps.Select((x, i) => (object)new
            {
                wq_id = sres.KitWq[i],
                key = x.Key,
                procedure = x.Procedure,
                label = x.Label,
                slot = splan.Cells[i],
                start_s = Math.Round(stimes![i].Start, 3),
                end_s = Math.Round(stimes[i].End, 3),
                seconds = x.Seconds,
                basis = x.Basis,
                note = $"{x.Label}: {F(x.Seconds)} s at {splan.Cells[i]}, from params chain ({x.Basis ?? "no basis given"})",
                check = x.Check,
            }).ToList();
        var follow = new FollowResult(followed, followWq, followProbes, followAt, kitStart, kitEnd,
            splan is null ? kit : stimes!.Length == 0 ? new KitTime(null, null, null, "this site makes nothing: it receives and holds")
                : new KitTime(stimes[0].End - stimes[0].Start, null, splan.Spec.Steps[0].Basis, splan.Spec.Steps[0].Label),
            shipAt, plan,
            splan is null ? new[] { plan.DoorA, plan.DoorB } : splan.Doors.Distinct().ToArray(), kits, reruns,
            splan is null ? "causal append" : "fixed point");

        // ------------------------------------- the oracles, against this state
        var prov01 = Prov.Prov01Violations(cx, tx);
        var prov02 = Prov.Prov02Violations(cx, tx);
        var ledg01 = Support.Scalar<long>(cx, tx,
            @"SELECT count(*) FROM (
                SELECT si.stored_item_id FROM inv.stored_item si
                  LEFT JOIN inv.movement m ON m.stored_item_id = si.stored_item_id
                 GROUP BY si.stored_item_id, si.actual_qty
                HAVING COALESCE(sum(m.qty_delta), 0) <> si.actual_qty) q");
        w.WriteLine($"oracles           PROV-01 {prov01}, PROV-02 {prov02}, LEDG-01 {ledg01} " +
                    (prov01 + prov02 + ledg01 == 0 ? "— all hold" : "— VIOLATED"));

        // ------------------------------------- geometry and write
        var geometry = LoadGeometry(cx, tx, site);
        var json = Build(site, paramsPath, declared, p, hours, horizonSeconds, drain, anchor,
                         ruleKey, ruleName, zoning, carLoad, graph, slotNodes, travel,
                         jobs, wqIds, demand, geometry, chain, probes, follow,
                         prov01, prov02, ledg01, servers, byKind.Cast<object>().ToList());

        var outDir = Path.Combine(SiteParams.RepoRoot(), "out", site);
        Directory.CreateDirectory(outDir);
        var outPath = ArgString(args, "--out", Path.Combine(outDir, "timeline.json"))!;
        File.WriteAllText(outPath, JsonSerializer.Serialize(json, new JsonSerializerOptions
        {
            WriteIndented = false,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
        }));

        tx.Rollback();

        // ------------------------------------- prove the rollback
        //
        // On a FRESH connection, because a count taken inside the transaction
        // that wrote the rows proves nothing about what survived it.
        long wq, mv, lin, clk;
        using (var cx2 = Db.Open())
        using (var tx2 = cx2.BeginTransaction())
        {
            wq = Support.Scalar<long>(cx2, tx2, "SELECT count(*) FROM wrk.work_q WHERE site_id=@s", ("s", site));
            mv = Support.Scalar<long>(cx2, tx2, "SELECT count(*) FROM inv.movement WHERE site_id=@s", ("s", site));
            lin = Support.Scalar<long>(cx2, tx2, "SELECT count(*) FROM prov.lineage WHERE site_id=@s", ("s", site));
            clk = Support.Scalar<long>(cx2, tx2, "SELECT count(*) FROM ops.sim_clock");
            tx2.Rollback();
        }

        var fi = new FileInfo(outPath);
        w.WriteLine();
        w.WriteLine($"wrote             {outPath}  ({fi.Length / 1024.0:0.0} KB)");
        w.WriteLine($"after rollback    wrk.work_q {wq}, inv.movement {mv}, prov.lineage {lin}, " +
                    $"ops.sim_clock {clk} — {(wq + mv + lin + clk == 0 ? "nothing persisted" : "ROWS SURVIVED")}");

        var ok = wq + mv + lin + clk == 0 && prov01 + prov02 + ledg01 == 0;
        if (!ok) w.WriteLine("FAILED.");
        return ok ? 0 : 1;
    }

    private static double Lerp(NpgsqlDataReader r, int a, int b, double t)
    {
        if (r.IsDBNull(a) || r.IsDBNull(b)) return double.NaN;
        var x0 = (double)r.GetDecimal(a);
        var x1 = (double)r.GetDecimal(b);
        return Math.Round(x0 + (x1 - x0) * t, 4);
    }

    // =====================================================================
    // The procedure chain: real operations, real ledger rows.
    // =====================================================================

    private sealed record ChainResult(
        List<object> Ledger, List<object> Lineage, List<object> Steps, int SeamCrossings);

    /// <summary>
    /// Receive from two named islands, put away above the ground floor, pick to
    /// staging, kit into one finished good, ship it and cut a BOL.
    ///
    /// Five of the page's six procedure labels come from here as GENUINE
    /// <c>inv.movement</c> rows rather than as motion with a caption: receipt,
    /// putaway, pick, kit_consume / kit_produce, ship. The sixth, kitting as a
    /// LOCATION, is the one thing this site cannot supply — see the note the
    /// export carries about it.
    /// </summary>
    /// <summary>Where the chain happens: chosen once, used by the followed trips and by the operations.</summary>
    private sealed record ChainPlan(
        int TopFloor, string DoorA, string DoorB, string RackA, string RackB,
        string StgA, string StgB, string StgKit, string StgShip);

    private static ChainPlan PlanChain(NpgsqlConnection cx, NpgsqlTransaction tx, string site,
        List<string> dockSlots, List<string> stageSlots)
    {
        // The highest floor this site has, read from the slot master. On FID-01
        // that is floor 2 and the putaway therefore crosses a lift; on a
        // single-floor site it is floor 1 and the same chain runs with no lift
        // in it, which is the template behaving correctly rather than a
        // special case.
        var topFloor = Support.Scalar<int>(cx, tx,
            "SELECT max(floor) FROM loc.slot WHERE site_id=@s", ("s", site));
        var racks = Slots(cx, tx,
            "SELECT slot_id FROM loc.slot WHERE site_id=@s AND floor=@f AND zone_id LIKE 'RACK%' ORDER BY slot_id LIMIT 2",
            ("s", site), ("f", topFloor));
        if (racks.Count < 2) throw new InvalidOperationException($"{site} has fewer than two rack slots on floor {topFloor}");
        if (dockSlots.Count == 0 || stageSlots.Count < 4)
            throw new InvalidOperationException($"{site} has no dock door or too few staging positions for a kit");

        return new ChainPlan(topFloor, dockSlots[0], dockSlots[Math.Min(1, dockSlots.Count - 1)],
            racks[0], racks[1], stageSlots[0], stageSlots[1], stageSlots[2], stageSlots[3]);
    }

    private static ChainResult RunProcedureChain(
        NpgsqlConnection cx, NpgsqlTransaction tx, string site, ChainPlan plan, TextWriter w)
    {
        const string client = "ORBL";
        const string actor = "sim/timeline";
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var seamBefore = Seam.Crossings;
        var steps = new List<object>();

        var topFloor = plan.TopFloor;
        var racks = new List<string> { plan.RackA, plan.RackB };
        var doorA = plan.DoorA;
        var doorB = plan.DoorB;
        var stgA = plan.StgA;
        var stgB = plan.StgB;
        var stgKit = plan.StgKit;
        var stgShip = plan.StgShip;

        var ordA = $"TL-IN-A-{stamp}";
        var ordB = $"TL-IN-B-{stamp}";
        CreateInboundOrder.Execute(cx, Guid.NewGuid(), new CreateInboundOrderRequest(
            site, ordA, client, "raw_material", actor,
            [new OrderLine("RAW-ALLOY", 1200m, "KG")], ExpectedDate: today), tx);
        CreateInboundOrder.Execute(cx, Guid.NewGuid(), new CreateInboundOrderRequest(
            site, ordB, client, "raw_material", actor,
            [new OrderLine("RAW-COMP", 800m, "M")], ExpectedDate: today), tx);

        var lotA = $"ALLOY-{stamp}";
        var lotB = $"COMP-{stamp}";
        var rcvA = Receive.Execute(cx, Guid.NewGuid(), new ReceiveRequest(
            site, client, doorA, actor,
            [new ReceiveLine("RAW-ALLOY", 1200m, "KG", today, LotCode: lotA, OrderLine: 1)],
            OrderNumber: ordA,
            Source: new SourceDeclaration(EntryEvent.NonFerryIsland, OriginIsland: "Sinclair")), tx);
        var rcvB = Receive.Execute(cx, Guid.NewGuid(), new ReceiveRequest(
            site, client, doorB, actor,
            [new ReceiveLine("RAW-COMP", 800m, "M", today, LotCode: lotB, OrderLine: 1)],
            OrderNumber: ordB,
            Source: new SourceDeclaration(EntryEvent.NonFerryIsland, OriginIsland: "Blakely")), tx);
        steps.Add(new { step = 1, procedure = "receive", detail = $"1,200 KG RAW-ALLOY at {doorA} from Sinclair; 800 M RAW-COMP at {doorB} from Blakely" });

        var putA = Putaway.Execute(cx, Guid.NewGuid(), new PutawayRequest(
            site, rcvA.StoredItemIds[0], racks[0], 1200m, actor), tx);
        var putB = Putaway.Execute(cx, Guid.NewGuid(), new PutawayRequest(
            site, rcvB.StoredItemIds[0], racks[1], 800m, actor), tx);
        steps.Add(new { step = 2, procedure = "putaway", detail = $"{doorA} -> {racks[0]} and {doorB} -> {racks[1]}, floor {topFloor}" });

        var outA = $"TL-OUT-A-{stamp}";
        var outB = $"TL-OUT-B-{stamp}";
        Support.EnsureOutboundOrder(cx, tx, site, outA, client, "RAW-ALLOY", 1200m, "KG");
        Support.EnsureOutboundOrder(cx, tx, site, outB, client, "RAW-COMP", 800m, "M");
        var pickA = Pick.Execute(cx, Guid.NewGuid(), new PickRequest(
            site, putA.ToStoredItemId, stgA, 1200m, outA, 1, actor), tx);
        var pickB = Pick.Execute(cx, Guid.NewGuid(), new PickRequest(
            site, putB.ToStoredItemId, stgB, 800m, outB, 1, actor), tx);
        steps.Add(new { step = 3, procedure = "pick", detail = $"{racks[0]} -> {stgA} and {racks[1]} -> {stgB}" });

        var tankLot = $"TANK-{stamp}";
        var kit = Kit.Execute(cx, Guid.NewGuid(), new KitRequest(
            site,
            [new KitComponent(pickA.ToStoredItemId, 1200m), new KitComponent(pickB.ToStoredItemId, 800m)],
            ProducedItem: "FAB-TANK", ProducedQty: 1m, ProducedUom: "EA",
            ToSlot: stgKit, Actor: actor, ProducedLotCode: tankLot, ProducedFifoDate: today), tx);
        steps.Add(new { step = 4, procedure = "kit", detail = $"1,200 KG + 800 M consumed into 1 EA FAB-TANK lot {tankLot} at {stgKit}; {kit.LineageIds.Count} lineage edges" });

        // THE SCHEMA WOULD NOT LET THE KIT SHIP STRAIGHT OFF THE KITTING
        // POSITION, and it was right not to. shp.outbound_line carries a CHECK
        // that shipped never exceeds picked, so a finished good has to be
        // PICKED to a shipping lane before it can be loaded — kitting produces
        // stock, it does not allocate it to an order. That is one more pick,
        // one more pair of ledger rows and one more lineage edge than the first
        // draft of this chain had, and the constraint is the reason the chain
        // is now right rather than merely shorter.
        var outK = $"TL-OUT-K-{stamp}";
        Support.EnsureOutboundOrder(cx, tx, site, outK, client, "FAB-TANK", 1m, "EA");
        var pickK = Pick.Execute(cx, Guid.NewGuid(), new PickRequest(
            site, kit.ProducedStoredItemId, stgShip, 1m, outK, 1, actor), tx);
        var ship = Ship.Execute(cx, Guid.NewGuid(), new ShipRequest(
            site, pickK.ToStoredItemId, 1m, outK, 1, actor, Carrier: "Guemes charter"), tx);
        var bol = IssueBol.Execute(cx, Guid.NewGuid(), new IssueBolRequest(
            site, ship.ShipmentId, $"BOL-{stamp}", actor), tx);
        steps.Add(new { step = 5, procedure = "ship", detail = $"{stgKit} -> {stgShip} picked to order {outK}, shipment {ship.ShipmentId}, BOL {bol.BolNumber}" });

        // Read the rows back. Nothing above is reported from the result
        // objects: the export carries what the LEDGER says, because the ledger
        // is the thing the page is claiming to show.
        var ledger = new List<object>();
        using (var cmd = new NpgsqlCommand(
            @"SELECT movement_id, tran_type, item_number, lot_code, from_slot, to_slot,
                     qty_delta, uom, order_number, actor, reason_code, wq_id, stored_item_id
                FROM inv.movement WHERE site_id = @s ORDER BY movement_id", cx, tx))
        {
            cmd.Parameters.AddWithValue("s", site);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                ledger.Add(new
                {
                    movement_id = r.GetInt64(0),
                    tran_type = r.GetString(1),
                    item_number = r.IsDBNull(2) ? (string?)null : r.GetString(2),
                    lot_code = r.IsDBNull(3) ? (string?)null : r.GetString(3),
                    from_slot = r.IsDBNull(4) ? (string?)null : r.GetString(4),
                    to_slot = r.IsDBNull(5) ? (string?)null : r.GetString(5),
                    qty_delta = (double)r.GetDecimal(6),
                    uom = r.IsDBNull(7) ? (string?)null : r.GetString(7),
                    order_number = r.IsDBNull(8) ? (string?)null : r.GetString(8),
                    actor = r.GetString(9),
                    reason_code = r.IsDBNull(10) ? (string?)null : r.GetString(10),
                    wq_id = r.IsDBNull(11) ? (long?)null : r.GetInt64(11),
                    stored_item_id = r.IsDBNull(12) ? (long?)null : r.GetInt64(12),
                });
        }

        var lineage = new List<object>();
        using (var cmd = new NpgsqlCommand(
            @"SELECT lineage_id, child_stored_item_id, parent_stored_item_id, relation, qty_contributed
                FROM prov.lineage WHERE site_id = @s ORDER BY lineage_id", cx, tx))
        {
            cmd.Parameters.AddWithValue("s", site);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                lineage.Add(new
                {
                    lineage_id = r.GetInt64(0),
                    child = r.GetInt64(1),
                    // NULLABLE: a row that entered the modelled universe at a
                    // receipt has a prov.source and no parent, so the lineage
                    // graph has roots. Reading this as non-null threw on the
                    // first receipt, which is the graph being shaped correctly.
                    parent = r.IsDBNull(2) ? (long?)null : r.GetInt64(2),
                    relation = r.GetString(3),
                    qty = (double)r.GetDecimal(4),
                });
        }

        // The deliverable claim of db/004, re-asked here because the drill-down
        // displays it: after the kit the components hold nothing, and the
        // origins are still answerable.
        var origins = Prov.Origins(cx, tx, kit.ProducedStoredItemId);
        var islands = origins.Select(o => o.OriginIsland).Where(s => s is not null)
            .Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();
        steps.Add(new
        {
            step = 6,
            procedure = "origin",
            detail = $"prov.v_origin names {islands.Count} island(s) for FAB-TANK after its components are at zero: " +
                     string.Join(", ", islands)
        });

        w.WriteLine($"procedure chain   {ledger.Count} inv.movement rows, {lineage.Count} prov.lineage edges, " +
                    $"{Seam.Crossings - seamBefore} seam crossings; origins after consumption: {string.Join(", ", islands)}");
        return new ChainResult(ledger, lineage, steps, (int)(Seam.Crossings - seamBefore));
    }

    // =====================================================================
    // Geometry: the render's only source of shape.
    // =====================================================================

    private sealed record Geometry(
        List<object> Slots, List<string> SlotIndex, List<object> Nodes,
        Dictionary<string, int> NodeIndex, List<object> Edges, List<object> Zones, object Bbox);

    private static Geometry LoadGeometry(NpgsqlConnection cx, NpgsqlTransaction tx, string site)
    {
        var slots = new List<object>();
        var slotIndex = new List<string>();
        double x0 = double.MaxValue, x1 = double.MinValue, y0 = double.MaxValue, y1 = double.MinValue;
        using (var cmd = new NpgsqlCommand(
            @"SELECT slot_id, zone_id, floor, aisle, side, bay, lvl, position, x_m, y_m, z_m, capacity, is_pick_face
                FROM loc.slot WHERE site_id = @s ORDER BY slot_id", cx, tx))
        {
            cmd.Parameters.AddWithValue("s", site);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var x = (double)r.GetDecimal(8);
                var y = (double)r.GetDecimal(9);
                x0 = Math.Min(x0, x); x1 = Math.Max(x1, x);
                y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
                slotIndex.Add(r.GetString(0));
                // Positional, not named: 1,802 objects with thirteen keys each
                // is a megabyte of repeated key text for a page that has to
                // fetch it on a click. The column order is declared in the
                // export's own `geometry.slot_columns`, so the page reads the
                // order rather than assuming it.
                slots.Add(new object[]
                {
                    r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3), r.GetString(4),
                    r.GetInt32(5), r.GetInt32(6), r.GetString(7),
                    Math.Round(x, 4), Math.Round(y, 4), Math.Round((double)r.GetDecimal(10), 4),
                    r.GetInt32(11), r.GetBoolean(12) ? 1 : 0,
                });
            }
        }

        var nodes = new List<object>();
        var nodeIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        using (var cmd = new NpgsqlCommand(
            @"SELECT node_id, kind, floor, x_m, y_m, z_m FROM loc.path_node
               WHERE site_id = @s ORDER BY node_id", cx, tx))
        {
            cmd.Parameters.AddWithValue("s", site);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                nodeIndex[r.GetString(0)] = nodes.Count;
                nodes.Add(new object[]
                {
                    r.GetString(0), r.GetString(1), r.GetInt32(2),
                    Math.Round((double)r.GetDecimal(3), 4),
                    Math.Round((double)r.GetDecimal(4), 4),
                    Math.Round((double)r.GetDecimal(5), 4),
                });
            }
        }

        var edges = new List<object>();
        using (var cmd = new NpgsqlCommand(
            @"SELECT from_node, to_node, kind, length_m, capacity_per_hour FROM loc.path_edge
               WHERE site_id = @s ORDER BY from_node, to_node", cx, tx))
        {
            cmd.Parameters.AddWithValue("s", site);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                edges.Add(new object?[]
                {
                    nodeIndex[r.GetString(0)], nodeIndex[r.GetString(1)], r.GetString(2),
                    Math.Round((double)r.GetDecimal(3), 3),
                    r.IsDBNull(4) ? null : Math.Round((double)r.GetDecimal(4), 2),
                });
        }

        var zones = new List<object>();
        using (var cmd = new NpgsqlCommand(
            @"SELECT z.zone_id, z.zone_type, count(s.slot_id), min(s.floor)
                FROM loc.zone z LEFT JOIN loc.slot s ON s.site_id = z.site_id AND s.zone_id = z.zone_id
               WHERE z.site_id = @s GROUP BY z.zone_id, z.zone_type ORDER BY z.zone_id", cx, tx))
        {
            cmd.Parameters.AddWithValue("s", site);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                zones.Add(new
                {
                    zone_id = r.GetString(0),
                    zone_type = r.IsDBNull(1) ? (string?)null : r.GetString(1),
                    slots = r.GetInt64(2),
                    floor = r.IsDBNull(3) ? (int?)null : r.GetInt32(3),
                });
        }

        return new Geometry(slots, slotIndex, nodes, nodeIndex, edges, zones,
            new { x0 = Math.Round(x0, 3), x1 = Math.Round(x1, 3), y0 = Math.Round(y0, 3), y1 = Math.Round(y1, 3) });
    }

    // =====================================================================
    // The document.
    // =====================================================================

    private static object Build(
        string site, string paramsPath, SiteParams declared, SiteParams p,
        double hours, double horizonSeconds, double drain, DateTime anchor,
        string ruleKey, string ruleName, IReadOnlyDictionary<int, char> zoning,
        IReadOnlyDictionary<char, double> carLoad, PathGraph graph, SlotNodeMap slotNodes,
        TravelModel travel, List<Job> jobs, long[] wqIds, DemandSchedule demand,
        Geometry geom, ChainResult chain, List<object> probes, FollowResult follow,
        long prov01, long prov02, long ledg01,
        List<object> servers, List<object> serversByKind)
    {
        var repoRoot = SiteParams.RepoRoot();
        var tasks = new List<object>(jobs.Count);
        for (var i = 0; i < jobs.Count; i++) tasks.Add(TaskJson(jobs[i], wqIds[i]));

        // One serialisation for every trip, so a followed trip and a background
        // trip cannot drift into two formats the page has to read differently.
        object TaskJson(Job j, long wqId)
        {

            // The node chain the truck actually drove. loc.path_edge stores
            // each corridor once and undirected, so the direction of travel is
            // not in the row — it is recovered by walking the route from the
            // origin node, and a route that does not chain is a bug rather
            // than something to render anyway.
            var cur = slotNodes.NodeFor(j.FromSlot);
            var route = new List<int> { geom.NodeIndex[cur] };
            foreach (var e in j.Path)
            {
                if (e.FromNode == cur) cur = e.ToNode;
                else if (e.ToNode == cur) cur = e.FromNode;
                else throw new InvalidOperationException(
                    $"trip {j.Seq} route does not chain at {cur}: edge {e.FromNode}->{e.ToNode}");
                route.Add(geom.NodeIndex[cur]);
            }
            if (cur != slotNodes.NodeFor(j.ToSlot))
                throw new InvalidOperationException($"trip {j.Seq} route ends at {cur}, not at its destination slot's node");

            var passes = new List<object>(j.Trace!.Count);
            foreach (var t in j.Trace!)
                passes.Add(new object[]
                {
                    t.EdgeIndex, Math.Round(t.EnterSeconds, 3), Math.Round(t.ExitSeconds, 3),
                    t.Kind, t.Queued ? 1 : 0,
                });

            return new
            {
                seq = j.Seq,
                wq_id = wqId,
                type = j.TaskType,
                ref_type = j.RefType,
                refk = j.RefKey,
                item = j.ItemNumber,
                from_slot = j.FromSlot,
                to_slot = j.ToSlot,
                dock_door = j.DockDoorSlot,
                car = j.ChosenCar == ' ' ? null : "VRC" + j.ChosenCar,
                arrived_s = Math.Round(j.ArrivedAt, 3),
                started_s = Math.Round(j.StartedAt, 3),
                finished_s = Math.Round(j.FinishedAt, 3),
                duration_s = Math.Max(1, (int)Math.Round(j.FinishedAt - j.StartedAt)),
                dock_wait_s = Math.Round(j.DockWait, 3),
                truck_wait_s = Math.Round(j.TruckWait, 3),
                aisle_wait_s = Math.Round(j.AisleWait, 3),
                lift_wait_s = Math.Round(j.LiftWait, 3),
                lift_service_s = Math.Round(j.LiftService, 3),
                route,
                passes,
            };
        }

        var putaways = jobs.Where(j => j.TaskType == "putaway").ToList();
        var picks = jobs.Where(j => j.TaskType == "pick").ToList();

        return new
        {
            contract = Contract,
            generated_utc = DateTime.UtcNow,
            committed = false,
            rolled_back = true,

            site = new
            {
                site_id = site,
                params_path = Path.GetRelativePath(repoRoot, paramsPath).Replace('\\', '/'),
                // Both of these were wrong on the first run and the export
                // caught it: `floors` read the LAST slot in slot_id order,
                // which is a staging position on floor 1, and reported a
                // two-floor site as one floor. Take the maximum over the slot
                // master, which is the only thing that knows.
                floors = geom.Slots.Count == 0 ? 0 : geom.Slots.Max(o => (int)((object[])o)[2]),
                zone_count = geom.Zones.Count,
                rack_slots = geom.Slots.Count(o => ((string)((object[])o)[1]).StartsWith("RACK", StringComparison.Ordinal)
                                               || ((string)((object[])o)[1]).StartsWith("PICK", StringComparison.Ordinal)),
                slot_count = geom.Slots.Count,
                node_count = graph.NodeCount,
                edge_count = graph.EdgeCount,
                vrc_cars = graph.VrcCars,
                zones = geom.Zones,
            },

            run = new
            {
                horizon_h = hours,
                horizon_s = Math.Round(horizonSeconds, 3),
                drain_s = Math.Round(drain, 3),
                clock_anchor_utc = anchor,
                run_seed = p.RunSeed,
                inbound_pallets_per_hour = p.InboundPalletsPerHour,
                declared_inbound_pallets_per_hour = declared.InboundPalletsPerHour,
                outbound_orders_per_hour = Math.Round(p.OutboundOrdersPerHour, 4),
                pick_pallets_per_hour = Math.Round(
                    p.OutboundOrdersPerHour * p.LinesPerOutboundOrder * p.PalletsPerOutboundLine, 3),
                realized_inbound_pallets = demand.Inbound.Sum(a => a.Pallets),
                realized_inbound_per_hour = Math.Round(demand.Inbound.Sum(a => a.Pallets) / hours, 3),
                fleet = p.ForkliftCount,
                forklift_speed_m_s = p.ForkliftSpeedMetresPerSecond,
                pick_handling_s = travel.PickHandling,
                drop_handling_s = travel.DropHandling,
                dock_doors = p.DockDoors,
                pallets_per_door_hour = p.PalletsPerDoorHour,
                dock_service_s = Math.Round(p.DockServiceSeconds, 3),
                dock_capacity_per_hour = p.DockCapacityPerHour,
                lift_rule = ruleKey,
                lift_rule_name = ruleName,
                lift_zoning = zoning.ToDictionary(k => "A" + k.Key, v => "VRC" + v.Value),
                lift_service_s = graph.VrcCars > 0
                    ? Math.Round(travel.HoldSeconds(graph.AllEdges.First(TravelModel.IsLift)), 3)
                    : (double?)null,
                car_offered_load = carLoad.ToDictionary(k => "VRC" + k.Key, v => Math.Round(v.Value, 4)),
            },

            stats = new
            {
                trips = jobs.Count,
                putaway = putaways.Count,
                pick = picks.Count,
                lift_crossings = jobs.Count(j => j.ChosenCar != ' '),
                mean_task_s = jobs.Count == 0 ? 0 : Math.Round(jobs.Average(j => j.FinishedAt - j.StartedAt), 3),
                mean_truck_wait_s = jobs.Count == 0 ? 0 : Math.Round(jobs.Average(j => j.TruckWait), 3),
                mean_dock_wait_s = putaways.Count == 0 ? 0 : Math.Round(putaways.Average(j => j.DockWait), 3),
                mean_lift_wait_s = jobs.Count(j => j.ChosenCar != ' ') == 0 ? 0
                    : Math.Round(jobs.Where(j => j.ChosenCar != ' ').Average(j => j.LiftWait), 3),
                mean_aisle_wait_s = jobs.Count == 0 ? 0 : Math.Round(jobs.Average(j => j.AisleWait), 3),
                max_aisle_wait_s = jobs.Count == 0 ? 0 : Math.Round(jobs.Max(j => j.AisleWait), 3),
                edge_passes = jobs.Sum(j => j.Trace!.Count),
                servers_by_kind = serversByKind,
                servers,
                oracles = new { PROV_01 = prov01, PROV_02 = prov02, LEDG_01 = ledg01 },
                seam_crossings = chain.SeamCrossings,
            },

            geometry = new
            {
                bbox_m = geom.Bbox,
                slot_columns = new[]
                {
                    "slot_id", "zone_id", "floor", "aisle", "side", "bay", "lvl", "position",
                    "x_m", "y_m", "z_m", "capacity", "is_pick_face",
                },
                node_columns = new[] { "node_id", "kind", "floor", "x_m", "y_m", "z_m" },
                edge_columns = new[] { "from", "to", "kind", "length_m", "capacity_per_hour" },
                pass_columns = new[] { "edge_index", "enter_s", "exit_s", "kind", "queued" },
                slots = geom.Slots,
                nodes = geom.Nodes,
                edges = geom.Edges,
            },

            tasks,
            procedure_chain = chain.Steps,
            ledger = chain.Ledger,
            lineage = chain.Lineage,
            probes,

            // THE FOLLOWED LOT. The chain's own forklift moves, driven through
            // the same run as `tasks`, each joined to its ledger rows by wq_id.
            follow = new
            {
                at_s = Math.Round(follow.At, 3),
                at_basis = "CHOSEN, not data: --follow-at, default a quarter of the horizon. The trailers " +
                           "carrying RAW-ALLOY and RAW-COMP arrive at both doors at this instant.",
                doors = follow.Doors,
                trips = follow.Trips.Select((j, i) => TaskJson(j, follow.WqIds[i])).ToList(),
                probes = follow.Probes,
                kit = new
                {
                    start_s = Math.Round(follow.KitStart, 3),
                    end_s = Math.Round(follow.KitEnd, 3),
                    seconds = follow.Kit.Seconds,
                    kits_per_station_hour = follow.Kit.KitsPerStationHour,
                    basis = follow.Kit.Basis,
                    note = follow.Kit.Note,
                    slot = follow.Plan.StgKit,
                },
                ship = new
                {
                    at_s = Math.Round(follow.ShipAt, 3),
                    slot = follow.Plan.StgShip,
                    note = "The ship row is written when the pick to the shipping lane lands. Loading the " +
                           "trailer is not modelled by the travel model, so the ship has an instant and no duration.",
                },
                origin_note = "prov.v_origin is a query answered after the components are at zero. It is not an " +
                              "event and has no time.",
                causal_reruns = follow.Reruns,
                timing = follow.Timing,
                kits = follow.Kits,
            },

            notes = new[]
            {
                "ROLLED BACK. Every row this file reports was written inside one transaction that was " +
                "rolled back, and the operational tables were re-counted on a fresh connection " +
                "afterwards. There is no --commit flag.",

                "TWO FEEDS. `tasks` is the travel model: real routes over loc.path_edge with real " +
                "queueing at the lift cars and the dock doors. `ledger` and `lineage` are the real " +
                "operations executing against the real schema. The travel model writes no ledger row " +
                "and the operations compute no path; they are not blended.",

                "PROBES ARE THE CHECK. Each probe set ops.sim_clock to one instant, let one UPDATE " +
                "decide which staged rows were in flight at it, and read wrk.v_in_flight back. " +
                "elapsed_fraction and the interpolated metres in `probes` are the DATABASE's answer. " +
                "A renderer that disagrees with them is wrong.",

                "TRUE METRES. Every coordinate here is x_m / y_m / z_m from the slot master and the " +
                "path graph. px_m / py_m / pz_m are not read by this exporter and are not in this file.",

                "duration_s IS THE STORED INTEGER. wrk.work_q.duration_s is an integer column, so the " +
                "stored duration is the model's double rounded. Interpolate from duration_s to match " +
                "the view; the unrounded instants are in started_s / finished_s and in the passes.",

                "KITTING HAS NO LOCATION. params declares kitting.stations and kits_per_station_hour, " +
                "but tools/generate_site.py emits no node of kind 'kitting' and no kitting zone, so " +
                "the slot master cannot say where a kit happens. The chain kits into a STAGE slot " +
                "because that is the only place the data admits. ASSUMPTION; do not draw a kitting " +
                "station from this file.",

                "ASSUMPTION. Everything in `demand` is unsourced, as params/*.json says. The arrival " +
                "process is Poisson, which is less bursty than real ferry-fed arrivals, so queueing " +
                "here is a lower bound on the real site's.",

                "THE FOLLOWED LOT IS REAL TRAFFIC. `follow.trips` are the chain's own forklift moves, run " +
                "in the same scheduler as `tasks`: they queue at the same doors, wait for the same fleet " +
                "and ride the same cars, so `tasks` is the background AS PERTURBED BY THEM. `stats` counts " +
                "`tasks` only; servers, car load and the drain include both. Their start instant is chosen " +
                "(follow.at_s); everything after it is the model's. The kit's duration is params' " +
                "kits_per_station_hour, which params marks ASSUMPTION; the kit has no location (see above).",
            },
        };
    }

    // =====================================================================
    // Helpers
    // =====================================================================

    /// <summary>
    /// Finds the parameters file for a site by READING the site_id out of every
    /// params/*.json, rather than mapping a site code to a filename here. The
    /// day a third site is added, this keeps working.
    /// </summary>
    private static string ResolveParams(string? siteArg, string? explicitPath)
    {
        if (explicitPath is not null) return Path.GetFullPath(explicitPath);
        if (siteArg is null) return SiteParams.DefaultPath();

        var dir = Path.Combine(SiteParams.RepoRoot(), "params");
        foreach (var f in Directory.EnumerateFiles(dir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(f));
            if (doc.RootElement.TryGetProperty("site", out var s) &&
                s.TryGetProperty("site_id", out var id) &&
                string.Equals(id.GetString(), siteArg, StringComparison.OrdinalIgnoreCase))
                return f;
        }
        throw new FileNotFoundException(
            $"no file in {dir} declares site.site_id = {siteArg}. " +
            $"Loaded sites: {string.Join(", ", Directory.EnumerateFiles(dir, "*.json").Select(Path.GetFileName))}");
    }

    /// <summary>
    /// The declared lift-selection zoning, read from the parameters file.
    ///
    /// Read rather than written down: this assignment was chosen exhaustively
    /// over all eight region-to-car options and recorded in params as the fix
    /// that made the site work. A copy of it here would be a second opinion
    /// about a settled decision.
    /// </summary>
    private static Dictionary<int, char> ReadZoning(string paramsPath)
    {
        var map = new Dictionary<int, char>();
        using var doc = JsonDocument.Parse(File.ReadAllText(paramsPath));
        if (!doc.RootElement.TryGetProperty("material_handling", out var mh) ||
            !mh.TryGetProperty("lift_zoning", out var lz)) return map;
        if (lz.TryGetProperty("rule", out var r) &&
            !string.Equals(r.GetString(), "static_zoning", StringComparison.Ordinal)) return map;

        foreach (var prop in lz.EnumerateObject())
        {
            if (prop.Name.Length < 2 || prop.Name[0] != 'A') continue;
            if (!int.TryParse(prop.Name[1..], out var module)) continue;
            var car = prop.Value.GetString();
            if (string.IsNullOrEmpty(car)) continue;
            map[module] = car[^1];
        }
        return map;
    }

    /// <summary>
    /// How long one kit takes at one station, from params' kitting block: one
    /// kit is 3600 / kits_per_station_hour seconds. Read, not assumed; if the
    /// block is absent the kit gets no duration and the export says so.
    /// </summary>
    private static KitTime ReadKitSeconds(string paramsPath)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(paramsPath));
        if (doc.RootElement.TryGetProperty("kitting", out var k) &&
            k.TryGetProperty("kits_per_station_hour", out var rate) &&
            rate.TryGetDouble(out var perHour) && perHour > 0)
        {
            var basis = k.TryGetProperty("kits_per_station_hour_basis", out var b) ? b.GetString() : null;
            return new KitTime(3600.0 / perHour, perHour, basis,
                $"one kit at one station = 3600 / kits_per_station_hour = 3600 / {F(perHour)} s, " +
                $"from params kitting ({basis ?? "no basis given"})");
        }
        return new KitTime(null, null, null,
            "MISSING: params declares no kitting.kits_per_station_hour, so the kit is given no duration");
    }

    private static List<string> Slots(NpgsqlConnection cx, NpgsqlTransaction tx, string sql,
                                      params (string, object)[] ps)
    {
        var list = new List<string>();
        using var cmd = new NpgsqlCommand(sql, cx, tx);
        foreach (var (k, v) in ps) cmd.Parameters.AddWithValue(k, v);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    private static void Exec(NpgsqlConnection cx, NpgsqlTransaction tx, string sql,
                             params (string, object)[] ps)
    {
        using var cmd = new NpgsqlCommand(sql, cx, tx);
        foreach (var (k, v) in ps) cmd.Parameters.AddWithValue(k, v);
        cmd.ExecuteNonQuery();
    }

    private static int Fail(TextWriter w, string why)
    {
        w.WriteLine();
        w.WriteLine("FAILED: " + why);
        return 1;
    }

    private static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    private static double ArgDouble(string[] args, string name, double fallback)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length &&
               double.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? v : fallback;
    }

    private static string? ArgString(string[] args, string name, string? fallback)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
    }
}
