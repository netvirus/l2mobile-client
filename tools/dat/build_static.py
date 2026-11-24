"""Builds assets/static/<Package>/<Name>.glb for every static mesh placed on the maps (assets/objects/*.tsv).

Textures are shared: assets/stex/<hash>.jpg|png; each glb material is named after its texture
("stex/<hash>.jpg" or "stex/<hash>.png" for alpha-tested ones), and the client builds one material per texture.
Run tools/dat/export_sm.sh and scan_objects.py first.
"""
import glob
import clients
import hashlib
import os
import re
import sys
from concurrent.futures import ProcessPoolExecutor

from PIL import Image

import actorx
import build_npcs

ROOT = build_npcs.ROOT
SM = os.path.join(ROOT, 'tools', 'umodel-test', ('god_' if clients.IS_GOD else '') + 'sm')
ASSETS = os.path.join(ROOT, 'assets')
OUT = os.path.join(ASSETS, 'static')
STEX = os.path.join(ASSETS, 'stex')
MAX_TEX = 512

_files = None


def files():
    global _files
    if _files is None:
        build_npcs.RAW = SM
        _files = build_npcs.index_files()
        _files['pskx'] = {}
        for path in glob.glob(os.path.join(SM, '*', 'StaticMesh', '*.pskx')):
            pkg = os.path.basename(os.path.dirname(os.path.dirname(path))).lower()
            _files['pskx'].setdefault(os.path.splitext(os.path.basename(path))[0].lower(), []).append((pkg, path))
    return _files


def blend_of(material, pkg, depth=0):
    """'add' (OB_Brighten, FB_Translucent, ...), 'alpha' (FB_AlphaBlend, OB_Translucent), 'hide' (OB_Invisible) or ''."""
    mat = build_npcs.pick(files()['mat'].get(material.lower()), pkg)
    if not mat or depth > 4:
        return ''
    props = mat[:-4] + '.props.txt'
    if not os.path.exists(props):
        return ''
    text = open(props, encoding='latin-1').read()
    m = re.search(r'OutputBlending = OB_(\w+)', text)
    if m:
        return {'Brighten': 'add', 'Translucent': 'add', 'Darken': '', 'Invisible': 'hide', 'Modulate': ''}.get(m.group(1), '')
    m = re.search(r'FrameBufferBlending = FB_(\w+)', text)
    if m:
        mode = {'Translucent': 'add', 'Brighten': 'add', 'AlphaBlend': 'alpha', 'AlphaModulate_MightNotFogCorrectly': 'alpha'}.get(m.group(1), '')
        inner = re.search(r"^Material = \w+'([\w.]+)'", text, re.M)
        return mode or (blend_of(inner.group(1).split('.')[-1], pkg, depth + 1) if inner else '')
    return ''


def frames_of(diffuse):
    """An animated texture is a numbered sequence (de_fire_0000 ... de_fire_0015): all frame files, else [diffuse]."""
    m = re.match(r'^(.*?)(\d{2,4})\.png$', diffuse)
    if not m:
        return [diffuse]
    prefix, num = m.group(1), m.group(2)
    if int(num) > 1:
        return [diffuse]
    out = []
    for i in range(int(num), int(num) + 64):
        f = f'{prefix}{i:0{len(num)}d}.png'
        if not os.path.exists(f):
            break
        out.append(f)
    return out if len(out) >= 4 else [diffuse]


def texture(material, pkg):
    """Material -> material name for the glb: 'stex/<hash>.<ext>' plus ';add' / ';alpha' and ';f<frames>'."""
    diffuse, opacity, spec = build_npcs.resolve(material, pkg, files())
    if not diffuse:
        return None
    blend = blend_of(material, pkg)
    if blend == 'hide':
        return 'hide'
    frames = frames_of(diffuse) if blend else [diffuse]
    suffix = (f';{blend}' if blend else '') + (f';f{len(frames)}' if len(frames) > 1 else '')
    tag = hashlib.md5(f'{diffuse}|{opacity}|{spec}|{blend}|{len(frames)}'.encode()).hexdigest()[:12]
    for ext in ('jpg', 'png'):
        if os.path.exists(os.path.join(STEX, f'{tag}.{ext}')):
            return f'stex/{tag}.{ext}{suffix}'
    if len(frames) > 1:
        # frames side by side in one strip, 128 px each
        tiles = [Image.open(f).convert('RGBA').resize((128, 128), Image.LANCZOS) for f in frames]
        strip = Image.new('RGBA', (128 * len(tiles), 128))
        for k, t in enumerate(tiles):
            strip.paste(t, (128 * k, 0))
        rel = f'stex/{tag}.png'
        strip.save(os.path.join(ASSETS, rel))
        return rel + suffix
    im = Image.open(diffuse).convert('RGBA')
    if spec:
        im.putalpha(255)
    if opacity:
        op = Image.open(opacity)
        a = op.split()[3] if op.mode == 'RGBA' and op.split()[3].getextrema()[0] < 255 else op.convert('L')
        im.putalpha(a.resize(im.size))
    if max(im.size) > MAX_TEX:
        f = MAX_TEX / max(im.size)
        im = im.resize((max(1, int(im.width * f)), max(1, int(im.height * f))), Image.LANCZOS)
    alpha = blend == 'alpha' or (not blend and im.split()[3].getextrema()[0] < 128)
    rel = f'stex/{tag}.{"png" if alpha else "jpg"}'
    tmp = os.path.join(ASSETS, rel) + f'.{os.getpid()}'
    if alpha:
        im.save(tmp, 'PNG', optimize=True)
    else:
        im.convert('RGB').save(tmp, 'JPEG', quality=85)
    try:
        os.replace(tmp, os.path.join(ASSETS, rel))
    except PermissionError:  # another worker wrote the same texture
        os.remove(tmp)
    return rel + suffix


def job(mesh):
    parts = mesh.split('.')
    pkg, name = parts[0], parts[-1]
    out = os.path.join(OUT, pkg, name + '.glb')
    if os.path.exists(out):
        return mesh, True, None
    path = build_npcs.pick(files()['pskx'].get(name.lower()), pkg)
    if not path:
        return mesh, False, 'no pskx'
    try:
        psk_mats = actorx.read_psk(path)['materials']
        names = [texture(m, pkg) or 'none' for m in psk_mats]
        os.makedirs(os.path.dirname(out), exist_ok=True)
        actorx.build(path, None, [], out, material_names=names)
        return mesh, True, None
    except Exception as e:
        return mesh, False, f'{e.__class__.__name__}: {e}'


def main():
    os.makedirs(STEX, exist_ok=True)
    meshes = set()
    for tsv in glob.glob(os.path.join(ASSETS, 'objects', '*.tsv')):
        for line in open(tsv, encoding='utf-8'):
            meshes.add(line.split('\t', 1)[0])
    meshes = sorted(meshes)
    print(len(meshes), 'meshes', flush=True)
    ok = bad = 0
    reasons = {}
    workers = int(sys.argv[1]) if len(sys.argv) > 1 else max(2, (os.cpu_count() or 4) - 2)
    with ProcessPoolExecutor(workers) as pool:
        for i, (mesh, good, err) in enumerate(pool.map(job, meshes, chunksize=16)):
            if good:
                ok += 1
            else:
                bad += 1
                reasons[err.split(':')[0]] = reasons.get(err.split(':')[0], 0) + 1
                if bad < 20:
                    print('  fail', mesh, err)
            if i % 1000 == 0:
                print(f'  {i}/{len(meshes)}', flush=True)
    print(f'built {ok}, failed {bad}', reasons)


if __name__ == '__main__':
    main()
