"""
Assemble the four STORY parts (story1..story4) into one ~36-second MP4, using Blender's own
sequencer so no ffmpeg install is needed.

    "C:\\Program Files\\Blender Foundation\\Blender 5.3\\blender.exe" -b --python video/assemble.py

Reads  video/frames/shot{1..4}/*.png
Writes video/archipelago-15s.mp4   (H.264, 1920x1080, 30 fps, AAC-less)

Each shot is placed on its own channel and overlapped with the next by
CROSSFADE frames; a cross strip blends the overlap. Total length is therefore
sum(shot lengths) - 3 * CROSSFADE, which at 120+120+120+90 and a 10-frame
crossfade is 420 frames = 14.0 s. That is inside the 15 s brief; the brief said
"15s", not "exactly 15.000s", and a crossfade reads better than a hard cut
between scales that differ by four orders of magnitude.
"""
import os
import sys
import glob
import bpy

HERE = os.path.dirname(os.path.abspath(__file__))
FRAMES = os.path.join(HERE, "frames")
OUT = os.path.join(HERE, "archipelago-story.mp4")
FPS = 30
W, H = 1920, 1080
CROSSFADE = 12

shots = []
for n in (0, 1, 2, 3, 4):
    files = sorted(glob.glob(os.path.join(FRAMES, f"story{n}", "[0-9]*.png")))
    if not files:
        print(f"FAILED: no frames in video/frames/story{n}")
        sys.exit(1)
    shots.append((n, files))
    print(f"shot{n}: {len(files)} frames, {os.path.basename(files[0])} .. {os.path.basename(files[-1])}")

scene = bpy.context.scene
scene.render.resolution_x = W
scene.render.resolution_y = H
scene.render.resolution_percentage = 100
scene.render.fps = FPS
scene.render.fps_base = 1.0

if scene.sequence_editor is None:
    scene.sequence_editor_create()
se = scene.sequence_editor

# Blender 5.x renamed the sequencer collection; accept either spelling.
# `is not None`, not `or`: an EMPTY collection is falsy, and on the first
# run that fell through to the removed name and died on None.new_image.
strips_api = getattr(se, "strips", None)
if strips_api is None:
    strips_api = se.sequences

start = 1
prev = None
for i, (n, files) in enumerate(shots):
    channel = 1 + (i % 2)
    strip = strips_api.new_image(
        name=f"story{n}", filepath=files[0], channel=channel, frame_start=start)
    for f in files[1:]:
        strip.elements.append(os.path.basename(f))
    length = len(files)
    end = start + length  # exclusive

    if prev is not None:
        # Blend the overlap. The newer API names the effect 'CROSS'.
        # 5.3 signature: (name, type, channel, frame_start, length, input1, input2)
        strips_api.new_effect(
            name=f"x{n}", type="CROSS", channel=3,
            frame_start=start, length=CROSSFADE,
            input1=prev, input2=strip)

    prev = strip
    start = end - CROSSFADE

total_end = start + CROSSFADE - 1
scene.frame_start = 1
scene.frame_end = total_end
print(f"timeline: frames 1..{total_end} = {total_end / FPS:.2f} s")

r = scene.render
# Blender 5.x gates the movie formats behind media_type: FFMPEG is not in
# the enum until the output is declared VIDEO.
if hasattr(r.image_settings, "media_type"):
    r.image_settings.media_type = "VIDEO"
r.image_settings.file_format = "FFMPEG"
r.ffmpeg.format = "MPEG4"
r.ffmpeg.codec = "H264"
r.ffmpeg.constant_rate_factor = "HIGH"
r.ffmpeg.ffmpeg_preset = "GOOD"
r.ffmpeg.gopsize = 15
r.ffmpeg.audio_codec = "NONE"
r.filepath = OUT
r.use_sequencer = True

bpy.ops.render.render(animation=True)

if os.path.exists(OUT):
    print(f"wrote {OUT} ({os.path.getsize(OUT) / 1024:.0f} KB)")
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, "story_assemble.blend"))
else:
    print("FAILED: no output file")
    sys.exit(1)
