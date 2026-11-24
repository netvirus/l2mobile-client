"""QuestName-<lang>.dat: every quest step with its texts and the map pin -> assets/icons/quests[.en].tsv.

Columns: id, step, name, step name, description, pin x, pin y, pin z, level min, level max, quest type, start NPC id,
NPC x, NPC y, NPC z, short description, items to get (id:count,...), restrictions (text), rewards (id:count,...; 15623 = experience, 15624 = skill points, 57 = adena). Layout: DAT_defs CT2_6/questname-e.ddf
(ASCF strings, CNTR = compact index counts).

Usage: python export_quests.py            (Russian)
       L2_LANG=e python export_quests.py   (English -> quests.en.tsv)
"""
import os
import clients
from clients import SYS
import struct

import l2dec
import ue2
from export_actions import ascf

LANG = os.environ.get('L2_LANG', 'ru')
SUF = '' if LANG == 'ru' else '.en'
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))


def cntr(r):
    """Compact index (as the ASCF length)."""
    b0 = r.d[r.p]; r.p += 1
    v = b0 & 0x3F
    sh = 6
    if b0 & 0x40:
        while True:
            b = r.d[r.p]; r.p += 1
            v |= (b & 0x7F) << sh
            sh += 7
            if not b & 0x80:
                break
    return -v if b0 & 0x80 else v


def f32(r):
    v = struct.unpack_from('<f', r.d, r.p)[0]
    r.p += 4
    return v


def clean(s):
    return s.replace('\t', ' ').replace('\r', '').replace('\n', '\\n')


def main():
    r = ue2.Reader(l2dec.decrypt(f'{SYS}/QuestName-{LANG}.dat'))
    n = r.i32()
    rows = []
    for _ in range(n):
        r.i32()                      # tag
        qid, step = r.i32(), r.i32()
        name, sname, desc = ascf(r), ascf(r), ascf(r)
        items = [r.i32() for _ in range(cntr(r))]
        nums = [r.i32() for _ in range(cntr(r))]
        x, y, z = f32(r), f32(r), f32(r)
        lmin, lmax, qtype = r.i32(), r.i32(), r.i32()
        ascf(r)                      # entity name
        r.i32(); r.i32(); r.i32()    # get item in quest, stack, unknown
        npc = r.i32()
        nx, ny, nz = f32(r), f32(r), f32(r)
        restr = ascf(r)              # restrictions as text ("Elf, Human ", "No Requirements")
        short = ascf(r)
        for _ in range(cntr(r)):     # classes
            r.i32()
        for _ in range(cntr(r)):     # start items
            r.i32()
        r.i32(); r.i32(); r.i32(); r.i32(); r.i32()   # clan/pet, required quest, unknown, area, unknown
        lists = [[r.i32() for _ in range(cntr(r))] for _ in range(3)]   # rewards: item ids (15623 exp, 15624 sp, 57 adena), counts, ?
        reward = ','.join(f'{i}:{c}' for i, c in zip(lists[0], lists[1]))
        got = ','.join(f'{i}:{c}' for i, c in zip(items, nums))
        rows.append('\t'.join([str(qid), str(step), clean(name), clean(sname), clean(desc), f'{x:.0f}', f'{y:.0f}', f'{z:.0f}',
                               str(lmin), str(lmax), str(qtype), str(npc), f'{nx:.0f}', f'{ny:.0f}', f'{nz:.0f}', clean(short), got, clean(restr.strip()), reward]))
    out = os.path.join(ROOT, 'assets', 'icons', 'quests' + SUF + '.tsv')
    with open(out, 'w', encoding='utf-8', newline=chr(10)) as f:
        f.writelines(line + chr(10) for line in rows)
    print(len(rows), 'quest steps ->', out)


if __name__ == '__main__':
    main()
