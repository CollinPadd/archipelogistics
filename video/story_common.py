"""Shared helpers for the story cut (story1..story4). Imported by each story script.

The story: one green crate arrives at FID-01 and is stored; it is picked with an orange and a
blue crate; a county ferry carries all three to Guemes and comes back with one distinct white
item; that item rides the elevator to orbit. Captions number each step so the point reads.
"""
import bpy, math, os, time
from mathutils import Matrix

# palette (STYLE.md, linear)
BG      = (0.004, 0.007, 0.011)
SURFACE = (0.018, 0.031, 0.043)
MID     = (0.044, 0.073, 0.095)
INK     = (0.79, 0.84, 0.89)
ACCENT  = (0.07, 0.45, 0.80)
STATE   = (0.20, 0.38, 1.00)
COUNTY  = (0.07, 0.60, 0.32)
CHARTER = (0.88, 0.41, 0.10)
WARN    = (0.88, 0.52, 0.14)

# the story's cargo colours: one per crate, plus the distinct return item
GREEN, ORANGE, BLUE = COUNTY, CHARTER, STATE
UNIQUE = (1.0, 1.0, 1.0)

FPS = 30


def smoothstep(t):
    t = max(0.0, min(1.0, t))
    return t * t * (3 - 2 * t)


def smootherstep(t):
    t = max(0.0, min(1.0, t))
    return t * t * t * (t * (t * 6 - 15) + 10)


def ramp(f, f0, f1, ease=smootherstep):
    """0 before f0, 1 after f1, eased in between."""
    if f1 <= f0:
        return 1.0 if f >= f1 else 0.0
    return ease((f - f0) / (f1 - f0))


def mat_emit(name, rgb, strength=1.0):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    nt = m.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    e = nt.nodes.new("ShaderNodeEmission")
    e.inputs["Color"].default_value = (*rgb, 1.0)
    e.inputs["Strength"].default_value = strength
    nt.links.new(e.outputs[0], out.inputs["Surface"])
    return m


def mat_fade(name, rgb, strength, alpha_keys):
    """Emission over transparency; alpha keyed on a Value node: alpha_keys = [(frame, alpha)]."""
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    nt = m.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    val = nt.nodes.new("ShaderNodeValue")
    tr = nt.nodes.new("ShaderNodeBsdfTransparent")
    e = nt.nodes.new("ShaderNodeEmission")
    e.inputs["Color"].default_value = (*rgb, 1)
    e.inputs["Strength"].default_value = strength
    mix = nt.nodes.new("ShaderNodeMixShader")
    nt.links.new(val.outputs[0], mix.inputs["Fac"])
    nt.links.new(tr.outputs[0], mix.inputs[1])
    nt.links.new(e.outputs[0], mix.inputs[2])
    nt.links.new(mix.outputs[0], out.inputs["Surface"])
    m.surface_render_method = "BLENDED"
    m.show_transparent_back = False
    for f, a in alpha_keys:
        val.outputs[0].default_value = a
        val.outputs[0].keyframe_insert("default_value", frame=f)
    return m


def load_font():
    for cand in (r"C:\Windows\Fonts\segoeuib.ttf", r"C:\Windows\Fonts\segoeui.ttf", r"C:\Windows\Fonts\arial.ttf"):
        if os.path.exists(cand):
            try:
                return bpy.data.fonts.load(cand)
            except Exception as ex:
                print("font load failed", cand, ex)
    return None


def add_captions(scene, cam, captions, depth, lens, sensor_w=36.0, fade=12):
    """Lower-left numbered captions parented to the camera.

    captions: [(f_in, f_out, number, text)]. depth must be past the camera's clip_start.
    """
    half_h = depth * (sensor_w * 1080 / 1920) / 2 / lens
    half_w = half_h * 1920 / 1080
    font = load_font()
    obs = []
    for k, (f_in, f_out, num, text) in enumerate(captions):
        keys = [(f_in, 0.0), (f_in + fade, 1.0), (f_out - fade, 1.0), (f_out, 0.0)]
        m_txt = mat_fade(f"cap{k}_txt", INK, 1.0, keys)
        m_num = mat_fade(f"cap{k}_num", ACCENT, 2.2, keys)
        m_bar = mat_fade(f"cap{k}_bar", BG, 1.0, [(f, a * 0.72) for f, a in keys])
        size = 0.09 * half_h                     # em height ~4.5% of frame height
        x0 = -0.93 * half_w
        y0 = -0.83 * half_h
        # number
        cn = bpy.data.curves.new(f"cap{k}_num", "FONT")
        cn.body = str(num)
        cn.size = size * 1.5
        cn.align_x, cn.align_y = "LEFT", "CENTER"
        if font:
            cn.font = font
        cn.materials.append(m_num)
        on = bpy.data.objects.new(f"cap{k}_num", cn)
        # body
        cb = bpy.data.curves.new(f"cap{k}_txt", "FONT")
        cb.body = text
        cb.size = size
        cb.align_x, cb.align_y = "LEFT", "CENTER"
        if font:
            cb.font = font
        cb.materials.append(m_txt)
        ob = bpy.data.objects.new(f"cap{k}_txt", cb)
        # backing bar (approximate text width: 0.52 * size per character)
        bw = size * 1.2 + size * 0.46 * len(text) + size * 1.6
        bh = size * 2.1
        bx0, by0 = x0 - size * 0.6, y0 - bh / 2
        me = bpy.data.meshes.new(f"cap{k}_bar")
        me.from_pydata([(bx0, by0, 0), (bx0 + bw, by0, 0), (bx0 + bw, by0 + bh, 0), (bx0, by0 + bh, 0)],
                       [], [(0, 1, 2, 3)])
        me.materials.append(m_bar)
        obar = bpy.data.objects.new(f"cap{k}_bar", me)
        for o, loc in ((on, (x0, y0, -depth)), (ob, (x0 + size * 1.25, y0, -depth)),
                       (obar, (0, 0, -depth * 1.002))):
            scene.collection.objects.link(o)
            o.parent = cam
            o.matrix_parent_inverse = Matrix.Identity(4)
            o.location = loc
            o.hide_render = True
            o.keyframe_insert("hide_render", frame=1)
            o.hide_render = False
            o.keyframe_insert("hide_render", frame=f_in)
            o.hide_render = True
            o.keyframe_insert("hide_render", frame=f_out + 1)
            obs.append(o)
    return obs


def add_bloom(scene, threshold=1.0, strength=0.35, size=0.6, name="story_comp"):
    try:
        ng = bpy.data.node_groups.new(name, "CompositorNodeTree")
        ng.interface.new_socket(name="Image", in_out="OUTPUT", socket_type="NodeSocketColor")
        rl = ng.nodes.new("CompositorNodeRLayers")
        rl.scene = scene
        gl = ng.nodes.new("CompositorNodeGlare")
        gl.inputs["Type"].default_value = "Bloom"
        gl.inputs["Quality"].default_value = "High"
        gl.inputs["Threshold"].default_value = threshold
        gl.inputs["Strength"].default_value = strength
        gl.inputs["Size"].default_value = size
        go = ng.nodes.new("NodeGroupOutput")
        ng.links.new(rl.outputs["Image"], gl.inputs["Image"])
        ng.links.new(gl.outputs["Image"], go.inputs[0])
        scene.compositing_node_group = ng
        scene.render.use_compositing = True
        return True
    except Exception as ex:
        print("bloom skipped:", ex)
        scene.render.use_compositing = False
        return False


def render_settings(scene, frames_dir, n_frames, samples=64, shadows=False):
    r = scene.render
    r.engine = "BLENDER_EEVEE"
    r.resolution_x, r.resolution_y, r.resolution_percentage = 1920, 1080, 100
    r.fps = FPS
    r.image_settings.file_format = "PNG"
    r.image_settings.color_mode = "RGB"
    r.image_settings.color_depth = "8"
    r.film_transparent = False
    r.use_file_extension = True
    scene.frame_start, scene.frame_end = 1, n_frames
    ev = scene.eevee
    ev.taa_render_samples = samples
    ev.use_raytracing = False
    ev.use_shadows = shadows
    scene.view_settings.view_transform = "Standard"
    scene.view_settings.look = "None"
    scene.view_settings.exposure = 0.0
    os.makedirs(frames_dir, exist_ok=True)
    r.filepath = os.path.join(frames_dir, "")


def parse_frames(argv):
    """`-- frames=1,60,120` renders only those frames."""
    args = argv[argv.index("--") + 1:] if "--" in argv else []
    for a in args:
        if a.startswith("frames="):
            return [int(x) for x in a.split("=", 1)[1].split(",") if x]
    return None


def run(scene, frames_dir, blend_path, only, tag):
    bpy.ops.wm.save_as_mainfile(filepath=blend_path)
    t0 = time.time()
    if only:
        for f in only:
            scene.frame_set(f)
            scene.render.filepath = os.path.join(frames_dir, f"{f:04d}.png")
            bpy.ops.render.render(write_still=True)
        n = len(only)
    else:
        scene.render.filepath = os.path.join(frames_dir, "")
        bpy.ops.render.render(animation=True)
        n = scene.frame_end - scene.frame_start + 1
    dt = time.time() - t0
    print(f"[{tag}] REPORT frames={n} total={dt:.1f}s mean={dt / max(1, n):.2f}s/frame")
