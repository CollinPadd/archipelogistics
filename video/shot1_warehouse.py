"""archipelago concept video -- SHOT 1: the warehouse floor of FID-01.

Everything on screen is read from out/FID-01/timeline.json (slots, path graph,
tasks). 1 Blender unit = 1 metre. 120 frames at 30 fps = 4 s of video covering
240 s of sim time (60x). Run headless:

  blender -b --python video/shot1_warehouse.py            # full 120 frames
  blender -b --python video/shot1_warehouse.py -- frames=1,120   # spot check
"""
import bpy, json, math, os, sys, time
from mathutils import Vector

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
DATA = os.path.join(ROOT, "out", "FID-01", "timeline.json")
FRAMES_DIR = os.path.join(HERE, "frames", "shot1")
BLEND_OUT = os.path.join(HERE, "shot1.blend")

N_FRAMES = 120
FPS = 30
SIM_T0 = 880.0          # sim window start (s); chosen for aisle-2 traffic near the camera
SIM_SPEED = 60.0        # sim seconds per video second
SIM_T1 = SIM_T0 + N_FRAMES / FPS * SIM_SPEED
MAX_TRUCKS = 12

# palette (STYLE.md) -- linear RGB
BG      = (0.004, 0.007, 0.011)
SURFACE = (0.018, 0.031, 0.043)
MID     = (0.044, 0.073, 0.095)
INK     = (0.79, 0.84, 0.89)
ACCENT  = (0.07, 0.45, 0.80)
PUTAWAY = (0.07, 0.60, 0.32)
PICK    = (0.88, 0.41, 0.10)
WARN    = (0.88, 0.52, 0.14)


def frame_of(t):
    return 1.0 + (t - SIM_T0) * FPS / SIM_SPEED


# ----------------------------------------------------------------- scene reset
def reset_scene():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scn = bpy.context.scene
    scn.name = "shot1_warehouse"
    return scn


# ------------------------------------------------------------------- materials
def mat_matte(name, rgb, rough=0.85):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    bsdf = m.node_tree.nodes.get("Principled BSDF")
    bsdf.inputs["Base Color"].default_value = (*rgb, 1.0)
    bsdf.inputs["Roughness"].default_value = rough
    bsdf.inputs["Specular IOR Level"].default_value = 0.2
    return m


def mat_emit(name, rgb, strength, alpha=None):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    nt = m.node_tree
    for n in list(nt.nodes):
        nt.nodes.remove(n)
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    em = nt.nodes.new("ShaderNodeEmission")
    em.inputs["Color"].default_value = (*rgb, 1.0)
    em.inputs["Strength"].default_value = strength
    if alpha is None:
        nt.links.new(em.outputs[0], out.inputs["Surface"])
    else:
        tr = nt.nodes.new("ShaderNodeBsdfTransparent")
        mix = nt.nodes.new("ShaderNodeMixShader")
        mix.inputs["Fac"].default_value = alpha
        nt.links.new(tr.outputs[0], mix.inputs[1])
        nt.links.new(em.outputs[0], mix.inputs[2])
        nt.links.new(mix.outputs[0], out.inputs["Surface"])
        try:
            m.surface_render_method = "BLENDED"
        except Exception:
            m.blend_method = "BLEND"
    return m


# -------------------------------------------------------------- mesh builders
def box_verts_faces(boxes):
    """boxes: iterable of (x0,y0,z0,x1,y1,z1). One mesh, 8 verts per box."""
    verts, faces = [], []
    for (x0, y0, z0, x1, y1, z1) in boxes:
        b = len(verts)
        verts += [(x0, y0, z0), (x1, y0, z0), (x1, y1, z0), (x0, y1, z0),
                  (x0, y0, z1), (x1, y0, z1), (x1, y1, z1), (x0, y1, z1)]
        faces += [(b, b + 3, b + 2, b + 1), (b + 4, b + 5, b + 6, b + 7),
                  (b, b + 1, b + 5, b + 4), (b + 1, b + 2, b + 6, b + 5),
                  (b + 2, b + 3, b + 7, b + 6), (b + 3, b, b + 4, b + 7)]
    return verts, faces


def add_boxes(name, boxes, mat, coll):
    verts, faces = box_verts_faces(boxes)
    me = bpy.data.meshes.new(name)
    me.from_pydata(verts, [], faces)
    me.update()
    ob = bpy.data.objects.new(name, me)
    ob.data.materials.append(mat)
    coll.objects.link(ob)
    return ob


def add_quads(name, quads, mat, coll):
    """quads: list of 4 (x,y,z) corner tuples."""
    verts, faces = [], []
    for q in quads:
        b = len(verts)
        verts += list(q)
        faces.append((b, b + 1, b + 2, b + 3))
    me = bpy.data.meshes.new(name)
    me.from_pydata(verts, [], faces)
    me.update()
    ob = bpy.data.objects.new(name, me)
    ob.data.materials.append(mat)
    coll.objects.link(ob)
    return ob


def centred_box(cx, cy, z0, sx, sy, sz):
    return (cx - sx / 2, cy - sy / 2, z0, cx + sx / 2, cy + sy / 2, z0 + sz)


def min_gap(values):
    vs = sorted(set(round(v, 4) for v in values))
    return min(b - a for a, b in zip(vs, vs[1:]))


def fcurves_of(ob):
    """Blender 5.x layered actions: fcurves live in layer/strip/channelbag."""
    act = ob.animation_data.action
    if hasattr(act, "fcurves"):
        return list(act.fcurves)
    out = []
    for layer in act.layers:
        for strip in layer.strips:
            for cb in strip.channelbags:
                out.extend(cb.fcurves)
    return out


# ============================================================================
def build():
    scn = reset_scene()
    coll = bpy.context.collection

    with open(DATA, "r", encoding="utf-8") as fh:
        T = json.load(fh)
    G = T["geometry"]
    SC = {c: i for i, c in enumerate(G["slot_columns"])}
    NC = {c: i for i, c in enumerate(G["node_columns"])}
    EC = {c: i for i, c in enumerate(G["edge_columns"])}
    slots, nodes, edges = G["slots"], G["nodes"], G["edges"]

    def sx(s): return s[SC["x_m"]]
    def sy(s): return s[SC["y_m"]]
    def sz(s): return s[SC["z_m"]]
    def szone(s): return s[SC["zone_id"]]
    def npos(i):
        n = nodes[i]
        return Vector((n[NC["x_m"]], n[NC["y_m"]], n[NC["z_m"]]))

    # ------------------------------------------------------------- materials
    M = dict(
        floor=mat_matte("floor", BG, 0.95),
        pallet=mat_matte("pallet", SURFACE, 0.8),
        steel=mat_matte("steel", MID, 0.6),
        wall=mat_matte("wall", SURFACE, 0.9),
        slab=mat_matte("slab", SURFACE, 0.95),
        aisle=mat_emit("aisle_line", ACCENT, 0.9),
        door=mat_emit("dock_door", INK, 0.9),
        stage=mat_emit("staging", PICK, 1.2),
        lift=mat_emit("lift_shaft", WARN, 1.3, alpha=0.45),
        truck_put=mat_emit("truck_putaway", PUTAWAY, 3.0),
        truck_pick=mat_emit("truck_pick", PICK, 3.0),
    )

    # ------------------------------------------------------------------ racks
    rack_slots = [s for s in slots if szone(s).startswith(("RACK", "PICK"))]
    pitch_x = min_gap(sx(s) for s in rack_slots)             # pallet pitch along a face
    face_gap = min_gap(sy(s) for s in rack_slots)            # spacing between distinct faces
    lvl_gap = min_gap(sz(s) for s in rack_slots)             # vertical level pitch
    pal_w, pal_d, pal_h = pitch_x - 0.2, face_gap - 0.2, lvl_gap - 0.4
    print(f"[shot1] rack slots={len(rack_slots)} pitch_x={pitch_x} face_gap={face_gap} "
          f"lvl_gap={lvl_gap} -> pallet {pal_w:.2f}x{pal_d:.2f}x{pal_h:.2f}")

    pallets = [centred_box(sx(s), sy(s), sz(s) + 0.15, pal_w, pal_d, pal_h) for s in rack_slots]
    add_boxes("pallets", pallets, M["pallet"], coll)

    # uprights + beams per (face y, bay), both floors
    bays = {}
    for s in rack_slots:
        key = (round(sy(s), 3), s[SC["floor"]], s[SC["bay"]])
        bays.setdefault(key, []).append(s)
    steel = []
    post = 0.12
    for (y, floor, bay), ss in bays.items():
        xs = [sx(s) for s in ss]
        zs = [sz(s) for s in ss]
        x0, x1 = min(xs) - pitch_x / 2, max(xs) + pitch_x / 2
        zb, zt = min(zs), max(zs) + lvl_gap
        for x in (x0, x1):
            steel.append((x - post / 2, y - pal_d / 2, zb, x + post / 2, y - pal_d / 2 + post, zt))
            steel.append((x - post / 2, y + pal_d / 2 - post, zb, x + post / 2, y + pal_d / 2, zt))
        for z in sorted(set(zs)):
            if z > zb:   # beam under every level except the ground one
                steel.append((x0, y - pal_d / 2, z, x1, y - pal_d / 2 + post, z + post))
                steel.append((x0, y + pal_d / 2 - post, z, x1, y + pal_d / 2, z + post))
    add_boxes("rack_steel", steel, M["steel"], coll)

    # ------------------------------------------------------------------ floor
    bb = G["bbox_m"]
    cx, cy = (bb["x0"] + bb["x1"]) / 2, (bb["y0"] + bb["y1"]) / 2
    add_quads("floor", [((cx - 400, cy - 400, 0), (cx + 400, cy - 400, 0),
                         (cx + 400, cy + 400, 0), (cx - 400, cy + 400, 0))], M["floor"], coll)

    # building footprint: a slightly lighter slab so the floor reads against the void
    m = 2.5
    add_quads("footprint", [((bb["x0"] - m, bb["y0"] - m, 0.005), (bb["x1"] + m, bb["y0"] - m, 0.005),
                             (bb["x1"] + m, bb["y1"] + m, 0.005), (bb["x0"] - m, bb["y1"] + m, 0.005))],
              M["slab"], coll)

    # aisle centrelines from edges (skip the lift edges)
    hw = 0.06
    lines = []
    for e in edges:
        if e[EC["kind"]] == "vrc_lift":
            continue
        a, b = npos(e[EC["from"]]), npos(e[EC["to"]])
        d = (b - a)
        d.z = 0
        if d.length < 1e-6:
            continue
        n = Vector((-d.y, d.x, 0)).normalized() * hw
        za, zb = a.z + 0.02, b.z + 0.02
        lines.append(((a.x - n.x, a.y - n.y, za), (b.x - n.x, b.y - n.y, zb),
                      (b.x + n.x, b.y + n.y, zb), (a.x + n.x, a.y + n.y, za)))
    add_quads("aisle_lines", lines, M["aisle"], coll)

    # ------------------------------------------------------- docks & staging
    docks = [s for s in slots if szone(s) == "DOCK"]
    stage = [s for s in slots if szone(s) == "STAGE"]
    dock_x = docks[0][SC["x_m"]]
    dys = sorted(sy(s) for s in docks)
    door_w, door_h = 3.0, 3.6
    wall_t = 0.3
    add_boxes("dock_wall", [(dock_x - wall_t, dys[0] - 3.0, 0, dock_x, dys[-1] + 3.0, door_h + 1.2)],
              M["wall"], coll)
    doors = [((dock_x + 0.02, y - door_w / 2, 0.05), (dock_x + 0.02, y + door_w / 2, 0.05),
              (dock_x + 0.02, y + door_w / 2, door_h), (dock_x + 0.02, y - door_w / 2, door_h)) for y in dys]
    add_quads("dock_doors", doors, M["door"], coll)

    st_px = min_gap(sx(s) for s in stage)
    st_py = min_gap(sy(s) for s in stage)
    pads = [centred_box(sx(s), sy(s), 0.01, st_px - 0.3, st_py - 0.5, 0.03) for s in stage]
    add_boxes("staging_pads", pads, M["stage"], coll)

    # ------------------------------------------------------------- VRC lifts
    vrc = [n for n in nodes if n[NC["kind"]] == "vrc"]
    ztop = max(n[NC["z_m"]] for n in vrc) + 1.5
    shafts = {}
    for n in vrc:
        shafts.setdefault((n[NC["x_m"]], n[NC["y_m"]]), ztop)
    add_boxes("vrc_shafts", [centred_box(x, y, 0, 1.6, 1.6, zt) for (x, y), zt in shafts.items()],
              M["lift"], coll)

    # -------------------------------------------------------------- forklifts
    tasks = T["tasks"]
    def active(t):
        return any(p[1] < SIM_T1 and p[2] > SIM_T0 for p in t["passes"])
    chosen = [t for t in tasks if active(t)]
    chosen.sort(key=lambda t: -sum(min(p[2], SIM_T1) - max(p[1], SIM_T0)
                                   for p in t["passes"] if p[1] < SIM_T1 and p[2] > SIM_T0))
    chosen = chosen[:MAX_TRUCKS]
    print(f"[shot1] window {SIM_T0}-{SIM_T1}s, forklifts={len(chosen)} seqs={[t['seq'] for t in chosen]}")

    tw, td, th = 1.1, 0.8, 1.2
    for t in chosen:
        mat = M["truck_put"] if t["type"] == "putaway" else M["truck_pick"]
        ob = add_boxes(f"truck_{t['seq']}", [(-tw / 2, -td / 2, 0.05, tw / 2, td / 2, th)], mat, coll)
        route = t["route"]
        passes = sorted(t["passes"], key=lambda p: p[1])
        first_enter, last_exit = passes[0][1], max(passes[-1][2], t.get("finished_s", 0))
        for p in passes:
            ei, enter, exit_ = p[0], p[1], p[2]
            a, b = npos(route[ei]), npos(route[ei + 1])
            ob.location = a
            ob.keyframe_insert("location", frame=frame_of(enter))
            ob.location = b
            ob.keyframe_insert("location", frame=frame_of(exit_))
        for fc in fcurves_of(ob):
            for kp in fc.keyframe_points:
                kp.interpolation = "LINEAR"
        # visibility: only while the task is actually moving/queued on the graph
        ob.hide_render = True
        ob.keyframe_insert("hide_render", frame=frame_of(first_enter) - 1)
        ob.hide_render = False
        ob.keyframe_insert("hide_render", frame=frame_of(first_enter))
        ob.hide_render = True
        ob.keyframe_insert("hide_render", frame=frame_of(last_exit) + 1)

    # ------------------------------------------------------------------ camera
    cam_d = bpy.data.cameras.new("cam")
    cam_d.lens = 20
    cam_d.clip_end = 1000
    cam = bpy.data.objects.new("camera", cam_d)
    coll.objects.link(cam)
    scn.camera = cam
    tgt = bpy.data.objects.new("cam_target", None)
    coll.objects.link(tgt)
    trk = cam.constraints.new("TRACK_TO")
    trk.target = tgt
    trk.track_axis = "TRACK_NEGATIVE_Z"
    trk.up_axis = "UP_Y"

    # aisle 2 (floor 1) centreline y from the graph, not typed
    a2y = sorted(set(n[NC["y_m"]] for n in nodes if n[NC["kind"]] == "aisle" and n[NC["floor"]] == 1))[1]
    keys = [  # (frame, cam xyz, target xyz)
        (1,   (16.0, a2y + 1.25, 1.6), (-8.0, a2y + 0.2, 1.3)),
        (48,  (20.0, a2y, 18.0), (-2.0, a2y + 1.0, 2.0)),
        (120, (66.0, -4.0, 50.0), (14.0, 12.0, 0.0)),
    ]
    for f, c, t in keys:
        cam.location = c
        cam.keyframe_insert("location", frame=f)
        tgt.location = t
        tgt.keyframe_insert("location", frame=f)
    for ob in (cam, tgt):
        for fc in fcurves_of(ob):
            for kp in fc.keyframe_points:
                kp.interpolation = "BEZIER"
                kp.handle_left_type = kp.handle_right_type = "AUTO_CLAMPED"
                kp.easing = "EASE_IN_OUT"

    # ---------------------------------------------------------------- lights
    def sun(name, energy, rot, shadow=True):
        ld = bpy.data.lights.new(name, "SUN")
        ld.energy = energy
        ld.angle = math.radians(25)
        ld.use_shadow = shadow
        ld.color = (0.85, 0.9, 1.0)
        lo = bpy.data.objects.new(name, ld)
        lo.rotation_euler = rot
        coll.objects.link(lo)
        return lo
    sun("key", 3.5, (math.radians(40), 0, math.radians(-50)))
    sun("fill", 1.6, (math.radians(55), 0, math.radians(120)), shadow=False)
    sun("rim", 0.5, (math.radians(70), 0, math.radians(200)), shadow=False)

    world = bpy.data.worlds.new("world")
    scn.world = world
    world.use_nodes = True
    bgn = world.node_tree.nodes.get("Background")
    bgn.inputs["Color"].default_value = (*BG, 1.0)
    bgn.inputs["Strength"].default_value = 1.0

    # ---------------------------------------------------------------- render
    r = scn.render
    try:
        r.engine = "BLENDER_EEVEE"
    except Exception as ex:
        print("[shot1] EEVEE unavailable:", ex)
        r.engine = "BLENDER_WORKBENCH"
    r.resolution_x, r.resolution_y, r.resolution_percentage = 1920, 1080, 100
    r.fps = FPS
    r.image_settings.file_format = "PNG"
    r.image_settings.color_mode = "RGB"
    r.image_settings.color_depth = "8"
    r.filepath = os.path.join(FRAMES_DIR, "")
    r.use_file_extension = True
    r.film_transparent = False
    scn.frame_start, scn.frame_end = 1, N_FRAMES
    try:
        scn.eevee.taa_render_samples = 16
        scn.eevee.use_raytracing = False
        scn.eevee.use_shadows = True
        scn.eevee.shadow_ray_count = 1
        scn.eevee.shadow_step_count = 2
    except Exception as ex:
        print("[shot1] eevee setting skipped:", ex)
    try:
        scn.view_settings.view_transform = "Standard"
        scn.view_settings.look = "None"
        scn.view_settings.exposure = 0.0
    except Exception as ex:
        print("[shot1] view transform skipped:", ex)

    # bloom via compositor Glare node (EEVEE Next has no scene-level bloom)
    bloom_ok = False
    gl = None
    try:
        nt = bpy.data.node_groups.new("shot1_comp", "CompositorNodeTree")
        nt.interface.new_socket("Image", in_out="OUTPUT", socket_type="NodeSocketColor")
        rl = nt.nodes.new("CompositorNodeRLayers")
        rl.scene = scn
        gl = nt.nodes.new("CompositorNodeGlare")
        for cand in ("Bloom", "BLOOM"):
            try:
                gl.inputs["Type"].default_value = cand
                break
            except Exception:
                pass
        gl.inputs["Quality"].default_value = "Medium"
        gl.inputs["Threshold"].default_value = 1.0
        gl.inputs["Strength"].default_value = 0.35
        gl.inputs["Size"].default_value = 0.6
        go = nt.nodes.new("NodeGroupOutput")
        nt.links.new(rl.outputs["Image"], gl.inputs["Image"])
        nt.links.new(gl.outputs["Image"], go.inputs[0])
        scn.compositing_node_group = nt
        r.use_compositing = True
        bloom_ok = True
    except Exception as ex:
        print("[shot1] bloom/compositor skipped:", repr(ex))
        r.use_compositing = False
    print(f"[shot1] bloom={'on' if bloom_ok else 'off'} glare_type={gl.inputs['Type'].default_value if bloom_ok else None}")
    return scn


def main():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    only = None
    for a in argv:
        if a.startswith("frames="):
            only = [int(x) for x in a.split("=", 1)[1].split(",")]
    scn = build()
    os.makedirs(FRAMES_DIR, exist_ok=True)
    bpy.ops.wm.save_as_mainfile(filepath=BLEND_OUT)
    print("[shot1] saved", BLEND_OUT)

    t0 = time.time()
    if only:
        for f in only:
            scn.frame_set(f)
            scn.render.filepath = os.path.join(FRAMES_DIR, f"{f:04d}.png")
            bpy.ops.render.render(write_still=True)
        n = len(only)
    else:
        scn.render.filepath = os.path.join(FRAMES_DIR, "")
        bpy.ops.render.render(animation=True)
        n = N_FRAMES
    dt = time.time() - t0
    print(f"[shot1] REPORT engine={scn.render.engine} frames={n} total={dt:.1f}s mean={dt / n:.2f}s/frame")


if __name__ == "__main__":
    main()
