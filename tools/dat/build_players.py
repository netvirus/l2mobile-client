"""Builds assets/pc/<Body>.glb: the default look of each race/sex (face, hair, gloves, upper, lower, boots from the
client's chargrp.dat) with the race animations. Body names: MFighter, FFighter, MDarkElf, ... (see BODIES).
Armor from Armorgrp.dat is not applied yet.
"""
import os
import clients
from clients import SYS
import re
import struct

import json
import actorx
import build_npcs
import l2dec

ROOT = build_npcs.ROOT
OUT = os.path.join(ROOT, 'assets', 'pc')
BODIES = ['MFighter', 'FFighter', 'MDarkElf', 'FDarkElf', 'MDwarf', 'FDwarf', 'MElf', 'FElf', 'MMagic', 'FMagic',
          'MOrc', 'FOrc', 'MShaman', 'FShaman', 'MKamael', 'FKamael']
KEEP = re.compile(r'^(wait|run|walk|atk0|atkwait|death|deathwait|sit|sitwait|stand|spatk|cast|magic|picitem|social|rebirth|dash|spwait)', re.I)


def strings(data):
    """Length-prefixed UTF-16 strings of a decrypted dat in file order."""
    out = []
    for m in re.finditer(rb'(?:[\x20-\x7e]\x00){4,}', data):
        start, raw = m.start(), m.group()
        for end in range(len(raw), 6, -2):
            if start >= 4 and struct.unpack_from('<I', data, start - 4)[0] == end:
                out.append(raw[:end].decode('utf-16le'))
                break
    return out


def records(data):
    """Per body: list of (mesh, texture) for face, hair and default parts."""
    names = strings(data)
    result = {b: [] for b in BODIES}
    for i, n in enumerate(names):
        m = re.match(r'^\w+\.([MF]\w+?)_m\d\d\d_(f|g|u|l|b|m00_ah|m00_bh)$', n)
        if not m:
            continue
        body = next((b for b in BODIES if b.lower() == m.group(1).lower()), None)
        tex = next((t for t in names[i + 1:i + 6] if re.search(r'_t\d\d', t)), None)
        if body:
            result[body].append((n, m.group(2), tex))
    return result


def main():
    os.makedirs(OUT, exist_ok=True)
    files = build_npcs.index_files()
    data = l2dec.decrypt(SYS + '/chargrp.dat')
    for body, parts in records(data).items():
        chosen = {}
        for mesh, kind, tex in parts:
            # first face, first hair and default parts that exist in the export
            if kind not in chosen and build_npcs.pick(files['psk'].get(mesh.split('.', 1)[1].lower()), ''):
                chosen[kind] = (mesh, tex)
        psks, texs, kinds = [], [], []
        # the back of the hair must be the same hair style as the front
        if 'm00_ah' in chosen:
            style = chosen['m00_ah'][0].replace('_m00_ah', '_m00_bh').lower()
            same = [(m, t) for m, k, t in parts if k == 'm00_bh' and m.lower() == style]
            if same:
                chosen['m00_bh'] = same[0]
        for kind in ('f', 'm00_ah', 'm00_bh', 'g', 'u', 'l', 'b'):
            if kind not in chosen:
                continue
            mesh, tex = chosen[kind]
            pkg, name = mesh.split('.', 1)
            psk = build_npcs.pick(files['psk'].get(name.lower()), pkg)
            if not psk:
                print(body, 'no mesh', mesh)
                continue
            psks.append(psk)
            texs.append(tex)
            kinds.append(kind.replace('m00_', ''))
        if not psks:
            continue
        merged = actorx.merge_psk(psks)
        final, alpha = [], []
        for k, tex in enumerate(texs):
            path = None
            if tex:
                tp, tn = tex.split('.', 1)
                d, o, spec = build_npcs.resolve(tn, tp, files)
                if d:
                    path, has_alpha = build_npcs.prepare(d, o, spec)
                    if has_alpha:
                        alpha.append(path)
            # every material of that part gets the part texture
            final += [path] * merged['mat_counts'][k]
        psa = build_npcs.pick(files['psa'].get(body.lower() + '_anim'), body)
        import math
        import meshinfo
        root = meshinfo.root_transform(psks[-1]) or {'rotation': [0.0, -math.sqrt(0.5), 0.0, math.sqrt(0.5)]}
        info = actorx.build(merged, psa, final, os.path.join(OUT, body + '.glb'), alpha, keep_anims=KEEP.match, part_names=kinds, root=root)
        # the bone order of this body, for the armor parts (build_equipment.py)
        import json
        json.dump([{'name': b['name'], 'parent': b['parent'], 'q': list(b['q']), 't': list(b['t'])} for b in merged['bones']],
                  open(os.path.join(OUT, body + '.bones.json'), 'w'))
        print(body, len(psks), 'parts', info.get('animations'))


if __name__ == '__main__':
    main()
