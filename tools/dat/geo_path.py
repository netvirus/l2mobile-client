"""Walkability of the server's geodata between two points: a breadth-first search over (cell, layer) with the server's rules
(NSWE flags of both cells, height step up to CLIMB). Prints whether the target is reachable, the path's heights and where the
search stops short of it. Usage: python geo_path.py x0 y0 z0 x1 y1 z1 [climb]"""
import collections
import struct
import sys

import numpy as np

import floor_scan as fs

x0, y0, z0, x1, y1, z1 = (int(v) for v in sys.argv[1:7])
CLIMB = int(sys.argv[7]) if len(sys.argv) > 7 else 48
zone = f'{((x0 + 0x50000) >> 4 >> 11) + 10}_{((y0 + 0x40000) >> 4 >> 11) + 10}'
gx, gy, ly, hg = fs.read_geo(zone)
# nswe: re-read with flags
import floor_scan
d = open(f'{fs.GEO}/{zone}_conv.dat', 'rb').read()
pos = 18
cells = collections.defaultdict(list)   # (x, y) -> [(height, nswe)] highest first
for sector in range(65536):
    n = struct.unpack_from('<h', d, pos)[0]
    pos += 2
    sx, sy = sector >> 8, sector & 255
    if n == 0:
        h = struct.unpack_from('<h', d, pos)[0]
        pos += 4
        for c in range(64):
            cells[(sx * 8 + (c >> 3), sy * 8 + (c & 7))] = [(h, 15)]
    elif n == 64:
        for c in range(64):
            v = struct.unpack_from('<H', d, pos + 2 * c)[0]
            h = (v & 0xFFF0) - 65536 if (v & 0xFFF0) >= 32768 else (v & 0xFFF0)
            cells[(sx * 8 + (c >> 3), sy * 8 + (c & 7))] = [(h // 2, v & 15)]
        pos += 128
    else:
        for c in range(64):
            k = struct.unpack_from('<h', d, pos)[0]
            pos += 2
            lst = []
            for l in range(k):
                v = struct.unpack_from('<H', d, pos + 2 * l)[0]
                h = (v & 0xFFF0) - 65536 if (v & 0xFFF0) >= 32768 else (v & 0xFFF0)
                lst.append((h // 2, v & 15))
            pos += 2 * k
            cells[(sx * 8 + (c >> 3), sy * 8 + (c & 7))] = lst


def cell_of(x, y):
    return ((x + 0x50000) >> 4) & 2047, ((y + 0x40000) >> 4) & 2047


def start_layer(c, z):
    best = None
    for i, (h, f) in enumerate(cells[c]):
        if best is None or abs(h - z) < abs(cells[c][best][0] - z):
            best = i
    return best


s = cell_of(x0, y0)
t = cell_of(x1, y1)
si = start_layer(s, z0)
ti = start_layer(t, z1)
print('zone', zone, 'start', s, cells[s][si], 'target', t, cells[t][ti])
# direction bits: 1 east (+x), 2 west, 4 south (+y), 8 north
dirs = [(1, 0, 1, 2), (-1, 0, 2, 1), (0, 1, 4, 8), (0, -1, 8, 4)]
seen = {(s, si): None}
queue = collections.deque([(s, si)])
reach_best = (abs(s[0] - t[0]) + abs(s[1] - t[1]), (s, si))
while queue:
    cur = queue.popleft()
    c, i = cur
    h, f = cells[c][i]
    for dx, dy, bit, opposite in dirs:
        if not f & bit:
            continue
        n = (c[0] + dx, c[1] + dy)
        if n not in cells:
            continue
        # the layer of the neighbour nearest to this height, within the climb
        j = start_layer(n, h)
        if j is None:
            continue
        nh, nf = cells[n][j]
        if abs(nh - h) > CLIMB or not nf & opposite:
            continue
        if (n, j) in seen:
            continue
        seen[(n, j)] = cur
        queue.append((n, j))
        dist = abs(n[0] - t[0]) + abs(n[1] - t[1])
        if dist < reach_best[0]:
            reach_best = (dist, (n, j))
        if n == t and j == ti:
            queue.clear()
            break
ok = (t, ti) in seen
print('reachable:', ok, 'cells visited', len(seen))
node = (t, ti) if ok else reach_best[1]
path = []
while node is not None:
    path.append(node)
    node = seen[node]
path.reverse()
print('closest approach' if not ok else 'path', len(path), 'cells; ends at', path[-1][0], cells[path[-1][0]][path[-1][1]], 'distance to target (cells)', 0 if ok else reach_best[0])
zx, zy = (int(v) for v in zone.split('_'))
step = max(1, len(path) // 25)
for k in list(range(0, len(path), step)) + [len(path) - 1]:
    (cx, cy), i = path[k]
    print(f'   {(zx - 20) * 32768 + cx * 16 + 8},{(zy - 18) * 32768 + cy * 16 + 8},{cells[(cx, cy)][i][0]}')
