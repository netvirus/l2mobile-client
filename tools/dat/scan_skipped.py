"""Which StaticMesh actors scan_objects.py drops (bHidden / DrawType) in a zone near a point. Usage: python scan_skipped.py 22_19 x y radius"""
import sys
from collections import Counter

import clients
import ue2

zone = sys.argv[1]
cx, cy, rad = (float(v) for v in sys.argv[2:5])
p = ue2.Package(f'{clients.CLIENT}/MAPS/{zone}.unr')
why = Counter()
rows = []
for e in p.exports:
    cls = p.class_name(e)
    if cls in ('StaticMeshInstance', 'Polys', 'Model', 'TerrainSector', 'AmbientSoundObject', 'Brush'):
        continue
    try:
        props, _ = p.props(e)
    except Exception:
        continue
    mesh = props.get('StaticMesh')
    if not mesh:
        continue
    loc = props.get('Location')
    reason = None
    if loc is None:
        reason = 'no Location'
    elif props.get('bHidden'):
        reason = 'bHidden'
    elif props.get('DrawType') not in (None, 8):
        reason = f'DrawType {props.get("DrawType")}'
    if reason:
        why[(cls, reason)] += 1
        if loc and (loc[0] - cx) ** 2 + (loc[1] - cy) ** 2 <= rad * rad:
            rows.append((reason, cls, mesh, tuple(round(v) for v in loc)))
print(why)
for r in rows[:80]:
    print(r)
