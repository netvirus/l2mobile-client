"""Writes assets/terrain/XX_YY/vis.bin for the zones whose terrain has holes (TerrainInfo.QuadVisibilityBitmap: the
quads cut out under buildings, temples and tunnels). vis.bin = the 8192 bytes of the bitmap as is: bit (j * 256 + i) of
the little-endian bit string is 0 when the quad i (x), j (y) is a hole. Usage: python terrain_vis.py all | 22_13 ..."""
import os
import sys

import numpy as np

import clients
import ue2

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
OUT = os.path.join(ROOT, 'assets', 'terrain')


def convert(zone):
    p = ue2.Package(f'{clients.CLIENT}/MAPS/{zone}.unr')
    for e in p.exports:
        if p.class_name(e) != 'TerrainInfo':
            continue
        props, _ = p.props(e)
        b = props.get('QuadVisibilityBitmap')
        if not b:
            return zone, 0
        count = (b[0] & 0x3F) | ((b[1] & 0x7F) << 6)      # compact index: the number of DWORDs (2048 = 256 x 256 bits)
        data = bytes(b[2:2 + count * 4])
        holes = int((np.unpackbits(np.frombuffer(data, dtype=np.uint8)) == 0).sum())
        path = os.path.join(OUT, zone, 'vis.bin')
        if holes and os.path.isdir(os.path.join(OUT, zone)) and len(data) == 8192:
            open(path, 'wb').write(data)
        elif os.path.exists(path):
            os.remove(path)
        return zone, holes
    return zone, 0


if __name__ == '__main__':
    zones = sys.argv[1:]
    if zones == ['all']:
        zones = sorted(d for d in os.listdir(OUT) if os.path.isdir(os.path.join(OUT, d)))
    total = 0
    for z in zones:
        try:
            name, holes = convert(z)
        except Exception as ex:
            print(z, 'error', ex)
            continue
        if holes:
            print(name, holes, 'hole quads')
            total += 1
    print('zones with holes', total)
