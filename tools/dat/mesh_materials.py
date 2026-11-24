"""Source material names of a static mesh (PSK MATT) and what build_npcs.resolve makes of each.
Usage: python mesh_materials.py Package Mesh"""
import os
import struct
import sys

import build_npcs
import build_static as bs

pkg, mesh = sys.argv[1], sys.argv[2]
f = bs.files()
b = open(os.path.join(bs.SM, pkg, 'StaticMesh', mesh + '.pskx'), 'rb').read()
pos = 0
while pos + 32 <= len(b):
    name = b[pos:pos + 20].split(b'\0')[0].decode('latin-1')
    flags, size, cnt = struct.unpack_from('<iii', b, pos + 20)
    if name == 'MATT0000':
        for i in range(cnt):
            mn = b[pos + 32 + i * size:pos + 32 + i * size + 64].split(b'\0')[0].decode('latin-1')
            d, o, s = build_npcs.resolve(mn, pkg, f)
            print(i, mn, '->', os.path.basename(d or ''), 'opacity', os.path.basename(o or ''), 'spec', s, 'blend', bs.blend_of(mn, pkg))
    pos += 32 + size * cnt
