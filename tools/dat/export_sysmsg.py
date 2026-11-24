"""SystemMsg-ru.dat (GoD) -> assets/icons/sysmsg.tsv: message id, text (with $s1.. placeholders), colour (hex RGBA).
Records: i32 id, i32 1, the text (ascf), i32 group, 4 bytes colour, then sounds / screen-message fields of varying
length, ending in the type string (none, popup, server, damage...). The next record is found after that type."""
import os
import re
import struct

import l2dec
import ue2
from clients import SYS
from export_actions import ascf

LANG = os.environ.get('L2_LANG', 'ru')
SUF = '' if LANG == 'ru' else '.en'
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
TYPE_THEN_NEXT = re.compile(rb'[\x02-\x14][a-z_]{1,19}\x00(?=.{4}\x01\x00\x00\x00)', re.S)

if __name__ == '__main__':
    d = l2dec.decrypt(SYS + '/SystemMsg-' + LANG + '.dat')
    r = ue2.Reader(d)
    count = r.i32()
    rows = []
    for k in range(count):
        mid = r.i32()
        r.i32()
        text = ascf(r)
        r.i32()
        colour = d[r.p:r.p + 4]
        r.p += 4
        if k == count - 1:
            rows.append((mid, text, colour))
            break
        m = TYPE_THEN_NEXT.search(d, r.p)
        if not m:
            break
        rows.append((mid, text, colour))
        r.p = m.end()
    with open(os.path.join(ROOT, 'assets', 'icons', 'sysmsg' + SUF + '.tsv'), 'w', encoding='utf-8', newline='\n') as f:
        for mid, text, c in rows:
            t = text.replace('\t', ' ').replace('\r', '').replace('\n', '\n')
            f.write(f'{mid}\t{t}\t{c[2]:02x}{c[1]:02x}{c[0]:02x}\n')
    print('messages', len(rows), 'of', count)
