"""Skill reuse times of the GoD client (Skillgrp: the third float after the 8 leading ints) -> assets/icons/skillreuse.tsv
(skill id, level, seconds). The client counts a skill's cooldown on the shortcut bar with it when the server's
MagicSkillUse carries no reuse delay (our server sends 0) and no SkillCoolTime came."""
import os
import struct

import l2dec
from clients import SYS
from skillgrp import U, A

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

if __name__ == '__main__':
    d = l2dec.decrypt(SYS + '/Skillgrp.dat')
    count = struct.unpack_from('<i', d, 0)[0]
    o, rows = 4, {}
    for _ in range(count):
        ints = struct.unpack_from('<8i', d, o); o += 32
        _hit, _cool, reuse = struct.unpack_from('<3f', d, o); o += 12
        o += 24
        for _ in range(4):
            _, o = U(d, o)
        o += 16
        _, o = A(d, o)
        o += 16
        _, o = A(d, o)
        if reuse > 0:
            rows[(ints[0], ints[1])] = reuse
    with open(os.path.join(ROOT, 'assets', 'icons', 'skillreuse.tsv'), 'w', encoding='utf-8', newline='\n') as f:
        f.writelines(f'{k[0]}\t{k[1]}\t{v:g}\n' for k, v in sorted(rows.items()))
    print('skills with reuse', len(rows))
