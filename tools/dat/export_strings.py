"""NpcString-ru.dat (<fstring>id</fstring> in NPC dialogs) and SysString-ru.dat (&$id; in dialogs) to
assets/icons/npcstrings.tsv and sysstrings.tsv (id, text)."""
import os
import clients
from clients import SYS
LANG = os.environ.get('L2_LANG', 'ru')   # 'e': the English tables -> <name>.en.tsv
SUF = '' if LANG == 'ru' else '.en'

import l2dec
import ue2
from export_actions import ascf

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

for src, out in (('NpcString-' + LANG + '.dat', 'npcstrings' + SUF + '.tsv'), ('SysString-' + LANG + '.dat', 'sysstrings' + SUF + '.tsv')):
    r = ue2.Reader(l2dec.decrypt(SYS + '/' + src))
    rows = []
    for _ in range(r.i32()):
        i = r.i32()
        rows.append((i, ascf(r).replace('\t', ' ').replace('\n', ' ')))
    with open(os.path.join(ROOT, 'assets', 'icons', out), 'w', encoding='utf-8', newline='\n') as f:
        f.writelines(f'{i}\t{t}\n' for i, t in rows)
    print(out, len(rows))
