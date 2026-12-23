"""
archipelago STORY cut -- part 3: back at Fidalgo, pull back to the whole archipelago (150 frames = 5 s).

The unique item sits at FID-01; the Fidalgo-Guemes ferry leg stays lit, the rest of the network is
faint context, and the elevator tether starts to rise out of FID-01.

Run headless:
  "C:\\Program Files\\Blender Foundation\\Blender 5.3\\blender.exe" -b --python video/shot3_archipelago.py
  add  `-- --test`  to render only frames 1, 60, 120 (for checking) instead of the full 120.

Everything on screen is read from out/network/geography.json (islands, sites, terminals, routes).
1 Blender unit = 1 km, local equirectangular projection per video/STYLE.md.
"""
import bpy, bmesh, json, math, os, sys, time
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import story_common as SC_
from mathutils import Vector

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
GEO = os.path.join(ROOT, "out", "network", "geography.json")
FRAMES_DIR = os.path.join(ROOT, "video", "frames", "story3")
BLEND = os.path.join(ROOT, "video", "story3.blend")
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

FPS, F0, F1 = 30, 1, 150
LAND_T = 0.08          # island thickness (km)
Z_ROUTE = 0.12
Z_DOT = 0.12
Z_VESSEL = 0.16

# ---- scene reset --------------------------------------------------------------------------
bpy.ops.wm.read_factory_settings(use_empty=True)
sc = bpy.context.scene
sc.name = "story3"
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
mat_story = emis("route_story", COUNTY, 1.6)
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
    story = r["leg_id"] in ("CTY-FID-GUE", "CTY-GUE-FID")
    ob, cu = poly_curve("route_" + r["leg_id"], pts3, mat_story if story else mat_route[r["mode"]],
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

# ---- the unique item at FID-01, and the tether foot rising ---------------------------------
fx, fy = site_xy["FID-01"]
oct_me = bpy.data.meshes.new("unique")
oct_me.from_pydata([(1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1.25), (0, 0, -1.25)], [],
                   [(0, 2, 4), (2, 1, 4), (1, 3, 4), (3, 0, 4), (2, 0, 5), (1, 2, 5), (3, 1, 5), (0, 3, 5)])
oct_me.materials.append(emis("unique", (1.0, 1.0, 1.0), 4.0))
uniq = link(bpy.data.objects.new("unique_item", oct_me))
M_TETHER = emis("tether", SC_.WARN, 3.0)
tcu = bpy.data.curves.new("tether_foot", "CURVE"); tcu.dimensions = "3D"
tcu.bevel_depth = 0.05; tcu.bevel_resolution = 2; tcu.use_fill_caps = True
sp = tcu.splines.new("POLY"); sp.points.add(1)
sp.points[0].co = (fx, fy, Z_DOT, 1); sp.points[1].co = (fx, fy, 60.0, 1)
tcu.materials.append(M_TETHER)
tcu.bevel_factor_mapping_end = "SPLINE"
tcu.bevel_factor_end = 0.0; tcu.keyframe_insert("bevel_factor_end", frame=85)
tcu.bevel_factor_end = 1.0; tcu.keyframe_insert("bevel_factor_end", frame=150)
tether_foot = link(bpy.data.objects.new("tether_foot", tcu))

# ---- camera -------------------------------------------------------------------------------
cam_data = bpy.data.cameras.new("cam")
cam_data.lens = 24.0
cam_data.sensor_width = 36.0
cam_data.sensor_fit = "HORIZONTAL"
cam_data.clip_start = 0.1
cam_data.clip_end = 6000.0
cam = link(bpy.data.objects.new("camera", cam_data))
sc.camera = cam

TF = P(48.51907, -122.623605)          # Fidalgo ferry terminal, where story 2 ends
START = Vector((TF[0], TF[1] - 3.4 * math.cos(math.radians(55)), 3.4 * math.sin(math.radians(55))))
END = Vector((-1.0, -39.0, 36.0))      # whole archipelago by ~frame 90

def smootherstep(t):
    t = max(0.0, min(1.0, t))
    return t * t * t * (t * (t * 6 - 15) + 10)

for f in range(F0, F1 + 1):
    p = smootherstep((f - F0) / 129.0)
    K = 3.0
    p = (math.exp(K * p) - 1) / (math.exp(K) - 1)          # slow start: feels like a steady zoom out
    pos = START.lerp(END, p)
    if f <= 115:
        pitch = 55.0
    else:
        s = (f - 115) / 35.0
        pitch = 55.0 - 20.0 * (1.0 - math.cos(s * math.pi / 2.0))   # eased tilt-in, still moving at 120
    cam.location = pos
    cam.rotation_euler = (math.radians(90.0 - pitch), 0.0, 0.0)
    cam.keyframe_insert("location", frame=f)
    cam.keyframe_insert("rotation_euler", frame=f)
    # keep the unique item and the tether foot a few pixels wide however far the camera is
    d = (Vector((fx, fy, Z_DOT)) - pos).length
    kpx = 2 * d * math.tan(math.atan(10.125 / 24.0)) / 1080.0
    g = smootherstep((f - 1) / 55.0)                       # dray from the terminal up to FID-01
    ux, uy = TF[0] + (fx - TF[0]) * g, TF[1] + (fy - TF[1]) * g
    uniq.location = (ux, uy, Z_DOT + 0.25 + 15 * kpx)
    uniq.scale = (max(0.045, 12.0 * kpx),) * 3
    uniq.rotation_euler = (0, 0, f * 0.06)
    for key in ("location", "scale", "rotation_euler"):
        uniq.keyframe_insert(key, frame=f)
    tcu.bevel_depth = max(0.02, 1.2 * kpx)
    tcu.keyframe_insert("bevel_depth", frame=f)
set_interp(cam, "LINEAR")
SC_.add_captions(sc, cam, [(1, 150, 7, "Back at Fidalgo, it heads for the space elevator")], depth=1.0, lens=24.0)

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
