using System.Globalization;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace Archipelago.Sim;

/// <summary>
/// The `weather` subcommand.
///
///   dotnet run --project sim/Archipelago.Sim -- weather --scenario params/weather-scenarios/fog-rosario.json
///   dotnet run --project sim/Archipelago.Sim -- weather --all
///
/// Reads loc.site and net.leg (read-only, in a transaction that is rolled
/// back like every other runner here), the leg tracks from
/// out/network/geography.json, params/weather-rules.json and
/// params/network-ops.json. Runs the schedule twice through the same code,
/// once with no weather and once with the scenario, and writes
/// out/weather/&lt;id&gt;.json for the page and out/weather/&lt;id&gt;-report.md.
///
/// Writes nothing to the database. There is no --commit flag, for the same
/// reason TimelineRun has none: weather is scenario input, not ledger data.
/// </summary>
public static class WeatherRun
{
    public const string Schema = "archipelago.weather-impact/1";

    public static int Execute(string[] args)
    {
        var root = SiteParams.RepoRoot();
        var rules = WeatherRules.Load(Arg(args, "--rules"));
        var ops = NetworkOps.Load(Arg(args, "--ops"));
        var outDir = Arg(args, "--out") ?? Path.Combine(root, "out", "weather");
        Directory.CreateDirectory(outDir);

        var files = new List<string>();
        if (args.Contains("--all"))
            files.AddRange(Directory.GetFiles(Path.Combine(root, "params", "weather-scenarios"), "*.json").OrderBy(f => f, StringComparer.Ordinal));
        else if (Arg(args, "--scenario") is string one) files.Add(Path.GetFullPath(one));
        else
        {
            Console.Error.WriteLine("usage: weather --scenario <file.json> | --all   [--seed N] [--rules f] [--ops f] [--out dir]");
            return 2;
        }

        Network net;
        try { net = LoadNetwork(root); }
        catch (Exception e) { Console.Error.WriteLine("could not read loc.site / net.leg: " + e.Message); return 2; }

        foreach (var f in files)
        {
            var sc = WeatherScenario.Load(f);
            if (Arg(args, "--seed") is string seed) sc = new WeatherScenario
            { Id = sc.Id, Title = sc.Title, Seed = int.Parse(seed, CultureInfo.InvariantCulture), FreezingLevelM = sc.FreezingLevelM, Note = sc.Note, Cells = sc.Cells };
            var (json, report, summary) = Compare(net, ops, rules, sc, Path.GetRelativePath(root, f).Replace('\\', '/'));
            File.WriteAllText(Path.Combine(outDir, sc.Id + ".json"), json);
            File.WriteAllText(Path.Combine(outDir, sc.Id + "-report.md"), report);
            Console.WriteLine($"{sc.Id,-24} {summary}");
        }
        WriteIndex(outDir);
        Console.WriteLine($"wrote {Path.GetRelativePath(root, outDir).Replace('\\', '/')}/  (nothing persisted to the database)");
        return 0;
    }

    private static string? Arg(string[] a, string k) { var i = Array.IndexOf(a, k); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; }

    // ------------------------------------------------------------ inputs
    public static Network LoadNetwork(string root)
    {
        var sites = new Dictionary<string, SiteInfo>(StringComparer.Ordinal);
        var legs = new Dictionary<string, LegInfo>(StringComparer.Ordinal);
        var rows = new List<(string Id, string O, string D, string Mode, double Cm, double Spd)>();
        using (var cx = Db.Open())
        using (var tx = cx.BeginTransaction())
        {
            using (var cmd = new NpgsqlCommand("SELECT site_id, name, lat, lon FROM loc.site WHERE lat IS NOT NULL AND lon IS NOT NULL ORDER BY site_id", cx, tx))
            using (var r = cmd.ExecuteReader())
                while (r.Read())
                    sites[r.GetString(0)] = new SiteInfo(r.GetString(0), r.GetString(1), new GeoPoint((double)r.GetDecimal(2), (double)r.GetDecimal(3)));
            using (var cmd = new NpgsqlCommand("SELECT leg_id, origin_site, dest_site, mode, crossing_minutes, sailings_per_day FROM net.leg ORDER BY leg_id", cx, tx))
            using (var r = cmd.ExecuteReader())
                while (r.Read())
                    rows.Add((r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), (double)r.GetDecimal(4), (double)r.GetDecimal(5)));
            tx.Rollback();
        }
        var tracks = new Dictionary<string, List<GeoPoint>>(StringComparer.Ordinal);
        var geo = Path.Combine(root, "out", "network", "geography.json");
        if (File.Exists(geo))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(geo));
            foreach (var rt in doc.RootElement.GetProperty("routes").EnumerateArray())
            {
                if (!rt.TryGetProperty("waypoints", out var w) || w.GetArrayLength() < 2) continue;
                tracks[rt.GetProperty("leg_id").GetString()!] = w.EnumerateArray().Select(p => new GeoPoint(p[0].GetDouble(), p[1].GetDouble())).ToList();
            }
        }
        foreach (var x in rows)
        {
            if (!sites.ContainsKey(x.O) || !sites.ContainsKey(x.D)) continue;
            var wps = tracks.TryGetValue(x.Id, out var t) ? t : new List<GeoPoint> { sites[x.O].P, sites[x.D].P };
            legs[x.Id] = new LegInfo(x.Id, x.Mode, x.O, x.D, x.Cm, x.Spd, wps);
        }
        return new Network { Sites = sites, Legs = legs };
    }

    // ------------------------------------------------------------ the comparison
    public static (string Json, string Report, string Summary) Compare(Network net, NetworkOps ops, WeatherRules rules, WeatherScenario sc, string scenarioPath)
    {
        var baseRun = new WeatherSchedule(net, ops, rules, new WeatherField(rules, WeatherScenario.Clear(sc.Seed))).Run();
        var field = new WeatherField(rules, sc);
        var wx = new WeatherSchedule(net, ops, rules, field).Run();
        var cmp = new Comparison(baseRun, wx, ops);

        var doc = new Dictionary<string, object?>
        {
            ["schema"] = Schema,
            ["generated_utc"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            ["committed"] = false,
            ["writes_to_database"] = false,
            ["scenario_file"] = scenarioPath,
            ["scenario"] = new Dictionary<string, object?>
            {
                ["id"] = sc.Id, ["title"] = sc.Title, ["seed"] = sc.Seed, ["freezing_level_m"] = sc.FreezingLevelM, ["note"] = sc.Note,
                ["signature"] = Signature(sc),
                ["cells"] = field.Cells.Select(rc => new Dictionary<string, object?>
                {
                    ["id"] = rc.Cell.Id, ["type"] = rc.Cell.Type, ["intensity"] = rc.Cell.Intensity,
                    ["lat"] = rc.Cell.Lat, ["lon"] = rc.Cell.Lon, ["radius_km"] = rc.Cell.RadiusKm, ["radius_end_km"] = rc.Cell.RadiusEndKm,
                    ["drift_kmh"] = rc.Cell.DriftKmh, ["drift_bearing_deg"] = rc.Cell.DriftBearingDeg,
                    ["start_min"] = rc.Cell.StartMin, ["end_min"] = rc.Cell.EndMin,
                    ["bursts"] = rc.Cell.BurstSpec is double[] b
                        ? new Dictionary<string, object?> { ["on_min"] = new[] { b[0], b[1] }, ["off_min"] = new[] { b[2], b[3] } }
                        : null,
                    ["spells"] = rc.Cell.Spells?.Select(sp => new[] { sp.A, sp.B }).ToList(),
                    ["gust_factor"] = R(rc.GustFactor, 3)
                }).ToList()
            },
            ["inputs"] = new Dictionary<string, object?>
            {
                ["rules"] = "params/weather-rules.json", ["ops"] = "params/network-ops.json",
                ["legs"] = "net.leg (read-only)", ["sites"] = "loc.site (read-only)",
                ["tracks"] = "out/network/geography.json, straight line where absent",
                ["horizon_min"] = ops.HorizonMin, ["days"] = ops.Days,
                ["timetable_note"] = "Derived in memory from net.leg.sailings_per_day (ASSUMPTION). net.sailing is not read or written."
            },
            ["summary"] = cmp.Summary(),
            ["sailings"] = cmp.Sailings(),
            ["climber"] = cmp.ClimberJson(),
            ["flows"] = cmp.FlowsJson(),
            ["site_ops"] = cmp.SiteOpsJson(),
            ["notes"] = new[]
            {
                "Weather is scenario input. Nothing here was written to the database; no sailing was created.",
                "Every number on the baseline side is the same code run with no cells. Every difference is weather.",
                "Overlapping cells: each weather variable takes its worst value, and each activity its lowest factor. Effects are never summed.",
                "Each scheduled sailing is computed independently. A late departure does not push the same leg's next departure, because no vessel is assigned to any leg.",
                "The timetable, the flows, the shifts and the climber cadence are ASSUMPTION (params/network-ops.json). The thresholds carry their own basis (params/weather-rules.json)."
            }
        };
        var json = JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = false });
        return (json, cmp.Report(sc, scenarioPath), cmp.OneLine());
    }

    /// <summary>A fingerprint of the cells, built exactly as the page builds
    /// it, so the page can tell whether the impact numbers it is showing
    /// belong to the cells on the chart or to an earlier version of them.</summary>
    public static string Signature(WeatherScenario sc)
    {
        var ic = CultureInfo.InvariantCulture;
        var parts = sc.Cells.OrderBy(c => c.Id, StringComparer.Ordinal).Select(c => string.Join("|",
            c.Id, c.Type, c.Intensity, c.Lat.ToString("F4", ic), c.Lon.ToString("F4", ic),
            c.RadiusKm.ToString("F2", ic), (c.RadiusEndKm ?? c.RadiusKm).ToString("F2", ic),
            c.DriftKmh.ToString("F1", ic), c.DriftBearingDeg.ToString("F0", ic),
            c.StartMin.ToString("F0", ic), c.EndMin.ToString("F0", ic))
            + (c.BurstSpec is double[] b ? "|b:" + string.Join(",", b.Select(v => v.ToString("F0", ic))) : ""));
        var s = sc.Seed.ToString(ic) + "#" + sc.FreezingLevelM.ToString("F0", ic) + "#" + string.Join(";", parts);
        return WxGeo.Fnv1a(s).ToString("x8");
    }

    private static void WriteIndex(string outDir)
    {
        var items = new List<Dictionary<string, object?>>();
        foreach (var f in Directory.GetFiles(outDir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            if (Path.GetFileName(f) == "index.json") continue;
            try
            {
                using var d = JsonDocument.Parse(File.ReadAllText(f));
                var s = d.RootElement.GetProperty("scenario");
                items.Add(new Dictionary<string, object?>
                {
                    ["id"] = s.GetProperty("id").GetString(), ["title"] = s.GetProperty("title").GetString(),
                    ["file"] = Path.GetFileName(f), ["scenario_file"] = d.RootElement.GetProperty("scenario_file").GetString(),
                    ["signature"] = s.GetProperty("signature").GetString()
                });
            }
            catch (JsonException) { }
        }
        File.WriteAllText(Path.Combine(outDir, "index.json"), JsonSerializer.Serialize(new { schema = "archipelago.weather-index/1", results = items }));
    }

    internal static double? R(double v, int d = 1) => double.IsNaN(v) || double.IsInfinity(v) ? null : Math.Round(v, d);

    public static string Clock(double m)
    {
        if (double.IsNaN(m)) return "—";
        var d = (int)Math.Floor(m / 1440);
        var tod = m - d * 1440;
        var hh = (int)Math.Floor(tod / 60); var mm = (int)Math.Floor(tod - hh * 60);
        return $"D{d} {hh:00}:{mm:00}";
    }

    public static string Dur(double m)
    {
        if (double.IsNaN(m)) return "—";
        var neg = m < 0; m = Math.Abs(m);
        var h = (int)Math.Floor(m / 60); var mm = (int)Math.Round(m - h * 60);
        if (mm == 60) { h++; mm = 0; }
        return (neg ? "-" : "") + (h > 0 ? $"{h} h {mm:00} min" : $"{mm} min");
    }
}

/// <summary>Pairs a baseline run with a weather run, item by item.</summary>
public sealed class Comparison
{
    private readonly ScheduleRun _b, _w;
    private readonly NetworkOps _ops;
    public Comparison(ScheduleRun b, ScheduleRun w, NetworkOps ops) { _b = b; _w = w; _ops = ops; }

    private static double? R(double v, int d = 1) => WeatherRun.R(v, d);
    private static List<Dictionary<string, object?>> CauseList(CauseBook c) =>
        c.ByKey.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Select(kv =>
        {
            var p = kv.Key.Split('|');
            return new Dictionary<string, object?> { ["cell"] = p[0], ["rule"] = p[1], ["minutes"] = R(kv.Value) };
        }).ToList();

    public static bool SailingDelayed(SailingResult b, SailingResult w) =>
        w.Cancelled || w.Dep - b.Dep > 0.5 || w.Arr - b.Arr > 0.5;

    public IEnumerable<(SailingResult B, SailingResult W)> SailingPairs() => _b.Sailings.Zip(_w.Sailings);

    public List<Dictionary<string, object?>> Sailings() => SailingPairs().Select(p => new Dictionary<string, object?>
    {
        ["leg_id"] = p.W.LegId, ["mode"] = p.W.Mode, ["from"] = p.W.From, ["to"] = p.W.To,
        ["day"] = p.W.Day, ["index"] = p.W.Index, ["sched"] = R(p.W.Sched),
        ["base"] = new Dictionary<string, object?> { ["dep"] = R(p.B.Dep), ["arr"] = R(p.B.Arr) },
        ["wx"] = new Dictionary<string, object?>
        {
            ["dep"] = R(p.W.Dep), ["arr"] = R(p.W.Arr), ["held_min"] = R(p.W.HeldMin), ["slow_min"] = R(p.W.SlowMin),
            ["cancelled"] = p.W.Cancelled
        },
        ["delayed"] = SailingDelayed(p.B, p.W),
        ["arr_delay_min"] = p.W.Cancelled ? null : R(p.W.Arr - p.B.Arr),
        ["causes"] = CauseList(p.W.Causes)
    }).ToList();

    public Dictionary<string, object?> ClimberJson()
    {
        var slots = _b.Climbers.Zip(_w.Climbers).Select(p => new Dictionary<string, object?>
        {
            ["day"] = p.Second.Day, ["index"] = p.Second.Index, ["sched"] = R(p.Second.Sched),
            ["base_dep"] = R(p.First.Dep), ["wx_dep"] = R(p.Second.Dep),
            ["held_min"] = R(p.Second.HeldMin), ["pushed_min"] = R(p.Second.PushedMin),
            ["causes"] = CauseList(p.Second.Causes)
        }).ToList();
        // cargo waiting at the base: every item staged and not yet departed
        var waiting = new List<Dictionary<string, object?>>();
        foreach (var (run, side) in new[] { (_b, "base"), (_w, "wx") })
            foreach (var f in run.Flows.Where(f => f.Steps.Any(s => s.Step.Kind == "climb")))
            {
                var c = f.Steps.FirstOrDefault(s => s.Step.Kind == "climb");
                if (c is null) continue;
                waiting.Add(new Dictionary<string, object?>
                {
                    ["side"] = side, ["flow"] = f.FlowId, ["day"] = f.Day,
                    ["staged"] = R(c.Ready), ["departs"] = R(c.End), ["wait_min"] = R(c.WaitMin)
                });
            }
        return new Dictionary<string, object?>
        {
            ["base_site"] = _ops.ClimberBase, ["cutoff_min"] = _ops.ClimberCutoffMin, ["slots"] = slots, ["cargo_at_base"] = waiting
        };
    }

    public List<Dictionary<string, object?>> FlowsJson()
    {
        var list = new List<Dictionary<string, object?>>();
        foreach (var (b, w) in _b.Flows.Zip(_w.Flows))
        {
            var steps = new List<Dictionary<string, object?>>();
            var prevDelay = double.IsNaN(w.Release) ? double.NaN : w.Release - b.Release;
            var def = _ops.Flows.First(d => d.Id == w.FlowId);
            if (def.After.Count > 0)
                steps.Add(new Dictionary<string, object?>
                {
                    ["seq"] = -1, ["kind"] = "wait", ["site"] = null, ["activity"] = null, ["leg"] = null,
                    ["label"] = "wait for " + string.Join(", ", def.After),
                    ["base"] = new Dictionary<string, object?> { ["ready"] = R(b.Release), ["start"] = R(b.Release), ["end"] = R(b.Release) },
                    ["wx"] = new Dictionary<string, object?> { ["ready"] = R(w.Release), ["start"] = R(w.Release), ["end"] = R(w.Release) },
                    ["end_delay_min"] = R(prevDelay), ["added_delay_min"] = R(prevDelay),
                    ["why"] = double.IsNaN(prevDelay) ? "an input did not arrive inside the horizon"
                        : prevDelay > 0.5 ? $"the last input to arrive was {w.ReleasedBy}, {WeatherRun.Dur(prevDelay)} later than in the baseline"
                        : $"all inputs on time; {b.ReleasedBy} is the last to arrive in both runs",
                    ["causes"] = new List<Dictionary<string, object?>>()
                });
            for (int i = 0; i < Math.Max(b.Steps.Count, w.Steps.Count); i++)
            {
                var bs = i < b.Steps.Count ? b.Steps[i] : null;
                var ws = i < w.Steps.Count ? w.Steps[i] : null;
                var st = (ws ?? bs)!.Step;
                var endDelay = bs is null || ws is null ? double.NaN : ws.End - bs.End;
                var inc = endDelay - prevDelay;
                steps.Add(new Dictionary<string, object?>
                {
                    ["seq"] = i, ["kind"] = st.Kind, ["site"] = st.Site, ["activity"] = st.Activity, ["leg"] = st.Leg ?? ws?.Sailing?.LegId,
                    ["at"] = AtJson(st.At, st.AtName),
                    ["label"] = st.Label ?? (st.Kind == "sail" ? "sail " + st.Leg : st.Kind == "climb" ? "ride the climber" : st.Activity),
                    ["base"] = bs is null ? null : new Dictionary<string, object?> { ["ready"] = R(bs.Ready), ["start"] = R(bs.Start), ["end"] = R(bs.End), ["sched"] = R(bs.Sailing?.Sched ?? bs.Climber?.Sched ?? double.NaN) },
                    ["wx"] = ws is null ? null : new Dictionary<string, object?> { ["ready"] = R(ws.Ready), ["start"] = R(ws.Start), ["end"] = R(ws.End), ["sched"] = R(ws.Sailing?.Sched ?? ws.Climber?.Sched ?? double.NaN), ["lost_min"] = R(ws.LostMin) },
                    ["end_delay_min"] = R(endDelay),
                    ["added_delay_min"] = R(inc),
                    ["why"] = bs is null || ws is null ? ws?.Note ?? "did not complete" : Why(bs, ws, inc, endDelay),
                    ["causes"] = ws is null ? new() : CauseList(ws.Causes)
                });
                prevDelay = endDelay;
            }
            list.Add(new Dictionary<string, object?>
            {
                ["flow"] = w.FlowId, ["day"] = w.Day, ["label"] = w.Label,
                ["base_release"] = R(b.Release), ["wx_release"] = R(w.Release), ["released_by"] = w.ReleasedBy,
                ["base_end"] = R(b.End), ["wx_end"] = R(w.End), ["end_delay_min"] = R(w.End - b.End),
                ["incomplete"] = w.Incomplete, ["steps"] = steps,
                ["cells"] = UpstreamCells(w).ToList()
            });
        }
        return list;
    }

    /// <summary>Every cell that touched this flow or any flow it waited on.</summary>
    private IEnumerable<string> UpstreamCells(FlowResult f)
    {
        var set = new SortedSet<string>(StringComparer.Ordinal);
        void Walk(FlowResult x)
        {
            foreach (var s in x.Steps) foreach (var c in s.Causes.Cells) set.Add(c);
            var def = _ops.Flows.First(d => d.Id == x.FlowId);
            foreach (var up in def.After)
            {
                var u = _w.Flows.FirstOrDefault(y => y.FlowId == up && y.Day == x.Day);
                if (u is not null) Walk(u);
            }
        }
        Walk(f);
        return set;
    }

    private static string Why(StepResult b, StepResult w, double inc, double endDelay)
    {
        if (Math.Abs(inc) < 0.5 && w.LostMin < 0.5)
            return endDelay > 0.5 ? $"no further delay here; carries +{WeatherRun.Dur(endDelay)} from upstream" : "on time against the baseline";
        if (inc < -0.5 && w.LostMin < 0.5) return $"recovers {WeatherRun.Dur(-inc)} against the baseline (slack in the plan)";
        var parts = new List<string>();
        var top = w.Causes.ByKey.OrderByDescending(kv => kv.Value).FirstOrDefault();
        string cause = top.Key is null ? "" : $"{top.Key.Split('|')[1]} in cell {top.Key.Split('|')[0]}";
        switch (w.Step.Kind)
        {
            case "work":
                if (w.LostMin - b.LostMin > 0.5) parts.Add($"lost {WeatherRun.Dur(w.LostMin - b.LostMin)} to {cause}");
                var shiftSpill = inc - (w.LostMin - b.LostMin);
                if (shiftSpill > 5) parts.Add($"ran past the end of its shift, +{WeatherRun.Dur(shiftSpill)} waiting for the next one");
                break;
            case "sail":
                if (w.Sailing!.Sched != b.Sailing!.Sched)
                    parts.Add($"missed the {WeatherRun.Clock(b.Sailing.Sched)} {w.Sailing.LegId}, rode the {WeatherRun.Clock(w.Sailing.Sched)}");
                if (w.Sailing.HeldMin > 0.5) parts.Add($"sailing held {WeatherRun.Dur(w.Sailing.HeldMin)} ({cause})");
                if (w.Sailing.SlowMin > 0.5) parts.Add($"crossing {WeatherRun.Dur(w.Sailing.SlowMin)} slower ({cause})");
                break;
            case "climb":
                if (w.Climber!.Sched != b.Climber!.Sched)
                    parts.Add($"missed the {WeatherRun.Clock(b.Climber.Sched)} climber, rode the {WeatherRun.Clock(w.Climber.Sched)}");
                if (w.Climber.HeldMin > 0.5) parts.Add($"climber held {WeatherRun.Dur(w.Climber.HeldMin)} ({cause})");
                if (w.Climber.PushedMin > 0.5) parts.Add($"climber pushed {WeatherRun.Dur(w.Climber.PushedMin)} behind a held one");
                break;
        }
        if (parts.Count == 0) parts.Add(inc > 0.5 ? "knock-on from the step before" : "absorbed by slack in the plan");
        return string.Join("; ", parts);
    }

    private static Dictionary<string, object?>? AtJson(GeoPoint? p, string? name) => p is GeoPoint g
        ? new Dictionary<string, object?> { ["lat"] = g.Lat, ["lon"] = g.Lon, ["name"] = name } : null;

    public List<Dictionary<string, object?>> SiteOpsJson() => _w.SiteOps.Select(s => new Dictionary<string, object?>
    {
        ["site"] = s.Row.Site, ["activity"] = s.Row.Activity, ["label"] = s.Row.Label, ["shift"] = new[] { s.Row.ShiftA, s.Row.ShiftB },
        ["at"] = AtJson(s.Row.At, s.Row.AtName),
        ["held_periods"] = HoldPeriods(s), ["held_min"] = R(s.HeldMin), ["slowed_loss_min"] = R(s.SlowedLossMin), ["lost_min"] = R(s.LostMin),
        ["holds"] = s.Holds.Select(h => new Dictionary<string, object?>
        { ["from"] = h.A, ["to"] = h.B, ["rule"] = h.Rule, ["cell"] = h.Cell, ["recovering"] = h.Recovering }).ToList(),
        ["causes"] = CauseList(s.Causes)
    }).ToList();

    /// <summary>Contiguous held periods. A hold whose binding rule changes
    /// part-way (lightning, then gusts, then the 30-minute lightning lag) is
    /// one held operation, listed as several segments.</summary>
    public static int HoldPeriods(SiteOpsResult s)
    {
        int n = 0; double prevEnd = double.NaN;
        foreach (var h in s.Holds) { if (h.A != prevEnd) n++; prevEnd = h.B; }
        return n;
    }

    public FlowResult? CriticalItem(ScheduleRun run, int day) =>
        run.Flows.FirstOrDefault(f => f.Day == day && f.Steps.Any(s => s.Step.Kind == "climb"));

    public double CriticalDelay(int day)
    {
        var b = CriticalItem(_b, day); var w = CriticalItem(_w, day);
        if (b is null || w is null) return double.NaN;
        if (w.Incomplete) return double.PositiveInfinity;
        return w.End - b.End;
    }

    public Dictionary<string, object?> Summary()
    {
        var pairs = SailingPairs().ToList();
        var byCell = new CauseBook();
        foreach (var p in pairs) byCell.AddAll(p.W.Causes);
        foreach (var s in _w.SiteOps) byCell.AddAll(s.Causes);
        foreach (var c in _w.Climbers) byCell.AddAll(c.Causes);
        var cellTotals = byCell.ByKey.GroupBy(kv => kv.Key.Split('|')[0])
            .Select(g => new Dictionary<string, object?> { ["cell"] = g.Key, ["minutes"] = R(g.Sum(x => x.Value)) })
            .OrderByDescending(d => (double)d["minutes"]!).ToList();
        var crit = _ops.Days.Select(d =>
        {
            var b = CriticalItem(_b, d); var w = CriticalItem(_w, d);
            var delay = CriticalDelay(d);
            return new Dictionary<string, object?>
            {
                ["day"] = d, ["flow"] = w?.FlowId,
                ["base_departure"] = b is null ? null : R(b.End), ["wx_departure"] = w is null || w.Incomplete ? null : R(w.End),
                ["delay_min"] = double.IsPositiveInfinity(delay) ? null : R(delay),
                ["missed_horizon"] = double.IsPositiveInfinity(delay),
                ["cells"] = w is null ? new List<string>() : UpstreamCells(w).ToList()
            };
        }).ToList();
        return new Dictionary<string, object?>
        {
            ["sailings_total"] = pairs.Count,
            ["sailings_delayed"] = pairs.Count(p => Comparison.SailingDelayed(p.B, p.W)),
            ["sailings_cancelled"] = pairs.Count(p => p.W.Cancelled),
            ["held_operations"] = _w.SiteOps.Sum(HoldPeriods),
            ["hours_lost_by_site"] = _w.SiteOps.GroupBy(s => s.Row.Site).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new Dictionary<string, object?> { ["site"] = g.Key, ["hours"] = R(g.Sum(x => x.LostMin) / 60, 2) }).ToList(),
            ["climbers_held"] = _w.Climbers.Count(c => c.HeldMin > 0.5 || c.PushedMin > 0.5),
            ["critical_path"] = crit,
            ["minutes_by_cell"] = cellTotals
        };
    }

    public string OneLine()
    {
        var pairs = SailingPairs().ToList();
        var d0 = CriticalDelay(_ops.Days[0]);
        return $"sailings delayed {pairs.Count(p => SailingDelayed(p.B, p.W))}/{pairs.Count}, cancelled {pairs.Count(p => p.W.Cancelled)}, " +
               $"held ops {_w.SiteOps.Sum(HoldPeriods)}, day-0 item to orbit {(double.IsPositiveInfinity(d0) ? "MISSED HORIZON" : "+" + WeatherRun.Dur(d0))}";
    }

    public string Report(WeatherScenario sc, string path)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Weather impact — {sc.Title}");
        sb.AppendLine();
        sb.AppendLine($"Scenario `{path}`, seed {sc.Seed}, signature `{WeatherRun.Signature(sc)}`. Generated by " +
                      "`dotnet run --project sim/Archipelago.Sim -- weather`. Nothing was written to the database.");
        if (sc.Note is not null) { sb.AppendLine(); sb.AppendLine("> " + sc.Note); }
        sb.AppendLine();
        sb.AppendLine("## Summary");
        sb.AppendLine();
        sb.AppendLine("- " + OneLine());
        foreach (var d in _ops.Days)
        {
            var b = CriticalItem(_b, d); var w = CriticalItem(_w, d);
            if (b is null || w is null) continue;
            var delay = CriticalDelay(d);
            sb.AppendLine($"- Day {d} item: baseline climber {WeatherRun.Clock(b.End)}, with weather " +
                          (w.Incomplete ? "**no climber inside the horizon**" : $"{WeatherRun.Clock(w.End)} (**+{WeatherRun.Dur(delay)}**)") +
                          $"; cells on its path: {string.Join(", ", UpstreamCells(w).DefaultIfEmpty("none"))}");
        }
        sb.AppendLine();
        sb.AppendLine("## The cascade, day 0");
        sb.AppendLine();
        sb.AppendLine("| flow | step | baseline end | weather end | delay | added here | why |");
        sb.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var f in FlowsJson().Where(f => (int)f["day"]! == _ops.Days[0]))
            foreach (var s in (List<Dictionary<string, object?>>)f["steps"]!)
            {
                var add = s["added_delay_min"] as double?;
                var end = s["end_delay_min"] as double?;
                var be = (s["base"] as Dictionary<string, object?>)?["end"] as double?;
                var we = (s["wx"] as Dictionary<string, object?>)?["end"] as double?;
                sb.AppendLine($"| {f["flow"]} | {s["label"]} | {WeatherRun.Clock(be ?? double.NaN)} | {WeatherRun.Clock(we ?? double.NaN)} | " +
                              $"{WeatherRun.Dur(end ?? double.NaN)} | {WeatherRun.Dur(add ?? double.NaN)} | {s["why"]} |");
            }
        sb.AppendLine();
        sb.AppendLine("## Delayed or cancelled sailings");
        sb.AppendLine();
        sb.AppendLine("| leg | scheduled | baseline arr | weather dep | weather arr | held | slower | cause |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var p in SailingPairs().Where(p => SailingDelayed(p.B, p.W)))
        {
            var top = p.W.Causes.ByKey.OrderByDescending(kv => kv.Value).FirstOrDefault().Key ?? "";
            sb.AppendLine($"| {p.W.LegId} | {WeatherRun.Clock(p.W.Sched)} | {WeatherRun.Clock(p.B.Arr)} | " +
                          (p.W.Cancelled ? "**cancelled** | — " : $"{WeatherRun.Clock(p.W.Dep)} | {WeatherRun.Clock(p.W.Arr)}") +
                          $" | {WeatherRun.Dur(p.W.HeldMin)} | {WeatherRun.Dur(p.W.SlowMin)} | {top.Replace("|", " / ")} |");
        }
        sb.AppendLine();
        sb.AppendLine("## Hours lost per site (inside each activity's shift)");
        sb.AppendLine();
        sb.AppendLine("| site | activity | held | slowed (equivalent) | holds |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (var s in _w.SiteOps.Where(s => s.LostMin > 0.05))
            sb.AppendLine($"| {s.Row.Site} | {s.Row.Activity} | {WeatherRun.Dur(s.HeldMin)} | {WeatherRun.Dur(s.SlowedLossMin)} | " +
                          string.Join("; ", s.Holds.Select(h => $"{WeatherRun.Clock(h.A)}–{WeatherRun.Clock(h.B)} {h.Rule}{(h.Recovering ? " (recovering)" : "")} [{h.Cell}]")) + " |");
        sb.AppendLine();
        sb.AppendLine("## Climber slots");
        sb.AppendLine();
        sb.AppendLine("| slot | baseline | weather | held | pushed | cause |");
        sb.AppendLine("|---|---|---|---|---|---|");
        foreach (var (b, w) in _b.Climbers.Zip(_w.Climbers))
        {
            var top = w.Causes.ByKey.OrderByDescending(kv => kv.Value).FirstOrDefault().Key ?? "";
            sb.AppendLine($"| {WeatherRun.Clock(w.Sched)} | {WeatherRun.Clock(b.Dep)} | {WeatherRun.Clock(w.Dep)} | {WeatherRun.Dur(w.HeldMin)} | {WeatherRun.Dur(w.PushedMin)} | {top.Replace("|", " / ")} |");
        }
        sb.AppendLine();
        sb.AppendLine("Every timetable, flow, shift and the climber cadence is `ASSUMPTION` (`params/network-ops.json`); each threshold carries its own basis (`params/weather-rules.json`).");
        return sb.ToString();
    }
}
