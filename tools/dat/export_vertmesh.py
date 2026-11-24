"""Vertex-animated meshes of effects (VertMeshEmitter: the flying envelope of the mail...) -> assets/fx/vm/<name>.json.

UModel exports a VertMesh as Unreal .3d files: <name>_d.3d (48-byte header: u16 polygons, u16 vertices...; then
16-byte polygons: u16 vertex[3], u8 type, u8 color, u8 uv[3][2], u8 texture, u8 flags) and <name>_a.3d (u16 frames,
u16 frame size, then per frame and vertex a packed int: x 11 bits, y 11 bits, z 10 bits, signed).
Output: texture file, triangles, uvs, frames of positions (Unreal units).

Usage: python export_vertmesh.py <Package> <Mesh> [...]   e.g. LineageEffectMeshes postmail07
"""
import json
import clients
from clients import SYS
import os
import struct
import subprocess
import sys

import ue2

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
CLIENT = clients.CLIENT
TMP = os.path.join(ROOT, 'tools', 'umodel-test', 'vmtmp')


def signed(v, bits):
    return v - (1 << bits) if v & (1 << (bits - 1)) else v


# meshes whose Materials index resolves to a wrong texture in our reader (checked in the client): the real skin
TEXTURE_FIX = {'postmail07': 'sys/LineageEffectsTextures/postmail.png'}


def texture_of(pkg, mesh):
    if mesh in TEXTURE_FIX:
        return TEXTURE_FIX[mesh]
    """The VertMesh's first material (Materials array: count, compact object index) as an exported png."""
    p = ue2.Package(f'{CLIENT}/Animations/{pkg}.ukx')
    for e in p.exports:
        if e.name == mesh:
            props, _ = p.props(e)
            raw = bytes(props.get('Materials') or b'')
            if len(raw) < 2:
                return None
            b0 = raw[1]
            v = b0 & 0x3F
            if b0 & 0x40:
                v |= raw[2] << 6
            path = p.obj_path(-v if b0 & 0x80 else v)
            name = path.split('.')[-1]
            for d in os.listdir(os.path.join(ROOT, 'assets', 'sys')):
                if os.path.exists(os.path.join(ROOT, 'assets', 'sys', d, name + '.png')):
                    return f'sys/{d}/{name}.png'
    return None


def convert(pkg, mesh):
    subprocess.run([os.path.join(ROOT, 'tools', 'umodel', 'umodel_64.exe'), '-game=l2', f'-path={CLIENT}', '-export',
                    f'-out={TMP}', pkg, mesh], capture_output=True, timeout=300)
    base = os.path.join(TMP, pkg, 'VertMesh', mesh)
    d = open(base + '_d.3d', 'rb').read()
    a = open(base + '_a.3d', 'rb').read()
    npoly, nvert = struct.unpack_from('<HH', d, 0)
    tris, uvs = [], []
    for i in range(npoly):
        o = 48 + i * 16
        v = struct.unpack_from('<3H', d, o)
        uv = struct.unpack_from('<6B', d, o + 8)
        tris.append(list(v))
        uvs.append([uv[0] / 255, uv[1] / 255, uv[2] / 255, uv[3] / 255, uv[4] / 255, uv[5] / 255])
    nframes, fsize = struct.unpack_from('<HH', a, 0)
    frames = []
    for f in range(nframes):
        pts = []
        for k in range(nvert):
            p = struct.unpack_from('<I', a, 4 + f * fsize + k * 4)[0]
            x, y, z = signed(p & 0x7FF, 11), signed((p >> 11) & 0x7FF, 11), signed((p >> 22) & 0x3FF, 10)
            pts.append([x, y, z])
        frames.append(pts)
    out = os.path.join(ROOT, 'assets', 'fx', 'vm', mesh.lower() + '.json')
    os.makedirs(os.path.dirname(out), exist_ok=True)
    json.dump({'mesh': mesh, 'texture': texture_of(pkg, mesh), 'tris': tris, 'uvs': uvs, 'frames': frames}, open(out, 'w'))
    print(mesh, npoly, 'polygons', nvert, 'vertices', nframes, 'frames ->', out)


if __name__ == '__main__':
    # python export_vertmesh.py Package mesh [mesh ...]  or  Package.mesh [Package.mesh ...]
    args = sys.argv[1:] or ['LineageEffectMeshes', 'postmail07']
    jobs = [tuple(a.split('.', 1)) for a in args] if all('.' in a for a in args) else [(args[0], m) for m in args[1:]]
    for pkg, m in jobs:
        try:
            convert(pkg, m)
        except Exception as e:
            print('  failed', pkg, m, e)
