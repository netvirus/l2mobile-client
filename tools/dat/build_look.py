"""Hair styles, faces, head accessories and cloaks for the player models.

- assets/pc/hair.tsv: body, kind (hair / face), style, color, part glb (assets/pc/parts): hair style = mesh
  `<Body>_m00N_m00_ah/bh` of chargrp.dat, hair color = texture `_t0C_`, face = texture `<Body>_m000_t0F_f`;
- assets/pc/acc.tsv: item, body, glb (assets/pc/acc): head accessories (LineageAccessory meshes, one bone),
  attached to the head bone;
- assets/pc/cloak.tsv: item, body, glb (assets/pc/parts): cloaks on the body skeleton (Fighter.MFighter_m014_Hrm_ad11...).
"""
import hashlib
import clients
from clients import SYS
import json
import os
import re
from concurrent.futures import ProcessPoolExecutor

import actorx
import build_equipment as be
import build_npcs
import build_players
import l2dec

ROOT = build_npcs.ROOT
PC = os.path.join(ROOT, 'assets', 'pc')
SYS = SYS


def bones_of(body):
    path = os.path.join(PC, body + '.bones.json')
    return [dict(b, q=tuple(b['q']), t=tuple(b['t'])) for b in json.load(open(path))] if os.path.exists(path) else None


def tex_variant(tex, index, marker):
    """MFighter.MFighter_m000_t00_m00_ah -> ..._t0<index>_...: the colour (hair) or face variant."""
    return re.sub(r'_t0\d(_' + marker + ')', f'_t0{index}\\1', tex, flags=re.I)


def body_part(d, a, b):
    """Armorgrp body_part of a record: after icon[5], durability, weight, material, crystallizable, unk, n, unk[n],
    unk, timetab. Head accessories: 10 hats and circlets (the hair changes), 25 masks and castle circlets, 26 ears and
    hairpins."""
    import struct
    i = d.find('icon.'.encode('utf-16le'), a, b)
    if i < 0:
        return 0
    try:
        o = i - 4

        def u(o):
            n = struct.unpack_from('<I', d, o)[0]
            if n > 400:
                raise ValueError
            return o + 4 + n
        for _ in range(5):
            o = u(o)
        cnt = struct.unpack_from('<I', d, o + 20)[0]
        o += 24 + 4 * cnt + 4
        o = u(o)
        return struct.unpack_from('<I', d, o)[0]
    except Exception:
        return 0


def job(a):
    kind, out, psk, tex, base = a
    if os.path.exists(out):
        return out, None
    try:
        files = build_npcs.index_files()
        path, alpha = be.texture_for(tex, files) if tex else (None, False)
        os.makedirs(os.path.dirname(out), exist_ok=True)
        if kind == 'head':
            actorx.build_head_static(psk, [path] * 4, out, [path] if alpha and path else ())
        elif kind == 'hat':
            # the accessory back hair is moved as the race's default back hair (same modelling space)
            ref = build_npcs.pick(files['psk'].get(os.path.basename(out).split('_')[0] + '_m000_m00_bh'), '')
            actorx.build_part(base, psk, path, out, alpha, ('bip01_head', 'bip01 head'), ref_psk=ref)
        elif kind == 'part':
            # bones of a hair style or face that the body lacks (ponytails, braids) hang on the head
            head = ('bip01_head', 'bip01 head') if os.path.basename(out).startswith(tuple(f'{b.lower()}_' for b in build_players.BODIES)) and ('_hair' in out or '_face' in out) else ('bip01_spine2', 'bip01 spine2', 'bip01_spine1', 'bip01_spine')
            actorx.build_part(base, psk, path, out, alpha, head)
        else:
            actorx.build_static_from_psk(psk, [path] * 4, out, [path] if alpha and path else ())
        return out, None
    except Exception as e:
        return None, f'{os.path.basename(out)}: {e}'


def main():
    files = build_npcs.index_files()
    jobs, hair_lines, acc_lines, cloak_lines = [], [], [], []

    # hair and faces
    data = l2dec.decrypt(f'{SYS}/chargrp.dat')
    names = build_players.strings(data)
    for body in build_players.BODIES:
        base = bones_of(body)
        if not base:
            continue
        styles = []
        for n in names:
            m = re.match(r'^\w+\.' + body + r'_m(\d{3})_m00_ah$', n, re.I)
            if m and n not in styles:
                styles.append(n)
        for style, ah in enumerate(styles):
            for part in ('ah', 'bh'):
                mesh = ah[:-2] + part
                psk = build_npcs.pick(files['psk'].get(mesh.split('.', 1)[1].lower()), '')
                if not psk:
                    continue
                base_tex = f"{body}.{mesh.split('.', 1)[1].replace('_m00_' + part, '_t00_m00_' + part)}"
                for color in range(4):
                    tex = tex_variant(base_tex, color, 'm00_' + part)
                    if not build_npcs.resolve(tex.split('.')[-1], body, files)[0]:
                        continue
                    key = f'{body}_hair{style}_{color}_{part}'.lower()
                    jobs.append(('part', os.path.join(PC, 'parts', key + '.glb'), psk, tex, base))
                    hair_lines.append(f'{body}\thair\t{style}\t{color}\t{key}.glb\n')
        # hair under head accessories: the back hair m008 / m009 of the race (chargrp lists them per style for the
        # accessory hair modes), without the front part
        for m in (8, 9):
            mesh = next((n for n in names if re.match(r'^\w+\.' + body + rf'_m00{m}_m00_bh$', n, re.I)), None)
            psk = build_npcs.pick(files['psk'].get(mesh.split('.', 1)[1].lower()), '') if mesh else None
            if not psk:
                continue
            for color in range(4):
                tex = f'{body}.{body}_m00{m}_t0{color}_m00_bh'
                if not build_npcs.resolve(tex.split('.')[-1], body, files)[0]:
                    continue
                key = f'{body}_hat{m}_{color}_bh'.lower()
                jobs.append(('hat', os.path.join(PC, 'parts', key + '.glb'), psk, tex, base))
                hair_lines.append(f'{body}\that\t{m}\t{color}\t{key}.glb\n')
        face_mesh = next((n for n in names if re.match(r'^\w+\.' + body + r'_m000_f$', n, re.I)), None)
        if face_mesh:
            psk = build_npcs.pick(files['psk'].get(face_mesh.split('.', 1)[1].lower()), '')
            for face in range(4):
                tex = f'{body}.{body}_m000_t0{face}_f'
                if psk and build_npcs.resolve(tex.split('.')[-1], body, files)[0]:
                    key = f'{body}_face{face}'.lower()
                    jobs.append(('part', os.path.join(PC, 'parts', key + '.glb'), psk, tex, base))
                    hair_lines.append(f'{body}\tface\t{face}\t0\t{key}.glb\n')

    # head accessories and cloaks from Armorgrp
    d = l2dec.decrypt(f'{SYS}/Armorgrp.dat')
    starts = be.record_starts(d)
    for k, (a, item) in enumerate(starts):
        b = starts[k + 1][0] if k + 1 < len(starts) else len(d)
        strs = be.record_strings(d, a, b)
        for i, s in enumerate(strs):
            m = re.match(r'^LineageAccessory2?\.(\w+)$', s, re.I)
            if m:
                body = next((x for x in build_players.BODIES if m.group(1).lower().startswith(x.lower() + '_')), None)
                tex = strs[i + 1] if i + 1 < len(strs) and 'tex' in strs[i + 1].lower().split('.')[0] else ''
                psk = build_npcs.pick(files['psk'].get(m.group(1).lower()), '')
                if body and psk:
                    key = f'{m.group(1)}_{hashlib.md5(tex.encode()).hexdigest()[:6]}'.lower()
                    jobs.append(('static', os.path.join(PC, 'acc', key + '.glb'), psk, tex, None))
                    acc_lines.append(f'{item}\t{body}\t{key}.glb\t{body_part(d, a, b)}\n')
            m = re.match(r'^(\w+)\.([MF]\w+?)_m\d+_Hrm_ad\d+$', s, re.I)
            if m and m.group(1) in be.BODY_PKG:
                body = next((x for x in build_players.BODIES if x.lower() == m.group(2).lower()), None)
                base = bones_of(body) if body else None
                name = s.split('.', 1)[1]
                texs = [t for t in strs if t.split('.')[-1].lower().startswith(name.lower() + '_t')] or \
                       [t for t in strs if '.cloak.' in t.lower()]
                psk = build_npcs.pick(files['psk'].get(name.lower()), '')
                if base and psk:
                    tex = texs[0] if texs else ''
                    key = f'{name}_{hashlib.md5(tex.encode()).hexdigest()[:6]}'.lower()
                    jobs.append(('part', os.path.join(PC, 'parts', key + '.glb'), psk, tex, base))
                    cloak_lines.append(f'{item}\t{body}\t{key}.glb\n')
    for name, lines in (('hair.tsv', hair_lines), ('acc.tsv', acc_lines), ('cloak.tsv', cloak_lines)):
        with open(os.path.join(PC, name), 'w', encoding='utf-8', newline='\n') as f:
            f.writelines(sorted(set(lines)))
    unique = {j[1]: j for j in jobs}
    print(len(hair_lines), 'hair/face,', len(acc_lines), 'accessories,', len(cloak_lines), 'cloaks,', len(unique), 'models', flush=True)
    errors = 0
    with ProcessPoolExecutor(max(2, (os.cpu_count() or 4) - 2)) as pool:
        for out, err in pool.map(job, unique.values(), chunksize=8):
            if err:
                errors += 1
                if errors < 10:
                    print('  fail', err)
    print('errors', errors)


if __name__ == '__main__':
    main()
