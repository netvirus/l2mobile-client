"""Character creation data of the GoD client (system/Charcreategrp.dat) and the preview outfits' models.

Charcreategrp: 20 records of 36 bytes: x y z (floats, the preview stage in Lobby02.unr) and six item ids: upper,
lower, gloves, boots, weapon, off-hand (a shield or a sigil). Per race four rows: fighter male, fighter female,
mystic male, mystic female (dwarf: fighter only, kamael: male and female soldier).

-> assets/lobby/create.tsv: race, job, sex, class, x, y, z, upper, lower, gloves, boots, weapon, off-hand
-> assets/pc/weapons_extra.tsv: id, glb, hand, stance for the weapons of the previews the server does not have
   (LineageWeapons2: the R-grade weapons), glbs in assets/pc/weapons.
Needs the raw export of LineageWeapons2 / LineageWeaponsTex2 (god_raw).
"""
import hashlib
import os
import re
import struct
import sys

import build_equipment as be
import build_npcs
import l2dec
from clients import SYS

ROOT = build_npcs.ROOT
LOBBY = os.path.join(ROOT, 'assets', 'lobby')
PC = os.path.join(ROOT, 'assets', 'pc')

# race -> (job, sex) -> class id
CLASSES = {(0, 0): 0, (0, 1): 10, (1, 0): 18, (1, 1): 25, (2, 0): 31, (2, 1): 38, (3, 0): 44, (3, 1): 49, (4, 0): 53}
# (race, job, sex) of the 20 rows
ROWS = [(0, 0, 0), (0, 0, 1), (0, 1, 0), (0, 1, 1),
        (1, 0, 0), (1, 0, 1), (1, 1, 0), (1, 1, 1),
        (2, 0, 0), (2, 0, 1), (2, 1, 0), (2, 1, 1),
        (3, 0, 0), (3, 0, 1), (3, 1, 0), (3, 1, 1),
        (4, 0, 0), (4, 0, 1),
        (5, 0, 0), (5, 0, 1)]

# stance and hand of each preview weapon (checked on the PC: tools/umodel-test/create_*.png)
STANCE = {}
_st = os.path.join(ROOT, 'spec', 'create_weapons.tsv')
if os.path.exists(_st):
    for line in open(_st, encoding='utf-8'):
        p = line.rstrip('\n').split('\t')
        if len(p) >= 3 and p[0].isdigit():
            STANCE[int(p[0])] = (p[1], p[2])


def rows():
    d = l2dec.decrypt(f'{SYS}/Charcreategrp.dat')
    out = []
    for i, (race, job, sex) in enumerate(ROWS):
        x, y, z = struct.unpack_from('<3f', d, i * 36)
        items = struct.unpack_from('<6i', d, i * 36 + 12)
        if race == 5:
            cls = 123 if sex == 0 else 124
        else:
            cls = CLASSES[(race, 0 if job == 0 else 1) if False else (race, job)] if (race, job) in CLASSES else CLASSES[(race, 0)]
        out.append((race, job, sex, cls, x, y, z) + items)
    return out


def find_record(grp, item):
    d = l2dec.decrypt(f'{SYS}/{grp}.dat')
    starts = be.record_starts(d)
    for k, (a, i) in enumerate(starts):
        if i == item:
            b = starts[k + 1][0] if k + 1 < len(starts) else len(d)
            return be.record_strings(d, a, b)
    return None


def main():
    os.makedirs(LOBBY, exist_ok=True)
    table = rows()
    with open(os.path.join(LOBBY, 'create.tsv'), 'w', encoding='utf-8', newline='\n') as f:
        for r in table:
            f.write('\t'.join(str(int(v)) if not isinstance(v, float) else f'{v:.1f}' for v in r) + '\n')
    files = build_npcs.index_files()
    wanted = sorted({r[11] for r in table} | {r[12] for r in table} - {0})
    wanted = [w for w in wanted if w > 0]
    lines, jobs = [], []
    tex_names = sorted(set(files['png']) | set(files['mat']))
    for item in wanted:
        strs = find_record('Weapongrp', item) or find_record('Armorgrp', item)
        if not strs:
            print('no record', item)
            continue
        meshes = [s for s in strs if s.lower().startswith('lineageweapons')]
        if not meshes:
            print('no mesh', item, strs[:4])
            continue
        mesh = next((m for m in meshes if m.lower().endswith('_wp')), meshes[0])
        i = strs.index(mesh)
        texs = []
        for t in strs[i + 1:]:
            low = t.lower()
            if '.' not in t or low.startswith('icon.') or '.icon.' in low or 'sound' in low.split('.')[0]:
                break
            if low.startswith('lineageweapons') and 'tex' not in low.split('.')[0]:
                continue
            texs.append(t)
        psk = build_npcs.pick(files['psk'].get(mesh.split('.', 1)[1].lower()), mesh.split('.')[0])
        if not psk:
            print('no psk', item, mesh)
            continue
        key = mesh.split('.')[-1].lower() + '_' + hashlib.md5('|'.join(texs).encode()).hexdigest()[:6]
        out = os.path.join(PC, 'weapons', key + '.glb')
        jobs.append(('weapon', out, psk, texs[:2] if len(texs) > 1 and mesh.lower().count('r97_fiera') else texs, None))
        stance, hand = STANCE.get(item, ('1HS', 'r'))
        lines.append(f'{item}\t{key}.glb\t{hand}\t{stance}\n')
        print(item, mesh, texs, stance, hand)
    for j in jobs:
        out, err = be.job(j)
        if err:
            print('fail', err)
    with open(os.path.join(PC, 'weapons_extra.tsv'), 'w', encoding='utf-8', newline='\n') as f:
        f.writelines(lines)
    print(len(table), 'rows,', len(lines), 'weapons')


if __name__ == '__main__':
    sys.exit(main())
