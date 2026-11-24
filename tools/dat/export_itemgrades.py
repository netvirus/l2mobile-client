"""Grade and weapon kind of every item from the server's script/Itemdata.txt (the client tables do not carry them in a
readable field) -> assets/icons/itemgrades.tsv: item id, item type (weapon/armor/...), crystal type (none, d, c, b, a,
s, s80, s84...), weapon type (sword, bow, dual...), two-handed (1 for slot lrhand), magic weapon (0/1).
Used by the item tooltip to add the enchant bonus to the base stats of ItemStatData."""
import os
import re

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SRC = os.environ.get('L2_ITEMDATA', 'C:/Games/L2OFF_HF_GOD_PTS_SERVER/script/Itemdata.txt')

if __name__ == '__main__':
    raw = open(SRC, 'rb').read()
    text = raw.decode('utf-16' if raw[:2] in (b'\xff\xfe', b'\xfe\xff') else 'utf-8', errors='ignore')
    rows = []
    for line in text.splitlines():
        if not line.startswith('item_begin'):
            continue
        parts = line.split('\t')
        try:
            item = int(parts[2])
        except (IndexError, ValueError):
            continue
        f = dict(p.split('=', 1) for p in parts if '=' in p)
        if f.get('item_type') not in ('weapon', 'armor', 'accessary'):
            continue
        two = 1 if 'lrhand' in f.get('slot_bit_type', '') else 0
        rows.append((item, f.get('item_type', ''), f.get('crystal_type', 'none'), f.get('weapon_type', 'none'), two,
                     1 if f.get('magic_weapon', '0') == '1' else 0))
    with open(os.path.join(ROOT, 'assets', 'icons', 'itemgrades.tsv'), 'w', encoding='utf-8', newline='\n') as out:
        for r in rows:
            out.write('\t'.join(str(x) for x in r) + '\n')
    print('items', len(rows))
