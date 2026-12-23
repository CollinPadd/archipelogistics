"""archipelago concept video -- SHOT 2: from the FID-01 roof to the Guemes channel.

Run headless:
  "C:/Program Files/Blender Foundation/Blender 5.3/blender.exe" -b --python video/shot2_island.py
  ... -- --test        (renders only frames 1, 60 and 120, for a look)

Everything geographic is read from out/network/geography.json (STYLE.md: read it, do not type it).
Units: 1 Blender unit = 1 km. Projection: local equirectangular from STYLE.md.
"""
import bpy, bmesh, json, math, sys, time
from pathlib import Path
from mathutils import Vector

ROOT = Path(__file__).resolve().parents[1]
GEO = ROOT / "out" / "network" / "geography.json"
FRAMES_DIR = ROOT / "video" / "frames" / "shot2"
BLEND_PATH = ROOT / "video" / "shot2.blend"

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
TEST = "--test" in argv

# ---------- palette (STYLE.md, linear) ----------
BG      = (0.004, 0.007, 0.011)
LAND    = (0.018, 0.031, 0.043)
EDGE    = (0.044, 0.073, 0.095)
INK     = (0.79, 0.84, 0.89)
ACCENT  = (0.07, 0.45, 0.80)
COUNTY  = (0.07, 0.60, 0.32)

# ---------- projection (STYLE.md) ----------
LAT0, LON0 = 48.58, -122.84
def P(lat, lon):
    return ((lon - LON0) * math.cos(math.radians(LAT0)) * 111.32,
            (lat - LAT0) * 110.57)

# ---------- data ----------
geo = json.loads(GEO.read_text(encoding="utf-8"))
sites = {s["id"]: s for s in geo["sites"]}
FID = P(sites["FID-01"]["lat"], sites["FID-01"]["lon"])
GUE = P(sites["GUE-01"]["lat"], sites["GUE-01"]["lon"])
ferry = next(r for r in geo["routes"] if r["mode"] == "county_ferry"
             and r["from"] == "FID-01" and r["to"] == "GUE-01")
ROUTE = [P(a, b) for a, b in ferry["waypoints"]]
NEAR_KM = 8.0
islands = []
for isl in geo["islands"]:
    pts = [P(a, b) for a, b in isl["ring"]]
    d = min(math.hypot(x - FID[0], y - FID[1]) for x, y in pts)
    if d <= NEAR_KM:
        islands.append((isl["name"], pts))
print("SHOT2 islands:", [n for n, _ in islands])
print("SHOT2 FID", FID, "GUE", GUE, "route", ROUTE)

LAND_T = 0.08          # island thickness (km)
Z_TOP = LAND_T
Z_LINE = Z_TOP + 0.004

# ---------- scene reset ----------
bpy.ops.wm.read_factory_settings(use_empty=True)
sc = bpy.context.scene
sc.render.engine = "BLENDER_EEVEE"
sc.render.resolution_x, sc.render.resolution_y = 1920, 1080
sc.render.resolution_percentage = 100
sc.render.fps = 30
sc.frame_start, sc.frame_end = 1, 120
sc.render.image_settings.file_format = "PNG"
sc.render.image_settings.color_mode = "RGB"
sc.render.image_settings.color_depth = "8"
sc.render.film_transparent = False
sc.view_settings.view_transform = "Standard"
sc.view_settings.look = "None"
sc.view_settings.exposure = 0.0
ev = sc.eevee
ev.taa_render_samples = 64
ev.use_shadows = False
ev.use_raytracing = False

# world
w = bpy.data.worlds.new("World"); sc.world = w
w.use_nodes = True
bgn = w.node_tree.nodes.get("Background")
bgn.inputs["Color"].default_value = (*BG, 1)
bgn.inputs["Strength"].default_value = 1.0

# ---------- materials ----------
def mat_matte(name, color, emit=0.0, rough=0.9, emit_color=None):
    m = bpy.data.materials.new(name); m.use_nodes = True
    nt = m.node_tree; nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    bsdf.inputs["Base Color"].default_value = (*color, 1)
    bsdf.inputs["Roughness"].default_value = rough
    bsdf.inputs["Emission Color"].default_value = (*(emit_color or color), 1)
    bsdf.inputs["Emission Strength"].default_value = emit
    nt.links.new(bsdf.outputs[0], out.inputs[0])
    return m

def mat_emit(name, color, strength):
    m = bpy.data.materials.new(name); m.use_nodes = True
    nt = m.node_tree; nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    e = nt.nodes.new("ShaderNodeEmission")
    e.inputs["Color"].default_value = (*color, 1)
    e.inputs["Strength"].default_value = strength
    nt.links.new(e.outputs[0], out.inputs[0])
    return m

M_WATER = mat_matte("water", BG, emit=0.6, rough=0.55)
M_LAND  = mat_matte("land", LAND, emit=0.7, rough=1.0)
M_EDGE  = mat_matte("land_edge", EDGE, emit=0.9, rough=0.8)
M_BOX   = mat_matte("structure", BG, emit=0.0, rough=0.9)
M_ROOF  = mat_matte("roof", BG, emit=0.12, rough=0.9, emit_color=ACCENT)
M_OUTLINE = mat_emit("roof_outline", ACCENT, 7.0)
M_OUTLINE2 = mat_emit("roof_outline_gue", ACCENT, 4.0)
M_ROUTE = mat_emit("county_route", COUNTY, 3.0)
M_BOAT  = mat_emit("boat", COUNTY, 12.0)

# wake: faint ink, alpha fading along local -X (mesh is built on x in [-1, 0])
M_WAKE = bpy.data.materials.new("wake"); M_WAKE.use_nodes = True
M_WAKE.surface_render_method = "BLENDED"
nt = M_WAKE.node_tree; nt.nodes.clear()
out = nt.nodes.new("ShaderNodeOutputMaterial")
mix = nt.nodes.new("ShaderNodeMixShader")
tr = nt.nodes.new("ShaderNodeBsdfTransparent")
em = nt.nodes.new("ShaderNodeEmission")
em.inputs["Color"].default_value = (*INK, 1); em.inputs["Strength"].default_value = 1.4
tc = nt.nodes.new("ShaderNodeTexCoord")
sep = nt.nodes.new("ShaderNodeSeparateXYZ")
add = nt.nodes.new("ShaderNodeMath"); add.operation = "ADD"; add.inputs[1].default_value = 1.0; add.use_clamp = True
pw = nt.nodes.new("ShaderNodeMath"); pw.operation = "POWER"; pw.inputs[1].default_value = 2.0
mul = nt.nodes.new("ShaderNodeMath"); mul.operation = "MULTIPLY"; mul.inputs[1].default_value = 0.55
nt.links.new(tc.outputs["Object"], sep.inputs[0])
nt.links.new(sep.outputs["X"], add.inputs[0])
nt.links.new(add.outputs[0], pw.inputs[0])
nt.links.new(pw.outputs[0], mul.inputs[0])
nt.links.new(mul.outputs[0], mix.inputs["Fac"])
nt.links.new(tr.outputs[0], mix.inputs[1])
nt.links.new(em.outputs[0], mix.inputs[2])
nt.links.new(mix.outputs[0], out.inputs[0])

# ---------- geometry helpers ----------
def link(obj):
    sc.collection.objects.link(obj); return obj

def prism_from_ring(name, ring, z0, height, mats, side_mat_index=1):
    """Flat polygon ring (x, y) -> extruded prism. Top faces mat 0, sides mat side_mat_index."""
    pts = []
    for p in ring:
        if not pts or (abs(p[0] - pts[-1][0]) > 1e-6 or abs(p[1] - pts[-1][1]) > 1e-6):
            pts.append(p)
    if len(pts) > 1 and abs(pts[0][0] - pts[-1][0]) < 1e-6 and abs(pts[0][1] - pts[-1][1]) < 1e-6:
        pts.pop()
    bm = bmesh.new()
    vs = [bm.verts.new((x, y, z0)) for x, y in pts]
    f = bm.faces.new(vs)
    bm.normal_update()
    if f.normal.z < 0:
        bmesh.ops.reverse_faces(bm, faces=[f])
    bmesh.ops.triangulate(bm, faces=[f], ngon_method="EAR_CLIP")
    res = bmesh.ops.extrude_face_region(bm, geom=bm.faces[:])
    newv = [g for g in res["geom"] if isinstance(g, bmesh.types.BMVert)]
    bmesh.ops.translate(bm, verts=newv, vec=(0, 0, height))
    bm.normal_update()
    for face in bm.faces:
        face.material_index = 0 if abs(face.normal.z) > 0.5 else side_mat_index
    me = bpy.data.meshes.new(name); bm.to_mesh(me); bm.free()
    for m in mats: me.materials.append(m)
    return link(bpy.data.objects.new(name, me))

def box(name, cx, cy, z0, sx, sy, sz, mats, roof_mat_index=None):
    hx, hy = sx / 2, sy / 2
    ring = [(cx - hx, cy - hy), (cx + hx, cy - hy), (cx + hx, cy + hy), (cx - hx, cy + hy)]
    o = prism_from_ring(name, ring, z0, sz, mats, side_mat_index=1)
    if roof_mat_index is not None:
        for poly in o.data.polygons:
            if poly.normal.z > 0.5: poly.material_index = roof_mat_index
    return o

def polyline(name, pts, z, radius, mat, cyclic=False):
    cu = bpy.data.curves.new(name, "CURVE"); cu.dimensions = "3D"
    cu.bevel_depth = radius; cu.bevel_resolution = 3; cu.use_fill_caps = True
    sp = cu.splines.new("POLY"); sp.points.add(len(pts) - 1)
    for i, (x, y) in enumerate(pts):
        sp.points[i].co = (x, y, z, 1)
    sp.use_cyclic_u = cyclic
    cu.materials.append(mat)
    return link(bpy.data.objects.new(name, cu))

# ---------- world geometry ----------
# water
me = bpy.data.meshes.new("water")
bm = bmesh.new(); bmesh.ops.create_grid(bm, x_segments=1, y_segments=1, size=60.0)
bm.to_mesh(me); bm.free(); me.materials.append(M_WATER)
water = link(bpy.data.objects.new("water", me)); water.location = (FID[0], FID[1] + 4, 0)

# islands
for name, pts in islands:
    prism_from_ring("island_" + name.replace(" ", "_"), pts, 0.0, LAND_T, [M_LAND, M_EDGE])

# FID-01 warehouse: 64 x 48 x 16 m, dark box, accent outline on the roof
WX, WY = FID
WSX, WSY, WSZ = 0.064, 0.048, 0.016
box("FID-01", WX, WY, Z_TOP, WSX, WSY, WSZ, [M_BOX, M_BOX, M_ROOF], roof_mat_index=2)
ROOF_Z = Z_TOP + WSZ
outline_pts = [(WX - WSX/2, WY - WSY/2), (WX + WSX/2, WY - WSY/2), (WX + WSX/2, WY + WSY/2), (WX - WSX/2, WY + WSY/2)]
polyline("FID-01_roof_outline", outline_pts, ROOF_Z + 0.0005, 0.0012, M_OUTLINE, cyclic=True)

# GUE-01: smaller lit box
GX, GY = GUE
GSX, GSY, GSZ = 0.040, 0.030, 0.012
box("GUE-01", GX, GY, Z_TOP, GSX, GSY, GSZ, [M_BOX, M_BOX, M_ROOF], roof_mat_index=2)
g_pts = [(GX - GSX/2, GY - GSY/2), (GX + GSX/2, GY - GSY/2), (GX + GSX/2, GY + GSY/2), (GX - GSX/2, GY + GSY/2)]
polyline("GUE-01_roof_outline", g_pts, Z_TOP + GSZ + 0.0005, 0.001, M_OUTLINE2, cyclic=True)

# county ferry sailed track (OSM way, from the data)
polyline("route_" + ferry["leg_id"], ROUTE, Z_LINE, 0.004, M_ROUTE)
# drayage stubs only if the data carries them (it does not, as of this file)
for key in ("dray_from", "dray_to"):
    if key in ferry and ferry[key]:
        stub = [P(a, b) for a, b in ferry[key]]
        polyline("stub_" + key, stub, Z_LINE, 0.0025, M_ROUTE)

# ---------- boat + wake ----------
BL, BW, BH = 0.062, 0.022, 0.007
boat_ring = [(BL/2, 0), (BL/6, BW/2), (-BL/2, BW/2), (-BL/2, -BW/2), (BL/6, -BW/2)]
boat = prism_from_ring("boat", boat_ring, 0.0, BH, [M_BOAT, M_BOAT])
boat.location.z = Z_TOP + 0.001

wme = bpy.data.meshes.new("wake")
bm = bmesh.new()
wv = [bm.verts.new(v) for v in [(0, -BW/2*0.9, 0), (0, BW/2*0.9, 0), (-1, BW*1.6, 0), (-1, -BW*1.6, 0)]]
bm.faces.new(wv); bm.to_mesh(wme); bm.free(); wme.materials.append(M_WAKE)
wake = link(bpy.data.objects.new("wake", wme))
wake.parent = boat
wake.location = (-BL/2, 0, 0.0005)
wake.scale = (0.001, 1, 1)   # grows after departure

# route arc-length parameterisation
seg_len = [math.dist(ROUTE[i], ROUTE[i+1]) for i in range(len(ROUTE) - 1)]
total = sum(seg_len)
def route_at(s):
    s = max(0.0, min(total, s * total))
    for i, L in enumerate(seg_len):
        if s <= L or i == len(seg_len) - 1:
            t = s / L if L > 0 else 0
            a, b = ROUTE[i], ROUTE[i+1]
            return (a[0] + (b[0]-a[0])*t, a[1] + (b[1]-a[1])*t), math.atan2(b[1]-a[1], b[0]-a[0])
        s -= L

DEPART, END_F = 30, 120
ACCEL = 1/3  # fraction of the run spent accelerating from rest
def boat_progress(f):
    if f <= DEPART: return 0.0
    t = (f - DEPART) / (END_F - DEPART)
    d = (t*t/(2*ACCEL)) if t < ACCEL else (ACCEL/2 + (t - ACCEL))
    return 0.5 * d / (1 - ACCEL/2)      # exactly 0.5 (mid-channel) at frame 120

for f in range(1, 121):
    (x, y), hdg = route_at(boat_progress(f))
    boat.location.x, boat.location.y = x, y
    boat.rotation_euler = (0, 0, hdg)
    boat.keyframe_insert("location", frame=f)
    boat.keyframe_insert("rotation_euler", frame=f)
    ws = 0.001 if f <= DEPART else min(1.0, (f - DEPART) / 40.0) ** 0.7
    wake.scale = (0.28 * ws, 1, 1)
    wake.keyframe_insert("scale", frame=f)

# ---------- lights ----------
def sun(name, color, energy, elev_deg, az_deg):
    L = bpy.data.lights.new(name, "SUN"); L.color = color; L.energy = energy; L.angle = math.radians(8)
    o = link(bpy.data.objects.new(name, L))
    # light arrives FROM azimuth az (0 = from north, 90 = from east) at elevation elev
    o.rotation_euler = (math.radians(90 - elev_deg), 0, math.radians(-az_deg + 180))
    return o
sun("rim_sun", (0.85, 0.92, 1.0), 1.6, 22, 150)    # low, from the SSE: lights the shore faces the camera sees
sun("fill_sun", (0.9, 0.95, 1.0), 0.45, 75, 200)   # faint overhead fill

# ---------- camera: one continuous eased move ----------
cam_d = bpy.data.cameras.new("cam"); cam_d.lens = 40; cam_d.sensor_width = 36
cam_d.clip_start = 0.01; cam_d.clip_end = 500
cam = link(bpy.data.objects.new("cam", cam_d)); sc.camera = cam

ROOF_C = Vector((WX, WY, ROOF_Z))
T_END = Vector((FID[0] + 0.8, FID[1] + 3.3, 0.0))
D0, D1 = 0.25, 15.0
PITCH0, PITCH1 = 88.0, 55.0

def smootherstep(t):
    return t*t*t*(t*(t*6 - 15) + 10)

for f in range(1, 121):
    s = smootherstep((f - 1) / 119.0)
    D = math.exp(math.log(D0) + (math.log(D1) - math.log(D0)) * s)
    g = (D - D0) / (D1 - D0)                       # target drifts north only as the view widens
    T = ROOF_C.lerp(T_END, g)
    pitch = math.radians(PITCH0 + (PITCH1 - PITCH0) * s)
    pos = T + Vector((0.0, -D * math.cos(pitch), D * math.sin(pitch)))
    cam.location = pos
    cam.rotation_euler = (T - pos).to_track_quat("-Z", "Y").to_euler()
    cam.keyframe_insert("location", frame=f)
    cam.keyframe_insert("rotation_euler", frame=f)

# ---------- bloom via compositor (5.x: node group + group output) ----------
try:
    ng = bpy.data.node_groups.new("shot2_comp", "CompositorNodeTree")
    ng.interface.new_socket(name="Image", in_out="OUTPUT", socket_type="NodeSocketColor")
    rl = ng.nodes.new("CompositorNodeRLayers")
    gl = ng.nodes.new("CompositorNodeGlare")
    gl.inputs["Type"].default_value = "Bloom"
    gl.inputs["Quality"].default_value = "High"
    gl.inputs["Threshold"].default_value = 0.9
    gl.inputs["Strength"].default_value = 0.35
    gl.inputs["Size"].default_value = 0.55
    go = ng.nodes.new("NodeGroupOutput")
    ng.links.new(rl.outputs["Image"], gl.inputs["Image"])
    ng.links.new(gl.outputs["Image"], go.inputs[0])
    sc.compositing_node_group = ng
    sc.render.use_compositing = True
    print("SHOT2 bloom compositor attached")
except Exception as e:
    print("SHOT2 bloom setup failed, rendering without bloom:", e)
    sc.render.use_compositing = False

# ---------- save + render ----------
sc.render.filepath = str(FRAMES_DIR) + "/"
bpy.ops.wm.save_as_mainfile(filepath=str(BLEND_PATH))
print("SHOT2 saved", BLEND_PATH)

t0 = time.perf_counter()
if TEST:
    for f in (1, 60, 120):
        sc.frame_set(f)
        sc.render.filepath = str(FRAMES_DIR / f"test_{f:04d}.png")
        bpy.ops.render.render(write_still=True)
    n = 3
else:
    bpy.ops.render.render(animation=True)
    n = 120
dt = time.perf_counter() - t0
print(f"SHOT2 RENDER engine={sc.render.engine} frames={n} total={dt:.1f}s mean={dt/n:.2f}s/frame")
