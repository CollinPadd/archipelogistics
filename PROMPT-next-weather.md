# Paste this into a fresh session

Everything needed is on disk. Copy the block between the lines. Do this AFTER
`PROMPT-next-wms-procedures.md`, or say which one comes first.

---

Read `C:\Users\Collen\archipelogistics\docs\site-drilldown.md`, `HANDOFF.md`, `docs/phase1-findings.md`
and `docs/simulation-core.md` first. Where they disagree, the findings page wins. Paths in older docs that
say `C:\Users\colli\OneDrive\Desktop\archipelago` were the laptop; here the repo is
`C:\Users\Collen\archipelogistics`.

**The task: add a weather layer to the network page (`viz-macro/index.html`).** It should sit alongside the
existing side panels (the resource/elevator panel) and work like them. The user places circular weather
cells on the map, each with a type, centre, radius, intensity, drift and duration. Each cell slows or stops
the scheduled work it covers, and the page shows the knock-on delay, all the way up to elevator (orbital)
departures.

## What the user can do

- Pick a weather type and drag a circle onto the chart: drag to move it, drag its edge to change the
  radius. Set intensity (light / moderate / severe), a drift vector and a start/end time. Cells can
  overlap. A cell can grow or shrink over its lifetime ("dynamic radius").
- Press play: cells drift and evolve on the existing time scrub, and anything inside a cell (a leg, a
  site, a source, the elevator base) is highlighted with what's slowing it.
- A **schedule impact panel** compares the plan with and without the weather: delayed sailings, held
  operations, hours lost per site, the critical-path delay to the next elevator climber departure, and
  which cell caused each delay.
- Presets so it demos well: "morning fog in Rosario Strait", "Pacific front, wind and rain", "summer
  thunderstorm over Fidalgo".

## Make it realistic: effects by weather type

Keep every threshold in one parameters file (for example `params/weather-rules.json`), each with its
source or an explicit `"basis": "ASSUMPTION"`, the way the project already labels assumptions. Look up and
cite real sources; the numbers below are starting points to check, not facts:

- **Fog / low visibility.** Ferries slow down and sound signals in restricted visibility; state ferries
  can cancel or hold sailings; small charter boats are delayed or held. Model it as a speed multiplier
  under a visibility threshold and a hold below a lower one. The effect is mainly on ferries and charters.
- **Wind and sea state.** Small-craft advisory range (roughly 20–33 kt) cancels or delays charter boats
  first, and larger ferries only at gale strength. Drilling: derrick and crane work stops above a
  sustained-wind limit, and gusts matter more than averages. Wind also slows dock and yard work at the
  warehouse (trailer and forklift moves outdoors).
- **Rain.** Farming: harvest and field work stop on wet ground and resume some hours after the rain ends,
  so model a recovery lag, not an instant restart. Heavy rain slows drayage and outdoor yard moves. It
  has little effect on mining underground or in a pit, beyond haul-road slowdowns in heavy rain.
- **Thunderstorm / lightning.** Outdoor work stops while lightning is within a set distance (work-safety
  rules commonly use about 10 km / 30 minutes), including drilling, docks and the elevator base.
- **Elevator (orbital) departures.** Treat the climber's trip through the lower atmosphere like a launch:
  hold for lightning near the tether base, high winds and wind shear on the lower tether, icing, and
  thick cloud. Base these on real launch weather commit criteria (for example NASA/USSF lightning and
  wind rules), adapted, and note where you adapted them. Show the cargo waiting at the base, and what a
  hold does to the departure slot schedule.

Effects combine: a farmed crate delayed by rain misses its ferry, waits for the next sailing, and that can
push it past an elevator departure. That cascade is what the page has to make visible.

## How to build it

- Weather is **scenario input, not ledger data.** Don't write weather into `inv.*`/`net.*` ledger tables and
  don't fabricate sailings. Keep scenarios in JSON (or a separate scenario table, if a migration is
  justified) and apply them in the C# schedule/travel model as speed multipliers and holds per edge, leg,
  site and time window. Results must be deterministic for a given scenario and seed, and replayable.
- Add a sim command (for example `dotnet run --project sim\Archipelago.Sim -- weather --scenario
  <file>`) that writes a baseline and a weather-impacted schedule the page can load, plus a short report.
  The page can preview effects live, but the numbers shown in the impact panel come from the sim.
- Use the style tokens in `viz-macro/style.js`. Draw circles as translucent fills with a dashed edge, one
  colour per weather type, readable on the dark theme.
- Tests: a cell that covers nothing changes nothing; fog over a leg delays only that leg; overlapping
  cells take the worst effect, not the sum, unless a rule says otherwise; a lightning hold delays the
  climber departure by the expected amount. Keep the existing 103 tests passing and
  `tools\check_invariants.py --dsn %ARCHIPELAGO_DSN%` at 0 violated.
- Write it up in `docs/weather.md` (rules, sources, assumptions, how to add a weather type) and add a dated
  note to `HANDOFF.md`.

## Environment (desktop, verified 2026-12-23)

PostgreSQL 16 service on `127.0.0.1:5433` (DSN in user env `ARCHIPELAGO_DSN`), .NET SDK 10, Python 3.14,
Blender 5.3.1, git. No Node. Serve with `python -m http.server 8732`, then
`http://127.0.0.1:8732/viz-macro/index.html`.
