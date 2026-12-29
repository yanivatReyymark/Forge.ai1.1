"""Builds the offline Isfiya aerial map for QGroundControl: Build/QgcMap/isfiya.qgctiledb

QGC imports it once (Application Settings > Maps > Import Map Tiles) and then shows it with no
internet, as provider CustomURL / type Custom.

Source: isfaia_ortho.png, the drone orthophoto (8192 x 8168, no georeference of its own).
Anchoring: the photo was matched feature by feature against the terrain textures of the IsfaiaFull
scene, whose chunks sit at known Unity coordinates. 3,935 points over all 8 chunks fit one transform to
8 cm rms: a plain scale and shift, no rotation (X_WEST, Z_NORTH, METRES below). Unity metres then go
to lat/lon through the scene's Georeference origin, the same way Forge computes the vehicle's GPS -
so the vehicle in QGC stands on the same spot of the photo as in the simulator.
The painted arrows in the photo are replaced with the same ground taken from the terrain textures.

Usage:  python make_qgc_map.py <isfaia_ortho.png> [output.qgctiledb] [max MB]     (needs numpy, opencv-python)
"""
import math, os, sqlite3, sys, time
import cv2
import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
if len(sys.argv) < 2 or not os.path.exists(sys.argv[1]):
    sys.exit("Usage: python make_qgc_map.py <isfaia_ortho.png> [output.qgctiledb] [max MB]")
OUT = sys.argv[2] if len(sys.argv) > 2 else os.path.join(HERE, "..", "Build", "QgcMap", "isfiya.qgctiledb")
LIMIT = float(sys.argv[3]) * 1e6 if len(sys.argv) > 3 else 5e6
TEXTURES = os.path.join(HERE, "..", "Assets", "_Project", "Extracted", "IsfaiaFull", "Textures", "asset_%05d.png")
# Terrain textures (buildings included) by the Unity x, z of their south-west corner; 128 m each.
CHUNKS = {(-128, -256): 1812, (-128, -128): 1806, (-128, 0): 1818, (-128, 128): 1824,
          (0, -256): 1836, (0, -128): 1830, (0, 0): 1842, (0, 128): 1848}
X_WEST, Z_NORTH, METRES = -365.60, 355.72, 0.087274         # photo's top-left corner in Unity, metres per pixel
LAT0, LON0, ALT0 = 32.711424959284976, 35.07600912103535, 428.9080644781121   # Georeference in IsfaiaFull
LAYER, LAYER_HASH, MAP_ID = "CustomURL Custom", "0641461492", 36              # as QGC 5.0 names and numbers it
TOP, LOW = 20, 14                                           # 20 is QGC's deepest zoom: 0.126 m per pixel here
BACK = (60, 60, 60)

photo = cv2.imdecode(np.fromfile(sys.argv[1], np.uint8), cv2.IMREAD_COLOR)
H, W = photo.shape[:2]

# ---- arrows ------------------------------------------------------------------------------------------
found = np.zeros((H, W), np.uint8)
for bgr in ((204, 72, 63), (36, 28, 237)):
    found |= cv2.inRange(photo, tuple(max(0, v - 28) for v in bgr), tuple(min(255, v + 28) for v in bgr))
count, labels, stats, _ = cv2.connectedComponentsWithStats(cv2.morphologyEx(found, cv2.MORPH_CLOSE, np.ones((5, 5), np.uint8)))
arrows = 0
for i in range(1, count):
    x, y, w, h, area = stats[i]
    if area < 2000:
        continue
    pad = 24
    x0, y0, x1, y1 = x - pad, y - pad, x + w + pad, y + h + pad
    hole = cv2.dilate((labels[y0:y1, x0:x1] == i).astype(np.uint8), np.ones((9, 9), np.uint8))
    patch = np.zeros((y1 - y0, x1 - x0, 3), np.uint8)
    for (cx, cz), number in CHUNKS.items():                 # an arrow may straddle two chunks
        px, py = (cx - X_WEST) / METRES - x0, (Z_NORTH - cz - 128) / METRES - y0
        size = 128 / METRES
        if px > patch.shape[1] or py > patch.shape[0] or px + size < 0 or py + size < 0:
            continue
        texture = cv2.imread(TEXTURES % number, cv2.IMREAD_COLOR)
        if texture is None:
            sys.exit("Missing terrain texture " + TEXTURES % number)
        k = size / texture.shape[1]
        move = np.float64([[k, 0, px + k / 2 - .5], [0, k, py + k / 2 - .5]])
        patch = np.where((patch == 0).all(2, keepdims=True),
                         cv2.warpAffine(texture, move, (patch.shape[1], patch.shape[0]), flags=cv2.INTER_AREA), patch)
    here = photo[y0:y1, x0:x1].astype(np.float32)
    around = (cv2.dilate(hole, np.ones((13, 13), np.uint8)) > hole) & (patch.sum(2) > 60)
    patch = patch.astype(np.float32)
    patch += np.median(here[around], 0) - np.median(patch[around], 0)
    soft = cv2.GaussianBlur(cv2.dilate(hole, np.ones((5, 5), np.uint8)).astype(np.float32), (7, 7), 0)[..., None]
    photo[y0:y1, x0:x1] = np.clip(here * (1 - soft) + patch * soft, 0, 255).astype(np.uint8)
    arrows += 1

# ---- Unity metres -> lat/lon -> web-mercator pixels ----------------------------------------------------
A, E2 = 6378137.0, (1 / 298.257223563) * (2 - 1 / 298.257223563)


def ecef(lat, lon, h):
    n = A / math.sqrt(1 - E2 * math.sin(lat) ** 2)
    return np.array([(n + h) * math.cos(lat) * math.cos(lon), (n + h) * math.cos(lat) * math.sin(lon),
                     (n * (1 - E2) + h) * math.sin(lat)])


la, lo = math.radians(LAT0), math.radians(LON0)
EAST = np.array([-math.sin(lo), math.cos(lo), 0])
NORTH = np.array([-math.sin(la) * math.cos(lo), -math.sin(la) * math.sin(lo), math.cos(la)])


def mercator(px, py):
    """Photo pixel (corner-based) to zoom-20 global pixel."""
    p = ecef(la, lo, ALT0) + EAST * (X_WEST + px * METRES) + NORTH * (Z_NORTH - py * METRES)
    r = math.hypot(p[0], p[1])
    lat = math.atan2(p[2], r * (1 - E2))
    for _ in range(6):
        n = A / math.sqrt(1 - E2 * math.sin(lat) ** 2)
        lat = math.atan2(p[2], r * (1 - E2 * n / (r / math.cos(lat))))
    size = 256 * 2 ** TOP
    return (math.atan2(p[1], p[0]) / (2 * math.pi) + .5) * size, (1 - math.asinh(math.tan(lat)) / math.pi) / 2 * size


grid = np.array([(x, y) for x in np.linspace(0, W, 5) for y in np.linspace(0, H, 5)])
target = np.array([mercator(*g) for g in grid])
fit, *_ = np.linalg.lstsq(np.c_[grid, np.ones(len(grid))], target, rcond=None)      # an affine is exact enough here
worst = np.abs(np.c_[grid, np.ones(len(grid))] @ fit - target).max() * 0.1256
corners = np.array([mercator(*c) for c in ((0, 0), (W, 0), (0, H), (W, H))])
step = 2 ** (TOP - 16)                                      # whole zoom-16 tiles
X0, Y0 = (np.floor(corners.min(0) / 256 / step) * step).astype(int)
X1, Y1 = (np.ceil(corners.max(0) / 256 / step) * step).astype(int)
# Rendered at twice the size and averaged down, so nothing of the finer photo is skipped.
move = np.float64([[2 * fit[0, 0], 2 * fit[1, 0], 2 * (fit[2, 0] - X0 * 256)],
                   [2 * fit[0, 1], 2 * fit[1, 1], 2 * (fit[2, 1] - Y0 * 256)]])
move[:, 2] += (move[:, 0] + move[:, 1]) / 2 - .5            # corner-based to centre-based pixels
levels = {TOP: np.zeros(((Y1 - Y0) * 256, (X1 - X0) * 256, 3), np.uint8)}
for ty in range(Y1 - Y0):
    for tx in range(X1 - X0):
        part = move.copy()
        part[:, 2] -= (tx * 512, ty * 512)
        tile = cv2.warpAffine(photo, part, (512, 512), flags=cv2.INTER_CUBIC, borderValue=BACK)
        levels[TOP][ty * 256:ty * 256 + 256, tx * 256:tx * 256 + 256] = cv2.resize(tile, (256, 256), interpolation=cv2.INTER_AREA)
del photo
for z in range(TOP - 1, 15, -1):
    up = levels[z + 1]
    levels[z] = cv2.resize(up, (up.shape[1] // 2, up.shape[0] // 2), interpolation=cv2.INTER_AREA)
origin = {z: (X0 >> TOP - z, Y0 >> TOP - z) for z in range(TOP, 15, -1)}
for z in range(15, LOW - 1, -1):                            # below 16 the area is only part of the tiles
    up, (ox, oy) = levels[z + 1], origin[z + 1]
    x0, y0, x1, y1 = ox // 2, oy // 2, (ox + up.shape[1] // 256 + 1) // 2, (oy + up.shape[0] // 256 + 1) // 2
    board = np.full(((y1 - y0) * 512, (x1 - x0) * 512, 3), BACK, np.uint8)
    board[(oy - 2 * y0) * 256:(oy - 2 * y0) * 256 + up.shape[0], (ox - 2 * x0) * 256:(ox - 2 * x0) * 256 + up.shape[1]] = up
    levels[z], origin[z] = cv2.resize(board, None, fx=.5, fy=.5, interpolation=cv2.INTER_AREA), (x0, y0)


def encode(quality):
    out = []
    for z, image in levels.items():
        for ty in range(image.shape[0] // 256):
            for tx in range(image.shape[1] // 256):
                tile = image[ty * 256:ty * 256 + 256, tx * 256:tx * 256 + 256]
                if (tile == BACK[0]).all():
                    continue
                ok, data = cv2.imencode(".jpg", tile, [cv2.IMWRITE_JPEG_QUALITY, quality, cv2.IMWRITE_JPEG_OPTIMIZE, 1])
                out.append((z, origin[z][0] + tx, origin[z][1] + ty, data.tobytes()))
    return out


def write(tiles):
    os.makedirs(os.path.dirname(os.path.abspath(OUT)), exist_ok=True)
    if os.path.exists(OUT):
        os.remove(OUT)

    def corner(p):
        n = 256 * 2 ** TOP
        return math.degrees(math.atan(math.sinh(math.pi * (1 - 2 * p[1] / n)))), p[0] / n * 360 - 180

    (lat0, lon0), (lat1, lon1) = corner(corners.min(0)), corner(corners.max(0))
    # The tables QGC 5.0 writes when it exports a tile set (QGCTileCacheWorker::_createDB).
    db = sqlite3.connect(OUT)
    db.executescript("""
CREATE TABLE Tiles (tileID INTEGER PRIMARY KEY NOT NULL, hash TEXT NOT NULL UNIQUE, format TEXT NOT NULL, tile BLOB NULL, size INTEGER, type INTEGER, date INTEGER DEFAULT 0);
CREATE INDEX hash ON Tiles ( hash, size, type );
CREATE TABLE TileSets (setID INTEGER PRIMARY KEY NOT NULL, name TEXT NOT NULL UNIQUE, typeStr TEXT, topleftLat REAL DEFAULT 0.0, topleftLon REAL DEFAULT 0.0, bottomRightLat REAL DEFAULT 0.0, bottomRightLon REAL DEFAULT 0.0, minZoom INTEGER DEFAULT 3, maxZoom INTEGER DEFAULT 3, type INTEGER DEFAULT -1, numTiles INTEGER DEFAULT 0, defaultSet INTEGER DEFAULT 0, date INTEGER DEFAULT 0);
CREATE TABLE SetTiles (setID INTEGER, tileID INTEGER);
CREATE TABLE TilesDownload (setID INTEGER, hash TEXT NOT NULL UNIQUE, type INTEGER, x INTEGER, y INTEGER, z INTEGER, state INTEGER DEFAULT 0);
""")
    now = int(time.time())
    db.execute("INSERT INTO TileSets VALUES (1,?,?,?,?,?,?,?,?,?,?,0,?)",
               ("Forge Isfiya", LAYER, lat0, lon0, lat1, lon1, LOW, TOP, MAP_ID, len(tiles), now))
    for i, (z, x, y, data) in enumerate(tiles, 1):
        db.execute("INSERT INTO Tiles VALUES (?,?,?,?,?,?,?)",
                   (i, "%s%08d%08d%03d" % (LAYER_HASH, x, y, z), "jpg", data, len(data), MAP_ID, now))
        db.execute("INSERT INTO SetTiles VALUES (1,?)", (i,))
    db.commit()
    db.close()
    return os.path.getsize(OUT)


low, high = 10, 92                                          # best JPEG quality that fits the limit
while low < high:
    mid = (low + high + 1) // 2
    if sum(len(t[3]) + 260 for t in encode(mid)) * 1.03 < LIMIT:
        low = mid
    else:
        high = mid - 1
tiles = encode(low)
size = write(tiles)
while size > LIMIT and low > 5:
    low -= 1
    tiles = encode(low)
    size = write(tiles)
print(f"{arrows} arrows removed, {len(tiles)} tiles, JPEG quality {low}, {size / 1e6:.2f} MB, "
      f"projection error {worst * 100:.1f} cm -> {os.path.normpath(OUT)}")
