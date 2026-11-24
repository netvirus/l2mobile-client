"""Lists the texture packages the BSP of all maps uses (for export_bsp_tex.sh)."""
import os
from concurrent.futures import ProcessPoolExecutor
import bsp, ue2

def pk(zone):
    try:
        m = bsp.read_model(ue2.Package(f'{bsp.CLIENT}/MAPS/{zone}.unr'))
        return {s[0].split('.')[0] for s in m[3] if s[0]} if m else set()
    except Exception as e:
        print(zone, 'FAILED', e)
        return set()

if __name__ == '__main__':
    zones = sorted(f[:-4] for f in os.listdir(f'{bsp.CLIENT}/MAPS') if f.endswith('.unr') and f[:2].isdigit())
    allp = set()
    with ProcessPoolExecutor(10) as pool:
        for s in pool.map(pk, zones):
            allp |= s
    print('\n'.join(sorted(allp)))
