# Siting — evaluating candidate parcels on Fidalgo

Built 2026-12-23. `db/006_siting.sql`, `sim/Archipelago.Sim/Siting.cs`, `SitingRun.cs`.

```
dotnet run --project sim/Archipelago.Sim -- siting            # rolls back
dotnet run --project sim/Archipelago.Sim -- siting --commit
```

---

## What this measures, and what it refuses to

**Drayage, and only drayage.** Siting cannot move throughput, and that is provable rather than merely
likely. The generator reads exactly one file, that file contained no coordinate of any kind until today,
and the slot master, aisle graph, path edges, lift capacities and dock-door count are all functions of it.
**The code that produces the throughput number cannot see where the building is.** Moving the site changes
zero rows in the slot master and the path graph. The empirical test of regenerating at two coordinates and
diffing is not merely unrun, it is impossible, because there is no coordinate to vary. That makes the
structural argument the stronger one: the dependency does not exist rather than being measured as small.

The marine legs are invariant for a plainer reason. A vessel departs from a terminal, not from a
warehouse. So the only thing siting buys is truck distance between the warehouse and the terminals.

## The incumbent now has a position, and that was a decision

Until today no site had coordinates. The whole defended binding-constraint finding was produced without
one, which is itself the measurement of how little position mattered to that question.

A position was needed anyway, because a siting score is a **delta** and a delta needs a baseline. It was
chosen deliberately mid-corridor between downtown Anacortes and the Ship Harbor terminal, rather than at
either extreme, because an incumbent planted at one end would make every candidate look good or bad by
construction. It is marked `ASSUMPTION`, carries `position_is_verified: false`, and is approximate to
about 100 metres from general geographic knowledge. **It is not surveyed and must be replaced with a real
parcel before any siting result is quoted outside the project.**

## CORRECTED 2026-12-23 — one terminal coordinate was 973 m wrong

The Guemes county landing had been seeded at an approximate coordinate that sat **973 m east of the real
dock**, almost all of it longitude. `db/011` replaced it with OpenStreetMap node 243582118, and both
Anacortes terminals are now `is_verified = true` against OSM node ids. **They are the first verified
spatial data in this project.**

That moved the numbers below. The corrected run:

| parcel | truck-km/pallet | index | was |
|---|---|---|---|
| FID-01 baseline | 0.9667 | 1.0000 | — |
| Terminal-adjacent | 0.9460 | **0.9786** | 0.9989 |
| Anacortes industrial | 1.1180 | **1.1566** | 1.0052 |
| Mid-island | 2.0748 | 2.1463 | 1.7731 |
| March Point | 2.9249 | 3.0258 | 2.3664 |
| Deception Pass end | 4.8572 | 5.0247 | 4.1857 |

**The "top three within 0.6%" claim is withdrawn.** It was an artefact of where I placed the illustrative
"Anacortes industrial" parcel, which I keyed to the *wrong* Guemes coordinate. With the real dock, that
parcel sits past the end of the corridor rather than on it, and scores 15.7% worse than the incumbent.

**The ridge itself survives, because it is a theorem rather than a measurement.** For two destinations the
sum of distances is constant along the segment joining them, so every parcel genuinely on the
terminal-to-terminal corridor still scores identically. What changed is that the corridor is shorter — the
terminals are 4.2 km apart, not the 5.1 km the bad coordinate implied — and one of my sample parcels was
never on it.

A test now samples that corridor by **reading both terminal coordinates from the database** rather than
carrying them as literals. The previous version hardcoded them, went stale the moment `db/011` landed, and
failed reporting the ridge finding as broken when what had actually broken was its own fixture. That is
the third time this project has been bitten by a typed number that should have been a read one.

## The result at the previously declared terminal coordinate

At the declared 50/50 split between the two terminals. The indices are what matter and they are
independent of the split's scale; the absolute kilometres are not, so they move if the split is changed.

| parcel | truck-km/pallet | delta | index |
|---|---|---|---|
| FID-01 baseline | 1.1582 | — | 1.0000 |
| Terminal-adjacent | 1.1570 | −0.0012 | **0.9989** |
| Anacortes industrial | 1.1643 | +0.0061 | 1.0052 |
| Mid-island | 2.0537 | +0.8954 | 1.7731 |
| March Point | 2.7409 | +1.5826 | 2.3664 |
| Deception Pass end | 4.8480 | +3.6898 | 4.1857 |

The spread across the island is large, 3.7 truck-km per pallet between best and worst, so siting clearly
matters at island scale. **But the top three are within 0.6% of each other, and that is the finding.**

**Drayage does not discriminate along the Anacortes corridor, and the reason is geometric.** Drayage is
measured to two terminals about five kilometres apart on opposite sides of town. For two destinations, the
sum of distances is minimised not at a point but along the **entire segment between them**. Every parcel on
that corridor scores effectively the same. Siting on drayage grounds alone therefore cannot choose between
them, and the five kilometres of Anacortes between the two terminals is a **ridge of equally good sites,
not a peak.**

Two consequences worth keeping:

- **This weakens the "terminal-adjacent siting is a discontinuity" expectation.** Parking next to the state
  ferry terminal does not eliminate a leg, because you still have to reach the county ferry landing five
  kilometres away. It eliminates one leg and lengthens the other, and the two almost cancel. A
  discontinuity would only appear if the network collapsed to a single terminal.
- **It is good news operationally.** Along that corridor you are free to choose on price, zoning,
  availability and buildable envelope without paying anything in drayage. The constraint you would expect
  to drive the decision turns out not to bind on it, which is the same shape as every other finding this
  project has produced.

## The split between terminals decides the answer, and it sits on its own tipping point

The result above was computed with the two terminals weighted **equally**. Nothing declared that. It was
an assumption buried in a summation, and it turned out to be doing more work than the geography.

`dotnet run --project Archipelago.Sim -- siting --sweep-share` varies the share of pallet movements
routed through the state ferry terminal from 0 to 1 and reports which parcel wins at each point.

| state-ferry share | winning parcel | winner's index vs incumbent |
|---|---|---|
| 0.00 | Anacortes industrial, by the county landing | **0.24** |
| 0.25 | Anacortes industrial | 0.65 |
| 0.45 | Anacortes industrial | 0.94 |
| **0.50 (declared)** | **flips here** | **0.9989** |
| 0.75 | Terminal-adjacent | 0.51 |
| 1.00 | Terminal-adjacent, by Ship Harbor | **0.07** |

**The answer flips between 0.45 and 0.50, and the declared value is 0.50.** The assumption nobody wrote
down sits directly on its own tipping point, which is the least informative place a parameter can be. It
is the same shape as the declared forklift count sitting exactly on the fleet-versus-lift crossover.

**The consequence is larger than the flip.** Under the declared equal split, the best parcel beats the
incumbent by 0.1% and siting is worth nothing. Under any lopsided split it beats the incumbent by 75% to
93%. So **the entire value of this product is controlled by one unmeasured number**, and that number is
currently pinned at the exact value that makes the product look useless.

Which side is realistic is not knowable from anything on disk. The README has material consolidating at
Fidalgo from the ferry-served islands, which arrive through the state ferry terminal, then crossing to
Guemes for manufacture and **returning to Fidalgo for distribution**, which is the county crossing twice.
That reading pushes the share below 0.5 and puts the answer at the **downtown** end of town, opposite to
where intuition puts a distribution centre. It is not encoded, because nobody has counted.

**So the highest-value measurement in this whole area is not a distance. It is a count of pallet movements
by terminal.** Everything else here is arithmetic over an assumption.

`PLAN-03` guards the shares summing to 1.0, and it has to be procedure-enforced because it is a statement
across rows and a check constraint can only see the row it is attached to. A share set that does not sum
to 1 silently rescales every score, so two runs stop being comparable with nothing looking wrong.

## The one-way rule, and the check that enforces it

A table of hypothetical sites beside the real one is exactly the shape of a second source of truth. The
rule: **`plan.*` may reference operational tables, and nothing operational may reference `plan.*`.** A
speculative parcel must never be reachable by a foreign key from an inventory record.

`PLAN-01` enforces it as a **catalog check rather than a data check**, deliberately. No constraint inside a
schema can forbid a foreign key that does not exist yet, so this can only be procedure-enforced. Verified
by positive control: adding exactly the convenience foreign key it exists to forbid, from the on-hand table
to a candidate parcel, makes it return that constraint by name as the witness, and the rollback restores
the schema. `PLAN-02` requires every score to name a baseline that exists, because the incumbent's
coordinate is itself an assumption and a score quoted without its baseline is uninterpretable.

Every candidate lands at `feasibility_status = 'unassessed'`, which is the schema default and the point of
the default. **Feasibility must filter candidates before logistics orders them**, or the output is a
confident ranking of parcels nobody can buy.

## No money, and this is a hard rule

`plan.candidate_score` has no monetary column and the scorer computes none. The cost model is not started
and the only cost rollup in the project is 100% unverified. Converting truck-kilometres into currency needs
one number nobody has sourced. Distance is reported; money belongs in `cost.*` where unverified-share
reporting already exists.

## What is not verified

- **Terminal coordinates are unverified**, approximate to roughly 100 metres, from general knowledge rather
  than from the state ferry system or the county. They are flagged `is_verified = false` and the runner
  prints that on every run.
- **Road circuity of 1.35 is an `ASSUMPTION`** and is the largest single source of error here. Fidalgo has
  water on three sides and one bridge, so the true factor varies sharply by parcel and one constant cannot
  capture it. True road distance needs a routing graph, which is the round trip rather than the wearable.
- **The five parcels are illustrative points, not surveyed sites or listings.** March Point is the island's
  existing heavy-industrial area and therefore the only one with any prior claim to being buildable, and it
  is refinery land.
- **Great-circle distance is haversine, not the spherical law of cosines**, for numerical reasons: the law
  of cosines is already about 1% wrong at one metre separation. Haversine's intermediate term can exceed
  one and return a NaN for near-antipodal inputs; it is clamped, and that clamp is sound only because every
  input here is on or near one island. **If this is ever reused for the orbital tier the clamp must become
  a precondition**, because a clamp hides the problem where a precondition makes it a type error.
