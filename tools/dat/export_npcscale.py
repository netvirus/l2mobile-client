"""NPC draw scale: the client draws an NPC with its class's DrawScale (LineageMonster.giant_wild_hog = 0.5 on a mesh
shared with full-size creatures), a default property of the class in LineageMonster*.u / LineageNpc*.u / ... .
Reads spec/npcmesh.tsv (npc id, class) and every class's tagged DrawScale (float, the property tag 0x24) from the
class export, following the super classes of the package; writes assets/npc/scale.tsv (npc id, scale) for scales != 1.
"""
import glob
import os
import struct

import ue2
from clients import CLIENT

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))


def cidx(v):
    out = bytearray()
    neg, v = v < 0, abs(v)
    b = v & 0x3F
    if neg:
        b |= 0x80
    v >>= 6
    if v:
        b |= 0x40
    out.append(b)
    while v:
        b = v & 0x7F
        v >>= 7
        if v:
            b |= 0x80
        out.append(b)
    return bytes(out)


def class_scales():
    """Class name (Package.Class, lower case) -> DrawScale."""
    scales = {}
    for path in glob.glob(CLIENT + '/system/Lineage*.u'):
        try:
            p = ue2.Package(path)
        except Exception:
            continue
        if 'DrawScale' not in p.names:
            continue
        tag = cidx(p.names.index('DrawScale')) + b'\x24'
        own = {}
        supers = {}
        for e in p.exports:
            if p.class_name(e) != 'Class' or e.size <= 0:
                continue
            blob = p.d[e.offset:e.offset + e.size]
            i = blob.rfind(tag)   # the default properties come last
            if i >= 0:
                own[e.name] = struct.unpack_from('<f', blob, i + len(tag))[0]
            supers[e.name] = p.obj_name(e.super)
        for name in supers:
            s, n, seen = None, name, set()
            while n and n not in seen and s is None:
                seen.add(n)
                s = own.get(n)
                n = supers.get(n)
            if s is not None:
                scales[f'{p.name}.{name}'.lower()] = s
    return scales


if __name__ == '__main__':
    scales = class_scales()
    rows = []
    for line in open(os.path.join(ROOT, 'spec', 'npcmesh.tsv'), encoding='utf-8'):
        f = line.rstrip('\n').split('\t')
        if len(f) < 2:
            continue
        s = scales.get(f[1].lower())
        if s is not None and abs(s - 1) > 0.001 and 0.01 < s < 50:
            rows.append((f[0], s))
    with open(os.path.join(ROOT, 'assets', 'npc', 'scale.tsv'), 'w', encoding='utf-8', newline='\n') as out:
        for npc, s in rows:
            out.write(f'{npc}\t{s:.4f}\n')
    print('classes with DrawScale', len(scales), 'npc scaled', len(rows))
