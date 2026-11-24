"""Collects static mesh placements from the client maps into assets/objects/XX_YY.tsv.

Line: mesh path (Package.Group.Name), x, y, z, pitch, yaw, roll (65536 = full turn), scale x, y, z.
Usage: python scan_objects.py all | 22_22 ...
"""
import os
import clients
from clients import SYS
import sys
from concurrent.futures import ProcessPoolExecutor

import ue2

CLIENT = clients.CLIENT
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
OUT = os.path.join(ROOT, 'assets', 'objects')


def scan(zone):
    try:
        p = ue2.Package(f'{CLIENT}/MAPS/{zone}.unr')
        lines = []
        classes = {}
        for e in p.exports:
            cls = p.class_name(e)
            if cls in ('StaticMeshInstance', 'Polys', 'Model', 'TerrainSector', 'AmbientSoundObject', 'Brush'):
                continue
            try:
                props, _ = p.props(e)
            except Exception:
                continue
            mesh = props.get('StaticMesh')
            if not mesh or 'Location' not in props:
                continue
            if props.get('bHidden') or props.get('DrawType') not in (None, 8):
                continue
            classes[cls] = classes.get(cls, 0) + 1
            x, y, z = props['Location']
            pitch, yaw, roll = props.get('Rotation', (0, 0, 0))
            s = props.get('DrawScale', 1.0)
            sx, sy, sz = props.get('DrawScale3D', (1.0, 1.0, 1.0))
            lines.append(f'{mesh}\t{x:.1f}\t{y:.1f}\t{z:.1f}\t{pitch}\t{yaw}\t{roll}\t{s * sx:.4f}\t{s * sy:.4f}\t{s * sz:.4f}\n')
        with open(os.path.join(OUT, zone + '.tsv'), 'w', encoding='utf-8', newline='\n') as f:
            f.writelines(lines)
        return zone, len(lines), classes, None
    except Exception as e:
        return zone, 0, {}, str(e)


if __name__ == '__main__':
    os.makedirs(OUT, exist_ok=True)
    zones = sys.argv[1:]
    if zones == ['all']:
        zones = sorted(f[:-4] for f in os.listdir(f'{CLIENT}/MAPS') if f.endswith('.unr') and f[:2].isdigit())
    total = {}
    with ProcessPoolExecutor(max(2, (os.cpu_count() or 4) - 2)) as pool:
        for zone, n, classes, err in pool.map(scan, zones):
            for k, v in classes.items():
                total[k] = total.get(k, 0) + v
            print(zone, n, err or '', flush=True)
    print('classes', total)
