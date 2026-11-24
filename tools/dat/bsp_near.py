"""BSP polygons of a zone near a point (kept and skipped), grouped by material/flags, with the horizontal/vertical kind.
Usage: python bsp_near.py 22_19 x y radius"""
import sys
from collections import defaultdict

import numpy as np

import bsp
import ue2

zone = sys.argv[1]
cx, cy, rad = (float(v) for v in sys.argv[2:5])
p = ue2.Package(f'{bsp.CLIENT}/MAPS/{zone}.unr')
vectors, points, nodes, surfs, verts = bsp.read_model(p)
groups = defaultdict(list)
for vert_pool, surf_index, count in nodes:
    if count < 3 or surf_index >= len(surfs):
        continue
    material, flags, *_ = surfs[surf_index]
    poly = points[verts[vert_pool:vert_pool + count]].astype(np.float64)
    c = poly.mean(axis=0)
    if (c[0] - cx) ** 2 + (c[1] - cy) ** 2 > rad * rad:
        continue
    n = np.cross(poly[1] - poly[0], poly[2] - poly[0])
    n = n / (np.linalg.norm(n) + 1e-9)
    kind = 'wall' if abs(n[2]) < 0.3 else 'floor/ceil'
    skip = bool(flags & bsp.SKIP_FLAGS)
    groups[(material.split('.')[-1], hex(flags), kind, 'SKIP' if skip else 'draw')].append(c)
for (m, fl, kind, skip), cs in sorted(groups.items(), key=lambda kv: -len(kv[1])):
    a = np.array(cs)
    print(f'{skip} {kind:10s} {fl:12s} n={len(cs):3d} {m:32s} z {a[:, 2].min():.0f}..{a[:, 2].max():.0f}')
