"""Light effects and lights of the selection hall (Lobby01.unr) for the mobile client.

- assets/lobby/hall_fx.tsv: x, y, z (Unreal units), texture (assets/lobby/fx/<name>.png), size (Unreal units), opacity:
  the sprites of the hall's emitters (glowing statues, the fountain's mist and eye, light spots);
- assets/lobby/hall_lights.tsv: the strongest lights of the hall (x, y, z, hue, saturation, brightness, radius),
  at most one per cell of the grid (the mobile renderer lights few sources per mesh).
Needs the raw exports of FX_E_T, LineageEffectsTextures(1,2), New_speaking_Museum_T (tools/umodel-test/god_sm / god_raw).
"""
import glob
import os
import shutil

from PIL import Image

import build_npcs
import clients
import ue2

ROOT = build_npcs.ROOT
OUT = os.path.join(ROOT, 'assets', 'lobby')
BOX = (145000, 156500, -246000, -233000, -20000, -7000)
SKIP = ('smoke_godad',)   # grey smoke: not drawn


def find_png(name):
    base = name.split('.')[-1].lower()
    if base.endswith('_scl'):
        base = base[:-4]   # a scaled wrapper material of the picture
    for root in (os.path.join(ROOT, 'tools', 'umodel-test', 'god_sm'), os.path.join(ROOT, 'tools', 'umodel-test', 'god_raw')):
        for path in glob.glob(os.path.join(root, '*', 'Texture', '*.png')):
            if os.path.splitext(os.path.basename(path))[0].lower() == base:
                return path
    return None


def main():
    os.makedirs(os.path.join(OUT, 'fx'), exist_ok=True)
    p = ue2.Package(f'{clients.CLIENT}/Maps/Lobby01.unr')
    x0, x1, y0, y1, z0, z1 = BOX
    fx, lights = [], []
    for e in p.exports:
        c = p.class_name(e)
        if c not in ('Emitter', 'Light'):
            continue
        props, _ = p.props(e)
        l = props.get('Location')
        if not l or not (x0 <= l[0] <= x1 and y0 <= l[1] <= y1 and z0 <= l[2] <= z1):
            continue
        if c == 'Light':
            lights.append((l, props.get('LightHue') or 0, props.get('LightSaturation') or 0, props.get('LightBrightness') or 0, props.get('LightRadius') or 0))
            continue
        raw = props.get('Emitters')
        if not raw:
            continue
        r = ue2.Reader(raw)
        for _ in range(r.idx()):
            ref = r.idx()
            if ref <= 0:
                continue
            se = p.exports[ref - 1]
            if p.class_name(se) != 'SpriteEmitter':
                continue
            sp, _ = p.props(se)
            tex = str(sp.get('Texture') or '')
            if not tex or tex == 'None' or any(s in tex.lower() for s in SKIP):
                continue
            size = sp.get('StartSizeRange') or {}
            s = max((size.get(a, {}).get('Max', 0) for a in ('X', 'Y', 'Z')), default=0)
            if s <= 0:
                continue
            opacity = sp.get('Opacity') if isinstance(sp.get('Opacity'), float) else 0.6
            fx.append((l, tex, s, opacity))
    names = {}
    for _, tex, _, _ in fx:
        if tex in names:
            continue
        path = find_png(tex)
        if path:
            name = tex.split('.')[-1].lower() + '.png'
            im = Image.open(path).convert('RGBA')
            if max(im.size) > 256:
                im.thumbnail((256, 256))
            im.convert('RGB').save(os.path.join(OUT, 'fx', name), optimize=True)
            names[tex] = name
        else:
            print('no texture', tex)
    with open(os.path.join(OUT, 'hall_fx.tsv'), 'w', encoding='utf-8', newline='\n') as f:
        for l, tex, s, o in fx:
            if tex in names:
                f.write(f'{l[0]:.0f}\t{l[1]:.0f}\t{l[2]:.0f}\t{names[tex]}\t{s:.0f}\t{o:.2f}\n')
    # lights: the strongest per cell of the grid
    best = {}
    for l, hue, sat, bri, rad in lights:
        cell = (int(l[0] // 1500), int(l[1] // 1500))
        score = bri * rad
        if cell not in best or score > best[cell][1]:
            best[cell] = ((l, hue, sat, bri, rad), score)
    chosen = sorted(best.values(), key=lambda v: -v[1])[:8]
    with open(os.path.join(OUT, 'hall_lights.tsv'), 'w', encoding='utf-8', newline='\n') as f:
        for (l, hue, sat, bri, rad), _ in chosen:
            f.write(f'{l[0]:.0f}\t{l[1]:.0f}\t{l[2]:.0f}\t{hue}\t{sat}\t{bri:.0f}\t{rad:.0f}\n')
    print(len(fx), 'sprites,', len(names), 'textures,', len(chosen), 'lights of', len(lights))


if __name__ == '__main__':
    main()
