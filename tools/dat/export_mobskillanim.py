"""MobSkillAnimgrp.dat: npc id, skill id, animation (seq_name, e.g. spatk02) -> assets/npc/skillanims.tsv.
The client plays that animation when the NPC uses the skill."""
import os
import clients
from clients import SYS
import struct

import l2dec
import ue2
from export_actions import ascf

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

if __name__ == '__main__':
    d = l2dec.decrypt(SYS + '/MobSkillAnimgrp.dat')
    r = ue2.Reader(d)
    rows = []
    for _ in range(r.i32()):
        npc, skill = r.i32(), r.i32()
        n = r.i32()
        seq = d[r.p:r.p + n].decode('utf-16-le'); r.p += n
        ascf(r); ascf(r); ascf(r)
        rows.append((npc, skill, seq))
    with open(os.path.join(ROOT, 'assets', 'npc', 'skillanims.tsv'), 'w', encoding='utf-8', newline=chr(10)) as f:
        f.writelines(f'{a}{chr(9)}{b}{chr(9)}{c}{chr(10)}' for a, b, c in rows)
    print(len(rows), rows[:3])
