"""Level BSP geometry of the client maps (floors and walls of dungeons, catacombs, building interiors) to glb.

The level's UModel (the largest Model export of a .unr) is read as: UPrimitive bounds, Vectors, Points, Nodes, Surfs,
Verts (layout of Lineage 2 HF, Lineage2Ver121 / package version 123, verified on 19_10). Each node with vertices is a
convex polygon; its texture comes from the node's surface. Output: assets/static/bsp_XX_YY/c<i>_<j>.glb (vertices
relative to the chunk centre) and placement lines appended to assets/objects/XX_YY.tsv.

Usage: python bsp.py all | 19_10 ...
"""
import os
import clients
from clients import SYS
import struct
import sys
from concurrent.futures import ProcessPoolExecutor

import numpy as np
from PIL import Image

import actorx
import build_npcs
import build_static
import ue2

CLIENT = clients.CLIENT
ASSETS = build_static.ASSETS
ZONE = 32768
CHUNK = 4096
SKIP_FLAGS = 0x1 | 0x80 | 0x04000000      # invisible, fake backdrop, portal


def read_model(p):
    models = [e for e in p.exports if p.class_name(e) == 'Model']
    if not models:
        return None
    e = max(models, key=lambda m: m.size)
    _, r = p.props(e)
    r.take(25 + 16)                                   # bounding box, bounding sphere
    vectors = np.frombuffer(r.take(12 * r.idx()), dtype='<f4').reshape(-1, 3)
    points = np.frombuffer(r.take(12 * r.idx()), dtype='<f4').reshape(-1, 3)
    nodes = []
    for _ in range(r.idx()):
        r.take(16 + 8 + 1)                            # plane, zone mask, flags
        vert_pool, surf = r.idx(), r.idx()
        for _ in range(5):                            # back, front, plane, collision bound, render bound
            r.idx()
        r.take(16 + 16)                               # exclusive sphere bound, L2 extra
        r.take(2)                                     # zones
        count = r.u8()
        r.take(20)                                    # leaves, section, first vertex, light map
        nodes.append((vert_pool, surf, count))
    surf_count = r.idx()
    start = r.p
    max_vert = max((n[0] + n[2] for n in nodes), default=0)
    # Some maps store a light map index after each surface, some do not: take the layout that parses cleanly.
    for tail in (4, 0):
        r.p = start
        surfs = []
        try:
            for _ in range(surf_count):
                material = r.idx()
                flags = r.i32() & 0xFFFFFFFF
                base, normal, tex_u, tex_v, _brush_poly = (r.idx() for _ in range(5))
                r.idx()                               # actor
                r.take(16 + 4 + tail)                 # plane, light map scale, light map
                if not (-len(p.imports) <= material <= len(p.exports)) or base >= len(points)                         or max(normal, tex_u, tex_v) >= len(vectors):
                    raise ValueError('bad surface')
                surfs.append((material, flags, base, normal, tex_u, tex_v))
            mark = r.p
            if r.idx() >= max_vert:
                r.p = mark
                break
        except (ValueError, IndexError, struct.error):
            continue
    else:
        raise ValueError('unknown surface layout')
    surfs = [(p.obj_path(m) if m else '', *rest) for m, *rest in surfs]
    verts = []
    for _ in range(r.idx()):
        verts.append(r.idx())
        r.idx()                                       # side
    return vectors, points, nodes, surfs, np.array(verts, dtype=np.int64)


_tex_cache = {}


def texture_info(material):
    """Material path -> (stex relative path or 'none', texture width, height) for UV scaling."""
    if material in _tex_cache:
        return _tex_cache[material]
    result = ('none', 256, 256)
    if material:
        parts = material.split('.')
        pkg, name = parts[0], parts[-1]
        rel = build_static.texture(name, pkg)
        if rel:
            diffuse = build_npcs.resolve(name, pkg, build_static.files())[0]
            w, h = Image.open(diffuse).size if diffuse else (256, 256)
            result = (rel, w, h)
    _tex_cache[material] = result
    return result


def convert(zone):
    p = ue2.Package(f'{CLIENT}/MAPS/{zone}.unr')
    model = read_model(p)
    if model is None:
        return zone, 0, 0
    vectors, points, nodes, surfs, verts = model
    zx, zy = (int(v) for v in zone.split('_'))
    x0, y0 = (zx - 20) * ZONE, (zy - 18) * ZONE
    chunks = {}
    for vert_pool, surf_index, count in nodes:
        if count < 3 or surf_index >= len(surfs):
            continue
        material, flags, base, _normal, tex_u, tex_v = surfs[surf_index]
        if flags & SKIP_FLAGS or material.startswith('L2_Skies'):
            continue
        poly = points[verts[vert_pool:vert_pool + count]].astype(np.float64)
        centre = poly.mean(axis=0)
        ci, cj = int((centre[0] - x0) // CHUNK), int((centre[1] - y0) // CHUNK)
        if not (0 <= ci < 8 and 0 <= cj < 8):
            continue
        tex, w, h = texture_info(material)
        if tex == 'hide':
            continue
        rel = poly - points[base]
        u = rel @ vectors[tex_u] / w
        v = rel @ vectors[tex_v] / h
        chunks.setdefault((ci, cj), []).append((tex, poly, u, v))
    out_dir = os.path.join(ASSETS, 'static', f'bsp_{zone}')
    os.makedirs(out_dir, exist_ok=True)
    lines = []
    for (ci, cj), polys in chunks.items():
        cx, cy = x0 + (ci + 0.5) * CHUNK, y0 + (cj + 0.5) * CHUNK
        write_glb(os.path.join(out_dir, f'c{ci}_{cj}.glb'), polys, cx, cy)
        lines.append(f'bsp_{zone}.c{ci}_{cj}\t{cx:.1f}\t{cy:.1f}\t0.0\t0\t0\t0\t1.0000\t1.0000\t1.0000\n')
    tsv = os.path.join(ASSETS, 'objects', zone + '.tsv')
    old = [l for l in open(tsv, encoding='utf-8')] if os.path.exists(tsv) else []
    old = [l for l in old if not l.startswith('bsp_')]
    with open(tsv, 'w', encoding='utf-8', newline='\n') as f:
        f.writelines(old + lines)
    return zone, sum(len(v) for v in chunks.values()), len(chunks)


def write_glb(path, polys, cx, cy):
    by_tex = {}
    for tex, poly, u, v in polys:
        by_tex.setdefault(tex, []).append((poly, u, v))
    g = actorx.Glb()
    prims, materials = [], []
    for tex, items in by_tex.items():
        pos, uv, nrm, idx = [], [], [], []
        for poly, u, v in items:
            local = poly - np.array([cx, cy, 0.0])
            gp = actorx.conv_pos(local)
            n = np.cross(gp[1] - gp[0], gp[2] - gp[0])
            ln = np.linalg.norm(n)
            n = n / ln if ln > 0 else np.array([0.0, 1.0, 0.0])
            start = len(pos)
            pos.extend(gp)
            uv.extend(zip(u, v))
            nrm.extend([n] * len(gp))
            for k in range(1, len(gp) - 1):           # convex polygon -> fan
                idx += [start, start + k + 1, start + k]
        a_pos = g.accessor(np.array(pos, dtype=np.float32), 5126, 'VEC3', 34962, minmax=True)
        a_nrm = g.accessor(np.array(nrm, dtype=np.float32), 5126, 'VEC3', 34962)
        a_uv = g.accessor(np.array(uv, dtype=np.float32), 5126, 'VEC2', 34962)
        a_idx = g.accessor(np.array(idx, dtype=np.uint32), 5125, 'SCALAR', 34963)
        materials.append({'name': tex, 'doubleSided': True})
        prims.append({'attributes': {'POSITION': a_pos, 'NORMAL': a_nrm, 'TEXCOORD_0': a_uv}, 'indices': a_idx,
                      'material': len(materials) - 1})
    g.g['materials'] = materials
    g.g['meshes'].append({'name': 'bsp', 'primitives': prims})
    g.g['nodes'].append({'name': 'bsp', 'mesh': 0})
    g.g['scenes'][0]['nodes'] = [0]
    g.save(path)


def safe(zone):
    try:
        return convert(zone)
    except Exception as e:
        return zone, -1, f'{e.__class__.__name__}: {e}'


if __name__ == '__main__':
    zones = sys.argv[1:]
    if zones == ['all']:
        zones = sorted(f[:-4] for f in os.listdir(f'{CLIENT}/MAPS') if f.endswith('.unr') and f[:2].isdigit())
    with ProcessPoolExecutor(max(2, (os.cpu_count() or 4) - 2)) as pool:
        for zone, polys, chunks in pool.map(safe, zones):
            print(zone, polys, chunks, flush=True)
