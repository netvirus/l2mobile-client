"""Which static meshes (and materials) a straight line crosses in the world: finds the wall that blocks a passage.
Usage: python ray_meshes.py zone x0 y0 z0 x1 y1 z1   (world units; zone = the objects/<zone>.tsv, neighbours are read too)"""
import json
import math
import os
import struct
import sys

import numpy as np

A = 'D:/L2-MOBILE-CLIENT/assets'
zone = sys.argv[1]
p0 = np.array([float(sys.argv[2]), float(sys.argv[3]), float(sys.argv[4])])
p1 = np.array([float(sys.argv[5]), float(sys.argv[6]), float(sys.argv[7])])
S = 1 / 16


def to_godot(x, y, z):
    return np.array([x * S, z * S, y * S])


def basis(pitch, yaw, roll, sx, sy, sz):
    p, w, r = pitch * math.tau / 65536, yaw * math.tau / 65536, roll * math.tau / 65536
    sp, cp, sw, cw, sr, cr = math.sin(p), math.cos(p), math.sin(w), math.cos(w), math.sin(r), math.cos(r)
    ax = np.array([cp * cw, cp * sw, sp])
    ay = np.array([sr * sp * cw - cr * sw, sr * sp * sw + cr * cw, -sr * cp])
    az = np.array([-(cr * sp * cw + sr * sw), cw * sr - cr * sp * sw, cr * cp])
    m = lambda v: np.array([v[0], v[2], v[1]])
    return np.stack([m(ax * sx), m(az * sz), m(ay * sy)], axis=1)   # columns = local axes


def load(path):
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
    return j, acc


o = to_godot(*p0)
d = to_godot(*p1) - o
zx, zy = (int(v) for v in zone.split('_'))
hits = []
for dz in (-1, 0, 1):
    for dy in (-1, 0, 1):
        f = f'{A}/objects/{zx + dz}_{zy + dy}.tsv'
        if not os.path.exists(f):
            continue
        for line in open(f, encoding='utf-8'):
            t = line.rstrip('\n').split('\t')
            name = t[0]
            x, y, z = float(t[1]), float(t[2]), float(t[3])
            if min(np.linalg.norm(np.array([x, y]) - p0[:2]), np.linalg.norm(np.array([x, y]) - p1[:2])) > 3500:
                continue
            dot, last = name.find('.'), name.rfind('.')
            glb = f'{A}/static/{name[:dot]}/{name[last + 1:]}.glb'
            if not os.path.exists(glb):
                continue
            j, acc = load(glb)
            B = basis(int(t[4]), int(t[5]), int(t[6]), float(t[7]), float(t[8]), float(t[9]))
            origin = to_godot(x, y, z)
            for k, prim in enumerate(j['meshes'][0]['primitives']):
                pos = acc(prim['attributes']['POSITION'])
                idx = acc(prim['indices']).reshape(-1, 3)
                tri = (pos[idx] @ B.T) + origin                    # world triangles (n, 3, 3)
                e1, e2 = tri[:, 1] - tri[:, 0], tri[:, 2] - tri[:, 0]
                pv = np.cross(d, e2)
                det = (e1 * pv).sum(axis=1)
                ok = np.abs(det) > 1e-9
                inv = np.where(ok, 1 / np.where(ok, det, 1), 0)
                tv = o - tri[:, 0]
                u = (tv * pv).sum(axis=1) * inv
                qv = np.cross(tv, e1)
                v = (d * qv).sum(axis=1) * inv
                tt = (e2 * qv).sum(axis=1) * inv
                m = ok & (u >= 0) & (v >= 0) & (u + v <= 1) & (tt >= 0) & (tt <= 1)
                for i in np.nonzero(m)[0]:
                    hits.append((float(tt[i]), name, j['materials'][prim['material']]['name'], k))
hits.sort()
for tt, name, mat, k in hits[:40]:
    print(f'{tt * np.linalg.norm(d) / S:8.0f} uu  {name:50s} {mat}')
