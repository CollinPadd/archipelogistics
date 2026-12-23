"""archipelago STORY cut -- part 1: inside FID-01 (330 frames = 11 s @ 30 fps).

A green crate comes off a trailer at a dock door, a forklift carries it down an aisle and it is
lifted into its rack slot. Then it is picked again together with an orange and a blue crate
and the three forklifts bring them to the staging lanes by the dock.

Layout, slots, aisle graph and the forklift routes are read from out/FID-01/timeline.json
(the putaway / pick tasks named below). Only floor 1 is drawn, so nothing hides the floor.

  blender -b --python video/story1_warehouse.py                 # all 330 frames
  blender -b --python video/story1_warehouse.py -- frames=1,120  # spot check
"""
import bpy, json, math, os, sys, zlib
from collections import deque
from mathutils import Vector

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import story_common as C

ROOT = os.path.dirname(HERE)
DATA = os.path.join(ROOT, "out", "FID-01", "timeline.json")
FRAMES_DIR = os.path.join(HERE, "frames", "story1")
BLEND_OUT = os.path.join(HERE, "story1.blend")
N = 330

# tasks from the timeline that carry the story (all floor 1)
GREEN_PUTAWAY = 14      # DOCK-04 -> 1-A3-008-4AL (top level, aisle 3)
ORANGE_PICK = 116       # 1-A2-006-1BR -> staging
BLUE_PICK = 122         # 1-A2-010-3BR -> staging

# beats (frames)
F_UNLOAD = (20, 55)     # crate slides off the trailer onto the forklift
F_DRIVE1 = (60, 168)    # forklift drives the putaway route
F_LIFT = (170, 200)     # crate rises into its slot
F_PICK = (212, 240)     # all three crates come down onto forklifts
F_DRIVE2 = (245, 315)   # three forklifts drive to staging
F_APPEAR = (196, 210)   # orange / blue forklifts roll in


def fcurves_of(ob):
    act = ob.animation_data.action
    if hasattr(act, "fcurves"):
        return list(act.fcurves)
    return [fc for layer in act.layers for strip in layer.strips for cb in strip.channelbags for fc in cb.fcurves]


def box(name, b, mat, coll):
    return boxes(name, [b], mat, coll)


def boxes(name, bs, mat, coll):
    verts, faces = [], []
    for (x0, y0, z0, x1, y1, z1) in bs:
        k = len(verts)
        verts += [(x0, y0, z0), (x1, y0, z0), (x1, y1, z0), (x0, y1, z0),
                  (x0, y0, z1), (x1, y0, z1), (x1, y1, z1), (x0, y1, z1)]
        faces += [(k, k + 3, k + 2, k + 1), (k + 4, k + 5, k + 6, k + 7), (k, k + 1, k + 5, k + 4),
                  (k + 1, k + 2, k + 6, k + 5), (k + 2, k + 3, k + 7, k + 6), (k + 3, k, k + 4, k + 7)]
    me = bpy.data.meshes.new(name)
    me.from_pydata(verts, [], faces)
    me.update()
    ob = bpy.data.objects.new(name, me)
    ob.data.materials.append(mat)
    coll.objects.link(ob)
    return ob


def cbox(cx, cy, z0, sx, sy, sz):
    return (cx - sx / 2, cy - sy / 2, z0, cx + sx / 2, cy + sy / 2, z0 + sz)


def centred_mesh(name, sx, sy, sz, mat, coll):
    """Box with its origin at the bottom centre, so location = floor point."""
    return box(name, (-sx / 2, -sy / 2, 0, sx / 2, sy / 2, sz), mat, coll)


def min_gap(values):
    vs = sorted(set(round(v, 4) for v in values))
    return min(b - a for a, b in zip(vs, vs[1:]))


def mat_matte(name, rgb, rough=0.85):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    bsdf = m.node_tree.nodes.get("Principled BSDF")
    bsdf.inputs["Base Color"].default_value = (*rgb, 1.0)
    bsdf.inputs["Roughness"].default_value = rough
    bsdf.inputs["Specular IOR Level"].default_value = 0.2
    return m


class Path:
    def __init__(self, pts):
        self.pts = [Vector(p) for p in pts]
        self.cum = [0.0]
        for a, b in zip(self.pts, self.pts[1:]):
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


def build():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scn = bpy.context.scene
    scn.name = "story1"
    coll = scn.collection

    T = json.load(open(DATA, encoding="utf-8"))
    G = T["geometry"]
    SC = {c: i for i, c in enumerate(G["slot_columns"])}
    NC = {c: i for i, c in enumerate(G["node_columns"])}
    EC = {c: i for i, c in enumerate(G["edge_columns"])}
    slots, nodes, edges = G["slots"], G["nodes"], G["edges"]
    slot_by_id = {s[SC["slot_id"]]: s for s in slots}
    tasks = {t["seq"]: t for t in T["tasks"]}

    def npos(i):
        n = nodes[i]
        return Vector((n[NC["x_m"]], n[NC["y_m"]], 0.0))

    def spos(sid):
        s = slot_by_id[sid]
        return Vector((s[SC["x_m"]], s[SC["y_m"]], s[SC["z_m"]]))

    M = dict(
        floor=mat_matte("floor", C.BG, 0.95),
        slab=mat_matte("slab", C.SURFACE, 0.95),
        pallet=mat_matte("pallet", C.SURFACE, 0.8),
        steel=mat_matte("steel", C.MID, 0.6),
        wall=mat_matte("wall", C.SURFACE, 0.9),
        trailer=mat_matte("trailer", C.MID, 0.7),
        fork=mat_matte("forklift", (0.30, 0.34, 0.38), 0.5),
        aisle=C.mat_emit("aisle_line", C.ACCENT, 0.6),
        lintel=C.mat_emit("door_lintel", C.INK, 1.2),
        stage=C.mat_emit("staging", C.INK, 0.06),
        green=C.mat_emit("crate_green", C.GREEN, 1.25),
        orange=C.mat_emit("crate_orange", C.ORANGE, 1.05),
        blue=C.mat_emit("crate_blue", C.BLUE, 0.9),
    )

    # ------------------------------------------------------------ racks (floor 1)
    green_t, orange_t, blue_t = tasks[GREEN_PUTAWAY], tasks[ORANGE_PICK], tasks[BLUE_PICK]
    story_slots = {green_t["to_slot"], orange_t["from_slot"], blue_t["from_slot"]}
    rack = [s for s in slots if s[SC["zone_id"]].startswith(("RACK", "PICK")) and s[SC["floor"]] == 1]
    pitch_x = min_gap(s[SC["x_m"]] for s in rack)
    face_gap = min_gap(s[SC["y_m"]] for s in rack)
    lvl_gap = min_gap(s[SC["z_m"]] for s in rack)
    pw, pd, ph = pitch_x - 0.2, face_gap - 0.2, lvl_gap - 0.4
    # the store is fairly full: every other slot holds a dark pallet, the story slots are kept free
    pal = [cbox(s[SC["x_m"]], s[SC["y_m"]], s[SC["z_m"]] + 0.15, pw, pd, ph) for i, s in enumerate(rack)
           if s[SC["slot_id"]] not in story_slots and (zlib.crc32(s[SC["slot_id"]].encode()) % 3)]
    boxes("pallets", pal, M["pallet"], coll)
    bays = {}
    for s in rack:
        bays.setdefault((round(s[SC["y_m"]], 3), s[SC["bay"]]), []).append(s)
    steel, post = [], 0.12
    for (y, bay), ss in bays.items():
        xs = [s[SC["x_m"]] for s in ss]
        zs = [s[SC["z_m"]] for s in ss]
        x0, x1 = min(xs) - pitch_x / 2, max(xs) + pitch_x / 2
        zt = max(zs) + lvl_gap
        for x in (x0, x1):
            steel.append((x - post / 2, y - pd / 2, 0, x + post / 2, y - pd / 2 + post, zt))
            steel.append((x - post / 2, y + pd / 2 - post, 0, x + post / 2, y + pd / 2, zt))
        for z in sorted(set(zs)):
            if z > 0:
                steel.append((x0, y - pd / 2, z, x1, y - pd / 2 + post, z + post))
                steel.append((x0, y + pd / 2 - post, z, x1, y + pd / 2, z + post))
    boxes("rack_steel", steel, M["steel"], coll)

    # ----------------------------------------------------------- floor & walls
    bb = G["bbox_m"]
    cx, cy = (bb["x0"] + bb["x1"]) / 2, (bb["y0"] + bb["y1"]) / 2
    box("floor", (cx - 400, cy - 400, -0.01, cx + 400, cy + 400, 0.0), M["floor"], coll)
    m = 2.5
    box("footprint", (bb["x0"] - m, bb["y0"] - m, 0.0, bb["x1"] + m, bb["y1"] + m, 0.005), M["slab"], coll)

    quads, hw = [], 0.06
    for e in edges:
        a, b = nodes[e[EC["from"]]], nodes[e[EC["to"]]]
        if e[EC["kind"]] not in ("aisle", "cross_aisle") or a[NC["floor"]] != 1 or b[NC["floor"]] != 1:
            continue
        pa, pb = npos(e[EC["from"]]), npos(e[EC["to"]])
        d = pb - pa
        if d.length < 1e-6:
            continue
        n = Vector((-d.y, d.x, 0)).normalized() * hw
        z = 0.012
        quads.append([(pa.x - n.x, pa.y - n.y, z), (pb.x - n.x, pb.y - n.y, z),
                      (pb.x + n.x, pb.y + n.y, z), (pa.x + n.x, pa.y + n.y, z)])
    verts, faces = [], []
    for q in quads:
        k = len(verts); verts += q; faces.append((k, k + 1, k + 2, k + 3))
    me = bpy.data.meshes.new("aisle_lines"); me.from_pydata(verts, [], faces); me.update()
    al = bpy.data.objects.new("aisle_lines", me); al.data.materials.append(M["aisle"]); coll.objects.link(al)

    docks = sorted([s for s in slots if s[SC["zone_id"]] == "DOCK"], key=lambda s: s[SC["y_m"]])
    dock_x = docks[0][SC["x_m"]]
    dys = [s[SC["y_m"]] for s in docks]
    door_w, door_h, wall_t, wall_top = 3.0, 3.6, 0.3, 5.0
    ya, yb = dys[0] - 3.0, dys[-1] + 3.0
    wall, prev = [], ya
    for y in dys:                       # wall pieces between open doorways, plus headers
        wall.append((dock_x - wall_t, prev, 0, dock_x, y - door_w / 2, wall_top))
        wall.append((dock_x - wall_t, y - door_w / 2, door_h, dock_x, y + door_w / 2, wall_top))
        prev = y + door_w / 2
    wall.append((dock_x - wall_t, prev, 0, dock_x, yb, wall_top))
    boxes("dock_wall", wall, M["wall"], coll)
    boxes("door_lintels", [(dock_x + 0.01, y - door_w / 2, door_h - 0.12, dock_x + 0.05, y + door_w / 2, door_h)
                           for y in dys], M["lintel"], coll)
    stage = [s for s in slots if s[SC["zone_id"]] == "STAGE"]
    spx, spy = min_gap(s[SC["x_m"]] for s in stage), min_gap(s[SC["y_m"]] for s in stage)
    boxes("staging_pads", [cbox(s[SC["x_m"]], s[SC["y_m"]], 0.006, spx - 0.3, spy - 0.5, 0.02) for s in stage],
          M["stage"], coll)

    # --------------------------------------------------------------- the trailer
    gdock = npos(green_t["route"][0])
    bed = 1.25
    box("trailer", (dock_x - 13.5, gdock.y - 1.3, 0.35, dock_x - 0.4, gdock.y + 1.3, bed), M["trailer"], coll)
    boxes("trailer_wheels", [(dock_x - 12.5, gdock.y - 1.35, 0, dock_x - 10.5, gdock.y + 1.35, 0.6),
                             (dock_x - 4.5, gdock.y - 1.35, 0, dock_x - 2.5, gdock.y + 1.35, 0.6)], M["steel"], coll)

    # --------------------------------------------------------------- forklifts & crates
    adj = {}
    for e in edges:
        a, b = e[EC["from"]], e[EC["to"]]
        if e[EC["kind"]] == "vrc_lift" or nodes[a][NC["floor"]] != 1 or nodes[b][NC["floor"]] != 1:
            continue
        adj.setdefault(a, []).append(b)
        adj.setdefault(b, []).append(a)

    def bfs(src, dst):
        prev = {src: None}
        q = deque([src])
        while q:
            u = q.popleft()
            if u == dst:
                break
            for v in adj.get(u, []):
                if v not in prev:
                    prev[v] = u
                    q.append(v)
        out, u = [], dst
        while u is not None:
            out.append(u)
            u = prev[u]
        return out[::-1]

    staging_nodes = sorted([i for i, n in enumerate(nodes) if n[NC["kind"]] == "staging"],
                           key=lambda i: nodes[i][NC["y_m"]])
    o_end, b_end = orange_t["route"][-1], blue_t["route"][-1]
    g_end = next(i for i in staging_nodes if i not in (o_end, b_end))
    paths = {
        "green1": Path([npos(i) for i in green_t["route"]]),
        "green2": Path([npos(i) for i in bfs(green_t["route"][-1], g_end)]),
        "orange": Path([npos(i) for i in orange_t["route"]]),
        "blue": Path([npos(i) for i in blue_t["route"]]),
    }
    print("[story1] path lengths m:", {k: round(p.cum[-1], 1) for k, p in paths.items()})

    FK_H = 1.0
    CR = 1.05                       # crate size (m), a touch larger than a pallet so it reads
    TOP = FK_H + 0.02

    def fork_state(name, f):
        """(location, heading, visible scale) of a forklift at frame f."""
        if name == "green":
            if f < F_DRIVE1[0]:
                p, h = paths["green1"].at(0.0)
                return p, math.pi, 1.0
            if f <= F_DRIVE2[0]:
                p, h = paths["green1"].at(C.ramp(f, *F_DRIVE1))
                return p, h, 1.0
            p, h = paths["green2"].at(C.ramp(f, *F_DRIVE2))
            return p, h, 1.0
        path = paths[name]
        p, h = path.at(C.ramp(f, *F_DRIVE2))
        return p, h, C.ramp(f, *F_APPEAR, ease=C.smoothstep)

    def crate_pos(name, f):
        fp, _, _ = fork_state(name, f)
        on_fork = fp + Vector((0, 0, TOP))
        if name == "green":
            start = Vector((dock_x - 6.0, gdock.y, bed + 0.01))
            slot = spos(green_t["to_slot"]) + Vector((0, 0, 0.15))
            if f <= F_UNLOAD[0]:
                return start
            if f <= F_UNLOAD[1]:
                u = C.ramp(f, *F_UNLOAD)
                p = start.lerp(on_fork, u)
                p.z = start.z + (on_fork.z - start.z) * u + 0.25 * math.sin(math.pi * u)
                return p
            if f <= F_LIFT[0]:
                return on_fork
            if f <= F_PICK[0]:
                return lift(on_fork, slot, C.ramp(f, *F_LIFT))
            if f <= F_PICK[1]:
                return lift(on_fork, slot, 1.0 - C.ramp(f, *F_PICK))
            return on_fork
        t = orange_t if name == "orange" else blue_t
        slot = spos(t["from_slot"]) + Vector((0, 0, 0.15))
        if f <= F_PICK[0]:
            return slot
        if f <= F_PICK[1]:
            return lift(on_fork, slot, 1.0 - C.ramp(f, *F_PICK))
        return on_fork

    def lift(on_fork, slot, u):
        """u=0 on the fork, u=1 in the slot: rise first, then slide sideways into the rack."""
        up = Vector((on_fork.x, on_fork.y, slot.z if slot.z > on_fork.z else on_fork.z))
        if u < 0.55:
            return on_fork.lerp(up, C.smoothstep(u / 0.55))
        p = up.lerp(Vector((slot.x, slot.y, up.z)), C.smoothstep((u - 0.55) / 0.45))
        if slot.z < on_fork.z:          # ground-level slot: drop down at the end
            p.z = on_fork.z + (slot.z - on_fork.z) * C.smoothstep((u - 0.55) / 0.45)
        return p

    obs = {}
    for name in ("green", "orange", "blue"):
        fk = centred_mesh(f"fork_{name}", 1.3, 0.95, FK_H, M["fork"], coll)
        mast = box(f"mast_{name}", (0.62, -0.42, 0, 0.72, 0.42, 2.4), M["steel"], coll)
        mast.parent = fk
        cr = centred_mesh(f"crate_{name}", CR, CR, CR * 0.85, M[name], coll)
        obs[name] = (fk, cr)

    raw_green = []
    centroid = []
    for f in range(1, N + 1):
        cps = {}
        for name, (fk, cr) in obs.items():
            p, h, vis = fork_state(name, f)
            fk.location = p
            fk.rotation_euler = (0, 0, h)
            fk.scale = (max(vis, 1e-3),) * 3
            fk.keyframe_insert("location", frame=f)
            fk.keyframe_insert("rotation_euler", frame=f)
            fk.keyframe_insert("scale", frame=f)
            cp = crate_pos(name, f)
            cr.location = cp
            cr.rotation_euler = (0, 0, h if f > F_PICK[1] or (name == "green" and F_UNLOAD[1] < f <= F_LIFT[0]) else 0)
            cr.keyframe_insert("location", frame=f)
            cr.keyframe_insert("rotation_euler", frame=f)
            cps[name] = cp
        raw_green.append(cps["green"].copy())
        centroid.append((cps["green"] + cps["orange"] + cps["blue"]) / 3)
    for name, (fk, cr) in obs.items():
        for ob in (fk, cr):
            for fc in fcurves_of(ob):
                for kp in fc.keyframe_points:
                    kp.interpolation = "LINEAR"

    # ------------------------------------------------------------------ camera
    cam_d = bpy.data.cameras.new("cam")
    cam_d.lens = 24
    cam_d.clip_start = 0.1
    cam_d.clip_end = 1000
    cam = bpy.data.objects.new("camera", cam_d)
    coll.objects.link(cam)
    scn.camera = cam

    # target: the green crate, then the three crates' centre; smoothed
    raw = [g.lerp(c, C.ramp(f, 212, 262)) for f, (g, c) in enumerate(zip(raw_green, centroid), start=1)]
    W = 18
    tgt = []
    for i in range(N):
        win = raw[max(0, i - W): i + W + 1]
        tgt.append(sum(win, Vector()) / len(win))
    OFF = [  # (frame, offset from target)
        (1, Vector((-9.0, -9.5, 9.0))),
        (50, Vector((-4.0, -9.5, 9.5))),
        (95, Vector((-10.0, -5.0, 8.0))),
        (160, Vector((-8.0, -2.0, 8.0))),
        (185, Vector((-6.5, 1.8, 3.2))),
        (212, Vector((-6.0, 1.5, 3.4))),
        (248, Vector((3.0, -4.0, 22.0))),
        (292, Vector((9.0, -9.0, 15.0))),
        (330, Vector((11.0, -9.5, 15.0))),
    ]

    def offset(f):
        for (fa, a), (fb, b) in zip(OFF, OFF[1:]):
            if f <= fb:
                return a.lerp(b, C.smootherstep((f - fa) / (fb - fa)))
        return OFF[-1][1]

    for f in range(1, N + 1):
        t = tgt[f - 1]
        pos = t + offset(f)
        cam.location = pos
        cam.rotation_euler = (t - pos).to_track_quat("-Z", "Y").to_euler()
        cam.keyframe_insert("location", frame=f)
        cam.keyframe_insert("rotation_euler", frame=f)

    C.add_captions(scn, cam, [
        (8, 168, 3, "The farmed crate is unloaded and stored"),
        (176, 330, 4, "Later it is picked with the mined and the drilled crates"),
    ], depth=1.0, lens=cam_d.lens)

    # ------------------------------------------------------------------ lights
    def sun(name, energy, rot, shadow=True):
        ld = bpy.data.lights.new(name, "SUN")
        ld.energy = energy
        ld.angle = math.radians(25)
        ld.use_shadow = shadow
        ld.color = (0.85, 0.9, 1.0)
        lo = bpy.data.objects.new(name, ld)
        lo.rotation_euler = rot
        coll.objects.link(lo)
    sun("key", 3.5, (math.radians(40), 0, math.radians(-50)))
    sun("fill", 1.6, (math.radians(55), 0, math.radians(120)), shadow=False)
    sun("rim", 0.5, (math.radians(70), 0, math.radians(200)), shadow=False)
    world = bpy.data.worlds.new("world")
    scn.world = world
    world.use_nodes = True
    bgn = world.node_tree.nodes.get("Background")
    bgn.inputs["Color"].default_value = (*C.BG, 1.0)

    C.render_settings(scn, FRAMES_DIR, N, samples=64, shadows=True)
    try:
        scn.eevee.shadow_ray_count = 1
        scn.eevee.shadow_step_count = 2
    except Exception:
        pass
    C.add_bloom(scn, threshold=1.0, strength=0.35, size=0.6)
    return scn


if __name__ == "__main__":
    scn = build()
    C.run(scn, FRAMES_DIR, BLEND_OUT, C.parse_frames(sys.argv), "story1")
