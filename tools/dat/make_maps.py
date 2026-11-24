"""Map tiles for the map window and the minimap: assets/map/XX_YY.jpg (512 px per zone, north up), composed from the
terrain layers like the client paints the ground, with simple hill shading from the height map."""
import json
import os
import sys
from concurrent.futures import ProcessPoolExecutor

import numpy as np
from PIL import Image

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
ASSETS = os.path.join(ROOT, 'assets')
N = 512


def tile(zone):
    z = os.path.join(ASSETS, 'terrain', zone)
    meta = json.load(open(os.path.join(z, 'terrain.json')))
    masks = [np.asarray(Image.open(os.path.join(z, f'masks{i}.png')).convert('RGBA').resize((N, N)), dtype=np.float32) / 255 for i in (0, 1)]
    col = np.zeros((N, N, 3), np.float32)
    for i, layer in enumerate(meta['layers'][:8]):
        if not layer['texture']:
            continue
        t = np.asarray(Image.open(os.path.join(ASSETS, layer['texture'])).convert('RGB'), dtype=np.float32)
        step = 64 / max(layer['uscale'], 0.05)
        ii = (np.arange(N) * step).astype(int) % t.shape[0]
        jj = (np.arange(N) * step).astype(int) % t.shape[1]
        layer_col = t[ii][:, jj]
        a = masks[i // 4][..., i % 4][..., None] if i else 1.0
        col = col * (1 - a) + layer_col * a
    h = np.frombuffer(open(os.path.join(z, 'height.r16'), 'rb').read(), dtype='<u2').reshape(256, 256).astype(np.float32)
    h = np.asarray(Image.fromarray(h).resize((N, N), Image.BILINEAR))
    gx, gy = np.gradient(h)
    shade = np.clip(1.0 + (gx - gy) * 0.004, 0.6, 1.3)[..., None]
    col = np.clip(col * shade, 0, 255).astype(np.uint8)
    Image.fromarray(col).save(os.path.join(ASSETS, 'map', zone + '.jpg'), quality=82)
    return zone


if __name__ == '__main__':
    os.makedirs(os.path.join(ASSETS, 'map'), exist_ok=True)
    zones = sorted(z for z in os.listdir(os.path.join(ASSETS, 'terrain')) if os.path.exists(os.path.join(ASSETS, 'terrain', z, 'terrain.json')))
    with ProcessPoolExecutor(8) as pool:
        done = list(pool.map(tile, zones))
    print(len(done), 'tiles')
