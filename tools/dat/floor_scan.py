"""Floor scanner: finds where the surface a player can stand on in the DRAWN world (static meshes, level BSP) differs from the
server's geodata, and writes a table of corrections for the client (stairs, ramps, platforms, curbs - every place at once).

For every geodata cell (16 x 16 units) and every layer of it the scanner looks for the drawn up-facing surface under that cell
and picks the highest one in [layer height - 64, layer height + 16] units (T). The cell goes into the table when
  - T differs from the default of the client (layer height - 32) by more than 6 units (steps, ramps, platforms), or
  - the terrain under the cell lies in the window of the client's floor ray (layer - 192 .. layer + 40) and differs from T by more
    than 6 units: the client would stand on the terrain instead of the floor (Schuttgart stairs: terrain 63 units under the
    floor made the player sink).

Output: assets/floors/XX_YY.bin = int32 count, then count x int32 key, then count x int16 z.
key = (layer << 22) | (gy << 11) | gx with gx, gy the zone-local geodata cell (0..2047), layer the index of the layer
(0 = the highest, as in the geodata file); z = the drawn floor height in world units.
Usage: python floor_scan.py all | 22_13 22_19 ...   (stats are printed; --report prints the clusters of corrections)
"""
import json
import math
import os
import struct
import sys
from concurrent.futures import ProcessPoolExecutor

import numpy as np

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
A = os.path.join(ROOT, 'assets')
GEO = 'C:/Games/L2OFF_HF_GOD_PTS_SERVER/GeoData'
OUT = os.path.join(A, 'floors')
S = 1 / 16
DEFAULT_DROP = 32
SURFACE_BELOW, SURFACE_ABOVE = 64, 16


def read_geo(zone):
    """Geodata of a zone as arrays: local cell x, y, layer index, height (units)."""
    path = f'{GEO}/{zone}_conv.dat'
    if not os.path.exists(path):
        return None
    d = open(path, 'rb').read()
    pos = 18
    xs, ys, ls, hs = [], [], [], []

    def height(v):
        v &= 0xFFF0
        return (v - 65536 if v >= 32768 else v) // 2
    for sector in range(65536):
        n = struct.unpack_from('<h', d, pos)[0]
        pos += 2
        sx, sy = sector >> 8, sector & 255
        if n == 0:
            h = struct.unpack_from('<h', d, pos)[0]
            pos += 4
            for c in range(64):
                xs.append(sx * 8 + (c >> 3)); ys.append(sy * 8 + (c & 7)); ls.append(0); hs.append(h)
        elif n == 64:
            for c in range(64):
                v = struct.unpack_from('<H', d, pos + 2 * c)[0]
                xs.append(sx * 8 + (c >> 3)); ys.append(sy * 8 + (c & 7)); ls.append(0); hs.append(height(v))
            pos += 128
        else:
            for c in range(64):
                k = struct.unpack_from('<h', d, pos)[0]
                pos += 2
                for l in range(k):
                    v = struct.unpack_from('<H', d, pos + 2 * l)[0]
                    xs.append(sx * 8 + (c >> 3)); ys.append(sy * 8 + (c & 7)); ls.append(l); hs.append(height(v))
                pos += 2 * k
    return (np.array(xs, np.int32), np.array(ys, np.int32), np.array(ls, np.int8), np.array(hs, np.int32))


def basis(pitch, yaw, roll, sx, sy, sz):
    p, w, r = pitch * math.tau / 65536, yaw * math.tau / 65536, roll * math.tau / 65536
    sp, cp, sw, cw, sr, cr = math.sin(p), math.cos(p), math.sin(w), math.cos(w), math.sin(r), math.cos(r)
    ax = np.array([cp * cw, cp * sw, sp])
    ay = np.array([sr * sp * cw - cr * sw, sr * sp * sw + cr * cw, -sr * cp])
    az = np.array([-(cr * sp * cw + sr * sw), cw * sr - cr * sp * sw, cr * cp])
    m = lambda v: np.array([v[0], v[2], v[1]])
    return np.stack([m(ax * sx), m(az * sz), m(ay * sy)], axis=1)


_mesh_cache = {}
_opaque = None


def opaque_names():
    global _opaque
    if _opaque is None:
        _opaque = set(l.strip() for l in open(f'{A}/stex/opaque.txt'))
    return _opaque


def solid(name):
    """A material the player's eye takes for a floor: no blending, no cut-out alpha."""
    if name in ('none', 'hide', ''):
        return name == 'none'
    parts = name.split(';')
    if 'add' in parts or 'alpha' in parts:
        return False
    tex = parts[0]
    return not tex.endswith('.png') or os.path.basename(tex) in opaque_names()


def mesh_triangles(path):
    """Solid triangles of a glb in Godot axes, (n, 3, 3), cached."""
    if path in _mesh_cache:
        return _mesh_cache[path]
    result = None
    if os.path.exists(path):
        b = open(path, 'rb').read()
        jl = struct.unpack_from('<I', b, 12)[0]
        j = json.loads(b[20:20 + jl])
        off = 20 + jl + 8

        def acc(i):
            a = j['accessors'][i]
            bv = j['bufferViews'][a['bufferView']]
            o = off + bv.get('byteOffset', 0) + a.get('byteOffset', 0)
            n = a['count']
            if a['componentType'] == 5126:
                return np.frombuffer(b, dtype='<f4', count=n * 3, offset=o).reshape(n, 3)
            return np.frombuffer(b, dtype={5123: '<u2', 5125: '<u4'}[a['componentType']], count=n, offset=o)
        parts = []
        for prim in j['meshes'][0]['primitives']:
            if not solid(j['materials'][prim['material']].get('name', '')):
                continue
            pos = acc(prim['attributes']['POSITION'])
            idx = acc(prim['indices']).reshape(-1, 3)
            parts.append(pos[idx].astype(np.float64))
        if parts:
            result = np.concatenate(parts)
    _mesh_cache[path] = result
    return result


def world_triangles(zone):
    """Up-facing solid triangles of the static meshes and level BSP of a zone and its neighbours, in world units (x, y, z)."""
    zx, zy = (int(v) for v in zone.split('_'))
    x0, y0 = (zx - 20) * 32768, (zy - 18) * 32768
    out, flags = [], []
    for dx in (-1, 0, 1):
        for dy in (-1, 0, 1):
            f = f'{A}/objects/{zx + dx}_{zy + dy}.tsv'
            if not os.path.exists(f):
                continue
            for line in open(f, encoding='utf-8'):
                t = line.rstrip('\n').split('\t')
                x, y, z = float(t[1]), float(t[2]), float(t[3])
                if not (x0 - 4096 <= x <= x0 + 32768 + 4096 and y0 - 4096 <= y <= y0 + 32768 + 4096):
                    continue
                name = t[0]
                dot, last = name.find('.'), name.rfind('.')
                tri = mesh_triangles(f'{A}/static/{name[:dot]}/{name[last + 1:]}.glb')
                if tri is None:
                    continue
                B = basis(int(t[4]), int(t[5]), int(t[6]), float(t[7]), float(t[8]), float(t[9]))
                w = tri @ B.T                                       # local -> Godot axes (units / 16)
                e1, e2 = w[:, 1] - w[:, 0], w[:, 2] - w[:, 0]
                n = np.cross(e1, e2)
                ln = np.linalg.norm(n, axis=1)
                ratio = n[:, 1] / np.where(ln > 0, ln, 1)
                is_bsp = name.startswith('bsp_')
                # level BSP is a single-sided collider: only faces looking up are caught by the client's rays
                ok = (ln > 1e-9) & ((ratio > 0.7) if is_bsp else (np.abs(ratio) > 0.7))
                if not ok.any():
                    continue
                w = w[ok]
                # Godot (x, up, y) -> world units (x, y, z)
                world = np.stack([w[..., 0] * 16 + x, w[..., 2] * 16 + y, w[..., 1] * 16 + z], axis=-1)
                out.append(world)
                flags.append(np.full(len(world), is_bsp))
    if not out:
        return np.zeros((0, 3, 3)), np.zeros(0, bool)
    return np.concatenate(out), np.concatenate(flags)


def raster(tris, x0, y0):
    """Samples the triangles at the centres of the geodata cells: returns (cell key gy * 2048 + gx, z) arrays."""
    keys, zs = [], []
    for t in tris:
        gx = (t[:, 0] - x0) / 16.0
        gy = (t[:, 1] - y0) / 16.0
        ix0, ix1 = int(math.floor(gx.min() - 0.5)), int(math.ceil(gx.max() - 0.5))
        iy0, iy1 = int(math.floor(gy.min() - 0.5)), int(math.ceil(gy.max() - 0.5))
        ix0, iy0 = max(ix0, 0), max(iy0, 0)
        ix1, iy1 = min(ix1, 2047), min(iy1, 2047)
        if ix1 < ix0 or iy1 < iy0:
            continue
        cx, cy = np.meshgrid(np.arange(ix0, ix1 + 1) + 0.5, np.arange(iy0, iy1 + 1) + 0.5)
        cx, cy = cx.ravel(), cy.ravel()
        d = (gy[1] - gy[2]) * (gx[0] - gx[2]) + (gx[2] - gx[1]) * (gy[0] - gy[2])
        if abs(d) < 1e-9:
            continue
        l1 = ((gy[1] - gy[2]) * (cx - gx[2]) + (gx[2] - gx[1]) * (cy - gy[2])) / d
        l2 = ((gy[2] - gy[0]) * (cx - gx[2]) + (gx[0] - gx[2]) * (cy - gy[2])) / d
        l3 = 1 - l1 - l2
        m = (l1 >= -1e-9) & (l2 >= -1e-9) & (l3 >= -1e-9)
        if not m.any():
            continue
        z = l1[m] * t[0, 2] + l2[m] * t[1, 2] + l3[m] * t[2, 2]
        keys.append((cy[m].astype(np.int64) - 0) .astype(np.int64) // 1 * 2048 + (cx[m].astype(np.int64)))
        zs.append(z)
    if not keys:
        return np.zeros(0, np.int64), np.zeros(0)
    return np.concatenate(keys), np.concatenate(zs)


def terrain_height(zone, x, y):
    """Client terrain height under world points (NaN where there is no terrain or the quad is a hole)."""
    d = f'{A}/terrain/{zone}'
    if not (os.path.exists(f'{d}/height.r16') and os.path.exists(f'{d}/terrain.json')):
        return np.full(len(x), np.nan)
    zx, zy = (int(v) for v in zone.split('_'))
    h = np.fromfile(f'{d}/height.r16', dtype='<u2').reshape(256, 256).astype(np.float64)
    j = json.load(open(f'{d}/terrain.json'))
    sz, lz = j['scale'][2], j['location'][2]
    hh = (h - 32768) * sz / 256 + lz
    i = (x - (zx - 20) * 32768) / 128.0
    jj = (y - (zy - 18) * 32768) / 128.0
    a = np.clip(i.astype(np.int64), 0, 254)
    b = np.clip(jj.astype(np.int64), 0, 254)
    fx, fy = np.clip(i - a, 0, 1), np.clip(jj - b, 0, 1)
    ht = (hh[b, a] * (1 - fx) + hh[b, a + 1] * fx) * (1 - fy) + (hh[b + 1, a] * (1 - fx) + hh[b + 1, a + 1] * fx) * fy
    vp = f'{d}/vis.bin'
    if os.path.exists(vp):
        bits = np.unpackbits(np.frombuffer(open(vp, 'rb').read(), dtype=np.uint8), bitorder='little')
        ht = np.where(bits[b * 256 + a] == 0, np.nan, ht)
    return ht


def scan(zone):
    try:
        return scan_zone(zone)
    except Exception as e:
        return zone, None


def scan_zone(zone):
    geo = read_geo(zone)
    if geo is None:
        return zone, None
    zx, zy = (int(v) for v in zone.split('_'))
    x0, y0 = (zx - 20) * 32768, (zy - 18) * 32768
    tris, bsp_flags = world_triangles(zone)
    keys, zs = raster(tris, x0, y0)
    if len(keys) == 0:
        return zone, (0, 0, 0)
    bkeys, bzs = raster(tris[bsp_flags], x0, y0) if bsp_flags.any() else (np.zeros(0, np.int64), np.zeros(0))
    gx, gy, layer, hg = geo
    # surfaces sorted by (cell, z); look up, for each geodata layer, the highest surface <= layer height + SURFACE_ABOVE
    zi = np.round(zs).astype(np.int64)
    comb = keys * 131072 + (zi + 65536)
    order = np.argsort(comb)
    comb = comb[order]
    cell = (gy.astype(np.int64) << 11) + gx
    probe = cell * 131072 + (hg + SURFACE_ABOVE + 65536)
    pos = np.searchsorted(comb, probe, side='right') - 1
    valid = pos >= 0
    pos = np.where(valid, pos, 0)
    found = comb[pos]
    same = valid & ((found // 131072) == cell)
    zfound = (found % 131072) - 65536
    good = same & (zfound >= hg - SURFACE_BELOW)
    cx = (zx - 20) * 32768 + gx * 16 + 8.0
    cy = (zy - 18) * 32768 + gy * 16 + 8.0
    ht = terrain_height(zone, cx, cy)
    catches = good & ~np.isnan(ht) & (ht >= hg - 192) & (ht <= hg + 40) & (np.abs(ht - zfound) > 3)
    # the level BSP the client's rays would catch before the floor: highest BSP face in the ray window (a cell with one layer: down to
    # 192 units, the client's second ray; else 64)
    if len(bkeys):
        bcomb = np.sort(bkeys * 131072 + (np.round(bzs).astype(np.int64) + 65536))
        count = np.bincount(cell, minlength=2048 * 2048)[cell]
        bpos = np.searchsorted(bcomb, cell * 131072 + (hg + 40 + 65536), side='right') - 1
        bvalid = bpos >= 0
        bpos = np.where(bvalid, bpos, 0)
        bfound = bcomb[bpos]
        bz = (bfound % 131072) - 65536
        below = np.where(count == 1, 192, 64)
        bsp_catches = good & bvalid & ((bfound // 131072) == cell) & (bz >= hg - below) & (np.abs(bz - zfound) > 3)
        catches = catches | bsp_catches
    differs = good & ((np.abs(zfound - (hg - DEFAULT_DROP)) > 3) | catches)
    sel = np.nonzero(differs)[0]
    if len(sel) == 0:
        return zone, (len(hg), int(good.sum()), 0)
    far = good & (np.abs(zfound - (hg - DEFAULT_DROP)) > 10)
    if len(sel) > 1_500_000:
        return zone, (len(hg), int(good.sum()), -len(sel))   # a dummy zone of the world's edge: no table
    if far.sum() > 0.9 * good.sum():
        return zone, (len(hg), int(good.sum()), -len(sel))   # the geodata does not belong to these meshes (a dummy zone): no table
    k = (layer[sel].astype(np.int64) << 22) | (gy[sel].astype(np.int64) << 11) | gx[sel]
    z = zfound[sel]
    order = np.argsort(k)
    k, z = k[order], z[order]
    os.makedirs(OUT, exist_ok=True)
    with open(f'{OUT}/{zone}.bin', 'wb') as f:
        f.write(struct.pack('<i', len(k)))
        f.write(k.astype('<i4').tobytes())
        f.write(z.astype('<i2').tobytes())
    return zone, (len(hg), int(good.sum()), len(k))


if __name__ == '__main__':
    zones = [a for a in sys.argv[1:] if not a.startswith('--')]
    if zones == ['all']:
        zones = sorted(f[:-4] for f in os.listdir(f'{A}/objects') if f.endswith('.tsv') and f[:2].isdigit())
    with ProcessPoolExecutor(max(2, (os.cpu_count() or 4) - 2)) as pool:
        for zone, st in pool.map(scan, zones):
            if st is None:
                print(zone, 'no geodata')
            else:
                print(f'{zone}: cells {st[0]}, with a drawn floor {st[1]}, corrections {st[2]}', flush=True)
