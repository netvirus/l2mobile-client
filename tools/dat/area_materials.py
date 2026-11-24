"""Materials of the static meshes placed around a point, with the share of transparent pixels of their png (alpha-scissored
materials lose those pixels, the wall vanishes when a specular-mask alpha is read as holes).
Usage: python area_materials.py x y radius"""
import json
import os
import struct
import sys

from PIL import Image

A = 'D:/L2-MOBILE-CLIENT/assets'
cx, cy, rad = float(sys.argv[1]), float(sys.argv[2]), float(sys.argv[3])
opaque = set(l.strip() for l in open(A + '/stex/opaque.txt'))
zx = int(cx // 32768) + 20
zy = int(cy // 32768) + 18
meshes = {}
for dx in (-1, 0, 1):
    for dy in (-1, 0, 1):
        f = f'{A}/objects/{zx + dx}_{zy + dy}.tsv'
        if not os.path.exists(f):
            continue
        for line in open(f, encoding='utf-8'):
            p = line.rstrip('\n').split('\t')
            x, y = float(p[1]), float(p[2])
            if (x - cx) ** 2 + (y - cy) ** 2 <= rad * rad:
                meshes.setdefault(p[0], []).append((round(x), round(y), round(float(p[3]))))
cache = {}


def alpha(tex):
    if tex in cache:
        return cache[tex]
    path = f'{A}/{tex}'
    r = None
    if os.path.exists(path) and tex.endswith('.png'):
        im = Image.open(path).convert('RGBA')
        a = im.getchannel('A')
        h = a.histogram()
        r = sum(h[:128]) / max(1, sum(h))
    cache[tex] = r
    return r


for name, places in sorted(meshes.items()):
    dot, last = name.find('.'), name.rfind('.')
    f = f'{A}/static/{name[:dot]}/{name[last + 1:]}.glb'
    if not os.path.exists(f):
        print('NOFILE', name, len(places), places[0])
        continue
    b = open(f, 'rb').read()
    j = json.loads(b[20:20 + struct.unpack_from('<I', b, 12)[0]])
    for m in j.get('materials', []):
        n = m.get('name', '')
        tex = n.split(';')[0]
        al = alpha(tex)
        flag = ''
        if n in ('none', ''):
            flag = 'NONE'
        elif al is not None and al > 0.2 and os.path.basename(tex) not in opaque and 'alpha' not in n:
            flag = f'HOLES {al:.2f}'
        print(f'{name:50s} x{len(places):<3d} {places[0]} {n} {flag}')
