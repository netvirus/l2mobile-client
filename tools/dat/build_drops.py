"""Models of items lying on the ground, as the GoD client shows them (DropItems.ukx with DropItemsTex):

- Armorgrp / EtcItemgrp records name a drop mesh (dropitems.drop_ring_m00) and its texture (dropitemstex.*);
- weapons and shields lie on the ground as their own model (Weapongrp: LineageWeapons.*), already built by
  build_equipment.py into assets/pc/weapons (weapons.tsv), unless the record names a drop mesh too.

-> assets/drops/*.glb and assets/drops/index.tsv: item id, glb (relative to assets/drops, or "pc/weapons/<f>" for a
weapon model). Needs the raw export of DropItems / DropItemsTex in tools/umodel-test/god_raw (export_raw.sh).
"""
import hashlib
import os
import sys
from concurrent.futures import ProcessPoolExecutor

import actorx
import build_equipment as be
import build_npcs
import l2dec
from clients import SYS

ROOT = build_npcs.ROOT
OUT = os.path.join(ROOT, 'assets', 'drops')


def drop_rows(grp):
    """(item, drop mesh, drop textures) of the records of a grp file that name a dropitems mesh."""
    d = l2dec.decrypt(f'{SYS}/{grp}.dat')
    starts = be.record_starts(d)
    rows = []
    for k, (a, item) in enumerate(starts):
        b = starts[k + 1][0] if k + 1 < len(starts) else len(d)
        strs = be.record_strings(d, a, b)
        # the drop mesh, then its textures (one per material slot) in any texture package (DropItemsTex,
        # LineageAccessoryTex...) up to the next string that is not a texture
        for i, s in enumerate(strs):
            if s.lower().startswith('dropitems.'):
                texs = []
                for t in strs[i + 1:]:
                    low = t.lower()
                    # textures may be in any package (DropItemsTex, LineageAccessoryTex, MFighter, BranchSys2.dropitem)
                    if '.' not in t or low.startswith('icon.') or '.icon.' in low or 'sound' in low.split('.')[0]:
                        break
                    texs.append(t)
                rows.append((item, s, texs))
                break
    return rows


def job(args):
    out, psk, texs = args
    if os.path.exists(out):
        return out, None
    try:
        files = build_npcs.index_files() if texs else None
        paths, alphas = [], []
        for t in texs:
            path, alpha = be.texture_for(t, files)
            paths.append(path)
            if alpha and path:
                alphas.append(path)
        # fewer textures than slots: the last one goes on
        while paths and len(paths) < 8:
            paths.append(paths[-1])
        os.makedirs(os.path.dirname(out), exist_ok=True)
        actorx.build_static_from_psk(psk, paths or [None] * 4, out, alphas)
        return out, None
    except Exception as e:
        return None, f'{os.path.basename(out)}: {e.__class__.__name__}: {e}'


def main():
    files = build_npcs.index_files()
    index, jobs = {}, {}
    # weapons and shields: their own model
    wpath = os.path.join(ROOT, 'assets', 'pc', 'weapons.tsv')
    if os.path.exists(wpath):
        for line in open(wpath, encoding='utf-8'):
            p = line.rstrip('\n').split('\t')
            if len(p) >= 2 and p[0].isdigit():
                index[int(p[0])] = 'pc/weapons/' + p[1]
    missing = 0
    rows = [(grp, r) for grp in ('Armorgrp', 'EtcItemgrp', 'Weapongrp') for r in drop_rows(grp)]
    known = {}
    for _, (_, mesh, texs) in rows:
        if texs and mesh.lower() not in known:
            known[mesh.lower()] = texs
    for grp, (item, mesh, texs) in rows:
        if True:
            if grp == 'Weapongrp' and item in index:
                continue
            psk = build_npcs.pick(files['psk'].get(mesh.split('.', 1)[1].lower()), 'DropItems')
            if not psk:
                missing += 1
                continue
            if not texs:
                # the same drop mesh is named with its textures by another record: take those
                texs = known.get(mesh.lower(), [])
            elif mesh.lower() not in known:
                known[mesh.lower()] = texs
            key = mesh.split('.')[-1].lower() + '_' + hashlib.md5('|'.join(texs).lower().encode()).hexdigest()[:6]
            out = os.path.join(OUT, key + '.glb')
            jobs[out] = (out, psk, texs)
            index[item] = key + '.glb'
    os.makedirs(OUT, exist_ok=True)
    with open(os.path.join(OUT, 'index.tsv'), 'w', encoding='utf-8', newline='\n') as f:
        f.writelines(f'{k}\t{v}\n' for k, v in sorted(index.items()))
    print(len(index), 'items,', len(jobs), 'drop models to build,', missing, 'meshes not exported', flush=True)
    errors = 0
    with ProcessPoolExecutor(max(2, (os.cpu_count() or 4) - 2)) as pool:
        for out, err in pool.map(job, jobs.values(), chunksize=8):
            if err:
                errors += 1
                if errors < 15:
                    print('  fail', err)
    print('errors', errors)


if __name__ == '__main__':
    sys.exit(main())
