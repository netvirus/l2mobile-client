"""Converts the terrain of client map zones into files for the mobile client.

Usage: python extract_terrain.py 22_22 [23_22 ...]
Output (assets/terrain/XX_YY/): height.r16 (256x256 little-endian uint16), terrain.json (location, scale, layers),
alpha_N.png (layer masks). Layer textures go to assets/textures/<Package>/<Name>.png.
"""
import json
import clients
from clients import SYS
import os
import subprocess
import sys
import shutil

import ue2

CLIENT = clients.CLIENT
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
ASSETS = os.path.join(ROOT, 'assets')
UMODEL = os.path.join(ROOT, 'tools', 'umodel', 'umodel_64.exe')
TMP = os.path.join(ROOT, 'tools', 'umodel-test', 'tmp')


def umodel_export(package, obj=None, tmp=TMP):
    """Exports a package (or one object of it) as PNG textures into TMP; returns the export folder."""
    shutil.rmtree(tmp, ignore_errors=True)
    args = [UMODEL, '-game=l2', f'-path={CLIENT}', '-export', '-png', f'-out={tmp}', package]
    if obj:
        args.append(obj)
    subprocess.run(args, capture_output=True, timeout=600)
    return tmp


def find_png(folder, name):
    for dirpath, _, files in os.walk(folder):
        for f in files:
            if f.lower() == name.lower() + '.png':
                return os.path.join(dirpath, f)
    return None


def texture(path):
    """'T_Giran.GI_G' or 'T_texture.Texture.g_01' -> relative png path under assets/textures, exported on demand."""
    parts = path.split('.')
    package, name = parts[0], parts[-1]
    rel = f'textures/{package}/{name}.png'
    out = os.path.join(ASSETS, rel)
    if not os.path.exists(out):
        src = find_png(umodel_export(package + '.utx', name), name)
        if not src:
            print('  missing texture', path)
            return None
        os.makedirs(os.path.dirname(out), exist_ok=True)
        shutil.copyfile(src, out)
    return rel


def height_map(package_file, name):
    p = ue2.Package(package_file)
    e = p.find(name, 'Texture')
    props, r = p.props(e)
    w, h = props['USize'], props['VSize']
    size = w * h * 2
    # The first mip: compact-index byte count followed by the pixels.
    end = e.offset + e.size
    pos = r.p
    while pos < end:
        rr = ue2.Reader(p.d, pos)
        if rr.idx() == size:
            return w, h, p.d[rr.p:rr.p + size]
        pos += 1
    raise ValueError('height data not found in ' + name)


def pack_masks(out, layers, size=512):
    """Packs up to 8 layer masks into masks0.png / masks1.png (RGBA = layers 0-3 / 4-7) and removes alpha_N.png."""
    from PIL import Image
    chans = []
    for layer in layers[:8]:
        if layer['alpha']:
            path = os.path.join(out, layer['alpha'])
            im = Image.open(path).convert('RGBA').split()[3].resize((size, size), Image.BILINEAR)
            os.remove(path)
        else:
            im = Image.new('L', (size, size), 255)
        chans.append(im)
        layer['alpha'] = None
    while len(chans) < 8:
        chans.append(Image.new('L', (size, size), 0))
    Image.merge('RGBA', chans[0:4]).save(os.path.join(out, 'masks0.png'))
    Image.merge('RGBA', chans[4:8]).save(os.path.join(out, 'masks1.png'))
    del layers[8:]


def convert(zone):
    unr = f'{CLIENT}/MAPS/{zone}.unr'
    p = ue2.Package(unr)
    info = p.of_class('TerrainInfo')
    if not info:
        print(zone, 'no terrain')
        return
    props, _ = p.props(info[0])
    out = os.path.join(ASSETS, 'terrain', zone)
    os.makedirs(out, exist_ok=True)

    hm_pkg, *_, hm_name = props['TerrainMap'].split('.')
    w, h, pixels = height_map(f'{CLIENT}/Textures/{hm_pkg}.utx', hm_name)
    open(os.path.join(out, 'height.r16'), 'wb').write(pixels)

    alpha_dir = umodel_export(hm_pkg + '.utx', tmp=TMP + '_alpha')
    layers = []
    for key in sorted((k for k in props if k.split('[')[0] == 'Layers'),
                      key=lambda k: int(k[7:-1]) if '[' in k else 0):
        layer = props[key]
        if not layer.get('Texture'):
            continue
        tex = texture(layer['Texture'])
        alpha = layer.get('AlphaMap') or ''
        alpha_name = alpha.split('.')[-1]
        alpha_rel = None
        if alpha_name and alpha_name != 'layer0':
            src = find_png(alpha_dir, alpha_name)
            if src:
                alpha_rel = f'alpha_{len(layers)}.png'
                shutil.copyfile(src, os.path.join(out, alpha_rel))
        layers.append({'texture': tex, 'alpha': alpha_rel, 'uscale': layer.get('UScale', 1.0),
                       'vscale': layer.get('VScale', 1.0)})
    pack_masks(out, layers)
    meta = {'zone': zone, 'size': [w, h], 'location': props['Location'], 'scale': props['TerrainScale'],
            'layers': layers}
    json.dump(meta, open(os.path.join(out, 'terrain.json'), 'w'), indent=1)
    print(zone, f'{w}x{h}', len(layers), 'layers')


if __name__ == '__main__':
    zones = sys.argv[1:]
    if zones == ['all']:
        zones = sorted(f[:-4] for f in os.listdir(f'{CLIENT}/MAPS') if f.endswith('.unr') and f[:2].isdigit())
    for z in zones:
        if os.path.exists(os.path.join(ASSETS, 'terrain', z, 'terrain.json')) and sys.argv[1:] == ['all']:
            continue
        try:
            convert(z)
        except Exception as e:  # one broken map must not stop the rest
            print(z, 'FAILED', e)
