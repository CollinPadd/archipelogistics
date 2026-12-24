using System.Text.Json;

namespace Archipelago.Sim;

// =========================================================================
// THE WEATHER LAYER — cells, rules and the field they make.
//
// Weather is SCENARIO INPUT, not ledger data. Nothing in this file or in
// WeatherSchedule.cs touches the database: a scenario is a JSON file, the
// rules are params/weather-rules.json, and the result is a file under
// out/weather/. inv.* and net.* are never written, and no sailing is
// fabricated into net.sailing; the timetable the weather acts on is derived
// in memory (see WeatherSchedule.cs and params/network-ops.json).
//
// The one modelling decision that matters here: at a point, every weather
// VARIABLE takes its worst value over the cells covering it, and each
// activity then runs at the LOWEST factor any of its triggered rules gives.
// Overlapping cells take the worst effect, never the sum. That is tested.
//
// Deterministic: the only random draw is one gust factor per cell, from a
// generator seeded by (scenario seed, FNV-1a of the cell id). FNV and not
// string.GetHashCode, which .NET randomises per process.
// =========================================================================

public readonly record struct GeoPoint(double Lat, double Lon);

public static class WxGeo
{
    public const double EarthKm = 6371.0088;

    public static double Km(GeoPoint a, GeoPoint b)
    {
        double p1 = a.Lat * Math.PI / 180, p2 = b.Lat * Math.PI / 180;
        double dp = p2 - p1, dl = (b.Lon - a.Lon) * Math.PI / 180;
        double h = Math.Pow(Math.Sin(dp / 2), 2) + Math.Cos(p1) * Math.Cos(p2) * Math.Pow(Math.Sin(dl / 2), 2);
        return 2 * EarthKm * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    /// <summary>Move km along a compass bearing (0 = north). Local flat-earth
    /// step, which is exact enough over the tens of km a cell drifts.</summary>
    public static GeoPoint Offset(GeoPoint p, double bearingDeg, double km)
    {
        var b = bearingDeg * Math.PI / 180;
        var dLat = km * Math.Cos(b) / 111.32;
        var dLon = km * Math.Sin(b) / (111.32 * Math.Cos(p.Lat * Math.PI / 180));
        return new GeoPoint(p.Lat + dLat, p.Lon + dLon);
    }

    public static uint Fnv1a(string s)
    {
        uint h = 2166136261;
        foreach (var c in s) { h ^= c; h *= 16777619; }
        return h;
    }
}

/// <summary>One circular weather cell as the user placed it.</summary>
public sealed record WeatherCell(
    string Id, string Type, string Intensity,
    double Lat, double Lon, double RadiusKm, double? RadiusEndKm,
    double DriftKmh, double DriftBearingDeg,
    double StartMin, double EndMin)
{
    /// <summary>Optional "comes and goes": [onLo, onHi, offLo, offHi] in minutes.
    /// The window is partitioned into alternating spells whose lengths are drawn
    /// from those ranges. Null means the cell is on for its whole window.</summary>
    public double[]? BurstSpec { get; init; }

    /// <summary>The on-spells, fixed at load from the scenario seed. Null when
    /// BurstSpec is null.</summary>
    public IReadOnlyList<(double A, double B)>? Spells { get; init; }

    public bool ActiveAt(double t)
    {
        if (t < StartMin || t >= EndMin) return false;
        if (Spells is null) return true;
        foreach (var (a, b) in Spells) if (t >= a && t < b) return true;
        return false;
    }

    /// <summary>Partition [start, end) into on/off spells, starting with an on
    /// spell. Draw k is FNV-1a of "seed|id|burst|k" over 2^32 - the same string
    /// and hash the page uses, so both sides get the same spells with no shared
    /// RNG. Deterministic per (seed, cell id); a different seed reshuffles.</summary>
    public static List<(double A, double B)> Partition(int seed, string id, double start, double end, double[] spec)
    {
        var ic = System.Globalization.CultureInfo.InvariantCulture;
        var spells = new List<(double, double)>();
        double t = start; bool on = true; int k = 0;
        while (t < end && k < 10000)
        {
            var u = Mix(WxGeo.Fnv1a(seed.ToString(ic) + "|" + id + "|burst|" + k.ToString(ic))) / 4294967296.0;
            double lo = on ? spec[0] : spec[2], hi = on ? spec[1] : spec[3];
            var dur = Math.Max(5, Math.Round(lo + (hi - lo) * u));
            if (on) spells.Add((t, Math.Min(end, t + dur)));
            t += dur; on = !on; k++;
        }
        return spells;
    }

    /// <summary>MurmurHash3 fmix32. FNV-1a alone barely moves when only the
    /// last character changes, which made every spell the same length.</summary>
    public static uint Mix(uint h)
    {
        unchecked { h ^= h >> 16; h *= 0x85ebca6b; h ^= h >> 13; h *= 0xc2b2ae35; h ^= h >> 16; }
        return h;
    }

    public GeoPoint CentreAt(double t)
    {
        var hours = Math.Max(0, Math.Min(t, EndMin) - StartMin) / 60.0;
        return WxGeo.Offset(new GeoPoint(Lat, Lon), DriftBearingDeg, DriftKmh * hours);
    }

    /// <summary>The "dynamic radius": linear from RadiusKm at the start to
    /// RadiusEndKm at the end. Without an end radius it is constant.</summary>
    public double RadiusAt(double t)
    {
        if (RadiusEndKm is null || EndMin <= StartMin) return RadiusKm;
        var u = Math.Clamp((t - StartMin) / (EndMin - StartMin), 0, 1);
        return RadiusKm + (RadiusEndKm.Value - RadiusKm) * u;
    }
}

public sealed class WeatherScenario
{
    public string Id { get; init; } = "clear";
    public string Title { get; init; } = "No weather";
    public int Seed { get; init; } = 20261223;
    public double FreezingLevelM { get; init; } = 2500;
    public string? Note { get; init; }
    public List<WeatherCell> Cells { get; init; } = new();

    public static WeatherScenario Clear(int seed = 20261223) => new() { Id = "baseline", Title = "No weather (baseline)", Seed = seed };

    public static WeatherScenario Load(string path) => Parse(File.ReadAllText(path));

    public static WeatherScenario Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        var seed = r.TryGetProperty("seed", out var s) ? s.GetInt32() : 20261223;
        var cells = new List<WeatherCell>();
        if (r.TryGetProperty("cells", out var cs))
            foreach (var c in cs.EnumerateArray())
            {
                double? rEnd = c.TryGetProperty("radius_end_km", out var re) && re.ValueKind == JsonValueKind.Number ? re.GetDouble() : null;
                var id = c.GetProperty("id").GetString()!;
                double t0 = c.GetProperty("start_min").GetDouble(), t1 = c.GetProperty("end_min").GetDouble();
                double[]? spec = null;
                if (c.TryGetProperty("bursts", out var bu) && bu.ValueKind == JsonValueKind.Object)
                {
                    var on = bu.GetProperty("on_min"); var off = bu.GetProperty("off_min");
                    spec = new[] { on[0].GetDouble(), on[1].GetDouble(), off[0].GetDouble(), off[1].GetDouble() };
                }
                cells.Add(new WeatherCell(
                    id,
                    c.GetProperty("type").GetString()!,
                    c.GetProperty("intensity").GetString()!,
                    c.GetProperty("lat").GetDouble(), c.GetProperty("lon").GetDouble(),
                    c.GetProperty("radius_km").GetDouble(), rEnd,
                    Num(c, "drift_kmh", 0), Num(c, "drift_bearing_deg", 0),
                    t0, t1)
                {
                    BurstSpec = spec,
                    Spells = spec is null ? null : WeatherCell.Partition(seed, id, t0, t1, spec)
                });
            }
        return new WeatherScenario
        {
            Id = Str(r, "id") ?? "scenario",
            Title = Str(r, "title") ?? "scenario",
            Seed = seed,
            FreezingLevelM = Num(r, "freezing_level_m", 2500),
            Note = Str(r, "note"),
            Cells = cells
        };
    }

    internal static double Num(JsonElement e, string k, double d) =>
        e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : d;
    internal static string? Str(JsonElement e, string k) =>
        e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>The physical state a cell of one type and intensity produces.</summary>
public sealed record CellConditions(
    double? VisibilityNm, double? WindKt, double? RainMmH,
    bool Lightning, double CloudTopM, bool ThickCloud);

public sealed record WeatherRule(
    string Id, string Variable, double Threshold, double Factor, double ResumeAfterMin,
    string Basis, string? Source)
{
    public bool IsHold => Factor <= 0;

    /// <summary>Does this rule trigger for a point state, and which cell made it?</summary>
    public bool Test(in PointState s, out string? cell)
    {
        switch (Variable)
        {
            case "visibility_nm_lt": cell = s.VisCell; return s.VisNm < Threshold;
            case "wind_kt_gte": cell = s.WindCell; return s.WindKt >= Threshold;
            case "gust_kt_gte": cell = s.GustCell; return s.GustKt >= Threshold;
            case "gust_spread_kt_gte": cell = s.SpreadCell; return s.GustSpreadKt >= Threshold;
            case "rain_mm_h_gte": cell = s.RainCell; return s.RainMmH >= Threshold;
            case "lightning_within_km": cell = s.LightningCell; return s.LightningKm <= Threshold;
            case "thick_cloud_freezing_within_km": cell = s.CloudCell; return s.CloudKm <= Threshold;
            default: throw new InvalidOperationException("unknown rule variable " + Variable);
        }
    }
}

public sealed record ActivityRules(
    string Name, string Kind, string Label, IReadOnlyList<WeatherRule> Rules,
    double MaxHoldMin, double UnderwayHoldFactor, double LoadBufferMin, double MinSeparationMin);

public sealed class WeatherRules
{
    public required Dictionary<string, Dictionary<string, CellConditions>> Types { get; init; }
    public required Dictionary<string, (double Lo, double Hi)> GustRange { get; init; }
    public required Dictionary<string, ActivityRules> Activities { get; init; }

    public static string DefaultPath() => Path.Combine(SiteParams.RepoRoot(), "params", "weather-rules.json");
    public static WeatherRules Load(string? path = null) => Parse(File.ReadAllText(path ?? DefaultPath()));

    public static WeatherRules Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var types = new Dictionary<string, Dictionary<string, CellConditions>>();
        var gust = new Dictionary<string, (double, double)>();
        foreach (var t in root.GetProperty("weather_types").EnumerateObject())
        {
            var byI = new Dictionary<string, CellConditions>();
            foreach (var i in t.Value.GetProperty("conditions_by_intensity").EnumerateObject())
            {
                var v = i.Value;
                byI[i.Name] = new CellConditions(
                    v.TryGetProperty("visibility_nm", out var vis) ? vis.GetDouble() : null,
                    v.TryGetProperty("wind_kt", out var w) ? w.GetDouble() : null,
                    v.TryGetProperty("rain_mm_h", out var rn) ? rn.GetDouble() : null,
                    v.TryGetProperty("lightning", out var l) && l.GetBoolean(),
                    WeatherScenario.Num(v, "cloud_top_m", 0),
                    v.TryGetProperty("thick_cloud", out var tc) && tc.GetBoolean());
            }
            types[t.Name] = byI;
            if (t.Value.TryGetProperty("gust_factor_range", out var g))
                gust[t.Name] = (g[0].GetDouble(), g[1].GetDouble());
        }
        var acts = new Dictionary<string, ActivityRules>();
        foreach (var a in root.GetProperty("activities").EnumerateObject())
        {
            var v = a.Value;
            var rules = new List<WeatherRule>();
            foreach (var r in v.GetProperty("rules").EnumerateArray())
            {
                var when = r.GetProperty("when").EnumerateObject().Single();
                var eff = r.GetProperty("effect");
                var hold = eff.TryGetProperty("hold", out var h) && h.GetBoolean();
                rules.Add(new WeatherRule(
                    r.GetProperty("id").GetString()!, when.Name, when.Value.GetDouble(),
                    hold ? 0 : eff.GetProperty("factor").GetDouble(),
                    WeatherScenario.Num(eff, "resume_after_min", 0),
                    r.GetProperty("basis").GetString()!, WeatherScenario.Str(r, "source")));
            }
            acts[a.Name] = new ActivityRules(a.Name, v.GetProperty("kind").GetString()!,
                WeatherScenario.Str(v, "label") ?? a.Name, rules,
                WeatherScenario.Num(v, "max_hold_min", 0), WeatherScenario.Num(v, "underway_hold_factor", 0.35),
                WeatherScenario.Num(v, "load_buffer_min", 0), WeatherScenario.Num(v, "min_separation_min", 0));
        }
        return new WeatherRules { Types = types, GustRange = gust, Activities = acts };
    }
}

/// <summary>The combined state at one point and minute: each variable at its
/// worst over every covering cell, with the cell that set it.</summary>
public struct PointState
{
    public double VisNm; public string? VisCell;
    public double WindKt; public string? WindCell;
    public double GustKt; public string? GustCell;
    public double GustSpreadKt; public string? SpreadCell;
    public double RainMmH; public string? RainCell;
    public double LightningKm; public string? LightningCell;
    public double CloudKm; public string? CloudCell;

    public static PointState Calm() => new()
    { VisNm = double.PositiveInfinity, LightningKm = double.PositiveInfinity, CloudKm = double.PositiveInfinity };
}

/// <summary>A cell resolved against the rules: its physical conditions and
/// its seeded gust factor.</summary>
public sealed record ResolvedCell(WeatherCell Cell, CellConditions C, double GustFactor);

public sealed class WeatherField
{
    public IReadOnlyList<ResolvedCell> Cells { get; }
    public double FreezingLevelM { get; }

    public WeatherField(WeatherRules rules, WeatherScenario sc)
    {
        FreezingLevelM = sc.FreezingLevelM;
        var list = new List<ResolvedCell>();
        foreach (var c in sc.Cells)
        {
            if (!rules.Types.TryGetValue(c.Type, out var byI))
                throw new InvalidOperationException($"cell {c.Id}: unknown weather type '{c.Type}' (params/weather-rules.json)");
            if (!byI.TryGetValue(c.Intensity, out var cond))
                throw new InvalidOperationException($"cell {c.Id}: unknown intensity '{c.Intensity}' for {c.Type}");
            double gf = 1;
            if (rules.GustRange.TryGetValue(c.Type, out var gr))
            {
                var rng = new Random(unchecked(sc.Seed ^ (int)WxGeo.Fnv1a(c.Id)));
                gf = gr.Lo + (gr.Hi - gr.Lo) * rng.NextDouble();
            }
            list.Add(new ResolvedCell(c, cond, gf));
        }
        Cells = list;
    }

    public PointState At(GeoPoint p, double t)
    {
        var s = PointState.Calm();
        foreach (var rc in Cells)
        {
            var c = rc.Cell;
            if (!c.ActiveAt(t)) continue;
            var d = WxGeo.Km(p, c.CentreAt(t));
            var edge = Math.Max(0, d - c.RadiusAt(t));
            var inside = edge <= 0;
            var k = rc.C;
            if (inside)
            {
                if (k.VisibilityNm is double v && v < s.VisNm) { s.VisNm = v; s.VisCell = c.Id; }
                if (k.WindKt is double w)
                {
                    if (w > s.WindKt) { s.WindKt = w; s.WindCell = c.Id; }
                    var g = w * rc.GustFactor;
                    if (g > s.GustKt) { s.GustKt = g; s.GustCell = c.Id; }
                    if (g - w > s.GustSpreadKt) { s.GustSpreadKt = g - w; s.SpreadCell = c.Id; }
                }
                if (k.RainMmH is double r && r > s.RainMmH) { s.RainMmH = r; s.RainCell = c.Id; }
            }
            if (k.Lightning && edge < s.LightningKm) { s.LightningKm = edge; s.LightningCell = c.Id; }
            if (k.ThickCloud && k.CloudTopM > FreezingLevelM && edge < s.CloudKm) { s.CloudKm = edge; s.CloudCell = c.Id; }
        }
        return s;
    }
}

/// <summary>
/// One activity at one point, evaluated minute by minute over the horizon.
/// Precomputed by a forward sweep because two rules carry state: a hold with
/// resume_after_min stays on for that long after its condition last held
/// (the 30-minute lightning rule, the wet-ground recovery lag).
/// </summary>
public sealed class ActivityTrack
{
    public readonly double[] Factor;
    public readonly string?[] Rule;
    public readonly string?[] Cell;
    public readonly bool[] Recovering;
    public int Horizon => Factor.Length;

    public ActivityTrack(int horizon)
    {
        Factor = new double[horizon]; Rule = new string?[horizon]; Cell = new string?[horizon];
        Recovering = new bool[horizon];
        Array.Fill(Factor, 1.0);
    }

    /// <summary>Factor at minute t; outside the horizon the weather is calm.</summary>
    public double F(double t) { var i = (int)Math.Floor(t); return i >= 0 && i < Factor.Length ? Factor[i] : 1.0; }
    public string? R(double t) { var i = (int)Math.Floor(t); return i >= 0 && i < Rule.Length ? Rule[i] : null; }
    public string? C(double t) { var i = (int)Math.Floor(t); return i >= 0 && i < Cell.Length ? Cell[i] : null; }

    public static ActivityTrack Compute(WeatherField field, ActivityRules a, GeoPoint p, int horizon)
    {
        var tr = new ActivityTrack(horizon);
        if (field.Cells.Count == 0 || a.Rules.Count == 0) return tr;
        var last = new double[a.Rules.Count];
        var lastCell = new string?[a.Rules.Count];
        Array.Fill(last, double.NegativeInfinity);
        for (int t = 0; t < horizon; t++)
        {
            var s = field.At(p, t + 0.5);   // mid-minute, so a cell that starts at 360 covers minute 360
            double f = 1, until = double.NegativeInfinity; string? rule = null, cell = null; bool rec = false;
            for (int i = 0; i < a.Rules.Count; i++)
            {
                var r = a.Rules[i];
                var trig = r.Test(s, out var who);
                if (trig) { last[i] = t; lastCell[i] = who; }
                var active = trig || (r.ResumeAfterMin > 0 && t < last[i] + r.ResumeAfterMin + 1 && t > last[i]);
                if (!active) continue;
                // Lowest factor wins. On a tie (two holds, say), credit the
                // rule that keeps the activity stopped longest: it is the one
                // that decides when work restarts.
                var u = last[i] + r.ResumeAfterMin;
                if (r.Factor < f || (r.Factor == f && rule is not null && u > until))
                {
                    f = r.Factor; rule = r.Id; cell = trig ? who : lastCell[i]; rec = !trig; until = u;
                }
            }
            tr.Factor[t] = f; tr.Rule[t] = rule; tr.Cell[t] = cell; tr.Recovering[t] = rec;
        }
        return tr;
    }
}
