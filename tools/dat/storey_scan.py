"""Multi-storey structures of the world: temples, towers, castles with cellars, ramps over ramps. A cell of the server's geodata with
layers more than 150 units apart is a place where two floors lie over each other; connected groups of such cells are the buildings.
For every group: zone, centre, size (cells), storeys (most layers over one cell), floor heights, and how much of it has a drawn floor
(assets/floors tables or static meshes) - the ones the client needs the all-layers tap plane (GameView.TerrainData.BuildFaces) for.
Writes tools/umodel-test/storeys.tsv and prints the biggest groups. Usage: python storey_scan.py all | 21_16 ... [--min 150]"""
import os
import sys
from concurrent.futures import ProcessPoolExecutor

import numpy as np
from scipy import ndimage

import floor_scan as fs

GAP = 150
MIN_CELLS = 120          # ~ 30 x 30 m: smaller groups are bridges and balconies


def scan(zone):
    try:
        geo = fs.read_geo(zone)
        if geo is None:
            return zone, []
        gx, gy, layer, hg = geo
        zx, zy = (int(v) for v in zone.split('_'))
        cell = (gy.astype(np.int64) << 11) + gx
        order = np.argsort(cell, kind='stable')
        cs, hs = cell[order], hg[order]
        starts = np.flatnonzero(np.r_[True, cs[1:] != cs[:-1]])
        counts = np.diff(np.r_[starts, len(cs)])
        hmax = np.maximum.reduceat(hs, starts)
        hmin = np.minimum.reduceat(hs, starts)
        multi = (counts >= 2) & (hmax - hmin >= GAP)
        grid = np.zeros((2048, 2048), bool)
        ids = cs[starts][multi]
        grid[ids >> 11, ids & 2047] = True
        lab, n = ndimage.label(grid, structure=np.ones((3, 3)))
        rows = []
        if n == 0:
            return zone, rows
        sizes = ndimage.sum(grid, lab, range(1, n + 1))
        for k in np.flatnonzero(sizes >= MIN_CELLS) + 1:
            ys, xs = np.nonzero(lab == k)
            cid = (ys.astype(np.int64) << 11) + xs
            idx = np.searchsorted(cs[starts], cid)
            storeys = int(counts[idx].max())
            lo, hi = int(hmin[idx].min()), int(hmax[idx].max())
            cx = (zx - 20) * 32768 + int(xs.mean() * 16) - 0 + 8
            cy = (zy - 18) * 32768 + int(ys.mean() * 16) + 8
            # floors of a typical cell: the layers heights of the centre-most cell
            mid = idx[len(idx) // 2]
            floors = sorted(hs[starts[mid]:starts[mid] + counts[mid]].tolist())
            rows.append((zone, int(sizes[k - 1]), storeys, cx, cy, lo, hi, floors))
        return zone, rows
    except Exception as e:
        return zone, []


if __name__ == '__main__':
    zones = [a for a in sys.argv[1:] if not a.startswith('--')]
    if zones == ['all']:
        zones = sorted(f[:-4] for f in os.listdir(f'{fs.A}/objects') if f.endswith('.tsv') and f[:2].isdigit())
    allrows = []
    with ProcessPoolExecutor(max(2, (os.cpu_count() or 4) - 2)) as pool:
        for zone, rows in pool.map(scan, zones):
            allrows.extend(rows)
    allrows.sort(key=lambda r: -r[1])
    # a hint for each group: the nearest named NPC spawns of the server (npcpos.txt), to tell which building it is
    import re
    from scipy.spatial import cKDTree
    spawns = []
    for ln in open('C:/Games/L2OFF_HF_GOD_PTS_SERVER/!H5.NCSoft+Extender.December.2021/L2PTSH5/Script/npcpos.txt', encoding='utf-16').read().splitlines():
        m = re.match(r'npc(?:_ex)?_begin\s+\[([^\]]+)\]\s+pos=\{(-?\d+);(-?\d+);(-?\d+);', ln)
        if m:
            spawns.append((m[1], int(m[2]), int(m[3])))
    tree = cKDTree(np.array([(x, y) for _, x, y in spawns], float))
    hinted = []
    for r in allrows:
        d, ix = tree.query([r[3], r[4]], k=3, distance_upper_bound=1500)
        names = [spawns[i][0] for dd, i in zip(d, ix) if np.isfinite(dd)]
        hinted.append(r + (', '.join(names),))
    allrows = hinted
    out = os.path.join(fs.ROOT, 'tools', 'umodel-test', 'storeys.tsv')
    with open(out, 'w', encoding='utf-8') as f:
        f.write('zone\tcells\tstoreys\tx\ty\tzmin\tzmax\tfloors\n')
        for r in allrows:
            f.write(f'{r[0]}\t{r[1]}\t{r[2]}\t{r[3]}\t{r[4]}\t{r[5]}\t{r[6]}\t{r[7]}\n')
    print(len(allrows), 'multi-storey groups ->', out)
    print('buildings (150..40000 cells, 3+ storeys):')
    for r in [r for r in allrows if 150 <= r[1] <= 40000 and r[2] >= 3][:60]:
        print(f'{r[0]} cells {r[1]:6d} storeys {r[2]} centre {r[3]},{r[4]} z {r[5]}..{r[6]} floors {r[7][:6]} near {r[8]}')
