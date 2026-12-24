using System.Text.Json;

namespace Archipelago.Sim;

// =========================================================================
// THE SCHEDULE THE WEATHER ACTS ON — sailings, work steps, the climber.
//
// Run twice with the same code path: once against an empty field (the
// baseline) and once against the scenario's field. Every difference between
// the two is therefore weather and nothing else. A cell that covers nothing
// produces a field whose every factor is 1, and the two runs come out equal
// to the last bit. That is tested, by exact equality.
//
// Time is minutes after 00:00 of scenario day 0, as doubles. Weather is
// evaluated per whole minute (ActivityTrack); progress within a minute is
// continuous, so a step's end is not rounded to the minute.
// =========================================================================

public sealed record SiteInfo(string Id, string Name, GeoPoint P);

public sealed record LegInfo(
    string LegId, string Mode, string From, string To,
    double CrossingMin, double SailingsPerDay, IReadOnlyList<GeoPoint> Waypoints);

public sealed class Network
{
    public required Dictionary<string, SiteInfo> Sites { get; init; }
    public required Dictionary<string, LegInfo> Legs { get; init; }
}

/// <param name="At">Where the work happens when that is not the site's own
/// point: one of several farm plots across an island, or a marina that is not
/// the warehouse. Weather is evaluated here. Optional "at" in network-ops.json.</param>
public sealed record WorkStep(string Kind, string? Site, string? Activity, double Minutes,
    double? StartMin, (double A, double B)? Shift, string? Leg, string? Label,
    GeoPoint? At = null, string? AtName = null);

public sealed record FlowDef(string Id, string Label, IReadOnlyList<string> After, IReadOnlyList<WorkStep> Steps);

public sealed record SiteActivity(string Site, string Activity, double ShiftA, double ShiftB, string Label,
    GeoPoint? At = null, string? AtName = null);

public sealed class NetworkOps
{
    public int HorizonMin { get; init; } = 4320;
    public IReadOnlyList<int> Days { get; init; } = new[] { 0, 1 };
    public double FirstDepartureMin { get; init; } = 330;
    public double LastDepartureMin { get; init; } = 1290;
    public Dictionary<string, double> SingleDeparture { get; init; } = new() { ["default"] = 660 };
    public string ClimberBase { get; init; } = "FID-01";
    public IReadOnlyList<double> ClimberSlotsOfDay { get; init; } = new double[] { 120, 480, 840, 1200 };
    public double ClimberCutoffMin { get; init; } = 60;
    public IReadOnlyList<SiteActivity> SiteActivities { get; init; } = Array.Empty<SiteActivity>();
    public IReadOnlyList<FlowDef> Flows { get; init; } = Array.Empty<FlowDef>();

    public static string DefaultPath() => Path.Combine(SiteParams.RepoRoot(), "params", "network-ops.json");
    public static NetworkOps Load(string? path = null) => Parse(File.ReadAllText(path ?? DefaultPath()));

    public static NetworkOps Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        var tt = r.GetProperty("timetable");
        var single = new Dictionary<string, double>();
        foreach (var p in tt.GetProperty("single_departure_min").EnumerateObject()) single[p.Name] = p.Value.GetDouble();
        var cl = r.GetProperty("climber");
        var acts = new List<SiteActivity>();
        foreach (var a in r.GetProperty("site_activities").GetProperty("rows").EnumerateArray())
        {
            var (ap, an) = ReadAt(a);
            acts.Add(new SiteActivity(a.GetProperty("site").GetString()!, a.GetProperty("activity").GetString()!,
                a.GetProperty("shift")[0].GetDouble(), a.GetProperty("shift")[1].GetDouble(),
                WeatherScenario.Str(a, "label") ?? "", ap, an));
        }
        var flows = new List<FlowDef>();
        foreach (var f in r.GetProperty("flows").GetProperty("rows").EnumerateArray())
        {
            var steps = new List<WorkStep>();
            foreach (var s in f.GetProperty("steps").EnumerateArray())
            {
                (double, double)? shift = s.TryGetProperty("shift", out var sh) ? (sh[0].GetDouble(), sh[1].GetDouble()) : null;
                double? start = s.TryGetProperty("start_min", out var st) ? st.GetDouble() : null;
                var (sp, sn) = ReadAt(s);
                steps.Add(new WorkStep(s.GetProperty("kind").GetString()!, WeatherScenario.Str(s, "site"),
                    WeatherScenario.Str(s, "activity"), WeatherScenario.Num(s, "minutes", 0), start, shift,
                    WeatherScenario.Str(s, "leg"), WeatherScenario.Str(s, "label"), sp, sn));
            }
            var after = f.TryGetProperty("after", out var af) ? af.EnumerateArray().Select(x => x.GetString()!).ToList() : new List<string>();
            flows.Add(new FlowDef(f.GetProperty("id").GetString()!, WeatherScenario.Str(f, "label") ?? "", after, steps));
        }
        return new NetworkOps
        {
            HorizonMin = r.GetProperty("horizon_min").GetInt32(),
            Days = r.GetProperty("days").EnumerateArray().Select(x => x.GetInt32()).ToList(),
            FirstDepartureMin = tt.GetProperty("first_departure_min").GetDouble(),
            LastDepartureMin = tt.GetProperty("last_departure_min").GetDouble(),
            SingleDeparture = single,
            ClimberBase = cl.GetProperty("base_site").GetString()!,
            ClimberSlotsOfDay = cl.GetProperty("departures_min_of_day").EnumerateArray().Select(x => x.GetDouble()).ToList(),
            ClimberCutoffMin = cl.GetProperty("cutoff_min").GetDouble(),
            SiteActivities = acts,
            Flows = flows
        };
    }

    /// <summary>"at": { "lat", "lon", "name" }, or nothing.</summary>
    private static (GeoPoint?, string?) ReadAt(JsonElement e)
    {
        if (!e.TryGetProperty("at", out var at) || at.ValueKind != JsonValueKind.Object) return (null, null);
        return (new GeoPoint(at.GetProperty("lat").GetDouble(), at.GetProperty("lon").GetDouble()), WeatherScenario.Str(at, "name"));
    }

    /// <summary>Scheduled departures of one leg on one day, derived from
    /// sailings_per_day. In memory only: net.sailing is not written.</summary>
    public IEnumerable<double> Departures(LegInfo leg, int day)
    {
        var n = (int)Math.Round(leg.SailingsPerDay);
        if (n <= 0) yield break;
        if (n == 1)
        {
            var t = SingleDeparture.TryGetValue(leg.LegId, out var v) ? v : SingleDeparture.GetValueOrDefault("default", 660);
            yield return day * 1440 + t;
            yield break;
        }
        var span = (LastDepartureMin - FirstDepartureMin) / (n - 1);
        for (int i = 0; i < n; i++) yield return day * 1440 + FirstDepartureMin + i * span;
    }
}

/// <summary>Minutes lost to one (cell, rule) pair.</summary>
public sealed class CauseBook
{
    public readonly SortedDictionary<string, double> ByKey = new(StringComparer.Ordinal);
    public void Add(string? cell, string? rule, double minutes)
    {
        if (minutes <= 0 || rule is null) return;
        var k = (cell ?? "?") + "|" + rule;
        ByKey[k] = ByKey.GetValueOrDefault(k) + minutes;
    }
    public void AddAll(CauseBook o) { foreach (var kv in o.ByKey) ByKey[kv.Key] = ByKey.GetValueOrDefault(kv.Key) + kv.Value; }
    public IEnumerable<string> Cells => ByKey.Keys.Select(k => k.Split('|')[0]).Distinct();
    public double Total => ByKey.Values.Sum();
}

public sealed class SailingResult
{
    public required string LegId; public required string Mode; public required string From; public required string To;
    public required int Day; public required int Index; public required double Sched;
    public double Dep, Arr, HeldMin, SlowMin; public bool Cancelled;
    public CauseBook Causes = new();
}

public sealed class StepResult
{
    public required int Seq; public required WorkStep Step;
    public double Ready, Start, End, LostMin, WaitMin;
    public SailingResult? Sailing;
    public ClimberSlot? Climber;
    public CauseBook Causes = new();
    public string? Note;
}

public sealed class FlowResult
{
    public required string FlowId; public required int Day; public required string Label;
    public double Release; public string? ReleasedBy;
    public List<StepResult> Steps = new();
    public double End => Steps.Count == 0 ? Release : Steps[^1].End;
    public bool Incomplete;
}

public sealed class ClimberSlot
{
    public required int Day; public required int Index; public required double Sched;
    public double Dep, HeldMin, PushedMin; public CauseBook Causes = new();
}

public sealed class SiteOpsResult
{
    public required SiteActivity Row;
    public double HeldMin, SlowedLossMin;
    public CauseBook Causes = new();
    public List<(double A, double B, string Rule, string Cell, bool Recovering)> Holds = new();
    public double LostMin => HeldMin + SlowedLossMin;
}

public sealed class ScheduleRun
{
    public required List<SailingResult> Sailings;
    public required List<ClimberSlot> Climbers;
    public required List<FlowResult> Flows;
    public required List<SiteOpsResult> SiteOps;
}

/// <summary>The schedule, run against one weather field.</summary>
public sealed class WeatherSchedule
{
    private readonly Network _net;
    private readonly NetworkOps _ops;
    private readonly WeatherRules _rules;
    private readonly WeatherField _field;
    private readonly Dictionary<string, ActivityTrack> _tracks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(GeoPoint P, double Km)>> _routes = new();

    public const double RouteSampleKm = 0.5;

    public WeatherSchedule(Network net, NetworkOps ops, WeatherRules rules, WeatherField field)
    { _net = net; _ops = ops; _rules = rules; _field = field; }

    public ActivityTrack Track(string activity, GeoPoint p)
    {
        var key = activity + "@" + p.Lat.ToString("R") + "," + p.Lon.ToString("R");
        if (_tracks.TryGetValue(key, out var t)) return t;
        if (!_rules.Activities.TryGetValue(activity, out var a))
            throw new InvalidOperationException($"activity '{activity}' has no entry in params/weather-rules.json");
        t = ActivityTrack.Compute(_field, a, p, _ops.HorizonMin + 1440);
        _tracks[key] = t;
        return t;
    }

    /// <summary>The leg's track resampled every RouteSampleKm, with the
    /// cumulative distance at each sample.</summary>
    public List<(GeoPoint P, double Km)> Route(LegInfo leg)
    {
        if (_routes.TryGetValue(leg.LegId, out var r)) return r;
        r = new List<(GeoPoint, double)>();
        var w = leg.Waypoints;
        double acc = 0;
        r.Add((w[0], 0));
        for (int i = 0; i < w.Count - 1; i++)
        {
            var seg = WxGeo.Km(w[i], w[i + 1]);
            var n = Math.Max(1, (int)Math.Ceiling(seg / RouteSampleKm));
            for (int k = 1; k <= n; k++)
            {
                var u = (double)k / n;
                r.Add((new GeoPoint(w[i].Lat + (w[i + 1].Lat - w[i].Lat) * u, w[i].Lon + (w[i + 1].Lon - w[i].Lon) * u), acc + seg * u));
            }
            acc += seg;
        }
        _routes[leg.LegId] = r;
        return r;
    }

    public ScheduleRun Run()
    {
        var sailings = new List<SailingResult>();
        var horizonDays = (int)Math.Ceiling(_ops.HorizonMin / 1440.0);
        foreach (var leg in _net.Legs.Values.OrderBy(l => l.LegId, StringComparer.Ordinal))
            for (int d = 0; d < horizonDays; d++)
            {
                int i = 0;
                foreach (var sched in _ops.Departures(leg, d)) sailings.Add(Sail(leg, d, i++, sched));
            }
        var climbers = Climbers(horizonDays);
        var flows = new List<FlowResult>();
        foreach (var d in _ops.Days)
        {
            var done = new Dictionary<string, FlowResult>();
            foreach (var f in _ops.Flows)
            {
                var fr = RunFlow(f, d, done, sailings, climbers);
                done[f.Id] = fr;
                flows.Add(fr);
            }
        }
        var siteOps = _ops.SiteActivities.Select(SiteOps).ToList();
        return new ScheduleRun { Sailings = sailings, Climbers = climbers, Flows = flows, SiteOps = siteOps };
    }

    // ------------------------------------------------------------ sailing
    private SailingResult Sail(LegInfo leg, int day, int index, double sched)
    {
        var a = _rules.Activities[leg.Mode];
        var route = Route(leg);
        var tracks = route.Select(s => Track(leg.Mode, s.P)).ToList();
        var res = new SailingResult { LegId = leg.LegId, Mode = leg.Mode, From = leg.From, To = leg.To, Day = day, Index = index, Sched = sched };

        // Departure hold: the master does not sail while any part of the
        // track is under a hold rule. Held past max_hold_min: cancelled.
        double t = sched;
        while (true)
        {
            var held = -1;
            for (int i = 0; i < tracks.Count; i++) if (tracks[i].F(t) <= 0) { held = i; break; }
            if (held < 0) break;
            if (t - sched >= a.MaxHoldMin)
            {
                res.Cancelled = true; res.Dep = res.Arr = double.NaN; res.HeldMin = t - sched;
                return res;
            }
            res.Causes.Add(tracks[held].C(t), tracks[held].R(t), 1);
            t += 1;
        }
        res.Dep = t; res.HeldMin = t - sched;

        // Underway: nominal speed from the crossing time, slowed by the
        // factor at the vessel's position. A hold that arises mid-crossing
        // does not stop the boat; it proceeds at underway_hold_factor.
        var total = route[^1].Km;
        var v = total / leg.CrossingMin;
        double dist = 0; int si = 0;
        while (dist < total - 1e-9)
        {
            while (si < route.Count - 1 && route[si + 1].Km <= dist) si++;
            var tr = tracks[si];
            var f = tr.F(t);
            if (f <= 0) f = a.UnderwayHoldFactor;
            var sliceEnd = Math.Floor(t) + 1;
            var dt = sliceEnd - t;
            var need = (total - dist) / (v * f);
            if (need <= dt)
            {
                res.SlowMin += need * (1 - f); res.Causes.Add(tr.C(t), tr.R(t), need * (1 - f));
                t += need; dist = total; break;
            }
            dist += v * f * dt;
            res.SlowMin += dt * (1 - f); res.Causes.Add(tr.C(t), tr.R(t), dt * (1 - f));
            t = sliceEnd;
        }
        res.Arr = t;
        return res;
    }

    // ------------------------------------------------------------ climber
    private List<ClimberSlot> Climbers(int horizonDays)
    {
        var baseP = _net.Sites[_ops.ClimberBase].P;
        var a = _rules.Activities["climber_departure"];
        var tr = Track("climber_departure", baseP);
        var list = new List<ClimberSlot>();
        double prev = double.NegativeInfinity;
        for (int d = 0; d < horizonDays; d++)
            for (int i = 0; i < _ops.ClimberSlotsOfDay.Count; i++)
            {
                var sched = d * 1440 + _ops.ClimberSlotsOfDay[i];
                var s = new ClimberSlot { Day = d, Index = i, Sched = sched };
                var t = Math.Max(sched, prev + a.MinSeparationMin);
                s.PushedMin = t - sched;
                while (tr.F(t) <= 0 && t < _ops.HorizonMin + 1440) { s.Causes.Add(tr.C(t), tr.R(t), 1); t += 1; }
                s.Dep = t; s.HeldMin = t - sched - s.PushedMin;
                prev = t;
                list.Add(s);
            }
        return list;
    }

    // ------------------------------------------------------------ work
    /// <summary>Run a work step from ready time r. Inside its shift only, when
    /// it has one; progress per minute at the activity's factor there.</summary>
    private StepResult Work(int seq, WorkStep st, int day, double r)
    {
        var p = st.At ?? _net.Sites[st.Site!].P;
        var tr = Track(st.Activity!, p);
        var res = new StepResult { Seq = seq, Step = st, Ready = r };
        double t = r;
        if (st.StartMin is double s0) t = Math.Max(t, day * 1440 + s0);
        double remaining = st.Minutes;
        double started = double.NaN;
        var guard = _ops.HorizonMin + 2880;
        while (remaining > 1e-9 && t < guard)
        {
            double sliceEnd = Math.Floor(t) + 1;
            if (st.Shift is (double A, double B))
            {
                var dd = Math.Floor(t / 1440);
                var tod = t - dd * 1440;
                if (tod < A) { t = dd * 1440 + A; continue; }
                if (tod >= B) { t = (dd + 1) * 1440 + A; continue; }
                sliceEnd = Math.Min(sliceEnd, dd * 1440 + B);
            }
            if (double.IsNaN(started)) started = t;
            var dt = sliceEnd - t;
            var f = tr.F(t);
            if (f > 0 && remaining <= f * dt)
            {
                var used = remaining / f;
                res.LostMin += used * (1 - f); res.Causes.Add(tr.C(t), tr.R(t), used * (1 - f));
                t += used; remaining = 0; break;
            }
            remaining -= f * dt;
            res.LostMin += dt * (1 - f); res.Causes.Add(tr.C(t), tr.R(t), dt * (1 - f));
            t = sliceEnd;
        }
        res.Start = double.IsNaN(started) ? t : started;
        res.End = t;
        return res;
    }

    private FlowResult RunFlow(FlowDef f, int day, Dictionary<string, FlowResult> done,
                               List<SailingResult> sailings, List<ClimberSlot> climbers)
    {
        var fr = new FlowResult { FlowId = f.Id, Day = day, Label = f.Label, Release = day * 1440 };
        foreach (var dep in f.After)
        {
            var up = done[dep];
            if (up.Incomplete) { fr.Incomplete = true; }
            if (up.End > fr.Release) { fr.Release = up.End; fr.ReleasedBy = dep; }
        }
        if (fr.Incomplete) { fr.Release = double.NaN; return fr; }
        double r = fr.Release;
        int seq = 0;
        foreach (var st in f.Steps)
        {
            StepResult sr;
            switch (st.Kind)
            {
                case "work":
                    sr = Work(seq, st, day, r);
                    break;
                case "sail":
                {
                    var leg = _net.Legs[st.Leg!];
                    var buf = _rules.Activities[leg.Mode].LoadBufferMin;
                    var s = sailings.Where(x => x.LegId == leg.LegId && !x.Cancelled && x.Dep >= r + buf)
                                    .OrderBy(x => x.Dep).FirstOrDefault();
                    sr = new StepResult { Seq = seq, Step = st, Ready = r };
                    if (s is null) { fr.Incomplete = true; sr.Start = sr.End = double.NaN; sr.Note = "no sailing left in the horizon"; fr.Steps.Add(sr); return fr; }
                    sr.Sailing = s; sr.Start = s.Dep; sr.End = s.Arr; sr.WaitMin = s.Dep - r;
                    sr.Causes.AddAll(s.Causes);
                    break;
                }
                case "climb":
                {
                    var c = climbers.Where(x => x.Dep >= r + _ops.ClimberCutoffMin).OrderBy(x => x.Dep).FirstOrDefault();
                    sr = new StepResult { Seq = seq, Step = st, Ready = r };
                    if (c is null) { fr.Incomplete = true; sr.Start = sr.End = double.NaN; sr.Note = "no climber left in the horizon"; fr.Steps.Add(sr); return fr; }
                    sr.Climber = c; sr.Start = sr.End = c.Dep; sr.WaitMin = c.Dep - r;
                    sr.Causes.AddAll(c.Causes);
                    break;
                }
                default: throw new InvalidOperationException("unknown step kind " + st.Kind);
            }
            fr.Steps.Add(sr);
            r = sr.End;
            seq++;
        }
        return fr;
    }

    // ------------------------------------------------------------ site ops
    private SiteOpsResult SiteOps(SiteActivity row)
    {
        var tr = Track(row.Activity, row.At ?? _net.Sites[row.Site].P);
        var res = new SiteOpsResult { Row = row };
        (double A, string Rule, string Cell, bool Rec)? open = null;
        for (int t = 0; t < _ops.HorizonMin; t++)
        {
            var tod = t % 1440;
            var inShift = tod >= row.ShiftA && tod < row.ShiftB;
            var f = tr.Factor[t];
            var holdNow = inShift && f <= 0;
            if (inShift)
            {
                if (f <= 0) { res.HeldMin += 1; res.Causes.Add(tr.Cell[t], tr.Rule[t], 1); }
                else if (f < 1) { res.SlowedLossMin += 1 - f; res.Causes.Add(tr.Cell[t], tr.Rule[t], 1 - f); }
            }
            var key = holdNow ? (tr.Rule[t] ?? "?", tr.Cell[t] ?? "?", tr.Recovering[t]) : default;
            if (open is { } o && (!holdNow || o.Rule != key.Item1 || o.Cell != key.Item2 || o.Rec != key.Item3))
            { res.Holds.Add((o.A, t, o.Rule, o.Cell, o.Rec)); open = null; }
            if (holdNow && open is null) open = (t, key.Item1, key.Item2, key.Item3);
        }
        if (open is { } last) res.Holds.Add((last.A, _ops.HorizonMin, last.Rule, last.Cell, last.Rec));
        return res;
    }
}
