using System.Text.Json;

using Archipelago.Sim;

namespace Archipelago.Tests;

// =========================================================================
// THE WEATHER LAYER. sim/Archipelago.Sim/Weather.cs, WeatherSchedule.cs,
// WeatherRun.cs, params/weather-rules.json, docs/weather.md.
//
// No database. Weather is scenario input and the model never touches the
// schema, so these tests build a small network in memory and run it against
// the REAL rules file - the thresholds are the thing under test, and a copy
// of them here would test the copy.
//
// The four the brief asked for, plus the two that keep them honest:
//   * a cell that covers nothing changes nothing, by EXACT equality;
//   * fog over a leg delays that leg and nothing else;
//   * overlapping cells take the worst effect, not the sum;
//   * a lightning hold delays the climber by exactly the expected amount;
//   * the cascade: a held source misses its boat and rides the next one;
//   * every rule in the rules file is labelled, and every cited source exists.
// =========================================================================

public sealed class WeatherTests
{
    private static readonly WeatherRules Rules = WeatherRules.Load();

    // Two parallel east-west legs 30 km apart, a third site far away, and
    // the elevator base at B. Real-looking latitudes so the distances mean
    // what they say.
    private static readonly GeoPoint A = new(48.50, -122.95), B = new(48.50, -122.70);
    private static readonly GeoPoint D = new(48.77, -122.95), E = new(48.77, -122.70);

    private static Network Net() => new()
    {
        Sites = new()
        {
            ["A"] = new SiteInfo("A", "farm landing", A),
            ["B"] = new SiteInfo("B", "hub and elevator base", B),
            ["D"] = new SiteInfo("D", "north landing", D),
            ["E"] = new SiteInfo("E", "north hub", E),
        },
        Legs = new()
        {
            ["L-AB"] = new LegInfo("L-AB", "state_ferry", "A", "B", 60, 6, new[] { A, B }),
            ["L-DE"] = new LegInfo("L-DE", "state_ferry", "D", "E", 60, 6, new[] { D, E }),
        }
    };

    private static NetworkOps Ops(double climberSlot = 1200) => new()
    {
        HorizonMin = 2880,
        Days = new[] { 0 },
        ClimberBase = "B",
        ClimberSlotsOfDay = new[] { climberSlot },
        ClimberCutoffMin = 60,
        SiteActivities = new[]
        {
            new SiteActivity("A", "farming", 360, 1080, "farm"),
            new SiteActivity("B", "dock_yard", 300, 1380, "hub yard"),
        },
        Flows = new[]
        {
            new FlowDef("CROP", "crop", Array.Empty<string>(), new[]
            {
                new WorkStep("work", "A", "farming", 120, 360, (360, 1080), null, "harvest"),
                new WorkStep("sail", null, null, 0, null, null, "L-AB", null),
                new WorkStep("work", "B", "dock_yard", 30, null, null, null, "receive"),
                new WorkStep("climb", null, null, 0, null, null, null, null),
            }),
            new FlowDef("NORTH", "north", Array.Empty<string>(), new[]
            {
                new WorkStep("sail", null, null, 0, 600, null, "L-DE", null),
            }),
        }
    };

    private static WeatherScenario Sc(params WeatherCell[] cells) =>
        new() { Id = "t", Title = "t", Seed = 7, FreezingLevelM = 2500, Cells = cells.ToList() };

    private static WeatherCell Cell(string id, string type, string intensity, GeoPoint at, double r, double t0, double t1) =>
        new(id, type, intensity, at.Lat, at.Lon, r, null, 0, 0, t0, t1);

    private static ScheduleRun Run(WeatherScenario sc, NetworkOps? ops = null) =>
        new WeatherSchedule(Net(), ops ?? Ops(), Rules, new WeatherField(Rules, sc)).Run();

    private static ScheduleRun Baseline(NetworkOps? ops = null) => Run(WeatherScenario.Clear(7), ops);

    private static void AssertSameSchedule(ScheduleRun x, ScheduleRun y)
    {
        Assert.Equal(x.Sailings.Count, y.Sailings.Count);
        foreach (var (a, b) in x.Sailings.Zip(y.Sailings))
        {
            Assert.Equal(a.LegId, b.LegId);
            Assert.Equal(a.Dep, b.Dep);          // exact: a tolerance would hide drift
            Assert.Equal(a.Arr, b.Arr);
            Assert.Equal(a.Cancelled, b.Cancelled);
        }
        foreach (var (a, b) in x.Flows.Zip(y.Flows))
            foreach (var (s, t) in a.Steps.Zip(b.Steps)) { Assert.Equal(s.Start, t.Start); Assert.Equal(s.End, t.End); }
        foreach (var (a, b) in x.Climbers.Zip(y.Climbers)) Assert.Equal(a.Dep, b.Dep);
        foreach (var (a, b) in x.SiteOps.Zip(y.SiteOps)) { Assert.Equal(a.HeldMin, b.HeldMin); Assert.Equal(a.SlowedLossMin, b.SlowedLossMin); }
    }

    // ------------------------------------------------------------------ 1
    [Fact]
    public void A_cell_that_covers_nothing_changes_nothing()
    {
        // A severe thunderstorm 150 km south, active all day. Its lightning
        // reach is measured from its edge, so it must still be out of range of
        // every rule (the widest is the climber's 18.52 km).
        var far = Cell("far", "thunderstorm", "severe", new GeoPoint(47.1, -122.8), 10, 0, 2880);
        var wx = Run(Sc(far));
        AssertSameSchedule(Baseline(), wx);
        Assert.All(wx.Sailings, s => Assert.Equal(0, s.Causes.Total));
        Assert.All(wx.SiteOps, s => Assert.Empty(s.Holds));
    }

    // ------------------------------------------------------------------ 2
    [Fact]
    public void Fog_over_a_leg_delays_only_that_leg()
    {
        // Moderate fog (0.6 nm) sitting on the middle of L-AB from 05:00 to
        // 12:00. L-DE is 30 km north and must not move at all.
        var mid = new GeoPoint(48.50, -122.825);
        var fog = Cell("fog", "fog", "moderate", mid, 5, 300, 720);
        var b = Baseline(); var w = Run(Sc(fog));

        var pairs = b.Sailings.Zip(w.Sailings).ToList();
        var ab = pairs.Where(p => p.First.LegId == "L-AB" && p.First.Day == 0 && p.First.Sched < 660).ToList();
        Assert.NotEmpty(ab);
        Assert.All(ab, p => Assert.True(p.Second.Arr > p.First.Arr, $"L-AB {p.First.Sched} should arrive later in fog"));
        Assert.All(ab, p => Assert.Equal(p.First.Dep, p.Second.Dep));   // slowed, not held: 0.6 nm is above the 0.1 nm ferry hold
        Assert.All(pairs.Where(p => p.First.LegId == "L-DE"), p => { Assert.Equal(p.First.Dep, p.Second.Dep); Assert.Equal(p.First.Arr, p.Second.Arr); });
        // fog has no rule for farming or the yard
        foreach (var (x, y) in b.SiteOps.Zip(w.SiteOps)) Assert.Equal(x.HeldMin + x.SlowedLossMin, y.HeldMin + y.SlowedLossMin);
        // and the slowdown is attributed to the cell that made it
        Assert.All(ab, p => Assert.Contains("fog", p.Second.Causes.Cells));
    }

    // ------------------------------------------------------------------ 3
    [Fact]
    public void Overlapping_cells_take_the_worst_effect_not_the_sum()
    {
        var mid = new GeoPoint(48.50, -122.825);
        var one = Sc(Cell("f1", "fog", "moderate", mid, 15, 300, 720));
        var two = Sc(Cell("f1", "fog", "moderate", mid, 15, 300, 720),
                     Cell("f2", "fog", "moderate", new GeoPoint(48.505, -122.82), 15, 300, 720));
        // Two identical bands over the same water are the same weather as one.
        AssertSameSchedule(Run(one), Run(two));

        // The factor at a covered point is the rule's, not the rule's squared.
        var field = new WeatherField(Rules, two);
        var tr = ActivityTrack.Compute(field, Rules.Activities["state_ferry"], mid, 1440);
        Assert.Equal(0.75, tr.Factor[400]);

        // Moderate under severe is severe alone: worst wins.
        var severe = Cell("s", "fog", "severe", mid, 15, 300, 720);
        var both = Sc(severe, Cell("m", "fog", "moderate", mid, 15, 300, 720));
        AssertSameSchedule(Run(Sc(severe)), Run(both));

        // A rain cell and a wind cell over the same yard: the yard runs at the
        // lower of the two factors (0.75 wind), not their product (0.675).
        var yard = Sc(Cell("w", "wind", "moderate", B, 5, 300, 720), Cell("r", "rain", "moderate", B, 5, 300, 720));
        var ytr = ActivityTrack.Compute(new WeatherField(Rules, yard), Rules.Activities["dock_yard"], B, 1440);
        Assert.Equal(0.75, ytr.Factor[400]);
        Assert.Equal("yard-wind", ytr.Rule[400]);
    }

    // ------------------------------------------------------------------ 4
    [Fact]
    public void A_lightning_hold_delays_the_climber_by_the_expected_amount()
    {
        // A light thunderstorm sitting on the base from 01:40 to 02:40, the
        // climber due at 02:00. The rule: hold while lightning is within
        // 10 nm, and for 30 minutes after the last of it. Freezing level is
        // put out of reach so only the lightning rule can bind. Light
        // intensity keeps its gusts under the 29 kt peak-wind rule for any
        // gust factor in the declared range, so the arithmetic is exact:
        //   departs at end_min + resume = 160 + 30 = 190, i.e. +70 min.
        var ops = Ops(climberSlot: 120);
        var storm = Cell("ts", "thunderstorm", "light", B, 2, 100, 160);
        var sc = new WeatherScenario { Id = "t", Title = "t", Seed = 7, FreezingLevelM = 20000, Cells = new() { storm } };
        var b = Baseline(ops); var w = Run(sc, ops);

        var cb = b.Climbers.First(c => c.Day == 0); var cw = w.Climbers.First(c => c.Day == 0);
        Assert.Equal(120, cb.Dep);
        Assert.Equal(190, cw.Dep);
        Assert.Equal(70, cw.HeldMin);
        Assert.Equal(new[] { "ts|llcc-lightning-10nm" }, cw.Causes.ByKey.Keys.ToArray());

        // and the next day's climber, 24 h later, does not move
        Assert.Equal(b.Climbers.First(c => c.Day == 1).Dep, w.Climbers.First(c => c.Day == 1).Dep);
    }

    // ------------------------------------------------------------------ 5
    [Fact]
    public void A_held_source_misses_its_boat_and_rides_the_next_one()
    {
        // Moderate rain over the farm from 06:30 to 07:30. Harvest stops at
        // 06:30 and wet ground holds it for five hours after the rain ends,
        // so the crop cannot make the sailing it caught in the baseline. The
        // flow's added delay at the sail step is exactly the gap to the next
        // scheduled departure on that leg - the cascade, not a guess.
        var rain = Cell("rain", "rain", "moderate", A, 4, 390, 450);
        var b = Baseline(); var w = Run(Sc(rain));
        var fb = b.Flows.First(f => f.FlowId == "CROP"); var fw = w.Flows.First(f => f.FlowId == "CROP");
        var sb = fb.Steps[1].Sailing!; var sw = fw.Steps[1].Sailing!;
        Assert.True(sw.Sched > sb.Sched, "the crop should ride a later sailing");
        Assert.True(fw.Steps[0].End > sb.Dep - Rules.Activities["state_ferry"].LoadBufferMin);
        Assert.Equal(sw.Arr - sb.Arr, fw.Steps[1].End - fb.Steps[1].End);
        Assert.Contains("rain", fw.Steps[0].Causes.Cells);
        // the recovery lag is real: the farm is still held after the rain stops
        var farm = w.SiteOps.First(s => s.Row.Site == "A");
        Assert.Contains(farm.Holds, h => h.Recovering && h.Rule == "wet-ground-moderate");
    }

    // ------------------------------------------------------------------ 6
    [Fact]
    public void Same_scenario_and_seed_replays_identically_and_the_seed_is_the_only_draw()
    {
        var wind = Cell("gusty", "wind", "moderate", B, 6, 300, 900);
        var x = new WeatherField(Rules, Sc(wind)); var y = new WeatherField(Rules, Sc(wind));
        Assert.Equal(x.Cells[0].GustFactor, y.Cells[0].GustFactor);
        AssertSameSchedule(Run(Sc(wind)), Run(Sc(wind)));
        var other = new WeatherField(Rules, new WeatherScenario { Seed = 8, Cells = new() { wind } });
        Assert.NotEqual(x.Cells[0].GustFactor, other.Cells[0].GustFactor);
        var (lo, hi) = Rules.GustRange["wind"];
        Assert.InRange(x.Cells[0].GustFactor, lo, hi);
    }

    // ------------------------------------------------------------------ 6b
    [Fact]
    public void A_cell_that_comes_and_goes_is_cut_into_seeded_spells_and_a_lull_is_clear_air()
    {
        string Json(int seed) => "{\"seed\":" + seed + ",\"cells\":[{\"id\":\"shower\",\"type\":\"rain\",\"intensity\":\"severe\"," +
            "\"lat\":48.5,\"lon\":-122.7,\"radius_km\":6,\"start_min\":300,\"end_min\":900," +
            "\"bursts\":{\"on_min\":[30,80],\"off_min\":[20,60]}}]}";
        var a = WeatherScenario.Parse(Json(7)); var b = WeatherScenario.Parse(Json(7)); var c = WeatherScenario.Parse(Json(8));
        var sp = a.Cells[0].Spells!;
        Assert.Equal(sp, b.Cells[0].Spells!);                       // same seed, same spells
        Assert.NotEqual(sp, c.Cells[0].Spells!);                    // another seed reshuffles
        Assert.True(sp.Count >= 3);
        Assert.Equal(300, sp[0].A);                                 // it starts on
        for (int i = 0; i < sp.Count; i++)
        {
            Assert.InRange(sp[i].A, 300, 900); Assert.InRange(sp[i].B, sp[i].A, 900);
            if (sp[i].B < 900) Assert.InRange(sp[i].B - sp[i].A, 30, 80);
            if (i > 0) Assert.InRange(sp[i].A - sp[i - 1].B, 20, 60); // a real lull between spells
        }
        var field = new WeatherField(Rules, a);
        var lull = (sp[0].B + sp[1].A) / 2;
        Assert.Equal(0, field.At(B, lull).RainMmH);                 // between spells the cell is not there
        Assert.True(field.At(B, sp[1].A + 1).RainMmH > 0);          // and it is back on the next one
        // the fingerprint changes when bursts are added, so a page holding the old result goes stale
        Assert.NotEqual(WeatherRun.Signature(a), WeatherRun.Signature(WeatherScenario.Parse(Json(7).Replace(",\"bursts\":{\"on_min\":[30,80],\"off_min\":[20,60]}", ""))));
    }

    // ------------------------------------------------------------------ 7
    [Fact]
    public void Every_rule_is_labelled_and_every_cited_source_exists()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(WeatherRules.DefaultPath()));
        var sources = doc.RootElement.GetProperty("sources").EnumerateObject().Select(p => p.Name).ToHashSet();
        var allowed = new[] { "SOURCED", "ADAPTED", "ASSUMPTION" };
        foreach (var a in doc.RootElement.GetProperty("activities").EnumerateObject())
            foreach (var r in a.Value.GetProperty("rules").EnumerateArray())
            {
                var basis = r.GetProperty("basis").GetString();
                Assert.Contains(basis, allowed);
                if (basis != "ASSUMPTION")
                {
                    Assert.True(r.TryGetProperty("source", out var s), $"{a.Name}/{r.GetProperty("id")} is {basis} with no source");
                    foreach (var key in s.GetString()!.Split(';', StringSplitOptions.TrimEntries))
                        Assert.Contains(key, sources);
                }
            }
        foreach (var t in doc.RootElement.GetProperty("weather_types").EnumerateObject())
            Assert.Contains(t.Value.GetProperty("basis").GetString(), allowed);
    }
}
