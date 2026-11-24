"""The server's script/recipe.txt -> assets/icons/recipes.tsv: recipe id, level, product item, product count,
MP, success %, materials (item:count,...), recipe item, common (0 dwarven, 1 common). Item names of the script are
turned into ids with Itemdata.txt."""
import os
import re

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SCRIPT = os.environ.get('L2_SCRIPT', 'C:/Games/L2OFF_HF_GOD_PTS_SERVER/script')


def read(name):
    raw = open(os.path.join(SCRIPT, name), 'rb').read()
    return raw.decode('utf-16' if raw[:2] in (b'\xff\xfe', b'\xfe\xff') else 'utf-8', errors='ignore')


if __name__ == '__main__':
    ids = {}
    for line in read('Itemdata.txt').splitlines():
        if line.startswith('item_begin'):
            p = line.split('\t')
            try:
                ids[p[3].strip('[]')] = int(p[2])
            except (IndexError, ValueError):
                pass
    rows = []
    for line in read('recipe.txt').splitlines():
        if not line.startswith('recipe_begin'):
            continue
        p = line.split('\t')
        f = dict(x.split('=', 1) for x in p if '=' in x)
        rid = int(p[2])
        mats = re.findall(r'\{\[([^\]]+)\];(\d+)\}', f.get('material', ''))
        prod = re.findall(r'\{\[([^\]]+)\];(\d+);(\d+)\}', f.get('product', ''))
        pid, pcount = (ids.get(prod[0][0], 0), prod[0][1]) if prod else (0, 0)
        rows.append((rid, f.get('level', '0'), pid, pcount, f.get('mp_consume', '0'), f.get('success_rate', '100'),
                     ','.join(f'{ids.get(n, 0)}:{c}' for n, c in mats), f.get('item_id', '0'), f.get('iscommonrecipe', '0')))
    with open(os.path.join(ROOT, 'assets', 'icons', 'recipes.tsv'), 'w', encoding='utf-8', newline='\n') as out:
        out.writelines('\t'.join(str(x) for x in r) + '\n' for r in rows)
    print('recipes', len(rows), 'unknown products', sum(1 for r in rows if r[2] == 0))
