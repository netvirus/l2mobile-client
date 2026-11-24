"""Armor and weapons for the player models.

- assets/pc/<Body>.glb is rebuilt with one mesh per part (f, ah, bh, g, u, l, b) so parts can be hidden;
- assets/pc/armor.tsv: item id, body, part kind (u l g b h ...), part glb (relative to assets/pc/parts);
- assets/pc/parts/*.glb: each armor part on the body's skeleton;
- assets/pc/weapons.tsv: item id, weapon glb (assets/pc/weapons), hand (r / l / lr), stance (1HS 2HS Bow Dual Pole Hand);
- assets/pc/weapons/*.glb: weapons as static meshes, attached by the client to Weapon_R_Bone / Shield_L_Bone.
"""
import hashlib
import clients
from clients import SYS
import os
import re
import struct
import sys
from concurrent.futures import ProcessPoolExecutor

import actorx
import build_npcs
import build_players
import l2dec
from export_icons import NAME, ustr

ROOT = build_npcs.ROOT
SYS = SYS
PC = os.path.join(ROOT, 'assets', 'pc')
BODY_PKG = {'Fighter', 'DarkElf', 'Dwarf', 'Elf', 'Magic', 'Orc', 'Shaman', 'Kamael'}


def record_starts(d):
    """Item records (tag, id, 5 uint, 7 strings, 8 uint, icon...) as in export_icons.item_icons: [(offset, id)]."""
    starts, p = [], 0
    while p < len(d) - 64:
        item_id = struct.unpack_from('<I', d, p + 4)[0]
        ok = False
        if 0 < item_id < 100000:
            q, ok = p + 28, True
            for _ in range(7):
                s, q = ustr(d, q)
                if s is None or not NAME.match(s):
                    ok = False
                    break
            if ok:
                s, q2 = ustr(d, q + 32)
                ok = bool(s and s.lower().startswith(('icon.', 'branchsys')))
        if ok:
            starts.append((p, item_id))
            p = q2
        else:
            p += 1
    return starts


def record_strings(d, a, b):
    return build_players.strings(d[a:b])


def armor_rows():
    """(item, body, part kind, mesh, texture) of the armor records. A record lists runs of meshes (Fighter.MFighter_..)
    each followed by a run of as many textures (MFighter.MFighter_.._t01_u; a female part may take the male's
    texture package), mesh i with texture i; each mesh's body comes from its own name. A mesh named without a
    texture takes the one another record gives the same mesh."""
    d = l2dec.decrypt(f'{SYS}/Armorgrp.dat')
    starts = record_starts(d)
    body_of = {x.lower(): x for x in build_players.BODIES}
    tex_pkgs = {b.lower() for b in build_players.BODIES}
    raw = []
    for k, (a, item) in enumerate(starts):
        b = starts[k + 1][0] if k + 1 < len(starts) else len(d)
        strs = record_strings(d, a, b)
        i = 0
        while i < len(strs):
            if '.' in strs[i] and strs[i].split('.')[0] in BODY_PKG:
                meshes = []
                while i < len(strs) and '.' in strs[i] and strs[i].split('.')[0] in BODY_PKG:
                    meshes.append(strs[i])
                    i += 1
                texs = []
                while i < len(strs) and '.' in strs[i] and strs[i].split('.')[0].lower() in tex_pkgs:
                    texs.append(strs[i])
                    i += 1
                for j, mesh in enumerate(meshes):
                    m = re.match(r'^\w+\.([MF]\w+?)_m\d+_([a-z]+)', mesh, re.I)
                    if not m:
                        continue
                    body = body_of.get(m.group(1).lower())
                    if not body:
                        continue
                    kind = 'ad' if '_ad' in mesh.lower() else m.group(2).lower()
                    tex = texs[j] if j < len(texs) else (texs[-1] if texs and len(texs) != len(meshes) else '')
                    raw.append((item, body, kind, mesh, tex))
                continue
            i += 1
    known = {}
    for _, _, _, mesh, tex in raw:
        if tex:
            known.setdefault(mesh.lower(), tex)
    return [(item, body, kind, mesh, tex or known.get(mesh.lower(), '')) for item, body, kind, mesh, tex in raw]


def weapon_rows(names):
    d = l2dec.decrypt(f'{SYS}/Weapongrp.dat')
    starts = record_starts(d)
    rows = []
    for k, (a, item) in enumerate(starts):
        b = starts[k + 1][0] if k + 1 < len(starts) else len(d)
        strs = record_strings(d, a, b)
        meshes = [s for s in strs if s.lower().startswith('lineageweapons.') and 'rangesample' not in s.lower()]
        if not meshes:
            continue
        # the textures of the first mesh: the strings after the meshes (one per mesh / material), in any texture
        # package (LineageWeaponsTex, LineageMonstersTex4...), up to the icon
        i = strs.index(meshes[0])
        while i < len(strs) and strs[i].lower().startswith('lineageweapons.'):
            i += 1
        texs = []
        for t in strs[i:]:
            low = t.lower()
            if '.' not in t or low.startswith('icon.') or '.icon.' in low or 'sound' in low.split('.')[0]:
                break
            texs.append(t)
        name = names.get(item, '').lower()
        mesh = meshes[0].lower()
        stance = ('Bow' if 'bow' in mesh or 'лук' in name else
                  'Dual' if 'dual' in mesh or '*' in name else
                  'Pole' if any(w in mesh for w in ('spear', 'pole', 'halberd', 'lance', 'glaive', 'pike')) or 'копь' in name else
                  '2HS' if any(w in name for w in ('двуруч', 'посох')) or 'staff' in mesh or '_2h' in mesh else
                  'Hand' if 'fist' in mesh or 'кастет' in name else '1HS')
        rows.append((item, meshes, texs, stance))
    return rows


def texture_for(name, files):
    pkg, tn = name.split('.', 1)
    d, o, spec = build_npcs.resolve(tn.split('.')[-1], pkg, files)
    if not d:
        return None, False
    return build_npcs.prepare(d, o, spec)


def job(args):
    kind, out, psk, tex, base = args
    if os.path.exists(out):
        return out, None
    try:
        files = build_npcs.index_files() if tex else None
        os.makedirs(os.path.dirname(out), exist_ok=True)
        if kind == 'part':
            path, alpha = texture_for(tex, files) if tex else (None, False)
            actorx.build_part(base, psk, path, out, alpha)
        else:
            paths, alphas = [], []
            for t in (tex if isinstance(tex, list) else [tex] if tex else []):
                path, alpha = texture_for(t, files)
                paths.append(path)
                if alpha and path:
                    alphas.append(path)
            while paths and len(paths) < 8:
                paths.append(paths[-1])
            actorx.build_static_from_psk(psk, paths or [None] * 4, out, alphas)
        return out, None
    except Exception as e:
        return None, f'{os.path.basename(out)}: {e.__class__.__name__}: {e}'


def main():
    files = build_npcs.index_files()
    names = {}
    for line in open(os.path.join(ROOT, 'spec', 'itemnames.tsv'), encoding='utf-8'):
        p = line.rstrip('\n').split('\t')
        if len(p) >= 2 and p[0].isdigit():
            names[int(p[0])] = p[1]

    # Body skeletons in the bone order of the base models (written by build_players.py).
    import json
    bodies = {}
    for body in build_players.BODIES:
        path = os.path.join(PC, body + '.bones.json')
        if os.path.exists(path):
            bodies[body] = [dict(b, q=tuple(b['q']), t=tuple(b['t'])) for b in json.load(open(path))]

    jobs, armor_lines = [], []
    tex_names = sorted(set(files['png']) | set(files['mat']))

    def guess_tex(body, mesh):
        """A mesh no record names a texture for, or whose named texture the client does not have (GoD dropped some):
        the first texture of its body, model and part (fdarkelf_m004_g -> fdarkelf_m004_t01_g), else of its body and
        part (any model), else one that names the mesh's accessory (..._m008_rrm_ad21 -> ..._ad21_t..)."""
        m = re.match(r'^\w+\.([MF]\w+?)_(m\d+)_(\w+)$', mesh, re.I)
        if not m:
            return ''
        who, model, part = m.group(1).lower(), m.group(2).lower(), m.group(3).lower()
        for rx in (rf'^{who}_{model}_t\d+_{re.escape(part)}(_ori|_sp)?$', rf'^{who}_m\d+_t\d+_{re.escape(part)}(_ori|_sp)?$',
                   rf'^{who}_{model}_{re.escape(part)}_t\d+', rf'^[mf]{who[1:]}_m\d+_{re.escape(part)}_t\d+'):
            hit = next((n for n in tex_names if re.match(rx, n)), None)
            if hit:
                return f'{body}.{hit}'
        return ''

    for item, body, kind, mesh, tex in armor_rows():
        if body not in bodies:
            continue
        if '_m000_' in mesh.lower():
            continue   # a bare body part (no look of its own): the base body stays
        if not tex or not build_npcs.resolve(tex.split('.')[-1], tex.split('.')[0], files)[0]:
            tex = guess_tex(body, mesh) or tex
        psk = build_npcs.pick(files['psk'].get(mesh.split('.', 1)[1].lower()), mesh.split('.')[0])
        if not psk:
            continue
        key = f"{mesh.split('.')[-1]}_{hashlib.md5((body + tex).encode()).hexdigest()[:6]}".lower()
        out = os.path.join(PC, 'parts', key + '.glb')
        jobs.append(('part', out, psk, tex, bodies[body]))
        armor_lines.append(f'{item}\t{body}\t{kind}\t{key}.glb\n')
    weapon_lines = []
    for item, meshes, texs, stance in weapon_rows(names):
        mesh = meshes[0]
        psk = build_npcs.pick(files['psk'].get(mesh.split('.', 1)[1].lower()), 'LineageWeapons')
        if not psk:
            continue
        # a texture the client does not have: one named after the mesh (x_m00_wp -> x_t00_wp, x_t01_wp...)
        if not texs or not all(build_npcs.resolve(t.split('.')[-1], t.split('.')[0], files)[0] for t in texs[:1]):
            stem = re.sub(r'_m\d\d', lambda _: r'_t\d+', mesh.split('.')[-1].lower(), count=1)
            hit = next((n for n in tex_names if re.match('^' + stem + '$', n)), None)
            if hit:
                texs = [f'LineageWeaponsTex.{hit}'] + texs[1:]
        key = mesh.split('.')[-1].lower() + '_' + hashlib.md5(('|'.join(texs)).encode()).hexdigest()[:6]
        out = os.path.join(PC, 'weapons', key + '.glb')
        # one mesh: a texture per material slot (a shield's face and rim); two meshes (duals): the first's texture
        slot_texs = texs if len(set(m.lower() for m in meshes)) == 1 or len(texs) <= 1 else texs[:1]
        jobs.append(('weapon', out, psk, slot_texs, None))
        hand = 'lr' if stance in ('Dual', 'Bow') else 'r'
        weapon_lines.append(f'{item}\t{key}.glb\t{hand}\t{stance}\n')
    with open(os.path.join(PC, 'armor.tsv'), 'w', encoding='utf-8', newline='\n') as f:
        f.writelines(sorted(set(armor_lines)))
    # stance and hand from the server item data (weapon_type, slot_bit_type): spec/weapontypes.tsv
    types = {}
    tpath = os.path.join(ROOT, 'spec', 'weapontypes.tsv')
    if os.path.exists(tpath):
        for line in open(tpath, encoding='utf-8'):
            i, t, s = line.rstrip('\n').split('\t')
            types[i] = (t, s)

    def stance(t, s):
        if t in ('dual', 'dualdagger'):
            return 'Dual', 'lr'
        if t in ('dualfist', 'fist'):
            return 'Hand', 'lr'
        if t == 'pole':
            return 'Pole', 'r'
        if t == 'bow':
            return 'Bow', 'l'
        if t == 'crossbow':
            return 'BowGun', 'l'
        if s == 'lrhand' or t == 'ancientsword':
            return '2HS', 'r'
        return '1HS', 'r'

    fixed = []
    for line in sorted(set(weapon_lines)):
        item, f_, hand, st = line.rstrip('\n').split('\t')
        if item in types:
            st, hand = stance(*types[item])
        elif types:
            st, hand = '1HS', 'shield'   # not a weapon for the server: shields and sigils, left hand
        fixed.append(f'{item}\t{f_}\t{hand}\t{st}\n')
    with open(os.path.join(PC, 'weapons.tsv'), 'w', encoding='utf-8', newline='\n') as f:
        f.writelines(fixed)
    unique = {j[1]: j for j in jobs}
    print(len(armor_lines), 'armor parts,', len(weapon_lines), 'weapons,', len(unique), 'models to build', flush=True)
    errors = 0
    with ProcessPoolExecutor(max(2, (os.cpu_count() or 4) - 2)) as pool:
        for i, (out, err) in enumerate(pool.map(job, unique.values(), chunksize=8)):
            if err:
                errors += 1
                if errors < 15:
                    print('  fail', err)
            if i % 500 == 0:
                print(f'  {i}/{len(unique)}', flush=True)
    print('errors', errors)


if __name__ == '__main__':
    main()
