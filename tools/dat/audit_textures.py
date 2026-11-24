"""Audit of the built models: every glb under assets/npc, assets/pc (bodies, parts, weapons), assets/drops whose
materials lack a base colour texture. Prints counts per folder and writes tools/umodel-test/untextured.tsv
(folder, file, materials without texture / all)."""
import json
import os
import struct
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))


def materials(path):
    d = open(path, 'rb').read()
    n = struct.unpack_from('<I', d, 12)[0]
    j = json.loads(d[20:20 + n])
    mats = j.get('materials', [])
    used = set()
    for m in j.get('meshes', []):
        for p in m.get('primitives', []):
            if 'material' in p:
                used.add(p['material'])
    bad = [i for i in used if 'baseColorTexture' not in mats[i].get('pbrMetallicRoughness', {})]
    return len(used), len(bad)


if __name__ == '__main__':
    rows = []
    for folder in ('npc', 'pc', 'pc/parts', 'pc/weapons', 'drops'):
        base = os.path.join(ROOT, 'assets', folder)
        total = bad_files = 0
        for f in sorted(os.listdir(base)):
            if not f.endswith('.glb'):
                continue
            total += 1
            try:
                used, bad = materials(os.path.join(base, f))
            except Exception as e:
                rows.append((folder, f, f'error {e}'))
                bad_files += 1
                continue
            if bad:
                bad_files += 1
                rows.append((folder, f, f'{bad}/{used}'))
        print(f'{folder}: {bad_files} of {total} models with untextured materials')
    out = os.path.join(ROOT, 'tools', 'umodel-test', 'untextured.tsv')
    with open(out, 'w', encoding='utf-8', newline='\n') as fh:
        fh.writelines('\t'.join(r) + '\n' for r in rows)
    print('->', out)
