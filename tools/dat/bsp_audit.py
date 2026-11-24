"""Audit of the level BSP export: which surfaces lose their picture (material not resolved to a texture) or are skipped
by flags, per zone. Usage: python bsp_audit.py all | 22_19 ...   -> lines "zone polys none skipped" and the material names."""
import os
import sys
from collections import Counter
from concurrent.futures import ProcessPoolExecutor

import bsp
import ue2


def audit(zone):
    try:
        p = ue2.Package(f'{bsp.CLIENT}/MAPS/{zone}.unr')
        model = bsp.read_model(p)
        if model is None:
            return zone, 0, 0, 0, {}
        vectors, points, nodes, surfs, verts = model
        none = Counter()
        total = skipped = 0
        for vert_pool, surf_index, count in nodes:
            if count < 3 or surf_index >= len(surfs):
                continue
            material, flags, *_ = surfs[surf_index]
            total += 1
            if flags & bsp.SKIP_FLAGS or material.startswith('L2_Skies'):
                skipped += 1
                continue
            tex, w, h = bsp.texture_info(material)
            if tex in ('none', 'hide'):
                none[(material or '<no material>', tex)] += 1
        return zone, total, sum(none.values()), skipped, dict(none)
    except Exception as e:
        return zone, -1, 0, 0, {'error': str(e)}


if __name__ == '__main__':
    zones = sys.argv[1:]
    if zones == ['all']:
        zones = sorted(f[:-4] for f in os.listdir(f'{bsp.CLIENT}/MAPS') if f.endswith('.unr') and f[:2].isdigit())
    with ProcessPoolExecutor(max(2, (os.cpu_count() or 4) - 2)) as pool:
        for zone, total, none, skipped, detail in pool.map(audit, zones):
            print(zone, total, none, skipped, flush=True)
            for k, n in sorted(detail.items(), key=lambda kv: -kv[1] if isinstance(kv[1], int) else 0)[:8]:
                print('   ', k, n, flush=True)
