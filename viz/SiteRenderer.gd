extends Node3D
##
## Builds the whole scene from the slot master. Nothing here is hand-placed.
##
## Reads out/<site>/slots.csv, out/<site>/aisle_graph.json and
## out/<site>/manifest.json, all emitted by tools/generate_site.py from
## params/site-01.json. Change a parameter, re-run the generator, reopen:
## the racks, the slots, the paths, the captions and the watermark all move
## together, because there is no second copy of the geometry — or of the
## numbers — to fall out of sync.
##
## THE SPLIT: slots.csv carries x/y/z (true metres) and px/py/pz (presentation
## metres, exaggerated for legibility). This renderer draws px/py/pz. Nothing
## that produces a number anyone quotes may read them — see params/site-01.json
## §presentation. The one distance this file is willing to hand to a caption
## is loc.path_edge.length_m, carried through aisle_graph.json, which is true
## metres by construction; see shortest_length_m().
##
## WHY THIS FILE NOW LOADS BOTH POSITIONS: the tour's second beat deflates the
## building from presentation metres to true metres on screen. Both endpoints
## of that tween are read from disk — the presentation end from this site's
## slots.csv, the true end from out/<site>-truescale/slots.csv, which the
## generator emits for exactly this purpose and which had never been rendered
## until the tour. The two are cross-checked row for row against the x/y/z
## columns of the presentation master at startup, and the result of that check
## is reported rather than assumed (see truescale_agreement()).
##
## MOCK. What this does NOT do yet: no pallets (needs the inv.stored_item
## feed), no forklifts (needs wrk.v_in_flight), no boats, no elevator tier,
## no LOD, no scene handoff. It proves the data path and nothing else.

## Initial scale the scene is built at. The tour overrides this per beat, so
## this is the state the scene sits in when nobody drives it.
const USE_PRESENTATION := true

signal site_loaded

@export var site_id: String = "FID-01"
@export var slots_relative_path: String = "../out/%s/slots.csv"
@export var graph_relative_path: String = "../out/%s/aisle_graph.json"
@export var manifest_relative_path: String = "../out/%s/manifest.json"
## The generator writes the unexaggerated variant to a sibling directory when
## presentation.honesty.emit_true_scale_variant is on. A suffix, not a second
## hand-maintained path, so a renamed site cannot orphan it.
@export var truescale_suffix: String = "-truescale"
@export var params_relative_path: String = "../params/site-01.json"

var loaded := false

var _slots: Array[Dictionary] = []
## Parallel to _slots. Kept as flat arrays because the deflation tween walks
## every one of them each frame, and a Dictionary lookup per instance per
## frame is the one place in this file where that would actually show up.
var _pos_pres := PackedVector3Array()
var _pos_true := PackedVector3Array()

var _bounds_min := Vector3.INF
var _bounds_max := -Vector3.INF
var _bounds_min_true := Vector3.INF
var _bounds_max_true := -Vector3.INF

var _manifest := {}
var _manifest_true := {}
var _params := {}
var _truescale_rows_checked := 0
var _truescale_rows_agreed := 0
var _truescale_loaded := false

var _nodes_pres := {}  # id -> Vector3, Godot axes
var _nodes_true := {}
var _node_kind := {}   # id -> String
var _edges: Array[Dictionary] = []  # {from, to, kind, length_m}
var _adj := {}         # id -> Array[[neighbour, length_m]]

var _mm: MultiMesh
var _blend := 0.0  # 0 = presentation metres, 1 = true metres

# the aisle graph, and the dock-apron highlight, as blendable line meshes
var _graph_mesh: ArrayMesh
var _graph_v_pres := PackedVector3Array()
var _graph_v_true := PackedVector3Array()
var _graph_v_col := PackedColorArray()
var _fan_mesh: ArrayMesh
var _fan_v_pres := PackedVector3Array()
var _fan_v_true := PackedVector3Array()
var _fan_v_col := PackedColorArray()
var _fan_root: Node3D
var _fan_mm: MultiMesh
var _fan_pts_pres := PackedVector3Array()
var _fan_pts_true := PackedVector3Array()

## When the tour owns the camera, the orbit controls must not fight it.
var interactive_camera := true

# camera orbit state
var _orbit_yaw := 0.6
var _orbit_pitch := -0.5
var _orbit_dist := 90.0
var _orbit_target := Vector3.ZERO
var _dragging := false

@onready var _camera: Camera3D = $Camera3D
@onready var _hud: Label = $HUD/Label


func _ready() -> void:
	var base := ProjectSettings.globalize_path("res://")
	var slots_path := base.path_join(slots_relative_path % site_id)
	var graph_path := base.path_join(graph_relative_path % site_id)
	var manifest_path := base.path_join(manifest_relative_path % site_id)
	var true_site := site_id + truescale_suffix
	var true_slots_path := base.path_join(slots_relative_path % true_site)
	var true_graph_path := base.path_join(graph_relative_path % true_site)
	var true_manifest_path := base.path_join(manifest_relative_path % true_site)

	_manifest = _load_json(manifest_path)
	_manifest_true = _load_json(true_manifest_path)
	_params = _load_json(base.path_join(params_relative_path))

	_slots = _load_slots(slots_path)
	if _slots.is_empty():
		_fail("No slots loaded from %s\n\nRun the generator first:\n  python tools/generate_site.py params/site-01.json" % slots_path)
		return

	# The true end of the deflation tween. Prefer the generator's true-scale
	# variant so that directory is actually exercised; fall back to the x/y/z
	# columns of this site's own master, which carry the same values, if it is
	# absent. Either way the numbers are READ, never computed by dividing out
	# the presentation factors — dividing would make the tour's honesty beat
	# depend on the renderer agreeing with the generator about arithmetic.
	_truescale_loaded = _load_truescale(true_slots_path)

	_compute_bounds()
	_build_racks()
	var edge_count := _build_paths(graph_path, true_graph_path)
	_build_apron_highlight()
	set_scale_blend(0.0 if USE_PRESENTATION else 1.0)
	_frame_camera()

	refresh_hud()
	# edge_count is returned for the caller's benefit and asserted against the
	# accessor here, because two counts of the same thing that can disagree are
	# exactly the shape of bug this project keeps finding.
	assert(edge_count == _edges.size())

	loaded = true
	site_loaded.emit()


## --------------------------------------------------------------- loading

func _load_json(path: String) -> Dictionary:
	var f := FileAccess.open(path, FileAccess.READ)
	if f == null:
		push_warning("cannot open %s (err %d)" % [path, FileAccess.get_open_error()])
		return {}
	var parsed = JSON.parse_string(f.get_as_text())
	f.close()
	if typeof(parsed) != TYPE_DICTIONARY:
		push_warning("%s did not parse as a JSON object" % path)
		return {}
	return parsed


func _load_slots(path: String) -> Array[Dictionary]:
	var out: Array[Dictionary] = []
	var f := FileAccess.open(path, FileAccess.READ)
	if f == null:
		push_error("cannot open %s (err %d)" % [path, FileAccess.get_open_error()])
		return out

	var header := f.get_csv_line()
	var col := {}
	for i in header.size():
		col[header[i].strip_edges()] = i

	for required in ["slot_id", "floor", "x", "y", "z", "px", "py", "pz"]:
		if not col.has(required):
			push_error("slots.csv missing column '%s'" % required)
			return out

	while not f.eof_reached():
		var row := f.get_csv_line()
		if row.size() < header.size():
			continue  # trailing newline
		out.append({
			"slot_id": row[col["slot_id"]],
			"floor": int(row[col["floor"]]),
			"aisle": int(row[col["aisle"]]) if col.has("aisle") else 0,
			"side": row[col["side"]] if col.has("side") else "",
			"pick_face": col.has("pick_face") and row[col["pick_face"]] == "1",
			# Godot is Y-up and the generator emits Z-up, so (px, pz, py).
			"pos": Vector3(float(row[col["px"]]), float(row[col["pz"]]), float(row[col["py"]])),
			# The fallback true position, from this same row's true columns.
			"pos_true": Vector3(float(row[col["x"]]), float(row[col["z"]]), float(row[col["y"]])),
		})
	f.close()
	return out


## Loads out/<site>-truescale/slots.csv and uses its px/py/pz as the true end
## of the deflation. Returns false if the variant is missing, in which case the
## x/y/z fallback already loaded stands.
##
## The row-for-row comparison is the point as much as the load is: it is the
## only thing in this project that checks the two emitted variants against each
## other, and the tour reports its result rather than claiming agreement.
func _load_truescale(path: String) -> bool:
	var f := FileAccess.open(path, FileAccess.READ)
	if f == null:
		push_warning("no true-scale variant at %s — deflation will use the x/y/z columns of the presentation master" % path)
		return false

	var header := f.get_csv_line()
	var col := {}
	for i in header.size():
		col[header[i].strip_edges()] = i
	for required in ["slot_id", "px", "py", "pz"]:
		if not col.has(required):
			push_warning("true-scale slots.csv missing column '%s'" % required)
			f.close()
			return false

	var by_id := {}
	while not f.eof_reached():
		var row := f.get_csv_line()
		if row.size() < header.size():
			continue
		by_id[row[col["slot_id"]]] = Vector3(
			float(row[col["px"]]), float(row[col["pz"]]), float(row[col["py"]]))
	f.close()

	for s in _slots:
		var id: String = s["slot_id"]
		if not by_id.has(id):
			continue
		_truescale_rows_checked += 1
		var v: Vector3 = by_id[id]
		# 0.5 mm: the generator rounds its output to the millimetre, so an
		# exact float compare would report drift that is only formatting.
		if v.distance_to(s["pos_true"]) <= 0.0005:
			_truescale_rows_agreed += 1
		s["pos_true"] = v
	return true


func _compute_bounds() -> void:
	_pos_pres.resize(_slots.size())
	_pos_true.resize(_slots.size())
	for i in _slots.size():
		var p: Vector3 = _slots[i]["pos"]
		var t: Vector3 = _slots[i]["pos_true"]
		_pos_pres[i] = p
		_pos_true[i] = t
		_bounds_min = _bounds_min.min(p)
		_bounds_max = _bounds_max.max(p)
		_bounds_min_true = _bounds_min_true.min(t)
		_bounds_max_true = _bounds_max_true.max(t)
	_orbit_target = (_bounds_min + _bounds_max) * 0.5


## -------------------------------------------------------------- geometry

func _build_racks() -> void:
	# One MultiMesh for every pallet position. Individual nodes would be one
	# draw call each and a visibly slower editor; this is one.
	var mesh := BoxMesh.new()
	mesh.size = Vector3(1.1, 0.18, 0.95)  # a pallet slab, not the pallet

	var mat := StandardMaterial3D.new()
	mat.vertex_color_use_as_albedo = true
	mat.roughness = 0.85
	mesh.material = mat

	var mm := MultiMesh.new()
	mm.transform_format = MultiMesh.TRANSFORM_3D
	mm.use_colors = true
	mm.mesh = mesh
	mm.instance_count = _slots.size()

	var floor_hue := {1: Color(0.38, 0.62, 0.86), 2: Color(0.45, 0.78, 0.60), 3: Color(0.88, 0.70, 0.38)}

	for i in _slots.size():
		var s: Dictionary = _slots[i]
		var c: Color = floor_hue.get(s["floor"], Color(0.7, 0.7, 0.7))
		if s["pick_face"]:
			c = c.lightened(0.25)
		mm.set_instance_color(i, c)

	var mmi := MultiMeshInstance3D.new()
	mmi.name = "Slots"
	mmi.multimesh = mm
	add_child(mmi)
	_mm = mm  # set_scale_blend() writes the transforms


func _build_paths(path: String, true_path: String) -> int:
	var parsed := _load_json(path)
	if parsed.is_empty():
		push_warning("no aisle graph at %s — paths not drawn" % path)
		return 0
	var parsed_true := _load_json(true_path)

	for n in parsed.get("nodes", []):
		_nodes_pres[n["id"]] = Vector3(float(n["px"]), float(n["pz"]), float(n["py"]))
		_nodes_true[n["id"]] = Vector3(float(n["x"]), float(n["z"]), float(n["y"]))
		_node_kind[n["id"]] = String(n.get("kind", ""))
	# Same preference as the slots: the generator's true-scale variant wins
	# over the x/y/z columns when it is present.
	for n in parsed_true.get("nodes", []):
		if _nodes_true.has(n["id"]):
			_nodes_true[n["id"]] = Vector3(float(n["px"]), float(n["pz"]), float(n["py"]))

	for e in parsed.get("edges", []):
		if not (_nodes_pres.has(e["from"]) and _nodes_pres.has(e["to"])):
			continue
		_edges.append({
			"from": String(e["from"]),
			"to": String(e["to"]),
			"kind": String(e.get("kind", "")),
			# TRUE metres. This is the only length the tour is allowed to
			# quote, and it comes from the generator, never from a scene
			# position — see the header and docs/showcase-options.md §7.
			"length_m": float(e.get("length_m", 0.0)),
		})
		# Lift edges read differently from floor travel; colour says which.
		var c := Color(0.95, 0.45, 0.35) if String(e.get("kind", "")) == "vrc_lift" \
			else Color(0.35, 0.45, 0.55)
		_graph_v_pres.append(_nodes_pres[e["from"]])
		_graph_v_pres.append(_nodes_pres[e["to"]])
		_graph_v_true.append(_nodes_true[e["from"]])
		_graph_v_true.append(_nodes_true[e["to"]])
		_graph_v_col.append(c)
		_graph_v_col.append(c)

	_build_adjacency()

	_graph_mesh = ArrayMesh.new()
	var mi := MeshInstance3D.new()
	mi.name = "AisleGraph"
	mi.mesh = _graph_mesh
	add_child(mi)
	return _edges.size()


## The dock-apron fan, drawn from the same edge list. The six-of-eight
## convergence is not asserted anywhere in this function: the modal cross node
## is found by counting, and the colour split follows the count. If a future
## parameter change spreads the doors, this highlight spreads with them and the
## caption stops claiming a fan.
func _build_apron_highlight() -> void:
	var facts := apron_fan_facts()
	if facts.is_empty():
		return
	var modal: String = facts["modal_node"]
	var pts := {}

	for e in _edges:
		if e["kind"] != "apron":
			continue
		# hot for the edges that converge, cool for the ones that do not
		var c := Color(1.0, 0.55, 0.15) if e["to"] == modal or e["from"] == modal \
			else Color(0.45, 0.75, 1.0)
		_fan_v_pres.append(_nodes_pres[e["from"]])
		_fan_v_pres.append(_nodes_pres[e["to"]])
		_fan_v_true.append(_nodes_true[e["from"]])
		_fan_v_true.append(_nodes_true[e["to"]])
		_fan_v_col.append(c)
		_fan_v_col.append(c)
		pts[e["from"]] = true
		pts[e["to"]] = true

	_fan_root = Node3D.new()
	_fan_root.name = "ApronFan"
	_fan_root.visible = false
	add_child(_fan_root)

	_fan_mesh = ArrayMesh.new()
	var mi := MeshInstance3D.new()
	mi.name = "FanEdges"
	mi.mesh = _fan_mesh
	_fan_root.add_child(mi)

	# Markers at the apron endpoints. One-pixel lines from eight doors do not
	# read as a fan; a cube at each end of them does. The positions are node
	# positions, so this is still generated geometry and nothing else.
	var marker := BoxMesh.new()
	marker.size = Vector3(1.1, 1.1, 1.1)
	var mat := StandardMaterial3D.new()
	mat.shading_mode = BaseMaterial3D.SHADING_MODE_UNSHADED
	mat.vertex_color_use_as_albedo = true
	marker.material = mat

	_fan_mm = MultiMesh.new()
	_fan_mm.transform_format = MultiMesh.TRANSFORM_3D
	_fan_mm.use_colors = true
	_fan_mm.mesh = marker
	_fan_mm.instance_count = pts.size()

	var i := 0
	for id in pts.keys():
		_fan_pts_pres.append(_nodes_pres[id])
		_fan_pts_true.append(_nodes_true[id])
		_fan_mm.set_instance_color(i, Color(1.0, 0.75, 0.3) if id == modal else Color(0.6, 0.85, 1.0))
		i += 1

	var mmi := MultiMeshInstance3D.new()
	mmi.name = "FanNodes"
	mmi.multimesh = _fan_mm
	_fan_root.add_child(mmi)


func _blend_line_mesh(mesh: ArrayMesh, pres: PackedVector3Array, tru: PackedVector3Array,
		cols: PackedColorArray, t: float) -> void:
	if mesh == null or pres.is_empty():
		return
	var verts := PackedVector3Array()
	verts.resize(pres.size())
	for i in pres.size():
		verts[i] = pres[i].lerp(tru[i], t)
	var arrays := []
	arrays.resize(Mesh.ARRAY_MAX)
	arrays[Mesh.ARRAY_VERTEX] = verts
	arrays[Mesh.ARRAY_COLOR] = cols
	mesh.clear_surfaces()
	mesh.add_surface_from_arrays(Mesh.PRIMITIVE_LINES, arrays)
	var mat := StandardMaterial3D.new()
	mat.shading_mode = BaseMaterial3D.SHADING_MODE_UNSHADED
	mat.vertex_color_use_as_albedo = true
	mesh.surface_set_material(0, mat)


## ------------------------------------------------------- the scale blend

## t = 0 draws presentation metres, t = 1 draws true metres. Everything in the
## scene moves together because everything is driven off the same two arrays
## that were read from disk.
##
## Walking 1,728 instances per frame is deliberate rather than optimal. The
## fast path is to write a packed buffer into MultiMesh.buffer, which is also
## the path where an off-by-one in the 12-float stride silently puts a pallet
## in the wrong aisle. At this instance count the obvious loop costs about a
## millisecond and cannot be wrong in a way nobody notices.
func set_scale_blend(t: float) -> void:
	_blend = clampf(t, 0.0, 1.0)
	if _mm != null:
		for i in _pos_pres.size():
			_mm.set_instance_transform(i, Transform3D(Basis.IDENTITY, _pos_pres[i].lerp(_pos_true[i], _blend)))
	_blend_line_mesh(_graph_mesh, _graph_v_pres, _graph_v_true, _graph_v_col, _blend)
	_blend_line_mesh(_fan_mesh, _fan_v_pres, _fan_v_true, _fan_v_col, _blend)
	if _fan_mm != null:
		for i in _fan_pts_pres.size():
			_fan_mm.set_instance_transform(i, Transform3D(Basis.IDENTITY, _fan_pts_pres[i].lerp(_fan_pts_true[i], _blend)))


func scale_blend() -> float:
	return _blend


func set_fan_visible(v: bool) -> void:
	if _fan_root != null:
		_fan_root.visible = v


## -------------------------------------------- what the captions may read
##
## Everything below exists so that a caption can be assembled from a value
## rather than typed. A caption that says "1,728 slots" calls slot_count(),
## which is the length of the array the CSV rows were parsed into. If the
## parameters change and the generator emits a different number of rows, the
## caption changes with it and cannot be left behind.

func manifest() -> Dictionary:
	return _manifest


func manifest_truescale() -> Dictionary:
	return _manifest_true


func slot_count() -> int:
	return _slots.size()


func node_count() -> int:
	return _nodes_pres.size()


func edge_count() -> int:
	return _edges.size()


## Counted from the rows, not read from the manifest, so a caption that says
## "two floors" is saying something about the geometry actually on screen.
func floor_counts() -> Dictionary:
	var out := {}
	for s in _slots:
		out[s["floor"]] = int(out.get(s["floor"], 0)) + 1
	return out


func pick_face_count() -> int:
	var n := 0
	for s in _slots:
		if s["pick_face"]:
			n += 1
	return n


func edge_kind_counts() -> Dictionary:
	var out := {}
	for e in _edges:
		out[e["kind"]] = int(out.get(e["kind"], 0)) + 1
	return out


## Every parameter whose declared basis is an assumption. HANDOFF.md says 14.
## Counting says otherwise, which is the entire reason this is counted: the
## caveat beat quotes this number and must not inherit a stale one.
func assumption_count() -> int:
	return _count_assumptions(_params, "")


func _count_assumptions(o, key: String) -> int:
	var n := 0
	if o is Dictionary:
		for k in o.keys():
			n += _count_assumptions(o[k], String(k))
	elif o is Array:
		# _comment blocks are prose *about* assumptions, not declarations of
		# one; counting them would inflate the figure.
		if key != "_comment":
			for v in o:
				n += _count_assumptions(v, key)
	elif o is String:
		if key.ends_with("_basis") and o.contains("ASSUMPTION"):
			n = 1
	return n


## Finds the cross node that the most dock aprons attach to, by counting.
## Returns {} if there are no apron edges at all.
func apron_fan_facts() -> Dictionary:
	var tally := {}
	var total := 0
	var length_m := 0.0
	var attach := {}  # dock id -> cross id
	for e in _edges:
		if e["kind"] != "apron":
			continue
		total += 1
		length_m = maxf(length_m, e["length_m"])
		# The dock end is whichever endpoint the generator marked 'dock'.
		var dock_end: String = e["from"] if _node_kind.get(e["from"], "") == "dock" else e["to"]
		var cross_end: String = e["to"] if dock_end == e["from"] else e["from"]
		attach[dock_end] = cross_end
		tally[cross_end] = int(tally.get(cross_end, 0)) + 1
	if total == 0:
		return {}
	var modal := ""
	var modal_n := 0
	for k in tally.keys():
		if int(tally[k]) > modal_n:
			modal_n = int(tally[k])
			modal = String(k)
	return {
		"total": total,
		"modal_node": modal,
		"modal_count": modal_n,
		"distinct_nodes": tally.size(),
		"length_m": length_m,
		"attach": attach,
	}


## Dijkstra over length_m — TRUE metres from the generator. This exists so the
## tour can say which lift is nearer without the renderer ever subtracting two
## scene positions, which in presentation space would be wrong by 2.2x on one
## axis and 3x on another, and wrong in a direction nobody can intuit.
## Returns -1.0 when there is no path.
func shortest_length_m(from_id: String, to_id: String) -> float:
	if not (_adj.has(from_id) and _adj.has(to_id)):
		return -1.0
	var dist := {from_id: 0.0}
	var done := {}
	while true:
		var cur := ""
		var best := INF
		for k in dist.keys():
			if not done.has(k) and float(dist[k]) < best:
				best = float(dist[k])
				cur = String(k)
		if cur == "":
			break
		if cur == to_id:
			return float(dist[cur])
		done[cur] = true
		for pair in _adj[cur]:
			var nb: String = pair[0]
			var nd: float = best + float(pair[1])
			if not dist.has(nb) or nd < float(dist[nb]):
				dist[nb] = nd
	return -1.0


func _build_adjacency() -> void:
	for e in _edges:
		if not _adj.has(e["from"]):
			_adj[e["from"]] = []
		if not _adj.has(e["to"]):
			_adj[e["to"]] = []
		_adj[e["from"]].append([e["to"], e["length_m"]])
		_adj[e["to"]].append([e["from"], e["length_m"]])


## Nodes of a given generator kind, e.g. "vrc", "dock", "cross".
func nodes_of_kind(kind: String) -> Array:
	var out := []
	for id in _node_kind.keys():
		if _node_kind[id] == kind:
			out.append(String(id))
	out.sort()
	return out


func has_node_id(id: String) -> bool:
	return _nodes_pres.has(id)


## A node position at a given blend, so a camera anchor can be resolved from a
## path-node id rather than typed as a world coordinate.
func node_pos(id: String, t: float = -1.0) -> Vector3:
	var b := _blend if t < 0.0 else clampf(t, 0.0, 1.0)
	if not _nodes_pres.has(id):
		return Vector3.ZERO
	return (_nodes_pres[id] as Vector3).lerp(_nodes_true[id] as Vector3, b)


func bounds(t: float = -1.0) -> AABB:
	var b := _blend if t < 0.0 else clampf(t, 0.0, 1.0)
	var lo := _bounds_min.lerp(_bounds_min_true, b)
	var hi := _bounds_max.lerp(_bounds_max_true, b)
	return AABB(lo, hi - lo)


func truescale_agreement() -> Dictionary:
	return {
		"variant_loaded": _truescale_loaded,
		"checked": _truescale_rows_checked,
		"agreed": _truescale_rows_agreed,
	}


## ---------------------------------------------------- generated strings

## THE WATERMARK IS GENERATED. It used to be the literal
## "PRESENTATION SCALE — not to scale", and viz/README.md carried a typed 2.5x
## that had already drifted from the measured 2.19x when the site went from
## three floors to two. The one string in this project whose entire job is
## honesty about scale is the worst possible thing to hardcode, so this builds
## it out of manifest.json every time the scene opens. If the generator's
## exaggeration changes, this sentence changes with it, or it does not appear.
func watermark_text() -> String:
	if _manifest.is_empty():
		return "SCALE UNKNOWN — manifest.json not found, so this frame carries no scale claim at all"
	var factors: Dictionary = _manifest.get("presentation_factors", {})
	var applied: bool = bool(_manifest.get("presentation_applied", false))
	var true_z := float((_manifest.get("extent_true_m", {}) as Dictionary).get("z", 0.0))
	var pres_z := float(_manifest.get("extent_presentation_z_m", true_z))
	var ratio := (pres_z / true_z) if true_z > 0.0 else 0.0
	var drawn_z := lerpf(pres_z, true_z, _blend)

	if not applied:
		return "TRUE SCALE — %.1f m overall height, 1:1, no exaggeration applied" % true_z

	# At blend 1 the scene is literally drawing the true positions, so the
	# watermark must stop claiming exaggeration. It is a statement about the
	# frame in front of you, not about the file on disk.
	if _blend >= 0.999:
		return "TRUE SCALE — drawing %.1f m overall height; the %.2fx presentation exaggeration is off" % [true_z, ratio]
	return "PRESENTATION SCALE — overall height %.2fx (%.1f m drawn / %.1f m true); floor separation %sx, aisle %sx%s" % [
		ratio, drawn_z, true_z,
		_trim(float(factors.get("vertical", 1.0))),
		_trim(float(factors.get("aisle", 1.0))),
		"" if _blend <= 0.001 else " — deflating, %.0f%% removed" % (_blend * 100.0),
	]


func _trim(v: float) -> String:
	return String.num(v, 2).rstrip("0").rstrip(".")


## The corner block. param_sha256_12 is in manifest.json and nothing in this
## project read it until now; it is what makes a captured frame auditable
## against the parameters it was generated from.
func provenance_stamp() -> String:
	var h := String(_manifest.get("param_sha256_12", "?"))
	var ht := String(_manifest_true.get("param_sha256_12", "?"))
	var agree := truescale_agreement()
	var s := "param_sha256_12 %s · slots %s · nodes %d · edges %d" % [
		h, commas(_slots.size()), _nodes_pres.size(), _edges.size()]
	if not bool(agree["variant_loaded"]):
		return s + "\ntrue-scale variant ABSENT — deflation uses the x/y/z columns of this master"
	s += "\ntrue-scale variant %s · %s/%s rows identical to this master's x/y/z" % [
		ht, commas(int(agree["agreed"])), commas(int(agree["checked"]))]
	if h != ht:
		# Do not hide this. §6 of docs/showcase-options.md asks the tour to be
		# the first consumer of the hash; being the first consumer means
		# reporting what it finds, including when it is inconvenient.
		s += "\nHASH MISMATCH: the two variants were generated from different parameter revisions,"
		s += " so the geometry was compared row for row instead of trusted — result above."
	return s


func commas(n: int) -> String:
	var s := str(absi(n))
	var out := ""
	var c := 0
	for i in range(s.length() - 1, -1, -1):
		out = s[i] + out
		c += 1
		if c % 3 == 0 and i > 0:
			out = "," + out
	return ("-" if n < 0 else "") + out


## Rebuilt rather than cached, because the watermark is a function of the
## current blend and the tour moves the blend.
func refresh_hud() -> void:
	if _hud == null:
		return
	_hud.text = "%s — %s slots, %d path edges, %d nodes\n%s\n%s\nLMB drag orbit · wheel zoom · F reframe · SPACE tour" % [
		site_id, commas(_slots.size()), _edges.size(), _nodes_pres.size(),
		watermark_text(), provenance_stamp(),
	]


## ---------------------------------------------------------------- camera

func _frame_camera() -> void:
	var b := bounds()
	_orbit_target = b.get_center()
	_orbit_dist = maxf(b.size.length() * 0.9, 20.0)
	_update_camera()


func _update_camera() -> void:
	var offset := Vector3(
		cos(_orbit_pitch) * sin(_orbit_yaw),
		-sin(_orbit_pitch),
		cos(_orbit_pitch) * cos(_orbit_yaw)) * _orbit_dist
	_camera.position = _orbit_target + offset
	_camera.look_at(_orbit_target, Vector3.UP)


func _unhandled_input(event: InputEvent) -> void:
	# While the tour drives the camera, the orbit controls must not fight it.
	if not interactive_camera:
		return
	if event is InputEventMouseButton:
		if event.button_index == MOUSE_BUTTON_LEFT:
			_dragging = event.pressed
		elif event.button_index == MOUSE_BUTTON_WHEEL_UP and event.pressed:
			_orbit_dist = maxf(_orbit_dist * 0.88, 2.0)
			_update_camera()
		elif event.button_index == MOUSE_BUTTON_WHEEL_DOWN and event.pressed:
			_orbit_dist = minf(_orbit_dist * 1.14, 100000.0)
			_update_camera()
	elif event is InputEventMouseMotion and _dragging:
		_orbit_yaw -= event.relative.x * 0.006
		_orbit_pitch = clampf(_orbit_pitch - event.relative.y * 0.006, -1.5, 1.5)
		_update_camera()
	elif event is InputEventKey and event.pressed and event.keycode == KEY_F:
		_frame_camera()


func _fail(msg: String) -> void:
	push_error(msg)
	if _hud:
		_hud.text = msg
