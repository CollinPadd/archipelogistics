"""Fetch OSM raster tiles for the San Juans and stitch one basemap PNG.

Attribution is required and is printed on the page: (c) OpenStreetMap
contributors, ODbL. A few dozen tiles for a one-off research figure is within
the tile usage policy; a real-time page would need its own tile source.
"""
import io, math, os, sys, time, urllib.request

Z = 11
LAT_N, LAT_S = 48.80, 48.36
LON_W, LON_E = -123.24, -122.44
UA = "archipelago-model/1.0 (one-off research figure; contact local)"

def xtile(lon, z):
    return (lon + 180.0) / 360.0 * (1 << z)

def ytile(lat, z):
    r = math.radians(lat)
    return (1.0 - math.asinh(math.tan(r)) / math.pi) / 2.0 * (1 << z)

x0f, x1f = xtile(LON_W, Z), xtile(LON_E, Z)
y0f, y1f = ytile(LAT_N, Z), ytile(LAT_S, Z)
x0, x1 = int(math.floor(x0f)), int(math.floor(x1f))
y0, y1 = int(math.floor(y0f)), int(math.floor(y1f))
cols, rows = x1 - x0 + 1, y1 - y0 + 1
print(f"zoom {Z}: x {x0}..{x1}, y {y0}..{y1}  ->  {cols}x{rows} = {cols*rows} tiles")

try:
    from PIL import Image
except ImportError:
    print("Pillow missing"); sys.exit(2)

TS = 256
canvas = Image.new("RGB", (cols * TS, rows * TS), (200, 220, 232))
ok = fail = 0
for cx in range(x0, x1 + 1):
    for cy in range(y0, y1 + 1):
        url = f"https://tile.openstreetmap.org/{Z}/{cx}/{cy}.png"
        try:
            req = urllib.request.Request(url, headers={"User-Agent": UA})
            with urllib.request.urlopen(req, timeout=30) as r:
                im = Image.open(io.BytesIO(r.read())).convert("RGB")
            canvas.paste(im, ((cx - x0) * TS, (cy - y0) * TS))
            ok += 1
        except Exception as e:
            fail += 1
            print("  miss", cx, cy, type(e).__name__)
        time.sleep(0.12)

print(f"fetched {ok}, failed {fail}")
if ok == 0:
    sys.exit(3)

# Crop to the exact bbox so the projection is exact rather than tile-aligned.
left = int((x0f - x0) * TS)
top = int((y0f - y0) * TS)
right = int((x1f - x0) * TS)
bottom = int((y1f - y0) * TS)
crop = canvas.crop((left, top, right, bottom))
crop.save("basemap.png", optimize=True)
print("basemap.png", crop.size, os.path.getsize("basemap.png"), "bytes")

# The exact bbox the crop covers, for the overlay projection.
print("BBOX", LAT_N, LAT_S, LON_W, LON_E)
print("SIZE", crop.size[0], crop.size[1])
