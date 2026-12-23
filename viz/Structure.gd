extends RefCounted
class_name Structure
##
## Builds the things that make the slot master read as a BUILDING rather than
## as slabs floating in a void: floor decks, rack uprights, load beams, a
## ground plane and a scale reference.
##
## WHY THIS EXISTS. Until now the renderer drew only pallet positions. That is
## faithful to the data and unreadable as a picture - a viewer sees floating
## tiles and cannot tell a warehouse from a bar chart. The project's own viz
## README listed rack structure as absent and noted it is "derivable from the
## same bay arithmetic", which is exactly the point: none of this is
## hand-modelled. Every upright, beam and deck below is computed from the slot
## rows the database already holds, so the architecture rule still holds - if
## a slot is not in the data, nothing here draws it.
##
## COORDINATES. The generator is Z-up and Godot is Y-up, so a slot's position
## arrives already mapped as (px, pz, py). In this file therefore:
##   Godot X  = along the bays
##   Godot Y  = height, through the levels and floors
##   Godot Z  = across the aisle, through the rack depth
##
## PRESENTATION. Everything is built in the same exaggerated space the slabs
## occupy, so the structure stays registered with them. It does NOT currently
## follow the tour's deflation blend; rebuild on blend change if that matters.

const UPRIGHT_W := 0.10          # steel post, square section
const BEAM_H := 0.12             # load beam depth
const DECK_T := 0.35             # mezzanine deck thickness
const BAY_GAP := 0.1             # the upright sits in the gap between bays


static func build(parent: Node3D, slots: Array, factors: Dictionary) -> Dictionary:
	if slots.is_empty():
		return {}

	var vert: float = float(factors.get("vertical", 1.0))
	var aisle: float = float(factors.get("aisle", 1.0))

	# ---- group the slots into rack faces -------------------------------
	# A face is one (floor, aisle module, side). Within a face the bays run
	# along X and the levels up Y, which is all the geometry needs.
	var faces := {}
	var floor_min_y := {}
	var min_x := INF
	var max_x := -INF
	var min_z := INF
	var max_z := -INF

	for s in slots:
		var key := "%d|%d|%s" % [s["floor"], s["aisle"], s["side"]]
		if not faces.has(key):
			faces[key] = {"floor": s["floor"], "xs": {}, "ys": {}, "z": 0.0, "bays": {}}
		var f: Dictionary = faces[key]
		var p: Vector3 = s["pos"]
		f["xs"][p.x] = true
		f["ys"][p.y] = true
		f["z"] = p.z
		# Bay number groups the two positions that share one bay, which is
		# where an upright physically goes.
		var bay: int = int(s.get("bay", 0))
		if not f["bays"].has(bay):
			f["bays"][bay] = [INF, -INF]
		var span: Array = f["bays"][bay]
		span[0] = minf(span[0], p.x)
		span[1] = maxf(span[1], p.x)
		f["bays"][bay] = span

		var fl: int = s["floor"]
		floor_min_y[fl] = minf(floor_min_y.get(fl, INF), p.y)
		min_x = minf(min_x, p.x); max_x = maxf(max_x, p.x)
		min_z = minf(min_z, p.z); max_z = maxf(max_z, p.z)

	# ---- materials ------------------------------------------------------
	# Racking reads as painted steel and the decks as concrete, so the pallet
	# slabs stay the brightest thing in frame. Goods should out-read structure.
	var steel := StandardMaterial3D.new()
	steel.albedo_color = Color(0.46, 0.49, 0.55)
	steel.roughness = 0.55
	steel.metallic = 0.35

	var beam_mat := StandardMaterial3D.new()
	beam_mat.albedo_color = Color(0.58, 0.42, 0.26)   # the orange of rack beams
	beam_mat.roughness = 0.6
	beam_mat.metallic = 0.2

	var deck_mat := StandardMaterial3D.new()
	deck_mat.albedo_color = Color(0.30, 0.32, 0.35)
	deck_mat.roughness = 0.95

	# ---- uprights -------------------------------------------------------
	var upright_xf: Array[Transform3D] = []
	var beam_xf: Array[Transform3D] = []

	for key in faces:
		var f: Dictionary = faces[key]
		var ys: Array = f["ys"].keys(); ys.sort()
		var fl: int = f["floor"]
		var base_y: float = floor_min_y[fl] - 0.6 * vert
		var top_y: float = float(ys[ys.size() - 1]) + 1.1 * vert
		var depth: float = 1.0 * aisle * 0.5 + 0.6

		# One upright at each bay boundary, derived from the bay field.
		var bay_keys: Array = f["bays"].keys(); bay_keys.sort()
		var edges := {}
		for b in bay_keys:
			var span: Array = f["bays"][b]
			edges[float(span[0]) - 0.6 - BAY_GAP] = true
			edges[float(span[1]) + 0.6 + BAY_GAP] = true
		for ex in edges.keys():
			var h: float = top_y - base_y
			var t := Transform3D(
				Basis.IDENTITY.scaled(Vector3(UPRIGHT_W, h, UPRIGHT_W)),
				Vector3(float(ex), base_y + h * 0.5, f["z"]))
			upright_xf.append(t)
			# Rear post, one rack depth back, so the frame reads as a frame.
			var t2 := Transform3D(
				Basis.IDENTITY.scaled(Vector3(UPRIGHT_W, h, UPRIGHT_W)),
				Vector3(float(ex), base_y + h * 0.5, f["z"] + depth * 0.55))
			upright_xf.append(t2)

		# A load beam under every level, running the length of the face.
		var x0: float = min(edges.keys()) if edges.size() > 0 else 0.0
		var x1: float = max(edges.keys()) if edges.size() > 0 else 0.0
		for y in ys:
			var span_x: float = x1 - x0
			var by: float = float(y) - 0.18
			beam_xf.append(Transform3D(
				Basis.IDENTITY.scaled(Vector3(span_x, BEAM_H, 0.08)),
				Vector3((x0 + x1) * 0.5, by, f["z"] - 0.42)))
			beam_xf.append(Transform3D(
				Basis.IDENTITY.scaled(Vector3(span_x, BEAM_H, 0.08)),
				Vector3((x0 + x1) * 0.5, by, f["z"] + 0.42)))

	parent.add_child(_multi("RackUprights", upright_xf, steel))
	parent.add_child(_multi("RackBeams", beam_xf, beam_mat))

	# ---- floor decks ----------------------------------------------------
	# One slab per floor. The ground floor gets a larger one that also carries
	# the dock apron and staging, so the paths are not drawn over nothing.
	var pad_x := 6.0
	var pad_z := 10.0 * aisle * 0.4 + 4.0
	var floors: Array = floor_min_y.keys(); floors.sort()
	for fl in floors:
		var y: float = floor_min_y[fl] - 0.6 * vert - DECK_T * 0.5
		var is_ground: bool = fl == floors[0]
		var w: float = (max_x - min_x) + pad_x * 2.0 + (18.0 if is_ground else 0.0)
		var d: float = (max_z - min_z) + pad_z * 2.0
		var cx: float = (min_x + max_x) * 0.5 - (9.0 if is_ground else 0.0)
		var deck := MeshInstance3D.new()
		deck.name = "FloorDeck%d" % fl
		var bm := BoxMesh.new()
		bm.size = Vector3(w, DECK_T, d)
		bm.material = deck_mat
		deck.mesh = bm
		deck.position = Vector3(cx, y, (min_z + max_z) * 0.5)
		parent.add_child(deck)

	# ---- ground ---------------------------------------------------------
	var ground := MeshInstance3D.new()
	ground.name = "Ground"
	var gm := PlaneMesh.new()
	gm.size = Vector2((max_x - min_x) * 3.0, (max_z - min_z) * 4.0)
	var gmat := StandardMaterial3D.new()
	gmat.albedo_color = Color(0.14, 0.15, 0.17)
	gmat.roughness = 1.0
	gm.material = gmat
	ground.mesh = gm
	ground.position = Vector3((min_x + max_x) * 0.5 - 8.0,
		floor_min_y[floors[0]] - 0.6 * vert - DECK_T - 0.02,
		(min_z + max_z) * 0.5)
	parent.add_child(ground)

	# ---- scale reference -------------------------------------------------
	# A 1.75 m person and a 1.2 x 1.0 m pallet, transformed by the SAME
	# presentation factors as everything else so they stay comparable rather
	# than quietly honest in a dishonest scene.
	var ref := Node3D.new()
	ref.name = "ScaleReference"
	var gy: float = floor_min_y[floors[0]] - 0.6 * vert
	var rx: float = min_x - 4.0
	var rz: float = min_z - 3.0

	var person := MeshInstance3D.new()
	var pm := CapsuleMesh.new()
	pm.radius = 0.25
	pm.height = 1.75 * vert
	var pmat := StandardMaterial3D.new()
	pmat.albedo_color = Color(0.92, 0.76, 0.32)
	pmat.roughness = 0.8
	pm.material = pmat
	person.mesh = pm
	person.position = Vector3(rx, gy + 1.75 * vert * 0.5, rz)
	ref.add_child(person)

	var pallet := MeshInstance3D.new()
	var plm := BoxMesh.new()
	plm.size = Vector3(1.2, 0.15 * vert, 1.0)
	var plmat := StandardMaterial3D.new()
	plmat.albedo_color = Color(0.72, 0.55, 0.33)
	plmat.roughness = 0.9
	plm.material = plmat
	pallet.mesh = plm
	pallet.position = Vector3(rx + 1.8, gy + 0.075 * vert, rz)
	ref.add_child(pallet)
	parent.add_child(ref)

	return {
		"faces": faces.size(),
		"uprights": upright_xf.size(),
		"beams": beam_xf.size(),
		"decks": floors.size(),
	}


static func _multi(nm: String, xf: Array[Transform3D], mat: Material) -> MultiMeshInstance3D:
	# A unit cube scaled per instance. One draw call for a few hundred posts.
	var bm := BoxMesh.new()
	bm.size = Vector3.ONE
	bm.material = mat
	var mm := MultiMesh.new()
	mm.transform_format = MultiMesh.TRANSFORM_3D
	mm.mesh = bm
	mm.instance_count = xf.size()
	for i in xf.size():
		mm.set_instance_transform(i, xf[i])
	var mmi := MultiMeshInstance3D.new()
	mmi.name = nm
	mmi.multimesh = mm
	mmi.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_ON
	return mmi
