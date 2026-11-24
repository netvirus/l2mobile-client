"""Tattoos (dyes) of the client: Hennagrp-<lang>.dat -> assets/icons/hennas[.en].tsv (henna id, name, icon, effect).
Record: int henna id, int dye item id, ASCF name, ASCF icon (icon.etc_str_symbol_i00), ASCF effect, ASCF effect again."""
import os

import clients
from clients import SYS
import l2dec
import ue2
from export_actions import ascf

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
LANG = os.environ.get('L2_LANG', 'ru')

if __name__ == '__main__':
    r = ue2.Reader(l2dec.decrypt(f'{SYS}/Hennagrp-{LANG}.dat'))
    rows = []
    for _ in range(r.i32()):
        henna, _dye = r.i32(), r.i32()
        name, icon, effect, _effect2 = ascf(r), ascf(r), ascf(r), ascf(r)
        rows.append((henna, name, icon, effect))
    out = os.path.join(ROOT, 'assets', 'icons', 'hennas' + ('' if LANG == 'ru' else '.en') + '.tsv')
    with open(out, 'w', encoding='utf-8', newline='\n') as f:
        for henna, name, icon, effect in rows:
            f.write(f'{henna}\t{name}\t{icon}\t{effect}\n')
    print('hennas', len(rows))
