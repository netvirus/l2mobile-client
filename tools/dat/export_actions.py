"""Action id -> (name, icon) from the client's ActionName-ru.dat into assets/icons/actions.tsv (layout: L2FileEdit
CT2_6 actionname-e.ddf; ASCF = compact length, negative = UTF-16)."""
import os
import clients
from clients import SYS
LANG = os.environ.get('L2_LANG', 'ru')   # 'e': the English tables -> <name>.en.tsv
SUF = '' if LANG == 'ru' else '.en'
import struct

import l2dec
import ue2

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))


def ascf(r):
    n = r.idx()
    if n < 0:
        s = r.take(-n * 2).decode('utf-16le')
    else:
        s = r.take(n).decode('latin-1')
    return s.rstrip('\0')


if __name__ == '__main__':
    d = l2dec.decrypt(SYS + '/ActionName-' + LANG + '.dat')
    r = ue2.Reader(d)
    count = r.i32()
    rows = []
    for _ in range(count):
        _tag, action, _type, _cat = r.i32(), r.i32(), r.i32(), r.i32()
        for _ in range(r.idx()):
            r.i32()
        name, icon, _desc = ascf(r), ascf(r), ascf(r)
        n = r.i32()
        r.take(n)
        rows.append((action, name, icon, _type, _cat))
    with open(os.path.join(ROOT, 'assets', 'icons', 'actions' + SUF + '.tsv'), 'w', encoding='utf-8', newline='\n') as f:
        for action, name, icon, typ, cat in rows:
            f.write(f'{action}\t{name}\t{icon}\t{cat}\n')
    print(len(rows), rows[:8])
