"""Dumps server geodata cells (layers: height/2 units, nswe) around a point. Usage: python geo_dump.py x y [radius_cells]"""
import struct
import sys

GEO = 'C:/Games/L2OFF_HF_GOD_PTS_SERVER/GeoData'
x, y = int(sys.argv[1]), int(sys.argv[2])
r = int(sys.argv[3]) if len(sys.argv) > 3 else 8
z0 = int(sys.argv[4]) if len(sys.argv) > 4 else None   # show the layer a character at z0 uses (highest layer with height <= z0 + 48)
gx0, gy0 = (x + 0x50000) >> 4, (y + 0x40000) >> 4
zx, zy = (gx0 >> 11) + 10, (gy0 >> 11) + 10
d = open(f'{GEO}/{zx}_{zy}_conv.dat', 'rb').read()
pos = 18
sect = {}
for idx in range(65536):
    n = struct.unpack_from('<h', d, pos)[0]
    pos += 2
    if n == 0:
        sect[idx] = ('flat', struct.unpack_from('<h', d, pos)[0])
        pos += 4
    elif n == 64:
        sect[idx] = ('cx', [struct.unpack_from('<H', d, pos + 2 * i)[0] for i in range(64)])
        pos += 128
    else:
        cells = []
        for i in range(64):
            k = struct.unpack_from('<h', d, pos)[0]
            pos += 2
            cells.append([struct.unpack_from('<H', d, pos + 2 * l)[0] for l in range(k)])
            pos += 2 * k
        sect[idx] = ('ml', cells)


def cell(gx, gy):
    s = sect[((gx >> 3) & 0xFF) * 256 + ((gy >> 3) & 0xFF)]
    c = (gx & 7) * 8 + (gy & 7)
    if s[0] == 'flat':
        return [(s[1], 15)]
    if s[0] == 'cx':
        v = s[1][c]
        return [(struct.unpack('<h', struct.pack('<H', v & 0xFFF0))[0] // 2, v & 15)]
    return [(struct.unpack('<h', struct.pack('<H', v & 0xFFF0))[0] // 2, v & 15) for v in s[1][c]]


print('center cell', gx0, gy0, 'rows: y (north up = small y), cols: x; "h/nswe" top layer, +n layers')
for gy in range(gy0 - r, gy0 + r + 1):
    row = []
    for gx in range(gx0 - r, gx0 + r + 1):
        L = cell(gx, gy)
        if z0 is not None:
            pick = [l for l in L if l[0] <= z0 + 48]
            L = [pick[0] if pick else L[-1]] + (L[1:] if False else [])
        row.append(f'{L[0][0]:5d}/{L[0][1]:x}' + (f'+{len(L) - 1}' if len(L) > 1 else '  '))
    print(f'y{(gy << 4) - 0x40000 + 8:7d} ', ' '.join(row))
