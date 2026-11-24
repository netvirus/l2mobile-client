"""Exports NPC id -> mesh and textures from the client's Npcgrp.dat to spec/npcmesh.tsv.

Only the leading fields of each record are read (id, class, mesh, tex1[], tex2[]; see L2FileEdit CT2_6/npcgrp.ddf);
records are found by their shape, since the tail of the HF record layout differs from the published definitions.
"""
import os
import clients
from clients import SYS
import re
import struct

import l2dec

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SRC = SYS + '/Npcgrp.dat'
NAME_RE = re.compile(r'^[A-Za-z0-9_.\-]+$')


def ustr(d, p):
    n = struct.unpack_from('<I', d, p)[0]
    if n > 400 or n % 2:
        return None, p
    s = d[p + 4:p + 4 + n].decode('utf-16le', 'replace')
    return s, p + 4 + n


def strings(d, p, limit=16):
    n = struct.unpack_from('<I', d, p)[0]
    if n > limit:
        return None, p
    p += 4
    out = []
    for _ in range(n):
        s, p = ustr(d, p)
        if s is None or (s and not NAME_RE.match(s)):
            return None, p
        out.append(s)
    return out, p


def records(d):
    count = struct.unpack_from('<I', d, 0)[0]
    p, last = 4, -1
    found = []
    seen = set()
    while p < len(d) - 16 and len(found) < count:
        npc_id = struct.unpack_from('<I', d, p)[0]
        ok = False
        if 0 < npc_id < 100000 and npc_id not in seen:
            cls, q = ustr(d, p + 4)
            # records are not sorted by id; a record starts with the id and its class (LineageMonster.x, LineageNPC.x)
            if cls and NAME_RE.match(cls) and cls.startswith('Lineage') and 'Tex' not in cls.split('.')[0] and '.' in cls:
                mesh, q = ustr(d, q)
                if mesh is not None and (mesh == '' or NAME_RE.match(mesh)):
                    tex1, q = strings(d, q)
                    tex2, q2 = strings(d, q) if tex1 is not None else (None, q)
                    if tex2 is not None:
                        found.append((npc_id, cls, mesh, tex1, tex2))
                        seen.add(npc_id)
                        last, p, ok = npc_id, q2, True
        if not ok:
            p += 1
    return count, found


if __name__ == '__main__':
    data = l2dec.decrypt(SRC)
    count, recs = records(data)
    out = os.path.join(ROOT, 'spec', 'npcmesh.tsv')
    with open(out, 'w', encoding='utf-8', newline='\n') as f:
        for npc_id, cls, mesh, tex1, tex2 in recs:
            f.write(f'{npc_id}\t{cls}\t{mesh}\t{",".join(tex1)}\t{",".join(tex2)}\n')
    print(f'{len(recs)} of {count} records -> {out}')
