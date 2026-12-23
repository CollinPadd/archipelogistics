# Showcase options — how to present archipelago, and to whom

Written 2026-12-23. Analysis and design only; nothing in here has been built. Every engine claim was
checked against the installed Godot 4.8 or Blender 5.3.1 build or against official documentation, every
data claim against the live PostgreSQL on `127.0.0.1:5433` or the files in `out/FID-01/`. What I checked
and how is in the appendix.

The brief for this document was the owner's own description of what he wants:

> "different techniques to showcase this product, in my mind i see like a 'on the rails' powerpointesque
> where ideally pressing spacebar will take the pov through the whole process step by step with
> explaination"

That is a good instinct and most of this document is spent designing it properly. But it has three
problems that have to be met head-on rather than engineered around, and they are the first three sections.

A second candidate arrived while this was being written — a 15-second Blender teaser trailer — and it is
treated as a first-class option in §4.9.

---

## 1. Name the audience first, because it changes every other decision

There are three plausible audiences for this project and they do not want the same artifact. Pretending
one deliverable can serve all three is the most common way a showcase ends up serving none of them.

**The 90-second skimmer.** A hiring manager or a technical interviewer with a tab open. They will form a
judgement before the first camera move finishes. What they need is one sentence of what this is, one
image that is unmistakably not a tutorial project, and one claim sharp enough to be worth asking about.
They will not press spacebar twelve times. If the artifact requires them to, they are gone at beat three.

**The engineer who reads deeply.** Twenty minutes, possibly after the skim hooked them. They want the
reasoning: why invariants are data, why `scope` is the load-bearing field, why an exemption added to make
a test pass is a bug, and how a published headline number got corrected by executing it. This person is
the one who would actually enjoy a twelve-beat tour, and is also the one most likely to notice if a
caption quotes a figure the database no longer supports.

**The owner, using it as an instrument.** `docs/visualization.md` already makes this argument and it is
the strongest one in the file: a `CONS-01` violation renders as *a boat carrying nothing while the origin
dock is short*. A transition-scoped failure that no snapshot query can structurally see becomes something
the eye catches immediately. That is not presentation, it is instrumentation, and it has a different
success criterion — it has to be fast to launch, fast to re-run, and allowed to look ugly.

**Decision: design primarily for the 90-second skimmer, with a declared second layer for the deep
reader, and treat the instrument as a separate tool that happens to share a renderer.**

The reason is not that the skimmer matters most. It is that the skimmer is the only one of the three who
is *lost by default*. The deep reader will read `README.md` and `HANDOFF.md`, which are already excellent
and already carry the reasoning. The owner already has the tool. Nobody currently has a thirty-second
answer to "what is this and why should I care", and that is the gap.

The practical consequence runs through the rest of this document: **the top-layer artifact is not the
rail tour.** The rail tour is the second layer. A 90-second skim and a 20-minute deep read cannot be the
same deliverable, and the attempt to make them so produces a tour that is too slow for one and too
shallow for the other.

---

## 2. The most impressive things here are not visual, and a flythrough of racks shows none of them

This is the central design problem, so it gets the most space.

Here is what is genuinely rare in this project, as an inventory. Invariants written as declarative data
with executable oracles rather than assertions scattered through code. Transition-scoped invariants that
*no* snapshot query can check, with the reasoning for why written down — two receipts of 40 are
indistinguishable from one receipt of 80. An interruption seam placed in the code before the harness that
will use it exists, deliberately, so that the seam sits where the interesting failure is rather than
where the code was easiest to cut. A recursive provenance walk that still names Cypress and Blakely as
origin islands after both components have been consumed to zero. A congestion hypothesis the project
published about itself and then falsified with measurement — aisle wait of 0.004 s per trip against a
lift wait of 169.73 s. A distributional bottleneck nobody designed in, where six of eight dock doors
attach to one cross node and the nearer lift from there is always the same one. And an arithmetic error
in the project's own headline number, found by executing the arithmetic rather than re-reading it, and
left on the page with the correction beside it.

Now ask what a camera flying through racks shows of that list. The honest answer is: **one item.**

The door clustering is visible. It is a *fan of eight lines converging on one node*, and it is already
faintly present in the lower-left of `docs/img/first-frame-2026-12-22.png`, the only frame this project
has ever captured — nobody put it there, it is just what the graph looks like. I re-derived the
attachment independently from `out/FID-01/aisle_graph.json` and it is exactly as `HANDOFF.md` says:
`DOCK-01 → F1-XS-A1`, `DOCK-02 → F1-XS-A2`, and `DOCK-03` through `DOCK-08` all to `F1-XS-A3`.

Everything else on that list is a claim about *reasoning*, and reasoning is carried by text, by
before-and-after, and by contradiction. A warehouse flythrough carries geometry.

### The three mechanisms that do carry reasoning

Rather than accept that and bolt captions onto a flythrough, there are three techniques that genuinely
move non-visual arguments, and a showcase should be built out of them.

**Show the wrong answer first.** The single most persuasive thing this project has is the 1.41× → 2.1×
correction. It is persuasive precisely because it is an admission. A beat that puts the old arithmetic on
screen — *67% of positions are above the ground floor, therefore 0.667 lift moves per pallet* — holds it
for two seconds, then strikes it through and replaces it with *a floor-3 pallet is two traversals, not
one; the mean is 1.000* is worth more than any camera move in the project. It takes about forty words and
no geometry at all. Everyone claims rigour. Almost nobody shows a corrected number.

The same shape works three more times. Aisle congestion was a published prediction that was then
falsified by the project's own measurement. The dock-door clustering may be an artefact of
`round(y / module_width) + 1` rather than a fact about a building, and the project says so instead of
quoting the finding. The provenance view is correct about *which* origins contributed and demonstrably
wrong about *how much* across a unit boundary, and the doc says "do not quote `qty_contributed` across a
kit" rather than quietly shipping the number. **Each of these is a reversal, and a reversal is the only
narrative device that proves a process was actually running.**

**Render the witness.** `docs/visualization.md` already contains the best idea anyone has had about this
renderer and it has not been built: when shearline kills the simulation between the ledger write and the
on-hand update, the resulting corruption should be *watchable*. A pallet whose slot is empty while the
ledger says it is there. A boat on the water carrying nothing while the origin dock is short. This is the
one technique that makes the rarest item on the inventory — transition-scoped invariants — into a visual
event rather than a paragraph. It is also the most expensive thing in this document and it is blocked on
shearline. But it should be named as the destination, because it is the thing that would make the
renderer worth having built.

**Make the honesty rule itself a visible beat.** The project draws at presentation scale: floor
separation exaggerated, aisles widened. `params/site-01.json` carries a watermark for exactly this
reason. Turn it into a camera move. Hold on the building at presentation scale with the caption naming
the exaggeration, then tween every slab to its true-scale position while the building visibly *deflates*
and the caption names both numbers. The true-scale variant already exists on disk —
`out/FID-01-truescale/` — and has never been rendered. Thirty seconds of work for the generator, and it
demonstrates a discipline that most simulation projects do not have, in a form that needs no explanation.

### The resulting rule for the showcase

**Geometry establishes, text argues, and the reversal is the payload.** A beat that is only a camera move
is a beat that is not doing work. Every beat should either establish a thing the next beat will
contradict, or deliver the contradiction.

---

## 3. The continuous POV journey is on the deferred list, and here is what is actually possible

`docs/visualization.md` §5 puts "any attempt at a continuous dolly through the scene swap" on the
deliberately-deferred list and says to art-direct the handoff instead. The owner's "POV through the whole
process" runs straight at that. So: what can a spacebar-advanced tour actually do across a tier boundary?

**First, a correction of scope that makes this much less bad than it sounds.** The deferred item bites at
exactly one place, the terrestrial→orbital handoff, and that tier does not exist and is not on the Phase
1 or Phase 2 roadmap. For everything that exists today the precision problem is simply absent. I measured
the float32 quantisation directly in Godot 4.8 by stepping a `Vector3` component until it changed: at
50 km separation — the full island network — the smallest distinguishable step brackets at about 3.2 mm,
which matches `visualization.md`'s 3.0 mm closely enough to confirm the table. The whole Phase 1 site,
per `out/FID-01/manifest.json`, is 43.7 × 15.7 × 13.4 m of true extent. **A tour of the six-operation
flow crosses no tier boundary whatsoever.** It is one continuous dolly in one coordinate space and always
could be.

(One footnote on the table in `visualization.md`: its figures are `value / 2^24`, which is the average
relative precision. The true worst-case step is the next power of two up, so GEO measures ~3.3 m against
the doc's 2.13 m and the counterweight ~6.6 m against 5.96 m. The doc's conclusion is unaffected and its
terrestrial numbers are right; the orbital ones are mildly optimistic.)

**Second, the boundary that will actually arrive first is perceptual, not numerical.** Site to network is
64 m to 50 km. Float32 is fine. What breaks is that a site is one or two pixels at network zoom, which is
why `params/site-01.json` already declares `tier_scale.network_site_x: 12.0` and
`network_vessel_x: 25.0` while deliberately *not* compressing distances. That is the right call, but it
means a continuous dolly from site to network passes through a zone where sites and boats visibly inflate
relative to the world. That also has to be art-directed, and nobody has written it down yet. It is a
cross-fade between two scale factors over a defined altitude band, and it is the same problem as the unit
change in a milder form.

**Third, for the real cut — metres to kilometres — here are the options and what each costs.**

A *hard cut* is free and reads as a slide change. It abandons the "one continuous world" claim, which is
most of the appeal of the original vision.

A *match cut on a shared visual element* is the classic film answer and it is the best one here. Frame
the consolidated payload container at the same screen position and apparent size on both sides of the
cut. The eye stitches the two shots together and reads them as continuous because the subject did not
move. Crucially it is also *honest* in this project's terms: the shared element is a shared **record**,
not a shared coordinate. The same payload identity exists in both scenes; only the unit changed.

A *deliberate transition beat* holds for a second and a half with the caption reading, roughly, *unit
change: metre → kilometre. 7.9 orders of magnitude will not fit in one float.* For the deep-reader
audience this is strictly better than hiding the seam, because it converts a limitation into a
demonstration of knowing where the limitation is. For the skimmer it is one second of nothing, which is
why it belongs in the second layer only.

*Re-basing the origin per tier* — a floating origin — is real engineering and is the general-purpose
answer, but `visualization.md` already chose the unit change over it and gave the right reason: a unit
change keeps a stock engine build and keeps each scene inside the precision range it is good at. Do not
reopen that.

A *fake continuous zoom behind a wipe* — two cameras on separate `cull_mask` layers, each rendering into
its own `SubViewport`, cross-faded by a `ColorRect` shader while both scenes are resident and their
apparent angular sizes are matched — is technically available in Godot 4.8 and is a trap. Everything it
needs exists (`SubViewport`, `ShaderMaterial`, `Camera3D.cull_mask` and `set_cull_mask_value` all
confirmed present). The cost is not the plumbing, it is the matching: you have to hold two scenes in
agreement on apparent size and orientation for the whole blend, and if they drift by a few percent the
result looks *worse* than a cut because the viewer sees a slip they cannot name. Estimate 8–16 hours to
get it convincing, for a transition that occurs once in a tier that does not exist.

**Recommendation: match cut plus an explicit transition caption.** Roughly one to two hours once both
scenes exist, no addon, no second viewport, and for this audience the caption is a feature rather than an
apology. Reject the fake zoom outright and record that it was rejected, so a future session does not
rediscover it as a good idea at midnight.

---

## 4. Eight techniques compared

Effort figures are **estimates**, assume the owner working alone with a model's help, and should be read
as ±50%. They assume the existing `viz/` project as the starting point and do not include running Step E,
which several of them depend on.

### 4.1 In-engine spacebar rail tour (Godot)

What he asked for. Full design in §5.

*Carries:* geometry, scale, the door-clustering fan, the presentation→true-scale deflation, and any
argument you are willing to put on screen as text. With the sim wired up, motion that is genuinely
derived from the ledger rather than animated.

*Fails to convey:* everything the viewer cannot be made to read. Text on a moving 3D background is read
at maybe half the rate of text on a page, so the budget for argument per beat is small. It also conveys
nothing at all to someone who will not install Godot or download a 300 MB export, which is most skimmers.

*Effort:* 6–8 h for a four-beat skeleton with the caption pipeline. 16–28 h for a ten-to-twelve-beat tour
with data-bound captions, a transition system and mash resilience. Add 6–10 h if forklifts must actually
move, because that needs a committed run.

*Risk:* highest content-drift risk of anything in this list. See §6.

### 4.2 Pre-rendered narrated video, captured from Godot

*The important finding here is that this is nearly free if §4.1 exists.* Godot 4.8's `--write-movie` flag
is present in this build and writes an AVI or a PNG sequence, forcing `--fixed-fps` and taking
`--quit-after <frames>`. So the same tour scene, run headless with a timer driving the beat advance
instead of the spacebar, produces a deterministic capture. **One source, two outputs, and they cannot
drift from each other** — which is the usual failure of having both a live demo and a video.

*Carries:* everything the tour carries, plus voice, plus guaranteed pacing, plus it plays in a browser
and on a phone. For the skimmer this is strictly better than the live tour.

*Fails to convey:* interactivity, and the ability to stop and look. It also fossilises the numbers at
capture time, which is a real problem given the drift already on disk.

*Effort:* +3–5 h on top of §4.1 for script, voice and encode. Near zero if silent with on-screen
captions.

### 4.3 Interactive web page / artifact with stills and live data

A single scrolling page: the claim, four to six captioned stills, the reversal pairs, and the tables.
Embedded numbers generated from a run export rather than typed.

*Carries:* the reasoning, better than anything else in this list, because it is text and text is what
reasoning is made of. Links. Skimmable in 90 seconds and readable in 20 minutes *by the same artifact*,
because the reader controls the rate — which is the one case where the two audiences genuinely can share
a deliverable.

*Fails to convey:* motion, scale, and the sense that this thing actually runs. A still of 1,728 slabs is
less convincing than four seconds of orbit.

*Effort:* 6–10 h, most of it writing and figure selection, not code.

### 4.4 Classic slide deck

*Carries:* the argument, in the form everyone already knows how to consume, and it survives being
emailed.

*Fails to convey:* that any of it is real. A deck about a simulation is indistinguishable from a deck
about a simulation someone intends to write. This project's whole credibility rests on things having
been executed, and a deck is the format that most thoroughly erases that distinction.

*Effort:* 3–5 h. Lowest effort, lowest ceiling.

### 4.5 Live queryable dashboard over PostgreSQL

*This is currently blocked and the blocker is worth stating precisely.* I counted rows: `inv.stored_item`
0, `inv.movement` 0, `wrk.work_q` 0, `rcv.receipt` 0, `prov.source` 0, `prov.lineage` 0,
`cost.accessorial` 0, `net.in_transit` 0. The simulation rolls back by default, deliberately and
correctly — "a smoke run that leaves rows behind is repeatable exactly once." So a dashboard over the
real database today shows an empty warehouse. The database holds the authoritative *master* data (1,802
slots, 138 path nodes, 142 path edges, all verified live) and no operational history at all.

*Carries:* if a run were committed — the strongest possible proof that the thing is real, plus the
provenance walk, which is genuinely impressive as a query result and needs no graphics.

*Fails to convey:* scale, geometry, anything spatial. And it is the only option that requires the viewer
to have the database running, which rules out every remote audience.

*Effort:* 10–16 h, plus the prerequisite decision to commit a named run.

### 4.6 Terminal-driven walkthrough

A `dotnet run --project Archipelago.Sim -- tour` that executes the six operations one at a time, pausing
for a keypress, printing what it is about to do, doing it, and printing the ledger rows and invariant
results it just produced.

*This is the most underrated option in the list and it is already about 80% built.* The smoke run does
most of it. It is the only technique where the thing on screen is unarguably the real system doing the
real work, because there is no renderer in between to doubt.

*Carries:* the seam, idempotency (run it twice, watch nothing happen the second time), LEDG-01
reconciling, the provenance walk after components are consumed to zero. These are the rare items, and
this is the cheapest way to show them.

*Fails to convey:* anything spatial, and it is invisible to anyone who will not run a terminal. It also
looks like the project of someone who cannot do graphics, which is unfair but is how it will read to a
non-engineer.

*Effort:* 3–6 h.

### 4.7 The annotated findings page with stills — "the README as the showcase"

Not a technique the brief listed, and it is the one I would build first. One page: what the simulation
found that nobody designed in, with three to five captioned stills from the current scene, every number
carrying its source, and the reversals laid out as before/after pairs.

*Carries:* the entire reasoning inventory from §2, at the rate the reader chooses.

*Fails to convey:* motion and liveness, same as §4.3.

*Effort:* 2–4 h — **but it has a hard prerequisite**: `docs/phase1-findings.md` does not exist. Step E
has not been run. Part 4 of the definition of done is unmet. Everything this page would say has to come
from somewhere, and right now the only somewheres are `HANDOFF.md` prose and run artefacts that are one
site revision out of date (§6).

### 4.8 The invariant-violation replay — "render the witness"

Named separately because it is the destination rather than an option for this month. Shearline arms
`Seam.Hook`, the process dies between the ledger write and the on-hand update, and the renderer shows the
resulting state: a ledger that says +40 beside a slot holding zero. Then the oracle runs and highlights
the witness row.

*Carries:* the single rarest thing in the project, as a visual event.

*Fails to convey:* nothing relevant. It is the right answer and it is simply not available yet.

*Effort:* 12–20 h, blocked on shearline integration.

### 4.9 A 15-second Blender teaser trailer

Proposed by the owner. Evaluated here as a first-class candidate.

**This does not reopen the Blender-versus-Godot decision and nothing below should be read as reopening
it.** That decision is settled twice over in writing: `README.md` records that Blender's Python API
cannot host a .NET harness and Godot can, which is why the simulation lives where it lives, and
`HANDOFF.md` records the owner reconsidering on 2026-12-22 after the first frame and reaffirming Godot.
Both documents say the same thing about Blender — "available for offline stills, not on the critical
path." **A pre-rendered trailer is exactly and only that use.** Godot remains the renderer and the
simulation host. If anything in a future session reads this section as licence to move the renderer,
that reading is wrong.

#### The architecture rule binds here harder than anywhere else

Geometry comes from the slot master or it does not exist. In the one artifact the most people will see,
hand-modelling a warehouse because it would look nicer would break the project's first rule in its most
visible place, and there would be no way for a viewer to tell. So the trailer has to import.

I probed the import path in the installed Blender 5.3.1 and it is trivially cheap. Reading
`out/FID-01/slots.csv` with Python's `csv` module takes **4 ms** for all 1,728 rows. Building those as a
1,728-vertex mesh takes **1 ms**. Writing `floor` and `pick_face` as integer point attributes takes under
a millisecond. Instancing a pallet slab on every vertex — either by `instance_type = 'VERTS'` with the
slab parented to the cloud, or by a Geometry Nodes *Instance on Points* modifier, both confirmed
available — renders 1,728 instances without any object duplication.

So the pipeline is:

```
params/site-01.json
  → tools/generate_site.py            (already exists)
      → out/FID-01/slots.csv, aisle_graph.json, manifest.json
          → tools/build_trailer.py    (new, run as: blender --background --python tools/build_trailer.py -- --site FID-01)
              → out/FID-01/trailer/trailer.blend   (DERIVED ARTIFACT, gitignored)
                  → frames → mp4
```

Four rules make that honest and keep it in sync:

1. **The `.blend` is a build output, never a source.** It is regenerated from the script on every render
   and is gitignored, exactly like `out/`. The moment someone hand-edits a `.blend` and saves it, the rule
   is broken invisibly and nobody can tell by looking. Commit `build_trailer.py`; never commit the scene.
2. **Lighting, camera rig, materials and titles live in the script**, or in a separate
   `trailer_lookdev.blend` that is *appended* and contains no geometry derived from the slot master.
   That keeps the generated and the art-directed strictly separable.
3. **The script reads `manifest.json` and burns `param_sha256_12` into the frame** — currently
   `e67fca4615db` — and refuses to render if the hash does not match the `slots.csv` it just read. Same
   rule proposed for the Godot tour in §6. This is what makes "it stays in sync" enforceable rather than
   aspirational.
4. **It reads `px/py/pz` like the Godot renderer does, and burns the generated watermark.** Blender is
   Z-up and the generator emits Z-up, so the mapping is direct `(px, py, pz)` — note this differs from
   `SiteRenderer.gd`, which swaps to `(px, pz, py)` because Godot is Y-up. Easy to get wrong once and
   never notice.

Sync when parameters change is then: re-run the generator, re-run the trailer script. The 2-floor
reduction that happened today would propagate automatically, which is exactly the property the first rule
exists to produce.

#### The graphics gap is much smaller than it sounds on this machine, and that is the decisive finding

I rendered the actual scene to measure it rather than guess. Blender 5.3.1, 1,728 instanced slabs, a
ground plane, a sun and a camera, 1920×1080, background mode:

| Engine | Settings | Measured |
|---|---|---|
| EEVEE | default | **13.5 s** for the first frame, including one-time shader compile |
| Cycles | CPU, 32 samples, denoised | **28.5 s per frame** |

Cycles is CPU-only here. The machine is a Ryzen 7 5800U with integrated AMD Radeon graphics and no
discrete GPU; Blender's CUDA and HIP backends both failed to initialise at startup. So the path-traced
look — the thing that would actually make a trailer visibly better than the live renderer — costs
**roughly 2.9 hours of wall clock for 15 seconds at 24 fps and 32 samples on an almost empty scene**, and
a trailer-quality pass with more samples, depth of field and volumetrics is realistically four to eight
times that, so **12 to 25 hours of rendering**. That is a laptop running hot overnight, twice.

EEVEE is the realistic choice at this hardware, 15–30 minutes for the whole sequence once shaders are
compiled. **But EEVEE is a rasteriser with screen-space effects, and so is Godot's Forward+.** They are
the same class of renderer. The honest delta between a well-lit EEVEE render and a well-lit Godot
Forward+ render of identical geometry is small — better defaults, nicer soft shadows, easier DOF,
and no real-time budget. It is not the leap the phrase "slightly better graphics" implies.

**That reframes the whole proposal.** The large visual improvement available for this project is not in
Blender; it is in the four to six hours of lighting, material and post work that `viz/` has never had.
`SiteRenderer.gd` builds an untextured `StandardMaterial3D` with `roughness = 0.85` and no further art
direction at all, and the scene has one directional light. Godot 4.8 has SSAO, SSIL, screen-space
reflections, volumetric fog, glow and depth of field sitting unused in the `Environment` resource. **The
same effort spent on the live renderer improves the artifact people actually run, and then
`--write-movie` gives the trailer for free from the same scene.**

#### Is "the trailer looks better than the product" a real risk here? Yes, for this audience specifically

A view, since one was asked for.

The convention that a trailer is understood to be a trailer holds where the audience is a consumer and
the product is entertainment. Nobody feels cheated that a game's cinematic was pre-rendered, because the
cinematic is understood as *marketing about* the game rather than *evidence of* the game.

That convention does not transfer to a technical portfolio. Here the artifact is not marketing, it is
**evidence**, and the viewer's whole task is to work out what was actually built. A render that is
prettier than the running thing is a claim about the running thing, and the moment the engineer opens the
Godot build and sees flat-shaded slabs they will reinterpret the trailer retroactively — not as
over-promising, but as *the most polished thing in the project being the one part that is not the
project*. For an audience of one technical interviewer, that is a worse outcome than having no trailer.

And it is worse for this project than for most, because this project's entire differentiating posture is
scrupulous honesty about what is verified. It publishes its own corrected arithmetic. It marks fourteen
parameters `ASSUMPTION`. It declines to quote a finding that rests on an undeclared modelling choice. It
carries a watermark whose only job is to stop someone measuring a picture. A trailer that is prettier
than the product is the single artifact most likely to undercut that posture, and it would undercut it
with the exact audience that posture was built for.

**Three things make the risk manageable if he wants to do it anyway**, and they are cheap:

- **Label it in the frame.** A single closing line — *offline render, Blender. The live renderer runs in
  Godot; same slot master, same data.* Six words of honesty completely defuses the bait-and-switch read,
  and for this audience it converts the trailer from a liability into another instance of the project's
  own house style.
- **Keep the geometry identical.** Because the trailer imports the slot master, its geometry is *exactly*
  the live geometry. The delta is lighting and materials only. That is an entirely defensible gap and it
  is the one a technical viewer will forgive instantly.
- **Narrow the gap from the other side first.** Spend the look-dev hours on `viz/` before spending them
  on Blender, so there is less distance to explain.

#### Cost

All estimates, ±50%, and the render figures are extrapolated from the two timings I actually measured.

| Item | Hours |
|---|---|
| `tools/build_trailer.py` — import, instancing, attribute-driven materials, hash guard | 3–5 |
| Look development: lighting, materials, world, post | 4–8 (unbounded in practice) |
| Camera animation for 8–9 shots | 3–5 |
| Titles and typography | 1–2 |
| Edit, sound, encode | 2–3 |
| **Work total** | **13–23** |
| Render wall clock, EEVEE, 360 frames at 1080p24 | 0.3–1 h |
| Render wall clock, Cycles CPU at trailer quality | 12–25 h |

Compare with §4.2: a capture from the Godot tour is +3–5 h and essentially no render time. The trailer
costs roughly three to five times as much as the video it would sit beside, and the beside-ness is the
problem — a project with both a trailer and a tour has to maintain two shot lists.

#### Where it sits in the plan: not the one-evening deliverable

**A teaser teases a thing, and the thing does not exist yet.** `docs/phase1-findings.md` is not written,
Step E has not been run, part 4 of the definition of done is at zero, and the tour the trailer would be
teasing has not been built. A 15-second trailer for an unfinished project is a trailer for nothing, and
the gap between the trailer's production value and the project's completeness is precisely the gap that
reads badly.

It belongs at **Phase 3** in §8 — after the findings page exists and after the tour exists, when there is
something for the last frame to point at. At that point it is a genuinely good idea, because by then
there is a real artifact behind it and the trailer's job is to get people to open it.

#### If he does it: the shot list

Fifteen seconds, nine shots, average 1.7 s. Timings are cut points. The 2-floor site as of today —
**1,728 pallet positions on two floors, 138 path nodes, 142 edges** — and no shot may show three floors.

**What the trailer claims is the thing to get right.** A trailer showing only racks claims the project is
about racks, and it is not; it is about a measurement discipline that happens to have a warehouse
attached. So three of the nine shots carry no geometry at all, and that is deliberate.

| # | Time | Shot | What it claims |
|---|---|---|---|
| 1 | 0.0–1.4 | Black. One line of type: *1,728 pallet positions. None of them were modelled.* | The architecture rule, in nine words, before anything pretty happens |
| 2 | 1.4–3.0 | Macro on a single slab, shallow DOF, slow push in. Tiny overlay: `1-A1-001-1AL` — the real first row of `slots.csv` | Every object on screen has a primary key |
| 3 | 3.0–4.6 | Fast pull-back along aisle A1, slabs streaming past, resolving into the full two-floor bay face | Scale, and that there are two decks, not one |
| 4 | 4.6–6.2 | Hard cut to overhead. The eight dock apron edges draw on in sequence; six of them land on the same node. One word: *six of eight.* | The project found something nobody designed in — the only genuinely visual finding it has |
| 5 | 6.2–7.6 | Edge-on at the two floors, the two VRC shafts isolated, one car running hot and the other cold | The bottleneck is distributional, not aggregate |
| 6 | 7.6–9.4 | Black. `0.667` on screen, struck through, replaced by `1.000`. Subtitle: *we published the wrong number, then executed the arithmetic.* | The reversal. This is the shot that makes the trailer not about racks |
| 7 | 9.4–11.4 | Back to the building. It deflates in one continuous move from presentation scale to true scale, watermark legible throughout | It knows the difference between a drawing and a measurement |
| 8 | 11.4–13.2 | Wide slow orbit, both floors, the 142-edge aisle graph glowing through the racks so the site reads as a graph rather than a building | The 3D model is a renderer over a data model, shown rather than stated |
| 9 | 13.2–15.0 | Black. *archipelago — a multi-site WMS simulation with a 3D renderer.* / *PostgreSQL · C# · Godot 4.* / *Offline render, Blender. The live renderer runs in Godot — same slot master, same data.* | Attribution, stack, and the honesty label |

Shots 1, 6 and 9 are type on black and cost nothing to render. Shot 6 is the most important shot in the
trailer and it has no 3D in it at all, which is the argument of §2 compressed into 1.8 seconds.

### Summary

| Technique | Effort (est.) | Skimmer | Deep reader | Owner-as-tool | Carries reasoning | Blocked by |
|---|---|---|---|---|---|---|
| 4.1 Rail tour (Godot) | 16–28 h | poor | good | good | partly | content source (§6) |
| 4.2 Video captured from the tour | +3–5 h | **best** | fair | no | partly | 4.1 |
| 4.3 Web page / artifact | 6–10 h | good | **best** | no | **yes** | findings page |
| 4.4 Slide deck | 3–5 h | fair | poor | no | yes, unconvincingly | — |
| 4.5 Live dashboard | 10–16 h | poor | good | **best** | partly | empty tables |
| 4.6 Terminal walkthrough | 3–6 h | poor | **best** | good | **yes** | — |
| 4.7 Findings page + stills | 2–4 h | **best** | good | no | **yes** | Step E |
| 4.8 Render the witness | 12–20 h | good | **best** | **best** | **yes** | shearline |
| 4.9 Blender teaser trailer | 13–23 h + render | **best** | fair | no | partly (shots 1, 6, 9) | nothing to tease yet |

---

## 5. Full design for the spacebar rail tour

Since this is what he asked for, here it is in full, specified so that it could be built from this
section.

### 5.1 Scope

**The tour covers the Phase 1 flow at one site and ends there.** Inbound order through BOL, plus the kit
operation, plus the two findings beats. It crosses no tier boundary, needs no scene swap, and can be
built against the renderer that exists today. Phase 2 and the orbital tier get a placeholder final beat
that says what comes next and makes no promises.

This is not a reduction of the vision; it is the vision sized to what exists. The "whole process" the
owner wants to travel through *is* the six operations, and all six are in one 43.7 m building.

### 5.2 Beat sheet

Each beat lists what the camera does, what the caption says in substance, and where the numbers come
from. Captions are indicative wording, not final copy. Source tokens are explained in §6.

**Beat 0 — cold open, no key press required.** Camera at a three-quarter high angle on the whole site,
slow continuous orbit at about 4°/s, running before the viewer touches anything. Caption, lower third:
*FID-01 — 1,728 pallet positions, generated from slot master data. Nothing here is hand-modelled.*
Source: `manifest.json.slots`, confirmed against a live count of `loc.slot`. Second line, smaller:
*press SPACE*. Rationale: the skimmer gets a correct impression in four seconds without acting.
Everything after this is opt-in.

**Beat 1 — the data path.** Camera holds. The MultiMesh rebuilds visibly: slabs appear in slot-id order
over about 1.2 s, aisle 1 then 2 then 3, floor 1 then floor 2. Caption: *Every slab is a row. Change
`building.floors` in the parameters, regenerate, and the scene changes with it — there is no second copy
of the geometry to fall out of sync.* Source: parameter hash `e67fca4615db` displayed in the corner from
`manifest.json.param_sha256_12`.

**Beat 2 — the honesty beat.** Camera drops to a low side angle where the floor separation is most
obvious. Caption names the exaggeration: *drawn at presentation scale — floor separation 3×, aisles
2.2×.* Then on the same beat, over 1.5 s, every instance transform tweens to its true-scale position and
the building deflates. Caption updates: *true scale. 13.4 m, not 29.4 m.* Source: `manifest.json`
`extent_true_m.z` and `extent_presentation_z_m`, and `presentation_factors`. This is the beat that most
cheaply demonstrates a discipline the viewer did not expect, and the true-scale data already exists in
`out/FID-01-truescale/`.

**Beat 3 — the dock.** Camera descends to dock-apron height and dollies along the eight doors. The eight
apron edges light up. Caption: *eight dock doors, 18 pallets per door-hour — an ASSUMPTION, and the
single highest-value thing in this model to measure.* Source: `params/site-01.json`, marked as an
assumption in the caption because it is marked as one in the file.

**Beat 4 — the fan. This is the money beat.** Camera rises to directly overhead and the eight apron edges
resolve into what they are: `DOCK-01` to `F1-XS-A1`, `DOCK-02` to `F1-XS-A2`, and `DOCK-03` through
`DOCK-08` all converging on `F1-XS-A3`. Highlight the six. Caption, two lines: *six of eight doors attach
to one cross node. Nobody designed that — it falls out of `round(y / module_width) + 1`.* Then: *the
nearer lift from A3 is always VRC2. One lift saturates while the other idles.* Source: re-derived live
from `loc.path_edge`; I confirmed this attachment independently today. **Caveat beat required
immediately** — see Beat 5.

**Beat 5 — the caveat.** Camera holds on the same overhead. Caption: *and this may be an artefact of the
generator rather than a fact about a building. The dock face is 29.6 m; three aisle modules span 16.8 m.
Doors 4 to 8 have nowhere else to clamp. Unresolved, and the finding is not quoted as settled until it
is.* This beat is the one that will be cut for time and it must not be. It is the difference between
presenting a finding and presenting a methodology.

**Beat 6 — the correction.** Camera pulls back to a flat side-on elevation of the two floors. The caption
area becomes a small panel: the old arithmetic, struck through, then the new one. *Was: 67% of positions
above the ground floor → 0.667 lift moves per pallet. Is: a floor-3 pallet is two traversals, not one →
mean 1.000. Lift demand was understated by 1.5×, and every lift-versus-dock number derived from it was
too kind to the lifts.* Source: `README.md`, which carries the corrected derivation; the figure must be
re-derived from the current slot master at render time, not copied.

**Beat 7 — the trap.** Still side-on, now with only two floors visible. Caption: *at two floors those two
readings are both exactly 0.500. They coincide. The error that produced the wrong number is invisible
here and gives the right answer by accident — it returns the moment floor 3 does.* This is forty words
and it is the most sophisticated thing the tour says.

**Beat 8 — work in flight.** Camera follows one task: a forklift box interpolating from a dock slot to a
rack slot, up the VRC shaft, into its bay. Caption: *this is not an animation. It is a `wrk.work_q` row
interpolated by `elapsed_fraction`. The renderer is a pure function of ledger state and simulation time.*
Source: a committed run; **this beat is blocked until one exists** (§6). Until then it is replaced by a
static beat showing the view definition on screen, which is weaker but honest.

**Beat 9 — the seam.** Camera holds on the pallet mid-putaway and freezes. Caption: *the ledger row is
written, the on-hand update is not. `Seam.Here("putaway")` sits exactly here, and it was put here before
the harness that will use it existed — so it sits where the interesting failure is rather than where the
code was easiest to cut.* No motion. The freeze is the point.

**Beat 10 — what a snapshot cannot see.** Two identical receipts of 40 appear side by side, then one
receipt of 80 beside them. Caption: *these are indistinguishable to any query over the resulting state.
Conservation and idempotency are transition-scoped for that reason, and no constraint, trigger or nightly
report can check them.* This is the rarest idea in the project and it is conveyed by two numbers and a
sentence, which rather proves the point of §2.

**Beat 11 — provenance.** Camera on an empty slot. Caption: *both components were consumed to zero. The
recursive walk still names Cypress and Blakely as the origin islands, at depths 3 and 2.* Second line:
*and `qty_contributed` is wrong across a unit boundary, so this view is quoted for which, never how
much.* Source: `docs/provenance-and-cost.md`, to be re-run live before capture.

**Beat 12 — what is not here.** Camera returns to the Beat 0 framing and resumes the slow orbit. Caption
lists, plainly: *no cost model. Ferry parameters unsourced. Phase 2 not started. The payback figure is a
target to derive, not a number to assert.* Ending on the gap rather than a flourish is the correct ending
for this audience and costs nothing.

Twelve beats at an average of eight seconds of camera plus reading time is roughly 100–140 seconds
self-paced. That is the right length for the deep reader and three times too long for the skimmer, which
is why Beat 0 has to stand alone.

### 5.3 Godot mechanics, checked against the installed 4.8 build

**One camera, always.** I enumerated `Camera3D`'s own methods in 4.8 and there is no blend, no
interpolation, no transition API — only `make_current`, `clear_current`, `set_current`, `is_current`.
Switching between two `Camera3D` nodes is an instant cut, full stop. Every "camera blend" in this tour is
therefore a tween on a single camera's `position`, `rotation` and `fov`. The Phantom Camera addon exists
and is the community's Cinemachine equivalent, but it is a dependency this project does not need for
twelve scripted beats.

**Rails: `Path3D` + `Curve3D` + `PathFollow3D`, all present in 4.8.** Build the `Curve3D` in code from
beat anchor points that are *resolved from data* — `slot_id` and path-node id, looked up in the slot
master — never typed as world coordinates. `Curve3D.add_point`, `set_point_in`, `set_point_out`,
`set_bake_interval`, `get_baked_length` and `sample_baked` are all available, so a smooth rail through
four anchors is about fifteen lines.

Drive it by tweening `PathFollow3D.progress_ratio` from 0 to 1. Two gotchas. First, `progress_ratio`
returns 0.0 and prints errors unless the node is a child of a `Path3D` whose `Curve3D` has non-zero
length — so build the curve before adding the follower, not after. Second, **set `rotation_mode` to
`ROTATION_NONE` and aim the camera separately.** The default is `ROTATION_XYZ`, which will roll the
camera as the curve twists and produces the nauseating drift that makes amateur flythroughs look amateur.
Aim with a tweened look-target `Vector3` and call `look_at` each frame, or put a second `PathFollow3D` on
a "target rail" and look at that. The second approach is better because it lets the camera travel one
path while looking along another, which is how every good dolly shot works.

**Tweens, not `AnimationPlayer`, and the reason is architectural rather than technical.**
`AnimationPlayer` is present (it inherits `AnimationMixer` in 4.2+, which is why `advance` and
`get_animation_list` do not appear on its own method list) and would work fine. But an `Animation`
resource is hand-authored keyframes stored in a `.tscn` or `.tres`. That is a second copy of the
geometry, and the project's first rule exists to prevent exactly that. **Keyframes authored against slot
positions are hand-modelled geometry wearing an animation's clothes, and they will drift the first time a
parameter changes.** Code-built tweens over data-resolved anchors cannot. Say this out loud in the code
comments or a future session will "simplify" it into an `AnimationPlayer`.

The `Tween` API in 4.8 has everything needed: `tween_property`, `tween_method`, `tween_callback`,
`tween_interval`, `set_trans`, `set_ease`, `set_parallel`, `chain`, `kill`, `is_running`, `custom_step`,
and a `finished` signal. Use `TRANS_CUBIC` with `EASE_IN_OUT` for camera moves; linear camera motion is
the other tell of an amateur flythrough.

**One key driving a state machine.** No `InputMap` action is needed and the project deliberately declares
none — `project.godot` says so. Handle it in `_unhandled_key_input` (`set_process_unhandled_key_input`
confirmed present) and filter on `event.pressed and not event.is_echo() and event.keycode == KEY_SPACE`.
`InputEventKey.is_echo` is confirmed present and is what stops a held spacebar from stampeding through
the tour.

The state machine itself should be one integer and one function:

- `_beat: int`, and `_apply_beat_end(i)` which puts the scene into beat `i`'s *final* state idempotently
  — camera transform, visible instances, caption text, scale mode.
- `_play_beat(i)` which runs the transition into that state and ends by calling `_apply_beat_end(i)`.

The reason to split them is mash resilience, and the rule is the same one the renderer already follows:
**the tour is a pure function of its beat index.** No matter how the viewer got to beat 7 — slowly, by
mashing, by skipping — beat 7 looks identical.

**Mash resilience, three rules.** (1) Ignore echo events. (2) If a tween is running when space is
pressed, do *not* advance; instead `kill()` it and call `_apply_beat_end(_beat)` to snap to the end state.
The next press advances. This gives the universally-understood slideshow behaviour of "press to finish
the animation, press again to go on". (3) Guard the index: `_beat = clampi(_beat + 1, 0, n - 1)`, and
hold a single `Tween` reference so a second one can never run concurrently with the first. Hold it in a
variable and `kill()` before reassigning; `Tween.is_valid` and `bind_node` are available if a tween needs
to die with its node.

Add backwards navigation on left-arrow for about ten extra lines, because the first thing anyone does
after over-pressing is want to go back, and without it they restart the whole tour.

**Text.** A `CanvasLayer` with a `RichTextLabel` in a fixed lower third, never floating in 3D. BBCode
gives strike-through for Beat 6 for free, which is the cheapest way to render a correction.
`set_visible_ratio` is present and gives a typewriter reveal if tweened 0→1 — use it sparingly, because a
viewer who reads faster than the typewriter is a viewer being annoyed. Style via a `Theme` or
`LabelSettings` rather than per-label overrides so twelve captions stay consistent. Keep a persistent
corner block showing the run id and `param_sha256_12`; it costs four lines and it is what makes the
captions auditable.

**Time.** `Engine.time_scale` is settable, and `visualization.md` wants playback rate coupled to zoom
tier. **Do not use `Engine.time_scale` for that**: it scales tweens too, so the camera moves would speed
up along with the simulation. Keep a separate `_sim_rate` multiplier that only the ledger-interpolation
code reads. This keeps the "one simulation clock, one authoritative event ordering" rule intact while
leaving the camera alone.

**LOD and tiers, for later.** `GeometryInstance3D.visibility_range_begin` and
`visibility_range_fade_mode` are present, which gives distance-based swapping without writing an LOD
system. `Camera3D.cull_mask` / `set_cull_mask_value` let multiple tiers coexist in one scene on separate
layers. `MultiMesh.set_visible_instance_count` lets the Beat 1 build-up be a single tweened integer
rather than 1,728 node operations, and `set_instance_custom_data` with `use_custom_data` carries a
per-slab value into a shader for highlighting without rebuilding the buffer.

**Capture.** `--write-movie <file.avi|.png>` with `--fixed-fps` and `--quit-after <frames>` is confirmed
in this build's `--help`. Add an `--auto` flag to the tour that advances beats on a timer instead of the
spacebar, and the live tour and the video are the same artifact. Do this from the start; retrofitting it
means two divergent copies of the beat sheet.

---

## 6. How real data stays in the loop — and the drift that is already on disk

The project's first rule is that the data model is authoritative and the 3D model is a renderer over it.
A scripted tour is the single most likely thing in this project to violate that rule, because a tour's
natural implementation is a list of hand-typed captions containing hand-typed numbers, which is
hand-authored content by another name.

**This is not a hypothetical. There are three measured instances of exactly this drift on disk right
now.**

*One.* `docs/img/first-frame-2026-12-22.png` — the only frame this project has ever captured — has its
own HUD burned into it reading "FID-01 — 2592 slots, 207 path edges". The site was reduced to two floors
on 2026-12-23. The live database holds 1,728 rack positions, 138 path nodes and 142 path edges. The
showcase image is one site revision out of date and says so in its own caption.

*Two.* Every run artefact in `out/FID-01/` is three-floor data sitting beside a two-floor slot master. I
checked `travel-run-8h.csv` directly: 774 trips with 759 lift edges, which is the three-floor run;
`HANDOFF.md` records the two-floor equivalent as 377. The four sweep CSVs are timestamped before the
regenerate. Anyone building a tour this week from the files in that directory would narrate a building
that no longer exists.

*Three, and this is the sharpest one.* The presentation watermark is itself stale.
`params/site-01.json` §`presentation.honesty.watermark_text` says *"floor separation 3x (2.5x overall
height)"* and `viz/README.md` repeats it as "53.4 m presented against 21.4 m true". At two floors
`manifest.json` reports `extent_true_m.z` 13.4 and `extent_presentation_z_m` 29.4, which is **2.19×, not
2.5×**. The one string in the project whose entire job is honesty about scale has drifted, because it was
typed rather than generated. `SiteRenderer.gd` does not even read it — it hardcodes its own
`"PRESENTATION SCALE — not to scale"` at line 58 and never opens `manifest.json`.

That third one is the whole argument of this section in miniature, and it suggests the first fix:
**generate the watermark from `manifest.json.presentation_factors` and the measured extents.** Half an
hour, and the honesty claim becomes unfalsifiable-by-drift instead of merely well-intentioned.

### The mechanism

**Captions are generated, not typed.** A tour is `out/FID-01/tour/<run_id>/tour.json`, emitted by a tool
— a `tour` verb on `Archipelago.Sim` or a sibling of `generate_site.py`. Each beat carries camera anchors
expressed as **slot ids and path-node ids, never world coordinates**, and caption strings with
placeholders. The generator fills the placeholders by querying. GDScript resolves ids to positions
through the same slot master it already reads. The same `tour.json` should drive the Blender trailer
(§4.9) if that gets built, so there is one shot list rather than two.

**Every number in a caption carries a source token**, and a caption containing an un-tokenised numeral
fails to render. Four tokens: `[param]` from `params/site-01.json`, `[db]` from a live query,
`[run:<id>]` from a committed run, `[derived]` with the derivation one keystroke away. A number with no
token is a number someone typed, and a number someone typed is the bug this whole section exists to
prevent.

**The tour pins what it was built against.** `tour.json` carries `param_sha256_12`, the slot-master row
count and the run id, and the scene refuses to play — or plays with a loud banner — if the live manifest
disagrees. `manifest.json` already carries `param_sha256_12: e67fca4615db`; nothing currently reads it.
Making the tour the first consumer of that hash is a small change that converts an existing good habit
into an enforced one.

**The renderer should move from CSV to the database for the operational feed.** `viz/README.md` already
anticipates this: "Once PostgreSQL holds `loc.slot`, the CSV becomes a load artifact rather than the
source of truth, and this should read the view instead." PostgreSQL now does hold it. The pragmatic split
is: keep CSV for the static master, because it is 100 KB and loads instantly and GDScript parses it in
twenty lines; read `inv.v_on_hand` and `wrk.v_in_flight` from the database for anything dynamic, because
those are the things that change while you watch. A GDScript Postgres client is a real cost
(`HTTPRequest` and `Thread` are available, but there is no bundled driver), so the cheap intermediate is
for `Archipelago.Sim` to export a run as a frame-indexed CSV or JSON that the tour reads — which is
exactly what `travel-run-8h.csv` already is.

**One thing that will bite whoever wires that up.** `wrk.v_in_flight` computes `elapsed_fraction` from
`now()` — wall clock. That is correct for a live debugging view and wrong for a deterministic tour, where
the same beat must look the same every time. A replayable tour needs the fraction computed against a
*simulation* clock the tour controls. Either add a parameterised function or compute the fraction in the
renderer from `started_utc`, `duration_s` and the tour's own clock. This is a small change and it is the
kind of thing that gets discovered at 1 a.m. the night before a demo.

**Beat 8 is the one that needs a committed run.** Everything operational rolls back today, by design. The
tour needs a named, committed, reproducible run — seed, parameter hash, horizon and all — that can be
reloaded and re-rendered identically. That is a decision for the owner (§10), not a thing to do quietly.

---

## 7. The physical / presentation split, and why a showcase is where it breaks

`slots.csv` carries `x/y/z` in true metres and `px/py/pz` exaggerated for drawing. The rule in
`HANDOFF.md` is unambiguous: if a travel-time or throughput number ever reads `px/py/pz`, every
conclusion drawn from it is fiction while still looking rigorous. `SiteRenderer.gd` draws `px/py/pz` and
says so in its header comment, which is correct.

**A showcase is precisely where that line gets crossed by accident, and there are three specific ways it
will happen.**

*A caption measuring the picture.* "The building is 29 metres tall" is true of the drawing and false of
the building. Any caption containing a length, a height or a distance must be sourced from
`params/site-01.json`, `loc.path_edge.length_m` or `manifest.json.extent_true_m` — never computed from a
scene position. The simplest enforcement is a hard rule in the tour generator: **the tour process is
forbidden from reading `px/py/pz` at all except when positioning geometry**, and caption generation runs
in a separate function that is not passed the presentation columns.

*A derived number computed in GDScript.* Someone will, with the best intentions, add a beat that computes
a travel distance by subtracting two `Vector3`s. In presentation space, with aisles at 2.2× and floor
separation at 3×, that number is wrong in a direction nobody can intuit. Rule: **the renderer computes no
quantity that appears in text.** If a distance is needed, query `loc.path_edge.length_m`.

*A still used as evidence.* A screenshot in a portfolio, measured by a reader with a ruler, becomes a
claim about aspect ratio and proportion. This is what the watermark is for, and as established in §6 the
watermark is currently stale and hardcoded. Generate it, and burn it into every captured frame rather
than only into the live HUD — `--write-movie` captures whatever the `CanvasLayer` shows, so a generated
watermark propagates to the video for free. The same applies to a Blender trailer, which is more exposed
here than anything else because a beautifully lit render is the artifact a viewer is most likely to treat
as photographic evidence of a real building.

**And the positive version of the rule:** Beat 2 makes the split into content. Deflating the building
from 29.4 m to 13.4 m on screen, with both numbers named, is a thirty-second demonstration that this
project knows the difference between a drawing and a measurement. Most simulation showcases do not, and
the ones that do not are indistinguishable from the ones that do until someone checks. Showing it is
cheap and the credibility is disproportionate.

---

## 8. Phased plan

**Phase 0 — one evening, 3–4 hours. The honest caption pipeline and four beats.**

Not the full tour. The four beats that matter most and the plumbing that keeps them honest:

1. Re-render the current two-floor scene and replace `docs/img/first-frame-2026-12-22.png` with something
   that is not a revision out of date. Keep the old one, renamed, because it is a historical record.
2. Generate the watermark from `manifest.json` instead of hardcoding it in `SiteRenderer.gd`. Half an
   hour, and it is the fix that makes everything downstream auditable.
3. Four beats: 0 (cold open orbit), 2 (presentation → true scale deflation), 4 (the dock fan), 5 (the
   caveat). Captions read from `manifest.json` and a live row count, with the parameter hash in the
   corner. No `tour.json` generator yet — but the caption strings are assembled from values read at
   startup, not typed, because that habit is the entire point of doing this first.
4. The `--auto` flag and one `--write-movie` capture, so a 40-second silent video exists.

That is a real deliverable: a video a skimmer will watch, an interactive scene a deep reader can open,
and the honest-caption discipline established before there is enough content for it to be expensive to
retrofit.

**Phase 1 — a weekend, 10–14 hours.** Run Step E and write `docs/phase1-findings.md` first, because the
tour's content has to come from somewhere authoritative. Then beats 1, 3, 6, 7, 10 and 12 — the reasoning
beats, which need no new geometry. Build the `tour.json` generator and the source-token rule. Write the
findings page (§4.7) with stills pulled from the tour, and the terminal walkthrough (§4.6), which is
mostly already there.

**Phase 2 — when a run can be committed, 8–12 hours.** Beats 8, 9 and 11. Forklifts from
`wrk.v_in_flight`, with the sim-clock fix. The seam freeze. The provenance walk. This is `HANDOFF.md`'s
Step F and should follow its sequencing, not jump it.

**Phase 3 — when there is something to tease, 13–23 hours plus render.** The Blender trailer (§4.9),
built on `tools/build_trailer.py` importing the slot master, with the shot list as specified and the
honesty label in the final frame. Precede it with 4–6 hours of look development on `viz/` itself, so the
gap between the trailer and the live renderer is small enough to be defensible.

**Phase 4 — when shearline is wired, 12–20 hours.** Render the witness (§4.8). This is the destination.

**Phase 5 — Phase 2 of the project.** Network tier, the site→network perceptual handoff, and only then
the orbital unit change and the match cut from §3.

### If he only has one evening

**Phase 0 above, and in that order.** The sequencing matters more than the content: fix the stale frame,
generate the watermark, then build four beats on top of a caption pipeline that reads rather than types.
Four honest beats and a 40-second video beat twelve beats narrating a building that no longer exists, and
the second one is what happens by default.

Explicitly **not** the trailer. Fifteen seconds of Blender is a 13–23 hour project with an overnight
render attached, and a teaser whose subject does not exist yet.

---

## 9. My strongest objection: the rail tour is the wrong first thing to build

I have just spent a long section designing it, so let me put the case against it as well as I can.

**A showcase is a claim, and the thing this project most wants to claim is not ready to be claimed.**
`docs/phase1-findings.md` does not exist. Step E has not been run. Part 4 of the four-part definition of
done — "a one-page summary of what the simulation revealed that was not designed into it" — is at zero,
and `README.md` says in its own words that part 4 "is the one that is easy to skip and is the reason the
project exists." Building the showcase before part 4 is skipping part 4 with extra steps, and it is the
exact failure the definition of done was written to prevent.

**The tour would have no authoritative source and would therefore invent one.** I went looking for where
beat captions would get their numbers and the answer today is: `HANDOFF.md` prose, and run artefacts that
are three-floor data beside a two-floor slot master. Both are honest documents doing their job, but
neither is a tour's source of truth, and the gap between them is where hand-authored content enters. Once
twelve captions exist as strings, they are content, and content drifts. The project has three measured
instances of that drift already (§6) and none of them involved anyone being careless.

**The operational tables are empty, so the tour would narrate a still life.** I counted: zero rows in
`inv.stored_item`, `inv.movement`, `wrk.work_q`, `rcv.receipt`, `prov.source`, `prov.lineage`,
`cost.accessorial` and `net.in_transit`. The six operations run and roll back, correctly. So of twelve
beats, the four most compelling — work in flight, the seam, what a snapshot cannot see, and provenance
after consumption — are either static captions over an unmoving scene or they are fiction. A tour whose
best beats are text over a frozen image is a slide deck with a 3D background, and a slide deck costs 3–5
hours rather than 16–28.

**And the audience analysis argues against it independently.** The audience most likely to see this is
the one least likely to run it. A Godot export is a download and a trust decision; a web page is a click.
The pre-rendered video (§4.2) solves that, but the video is downstream of the tour, which means the
cheapest path to the highest-value audience runs through the most expensive artifact in the list.

**The same objection applies with more force to the trailer**, and for the same reason in a sharper form:
a teaser is a promise about a finished thing, and a 15-second promise is cheap to make and expensive to
keep. Its 13–23 hours would be the most production value in the project attached to the part of the
project that is not the project.

**What I would do instead, if forced to choose one thing:** run Step E, write `docs/phase1-findings.md`,
and publish §4.7 — the annotated findings page — with three stills from a freshly rendered two-floor
scene. Two to four hours after Step E, it serves the skimmer and the deep reader from one artifact, it
unblocks every other option in §4, and it closes the definition-of-done gate that Phase 2 is waiting on.

**Where that objection loses, and it does lose partly.** Phase 0 as scoped in §8 is four beats and the
caption plumbing, three to four hours, and its real output is not the beats — it is the discipline of
captions that read rather than type, established while it is cheap. And there is a motivational argument
that should not be dismissed: the owner wants to see this thing move, and a project that only ever
produces documents is a project that stops. Four beats and a forty-second video is a reasonable price for
that, provided nobody mistakes it for the showcase.

---

## 10. Open questions that need the owner

1. **Which audience is this actually for?** If there is a specific role or application behind it, that
   collapses most of §4 immediately. The whole document assumes a portfolio context; if it is a client
   pitch or a conference talk the answer is different.

2. **Is the showcase allowed to assume Step E has been run?** Almost everything here is better after
   `docs/phase1-findings.md` exists, and §9 argues it should come first. If the showcase has to ship
   before that, say so and the design changes.

3. **May a run be committed to the database?** Everything rolls back today, deliberately. Beats 8, 9 and
   11 and the entire live-dashboard option need a named, reproducible, committed run. That is a policy
   decision — named run ids, a retention rule, and whether the smoke run keeps its roll-back default.

4. **Narration: on-screen text, or recorded voice?** Voice forces pre-rendering and kills self-paced
   advance. It roughly doubles the deliverable count. For the skimmer, voice is better; for the deep
   reader, worse.

5. **Length budget: 15 seconds, 90 seconds, 5 minutes, or 20 minutes?** §1 argues these are different
   artifacts. Which one, first?

6. **Door-to-aisle clustering — real or generator artefact?** This is the best visual beat in the tour,
   shot 4 of the trailer, and simultaneously the project's least-settled finding. `HANDOFF.md` already
   flags that it needs the owner. Showing it with the caveat is defensible; showing it without is not.

7. **Does the showcase go to orbit at all, or stop at Fidalgo?** This decides whether the deferred
   tier-boundary problem is on the critical path or is a Phase 5 footnote. My recommendation is to stop
   at Fidalgo and let the final beat name what comes next.

8. **Presentation scale or true scale for the quotable beats?** `out/FID-01-truescale/` exists and has
   never been rendered. Beat 2 assumes both are shown; an alternative is to render the whole tour at true
   scale and accept that the floors visually merge.

9. **What is the distribution channel?** A Godot export, a video file, a hosted page, or a repository
   someone clones. This is load-bearing and nothing else in §4 can be finally ranked without it.

10. **On the trailer specifically: is a visibly-better-looking trailer acceptable, given §4.9?** My view
    is that it is only acceptable with the honesty label in the final frame, and that the hours are
    better spent first on look development in `viz/` so the gap is small. If he disagrees, the shot list
    is ready and the import path is proven.

---

## Appendix — what I checked, and how

**Godot**, all against the installed build, `4.8.stable.official.6b1d9928d`, run headless with throwaway
probe scripts in a temporary project (nothing in `viz/` was modified):

- Present in 4.8: `Path3D`, `PathFollow3D`, `Curve3D`, `AnimationPlayer`, `AnimationTree`, `Tween`,
  `Camera3D`, `RichTextLabel`, `SubViewport`, `ColorRect`, `ShaderMaterial`, `MovieWriter`, `MultiMesh`,
  `GPUParticles3D`, `CSGBox3D`, `HTTPRequest`, `Thread`, `Theme`, `LabelSettings`, `Marker3D`,
  `RemoteTransform3D`, `FogVolume`, `CameraAttributesPractical`.
- `Camera3D`'s complete own-method list contains no blend or interpolation API — `make_current`,
  `clear_current`, `set_current`, `is_current` only. Camera switches are instant cuts. Corroborated
  against the community consensus that Godot 4 has no native camera blending and that Phantom Camera is
  the standard addon for it.
- `PathFollow3D`: `progress`, `progress_ratio`, `rotation_mode`, `cubic_interp`, `tilt_enabled`, `loop`
  all present. Per the official class reference, `progress_ratio` returns 0.0 and errors unless the
  parent `Path3D` has a non-zero-length `Curve3D`; `rotation_mode` defaults to `ROTATION_XYZ` with
  `ROTATION_NONE`, `ROTATION_Y`, `ROTATION_XY` and `ROTATION_ORIENTED` also available.
- `Tween`: `tween_property`, `tween_method`, `tween_callback`, `tween_interval`, `set_trans`, `set_ease`,
  `set_parallel`, `chain`, `kill`, `is_running`, `custom_step`, `is_valid`, `bind_node`,
  `set_process_mode`; signals `finished`, `step_finished`, `loop_finished`.
- `InputEventKey.is_echo` present; `Node.set_process_unhandled_key_input` present.
- `MultiMesh`: `set_instance_color`, `set_instance_custom_data`, `set_use_custom_data`,
  `set_visible_instance_count`, `set_buffer`. `GeometryInstance3D.visibility_range_begin` and
  `visibility_range_fade_mode` present. `Camera3D.cull_mask` and `set_cull_mask_value` present.
- `Engine.time_scale` settable. `Vector3.min`/`.max` work (4.2+, as `viz/README.md` says).
- `--write-movie <file>` confirmed in this build's `--help`: writes `.avi` or `.png`, forces
  `--fixed-fps`, and `--quit-after <n>` bounds the frame count.
- **Float32 quantisation measured directly** by incrementing a `Vector3` component until it changed:
  ~0.8 mm at 10 km, ~3.2 mm at 50 km, ~3.3 m at GEO, ~6.6 m at 100,000 km. `visualization.md`'s
  terrestrial figures are confirmed; its orbital figures use `value / 2^24` and are optimistic by up to
  about 1.5×, which does not change its conclusion.

**Blender**, against the installed `5.3.1` (build date 2026-12-08), run in `--background
--factory-startup`:

- `out/FID-01/slots.csv` parses in **4 ms** (1,728 rows); building it as a 1,728-vertex mesh takes
  **1 ms**; adding `floor` and `pick_face` as INT point attributes takes under 1 ms.
- Vertex instancing via `instance_type = 'VERTS'` works, and `GeometryNodeTree` plus a `NODES` modifier
  are available for the Instance-on-Points route.
- **Render timings, 1,728 instanced slabs, ground plane, sun, 1920×1080:** EEVEE **13.5 s** for the first
  frame including shader compile; Cycles on CPU at 32 samples with denoising **28.5 s per frame**.
- Cycles has **no GPU backend available on this machine**: CUEW and HIPEW both failed to initialise at
  startup, and the hardware is a Ryzen 7 5800U with integrated AMD Radeon graphics and no discrete GPU.
  Every Cycles figure above is CPU-only on 16 logical cores.
- `BLENDER_EEVEE_NEXT` is not a valid engine id in 5.3; the enum is `('BLENDER_EEVEE',
  'BLENDER_WORKBENCH', 'CYCLES')`. Worth knowing before a script fails at 2 a.m.

**Live PostgreSQL 16.9 on `127.0.0.1:5433`:**

- `loc.slot` 1,802 rows (938 on floor 1 including the 74 operational slots, 864 on floor 2).
  `loc.path_node` 138. `loc.path_edge` 142 — aisle 114, cross_aisle 8, apron 8, vrc_apron 4, vrc_lift 2,
  staging_link 6.
- All eight dock apron edges re-derived independently from `out/FID-01/aisle_graph.json`: `DOCK-01` to
  `F1-XS-A1`, `DOCK-02` to `F1-XS-A2`, `DOCK-03` through `DOCK-08` to `F1-XS-A3`, each 10.0 m. The
  six-of-eight clustering in `HANDOFF.md` is confirmed.
- Zero rows in `inv.stored_item`, `inv.movement`, `wrk.work_q`, `rcv.receipt`, `prov.source`,
  `prov.lineage`, `cost.accessorial`, `net.in_transit`.
- `wrk.v_in_flight` computes `elapsed_fraction` from `now()`, i.e. wall clock, read from
  `db/001_schema.sql`.

**Files:**

- `out/FID-01/manifest.json`: 1,728 slots, 74 operational, 138 nodes, 142 edges,
  `param_sha256_12 = e67fca4615db`, `presentation_applied = true`, `extent_true_m` 43.7 × 15.7 × 13.4,
  `extent_presentation_z_m` 29.4 — giving a measured 2.19× overall height exaggeration against the 2.5×
  stated in `params/site-01.json` and `viz/README.md`.
- `out/FID-01/travel-run-8h.csv`: 774 trips, 759 lift edges — the three-floor run. The four sweep CSVs
  predate the two-floor regenerate.
- `docs/img/first-frame-2026-12-22.png`: HUD reads "2592 slots, 207 path edges".
- `viz/SiteRenderer.gd` line 58 hardcodes the watermark string and never reads `manifest.json`.
- `docs/phase1-findings.md` does not exist.

**Sources consulted on the web:** the official Godot `PathFollow3D` class reference, and the Phantom
Camera project pages for confirmation that Godot 4 has no built-in camera blending.

— drafted for CWP, 2026-12-23
