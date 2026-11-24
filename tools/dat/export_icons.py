"""Item and skill icons of the HF client: spec/itemicons.tsv (item id -> icon), spec/skillicons.tsv (skill id -> icon),
and the icon PNGs (64 px) in assets/icons/<icon>.png. Run after UModel exported the icon packages (see main).

Records are found by their shape (see L2FileEdit CT2_6 *.ddf): items "tag id 5*uint 7*str 8*uint icon[5]",
skills "id level 5*uint float int str str icon".
"""
import os
import clients
from clients import SYS
import re
import struct
import subprocess

from PIL import Image

import l2dec

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SYS = SYS
RAW = os.path.join(ROOT, 'tools', 'umodel-test', ('god_' if clients.IS_GOD else '') + 'icons')
OUT = os.path.join(ROOT, 'assets', 'icons')
NAME = re.compile(r'^[\w.\-]*$')


def ustr(d, p):
    if p + 4 > len(d):
        return None, p
    n = struct.unpack_from('<I', d, p)[0]
    if n > 400 or n % 2 or p + 4 + n > len(d):
        return None, p
    try:
        s = d[p + 4:p + 4 + n].decode('utf-16le')
    except UnicodeDecodeError:
        return None, p
    return s, p + 4 + n


def item_icons(path):
    d = l2dec.decrypt(path)
    out = {}
    p = 0
    while p < len(d) - 64:
        icon = None
        item_id = struct.unpack_from('<I', d, p + 4)[0]
        if 0 < item_id < 100000:
            q = p + 28
            ok = True
            for _ in range(7):
                s, q = ustr(d, q)
                if s is None or not NAME.match(s):
                    ok = False
                    break
            if ok:
                s, q2 = ustr(d, q + 32)
                if s and s.lower().startswith(('icon.', 'branchsys')):
                    icon = s
        if icon:
            out.setdefault(item_id, icon)
            p = q2
        else:
            p += 1
    return out


def skill_icons(path):
    if clients.IS_GOD:   # GoD Skillgrp has another layout: read it by its records (skillgrp.rows_god)
        import skillgrp
        out = {}
        for r in skillgrp.rows(path):
            out.setdefault(r['id'], r['icon'])
        return out
    d = l2dec.decrypt(path)
    out = {}
    p = 0
    while p < len(d) - 64:
        icon = None
        skill_id, level = struct.unpack_from('<2I', d, p)
        if 0 < skill_id < 30000 and 0 < level < 300:
            q = p + 36
            s1, q = ustr(d, q)
            s2, q = ustr(d, q) if s1 is not None else (None, q)
            s3, q3 = ustr(d, q) if s2 is not None else (None, q)
            if s3 and s3.lower().startswith(('icon.', 'branchsys')):
                icon = s3
        if icon:
            out.setdefault(skill_id, icon)
            p = q3
        else:
            p += 1
    return out


def main():
    items = {}
    for f in ('EtcItemgrp.dat', 'Armorgrp.dat', 'Weapongrp.dat'):
        found = item_icons(f'{SYS}/{f}')
        print(f, len(found))
        items.update(found)
    skills = skill_icons(f'{SYS}/Skillgrp.dat')
    print('skills', len(skills))
    with open(os.path.join(ROOT, 'spec', 'itemicons.tsv'), 'w', encoding='utf-8', newline='\n') as fh:
        for k in sorted(items):
            fh.write(f'{k}\t{items[k]}\n')
    with open(os.path.join(ROOT, 'spec', 'skillicons.tsv'), 'w', encoding='utf-8', newline='\n') as fh:
        for k in sorted(skills):
            fh.write(f'{k}\t{skills[k]}\n')
    packages = sorted({v.split('.')[0] for v in list(items.values()) + list(skills.values())})
    print('packages', packages)
    umodel = os.path.join(ROOT, 'tools', 'umodel', 'umodel_64.exe')
    for pkg in packages:
        subprocess.run([umodel, '-game=l2', '-path=' + clients.CLIENT + '', '-export', '-png', '-nooverwrite',
                        f'-out={RAW}', pkg + '.utx'], capture_output=True, timeout=900)
    pngs = {}
    for dirpath, _, names in os.walk(RAW):
        for n in names:
            if n.endswith('.png'):
                pngs[n[:-4].lower()] = os.path.join(dirpath, n)
    os.makedirs(OUT, exist_ok=True)
    done = missing = 0
    for icon in set(items.values()) | set(skills.values()):
        src = pngs.get(icon.split('.')[-1].lower())
        if not src:
            missing += 1
            continue
        Image.open(src).convert('RGBA').resize((64, 64), Image.LANCZOS).save(os.path.join(OUT, icon.split('.')[-1].lower() + '.png'))
        done += 1
    print('icons', done, 'missing', missing)


if __name__ == '__main__':
    main()
