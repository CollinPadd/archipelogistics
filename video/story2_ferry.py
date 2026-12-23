"""archipelago STORY cut -- part 2: the county ferry run, Fidalgo -> Guemes -> Fidalgo (360 frames = 12 s).

The three crates from part 1 leave the FID-01 warehouse for the ferry terminal, cross to Guemes,
and go into the Guemes Island Works. The boat comes back with one distinct white item.

Islands, sites, terminals and the sailed ferry track are read from out/network/geography.json.
1 Blender unit = 1 km, STYLE.md projection. Buildings, boat and cargo are drawn larger than life
(about x2.5 / x3) so they read at this distance -- an illustration, not a scale model.

  blender -b --python video/story2_ferry.py
  blender -b --python video/story2_ferry.py -- frames=1,120,240
"""
import bpy, bmesh, json, math, os, sys
from pathlib import Path
from mathutils import Vector, Matrix

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import story_common as C

ROOT = Path(HERE).parent
GEO = ROOT / "out" / "network" / "geography.json"
FRAMES_DIR = os.path.join(HERE, "frames", "story2")
BLEND_OUT = os.path.join(HERE, "story2.blend")
N = 330

# beats
F_DRAY1 = (18, 78)       # crates: FID-01 -> FID terminal
F_BOARD1 = (78, 96)      # crates hop onto the boat
F_SAIL1 = (100, 186)     # boat crosses to Guemes
F_LAND1 = (188, 204)     # crates hop off
F_DRAY2 = (204, 220)     # crates: GUE terminal -> GUE-01
F_INTO = (217, 228)      # crates go into the building
F_OUT = (228, 238)       # the unique item appears
F_DRAY3 = (238, 252)     # unique item: GUE-01 -> GUE terminal
F_BOARD2 = (252, 264)
F_SAIL2 = (266, 316)     # boat returns
F_LAND2 = (316, 330)

LAT0, LON0 = 48.58, -122.84
def P(lat, lon):
    return Vector(((lon - LON0) * math.cos(math.radians(LAT0)) * 111.32, (lat - LAT0) * 110.57, 0.0))

geo = json.loads(GEO.read_text(encoding="utf-8"))
sites = {s["id"]: s for s in geo["sites"]}
FID = P(sites["FID-01"]["lat"], sites["FID-01"]["lon"])
GUE = P(sites["GUE-01"]["lat"], sites["GUE-01"]["lon"])
leg_out = next(r for r in geo["routes"] if r["from"] == "FID-01" and r["to"] == "GUE-01")
leg_back = next(r for r in geo["routes"] if r["from"] == "GUE-01" and r["to"] == "FID-01")
R_OUT = [P(a, b) for a, b in leg_out["waypoints"]]
R_BACK = [P(a, b) for a, b in leg_back["waypoints"]]
TERM_F, TERM_G = R_OUT[0], R_OUT[-1]
NEAR_KM = 9.0
islands = []
for isl in geo["islands"]:
    pts = [P(a, b) for a, b in isl["ring"]]
    if min((p - FID).length for p in pts) <= NEAR_KM:
        islands.append((isl["name"], pts))
print("[story2] islands:", [n for n, _ in islands])

LAND_T = 0.08
Z_TOP = LAND_T

bpy.ops.wm.read_factory_settings(use_empty=True)
sc = bpy.context.scene
sc.name = "story2"
C.render_settings(sc, FRAMES_DIR, N, samples=64)
w = bpy.data.worlds.new("World")
sc.world = w
w.use_nodes = True
w.node_tree.nodes.get("Background").inputs["Color"].default_value = (*C.BG, 1)


def link(o):
    sc.collection.objects.link(o)
    return o


def mat_matte(name, color, emit=0.0, rough=0.9, emit_color=None):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    nt = m.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    b = nt.nodes.new("ShaderNodeBsdfPrincipled")
    b.inputs["Base Color"].default_value = (*color, 1)
    b.inputs["Roughness"].default_value = rough
    b.inputs["Emission Color"].default_value = (*(emit_color or color), 1)
    b.inputs["Emission Strength"].default_value = emit
    nt.links.new(b.outputs[0], out.inputs[0])
    return m


M_WATER = mat_matte("water", C.BG, emit=0.6, rough=0.55)
M_LAND = mat_matte("land", C.SURFACE, emit=0.9, rough=1.0)
M_EDGE = mat_matte("land_edge", C.MID, emit=1.0, rough=0.8)
M_BOX = mat_matte("structure", C.MID, emit=0.25, rough=0.9)
M_ROOF = mat_matte("roof", C.SURFACE, emit=0.5, rough=0.9, emit_color=C.ACCENT)
M_OUTLINE = C.mat_emit("roof_outline", C.ACCENT, 5.0)
M_ROUTE = C.mat_emit("county_route", C.COUNTY, 1.6)
M_DRAY = C.mat_emit("dray", C.INK, 0.5)
M_BOAT = mat_matte("boat", (0.30, 0.34, 0.38), emit=0.35, emit_color=C.INK)
M_LABEL = C.mat_emit("label", C.INK, 1.1)
CRATE_M = {"green": C.mat_emit("crate_green", C.GREEN, 1.5),
           "orange": C.mat_emit("crate_orange", C.ORANGE, 1.25),
           "blue": C.mat_emit("crate_blue", C.BLUE, 1.1)}
M_UNIQUE = C.mat_emit("unique", C.UNIQUE, 4.0)


def prism(name, ring, z0, h, mats, side=1):
    pts = []
    for p in ring:
        q = (p[0], p[1])
        if not pts or abs(q[0] - pts[-1][0]) > 1e-6 or abs(q[1] - pts[-1][1]) > 1e-6:
            pts.append(q)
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
    bmesh.ops.translate(bm, verts=[g for g in res["geom"] if isinstance(g, bmesh.types.BMVert)], vec=(0, 0, h))
    bm.normal_update()
    for face in bm.faces:
        face.material_index = 0 if abs(face.normal.z) > 0.5 else side
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    for m in mats:
        me.materials.append(m)
    return link(bpy.data.objects.new(name, me))


def building(name, c, sx, sy, sz):
    hx, hy = sx / 2, sy / 2
    ring = [(c.x - hx, c.y - hy), (c.x + hx, c.y - hy), (c.x + hx, c.y + hy), (c.x - hx, c.y + hy)]
    o = prism(name, ring, Z_TOP, sz, [M_BOX, M_BOX, M_ROOF])
    for poly in o.data.polygons:
        if poly.normal.z > 0.5:
            poly.material_index = 2
    polyline(name + "_outline", [Vector((x, y, 0)) for x, y in ring], Z_TOP + sz + 0.001, 0.003, M_OUTLINE, cyclic=True)
    return Z_TOP + sz


def polyline(name, pts, z, radius, mat, cyclic=False):
    cu = bpy.data.curves.new(name, "CURVE")
    cu.dimensions = "3D"
    cu.bevel_depth = radius
    cu.bevel_resolution = 2
    cu.use_fill_caps = True
    sp = cu.splines.new("POLY")
    sp.points.add(len(pts) - 1)
    for i, p in enumerate(pts):
        sp.points[i].co = (p.x, p.y, z, 1)
    sp.use_cyclic_u = cyclic
    cu.materials.append(mat)
    return link(bpy.data.objects.new(name, cu))


def cube(name, size, mat):
    s = size / 2
    me = bpy.data.meshes.new(name)
    me.from_pydata([(-s, -s, 0), (s, -s, 0), (s, s, 0), (-s, s, 0), (-s, -s, size), (s, -s, size), (s, s, size), (-s, s, size)],
                   [], [(0, 3, 2, 1), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])
    me.materials.append(mat)
    return link(bpy.data.objects.new(name, me))


def octahedron(name, r, mat):
    v = [(r, 0, 0), (-r, 0, 0), (0, r, 0), (0, -r, 0), (0, 0, r * 1.25), (0, 0, -r * 1.25)]
    f = [(0, 2, 4), (2, 1, 4), (1, 3, 4), (3, 0, 4), (2, 0, 5), (1, 2, 5), (3, 1, 5), (0, 3, 5)]
    me = bpy.data.meshes.new(name)
    me.from_pydata(v, [], f)
    me.materials.append(mat)
    return link(bpy.data.objects.new(name, me))


def label(text, loc, size):
    cu = bpy.data.curves.new("lbl_" + text, "FONT")
    cu.body = text
    cu.size = size
    cu.align_x, cu.align_y = "CENTER", "CENTER"
    font = C.load_font()
    if font:
        cu.font = font
    cu.materials.append(M_LABEL)
    o = link(bpy.data.objects.new("lbl_" + text, cu))
    o.location = loc
    o.rotation_euler = (math.radians(35), 0, 0)   # tilted to face the camera that looks north, 55 deg down
    return o


# ---------------------------------------------------------------- world geometry
me = bpy.data.meshes.new("water")
bm = bmesh.new()
bmesh.ops.create_grid(bm, x_segments=1, y_segments=1, size=60.0)
bm.to_mesh(me)
bm.free()
me.materials.append(M_WATER)
link(bpy.data.objects.new("water", me)).location = (FID.x, FID.y + 4, 0)
for name, pts in islands:
    prism("island_" + name.replace(" ", "_"), pts, 0.0, LAND_T, [M_LAND, M_EDGE])

ROOF_F = building("FID-01", FID, 0.16, 0.12, 0.04)
ROOF_G = building("GUE-01", GUE, 0.11, 0.08, 0.03)
polyline("ferry_track", R_OUT, 0.004, 0.006, M_ROUTE)
polyline("dray_FID", [FID, TERM_F], Z_TOP + 0.004, 0.0035, M_DRAY)
polyline("dray_GUE", [TERM_G, GUE], Z_TOP + 0.004, 0.0035, M_DRAY)
lbl_f = label("Fidalgo warehouse", FID + Vector((-0.05, 0.20, Z_TOP + 0.06)), 0.085)
for fr, hide in ((1, False), (92, True), (300, False)):   # off while the camera is out over the channel
    lbl_f.hide_render = hide
    lbl_f.keyframe_insert("hide_render", frame=fr)
label("Guemes Island", GUE + Vector((0.0, 0.16, Z_TOP + 0.06)), 0.085)

# ---------------------------------------------------------------- boat
BL, BW, BH = 0.19, 0.065, 0.02
boat = prism("boat", [(BL / 2, 0), (BL / 5, BW / 2), (-BL / 2, BW / 2), (-BL / 2, -BW / 2), (BL / 5, -BW / 2)],
             0.0, BH, [M_BOAT, M_BOAT])
DECK = Z_TOP * 0 + BH + 0.002


class Path:
    def __init__(self, pts):
        self.pts = pts
        self.cum = [0.0]
        for a, b in zip(pts, pts[1:]):
            self.cum.append(self.cum[-1] + (b - a).length)

    def at(self, u):
        s = max(0.0, min(1.0, u)) * self.cum[-1]
        for k in range(len(self.pts) - 1):
            if s <= self.cum[k + 1] or k == len(self.pts) - 2:
                L = self.cum[k + 1] - self.cum[k]
                t = 0.0 if L < 1e-9 else (s - self.cum[k]) / L
                a, b = self.pts[k], self.pts[k + 1]
                return a.lerp(b, t), math.atan2(b.y - a.y, b.x - a.x)
        return self.pts[-1], 0.0


P_OUT, P_BACK = Path(R_OUT), Path(R_BACK)
H_OUT = P_OUT.at(0.0)[1]
H_BACK = P_BACK.at(0.0)[1]


def boat_state(f):
    if f < F_SAIL1[0]:
        p, _ = P_OUT.at(0.0)
        return p, H_OUT
    if f <= F_SAIL1[1]:
        return P_OUT.at(C.ramp(f, *F_SAIL1))
    if f < F_SAIL2[0]:
        # swing round at the Guemes slip
        p, _ = P_BACK.at(0.0)
        u = C.ramp(f, F_SAIL1[1] + 4, F_SAIL2[0] - 4)
        h1 = P_OUT.at(1.0)[1]
        dh = (H_BACK - h1 + math.pi) % (2 * math.pi) - math.pi
        return p, h1 + dh * u
    return P_BACK.at(C.ramp(f, *F_SAIL2))


def on_deck(f, k, n):
    """deck slot k of n on the boat at frame f (world position)."""
    p, h = boat_state(f)
    along = (k - (n - 1) / 2) * 0.05
    return p + Vector((math.cos(h) * along, math.sin(h) * along, DECK)), h


def hop(a, b, u, height=0.05):
    p = a.lerp(b, u)
    p.z += height * math.sin(math.pi * u)
    return p


def convoy(a, b, u, k, gap=0.06):
    """crate k of a little convoy travelling a->b (crates trail one another)."""
    d = (b - a)
    L = d.length
    s = max(0.0, min(1.0, u)) * L - k * gap
    s = max(0.0, min(L, s))
    return a + d.normalized() * s if L > 0 else a.copy()


NAMES = ("green", "orange", "blue")
CR = 0.045
crates = {n: cube("crate_" + n, CR, CRATE_M[n]) for n in NAMES}
uniq = octahedron("unique_item", 0.045, M_UNIQUE)
yard_F = FID + Vector((0.14, 0.02, 0))      # just outside the FID-01 doors, toward the terminal
yard_G = GUE + Vector((0.0, -0.07, 0))


def crate_state(n, f):
    k = NAMES.index(n)
    z = Vector((0, 0, Z_TOP))
    if f < F_DRAY1[1]:
        a = yard_F + z
        b = TERM_F + z
        start = a - (b - a).normalized() * (k * 0.06)
        return convoy(start, b + (b - a).normalized() * 0, C.ramp(f, *F_DRAY1), 0), 1.0
    if f < F_BOARD1[1]:
        u = C.ramp(f, F_BOARD1[0] + k * 3, F_BOARD1[1] - (2 - k) * 3)
        tgt, _ = on_deck(f, k, 3)
        return hop(TERM_F + z, tgt, u), 1.0
    if f < F_LAND1[0]:
        return on_deck(f, k, 3)[0], 1.0
    if f < F_LAND1[1]:
        u = C.ramp(f, F_LAND1[0] + k * 2, F_LAND1[1] - (2 - k) * 2)
        return hop(on_deck(f, k, 3)[0], TERM_G + z, u), 1.0
    if f < F_INTO[1]:
        p = convoy(TERM_G + z, yard_G + z, C.ramp(f, *F_DRAY2) * 1.0 + k * 0.0, k, gap=0.05)
        s = 1.0 - C.ramp(f, F_INTO[0] + k * 3, F_INTO[1] - (2 - k) * 2)
        if f >= F_INTO[0]:
            p = p.lerp(GUE + Vector((0, 0, ROOF_G * 0.5)), 1 - s)
        return p, s
    return GUE.copy(), 0.0


def unique_state(f):
    z = Vector((0, 0, Z_TOP + 0.04))
    if f < F_OUT[0]:
        return GUE + z, 0.0
    if f < F_DRAY3[0]:
        return GUE + z + Vector((0, -0.04, 0)) * C.ramp(f, *F_OUT), C.ramp(f, *F_OUT, ease=C.smoothstep)
    if f < F_BOARD2[0]:
        return GUE.lerp(TERM_G, C.ramp(f, *F_DRAY3)) + z + Vector((0, -0.04, 0)) * (1 - C.ramp(f, *F_DRAY3)), 1.0
    if f < F_BOARD2[1]:
        return hop(TERM_G + z, on_deck(f, 1, 3)[0] + Vector((0, 0, 0.04)), C.ramp(f, *F_BOARD2)), 1.0
    if f < F_LAND2[0]:
        return on_deck(f, 1, 3)[0] + Vector((0, 0, 0.04)), 1.0
    return hop(on_deck(f, 1, 3)[0] + Vector((0, 0, 0.04)), TERM_F + z, C.ramp(f, *F_LAND2)), 1.0


focus = []
for f in range(1, N + 1):
    p, h = boat_state(f)
    boat.location = (p.x, p.y, 0.001)
    boat.rotation_euler = (0, 0, h)
    boat.keyframe_insert("location", frame=f)
    boat.keyframe_insert("rotation_euler", frame=f)
    pts = []
    for n in NAMES:
        cp, s = crate_state(n, f)
        ob = crates[n]
        ob.location = cp
        ob.scale = (max(s, 1e-3),) * 3
        _, bh = on_deck(f, 0, 3)
        ob.rotation_euler = (0, 0, bh if F_BOARD1[0] <= f < F_LAND1[1] else 0)
        for key in ("location", "scale", "rotation_euler"):
            ob.keyframe_insert(key, frame=f)
        if s > 0.01:
            pts.append(cp)
    up, us = unique_state(f)
    uniq.location = up
    uniq.scale = (max(us, 1e-3),) * 3
    uniq.rotation_euler = (0, 0, f * 0.06)
    for key in ("location", "scale", "rotation_euler"):
        uniq.keyframe_insert(key, frame=f)
    if f >= F_OUT[0]:
        focus.append(up.copy())
    elif pts:
        focus.append(sum(pts, Vector()) / len(pts))
    else:
        focus.append(GUE.copy())

for ob in [boat, uniq] + list(crates.values()):
    act = ob.animation_data.action
    fcs = list(act.fcurves) if hasattr(act, "fcurves") else \
        [fc for l in act.layers for s in l.strips for cb in s.channelbags for fc in cb.fcurves]
    for fc in fcs:
        for kp in fc.keyframe_points:
            kp.interpolation = "LINEAR"

# ---------------------------------------------------------------- lights
def sun(name, energy, elev, az):
    L = bpy.data.lights.new(name, "SUN")
    L.energy = energy
    L.angle = math.radians(8)
    o = link(bpy.data.objects.new(name, L))
    o.rotation_euler = (math.radians(90 - elev), 0, math.radians(-az + 180))
sun("rim_sun", 1.6, 22, 150)
sun("fill_sun", 0.6, 75, 200)

# ---------------------------------------------------------------- camera: follows the cargo
cam_d = bpy.data.cameras.new("cam")
cam_d.lens = 40
cam_d.sensor_width = 36
cam_d.clip_start = 0.01
cam_d.clip_end = 500
cam = link(bpy.data.objects.new("cam", cam_d))
sc.camera = cam
W = 30
smooth = []
for i in range(N):
    win = focus[max(0, i - W): i + W + 1]
    smooth.append(sum(win, Vector()) / len(win))
DKEYS = [(1, 1.7), (70, 3.2), (140, 4.0), (200, 3.6), (240, 3.4), (285, 3.8), (330, 3.4)]


def dist(f):
    for (fa, a), (fb, b) in zip(DKEYS, DKEYS[1:]):
        if f <= fb:
            return a + (b - a) * C.smootherstep((f - fa) / (fb - fa))
    return DKEYS[-1][1]


PITCH = math.radians(55)
for f in range(1, N + 1):
    T = smooth[f - 1]
    D = dist(f)
    pos = T + Vector((0.0, -D * math.cos(PITCH), D * math.sin(PITCH)))
    cam.location = pos
    cam.rotation_euler = (T - pos).to_track_quat("-Z", "Y").to_euler()
    cam.keyframe_insert("location", frame=f)
    cam.keyframe_insert("rotation_euler", frame=f)

C.add_captions(sc, cam, [
    (6, 196, 5, "A county ferry carries all three to Guemes Island"),
    (198, N, 6, "It comes back with one unique item"),
], depth=0.05, lens=cam_d.lens)
C.add_bloom(sc, threshold=0.9, strength=0.35, size=0.55)

if __name__ == "__main__":
    C.run(sc, FRAMES_DIR, BLEND_OUT, C.parse_frames(sys.argv), "story2")
