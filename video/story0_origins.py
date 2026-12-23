"""
archipelago STORY cut -- part 0: where the materials come from (270 frames = 9 s @ 30 fps).

Three raw materials start on three islands -- mined on Cypress, drilled on Sinclair, farmed on San Juan --
each becomes a crate in its own colour, and a boat brings each one along its real leg to FID-01.
Islands, sites and the legs are read from out/network/geography.json; the source icons are abstract.

  blender -b --python video/story0_origins.py [-- frames=1,120,270]
"""
import bpy, bmesh, json, math, os, sys, time
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import story_common as SC_
from mathutils import Vector

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
GEO = os.path.join(ROOT, "out", "network", "geography.json")
FRAMES_DIR = os.path.join(ROOT, "video", "frames", "story0")
BLEND = os.path.join(ROOT, "video", "story0.blend")
ONLY = SC_.parse_frames(sys.argv)

# ---- palette (STYLE.md, linear RGB) -------------------------------------------------------
BG      = (0.004, 0.007, 0.011)
LAND    = (0.018, 0.031, 0.043)
EDGE    = (0.044, 0.073, 0.095)
INK     = (0.79, 0.84, 0.89)
ACCENT  = (0.07, 0.45, 0.80)
STATE   = (0.20, 0.38, 1.00)
COUNTY  = (0.07, 0.60, 0.32)
CHARTER = (0.88, 0.41, 0.10)
MODE_COL = {"state_ferry": STATE, "county_ferry": COUNTY, "charter_boat": CHARTER}
HAZE = tuple(0.7 * e + 0.3 * b for e, b in zip(EDGE, BG))   # blend of two palette tokens

# ---- projection ---------------------------------------------------------------------------
LAT0, LON0 = 48.58, -122.84
KX = math.cos(math.radians(LAT0)) * 111.32
KY = 110.57
def P(lat, lon):
    return ((lon - LON0) * KX, (lat - LAT0) * KY)

FPS, F0, F1 = 30, 1, 270
LAND_T = 0.08          # island thickness (km)
Z_ROUTE = 0.12
Z_DOT = 0.12
Z_VESSEL = 0.16

# ---- scene reset --------------------------------------------------------------------------
bpy.ops.wm.read_factory_settings(use_empty=True)
sc = bpy.context.scene
sc.name = "story0"
sc.render.engine = "BLENDER_EEVEE"
sc.render.resolution_x, sc.render.resolution_y, sc.render.resolution_percentage = 1920, 1080, 100
sc.render.fps = FPS
sc.frame_start, sc.frame_end = F0, F1
sc.render.image_settings.file_format = "PNG"
sc.render.image_settings.color_mode = "RGB"
sc.render.image_settings.color_depth = "8"
sc.render.use_file_extension = True
sc.render.filepath = FRAMES_DIR + os.sep
sc.render.film_transparent = False
sc.eevee.taa_render_samples = 64
sc.eevee.use_shadows = False
sc.eevee.use_raytracing = False
sc.view_settings.view_transform = "Standard"
sc.view_settings.look = "None"
sc.view_settings.exposure = 0.0
sc.view_settings.gamma = 1.0

coll = bpy.data.collections.new("archipelago")
sc.collection.children.link(coll)
def link(ob):
    coll.objects.link(ob)
    return ob

# ---- materials ----------------------------------------------------------------------------
def emis(name, col, strength=1.0):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    nt = m.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    e = nt.nodes.new("ShaderNodeEmission")
    e.inputs["Color"].default_value = (*col, 1.0)
    e.inputs["Strength"].default_value = strength
    nt.links.new(e.outputs[0], out.inputs[0])
    return m

def water_material():
    """Deep-water token near the camera, fading to the haze blend far away so a horizon band reads."""
    m = bpy.data.materials.new("water")
    m.use_nodes = True
    nt = m.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    e = nt.nodes.new("ShaderNodeEmission")
    cam = nt.nodes.new("ShaderNodeCameraData")
    mr = nt.nodes.new("ShaderNodeMapRange")
    mr.interpolation_type = "SMOOTHSTEP"
    mr.inputs["From Min"].default_value = 70.0
    mr.inputs["From Max"].default_value = 380.0
    mix = nt.nodes.new("ShaderNodeMix")
    mix.data_type = "RGBA"
    a = [i for i in mix.inputs if i.name == "A" and i.type == "RGBA"][0]
    b = [i for i in mix.inputs if i.name == "B" and i.type == "RGBA"][0]
    res = [o for o in mix.outputs if o.name == "Result" and o.type == "RGBA"][0]
    a.default_value = (*BG, 1.0)
    b.default_value = (*HAZE, 1.0)
    nt.links.new(cam.outputs["View Distance"], mr.inputs["Value"])
    nt.links.new(mr.outputs["Result"], mix.inputs["Factor"])
    nt.links.new(res, e.inputs["Color"])
    e.inputs["Strength"].default_value = 1.0
    nt.links.new(e.outputs[0], out.inputs[0])
    return m

mat_land = emis("land", LAND, 1.0)
mat_edge = emis("land_edge", EDGE, 1.0)
mat_rim = emis("land_rim", EDGE, 1.6)
mat_water = water_material()
mat_ink = emis("ink", INK, 1.4)
mat_accent = emis("accent", ACCENT, 1.5)
mat_route = {k: emis("route_" + k, c, 0.3) for k, c in MODE_COL.items()}
SOURCES = {  # site -> (leg, crate colour, kind)
    "NFI-CYP": ("CHTR-CYP-FID", SC_.ORANGE, "mining", "Cypress"),
    "NFI-SIN": ("CHTR-SIN-FID", SC_.BLUE, "drilling", "Sinclair"),
    "SJI-01": ("WSF-SJI-FID", SC_.GREEN, "farming", "San Juan"),
}
LEG_SRC = {v[0]: k for k, v in SOURCES.items()}
mat_leg = {leg: emis("leg_" + leg, SOURCES[src][1], 1.5) for leg, src in LEG_SRC.items()}
mat_vessel = {k: emis("vessel_" + k, tuple(0.6 * c + 0.4 * i for c, i in zip(col, INK)), 1.7)
              for k, col in MODE_COL.items()}

# ---- world: background token, faint haze band at the horizon ------------------------------
world = bpy.data.worlds.new("World")
sc.world = world
world.use_nodes = True
wn = world.node_tree
wn.nodes.clear()
wout = wn.nodes.new("ShaderNodeOutputWorld")
wbg = wn.nodes.new("ShaderNodeBackground")
tc = wn.nodes.new("ShaderNodeTexCoord")
sep = wn.nodes.new("ShaderNodeSeparateXYZ")
wmr = wn.nodes.new("ShaderNodeMapRange")
wmr.interpolation_type = "SMOOTHSTEP"
wmr.inputs["From Min"].default_value = 0.0
wmr.inputs["From Max"].default_value = 0.10
wmr.inputs["To Min"].default_value = 1.0
wmr.inputs["To Max"].default_value = 0.0
wmix = wn.nodes.new("ShaderNodeMix")
wmix.data_type = "RGBA"
wa = [i for i in wmix.inputs if i.name == "A" and i.type == "RGBA"][0]
wb = [i for i in wmix.inputs if i.name == "B" and i.type == "RGBA"][0]
wres = [o for o in wmix.outputs if o.name == "Result" and o.type == "RGBA"][0]
wa.default_value = (*BG, 1.0)
wb.default_value = (*HAZE, 1.0)
wn.links.new(tc.outputs["Generated"], sep.inputs["Vector"])
wn.links.new(sep.outputs["Z"], wmr.inputs["Value"])
wn.links.new(wmr.outputs["Result"], wmix.inputs["Factor"])
wn.links.new(wres, wbg.inputs["Color"])
wbg.inputs["Strength"].default_value = 1.0
wn.links.new(wbg.outputs[0], wout.inputs[0])

# ---- data ---------------------------------------------------------------------------------
with open(GEO, "r", encoding="utf-8") as fh:
    geo = json.load(fh)

# ---- geometry helpers ---------------------------------------------------------------------
def douglas_peucker(pts, eps):
    """Iterative DP on an open polyline of (x, y)."""
    n = len(pts)
    if n < 3:
        return pts[:]
    keep = [False] * n
    keep[0] = keep[-1] = True
    stack = [(0, n - 1)]
    while stack:
        i0, i1 = stack.pop()
        if i1 <= i0 + 1:
            continue
        x0, y0 = pts[i0]
        x1, y1 = pts[i1]
        dx, dy = x1 - x0, y1 - y0
        L = math.hypot(dx, dy)
        best, bi = -1.0, -1
        for i in range(i0 + 1, i1):
            x, y = pts[i]
            if L < 1e-12:
                d = math.hypot(x - x0, y - y0)
            else:
                d = abs(dy * x - dx * y + x1 * y0 - y1 * x0) / L
            if d > best:
                best, bi = d, i
        if best > eps:
            keep[bi] = True
            stack.append((i0, bi))
            stack.append((bi, i1))
    return [p for p, k in zip(pts, keep) if k]

def simplify_ring(pts, max_pts=400):
    if len(pts) <= max_pts:
        return pts
    # split the closed ring at its farthest point from pts[0], simplify both halves
    far = max(range(1, len(pts)), key=lambda i: (pts[i][0] - pts[0][0]) ** 2 + (pts[i][1] - pts[0][1]) ** 2)
    eps = 0.03
    while True:
        a = douglas_peucker(pts[: far + 1], eps)
        b = douglas_peucker(pts[far:] + [pts[0]], eps)
        out = a[:-1] + b[:-1]
        if len(out) <= max_pts:
            return out
        eps *= 1.4

def clean_ring(ring):
    pts = [P(lat, lon) for lat, lon in ring]
    if len(pts) > 1 and math.hypot(pts[0][0] - pts[-1][0], pts[0][1] - pts[-1][1]) < 1e-9:
        pts = pts[:-1]
    out = []
    for p in pts:
        if not out or math.hypot(p[0] - out[-1][0], p[1] - out[-1][1]) > 1e-4:
            out.append(p)
    return out

def ring_area(pts):
    s = 0.0
    for i in range(len(pts)):
        x0, y0 = pts[i]
        x1, y1 = pts[(i + 1) % len(pts)]
        s += x0 * y1 - x1 * y0
    return 0.5 * s

def earclip(pts):
    """Ear-clipping triangulation of a CCW simple polygon -> index triples.
    (bmesh's n-gon fill produced flipped/overlapping triangles on these coastlines.)"""
    n = len(pts)
    idx = list(range(n))
    tris = []
    def cross(o, a, b):
        return (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0])
    guard = 0
    while len(idx) > 3 and guard < 20 * n:
        guard += 1
        m = len(idx)
        reflex = [idx[k] for k in range(m)
                  if cross(pts[idx[(k - 1) % m]], pts[idx[k]], pts[idx[(k + 1) % m]]) <= 0]
        found = False
        for k in range(m):
            i0, i1, i2 = idx[(k - 1) % m], idx[k], idx[(k + 1) % m]
            a, b, c = pts[i0], pts[i1], pts[i2]
            if cross(a, b, c) <= 1e-12:
                continue
            ok = True
            for j in reflex:
                if j in (i0, i1, i2):
                    continue
                q = pts[j]
                if cross(a, b, q) >= 0 and cross(b, c, q) >= 0 and cross(c, a, q) >= 0:
                    ok = False
                    break
            if ok:
                tris.append((i0, i1, i2))
                idx.pop(k)
                found = True
                break
        if not found:   # locally self-intersecting ring: clip any convex corner and carry on
            for k in range(m):
                i0, i1, i2 = idx[(k - 1) % m], idx[k], idx[(k + 1) % m]
                if cross(pts[i0], pts[i1], pts[i2]) > 0:
                    tris.append((i0, i1, i2))
                    idx.pop(k)
                    found = True
                    break
            if not found:
                idx.pop(0)
    if len(idx) == 3:
        tris.append(tuple(idx))
    return tris

def poly_curve(name, pts3, mat, depth, cyclic=False, resolution=1):
    cu = bpy.data.curves.new(name, "CURVE")
    cu.dimensions = "3D"
    cu.bevel_depth = depth
    cu.bevel_resolution = resolution
    cu.fill_mode = "FULL"
    cu.use_fill_caps = True
    cu.bevel_factor_mapping_start = "SPLINE"
    cu.bevel_factor_mapping_end = "SPLINE"
    sp = cu.splines.new("POLY")
    sp.points.add(len(pts3) - 1)
    for i, p in enumerate(pts3):
        sp.points[i].co = (p[0], p[1], p[2], 1.0)
    sp.use_cyclic_u = cyclic
    cu.materials.append(mat)
    ob = bpy.data.objects.new(name, cu)
    return link(ob), cu

def mesh_object(name, verts, faces, mat, loc=(0, 0, 0)):
    me = bpy.data.meshes.new(name)
    me.from_pydata(verts, [], faces)
    me.update()
    me.materials.append(mat)
    ob = bpy.data.objects.new(name, me)
    ob.location = loc
    return link(ob)

def cylinder_mesh(name, r, h, segs=16):
    bm = bmesh.new()
    bmesh.ops.create_cone(bm, cap_ends=True, cap_tris=False, segments=segs, radius1=r, radius2=r, depth=h)
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    return me

# ---- water --------------------------------------------------------------------------------
water = mesh_object("water", [(-3000, -3000, 0), (3000, -3000, 0), (3000, 3000, 0), (-3000, 3000, 0)],
                    [(0, 1, 2, 3)], mat_water)

# ---- islands ------------------------------------------------------------------------------
n_islands = n_skipped = total_pts = 0
for isl in geo["islands"]:
    pts = clean_ring(isl["ring"])
    if len(pts) < 3 or abs(ring_area(pts)) < 0.002:
        n_skipped += 1
        print("  skip degenerate ring:", isl["name"], len(pts), "pts")
        continue
    pts = simplify_ring(pts, 400)
    if ring_area(pts) < 0:
        pts.reverse()  # counter-clockwise so the face normal is +Z
    tris = earclip(pts)
    if not tris:
        n_skipped += 1
        continue
    n = len(pts)
    verts = [(x, y, LAND_T) for x, y in pts] + [(x, y, 0.0) for x, y in pts]
    faces = [tuple(t) for t in tris]                                   # top
    faces += [(c + n, b + n, a + n) for a, b, c in tris]               # bottom
    n_top = len(faces)
    faces += [(k, (k + 1) % n, (k + 1) % n + n, k + n) for k in range(n)]   # sides
    name = "isl_" + isl["name"].replace(" ", "_")
    me = bpy.data.meshes.new(name)
    me.from_pydata(verts, [], faces)
    me.update()
    me.materials.append(mat_land)
    me.materials.append(mat_edge)
    for pi in range(n_top, len(me.polygons)):
        me.polygons[pi].material_index = 1
    ob = link(bpy.data.objects.new(name, me))
    # lighter rim line along the top edge
    poly_curve(name + "_rim", [(x, y, LAND_T + 0.004) for x, y in pts], mat_rim, 0.022, cyclic=True, resolution=0)
    n_islands += 1
    total_pts += len(pts)
print(f"islands built: {n_islands}, skipped (degenerate): {n_skipped}, ring points total: {total_pts}")

# ---- sites and terminals ------------------------------------------------------------------
site_xy = {}
dot_me = cylinder_mesh("dot", 0.13, 0.06)
dot_me.materials.append(mat_ink)
for s in geo["sites"]:
    x, y = P(s["lat"], s["lon"])
    site_xy[s["id"]] = (x, y)
    if s["id"] == "FID-01":
        me = cylinder_mesh("dot_FID", 0.20, 0.08)
        me.materials.append(mat_ink)
        ob = link(bpy.data.objects.new("site_FID-01", me))
        ob.location = (x, y, Z_DOT)
        ring = [(x + 0.55 * math.cos(2 * math.pi * k / 48), y + 0.55 * math.sin(2 * math.pi * k / 48), Z_DOT)
                for k in range(48)]
        poly_curve("site_FID-01_ring", ring, mat_accent, 0.045, cyclic=True, resolution=1)
    else:
        ob = link(bpy.data.objects.new("site_" + s["id"], dot_me))
        ob.location = (x, y, Z_DOT)

tick_me = bpy.data.meshes.new("tick")
tick_me.from_pydata([(-0.025, -0.025, 0), (0.025, -0.025, 0), (0.025, 0.025, 0), (-0.025, 0.025, 0),
                     (-0.025, -0.025, 0.26), (0.025, -0.025, 0.26), (0.025, 0.025, 0.26), (-0.025, 0.025, 0.26)],
                    [], [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])
tick_me.update()
tick_me.materials.append(mat_ink)
for t in geo["terminals"]:
    x, y = P(t["lat"], t["lon"])
    ob = link(bpy.data.objects.new("term_" + t["id"], tick_me))
    ob.location = (x, y, LAND_T)

# ---- routes (build-on during the first ~1.1 s) --------------------------------------------
def set_interp(ob_or_data, mode="BEZIER"):
    ad = ob_or_data.animation_data
    if not ad or not ad.action:
        return
    act = ad.action
    fcurves = []
    if hasattr(act, "fcurves"):                      # legacy actions
        fcurves = list(act.fcurves)
    else:                                            # Blender 5.x layered actions
        for layer in act.layers:
            for strip in layer.strips:
                for bag in strip.channelbags:
                    fcurves.extend(bag.fcurves)
    for fc in fcurves:
        for kp in fc.keyframe_points:
            kp.interpolation = mode
            if mode == "BEZIER":
                kp.handle_left_type = kp.handle_right_type = "AUTO_CLAMPED"

routes = geo["routes"]
route_paths = []
# light state ferries first, then county, then charters -- all done by ~frame 34
order = sorted(range(len(routes)), key=lambda i: ({"state_ferry": 0, "county_ferry": 1, "charter_boat": 2}[routes[i]["mode"]], i))
build_start = {}
for rank, i in enumerate(order):
    build_start[i] = 1 + rank * 1.3
for i, r in enumerate(routes):
    wp = [P(lat, lon) for lat, lon in r["waypoints"]]
    pts3 = [(x, y, Z_ROUTE) for x, y in wp]
    story = r["leg_id"] in LEG_SRC
    ob, cu = poly_curve("route_" + r["leg_id"], pts3, mat_leg[r["leg_id"]] if story else mat_route[r["mode"]],
                        0.06 if story else 0.035, cyclic=False, resolution=1)
    # faint dray stubs if the data ever carries them (none in the current geography.json)
    for key, endpoint in (("dray_from", r["from"]), ("dray_to", r["to"])):
        d = r.get(key)
        if d and isinstance(d, (list, tuple)) and len(d) >= 2:
            try:
                dx, dy = P(float(d[0]), float(d[1]))
                sx, sy = site_xy.get(endpoint, (dx, dy))
                poly_curve(f"dray_{r['leg_id']}_{key}", [(sx, sy, Z_ROUTE), (dx, dy, Z_ROUTE)], mat_rim, 0.03)
            except Exception:
                pass
    route_paths.append(wp)

# ---- vessels: one emissive wedge per route ------------------------------------------------
wedge_me = bpy.data.meshes.new("wedge")
L, W, H = 0.30, 0.12, 0.06
wedge_me.from_pydata([(L, 0, 0), (-L * 0.6, W, 0), (-L * 0.6, -W, 0),
                      (L, 0, H), (-L * 0.6, W, H), (-L * 0.6, -W, H)],
                     [], [(0, 2, 1), (3, 4, 5), (0, 1, 4, 3), (1, 2, 5, 4), (2, 0, 3, 5)])
wedge_me.update()
wedge_me.materials.append(mat_vessel["state_ferry"])   # slot 0; overridden per object below

def arc_table(wp):
    cum = [0.0]
    for a, b in zip(wp[:-1], wp[1:]):
        cum.append(cum[-1] + math.hypot(b[0] - a[0], b[1] - a[1]))
    return cum

def sample(wp, cum, u):
    s = max(0.0, min(1.0, u)) * cum[-1]
    for k in range(len(cum) - 1):
        if s <= cum[k + 1] or k == len(cum) - 2:
            seg = cum[k + 1] - cum[k]
            t = 0.0 if seg < 1e-9 else (s - cum[k]) / seg
            x = wp[k][0] + t * (wp[k + 1][0] - wp[k][0])
            y = wp[k][1] + t * (wp[k + 1][1] - wp[k][1])
            hdg = math.atan2(wp[k + 1][1] - wp[k][1], wp[k + 1][0] - wp[k][0])
            return x, y, hdg
    return wp[-1][0], wp[-1][1], 0.0

# ---- sources, crates, boats -------------------------------------------------------------
import story_common as C
mat_struct = emis("struct", MID_ := (0.10, 0.14, 0.17), 1.0)
route_by_leg = {r["leg_id"]: route_paths[i] for i, r in enumerate(routes)}
ICON = 0.7          # km per icon unit (abstract, larger than life)

def box_me(name, bs, mat):
    verts, faces = [], []
    for (x0, y0, z0, x1, y1, z1) in bs:
        k = len(verts)
        verts += [(x0, y0, z0), (x1, y0, z0), (x1, y1, z0), (x0, y1, z0), (x0, y0, z1), (x1, y0, z1), (x1, y1, z1), (x0, y1, z1)]
        faces += [(k, k+3, k+2, k+1), (k+4, k+5, k+6, k+7), (k, k+1, k+5, k+4), (k+1, k+2, k+6, k+5), (k+2, k+3, k+7, k+6), (k+3, k, k+4, k+7)]
    me = bpy.data.meshes.new(name); me.from_pydata(verts, [], faces); me.update(); me.materials.append(mat)
    return me

def obj(name, me, loc):
    o = link(bpy.data.objects.new(name, me)); o.location = loc; return o

def key_scale(o, keys, axis=None):
    for f, v in keys:
        o.scale = (1, 1, v) if axis == "z" else (v, v, v)
        o.keyframe_insert("scale", frame=f)

def label(text, loc, size):
    cu = bpy.data.curves.new("lbl_" + text, "FONT"); cu.body = text; cu.size = size
    cu.align_x, cu.align_y = "CENTER", "CENTER"
    font = C.load_font()
    if font: cu.font = font
    cu.materials.append(emis("lbl_" + text, INK, 1.2))
    o = link(bpy.data.objects.new("lbl_" + text, cu)); o.location = loc
    o.rotation_euler = (math.radians(35), 0, 0)
    return o

F_MAKE = (12, 70)        # sources come alive
F_CRATE = (62, 80)       # crate appears at the source
F_SAIL = (88, 236)       # boats run their legs to FID-01
crate_size = 0.6
SAIL = {"mining": (104, 238), "drilling": (88, 214), "farming": (88, 238)}
for site, (leg, col, kind, island) in SOURCES.items():
    x, y = site_xy[site]
    z = LAND_T
    m_col = emis("src_" + kind, col, 1.6)
    if kind == "mining":        # stepped open pit (ziggurat) with ore cubes popping out
        steps = [(-1.4 + 0.35 * i, -1.4 + 0.35 * i, 0.25 * i, 1.4 - 0.35 * i, 1.4 - 0.35 * i, 0.25 * (i + 1)) for i in range(3)]
        obj("pit", box_me("pit", [tuple(v * ICON for v in b) for b in steps], mat_struct), (x, y, z))
        for k in range(5):
            a = 2 * math.pi * k / 5
            o = obj(f"ore{k}", box_me(f"ore{k}", [(-0.12 * ICON, -0.12 * ICON, 0, 0.12 * ICON, 0.12 * ICON, 0.24 * ICON)], m_col), (x, y, z + 0.75 * ICON))
            f0 = F_MAKE[0] + 9 * k
            for f, d, h, s in ((f0, 0.0, 0.0, 0.01), (f0 + 10, 0.6, 1.1, 1.0), (f0 + 22, 1.1, 0.2, 1.0)):
                o.location = (x + math.cos(a) * d * ICON, y + math.sin(a) * d * ICON, z + 0.75 * ICON + h * ICON)
                o.scale = (s,) * 3
                o.keyframe_insert("location", frame=f); o.keyframe_insert("scale", frame=f)
    elif kind == "drilling":    # derrick with a nodding beam
        tw = box_me("derrick", [(-0.12 * ICON, -0.12 * ICON, 0, 0.12 * ICON, 0.12 * ICON, 2.2 * ICON),
                                (-0.6 * ICON, -0.6 * ICON, 0, 0.6 * ICON, 0.6 * ICON, 0.15 * ICON)], mat_struct)
        obj("derrick", tw, (x, y, z))
        beam = obj("beam", box_me("beam", [(-1.0 * ICON, -0.09 * ICON, -0.09 * ICON, 1.0 * ICON, 0.09 * ICON, 0.09 * ICON)], m_col), (x, y, z + 2.2 * ICON))
        for f in range(F0, F1 + 1, 6):
            beam.rotation_euler = (0, math.radians(22) * math.sin(f / 7.0) * C.ramp(f, F_MAKE[0], F_MAKE[0] + 20), 0)
            beam.keyframe_insert("rotation_euler", frame=f)
    else:                       # farming: rows of crops growing
        for i in range(4):
            for j in range(3):
                o = obj(f"crop{i}{j}", box_me(f"crop{i}{j}", [(-0.13 * ICON, -0.13 * ICON, 0, 0.13 * ICON, 0.13 * ICON, 1.0 * ICON)], m_col),
                        (x + (i - 1.5) * 0.55 * ICON, y + (j - 1) * 0.55 * ICON, z))
                f0 = F_MAKE[0] + 4 * (i + j)
                key_scale(o, [(F0, 0.02), (f0, 0.02), (f0 + 30, 1.0)], axis="z")
    label(f"{kind} \u00b7 {island}", (x, y + 2.6 * ICON, z + 0.4), 0.9)

    # the crate and its boat
    wp = route_by_leg[leg]
    cum = arc_table(wp)
    crate = obj("crate_" + kind, box_me("crate_" + kind, [(-crate_size / 2, -crate_size / 2, 0, crate_size / 2, crate_size / 2, crate_size)],
                                        emis("crate_" + kind, col, 1.6)), (x, y, z))
    bm_ = box_me("boat_" + kind, [(-0.7, -0.32, 0, 0.7, 0.32, 0.18)], emis("boat_" + kind, (0.35, 0.40, 0.45), 1.0))
    boat = obj("boat_" + kind, bm_, (wp[0][0], wp[0][1], Z_ROUTE))
    sx0, sy0, _ = sample(wp, cum, 0.0)
    for f in range(F0, F1 + 1):
        u = C.ramp(f, *SAIL[kind])
        bx, by, hdg = sample(wp, cum, u)
        boat.location = (bx, by, Z_ROUTE)
        boat.rotation_euler = (0, 0, hdg)
        boat.scale = (C.ramp(f, F_CRATE[0], F_CRATE[1], ease=C.smoothstep) or 0.001,) * 3
        if f < F_CRATE[0]:
            cl, cs = (x, y, z), 0.001
        elif f < SAIL[kind][0]:
            g = C.ramp(f, F_CRATE[1], SAIL[kind][0] - 2)
            cl = (x + (sx0 - x) * g, y + (sy0 - y) * g, z + 0.25 + 0.8 * math.sin(math.pi * g))
            cs = C.ramp(f, *F_CRATE, ease=C.smoothstep)
        else:
            cl, cs = (bx, by, Z_ROUTE + 0.18), 1.0
        crate.location = cl
        crate.scale = (max(cs, 0.001),) * 3
        crate.rotation_euler = (0, 0, hdg if f >= SAIL[kind][0] else 0)
        for o, keys in ((boat, ("location", "rotation_euler", "scale")), (crate, ("location", "scale", "rotation_euler"))):
            for k in keys:
                o.keyframe_insert(k, frame=f)

# ---- camera: the three sources, then settle on Fidalgo ------------------------------------
cam_data = bpy.data.cameras.new("cam")
cam_data.lens = 24.0; cam_data.sensor_width = 36.0; cam_data.sensor_fit = "HORIZONTAL"
cam_data.clip_start = 0.1; cam_data.clip_end = 6000.0
cam = link(bpy.data.objects.new("camera", cam_data)); sc.camera = cam
fid = Vector((*site_xy["FID-01"], 0))
mid = sum((Vector((*site_xy[s], 0)) for s in SOURCES), Vector()) / 3
T0, T1 = mid.lerp(fid, 0.25), fid.lerp(mid, 0.12)
D0, D1 = 46.0, 24.0
PITCH = math.radians(55)
for f in range(F0, F1 + 1):
    g = C.smootherstep((f - 70) / 195.0)
    T = T0.lerp(T1, g)
    D = math.exp(math.log(D0) + (math.log(D1) - math.log(D0)) * g)
    pos = T + Vector((0, -D * math.cos(PITCH), D * math.sin(PITCH)))
    cam.location = pos
    cam.rotation_euler = (T - pos).to_track_quat("-Z", "Y").to_euler()
    cam.keyframe_insert("location", frame=f); cam.keyframe_insert("rotation_euler", frame=f)
SC_.add_captions(sc, cam, [
    (6, 118, 1, "Raw materials: mined on Cypress, drilled on Sinclair, farmed on San Juan"),
    (124, 270, 2, "Boats bring each one to the Fidalgo warehouse"),
], depth=1.0, lens=24.0)

# ---- bloom: a Glare(Bloom) node group registered as a compositor effect ----------------------
bloom_mode = "none"
try:
    ng = bpy.data.node_groups.new("Bloom", "CompositorNodeTree")
    ng.interface.new_socket("Image", in_out="INPUT", socket_type="NodeSocketColor")
    ng.interface.new_socket("Image", in_out="OUTPUT", socket_type="NodeSocketColor")
    gi = ng.nodes.new("NodeGroupInput")
    go = ng.nodes.new("NodeGroupOutput")
    gl = ng.nodes.new("CompositorNodeGlare")
    gl.inputs["Type"].default_value = "Bloom"
    gl.inputs["Quality"].default_value = "High"
    gl.inputs["Threshold"].default_value = 1.0
    gl.inputs["Strength"].default_value = 0.22
    gl.inputs["Size"].default_value = 0.55
    ng.links.new(gi.outputs[0], gl.inputs["Image"])
    ng.links.new(gl.outputs["Image"], go.inputs[0])
    fx = sc.compositor_effects.new(name="Bloom")
    fx.node_group = ng
    fx.enable_for_render = True
    bloom_mode = "compositor_effects"
except Exception as ex:
    print("bloom via compositor_effects failed:", ex)
print("bloom:", bloom_mode)

# ---- save + render ------------------------------------------------------------------------
os.makedirs(FRAMES_DIR, exist_ok=True)
bpy.ops.wm.save_as_mainfile(filepath=BLEND)

times = []
def _pre(scene, *_):
    times.append(time.time())
def _post(scene, *_):
    times[-1] = time.time() - times[-1]
bpy.app.handlers.render_pre.append(_pre)
bpy.app.handlers.render_post.append(_post)

t0 = time.time()
if ONLY:
    for f in ONLY:
        sc.frame_set(f)
        sc.render.filepath = os.path.join(FRAMES_DIR, f"{f:04d}.png")
        bpy.ops.render.render(write_still=True)
    n = len(ONLY)
else:
    bpy.ops.render.render(animation=True)
    n = F1 - F0 + 1
total = time.time() - t0
per = [t for t in times if isinstance(t, float) and t < 1e6]
print(f"RENDER DONE engine={sc.render.engine} frames={n} total={total:.1f}s "
      f"mean={total / n:.2f}s/frame (render_pre/post mean {sum(per) / max(1, len(per)):.2f}s)")
