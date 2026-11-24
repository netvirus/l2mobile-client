"""NPC and item names of the client tables NpcName-<lang>.dat / ItemName-<lang>.dat (id, name) to
assets/icons/npcnames<suffix>.tsv and itemnames<suffix>.tsv: the names of the chosen client language."""
import os
import clients
from clients import SYS
import struct

import l2dec
import ue2
from export_actions import ascf

LANG = os.environ.get('L2_LANG', 'e')
SUF = '' if LANG == 'ru' else '.en'
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SYS = SYS
OUT = os.path.join(ROOT, 'assets', 'icons')


def npcs():
    r = ue2.Reader(l2dec.decrypt(f'{SYS}/NpcName-{LANG}.dat'))
    rows = []
    for _ in range(r.i32()):
        i = r.i32()
        name = ascf(r)
        title = ascf(r)
        rgb = tuple(r.d[r.p:r.p + 4])
        r.p += 4           # rgb + reserved
        rows.append((i, name, title, rgb))
    return rows


def items():
    """ItemName records: id, name and additional name (int byte length + UTF-16), then a tail of varying length
    (description, set bonuses...): the next record is found by its shape (id, two valid UTF-16 strings)."""
    d = l2dec.decrypt(f'{SYS}/ItemName-{LANG}.dat')
    n = struct.unpack_from('<i', d, 0)[0]

    def ustr(o):
        if o + 4 > len(d):
            return None, o
        k = struct.unpack_from('<i', d, o)[0]
        if k < 0 or k > 400 or k % 2 or o + 4 + k > len(d):
            return None, o
        t = d[o + 4:o + 4 + k].decode('utf-16-le', 'replace')
        if any(ord(c) < 32 for c in t):
            return None, o
        return t, o + 4 + k

    def record(o, last):
        if o + 8 > len(d):
            return None
        i = struct.unpack_from('<i', d, o)[0]
        if not (last < i < last + 20000):
            return None
        name, p = ustr(o + 4)
        if not name:
            return None
        add, p = ustr(p)
        if add is None:
            return None
        return i, name, add, p

    rows, o, last = [], 4, -1
    while len(rows) < n and o < len(d):
        r = record(o, last)
        if r is None:
            o += 1
            continue
        i, name, add, o = r
        last = i
        rows.append((i, name + (f' {add}' if add else '')))
    return rows


if __name__ == '__main__':
    full = npcs()
    rows = [(i, n) for i, n, t, c in full]
    with open(os.path.join(OUT, 'npcnames' + SUF + '.tsv'), 'w', encoding='utf-8', newline='\n') as f:
        f.writelines(f"{i}\t{n.replace(chr(9), ' ')}\n" for i, n in rows)
    # the title over the name (e.g. "Gatekeeper"), as the client shows it: id, title, r, g, b
    with open(os.path.join(OUT, 'npctitles' + SUF + '.tsv'), 'w', encoding='utf-8', newline='\n') as f:
        f.writelines(f"{i}\t{t.replace(chr(9), ' ')}\t{c[0]}\t{c[1]}\t{c[2]}\n" for i, n, t, c in full if t)
    print('npcs', len(rows), rows[:3], 'titles', sum(1 for r in full if r[2]))
    rows = items()
    NL, TAB = chr(10), chr(9)
    with open(os.path.join(OUT, 'itemnames' + SUF + '.tsv'), 'w', encoding='utf-8', newline=NL) as f:
        f.writelines(f"{i}{TAB}{n.replace(TAB, ' ')}{NL}" for i, n in rows)
    print('items', len(rows), rows[:3], rows[-2:])
