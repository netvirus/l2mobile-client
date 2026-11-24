"""Level BSP of the lobby maps (Lobby01: the character selection hall, Lobby02: the character creation stage) to glb.

Same conversion as bsp.py, but the lobby maps are not zones of the world: coordinates are kept as they are and
only the polygons inside a box are taken (the maps hold other scenes far away). Output: assets/static/bsp_<map>/
c<i>_<j>.glb (4096 unit chunks of the map's own grid) and the placement lines in assets/objects/<map>.tsv.

Usage: python bsp_lobby.py
"""
import os

import numpy as np

import bsp
import ue2

# map -> (x0, x1, y0, y1, z0, z1) of the scene
REGIONS = {
    'Lobby02': (178500, 187500, -255000, -249000, -20000, 5000),
    'Lobby01': (145000, 156500, -246000, -233000, -20000, -7000),
}


def convert(name):
    x0, x1, y0, y1, z0, z1 = REGIONS[name]
    p = ue2.Package(f'{bsp.CLIENT}/MAPS/{name}.unr')
    vectors, points, nodes, surfs, verts = bsp.read_model(p)
    chunks = {}
    for vert_pool, surf_index, count in nodes:
        if count < 3 or surf_index >= len(surfs):
            continue
        material, flags, base, _normal, tex_u, tex_v = surfs[surf_index]
        if flags & bsp.SKIP_FLAGS or material.startswith('L2_Skies'):
            continue
        poly = points[verts[vert_pool:vert_pool + count]].astype(np.float64)
        c = poly.mean(axis=0)
        if not (x0 <= c[0] <= x1 and y0 <= c[1] <= y1 and z0 <= c[2] <= z1):
            continue
        tex, w, h = bsp.texture_info(material)
        if tex == 'hide':
            continue
        rel = poly - points[base]
        chunks.setdefault((int(c[0] // bsp.CHUNK), int(c[1] // bsp.CHUNK)), []).append(
            (tex, poly, rel @ vectors[tex_u] / w, rel @ vectors[tex_v] / h))
    out_dir = os.path.join(bsp.ASSETS, 'static', f'bsp_{name}')
    os.makedirs(out_dir, exist_ok=True)
    lines = []
    for (ci, cj), polys in chunks.items():
        cx, cy = (ci + 0.5) * bsp.CHUNK, (cj + 0.5) * bsp.CHUNK
        bsp.write_glb(os.path.join(out_dir, f'c{ci}_{cj}.glb'), polys, cx, cy)
        lines.append(f'bsp_{name}.c{ci}_{cj}\t{cx:.1f}\t{cy:.1f}\t0.0\t0\t0\t0\t1.0000\t1.0000\t1.0000\n')
    tsv = os.path.join(bsp.ASSETS, 'objects', name + '.tsv')
    old = [l for l in open(tsv, encoding='utf-8')] if os.path.exists(tsv) else []
    old = [l for l in old if not l.startswith('bsp_')]
    with open(tsv, 'w', encoding='utf-8', newline='\n') as f:
        f.writelines(old + lines)
    return sum(len(v) for v in chunks.values()), len(chunks)


if __name__ == '__main__':
    for name in REGIONS:
        print(name, convert(name))
