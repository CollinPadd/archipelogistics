# The modeling swarm — 2026-12-23

Four agents working the model in parallel, with the integration points held centrally so they cannot
collide. Written down because the structure matters more than any one agent's output, and because a
session limit can cut any of them off mid-flight.

## The reframe that makes breadth possible: fixed input

The owner's instruction was to **assume the resource input is a fixed amount for now**. That is not a
convenience, it removes the project's single largest measurement obstacle.

Until now arrivals were a Poisson stream at a rate. Against an oversubscribed lift, a stream has no
steady state: the queue grows for as long as you run, so every mean wait is a function of the simulated
horizon rather than a property of the site. The sweep labelled **742 of 1,035 cells unstable** for exactly
this reason, and almost nothing in the unstable region could honestly be quoted.

**A finite batch cannot produce an unbounded queue.** The question changes from *"what is the
steady-state wait"*, which often has no answer here, to *"given N pallets, what is the makespan, what was
the critical path, and what was each resource's utilisation over that span"* — which always has one.

The cost is that makespan answers a different question from throughput, and the two must not be confused.
A site can have an excellent makespan on a small batch and still be incapable of sustaining a rate. Both
models should exist; neither replaces the other.

## Why these four, and why they do not collide

The pieces were chosen to be genuinely independent, because a swarm whose members block each other is
slower than one worker. Each owns a disjoint file set and none may edit `Program.cs`, `HANDOFF.md` or
`README.md` — the parent session owns the integration points and wires every subcommand itself.

| Agent | Question | Owns |
|---|---|---|
| **Batch** | What is the makespan for a fixed input, and is it linear in batch size or is there a knee? | `Arrivals.cs`, `Batch.cs`, `BatchRun.cs` |
| **Lift rule** | Of five task-assignment rules, which fixes the lift imbalance, and could a real WMS implement it? | `Queues.cs`, `TravelTime.cs`, `TravelRun.cs`, `Sweep.cs` |
| **Layout** | Sweeping door, lane and car placement exhaustively, what is the best layout, and is the as-built clustering an artefact? | `tools/*.py`, `docs/layout-options.md` |
| **Network** | Stand up Phase 2 as data, and **derive** the terminal traffic split rather than assuming it | `db/009_*.sql`, `Network.cs`, `docs/network.md` |

The lift-rule and layout agents work the same finding from two sides and that is deliberate. Layout is
routing arithmetic and yields offered load; the rule agent runs real queueing and yields waits. **They
interact**: 38% of lift-crossing traffic is an exact length tie, and a tie is resolved by the rule, not
by the layout. Neither agent can answer the question alone, and both were told so.

## The standing rules every agent carries

These are the project's, not the swarm's, and they are what keeps breadth from becoming slop:

- **Run it. Report no number you did not produce.** Every agent must execute against the live database
  and show real output.
- **Mark every unsourced value `ASSUMPTION`.** Anything that cannot be sourced keeps `is_verified = false`.
- **Roll back.** Operational tables must be at zero rows afterwards.
- **True metres only.** Nothing that produces a quotable number may read the presentation coordinates.
- **No functions, no triggers.** Operations live in C# so shearline's seam stays inside the process.
- **Warning-clean on `net10.0`.** Do not change the target framework.

## The risk this structure accepts

Breadth-first mass-produces model components, and this model's distinguishing quality is scrupulous
honesty about what is verified. **Mass-producing components risks mass-producing assumptions.** The
counter is the rule list above, and specifically that each agent must produce something falsifiable
rather than something plausible. A component that cannot be wrong has not been built, it has been
asserted.

The second risk is simpler: a session limit cut two agents off mid-flight earlier today. One had landed
complete and passing work; the other left a 695-line draft that was never wired in. **Check what landed
before trusting a report, and check what landed before assuming nothing did.**
