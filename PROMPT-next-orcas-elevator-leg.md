# Paste this into a fresh session

Everything needed is on disk. Copy the block between the lines. This one is part essay, part build. The
essay comes first and the build has to follow from it. If the essay does not hold up, say so and build
less.

---

**OWNER DECISION, 2026-12-23. This overrides anything below that disagrees.** The N0RD compound is
**not** an elevator leg, and the elevator's base and legs do **not** move. The compound is a
**second warehouse on Orcas Island**, and it already exists as site **ORC-02** ("N0RD compound").
Its files are `params/site-n0rd.json` and `out/ORC-02/`. It receives and holds, with no steps and
no ship: one small allocation of produced resource (20 L of OIL-BLEND from GUE-01), released only
after the works has finished three dozen GUE-PRODUCT (`chain.release`). Where this brief says "second
tether leg", "paired-station visual" or "anchor", read it as the compound being the second
*station* of the Bell-test analogy. FID-01 and ORC-02 are the two warehouses whose ledgers agree
without messaging. Do not draw or relocate any tether for it. Open question 2 below is answered: the
compound is neither an anchor nor a second elevator. Do not add another `loc.site` row for it.

Read `C:\Users\Collen\archipelogistics\HANDOFF.md` first: the headings, then the sections dated 2026-12-23
from *ONE WAREHOUSE NOW WORKS* onward. Then read `docs/phase1-findings.md`, `docs/site-chain.md`,
`docs/weather.md`, `docs/provenance-and-cost.md`, `params/network-ops.json` (the `climber`, `timetable` and
`flows` blocks), `params/site-orc.json` and the `sites` array in `out/network/geography.json`. Where they
disagree, the findings page wins. **Do not print lines 1–55 of `tools/geography.py` and do not import it.**
A privacy hook blocks it. The coordinates you need are in `geography.json`.

**The task, in the owner's words:** *"write a prompt realizing the delft 2015 electrons linked 1.3 km
apart, while it processes orcas island n0rd compound on the 2d plane for the project the leg of the space
elevator, use the electron logic to transpose a logical thesis around the 1910 nitrogen experiment but
apply it to logistics instead of population."*

It breaks into three pieces of work:

1. **A thesis** (`docs/nitrogen-ceiling.md`). Haber's nitrogen fixation is usually credited with breaking
   the ceiling that soil nitrogen put on food, and so on **population**. Make the same argument for
   **logistics**: name the fixed-nitrogen ceiling of this island network, measured from this project's
   own outputs, and say what breaking it would look like. The **logical frame** comes from the Delft 2015
   Bell test.
2. **The N0RD compound on Orcas Island**, built as a site and drawn on the 2D plane as the **second leg of
   the space elevator**, paired with the Fidalgo base.
3. **A falsifiable test** of the one claim the Bell analogy can honestly carry: correlation without
   communication.

## 0. First, the open question the owner must answer

**What exactly is "the N0RD compound"?** Read it as **the owner's own name** for a new compound on Orcas
Island, proposed as a simulation site. Do **not** go looking for a real place by that name, and do not
attach real-world facts to one. Its coordinates, its role and everything it does are `ASSUMPTION` until
the owner says otherwise. Ask this question at the top of your final report even if you build everything
else. The other open questions are at the end.

## 1. The two sources, verified 2026-12-23. Re-check before quoting.

**Delft 2015.** B. Hensen et al., *"Loophole-free Bell inequality violation using electron spins
separated by 1.3 kilometres"*, Nature 526, 682–686 (2015), doi:10.1038/nature15759; arXiv:1508.05949.
- NV-centre electron spins in diamond, in two labs (A and B) on the TU Delft campus, **1,280 m apart**.
  A third station, C, heralds entanglement by detecting photons from both. It is **not** at the midpoint:
  in Fig. 1 it is 818 m from A and 493 m from B. This is the event-ready (entanglement-swapping) scheme.
- At each station a fast random number generator picks the measurement basis, and the spin is read out
  in a single shot. Locality is closed because setting choice and readout at A are space-like separated
  from those at B. Detection (fair-sampling) is closed because every heralded event is read out and
  counted. The two loopholes are closed **in the same run**, and that is the paper's claim.
- **245 trials**, CHSH **S = 2.42 ± 0.20** (local realism bounds S ≤ 2), **p = 0.039** under a null
  hypothesis that allows memory in the devices. A secondary review prints 2.24; the primary value is 2.42.
- **Not yet verified:** the exact timing budget for space-like separation (light time over 1,280 m is
  about 4.27 µs; check the paper's own figure for setting-to-readout duration in Fig. 2/Methods via
  `https://ar5iv.arxiv.org/html/1508.05949`). Quote it only after you have read it there.

**"The 1910 nitrogen experiment."** Haber and Le Rossignol showed BASF (Bosch, Mittasch, Kranz) a working
ammonia synthesis at Karlsruhe on **2 July 1909**. Haber's German patent DE 235421 has a filing date of
13 October 1908. The co-filed **US 971,501 was granted 27 September 1910**, which is the most defensible
"1910" anchor. Bosch's scale-up followed, with reactors that burst until he lined them against hydrogen
attack. The first plant opened at **Oppau, September 1913** (BASF chronology). Say in the thesis which
date you mean by "1910" and why.

**The population thesis you are transposing.** Erisman, Sutton, Galloway, Klimont & Winiwarter, *"How a
century of ammonia synthesis changed the world"*, Nature Geoscience 1, 636–639 (2008),
doi:10.1038/ngeo325. Haber–Bosch nitrogen is estimated to support **48% of the world's population in
2008** (44% in 2000; about 27% averaged over the century; Smil put it near 40% in the 1990s). The paper
itself says the number is hard to pin down. Quote it **only** as the thesis being transposed, never as a
logistics figure.

Every other number you write needs one of three labels: **cited** (with the source), **derived** (with
the command or arithmetic), or **ASSUMPTION**.

## 2. The thesis: what to argue, and where its limits are

**The physics has to be honest, and the doc must say so in its own section.** Entanglement carries no
signal (no-signalling). Nothing in a Bell test moves information or goods faster than light, or at all.
The Delft outcomes are random at each end. The correlation shows up only when the two records are brought
together over a classical channel afterwards. So the analogy is **structural, not physical, and not
metric**:

| Bell test | This network |
|---|---|
| two separated stations A, B | FID-01 (elevator base) and the N0RD compound (second leg) |
| heralding station C, between them | a midpoint station that certifies the pair: the event that makes a "trial" count |
| independent random setting choice at each end | each site's own procedure chain, chosen locally (`params/site-*.json` `chain`) |
| correlated outcomes with no communication | two ledgers that reconcile **without exchanging messages**, because both descend from one declared source (`prov.source`, `prov.lineage`) |
| closing the classical channel only after the fact | the reconciliation is checked **after** both runs, never used during them |
| locality loophole | a hidden shared channel: a shared clock, a shared seed or a shared table read during the run makes the agreement trivial |
| detection / fair-sampling loophole | dropping lots that won't verify (unreadable, short, held) and then claiming that the rest agree |
| memory loophole (allowed in Delft's p-value) | a site that adapts to earlier trials, e.g. a WMS rule that reads the previous shipment |

**Distance.** Compute it; do not take this brief's figures on trust. The FID-01 site coordinate in
`geography.json` is **48.511, −122.640**. (48.4943, −122.683 is Flounder Bay / Skyline marina, where the
Burrows charter lands, not the site.) ORC-01 is 48.5975, −122.9444. Haversine with R = 6,371.0088 km,
derived 2026-12-23:

- FID-01 → ORC-01: **24.38 km**, about **19× the Delft 1.28 km**; light time about 81 µs.
- FID-01 → an Eastsound-area point (48.6967, −122.9061, `ASSUMPTION`, illustrative): 28.45 km, about 22×.
- The geometric midpoint FID-01/ORC-01 is about (48.554, −122.792), between Decatur and Blakely, and is
  likely to be water. Check it against the island rings. A real heralding station would sit on land, as
  Delft's C sat off-centre: LOP-01, NFI-BLK and NFI-DEC are the candidates. Say which one and why.

State plainly: **the distance has no role in the argument.** A logistics network's "space-like
separation" is not about light cones. It is the condition that neither site's run reads anything the
other site wrote during that run.

**The transposed claim.** Fixed nitrogen was the binding input that soil could not replenish fast enough,
and Haber–Bosch made it from air. Find this network's equivalent **in the measured outputs, not by
intuition.** Candidates, with where the evidence already is:

- **One-a-day charters.** In the weather runs, the day-0 item loses **+24 h** (Pacific front,
  thunderstorm; later re-runs +18 h) through a missed **1-a-day charter** or a farm shift boundary, never
  through the climber. Fog delays 21–22 of 192 sailings and costs **+0 min** to orbit. Sources:
  `HANDOFF.md` (weather section), `out/weather/*-report.md`. Re-run `-- weather` before quoting.
- **Lift dispatch inside the warehouse.** FID-01's worst lift car ran at **1.240** of capacity, unstable
  in 24 of 24 seeds, until a **rule**, not hardware, took it to **0.795** (least-queue, which degenerates
  to round-robin). Sources: `docs/phase1-findings.md`, HANDOFF *ONE WAREHOUSE NOW WORKS*. This is the
  closest thing the project has to a Haber moment: the ceiling moved because of a process, not a bigger
  field.
- **Climber cadence.** 4 departures a day (02:00, 08:00, 14:00, 20:00), 60 min cutoff, **ASSUMPTION** in
  `params/network-ops.json`. A held climber recovers in hours. Test whether it ever binds.
- **Orcas itself.** ORC-01 screens Waldron run-of-mine ore at 1,500 kg a shift (partial draw from 1,800),
  12% fines, ships 1,320. All **ASSUMPTION**, `params/site-orc.json`.
- **Verification throughput.** How many lots per hour can pass PROV-01/LEDG-01-style checks? It is
  unmeasured. If you argue it is the ceiling, measure it first.

Pick the ceiling the numbers support and show the measurement. Then say what "fixing it" means: an
additional departure, a rule, a second elevator leg. The second leg has to **earn its place** against the
charter cadence; if it doesn't, the doc says so. **No population numbers dressed up as logistics.** The
48% is about people fed. Nothing in this network is denominated in people.

## 3. The build, in this repo

**(a) `docs/nitrogen-ceiling.md`.** The claim, the two sources, the mapping table above, the measured
ceiling with its commands, the loophole table filled in for this project, a section titled *Where the
analogy stops*, and the falsifiable prediction from (c).

**(b) The N0RD compound as a site.**
- A migration `db/NNN_orcas_n0rd_compound.sql` using the **next free number**. The folder currently ends
  at `db/017_site_chain_items.sql`. Check that `018` is still free first. It inserts a `loc.site` row (an
  ID such as `ORC-N0RD`; ask whether the owner prefers another), with any `ref.item` rows the chain
  needs and any `net.leg`. Every coordinate and leg has `basis` = `ASSUMPTION - proposed by the owner,
  simulation only`. It must be idempotent, as 012–017 are.
- `params/site-n0rd.json`, built from `site-orc.json` with its own `chain` block (format in
  `docs/site-chain.md`). Its logic must be **its own**: it is an elevator anchor, so it should stage and
  certify cargo for the climber, not screen ore. Every quantity and duration is labelled.
- Run `tools/generate_site.py` + `tools/load_site.py` for it, then `-- timeline --site <id>`.
- **On the 2D plane** (`viz-macro/index.html`): the `Elevator` checkbox draws the tether today as a
  parabola from FID-01. Add the N0RD compound as the **second leg**, with its own tether foot and the two
  legs drawn as a **paired-station** visual: A, B, the heralding station C, and the faint classical
  channel line that is used only after the run. Use the tokens in `viz-macro/style.js`
  (`--arch-elevator`). It must still read when tilted and rotated, and the labels must still collision-cull.
  A tooltip on the pair links to the doc's *Where the analogy stops*.

**(c) The falsifiable test.** Write it in the sim's style. Either an xUnit test in
`sim/Archipelago.Tests` or a new `@id` oracle in `db/tests/invariants.sql`, ideally both:
- *Positive:* run the FID-01 and N0RD chains in **separate transactions on separate connections**,
  sharing nothing but a declared `prov.source` row and seed material committed before either starts.
  After both roll back, the exported ledgers reconcile exactly: lineage roots match, quantities conserve.
- *Locality control:* show that the test **fails**, or becomes vacuous, if a run reads the other's rows
  mid-run. The test has to be able to tell.
- *Detection control:* drop the lots that fail verification at one site and assert that the claim is
  **rejected**, not silently passed. Every heralded lot is counted, as in Delft.
- State in the test's doc comment what it does **not** show: it is a determinism and provenance property
  of this code, not entanglement.

**(d) Verify, in this order, and report the numbers:**

```
py -3.14 tools\check_invariants.py --dsn %ARCHIPELAGO_DSN%     # 0 violated (block count rises if you add one)
cd sim\Archipelago.Tests && dotnet test                         # 112+ passed; give the new count
dotnet run --project sim\Archipelago.Sim -- timeline --site <N0RD id>   # reconciles, nothing persisted
dotnet run --project sim\Archipelago.Sim -- weather             # only if legs changed; quote the deltas
```

Then render the page headless (Chrome/Edge over CDP, as earlier sessions did) at
`http://127.0.0.1:8732/viz-macro/index.html` with the Elevator layer on, flat and tilted, in both themes,
with no script errors. Add a dated note to `HANDOFF.md`.

## Rules carried from the project

- **Rollback always.** Every sim run is one transaction, rolled back, and re-counted on a fresh
  connection. There is no `--commit` flag and you must not add one. Migrations are the only writes.
- Weather is scenario input, never ledger data. Don't fabricate sailings; `net.sailing` stays empty.
- Use the existing format and engine. A site differs by its parameters, not by special-casing in C#.

## What not to do

- **No faster-than-light claims**, and no wording that implies entanglement moves cargo, data or
  decisions. No "quantum logistics" language.
- **No population figures presented as logistics figures**, and no people-fed numbers for Orcas.
- No invented facts about a real place called N0RD, and no real-world claims about Orcas land use.
- No committed sim runs, `out/` captures labelled as measured when they came from an `ASSUMPTION`, or
  numbers carried over from this brief without re-running them.
- Don't move ORC-01 and don't change its chain. The compound is a new site next to it.
- Don't touch the uncommitted video files.

## Open questions to put to the owner in your report

1. **What exactly is the N0RD compound?** Purpose, rough location on Orcas, and whether "N0RD" with a
   zero is deliberate (it affects the site ID).
2. Is the second leg a second ground anchor of **one** tether, or a **second elevator**? It changes the
   climber cadence, and whether the cadence doubles.
3. Which station heralds the pair (LOP-01, Blakely, Decatur, or a new one)?
4. By "1910", do you mean the 1909 demonstration, the 1910 US patent, or the BASF scale-up?
5. Should the thesis argue the ceiling the data finds, even if it is the charters rather than the
   elevator?

## Environment (desktop, verified 2026-12-23)

PostgreSQL 16 service `postgresql-x64-16` on `127.0.0.1:5433` (DSN in user env `ARCHIPELAGO_DSN`), .NET
SDK 10, Python 3.14 (`py -3.14`; the bare `python` is a different interpreter; `py -3.11` has Pillow for
`tools/route_legs.py`), Blender 5.3.1, git, no Node. Serve with `python -m http.server 8732`. If tests fail
with "ARCHIPELAGO_DSN is not set", the shell predates the user variables: restart the editor.
