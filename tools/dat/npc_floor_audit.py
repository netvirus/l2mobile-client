"""Which NPC spawns of the server stand on a cell with a floor correction (assets/floors from floor_scan.py): these are the NPCs the
client used to sink into the floor or to hold in the air (Rune temple library, stairs, platforms...). Prints a count per zone and
the list of the corrected spawns (name, position, drawn floor vs the server's height).
Usage: python npc_floor_audit.py [zone ...] [--list]"""
import os
import re
import struct
import sys
from collections import defaultdict

import numpy as np

import floor_scan as fs

NPCPOS = 'C:/Games/L2OFF_HF_GOD_PTS_SERVER/!H5.NCSoft+Extender.December.2021/L2PTSH5/Script/npcpos.txt'
CLIMB = 48


def load_table(zone):
    path = f'{fs.OUT}/{zone}.bin'
    if not os.path.exists(path):
        return None
    b = open(path, 'rb').read()
    n = struct.unpack_from('<i', b, 0)[0]
    return np.frombuffer(b, '<i4', n, 4), np.frombuffer(b, '<i2', n, 4 + 4 * n)


def main():
    wanted = [a for a in sys.argv[1:] if not a.startswith('--')]
    show = '--list' in sys.argv
    spawns = []
    for ln in open(NPCPOS, encoding='utf-16').read().splitlines():
        m = re.match(r'npc(?:_ex)?_begin\s+\[([^\]]+)\]\s+pos=\{(-?\d+);(-?\d+);(-?\d+);', ln)
        if m:
            spawns.append((m[1], int(m[2]), int(m[3]), int(m[4])))
    print(len(spawns), 'fixed spawns')
    by_zone = defaultdict(list)
    for s in spawns:
        zx, zy = (s[1] + 0x50000 >> 4 >> 11) + 10, (s[2] + 0x40000 >> 4 >> 11) + 10
        by_zone[f'{zx}_{zy}'].append(s)
    total = 0
    for zone, items in sorted(by_zone.items()):
        if wanted and zone not in wanted:
            continue
        table = load_table(zone)
        geo = fs.read_geo(zone) if table is not None else None
        if table is None:
            continue
        keys, heights = table
        gx, gy, layer, hg = geo
        # layers of every cell: the one a character at the spawn's z uses (the highest with height <= z + 48, else the lowest)
        order = np.lexsort((layer, (gy.astype(np.int64) << 11) + gx))
        cells = (gy.astype(np.int64) << 11) + gx
        hit = []
        for name, x, y, z in items:
            cx, cy = (x + 0x50000 >> 4) & 2047, (y + 0x40000 >> 4) & 2047
            sel = np.nonzero(cells == (cy << 11) + cx)[0]
            if len(sel) == 0:
                continue
            sel = sel[np.argsort(layer[sel])]
            pick = next((i for i in sel if hg[i] <= z + CLIMB), sel[-1])
            key = (int(layer[pick]) << 22) | (cy << 11) | cx
            i = np.searchsorted(keys, key)
            if i < len(keys) and keys[i] == key:
                hit.append((name, x, y, z, int(hg[pick]), int(heights[i])))
        if hit:
            total += len(hit)
            print(f'{zone}: {len(hit)} of {len(items)} spawns on corrected floors')
            if show:
                for name, x, y, z, g, d in hit:
                    print(f'    {name:36s} {x:7d} {y:8d} spawn z {z:6d}  geodata {g:6d}  drawn floor {d:6d}')
    print('total corrected spawns', total)


if __name__ == '__main__':
    main()
