"""Items a player may throw on the ground (server script/Itemdata.txt is_drop=1) -> assets/icons/itemdrop.tsv, one item
id per line. The inventory lets an item dragged out of the window fall to the ground only when it is in the list."""
import os

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SRC = os.environ.get('L2_ITEMDATA', 'C:/Games/L2OFF_HF_GOD_PTS_SERVER/script/Itemdata.txt')

if __name__ == '__main__':
    raw = open(SRC, 'rb').read()
    text = raw.decode('utf-16' if raw[:2] in (b'\xff\xfe', b'\xfe\xff') else 'utf-8', errors='ignore')
    ids = []
    for line in text.splitlines():
        if not line.startswith('item_begin'):
            continue
        parts = line.split('\t')
        f = dict(p.split('=', 1) for p in parts if '=' in p)
        if f.get('is_drop') == '1':
            try:
                ids.append(int(parts[2]))
            except (IndexError, ValueError):
                pass
    with open(os.path.join(ROOT, 'assets', 'icons', 'itemdrop.tsv'), 'w', encoding='utf-8', newline='\n') as out:
        out.writelines(f'{i}\n' for i in sorted(set(ids)))
    print('droppable', len(ids))
