"""Class names and quest names of the client (ClassInfo-ru.dat, QuestName-ru.dat) to assets/icons/classnames.tsv and
questnames.tsv (id, name)."""
import os
import clients
from clients import SYS
LANG = os.environ.get('L2_LANG', 'ru')   # 'e': the English tables -> <name>.en.tsv
SUF = '' if LANG == 'ru' else '.en'
import struct

import l2dec
import ue2
from export_actions import ascf

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SYS = SYS
OUT = os.path.join(ROOT, 'assets', 'icons')

if __name__ == '__main__':
    classes = []
    if clients.IS_GOD:
        # GoD ClassInfo has no names (id, 6 ints, description): the names are system strings in three runs
        # (classes 0..57 at 247+id, 88..118 at 1071+id, 123..136 at 1438+id), from export_strings.py's sysstrings
        sysstr = {}
        for line in open(os.path.join(OUT, 'sysstrings' + SUF + '.tsv'), encoding='utf-8'):
            k, _, v = line.rstrip('
').partition('	')
            if k.isdigit():
                sysstr[int(k)] = v
        for lo, hi, base in ((0, 57, 247), (88, 118, 1071), (123, 136, 1438)):
            classes += [(cid, sysstr[base + cid]) for cid in range(lo, hi + 1) if sysstr.get(base + cid)]
    else:
        r = ue2.Reader(l2dec.decrypt(f'{SYS}/ClassInfo-{LANG}.dat'))
        for _ in range(r.i32()):
            cid = r.i32()
            classes.append((cid, ascf(r)))
    with open(os.path.join(OUT, 'classnames' + SUF + '.tsv'), 'w', encoding='utf-8', newline='\n') as f:
        f.writelines(f'{i}\t{n}\n' for i, n in classes)
    d = l2dec.decrypt(f'{SYS}/QuestName-{LANG}.dat')
    quests = {}
    p = 4
    while p < len(d) - 16:
        tag, qid, prog = struct.unpack_from('<3I', d, p)
        if tag == 1 and 0 < qid < 20000 and prog < 100:
            try:
                r = ue2.Reader(d, p + 12)
                name = ascf(r)
                if 2 < len(name) < 80 and all(c.isprintable() for c in name):
                    quests.setdefault(qid, name)
                    p = r.p
                    continue
            except Exception:
                pass
        p += 1
    with open(os.path.join(OUT, 'questnames' + SUF + '.tsv'), 'w', encoding='utf-8', newline='\n') as f:
        f.writelines(f'{i}\t{n}\n' for i, n in sorted(quests.items()))
    print(len(classes), 'classes,', len(quests), 'quests')
