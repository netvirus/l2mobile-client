"""Deletes the static meshes whose materials are 'none' (no picture found) so that build_static.py builds them again
(after the texture resolution got better). BSP chunks are rebuilt by bsp.py instead; prints their zones."""
import glob
import json
import os
import struct

A = 'D:/L2-MOBILE-CLIENT/assets'
zones = set()
n = 0
for f in glob.glob(A + '/static/*/*.glb'):
    b = open(f, 'rb').read()
    j = json.loads(b[20:20 + struct.unpack_from('<I', b, 12)[0]])
    if any(m.get('name') in ('none', '') for m in j.get('materials', [])):
        d = os.path.basename(os.path.dirname(f))
        if d.startswith('bsp_'):
            zones.add(d[4:])
        else:
            os.remove(f)
            n += 1
print('deleted', n, 'bsp zones', ' '.join(sorted(z for z in zones if z[0].isdigit())))
