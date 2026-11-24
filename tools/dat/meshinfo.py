"""MeshScale and RotOrigin of Unreal Engine 2 skeletal meshes (ULodMesh header), which the engine applies when it draws
a mesh and UModel leaves out of its export."""
import math
import clients
from clients import SYS
import os
import struct

import ue2

CLIENT = clients.CLIENT + '/Animations'
_packages = {}


def header(package, mesh):
    """(scale, yaw in 65536ths) or None."""
    if package not in _packages:
        path = os.path.join(CLIENT, package + '.ukx')
        _packages[package] = ue2.Package(path) if os.path.exists(path) else None
    p = _packages[package]
    if p is None:
        return None
    e = next((x for x in p.exports if x.name.lower() == mesh.lower() and p.class_name(x) == 'SkeletalMesh'), None)
    if e is None:
        return None
    _, r = p.props(e)
    r.take(41)                      # bounding box, bounding sphere
    r.i32(); r.i32()                # version, vertex count
    n = r.idx(); r.take(4 * n)      # packed vertices
    for _ in range(r.idx()):        # textures
        r.idx()
    sx, sy, sz = struct.unpack_from('<3f', r.d, r.p)
    _pitch, yaw, _roll = struct.unpack_from('<3i', r.d, r.p + 24)
    if not (0.01 < sx < 100):
        return None
    return sx, yaw


def root_transform(psk_path):
    """Root node transform for a mesh exported by UModel to raw/<Package>/SkeletalMesh/<name>.psk:
    {'scale': [s, s, s], 'rotation': quaternion about Godot Y}."""
    parts = os.path.normpath(psk_path).split(os.sep)
    try:
        package = parts[parts.index('SkeletalMesh') - 1]
    except ValueError:
        return None
    h = header(package, os.path.splitext(parts[-1])[0])
    if h is None:
        return None
    s, yaw = h
    yaw = ((yaw + 32768) % 65536) - 32768                 # signed
    a = yaw * 2 * math.pi / 65536
    return {'scale': [s, s, s], 'rotation': [0.0, math.sin(a / 2), 0.0, math.cos(a / 2)]}
