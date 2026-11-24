"""Item tooltips from the GoD client tables:
- ItemStatData.dat -> assets/icons/itemstats.tsv: item id and its base parameters (record = int id + 16 floats:
  pDef, mDef, pAtk, mAtk, mAtkSpd?, pAtkSpd, accuracy, mAccuracy, crit, mCrit, speed, shield def, shield rate,
  evasion, mEvasion, ?); only items with a non-zero parameter.
- optiondata_client-<lang>.dat -> assets/icons/options[.en].tsv: augmentation option id and its 1..3 effect lines
  (record = 3 ints: id, ?, ?; then 3 ASCF strings)."""
import os
import struct

import clients
from clients import SYS
import l2dec
import ue2
from export_actions import ascf

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
OUT = os.path.join(ROOT, 'assets', 'icons')

if __name__ == '__main__':
    d = l2dec.decrypt(SYS + '/ItemStatData.dat')
    n = struct.unpack_from('<i', d, 0)[0]
    size = (len(d) - 4) // n
    with open(os.path.join(OUT, 'itemstats.tsv'), 'w', encoding='utf-8', newline='\n') as f:
        for i in range(n):
            v = struct.unpack_from('<i16f', d, 4 + i * size)
            if any(v[1:]):
                f.write(str(v[0]) + '\t' + '\t'.join(('%g' % x) for x in v[1:]) + '\n')
    lang = os.environ.get('L2_LANG', 'ru')
    path = f'{SYS}/optiondata_client-{lang}.dat'
    if os.path.exists(path):
        r = ue2.Reader(l2dec.decrypt(path))
        rows = []
        for _ in range(r.i32()):
            oid, _a, _b = r.i32(), r.i32(), r.i32()
            lines = [s for s in (ascf(r), ascf(r), ascf(r)) if s.strip()]
            rows.append((oid, lines))
        with open(os.path.join(OUT, 'options' + ('' if lang == 'ru' else '.en') + '.tsv'), 'w', encoding='utf-8', newline='\n') as f:
            for oid, lines in rows:
                if lines:
                    f.write(f'{oid}\t' + '\t'.join(s.replace('\t', ' ') for s in lines) + '\n')
    print('item stats', n)
