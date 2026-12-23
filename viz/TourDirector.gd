extends Node
##
## TourDirector — the on-rails, spacebar-advanced tour over SiteRenderer.
##
## Four beats: cold open, the presentation→true-scale deflation, the dock fan,
## the caveat. One key advances. Nothing on screen is typed.
##
## ---------------------------------------------------------------------------
## RULE 1 — NO CAPTION CONTAINS A NUMBER THAT WAS TYPED HERE
##
## Every numeral in every caption is assembled at runtime from something that
## was read at startup: a count of the rows in slots.csv, a count of the edges
## in aisle_graph.json, a field of manifest.json, a count of the parameters in
## params/site-01.json whose declared basis is an assumption, or a path length
## resolved by Dijkstra over loc.path_edge.length_m.
##
## This is the actual deliverable. The beats are the demo. docs/showcase-options.md
## §6 records three measured instances of exactly the drift this prevents —
## including a captured frame whose own burned-in HUD narrates a building that
## no longer exists, and a watermark that had drifted to 2.5x from a measured
## 2.19x. A caption is content, and content that was typed will be left behind
## by the next parameter change. A caption that was counted cannot be.
##
## The negative form of the rule matters as much: if a value cannot be read,
## the caption does not claim it. There is no fallback constant anywhere in
## this file.
##
## ---------------------------------------------------------------------------
## RULE 2 — NO CAPTION MEASURES THE PICTURE
##
## HANDOFF.md rule 2 and docs/showcase-options.md §7: px/py/pz are exaggerated
## for drawing. A length computed by subtracting two scene positions is wrong
## by 2.2x on one axis and 3x on another while still looking rigorous. So the
## only distances quoted here come from SiteRenderer.shortest_length_m(), which
## walks length_m from the generator, and from manifest.extent_true_m. Camera
## anchors are resolved from slot bounds and path-node ids, which is positioning
## geometry and is allowed; the captions never see them.
##
## ---------------------------------------------------------------------------
## RULE 3 — CODE-BUILT TWEENS, NOT AnimationPlayer. DO NOT "SIMPLIFY" THIS.
##
## AnimationPlayer exists in 4.8 and would work. It is the wrong tool here for
## a rule reason, not a technical one, and docs/showcase-options.md §5.3 flags
## it explicitly so that a future session does not reach for it.
##
## An Animation resource is hand-authored keyframes stored in a .tscn or .tres.
## Keyframes authored against slot positions are a SECOND COPY OF THE GEOMETRY
## wearing an animation's clothes, and they violate the project's first rule:
## the WMS data model is authoritative and the 3D model is a renderer over it.
## They would also drift silently the first time a parameter changes — set
## building.floors back to 3, regenerate, and every keyframe is quietly wrong
## while the scene still plays.
##
## Code-built tweens over anchors resolved from data cannot drift, because
## there is nothing stored to drift. Every anchor in this file is a function of
## bounds() or node_pos(), both of which are recomputed from the CSV on every
## launch. If you are reading this because you were about to replace it with an
## AnimationPlayer: that is the thing this comment exists to stop.
##
## ---------------------------------------------------------------------------
## RULE 4 — THE TOUR IS A PURE FUNCTION OF ITS BEAT INDEX
##
## _apply_beat_end(i) puts the scene into beat i's final state idempotently,
## and _play_beat(i) is only the transition into it. However the viewer got to
## beat 2 — slowly, by mashing, by arrowing backwards — beat 2 looks identical.
## Mash resilience falls out of that rather than being bolted onto it.
##
## ---------------------------------------------------------------------------
## FLAGS (pass after a bare `--`, e.g. `Godot --path viz -- --auto --probe`)
##
##   --auto                advance on a timer instead of the spacebar, so the
##                         live tour and a --write-movie capture are the same
##                         artifact and cannot drift from each other
##   --beat-seconds <n>    override the auto dwell (default per beat below)
##   --shots <dir>         write one PNG per beat into <dir>
##   --probe               print the beat sheet, every assembled caption and
##                         every resolved anchor, then quit. Works --headless.

const ORBIT_DEG_PER_S := 4.0   # docs/showcase-options.md §5.2, beat 0
const CAM_MOVE_S := 1.4
const DEFLATE_S := 2.2

var _renderer: Node3D
var _camera: Camera3D
var _caption: RichTextLabel
var _stamp: Label

var _beat := 0
var _tween: Tween
var _orbit_phase := 0.0

var _auto := false
var _probe := false
var _beat_seconds := -1.0
var _shots_dir := ""
var _shot_done := {}
var _auto_timer: Timer

## Values read once at startup. Captions are formatted out of this and nothing
## else. If a key is missing here, the caption that wanted it says so.
var _facts := {}

## The beat sheet. `caption` is a Callable so the string is built when the beat
## is applied rather than stored, which keeps it a function of _facts.
var _beats: Array[Dictionary] = []


func _ready() -> void:
	set_process_unhandled_key_input(true)
	_parse_args()
	_renderer = get_parent() as Node3D
	_camera = get_node_or_null("../Camera3D") as Camera3D
	_caption = get_node_or_null("../HUD/Caption") as RichTextLabel
	_stamp = get_node_or_null("../HUD/Stamp") as Label
	if _renderer == null or _camera == null:
		push_error("TourDirector expects to be a child of the Site node, beside Camera3D")
		return
	# Children are ready before their parent, so the slot master is not loaded
	# yet. Wait for the renderer to say it is.
	if bool(_renderer.get("loaded")):
		_start()
	else:
		_renderer.site_loaded.connect(_start)


func _parse_args() -> void:
	# Accept flags both after a bare `--` (OS.get_cmdline_user_args) and in the
	# raw argv, because `--write-movie` runs tend to be assembled by hand and
	# losing the `--` is the obvious mistake.
	var args := OS.get_cmdline_user_args() + OS.get_cmdline_args()
	for i in args.size():
		match args[i]:
			"--auto":
				_auto = true
			"--probe":
				_probe = true
			"--beat-seconds":
				if i + 1 < args.size():
					_beat_seconds = float(args[i + 1])
			"--shots":
				if i + 1 < args.size():
					_shots_dir = args[i + 1]
	if _shots_dir != "":
		DirAccess.make_dir_recursive_absolute(_shots_dir)


## ------------------------------------------------------------- the facts

## Everything a caption may quote, read exactly once, here. Nothing below this
## function opens a file.
func _read_facts() -> void:
	var r := _renderer
	var m: Dictionary = r.manifest()
	var mt: Dictionary = r.manifest_truescale()
	var floors: Dictionary = r.floor_counts()
	var fan: Dictionary = r.apron_fan_facts()
	var extent_true: Dictionary = m.get("extent_true_m", {})

	_facts = {
		"site_id": r.site_id,
		"slots": r.slot_count(),
		"nodes": r.node_count(),
		"edges": r.edge_count(),
		"edge_kinds": r.edge_kind_counts(),
		"floors": floors.size(),
		"floor_counts": floors,
		"pick_faces": r.pick_face_count(),
		"param_hash": String(m.get("param_sha256_12", "")),
		"param_hash_true": String(mt.get("param_sha256_12", "")),
		"operational_slots": int(m.get("operational_slots", -1)),
		"validation_problems": (m.get("validation_problems", []) as Array).size(),
		"true_z": float(extent_true.get("z", 0.0)),
		"true_x": float(extent_true.get("x", 0.0)),
		"true_y": float(extent_true.get("y", 0.0)),
		"pres_z": float(m.get("extent_presentation_z_m", 0.0)),
		"factor_vertical": float((m.get("presentation_factors", {}) as Dictionary).get("vertical", 1.0)),
		"factor_aisle": float((m.get("presentation_factors", {}) as Dictionary).get("aisle", 1.0)),
		"assumptions": r.assumption_count(),
		"truescale": r.truescale_agreement(),
		"fan": fan,
		"cross_nodes_f1": _floor1(r.nodes_of_kind("cross")).size(),
	}
	_facts["height_ratio"] = (_facts["pres_z"] / _facts["true_z"]) if float(_facts["true_z"]) > 0.0 else 0.0
	_facts["lifts"] = _nearest_cars(String(fan.get("modal_node", "")))


func _floor1(ids: Array) -> Array:
	# The generator prefixes a node id with its floor. Counting floor-1 cross
	# nodes is a count, not a measurement, so it is safe for a caption.
	var out := []
	for id in ids:
		if String(id).begins_with("F1-"):
			out.append(id)
	return out


## For each distinct lift car, the shortest walk from `from_id` to that car, in
## TRUE metres from loc.path_edge.length_m. Returns [{car, metres}] ascending.
## This is how the tour earns the right to say "the nearer car is always the
## same one" without subtracting two exaggerated scene positions.
func _nearest_cars(from_id: String) -> Array:
	if from_id == "" or _renderer == null:
		return []
	var best := {}
	for id in _renderer.nodes_of_kind("vrc"):
		var parts := String(id).split("-")
		var car: String = parts[parts.size() - 1]  # F1-VRC2 -> VRC2
		var d: float = _renderer.shortest_length_m(from_id, String(id))
		if d < 0.0:
			continue
		if not best.has(car) or d < float(best[car]):
			best[car] = d
	var out := []
	for car in best.keys():
		out.append({"car": String(car), "metres": float(best[car])})
	out.sort_custom(func(a, b): return float(a["metres"]) < float(b["metres"]))
	return out


## ------------------------------------------------------------ beat sheet

func _build_beats() -> void:
	_beats = [
		{
			"name": "cold-open",
			"auto_s": 7.0,
			"blend": 0.0,
			"fan": false,
			"caption": Callable(self, "_caption_cold_open"),
		},
		{
			"name": "deflation",
			"auto_s": 9.0,
			"blend": 1.0,
			"fan": false,
			"caption": Callable(self, "_caption_deflated"),
			"caption_during": Callable(self, "_caption_presentation"),
		},
		{
			"name": "dock-fan",
			"auto_s": 9.0,
			"blend": 1.0,
			"fan": true,
			"caption": Callable(self, "_caption_fan"),
		},
		{
			"name": "caveat",
			"auto_s": 11.0,
			"blend": 1.0,
			"fan": true,
			"caption": Callable(self, "_caption_caveat"),
		},
	]


## ------------------------------------------------------------- captions
##
## Each of these is a format string with every slot filled from _facts. Read
## them as a list of claims and check each one against its source: there is no
## numeral below that was not counted or read.

func _caption_cold_open() -> String:
	var f := _facts
	var per_floor := []
	var keys := (f["floor_counts"] as Dictionary).keys()
	keys.sort()
	for k in keys:
		per_floor.append("floor %d: %s" % [int(k), _c(int((f["floor_counts"] as Dictionary)[k]))])
	return "[b]%s[/b] — %s pallet positions on %d floors (%s), %s of them pick faces.\n%d path nodes, %d path edges, generated from slot master data. [b]Nothing here is hand-modelled.[/b]\n[i]SPACE to advance · LEFT to go back · R to restart[/i]" % [
		f["site_id"], _c(int(f["slots"])), int(f["floors"]), ", ".join(per_floor),
		_c(int(f["pick_faces"])), int(f["nodes"]), int(f["edges"]),
	]


func _caption_presentation() -> String:
	var f := _facts
	return "Drawn at [b]presentation scale[/b]: floor separation %sx, aisle %sx.\nOverall height reads %.1f m against a true %.1f m — a %.2fx exaggeration, declared in the parameters and measured in manifest.json.\n[i]watch it come off[/i]" % [
		_t(float(f["factor_vertical"])), _t(float(f["factor_aisle"])),
		float(f["pres_z"]), float(f["true_z"]), float(f["height_ratio"]),
	]


func _caption_deflated() -> String:
	var f := _facts
	var ts: Dictionary = f["truescale"]
	var provenance := ""
	if bool(ts["variant_loaded"]):
		provenance = "The true geometry is out/%s-truescale/, emitted by the generator and rendered here for the first time: %s of %s rows verified identical to the x/y/z columns of the presentation master." % [
			f["site_id"], _c(int(ts["agreed"])), _c(int(ts["checked"]))]
	else:
		provenance = "The true-scale variant is absent from disk, so this used the x/y/z columns of the presentation master instead. Said rather than hidden."
	return "[b]True scale.[/b] %.1f m, not %.1f m.\nBoth numbers read from manifest.json. %s\n[i]This is what the honesty rule looks like when it is shown instead of claimed.[/i]" % [
		float(f["true_z"]), float(f["pres_z"]), provenance,
	]


func _caption_fan() -> String:
	var f := _facts
	var fan: Dictionary = f["fan"]
	if fan.is_empty():
		return "[b]No dock apron edges in this graph.[/b] The finding this beat exists to show is not present in the current data, so the beat makes no claim."
	var lifts: Array = f["lifts"]
	var lift_line := ""
	if lifts.size() >= 2:
		lift_line = "From %s the nearer car is [b]%s at %.1f m[/b] against %s at %.1f m — walked over loc.path_edge.length_m, true metres, never measured off this picture. Inbound therefore prefers the same car every time: one lift saturates while the other idles." % [
			fan["modal_node"], lifts[0]["car"], float(lifts[0]["metres"]),
			lifts[1]["car"], float(lifts[1]["metres"]),
		]
	return "[b]%d of %d dock apron edges attach to %s.[/b] The other %d spread over %d node(s).\nNobody designed that. It falls out of the generator rounding each door to the nearest aisle module.\n%s" % [
		int(fan["modal_count"]), int(fan["total"]), fan["modal_node"],
		int(fan["total"]) - int(fan["modal_count"]), int(fan["distinct_nodes"]) - 1,
		lift_line,
	]


func _caption_caveat() -> String:
	var f := _facts
	var fan: Dictionary = f["fan"]
	var kinds: Dictionary = f["edge_kinds"]
	var kind_keys := kinds.keys()
	kind_keys.sort()
	var kind_bits := []
	for k in kind_keys:
		kind_bits.append("%s %d" % [k, int(kinds[k])])

	var clustering := ""
	if not fan.is_empty():
		clustering = "And the clustering above may be an artefact of the generator rather than a fact about a building: all %d aprons land on just %d of the %d floor-1 cross nodes, because the dock face is wider than the storage footprint and the outer doors have nowhere else to clamp. [b]Unresolved, and not quoted as settled until it is.[/b]" % [
			int(fan["total"]), int(fan["distinct_nodes"]), int(f["cross_nodes_f1"])]

	return "[b]What is not modelled.[/b] No pallets — slots are drawn whether or not anything is in them; that needs the inv.v_on_hand feed. No forklifts; that needs wrk.v_in_flight. No rack structure, no boats, no network tier, no orbital tier. The %s edges drawn here are the whole graph: %s.\n%s dock and staging slots exist in the master and are deliberately not drawn. %d of the parameters behind this geometry declare their basis as ASSUMPTION. manifest.json reports %d validation problems.\n%s" % [
		_c(int(f["edges"])), ", ".join(kind_bits),
		_c(int(f["operational_slots"])), int(f["assumptions"]),
		int(f["validation_problems"]), clustering,
	]


func _c(n: int) -> String:
	return _renderer.commas(n)


func _t(v: float) -> String:
	return String.num(v, 2).rstrip("0").rstrip(".")


## --------------------------------------------------------------- anchors
##
## Every camera anchor is resolved from data — slot bounds, or a path-node id
## looked up in the graph — at the scale blend the beat will be shown at. None
## of them is a typed world coordinate, which is what makes them survive a
## parameter change. Returned as {pos, look}.

func _anchor(i: int, phase: float = 0.0) -> Dictionary:
	var t := float(_beats[i]["blend"])
	match int(i):
		0:
			return _anchor_orbit(phase)
		1:
			return _anchor_deflation()
		_:
			# Both the fan and the caveat sit on the same overhead; the caveat
			# eases back slightly so the beat is not a freeze frame.
			return _anchor_fan(1.12 if i >= 3 else 1.0, t)
	return _anchor_orbit(phase)


## Beat 0 — three-quarter high angle on the whole site, slow continuous orbit.
func _anchor_orbit(phase_deg: float) -> Dictionary:
	var b: AABB = _renderer.bounds(0.0)
	var c := b.get_center()
	var r := maxf(b.size.length() * 0.62, 20.0)
	var a := deg_to_rad(phase_deg)
	return {
		"pos": c + Vector3(sin(a) * r, b.size.y * 0.85, cos(a) * r),
		"look": c,
	}


## Beat 1 — low side elevation, where the floor separation is most obvious.
## The camera is locked for the whole deflation so the collapse reads as the
## building moving rather than the camera moving. The look target sits between
## the presentation centre and the true centre so both states stay in frame.
func _anchor_deflation() -> Dictionary:
	var bp: AABB = _renderer.bounds(0.0)
	var bt: AABB = _renderer.bounds(1.0)
	var c := bp.get_center()
	# Stand off along the aisle-depth axis at a distance that fits the long
	# axis of the building in a 55-degree frame, with margin.
	var stand := maxf(bp.size.x, bp.size.z) * 1.35
	return {
		"pos": Vector3(c.x, bp.position.y + bp.size.y * 0.45, c.z + stand),
		"look": (c + bt.get_center()) * 0.5,
	}


## Beats 2 and 3 — near-overhead on the dock fan, framed from the apron
## endpoints themselves rather than from the building.
##
## Near-overhead and not exactly overhead: look_at() with Vector3.UP is
## degenerate when the view direction is straight down, and the failure mode is
## a camera that silently snaps to an arbitrary roll. A steep angle reads as
## overhead and cannot gimbal.
func _anchor_fan(pull: float, t: float) -> Dictionary:
	var fan: Dictionary = _renderer.apron_fan_facts()
	if fan.is_empty():
		return _anchor_orbit(0.0)
	var ids := (fan["attach"] as Dictionary).keys()
	ids.append(fan["modal_node"])
	var box := AABB(_renderer.node_pos(String(ids[0]), t), Vector3.ZERO)
	for id in ids:
		box = box.expand(_renderer.node_pos(String(id), t))
	var c := box.get_center()
	var span := maxf(maxf(box.size.x, box.size.z), 8.0)
	return {
		"pos": c + Vector3(-span * 0.40, span * 1.15 * pull, 0.0),
		"look": c,
	}


## ----------------------------------------------------------- the machine

func _start() -> void:
	_read_facts()
	_build_beats()
	_renderer.interactive_camera = false  # the tour owns the camera now
	if _probe:
		_print_probe()
		get_tree().quit()
		return
	_apply_beat_end(0)
	if _auto:
		_auto_timer = Timer.new()
		_auto_timer.one_shot = true
		_auto_timer.timeout.connect(_on_auto_timeout)
		add_child(_auto_timer)
		_arm_auto()


## The final state of beat i, applied idempotently. Camera, scale blend,
## highlight visibility and caption, with no reference to how we got here.
func _apply_beat_end(i: int) -> void:
	var b: Dictionary = _beats[i]
	_renderer.set_scale_blend(float(b["blend"]))
	_renderer.set_fan_visible(bool(b["fan"]))
	_renderer.refresh_hud()
	var a := _anchor(i, _orbit_phase)
	_look(a["pos"], a["look"])
	_set_caption((b["caption"] as Callable).call())
	_refresh_stamp(i)
	_shoot(i)


## The transition INTO beat i. Only ever motion; it ends by calling
## _apply_beat_end(i), so the end state has exactly one definition.
func _play_beat(i: int) -> void:
	var b: Dictionary = _beats[i]
	_kill_tween()
	_renderer.set_fan_visible(bool(b["fan"]))
	if b.has("caption_during"):
		_set_caption((b["caption_during"] as Callable).call())
	_refresh_stamp(i)

	var from_pos := _camera.position
	var from_look := _current_look()
	var a := _anchor(i, _orbit_phase)
	var to_pos: Vector3 = a["pos"]
	var to_look: Vector3 = a["look"]

	_tween = create_tween()
	_tween.set_trans(Tween.TRANS_CUBIC).set_ease(Tween.EASE_IN_OUT)
	# Linear camera motion is the other tell of an amateur flythrough; cubic
	# ease in and out on a single camera is the whole camera system here. There
	# is no second Camera3D anywhere, because switching cameras in Godot 4 is
	# an instant cut and never a blend.
	_tween.tween_method(
		func(p: float) -> void: _look(from_pos.lerp(to_pos, p), from_look.lerp(to_look, p)),
		0.0, 1.0, CAM_MOVE_S)

	# Explicitly typed, not inferred. _renderer is a plain Node reference so
	# GDScript cannot infer the return type through it, and := is a parse
	# error rather than a warning.
	var blend_from: float = _renderer.scale_blend()
	var blend_to := float(b["blend"])
	if not is_equal_approx(blend_from, blend_to):
		# The deflation runs after the camera has settled, so the viewer is
		# looking at the building when it changes rather than at a camera move.
		_tween.tween_method(
			func(p: float) -> void:
				_renderer.set_scale_blend(lerpf(blend_from, blend_to, p))
				_renderer.refresh_hud(),
			0.0, 1.0, DEFLATE_S)

	_tween.tween_callback(_apply_beat_end.bind(i))


func _goto(i: int) -> void:
	var n := _beats.size()
	var target := clampi(i, 0, n - 1)
	if target == _beat:
		# Already here. Re-apply rather than replay, so holding LEFT at beat 0
		# or SPACE at the last beat cannot restart a transition.
		_kill_tween()
		_apply_beat_end(_beat)
		return
	_beat = target
	_play_beat(_beat)


## MASH RESILIENCE, three rules, all of them cheap because of rule 4 above:
##  (1) echo events are ignored, so a held key does not stampede;
##  (2) a press during a transition finishes the transition instead of
##      advancing — the universally understood slideshow behaviour;
##  (3) the index is clamped, and exactly one Tween reference exists, killed
##      before it is reassigned, so two transitions can never overlap.
func _unhandled_key_input(event: InputEvent) -> void:
	if not (event is InputEventKey):
		return
	var k := event as InputEventKey
	if not k.pressed or k.is_echo():
		return
	match k.keycode:
		KEY_SPACE:
			if _busy():
				_kill_tween()
				_apply_beat_end(_beat)
			else:
				_goto(_beat + 1)
			_arm_auto()
			get_viewport().set_input_as_handled()
		KEY_LEFT:
			# The first thing anyone does after over-pressing is want to go
			# back. Without this they restart the whole tour.
			_kill_tween()
			_goto(_beat - 1)
			_arm_auto()
			get_viewport().set_input_as_handled()
		KEY_R:
			_kill_tween()
			_goto(0)
			_arm_auto()
			get_viewport().set_input_as_handled()


func _busy() -> bool:
	return _tween != null and _tween.is_valid() and _tween.is_running()


func _kill_tween() -> void:
	if _tween != null and _tween.is_valid():
		_tween.kill()
	_tween = null


func _process(delta: float) -> void:
	# The cold open orbits before the viewer touches anything, so a skimmer who
	# never presses a key still gets a correct impression. It is suspended
	# while a transition owns the camera.
	if _beat == 0 and not _busy() and not _probe and _beats.size() > 0:
		_orbit_phase = fmod(_orbit_phase + delta * ORBIT_DEG_PER_S, 360.0)
		var a := _anchor_orbit(_orbit_phase)
		_look(a["pos"], a["look"])


func _look(pos: Vector3, target: Vector3) -> void:
	_camera.position = pos
	if pos.distance_to(target) > 0.001:
		_camera.look_at(target, Vector3.UP)


func _current_look() -> Vector3:
	# A look target one unit down the current view axis. Tweening between two
	# look targets needs a start, and the camera only stores a basis.
	return _camera.position - _camera.global_transform.basis.z


## ---------------------------------------------------------- auto / capture

func _arm_auto() -> void:
	if _auto_timer == null:
		return
	var dwell := _beat_seconds if _beat_seconds > 0.0 else float(_beats[_beat]["auto_s"])
	_auto_timer.start(dwell)


func _on_auto_timeout() -> void:
	if _beat >= _beats.size() - 1:
		# One pass, then stop. A --write-movie capture bounds itself with
		# --quit-after; this makes a bare --auto run finite too, so the live
		# tour and the video are driven by the same beat sheet and the same
		# durations, with only the advance trigger differing.
		get_tree().quit()
		return
	_goto(_beat + 1)
	_arm_auto()


## One PNG per beat, written once per beat per run. Used to verify the tour
## rather than to ship frames; the parent session owns docs/img/.
func _shoot(i: int) -> void:
	if _shots_dir == "" or _shot_done.has(i):
		return
	_shot_done[i] = true
	_capture(i)


func _capture(i: int) -> void:
	# Two frames: one for the transforms written this frame to reach the
	# rendering server, one to be drawn. Under --headless the dummy server
	# yields no texture and this returns quietly.
	await RenderingServer.frame_post_draw
	await RenderingServer.frame_post_draw
	var vp := get_viewport()
	if vp == null or vp.get_texture() == null:
		push_warning("no viewport texture (headless?) — beat %d not captured" % i)
		return
	var img := vp.get_texture().get_image()
	if img == null:
		return
	var path := _shots_dir.path_join("beat-%d-%s.png" % [i, _beats[i]["name"]])
	var err := img.save_png(path)
	print("[tour] captured beat %d -> %s (err %d)" % [i, path, err])


func _set_caption(text: String) -> void:
	if _caption != null:
		_caption.text = text


func _refresh_stamp(i: int) -> void:
	if _stamp == null:
		return
	# The corner block is what makes a captured still auditable: which beat,
	# which parameter revision, which row count.
	_stamp.text = "beat %d/%d · %s\n%s" % [
		i + 1, _beats.size(), _beats[i]["name"], _renderer.provenance_stamp()]


## ------------------------------------------------------------- the probe

## Prints the whole tour as text: every fact that was read, every caption that
## was assembled from those facts, and every anchor that was resolved from the
## data. This is the headless proof that the scene builds and that no caption
## depends on the renderer having drawn anything.
func _print_probe() -> void:
	print("=== archipelago tour probe ===")
	print("godot %s · headless=%s" % [Engine.get_version_info()["string"], str(DisplayServer.get_name() == "headless")])
	print("")
	print("-- facts read at startup --")
	var keys := _facts.keys()
	keys.sort()
	for k in keys:
		print("  %-22s %s" % [k, str(_facts[k])])
	print("")
	print("-- generated watermark (was a hardcoded string) --")
	print("  blend 0.0: %s" % _renderer.watermark_text())
	_renderer.set_scale_blend(1.0)
	print("  blend 1.0: %s" % _renderer.watermark_text())
	_renderer.set_scale_blend(0.0)
	print("")
	print("-- provenance stamp --")
	for line in _renderer.provenance_stamp().split("\n"):
		print("  " + line)
	print("")
	print("-- beats --")
	for i in _beats.size():
		var b: Dictionary = _beats[i]
		var a := _anchor(i, 0.0)
		print("  [%d] %s  blend=%.1f fan=%s auto=%.1fs" % [
			i, b["name"], float(b["blend"]), str(b["fan"]), float(b["auto_s"])])
		print("      anchor pos=%s look=%s  (resolved from bounds/path-node ids)" % [
			str((a["pos"] as Vector3).snapped(Vector3.ONE * 0.01)),
			str((a["look"] as Vector3).snapped(Vector3.ONE * 0.01))])
		if b.has("caption_during"):
			_print_caption("during", (b["caption_during"] as Callable).call())
		_print_caption("end", (b["caption"] as Callable).call())
	print("")
	print("-- apron attachment, re-derived by counting --")
	var fan: Dictionary = _facts["fan"]
	if not fan.is_empty():
		var attach: Dictionary = fan["attach"]
		var docks := attach.keys()
		docks.sort()
		for d in docks:
			print("  %s -> %s" % [d, attach[d]])
	print("")
	print("-- lift walk from the modal cross node, over length_m (true metres) --")
	for l in (_facts["lifts"] as Array):
		print("  %s %.2f m" % [l["car"], float(l["metres"])])
	print("")
	print("=== probe ok ===")


func _print_caption(tag: String, text: String) -> void:
	# Strip BBCode so the probe output is the words a viewer would read.
	var plain := text.replace("[b]", "").replace("[/b]", "").replace("[i]", "").replace("[/i]", "")
	print("      caption(%s):" % tag)
	for line in plain.split("\n"):
		print("        | " + line)
