"""
archipelago STORY cut -- part 4: the unique item rides the elevator to orbit + end card (270 frames = 9 s).

Run headless:
  "C:/Program Files/Blender Foundation/Blender 5.3/blender.exe" -b --python video/shot4_orbit.py
  ... --python video/shot4_orbit.py -- 1 60 90      (render only these frames, for checking)

Units: 1 Blender unit = 1 km (STYLE.md, shots 2-4). Earth is a real-radius sphere; the archipelago
patch is the geography.json island rings, scaled x4 about the STYLE projection origin so the whole
group is ~2 degrees across (a deliberate cheat so it still reads from a few hundred km up).
The tether is one curved leg from FID-01 to a stylised node. The Earth is untextured, so the
leg is leaned AWAY from the frame-1 camera (toward the horizon it rises over) -- see report.
"""
import bpy, json, math, sys, time, os
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import story_common as SC_
from pathlib import Path
from mathutils import Vector, Matrix, geometry

ROOT = Path(__file__).resolve().parents[1]
GEO = ROOT / "out" / "network" / "geography.json"
FRAMES_DIR = ROOT / "video" / "frames" / "story4"
BLEND_PATH = ROOT / "video" / "story4.blend"
FRAMES_DIR.mkdir(parents=True, exist_ok=True)

argv = sys.argv
TEST_FRAMES = SC_.parse_frames(argv) or []

# ---- palette (STYLE.md, linear) -----------------------------------------------------------
BG      = (0.004, 0.007, 0.011)
SURF    = (0.018, 0.031, 0.043)
EDGE    = (0.044, 0.073, 0.095)
INK     = (0.79, 0.84, 0.89)
ACCENT  = (0.07, 0.45, 0.80)
STATE   = (0.20, 0.38, 1.00)
COUNTY  = (0.07, 0.60, 0.32)
CHARTER = (0.88, 0.41, 0.10)
TETHER  = (0.88, 0.52, 0.14)
MODE_COL = {"state_ferry": STATE, "county_ferry": COUNTY, "charter_boat": CHARTER}

# ---- scene constants ----------------------------------------------------------------------
R = 6371.0                      # Earth radius, km
F0, F1 = 1, 270
F_HOLD = 30                     # camera holds on the patch while the climb starts
F_PULL_END = 175                # camera holds from here
F_CLIMB0, F_CLIMB1 = 20, 235    # the unique item rides the tether
F_CARD0, F_CARD1 = 222, 245     # end-card fade-in
LAT0, LON0 = 48.58, -122.84     # STYLE projection origin
LATC, LONC = 48.5, -122.7       # where the patch sits on the sphere
S = 4.0                         # patch scale factor (cheat)
LENS = 24.0                     # matches shot 3
PITCH1 = 35.0                   # degrees below horizontal at frame 1 (shot 3 end)
D1 = 380.0                      # camera -> target distance at frame 1, km
NODE_LAT, NODE_R = 77.0, 16000.0   # stylised node (see docstring)
CTRL_H = 5000.0                 # tether bezier control height above FID-01 (km)
H_ISL, H_OUT, H_ROUTE, H_DOT = 5.0, 5.5, 6.0, 6.5   # offsets above the sphere so nothing z-fights

def sph(lat, lon, r):
    la, lo = math.radians(lat), math.radians(lon)
    return Vector((r * math.cos(la) * math.cos(lo), r * math.cos(la) * math.sin(lo), r * math.sin(la)))

def patch_ll(lat, lon):
    """geography lat/lon -> scaled lat/lon on the sphere."""
    return LATC + S * (lat - LAT0), LONC + S * (lon - LON0)

def ease_out_cubic(u):
    return 1.0 - (1.0 - u) ** 2.2   # ease-out (slightly gentler than cubic in log-distance space)

def smoothstep(u):
    u = max(0.0, min(1.0, u)); return u * u * (3 - 2 * u)

# ---- fresh scene ----------------------------------------------------------------------------
bpy.ops.wm.read_factory_settings(use_empty=True)
sc = bpy.context.scene
sc.name = "shot4"
sc.render.engine = "BLENDER_EEVEE"
sc.render.resolution_x, sc.render.resolution_y, sc.render.resolution_percentage = 1920, 1080, 100
sc.render.fps = 30
sc.frame_start, sc.frame_end = F0, F1
sc.render.image_settings.file_format = "PNG"
sc.render.image_settings.color_mode = "RGB"
sc.render.image_settings.color_depth = "8"
sc.render.image_settings.compression = 15
sc.view_settings.view_transform = "Standard"
sc.view_settings.look = "None"
ev = sc.eevee
ev.taa_render_samples = 64
ev.use_shadows = False
ev.use_raytracing = False
ev.use_fast_gi = False

world = bpy.data.worlds.new("space")
sc.world = world
world.use_nodes = True
wbg = world.node_tree.nodes.get("Background")
wbg.inputs["Color"].default_value = (*BG, 1.0)
wbg.inputs["Strength"].default_value = 1.0

def link(ob):
    sc.collection.objects.link(ob); return ob

# ---- materials ------------------------------------------------------------------------------
def new_mat(name):
    m = bpy.data.materials.new(name); m.use_nodes = True
    nt = m.node_tree
    for n in list(nt.nodes): nt.nodes.remove(n)
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    return m, nt, out

def mat_emit(name, color, strength=1.0):
    m, nt, out = new_mat(name)
    e = nt.nodes.new("ShaderNodeEmission")
    e.inputs["Color"].default_value = (*color, 1.0)
    e.inputs["Strength"].default_value = strength
    nt.links.new(e.outputs[0], out.inputs["Surface"])
    return m

def vmath(nt, op, a=None, b=None, scale=None):
    n = nt.nodes.new("ShaderNodeVectorMath"); n.operation = op
    if a is not None:
        if hasattr(a, "bl_rna"): nt.links.new(a, n.inputs[0])
        else: n.inputs[0].default_value = a
    if b is not None:
        if hasattr(b, "bl_rna"): nt.links.new(b, n.inputs[1])
        else: n.inputs[1].default_value = b
    if scale is not None:
        if hasattr(scale, "bl_rna"): nt.links.new(scale, n.inputs["Scale"])
        else: n.inputs["Scale"].default_value = scale
    return n

def fmath(nt, op, a, b=None):
    n = nt.nodes.new("ShaderNodeMath"); n.operation = op
    if hasattr(a, "bl_rna"): nt.links.new(a, n.inputs[0])
    else: n.inputs[0].default_value = a
    if b is not None:
        if hasattr(b, "bl_rna"): nt.links.new(b, n.inputs[1])
        else: n.inputs[1].default_value = b
    return n

def mat_earth(light_dir):
    """Deep-water token at the patch, lifted toward the surface token at the limb (horizon haze),
    a fake light lifting the lower hemisphere, and a thin ink rim. Emission only (flat/graphic)."""
    m, nt, out = new_mat("earth")
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    lw = nt.nodes.new("ShaderNodeLayerWeight"); lw.inputs["Blend"].default_value = 0.5
    dsurf = tuple(SURF[i] - BG[i] for i in range(3))
    # limb lift: facing^4 * (SURF-BG)
    f3 = fmath(nt, "POWER", lw.outputs["Facing"], 4.0)
    limb = vmath(nt, "SCALE", dsurf, scale=f3.outputs[0])
    # fake light: clamp(dot(N, L)) * 1.0 * (SURF-BG)
    dot = vmath(nt, "DOT_PRODUCT", geo.outputs["Normal"], tuple(light_dir))
    cl = fmath(nt, "MAXIMUM", dot.outputs["Value"], 0.0)
    cl2 = fmath(nt, "MULTIPLY", cl.outputs[0], 1.0)
    lit = vmath(nt, "SCALE", dsurf, scale=cl2.outputs[0])
    # rim: facing^12 * ink * 0.4
    f9 = fmath(nt, "POWER", lw.outputs["Facing"], 12.0)
    f9s = fmath(nt, "MULTIPLY", f9.outputs[0], 0.4)
    rim = vmath(nt, "SCALE", INK, scale=f9s.outputs[0])
    a1 = vmath(nt, "ADD", BG, limb.outputs[0])
    a2 = vmath(nt, "ADD", a1.outputs[0], lit.outputs[0])
    a3 = vmath(nt, "ADD", a2.outputs[0], rim.outputs[0])
    e = nt.nodes.new("ShaderNodeEmission"); e.inputs["Strength"].default_value = 1.0
    nt.links.new(a3.outputs[0], e.inputs["Color"])
    nt.links.new(e.outputs[0], out.inputs["Surface"])
    return m

def mat_atmo():
    """Transparent shell: ink glow that only appears at grazing angles (limb / horizon band)."""
    m, nt, out = new_mat("atmosphere")
    lw = nt.nodes.new("ShaderNodeLayerWeight"); lw.inputs["Blend"].default_value = 0.5
    p = fmath(nt, "POWER", lw.outputs["Facing"], 10.0)
    a = fmath(nt, "MULTIPLY", p.outputs[0], 0.5)
    tr = nt.nodes.new("ShaderNodeBsdfTransparent")
    e = nt.nodes.new("ShaderNodeEmission"); e.inputs["Color"].default_value = (*INK, 1); e.inputs["Strength"].default_value = 1.0
    mix = nt.nodes.new("ShaderNodeMixShader")
    nt.links.new(a.outputs[0], mix.inputs["Fac"])
    nt.links.new(tr.outputs[0], mix.inputs[1]); nt.links.new(e.outputs[0], mix.inputs[2])
    nt.links.new(mix.outputs[0], out.inputs["Surface"])
    m.surface_render_method = "BLENDED"; m.use_backface_culling = True
    m.show_transparent_back = False
    return m

def mat_fade(name, color, strength, alpha_keys):
    """Emission mixed over transparency; alpha driven by a keyframed Value node."""
    m, nt, out = new_mat(name)
    val = nt.nodes.new("ShaderNodeValue"); val.name = "alpha"
    tr = nt.nodes.new("ShaderNodeBsdfTransparent")
    e = nt.nodes.new("ShaderNodeEmission"); e.inputs["Color"].default_value = (*color, 1); e.inputs["Strength"].default_value = strength
    mix = nt.nodes.new("ShaderNodeMixShader")
    nt.links.new(val.outputs[0], mix.inputs["Fac"])
    nt.links.new(tr.outputs[0], mix.inputs[1]); nt.links.new(e.outputs[0], mix.inputs[2])
    nt.links.new(mix.outputs[0], out.inputs["Surface"])
    m.surface_render_method = "BLENDED"; m.show_transparent_back = False
    for f, a in alpha_keys:
        val.outputs[0].default_value = a
        val.outputs[0].keyframe_insert("default_value", frame=f)
    return m

# ---- key geometry vectors -------------------------------------------------------------------
FID_LAT, FID_LON = patch_ll(48.511, -122.64)
P_FID = sph(FID_LAT, FID_LON, R)                        # FID-01 on the (scaled) patch
NRM = P_FID.normalized()                                # local up at FID-01
EAST = Vector((0, 0, 1)).cross(NRM).normalized()
NODE = sph(NODE_LAT, FID_LON, NODE_R)
T_CHORD = (NODE - P_FID).normalized()
# end-camera direction: perpendicular to the chord, in the meridian plane, on the outward side
NRM_P = (NRM - NRM.dot(T_CHORD) * T_CHORD).normalized()
PATCH_C = sph(LATC, LONC, R)                            # frame-1 target (archipelago centre)
PATCH_UP = PATCH_C.normalized()
PATCH_SOUTH = (Vector((0, 0, -1)) - Vector((0, 0, -1)).dot(PATCH_UP) * PATCH_UP).normalized()
print("SHOT4 lean of chord from local vertical: %.1f deg" % math.degrees(math.acos(NRM.dot(T_CHORD))))
print("SHOT4 end camera elevation above patch horizon: %.1f deg" % math.degrees(math.asin(NRM_P.dot(NRM))))

# ---- Earth + atmosphere ---------------------------------------------------------------------
def uv_sphere(name, radius, seg, rings, mat, loc=(0, 0, 0)):
    bpy.ops.mesh.primitive_uv_sphere_add(segments=seg, ring_count=rings, radius=radius, location=loc)
    ob = bpy.context.active_object; ob.name = name
    ob.data.materials.append(mat)
    for p in ob.data.polygons: p.use_smooth = True
    return ob

LIGHT = (0.7 * NRM_P - 0.7 * T_CHORD - 0.3 * EAST).normalized()
earth = uv_sphere("earth", R, 384, 192, mat_earth(LIGHT))
atmo = uv_sphere("atmosphere", R * 1.005, 384, 192, mat_atmo())   # close enough to the limb that the two rims merge

# ---- the archipelago patch -----------------------------------------------------------------
geo = json.loads(GEO.read_text(encoding="utf-8"))
M_LAND = mat_emit("land", SURF, 1.0)
M_EDGE = mat_emit("land_edge", EDGE, 1.2)
M_DOT = mat_emit("site", INK, 1.0)

verts, faces = [], []
outline_curve = bpy.data.curves.new("island_outlines", "CURVE"); outline_curve.dimensions = "3D"
outline_curve.bevel_depth = 0.28; outline_curve.bevel_resolution = 1
outline_curve.materials.append(M_EDGE)
n_isl = 0
for isl in geo["islands"]:
    ring = isl["ring"]
    if len(ring) >= 2 and ring[0] == ring[-1]: ring = ring[:-1]
    if len(ring) < 4: continue
    pts = [sph(*patch_ll(la, lo), R + H_ISL) for la, lo in ring]
    try:
        tris = geometry.tessellate_polygon([pts])
    except Exception as ex:
        print("tessellate failed", isl["name"], ex); continue
    base = len(verts); verts.extend(pts)
    faces.extend([tuple(base + i for i in t) for t in tris])
    spl = outline_curve.splines.new("POLY"); spl.use_cyclic_u = True
    opts = [sph(*patch_ll(la, lo), R + H_OUT) for la, lo in ring]
    spl.points.add(len(opts) - 1)
    for p, v in zip(spl.points, opts): p.co = (v.x, v.y, v.z, 1.0)
    n_isl += 1
me = bpy.data.meshes.new("islands"); me.from_pydata(verts, [], faces); me.update()
me.materials.append(M_LAND)
islands = link(bpy.data.objects.new("islands", me))
link(bpy.data.objects.new("island_outlines", outline_curve))
print("SHOT4 islands built:", n_isl, "verts", len(verts), "tris", len(faces))

# routes: glowing lines coloured by mode
route_mats = {k: mat_emit("route_" + k, v, 2.5) for k, v in MODE_COL.items()}
route_curves = []
for r in geo["routes"]:
    wps = r["waypoints"]
    if len(wps) < 2: continue
    cu = bpy.data.curves.new("route_" + r["leg_id"], "CURVE"); cu.dimensions = "3D"
    cu.bevel_depth = 0.35; cu.bevel_resolution = 1
    cu.materials.append(route_mats.get(r["mode"], route_mats["charter_boat"]))
    spl = cu.splines.new("POLY"); spl.points.add(len(wps) - 1)
    for p, (la, lo) in zip(spl.points, wps):
        v = sph(*patch_ll(la, lo), R + H_ROUTE); p.co = (v.x, v.y, v.z, 1.0)
    link(bpy.data.objects.new("route_" + r["leg_id"], cu)); route_curves.append(cu)

# site dots (ink), FID-01 a little larger
for s_ in geo["sites"]:
    v = sph(*patch_ll(s_["lat"], s_["lon"]), R + H_DOT)
    rad = 1.6 if s_["id"] == "FID-01" else 1.0
    ob = uv_sphere("site_" + s_["id"], rad, 12, 6, M_DOT, loc=tuple(v))
    if s_["id"] == "FID-01": fid_dot = ob

# ---- tether, node, climber ------------------------------------------------------------------
M_TETHER = mat_emit("tether", TETHER, 3.0)
M_NODE = mat_emit("node", TETHER, 3.0)
M_CLIMB = mat_emit("climber", (1.0, 1.0, 1.0), 5.0)

P0 = sph(FID_LAT, FID_LON, R + H_DOT)
CTRL = P0 + NRM * CTRL_H
def bez(u):   # quadratic bezier: vertical out of FID-01, bending toward the node
    return (1 - u) ** 2 * P0 + 2 * u * (1 - u) * CTRL + u * u * NODE
tcu = bpy.data.curves.new("tether", "CURVE"); tcu.dimensions = "3D"
tcu.bevel_depth = 0.4; tcu.bevel_resolution = 2; tcu.resolution_u = 64
tcu.materials.append(M_TETHER)
spl = tcu.splines.new("BEZIER"); spl.bezier_points.add(1)
b0, b1 = spl.bezier_points
b0.co = P0; b1.co = NODE
b0.handle_left_type = b0.handle_right_type = b1.handle_left_type = b1.handle_right_type = "FREE"
b0.handle_right = P0 + (CTRL - P0) * (2 / 3); b0.handle_left = P0 - (CTRL - P0) * (2 / 3)
b1.handle_left = NODE + (CTRL - NODE) * (2 / 3); b1.handle_right = NODE - (CTRL - NODE) * (2 / 3)
tether = link(bpy.data.objects.new("tether", tcu))
node_ob = uv_sphere("node", 90.0, 24, 12, M_NODE, loc=tuple(NODE))
_om = bpy.data.meshes.new("unique")
_om.from_pydata([(1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1.25), (0, 0, -1.25)], [],
                [(0, 2, 4), (2, 1, 4), (1, 3, 4), (3, 0, 4), (2, 0, 5), (1, 2, 5), (3, 1, 5), (0, 3, 5)])
_om.materials.append(M_CLIMB)
climber = link(bpy.data.objects.new("unique_item", _om))
climber.location = tuple(bez(0.008))

# ---- camera -----------------------------------------------------------------------------------
cam_d = bpy.data.cameras.new("cam"); cam_d.lens = LENS; cam_d.sensor_width = 36.0; cam_d.sensor_fit = "HORIZONTAL"
cam_d.clip_end = 200000.0
cam = link(bpy.data.objects.new("camera", cam_d)); sc.camera = cam
HALF_VFOV = math.atan((36.0 * 1080 / 1920) / 2 / LENS)
HALF_HFOV = math.atan(18.0 / LENS)

def look_at(pos, target, up_hint):
    f = (target - pos).normalized()
    r = f.cross(up_hint).normalized()
    u = r.cross(f)
    m = Matrix((( r.x, u.x, -f.x, pos.x),
                ( r.y, u.y, -f.y, pos.y),
                ( r.z, u.z, -f.z, pos.z),
                (0, 0, 0, 1)))
    return m

def cam_coords(m, p):
    """point -> (x, y) in units of frame half-height, depth."""
    inv = m.inverted(); q = inv @ p
    d = -q.z
    return q.x / (d * math.tan(HALF_VFOV)), q.y / (d * math.tan(HALF_VFOV)), d

# frame-1 camera: south of the patch, looking north, 35 deg down, horizon near the top
el1 = math.radians(PITCH1)
# end camera: along NRM_P (perpendicular to the chord so the tether is seen full length and vertical)
dir60 = NRM_P
# solve the end framing: target on the line Earth-centre + k*T_CHORD, distance D, such that the
# bottom of the disc and the node sit at about +-0.86 of the frame half-height.
def end_frame(k, D):
    T = k * T_CHORD; pos = T + D * dir60
    m = look_at(pos, T, NRM)
    yb = cam_coords(m, -T_CHORD * R)[1]
    yn = cam_coords(m, NODE + T_CHORD * 90)[1]
    return yb, yn
k, D = 4500.0, 25000.0
for _ in range(60):
    yb, yn = end_frame(k, D)
    k += (yb + yn) / 2 * D * math.tan(HALF_VFOV) * 0.8
    span = (yn - yb) / 2
    D *= span / 0.86
T60 = k * T_CHORD
D60 = D
print("SHOT4 end framing: target k=%.0f km along chord, distance %.0f km, disc radius ~%.0f px" % (k, D, R / (D * math.tan(HALF_VFOV)) * 540))

ANG1 = el1                                                                   # elevation at frame 1
ANG60 = math.asin(max(-1, min(1, dir60.dot(PATCH_UP))))                      # elevation of end dir seen from patch
h60 = (dir60 - dir60.dot(PATCH_UP) * PATCH_UP)
h60 = h60.normalized() if h60.length > 1e-6 else PATCH_SOUTH
print("SHOT4 azimuth difference between frame-1 and end camera: %.1f deg" % math.degrees(math.acos(max(-1, min(1, h60.dot(PATCH_SOUTH))))))

def cam_state(f):
    u = (max(F_HOLD, min(f, F_PULL_END)) - F_HOLD) / (F_PULL_END - F_HOLD)
    s = ease_out_cubic(u)
    d = math.exp(math.log(D1) + (math.log(D60) - math.log(D1)) * s)
    w = (d - D1) / (D60 - D1)                                   # progress proportional to distance
    el = ANG1 + (ANG60 - ANG1) * w
    hdir = (PATCH_SOUTH * (1 - w) + h60 * w).normalized()
    dirv = (math.cos(el) * hdir + math.sin(el) * PATCH_UP).normalized()
    T = PATCH_C.lerp(T60, w)
    pos = T + dirv * d
    return pos, T, d

for f in range(F0, F1 + 1):
    pos, T, d = cam_state(f)
    m = look_at(pos, T, NRM)
    cam.matrix_world = m
    cam.keyframe_insert("location", frame=f)
    cam.keyframe_insert("rotation_euler", frame=f)
    cam_d.clip_start = max(1.0, 0.015 * d)
    cam_d.keyframe_insert("clip_start", frame=f)
    km_per_px = 2 * d * math.tan(HALF_VFOV) / 1080.0
    # tether width ~2.4 px, climber ~5 px dot, both scaled with camera distance
    tcu.bevel_depth = 1.2 * km_per_px
    tcu.keyframe_insert("bevel_depth", frame=f)
    # routes stay >= ~1.2 px wide so the patch still glows from orbit; FID-01 marker likewise
    for cu in route_curves:
        cu.bevel_depth = max(0.35, 0.6 * km_per_px); cu.keyframe_insert("bevel_depth", frame=f)
    fid_dot.scale = (max(1.0, 1.4 * km_per_px / 1.6),) * 3; fid_dot.keyframe_insert("scale", frame=f)
    uc = 0.008 + 0.86 * smoothstep((f - F_CLIMB0) / (F_CLIMB1 - F_CLIMB0))
    climber.location = bez(uc)
    climber.scale = (6.0 * km_per_px,) * 3
    climber.rotation_euler = (0, 0, f * 0.06)
    climber.keyframe_insert("rotation_euler", frame=f)
    climber.keyframe_insert("location", frame=f)
    climber.keyframe_insert("scale", frame=f)
    if f in (F0, 30, F_PULL_END, F1):
        print("SHOT4 f%03d: dist %.0f km  alt %.0f km  clip %.1f  km/px %.2f" % (f, d, pos.length - R, cam_d.clip_start, km_per_px))

# keys are dense (every frame) with the easing baked in; default interpolation is fine

# ---- end card: dim plane + three text lines, parented to the camera -------------------------
CARD_Z = -1000.0                                   # 1000 km in front of the lens (clip_start at hold ~375 km)
fh = 2 * 1000.0 * math.tan(HALF_VFOV)              # frame height at that depth (km)
fw = fh * 1920 / 1080
keys_dim = [(F_CARD0, 0.0), (F_CARD1, 0.6)]
keys_txt = [(F_CARD0, 0.0), (F_CARD1, 1.0)]
M_DIM = mat_fade("card_dim", BG, 1.0, keys_dim)
M_TXT = mat_fade("card_text", INK, 1.0, keys_txt)

dm = bpy.data.meshes.new("card_dim")
dm.from_pydata([(-fw, -fh, 0), (fw, -fh, 0), (fw, fh, 0), (-fw, fh, 0)], [], [(0, 1, 2, 3)]); dm.update()
dm.materials.append(M_DIM)
dim = link(bpy.data.objects.new("card_dim", dm))
dim.parent = cam; dim.matrix_parent_inverse = Matrix.Identity(4)
dim.location = (0, 0, CARD_Z * 1.08)

font = None
for cand in (r"C:\Windows\Fonts\segoeui.ttf", r"C:\Windows\Fonts\arial.ttf"):
    if os.path.exists(cand):
        try: font = bpy.data.fonts.load(cand); break
        except Exception as ex: print("font load failed", cand, ex)
print("SHOT4 end-card font:", font.name if font else "Blender built-in")

# card sits on the dark disc body, below the tether's foot (y is a fraction of frame height)
CARD = [("Archipelago VesselWatch", 0.075, -0.150),
        ("one crate in  \u2192  ferry to Guemes  \u2192  one item to orbit", 0.044, -0.225),
        ("viz-macro/index.html  \u00b7  every number read from the data, nothing typed", 0.033, -0.282)]
card_obs = [dim]
for i, (body, rel_size, rel_y) in enumerate(CARD):
    tc = bpy.data.curves.new("card_line%d" % i, "FONT")
    tc.body = body; tc.align_x = "CENTER"; tc.align_y = "CENTER"
    tc.size = rel_size * fh
    if font: tc.font = font
    tc.materials.append(M_TXT)
    ob = link(bpy.data.objects.new("card_line%d" % i, tc))
    ob.parent = cam; ob.matrix_parent_inverse = Matrix.Identity(4)
    ob.location = (0, rel_y * fh, CARD_Z)
    card_obs.append(ob)
# hide the card entirely before frame 60 (alpha is 0 anyway; this also skips its draw cost)
for ob in card_obs:
    ob.hide_render = True;  ob.keyframe_insert("hide_render", frame=F0)
    ob.hide_render = False; ob.keyframe_insert("hide_render", frame=F_CARD0)

SC_.add_captions(sc, cam, [(1, 214, 8, "...and rides the space elevator up to orbit")], depth=980.0, lens=LENS)

# ---- bloom via compositor (5.x: node group registered as the scene compositor) ---------------
try:
    ng = bpy.data.node_groups.new("shot4_comp", "CompositorNodeTree")
    ng.interface.new_socket(name="Image", in_out="OUTPUT", socket_type="NodeSocketColor")
    rl = ng.nodes.new("CompositorNodeRLayers")
    gl = ng.nodes.new("CompositorNodeGlare")
    gl.inputs["Type"].default_value = "Bloom"
    gl.inputs["Quality"].default_value = "High"
    gl.inputs["Threshold"].default_value = 0.95
    gl.inputs["Strength"].default_value = 0.3
    gl.inputs["Size"].default_value = 0.5
    go = ng.nodes.new("NodeGroupOutput")
    ng.links.new(rl.outputs["Image"], gl.inputs["Image"])
    ng.links.new(gl.outputs["Image"], go.inputs[0])
    sc.compositing_node_group = ng
    sc.render.use_compositing = True
    print("SHOT4 bloom compositor attached")
except Exception as e:
    print("SHOT4 bloom setup failed, rendering without bloom:", e)
    sc.render.use_compositing = False

# ---- save + render ----------------------------------------------------------------------------
sc.render.filepath = str(FRAMES_DIR) + "/"
bpy.ops.wm.save_as_mainfile(filepath=str(BLEND_PATH))
print("SHOT4 saved", BLEND_PATH)

frames = TEST_FRAMES if TEST_FRAMES else list(range(F0, F1 + 1))
times = []
for f in frames:
    sc.frame_set(f)
    sc.render.filepath = str(FRAMES_DIR / ("%04d.png" % f))
    t0 = time.perf_counter()
    bpy.ops.render.render(write_still=True)
    times.append(time.perf_counter() - t0)
    print("SHOT4 frame %04d rendered in %.2fs" % (f, times[-1]))
print("SHOT4 DONE engine=%s frames=%d mean=%.2fs total=%.1fs" % (sc.render.engine, len(times), sum(times) / len(times), sum(times)))
