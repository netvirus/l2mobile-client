"""Lists the BSP polygons of a zone that bsp.py skips (flags), grouped by flag/material with the area they cover.
Usage: python bsp_skipped.py 22_19 [x y radius]"""
import sys
from collections import defaultdict

import numpy as np

import bsp
import ue2

zone = sys.argv[1]
near = tuple(float(v) for v in sys.argv[2:5]) if len(sys.argv) >= 5 else None
p = ue2.Package(f'{bsp.CLIENT}/MAPS/{zone}.unr')
vectors, points, nodes, surfs, verts = bsp.read_model(p)
groups = defaultdict(list)
for vert_pool, surf_index, count in nodes:
    if count < 3 or surf_index >= len(surfs):
        continue
    material, flags, *_ = surfs[surf_index]
    if not (flags & bsp.SKIP_FLAGS or material.startswith('L2_Skies')):
        continue
    poly = points[verts[vert_pool:vert_pool + count]].astype(np.float64)
    c = poly.mean(axis=0)
    if near and (c[0] - near[0]) ** 2 + (c[1] - near[1]) ** 2 > near[2] ** 2:
        continue
    why = [n for n, f in (('invisible', 1), ('backdrop', 0x80), ('portal', 0x04000000)) if flags & f]
    groups[(','.join(why) or 'sky', material, hex(flags))].append(c)
for (why, material, flags), cs in sorted(groups.items(), key=lambda kv: -len(kv[1])):
    a = np.array(cs)
    print(f'{why:10s} {flags:12s} n={len(cs):4d} {material:40s} x {a[:, 0].min():.0f}..{a[:, 0].max():.0f} y {a[:, 1].min():.0f}..{a[:, 1].max():.0f} z {a[:, 2].min():.0f}..{a[:, 2].max():.0f}')
