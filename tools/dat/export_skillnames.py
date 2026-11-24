"""Skill names and descriptions of the client (SkillName-ru.dat) to assets/icons/skillnames.tsv: id, level, name, text."""
import os
import clients
from clients import SYS
LANG = os.environ.get('L2_LANG', 'ru')   # 'e': the English tables -> <name>.en.tsv
SUF = '' if LANG == 'ru' else '.en'

import l2dec
import ue2
from export_actions import ascf

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

if __name__ == '__main__':
    r = ue2.Reader(l2dec.decrypt(SYS + '/SkillName-' + LANG + '.dat'))
    rows = []
    for _ in range(r.i32()):
        sid, level = r.i32(), r.i32()
        name, desc, add1, add2 = ascf(r), ascf(r), ascf(r), ascf(r)
        text = ' '.join(t for t in (desc, add1, add2) if t and t != 'none').replace('\t', ' ').replace('\n', ' ').replace('\n', ' ')
        rows.append((sid, level, name, text))
    with open(os.path.join(ROOT, 'assets', 'icons', 'skillnames' + SUF + '.tsv'), 'w', encoding='utf-8', newline='\n') as f:
        for sid, level, name, text in rows:
            f.write(f'{sid}\t{level}\t{name}\t{text}\n')
    print(len(rows))
