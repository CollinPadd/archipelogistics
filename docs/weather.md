# The weather layer: cells on the chart, delay to orbit

Built 2026-12-23. The network page (`viz-macro/index.html`) now carries a weather layer. You place
circular cells on the chart, each with a type, an intensity, a drift and a lifetime. Each cell slows or
stops the scheduled work it covers. The page then shows the knock-on delay all the way up to the
elevator's climber departures. The numbers in the impact panel come from the simulation, not the page.

| Path | What it is |
|---|---|
| `params/weather-rules.json` | **every threshold**, each with a `basis` (SOURCED / ADAPTED / ASSUMPTION) and a cited source key |
| `params/network-ops.json` | the plan the weather acts on: derived timetable, flows, shifts, climber cadence. **All `ASSUMPTION`** |
| `params/weather-scenarios/*.json` | the three presets: `fog-rosario`, `pacific-front`, `thunderstorm-fidalgo` |
| `sim/Archipelago.Sim/Weather.cs` | cells, the combined field, rules, the per-minute activity track |
| `sim/Archipelago.Sim/WeatherSchedule.cs` | sailings, work steps, climber slots, the cascade |
| `sim/Archipelago.Sim/WeatherRun.cs` | `-- weather`: baseline vs weather, writes `out/weather/<id>.json`, `<id>-report.md`, `index.json` |
| `sim/Archipelago.Tests/WeatherTests.cs` | 7 tests, no database |
| `viz-macro/style.js` | `--arch-wx-*` tokens (both themes) and `weatherStyle(type)` |

```
dotnet run --project sim\Archipelago.Sim -- weather --all
dotnet run --project sim\Archipelago.Sim -- weather --scenario params\weather-scenarios\pacific-front.json [--seed N]
python -m http.server 8732        # then /viz-macro/index.html#wx=pacific-front&t=D0-08:30
```

`#wx=<preset>` loads a preset, and `&t=D0-13:40` opens it at that moment, paused.

---

## The decision: weather is scenario input, and the ledger never sees it

Nothing in the weather path writes to the database. `-- weather` reads `loc.site` and `net.leg` in a
transaction that it rolls back, and has no `--commit` flag, for the same reason `-- timeline` has none.
`inv.*` and `net.*` are untouched, and **no sailing is fabricated**: `net.sailing` is empty, and it stays
empty. The timetable the weather acts on is derived in memory from `net.leg.sailings_per_day`. That
figure is itself an assumption (`is_verified = false` on all 14 legs). The derivation is labelled as such
in the ops file and in every output.

A migration was not justified. A scenario is a small JSON document that the page also has to read, and a
table would have needed a run identity, which the drill-down write-up already explains does not exist.

**Deterministic and replayable.** The schedule is run twice through the same code: once against an
empty field (the baseline) and once against the scenario's field, so every difference is weather. The
only random draw is one gust factor per cell, seeded by the scenario seed and an FNV-1a hash of the cell
id. FNV is used instead of `string.GetHashCode`, which .NET randomises per process. The same scenario and
seed reproduce the run exactly; that is tested.

---

## How weather becomes delay

**The field.** A cell has a centre that drifts at `drift_kmh` toward `drift_bearing_deg`, and a radius
that goes linearly from `radius_km` to `radius_end_km` over its life (the "dynamic radius"). Its
intensity maps to physical conditions in the rules file: visibility (nm), sustained wind (kt), rain rate
(mm/h), lightning, cloud top and thick cloud. Gust = wind × the cell's seeded gust factor.

**Cells that come and go.** A cell may carry `bursts: { on_min: [lo, hi], off_min: [lo, hi] }`. Its
window is then cut into alternating spells, starting with an on spell. Each spell's length is drawn from
its range, and the cell exists only during on spells. Between them it is clear air: no rule sees it, and
the page draws it as a faint ghost labelled with when it returns. Spell `k` uses
`fmix32(FNV-1a("seed|id|burst|k")) / 2^32`. That is the same string and hash in C#
(`WeatherCell.Partition`) and in the page (`wxSpells`), so the two sides cut identical spells with no
shared RNG. FNV alone barely moves when only the last digit changes, and every spell came out the same
length, hence the murmur3 finaliser. A different seed reshuffles the spells; the same seed replays
them exactly. The fingerprint includes the burst ranges, and each result file lists its `spells`. The
spell lengths are ASSUMPTION, like the cells themselves.

**Combination: worst, never sum.** At a point, each variable takes its worst value over every covering
cell: lowest visibility, highest wind, gust, gust spread and rain, and nearest lightning edge. Each
activity then runs at the **lowest** factor among its triggered rules (a hold is factor 0). Two
overlapping fog banks are one fog bank. Rain plus wind over a yard is the wind's 0.75, not 0.75 × 0.9.
When two holds tie, the one that keeps the work stopped longest is credited, because it decides when work
restarts.

**Lags.** A hold may carry `resume_after_min`: it stays on for that long after its condition last held.
That covers the 30-minute lightning rule and the farming recovery after rain. Farming resumes 3, 5 or 8
hours after light, moderate or heavy rain, rather than restarting instantly.

**Lightning is a distance, not a coverage.** A thunderstorm cell produces lightning anywhere inside it.
A lightning rule tests the distance from the activity to the cell's **edge**, which is why a dock 8 km
outside a storm is still stopped. The page draws that reach as a dotted ring.

**Sailings.** A sailing is held at its scheduled time while any 0.5 km sample of its track is under a hold
rule, and is cancelled if the hold outlasts `max_hold_min`: state ferry 120, county 60, charter 240.
Underway, the vessel moves at nominal speed × the factor where it is. A hold that develops mid-crossing
does not stop it; it proceeds at `underway_hold_factor`.

**Work steps.** A work step progresses minute by minute at its activity's factor at its site, only inside
its shift when it has one. A harvest that cannot finish today carries over to tomorrow's shift. That
carry-over is where a three-hour rain hold becomes a day.

**Climbers.** A climber holds while a launch rule is triggered at the base. Climbers never depart within
`min_separation_min` (120) of each other, so a long hold pushes the slot behind it too. Cargo must be
staged 60 minutes before the climber it rides; it may board a held climber if it is staged 60 minutes
before the actual departure.

**The cascade.** Cargo boards the first non-cancelled sailing that departs at least `load_buffer_min`
after it is ready. The item waits for all three of its inputs. The report and the panel walk each
consignment step by step, giving the added delay at each step and the reason, for example *"missed the
D0 11:54 WSF-SJI-FID, rode the D1 11:54"*. They also list every cell on the path, including cells that
delayed an input the item waited for.

---

## The rules, and where each number came from

Full text, with notes, in `params/weather-rules.json`. Summary:

| Activity | Rule | Threshold | Effect | Basis |
|---|---|---|---|---|
| state ferry | fog | vis < 1 nm / < 0.5 / < 0.1 | ×0.75 / ×0.55 / hold | ADAPTED / ADAPTED / ASSUMPTION |
| | wind | ≥ 28 kt / ≥ 34 kt (gale) | ×0.9 / hold | ASSUMPTION / ADAPTED |
| county ferry | fog | < 1 nm / < 0.25 nm | ×0.7 / hold | ADAPTED / ASSUMPTION |
| | wind | ≥ 25 / ≥ 34 kt | ×0.85 / hold | ASSUMPTION / ADAPTED |
| charter | fog | < 1 nm / < 0.5 nm | ×0.6 / hold | ADAPTED |
| | wind | ≥ 15 / ≥ 20 kt (SCA floor) | ×0.8 / hold | ASSUMPTION / ADAPTED |
| | lightning | ≤ 10 km, +30 min | hold | ADAPTED |
| mining | heavy rain | ≥ 7.6 mm/h | ×0.85 (haul roads) | ADAPTED |
| | lightning | ≤ 10 km, +30 min | hold | SOURCED |
| drilling | sustained wind / gust | ≥ 26 kt / ≥ 35 kt | hold | ADAPTED / ASSUMPTION |
| | lightning | ≤ 10 km, +30 min | hold | SOURCED |
| farming | rain | ≥ 0.25 / 2.5 / 7.6 mm/h | hold, resume +3 / +5 / +8 h | ASSUMPTION / ADAPTED / ADAPTED |
| | lightning | ≤ 10 km, +30 min | hold | SOURCED |
| dock & yard | rain | ≥ 2.5 / ≥ 7.6 mm/h | ×0.9 / ×0.8 | ADAPTED |
| | wind / gust | ≥ 25 kt / ≥ 40 kt | ×0.75 / hold | ASSUMPTION |
| | lightning | ≤ 10 km, +30 min | hold | SOURCED |
| drayage | heavy rain, dense fog, gust ≥ 45 kt | | ×0.8 / ×0.7 / ×0.7 | ADAPTED / ASSUMPTION |
| indoor | none | | | stated, not omitted |
| **climber** | lightning | ≤ 10 nm (18.52 km), +30 min | hold | ADAPTED, 14 CFR 417 App. G |
| | thick cloud into freezing (also icing) | ≤ 5 nm (9.26 km) | hold | ADAPTED, 14 CFR 417 App. G |
| | peak wind, lower tether | gust ≥ 29 kt | hold | ADAPTED, NASA Artemis II |
| | sustained wind | ≥ 37.5 kt | hold | ADAPTED, NASA Artemis II |
| | shear proxy | gust − mean ≥ 15 kt | hold | **ASSUMPTION**, the weakest rule here |

Sources (the full citations are in the file):

- **NWS marine definitions.** Small Craft Advisory 20–33 kt, with regional thresholds that differ;
  gale 34–47 kt.
- **NWS / NOAA marine guide.** The marine Dense Fog Advisory applies at visibility not exceeding 1 nm,
  and the NWS visibility scale calls < 0.5 nm "very poor".
- **Inland Navigation Rules** (33 CFR 83), Rules 6, 19 and 35. They require a safe speed in restricted
  visibility but set no number, which is why every fog speed factor is ADAPTED or ASSUMPTION.
- **AMS Glossary, "Rain".** Light up to 2.5 mm/h, heavy above 7.6 mm/h (conversions of the inch
  figures).
- **OSHA/NOAA FS-3863 and NWS.** The 30/30 lightning guidance: stop work at about 10 km, resume 30
  minutes after the last thunder. It is NOAA guidance that OSHA references, not an OSHA number. NWS
  also advises that a hard-topped vehicle is safe, so drayage has no lightning rule.
- **14 CFR Part 417 Appendix G** (NASA-STD-4010A). Lightning within 10 nm of the flight path holds a
  launch for 30 minutes. A thick cloud layer (> 4,500 ft) within 5 nm that extends into freezing
  temperatures holds it.
- **NASA Artemis II weather criteria.** Peak liftoff winds 29–39 kt; tanking sustained 37.5 kt.
- **29 CFR 1926.1417.** Crane and derrick wind limits are the manufacturer's and the competent
  person's; OSHA publishes none. The 26 kt (30 mph) drilling limit is a secondary utility-industry
  figure, labelled as such.

### Where the launch criteria were adapted, plainly

1. **The "flight path" is the lower tether**, vertical above the FID-01 base, so every distance is
   measured from the base. The LLCC's exceptions (field-mill readings, anvil distance) are not modelled,
   so the model holds at least as long as a launch would.
2. **The thick-cloud rule doubles as the icing rule.** Cloud at sub-freezing temperature is where rime
   accretes on a ribbon, and it is the same condition the LLCC tests for triggered lightning. A cell
   counts if it is thick and its cloud top is above the scenario's `freezing_level_m`.
3. **The wind limits are borrowed from a rocket on a pad.** A climber is a slow lifted mass on a ribbon,
   so these numbers are borrowed, not derived.
4. **Wind shear has no source and no vertical profile.** Gust minus mean is a stand-in.

---

## What the three presets show (seed 20261223)

| Preset | Sailings delayed | Cancelled | Held ops | Day-0 item to orbit |
|---|---|---|---|---|
| Morning fog in Rosario Strait | 21 of 192 | 4 | 0 | **+0 min** |
| Pacific front, wind and rain | 4 of 192 | 0 | 26 | **+18 h** |
| Summer thunderstorm over Fidalgo | 3 of 192 | 2 | 14 | **+18 h** |

**The flows were rebuilt on 2026-12-23 (owner's decision), and these figures are from after it.**
Drilled product now comes from Sinclair, Cypress and Burrows (`GAS-SIN`, `GAS-CYP`, `GAS-BUR`). Ore is
mined on the five islands that had no product: Decatur, Center, Obstruction and Blakely via Lopez, and
Waldron via Orcas (`ORE-DEC` and so on). San Juan only farms, on four plots spread over the island
(`CROP-1` to `CROP-4`), and each plot has its own position (`"at"` in `params/network-ops.json`), so
weather over one farm no longer stops the other three. No site was added. Sinclair and Cypress sail
straight to the Guemes works (`db/012`). Burrows sails from its west-shore landing by the lighthouse (`db/014`), round the north of the island, along the outside of the Flounder Bay sand spit and in past its east end to the Skyline marina (`db/013`, `db/015`, 4.139 km), and
trucks to the county landing. Ore crosses to Anacortes on the state ferry and goes on by county ferry.
The item waits for all twelve. **The ore through Lopez is now the slowest input**: delivered to Guemes
at D0 18:12, it moves the item's plan from the D1 02:00 climber to D1 08:00. That is why both bad
presets cost 18 h, not 24: the same miss lands on D2 02:00 from a later plan.

**The fog is the most visible weather and has the least effect.** The dense core cancels all four 05:30
state-ferry departures and delays 17 more sailings. None of them carries anything the item waits for,
and the plan's slack absorbs the rest.

**The front still costs a day's drilling.** Its wind spells stop all three derricks (Sinclair 2.9 h,
Cypress 2.4 h, Burrows 1.9 h), and none of the three finishes for its 13:00 boat. The drilled product
rides D1's charters, so the item leaves on the D2 02:00 climber, not D1 08:00: **+18 h**. The heavy
core and the D1 showers hold the San Juan valley, west-side and Argyle plots for about 15 h each. The
Roche Harbor Road plot, at the north end, loses 9.4 h and finishes on D0. Those are four numbers now,
not one.

**In the storm, the decisive event is a cancellation, not the lightning at the base.** The lightning
holds the Sinclair and Cypress 13:00 charters for 240 min, and both are cancelled. The Burrows boat
is held 110 min and then sails. The day-0 item again leaves
on D2 02:00 (+18 h).

**A finding the plan did not design in: the climber cadence is not what limits a bad day.** In both
presets that delay the item, the delay is a 1-a-day charter, or the shift boundary of a 1-shift farm.
It is never the climber. A held climber recovers in hours; a missed charter costs 24. If the cadence of
anything is worth sourcing first, it is the charters', and `net.leg` already says that service does not
exist.

---

## The page

- **The weather bar under the chart.** Pick a type, press at the centre and drag to the edge. `Edit
  cells` makes cells draggable: drag the body to move it (the start point is moved by the inverse of the
  drift, so the drawn centre lands under the pointer), or drag the round handle to resize it (the start
  and end radius scale together). The `Weather` layer toggle hides all of it.
- **The scrub in the clock bar** spans D0 06:00 to D2 24:00, the simulation's horizon, and the clock wraps
  at its end. Cells drift and grow on it, and the existing speed buttons drive it.
- **Highlights are a live preview.** The page computes them from the same rules file with the same
  combination rule, including the look-back for resume lags. A band along a leg is drawn in the binding
  cell's colour, solid for a hold and fainter for a slowdown. A ring marks a site, and a larger ring the
  elevator base. Tags are short, and the "right now" list gives every rule and its basis. Until a run
  matches, the preview uses the middle of each gust range and says so. When the loaded run matches, it
  uses the simulation's seeded gust factors.
- **The impact panel is the simulation's.** It shows KPIs, the day-0 critical path step by step,
  climber slots with cargo waiting at the base, hours lost per site, delayed and cancelled sailings, and
  minutes by cell. Rows whose interval contains the clock are tinted as it plays. Both sides compute a
  fingerprint the same way (FNV-1a over a canonical cell string). When the chart no longer matches the
  run, the panel says so and gives the command to re-run, rather than showing someone else's numbers.
  `Save scenario` downloads the cells as a scenario file the simulation runs unchanged, and also copies
  the JSON to the clipboard. A sandboxed frame, such as a published artifact, refuses downloads.
- **The chart is a plane you can turn.** Drag to orbit: horizontal drag turns the heading, vertical drag
  tilts. Shift-drag or right-drag pans, and Ctrl + wheel zooms (a plain wheel scrolls the page). `#view=HEADING,TILT[,ZOOM]` in the address opens the chart already turned. `Tilt`, rotate `⟲ ⟳` and `Flat` sit at the
  top left. It is one CSS 3D transform of the raster and the overlay together, so every mark stays on
  its place. Pointer positions are unprojected through the same matrix onto z = 0, so placing and
  dragging cells works at any angle. Checked headless at 52° tilt, −25° heading and 1.15× zoom: the
  round trip returns the point exactly, and the browser's own hit test lands on all six sites tried. The
  chart is still Web Mercator seen at an angle, so distances read true only when it is `Flat`.
- **Each cell can come and go.** The cell editor's `Comes and goes` box adds default burst ranges.
- **`Elevator` stands the tether up off the chart.** A checkbox in the view controls draws the space
  elevator rising perpendicular to the plane from the Fidalgo base, as a parabola that leans south
  toward the equator (horizontal reach grows with the square of height), with a faint curtain down to
  its footprint so it reads as standing. It is a schematic: drawn at half the chart's height, labelled
  GEO 35,786 km and "not to scale". The climber leaves at each simulated departure (weather or plan
  side, as the resource strip uses), climbs the drawn height in three hours of page clock, and carries
  the item's star when the item was staged for that departure. Seen flat, a perpendicular line is a
  point, so switching it on from flat tilts the chart to 55° and pans toward the base. `&elev=1` in the
  address switches it on.
- **Clicking a warehouse opens its WMS beside the chart**, in the right-hand column in place of the
  network notes. Each procedure the run called (receive, putaway, pick, kit, ship, origin) is a card
  that lights on the site clock. Its ledger movements travel slot to slot as objects and are stamped
  once posted: a transfer nets to zero, a receipt and a ship carry their reason codes, a kit consumes and
  produces. Under them are the books at that instant, rebuilt from posted rows only, and the three
  oracles (PROV-01, PROV-02, LEDG-01) the export ran before its rollback. A site with no warehouse run
  says so and offers FID-01 and LOP-01. `#site=FID-01&st=2400` opens a site paused at t+40:00. The floor
  plan and lot follow stay below the weather section.
- **Turned, the chart sits in a sky.** Tilted, the plane's edges feather into a sea-haze ground and,
  past about 60°, a sky above the horizon; the view lowers just enough to show it. Every name is redrawn
  upright and unforeshortened in a flat overlay above the plane, so it reads at any heading. When names
  would overprint, place names win, then cargo, then weather tags, nearest first; the dropped ones stay
  in the plane and in the panels. Zoom is capped so no corner of the plane passes behind the eye, which
  is what blanked the chart white at high tilt and zoom.
- **Producing sites are drawn as what they do** (from `site_activities`): a hollow drop at a drill
  site, a hollow hexagon at an ore pit, and a furrowed field at each of the four San Juan farm plots.
- **Since 2026-12-23 one token is one resource at one place.** Loads of the same resource on the same
  boat, truck, landing or stockpile draw as one token with a pip per load (a number past six). A
  delivered stockpile carries a check badge, not a caption, and the full status of every load in a
  token is its hover title. The strip below the chart has one card per resource, with a progress pip
  per source and the journey bar of the slowest source, the one the item waits for.
- **Resources in motion.** A `Resources` layer and a strip under the weather bar follow each
  consignment of `params/network-ops.json`: ore (hexagon), drilled product (drop), crop (leaf), the
  Blakely load (crate) and the item (star). At its origin a token's ring fills as the load is collected.
  Waiting for a boat, it sits at the landing with a dashed ring and the departure it waits for. Aboard,
  it moves along the leg's own track with a solid trail behind it and a dashed line ahead; on a truck, it
  moves along the drayage stub. Once delivered it stays at the terminal as stock until the item that
  uses it is made there. Two days' loads on one boat or shelf draw as one token labelled `D0+D1`, or
  `×2` for stock. Each strip row shows the route, a journey bar (work, crossings, trucks, and hatched
  waits) and the clock's place on it. Every instant comes from the simulation's flows: weather timings
  when the chart matches the run, plan timings otherwise, labelled as such. **The percentages are
  elapsed time of a step, not tonnage:** no quantity is modelled, so none is shown. Checked headless at
  eight clock positions across the three presets: the states match the result files, and the sailing
  token sits at the right fraction of its leg's track.

Verified headless in Chrome, in both themes. The fingerprint the page computes for each preset equals
the one C# wrote, so the stale-result check works across the two languages. Synthetic pointer events
placed a cell, flagged the result stale, moved the cell north through the drift inversion, and reloaded
the preset back to matching. No console errors.

---

## How to add a weather type

1. In `params/weather-rules.json` → `weather_types`, add the type with `conditions_by_intensity`
   (`light`, `moderate`, `severe`, or any names you like), using only the variables the field knows:
   `visibility_nm`, `wind_kt`, `rain_mm_h`, `lightning`, `cloud_top_m`, `thick_cloud`. Add
   `gust_factor_range` if it has wind, and give it a `basis` and a note.
2. If the new weather needs a variable the field does not have (snow depth, say), add it in three places
   that mirror each other: `PointState` and `WeatherField.At` in `Weather.cs`, a `case` in
   `WeatherRule.Test`, and `wxState` / `WX_VAR` in the page. Then add rules that use it.
3. Add the colour: `wx-<type>` in both themes of `style.js` `TOKENS`, its name in `WEATHER_TYPES`, and a
   fallback in `WX_FB` and `WX_TYPES` in the page.
4. Add a test in `WeatherTests.cs` that pins one rule's effect, and run `dotnet test`. The labelling test
   fails if a non-ASSUMPTION rule cites a source key that is not in `sources`.

## Tests

`WeatherTests` adds 8. Suite: **112 passed** (104 before; the WMS-procedures session added one to the 103
the brief quotes). `check_invariants.py --dsn`: 0 violated.

1. A cell that covers nothing changes nothing. The cell is a severe storm 150 km away, and every
   departure, arrival, step and climber is compared by exact equality.
2. Fog over a leg delays that leg only. The other leg, 30 km away, and every site are unchanged, and the
   slowdown is attributed to the fog cell.
3. Overlapping cells take the worst effect: two bands equal one, severe plus moderate equals severe, and
   rain plus wind over a yard gives 0.75, not 0.675.
4. A lightning hold delays the climber by exactly `end + 30 − slot` = 70 min, attributed to the
   lightning rule alone; the next day's climber does not move.
5. Rain on the farm: the crop misses its boat and rides the next one, the added delay equals the gap
   between the sailings, and the recovery lag is visible as a held period after the rain.
6. The same seed replays identically, a different seed changes only the gust factor, and the factor is
   inside the declared range.
7. A cell that comes and goes: the same seed gives the same spells and another seed different ones.
   Spells start on, stay inside the window and their ranges, and alternate with real lulls. A lull is
   clear air (rain 0 at the point), the cell is back on the next spell, and adding bursts changes the
   fingerprint.
8. Every rule carries a basis, and every cited source exists.

## Limits, in the order they matter

1. **The plan is invented.** It covers the timetable spacing, the charter departure times, the flows and
   their durations, the shifts and the climber cadence. The weather model is as good as its rules; the
   **delays** are as good as this plan.
2. **No vessel rotation.** Each sailing is computed independently, so a late departure does not push the
   same leg's next one. `net.vessel` is empty, and no vessel is assigned to any leg.
3. **A cell is uniform inside its edge.** It has no gradient from core to edge; overlapping a strong core
   with a weak bank is how to draw one.
4. **Lightning anywhere in a storm cell, mining as one surface activity.** The first overstates a storm's
   reach; the second overstates the hold on underground work.
5. **The page's preview and the simulation can differ** on a gust-limited rule until a run matches, by
   design and on screen.


## Recharge flights read the flows, not the weather

The black-helicopter layer (`params/network-ops.json` `helicopter`) counts HIGH-ENERGY periods in
whichever flows the page is showing (the weather run, or the baseline when the cells no longer match).
So weather that bunches work together can add a period and pull a flight earlier. In pacific-front
the weather side has 6 periods and 2 flights (D0 16:20, D1 14:20); the baseline has 4 periods and 1
flight (D1 10:15). The threshold is derived, the cadence is ASSUMPTION, and the flights never feed
back into the schedule.
