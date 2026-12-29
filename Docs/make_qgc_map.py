"""Builds the offline Isfiya aerial map for QGroundControl: Build/QgcMap/isfiya.qgctiledb

QGC imports it once (Application Settings > Maps > Import Map Tiles) and then shows it with no
internet, as provider CustomURL / type Custom.

Source: the drone orthophoto already in this computer's QGC cache, under QGC's "Custom Map URL"
layer (0.5 m per pixel, zoom 18 - the finest level there is). Nothing from Google or Bing is used.
Holes at zoom 18 are filled from coarser tiles, and zooms 10-17 are rebuilt from the result.

Usage:  python make_qgc_map.py [qgcMapCache.db] [output.qgctiledb]      (needs Pillow; close QGC first)
"""
import io, math, os, sqlite3, sys, time
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
SRC = sys.argv[1] if len(sys.argv) > 1 else os.path.join(
    os.environ.get("LOCALAPPDATA", ""), "cache", "QGCMapCache300", "qgcMapCache.db")
OUT = sys.argv[2] if len(sys.argv) > 2 else os.path.join(HERE, "..", "Build", "QgcMap", "isfiya.qgctiledb")
LAYER = "CustomURL Custom"
MAP_ID = 36                                  # that layer's index in QGC 5.0's provider list
TOP, LOW = 18, 10
X0, X1, Y0, Y1 = 156608, 156623, 105832, 105847   # zoom-18 tiles around the map (whole zoom-14 tiles)

if not os.path.exists(SRC):
    sys.exit("No QGC map cache at " + SRC)
db = sqlite3.connect("file:" + SRC.replace("\\", "/") + "?mode=ro", uri=True)
tiles, prefix = {}, None
for h, blob in db.execute("SELECT hash, tile FROM Tiles WHERE type = ?", (LAYER,)):
    prefix = h[:-19]                         # QGC's hash of the layer name; the rest is x, y, zoom
    tiles[int(h[-3:]), int(h[-19:-11]), int(h[-11:-3])] = blob
if not tiles:
    sys.exit("The QGC cache has no Custom Map tiles.")

canvas = Image.new("RGBA", ((X1 - X0 + 1) * 256, (Y1 - Y0 + 1) * 256))
for z in range(15, TOP + 1):                 # coarse first, finer on top
    k = 2 ** (TOP - z)
    for (tz, x, y), blob in tiles.items():
        if tz == z and X0 <= x * k <= X1 and Y0 <= y * k <= Y1:
            im = Image.open(io.BytesIO(blob)).convert("RGBA").resize((256 * k, 256 * k), Image.LANCZOS)
            canvas.paste(im, ((x * k - X0) * 256, (y * k - Y0) * 256), im.getchannel("A").point(lambda a: 255 * (a > 127)))
if not canvas.getbbox():
    sys.exit("No Isfiya tiles in the cache.")

out = []
for z in range(TOP, LOW - 1, -1):
    k = 2 ** (TOP - z)
    fx, fy = X0 // k, Y0 // k                # below zoom 14 the canvas is a corner of one tile
    level = canvas.resize((max(1, canvas.width // k), max(1, canvas.height // k)), Image.BOX) if k > 1 else canvas
    ox, oy = X0 * 256 // k - fx * 256, Y0 * 256 // k - fy * 256
    for x in range(fx, X1 // k + 1):
        for y in range(fy, Y1 // k + 1):
            tile = Image.new("RGBA", (256, 256))
            tile.paste(level, (ox - (x - fx) * 256, oy - (y - fy) * 256))
            if tile.getbbox():
                buf = io.BytesIO()
                tile.save(buf, "PNG", optimize=True)
                out.append((z, x, y, buf.getvalue()))


def corner(x, y):
    n = 2 ** TOP
    return math.degrees(math.atan(math.sinh(math.pi * (1 - 2 * y / n)))), x / n * 360 - 180


l, t, r, b = canvas.getbbox()
lat0, lon0 = corner(X0 + l / 256, Y0 + t / 256)
lat1, lon1 = corner(X0 + r / 256, Y0 + b / 256)

os.makedirs(os.path.dirname(os.path.abspath(OUT)), exist_ok=True)
if os.path.exists(OUT):
    os.remove(OUT)
# The tables QGC 5.0 writes when it exports a tile set (QGCTileCacheWorker::_createDB).
new = sqlite3.connect(OUT)
new.executescript("""
CREATE TABLE Tiles (tileID INTEGER PRIMARY KEY NOT NULL, hash TEXT NOT NULL UNIQUE, format TEXT NOT NULL, tile BLOB NULL, size INTEGER, type INTEGER, date INTEGER DEFAULT 0);
CREATE INDEX hash ON Tiles ( hash, size, type );
CREATE TABLE TileSets (setID INTEGER PRIMARY KEY NOT NULL, name TEXT NOT NULL UNIQUE, typeStr TEXT, topleftLat REAL DEFAULT 0.0, topleftLon REAL DEFAULT 0.0, bottomRightLat REAL DEFAULT 0.0, bottomRightLon REAL DEFAULT 0.0, minZoom INTEGER DEFAULT 3, maxZoom INTEGER DEFAULT 3, type INTEGER DEFAULT -1, numTiles INTEGER DEFAULT 0, defaultSet INTEGER DEFAULT 0, date INTEGER DEFAULT 0);
CREATE TABLE SetTiles (setID INTEGER, tileID INTEGER);
CREATE TABLE TilesDownload (setID INTEGER, hash TEXT NOT NULL UNIQUE, type INTEGER, x INTEGER, y INTEGER, z INTEGER, state INTEGER DEFAULT 0);
""")
now = int(time.time())
new.execute("INSERT INTO TileSets VALUES (1,?,?,?,?,?,?,?,?,?,?,0,?)",
            ("Forge Isfiya", LAYER, lat0, lon0, lat1, lon1, LOW, TOP, MAP_ID, len(out), now))
for i, (z, x, y, png) in enumerate(out, 1):
    new.execute("INSERT INTO Tiles VALUES (?,?,?,?,?,?,?)", (i, "%s%08d%08d%03d" % (prefix, x, y, z), "png", png, len(png), MAP_ID, now))
    new.execute("INSERT INTO SetTiles VALUES (1,?)", (i,))
new.commit()
new.close()
print(f"{len(out)} tiles, {os.path.getsize(OUT) / 1e6:.1f} MB, {lat0:.5f},{lon0:.5f} to {lat1:.5f},{lon1:.5f} -> {os.path.normpath(OUT)}")
