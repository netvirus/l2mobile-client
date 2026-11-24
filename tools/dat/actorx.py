"""ActorX (PSK mesh + PSA animations, as exported by UModel) to binary glTF (.glb) for Godot.

Coordinates: Unreal (x, y, z), left-handed Z-up, 1 unit = 1 L2 unit  ->  glTF (x, z, y) / 16, the same mapping the client
uses for the world (1 Godot unit = 16 L2 units).
"""
import json
import os
import math
import struct

import numpy as np

SCALE = 1.0 / 16.0


def chunks(path):
    d = open(path, 'rb').read()
    p = 0
    out = {}
    while p + 32 <= len(d):
        cid = d[p:p + 20].split(b'\0')[0].decode('latin-1')
        _flags, size, count = struct.unpack_from('<3i', d, p + 20)
        p += 32
        out[cid] = (d[p:p + size * count], size, count)
        p += size * count
    return out


# UModel writes ActorX files (psk, pskx, psa) mirrored in Y (the ActorX convention); the game data is not. Reading
# undoes the mirror: y -> -y for points and translations, (x, y, z, w) -> (-x, y, -z, w) for rotations.
UNMIRROR = True


def unmirror_points(p):
    p = np.array(p, dtype=np.float64)
    if UNMIRROR:
        p[..., 1] = -p[..., 1]
    return p


def unmirror_quats(q):
    q = np.array(q, dtype=np.float64)
    if UNMIRROR:
        q[..., 0] = -q[..., 0]
        q[..., 2] = -q[..., 2]
    return q


def read_psk(path):
    c = chunks(path)
    pts = unmirror_points(np.frombuffer(c['PNTS0000'][0], dtype='<f4').reshape(-1, 3))
    vbuf, vsize, vcount = c['VTXW0000']
    big_points = len(pts) > 65536
    wedges = []
    for i in range(vcount):
        o = i * vsize
        point = struct.unpack_from('<I' if big_points else '<H', vbuf, o)[0]
        u, v = struct.unpack_from('<2f', vbuf, o + 4)
        mat = vbuf[o + 12]
        wedges.append((point, u, v, mat))
    faces = []
    if 'FACE3200' in c:
        fbuf, fsize, fcount = c['FACE3200']
        for i in range(fcount):
            w = struct.unpack_from('<3I', fbuf, i * fsize)
            faces.append((w, fbuf[i * fsize + 12]))
    else:
        fbuf, fsize, fcount = c['FACE0000']
        for i in range(fcount):
            w = struct.unpack_from('<3H', fbuf, i * fsize)
            faces.append((w, fbuf[i * fsize + 6]))
    mats = []
    mbuf, msize, mcount = c.get('MATT0000', (b'', 0, 0))
    for i in range(mcount):
        mats.append(mbuf[i * msize:i * msize + 64].split(b'\0')[0].decode('latin-1'))
    bones = []
    bbuf, bsize, bcount = c.get('REFSKELT', (b'', 0, 0))
    for i in range(bcount):
        o = i * bsize
        name = bbuf[o:o + 64].split(b'\0')[0].decode('latin-1').strip()
        _flags, _children, parent = struct.unpack_from('<3i', bbuf, o + 64)
        q = tuple(unmirror_quats(struct.unpack_from('<4f', bbuf, o + 76)))
        t = tuple(unmirror_points(struct.unpack_from('<3f', bbuf, o + 92)))
        bones.append({'name': name, 'parent': parent if i else -1, 'q': q, 't': t})
    weights = []
    wbuf, wsize, wcount = c.get('RAWWEIGHTS', (b'', 0, 0))
    for i in range(wcount):
        w, point, bone = struct.unpack_from('<f2i', wbuf, i * wsize)
        weights.append((point, bone, w))
    return {'points': pts, 'wedges': wedges, 'faces': faces, 'materials': mats, 'bones': bones, 'weights': weights}


def read_psa(path):
    c = chunks(path)
    nbuf, nsize, ncount = c['BONENAMES']
    names = [nbuf[i * nsize:i * nsize + 64].split(b'\0')[0].decode('latin-1').strip() for i in range(ncount)]
    ibuf, isize, icount = c['ANIMINFO']
    kbuf = c['ANIMKEYS'][0]
    keys = np.frombuffer(kbuf, dtype='<f4').reshape(-1, 8).copy()  # pos3 quat4 time
    keys[:, 0:3] = unmirror_points(keys[:, 0:3])
    keys[:, 3:7] = unmirror_quats(keys[:, 3:7])
    anims = []
    for i in range(icount):
        o = i * isize
        name = ibuf[o:o + 64].split(b'\0')[0].decode('latin-1')
        total_bones = struct.unpack_from('<i', ibuf, o + 128)[0]
        # AnimInfoBinary: name 64, group 64, TotalBones, RootInclude, KeyCompressionStyle, KeyQuotum, KeyReduction,
        # TrackTime (frames), AnimRate (frames per second), StartBone, FirstRawFrame, NumRawFrames
        track_time, rate = struct.unpack_from('<2f', ibuf, o + 148)
        first, frames = struct.unpack_from('<2i', ibuf, o + 160)
        k = keys[first * total_bones:(first + frames) * total_bones].reshape(frames, total_bones, 8)
        anims.append({'name': name, 'rate': rate or 30.0, 'keys': k})
    return names, anims


# --- coordinate conversion -------------------------------------------------------------------------------------------

def conv_pos(p):
    p = np.asarray(p, dtype=np.float64)
    return np.stack([p[..., 0], p[..., 2], p[..., 1]], axis=-1) * SCALE


def conv_quat(q, conjugate):
    """ActorX quaternion (x, y, z, w) -> glTF (x, y, z, w) under the y<->z mirror."""
    q = np.asarray(q, dtype=np.float64)
    x, y, z, w = q[..., 0], q[..., 1], q[..., 2], q[..., 3]
    if conjugate:
        x, y, z = -x, -y, -z
    out = np.stack([-x, -z, -y, w], axis=-1)
    norm = np.linalg.norm(out, axis=-1, keepdims=True)
    out = np.where(norm > 1e-8, out / np.where(norm > 1e-8, norm, 1), np.array([0.0, 0.0, 0.0, 1.0]))
    return out


def quat_mul(a, b):
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return (aw * bx + ax * bw + ay * bz - az * by, aw * by - ax * bz + ay * bw + az * bx,
            aw * bz + ax * by - ay * bx + az * bw, aw * bw - ax * bx - ay * by - az * bz)


def quat_rot(q, v):
    qv = (v[0], v[1], v[2], 0.0)
    qc = (-q[0], -q[1], -q[2], q[3])
    r = quat_mul(quat_mul(q, qv), qc)
    return np.array(r[:3])


def quat_matrix(q):
    x, y, z, w = q
    return np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
                     [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
                     [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])


def bone_locals(bones, conj_root, conj_child):
    out = []
    for i, b in enumerate(bones):
        q = conv_quat(b['q'], conj_root if i == 0 else conj_child)
        out.append((conv_pos(b['t']), q))
    return out


def world_matrices(bones, locals_):
    mats = []
    for i, b in enumerate(bones):
        t, q = locals_[i]
        m = np.eye(4)
        m[:3, :3] = quat_matrix(q)
        m[:3, 3] = t
        mats.append(m if b['parent'] < 0 else mats[b['parent']] @ m)
    return mats


def pick_convention(psk):
    """Finds the quaternion convention under which vertices sit closest to the bones that move them."""
    pts = conv_pos(psk['points'])
    best = None
    for conj_root in (False, True):
        for conj_child in (False, True):
            mats = world_matrices(psk['bones'], bone_locals(psk['bones'], conj_root, conj_child))
            err = 0.0
            for point, bone, w in psk['weights'][::7]:
                err += w * np.linalg.norm(pts[point] - mats[bone][:3, 3])
            if best is None or err < best[0]:
                best = (err, conj_root, conj_child)
    return best[1], best[2]


# --- glTF writer -----------------------------------------------------------------------------------------------------

class Glb:
    def __init__(self):
        self.bin = bytearray()
        self.g = {'asset': {'version': '2.0', 'generator': 'L2Mobile actorx.py'}, 'buffers': [], 'bufferViews': [],
                  'accessors': [], 'meshes': [], 'nodes': [], 'scenes': [{'nodes': []}], 'scene': 0}

    def view(self, data, target=None):
        while len(self.bin) % 4:
            self.bin.append(0)
        v = {'buffer': 0, 'byteOffset': len(self.bin), 'byteLength': len(data)}
        if target:
            v['target'] = target
        self.bin += data
        self.g['bufferViews'].append(v)
        return len(self.g['bufferViews']) - 1

    def accessor(self, arr, ctype, atype, target=None, minmax=False):
        arr = np.ascontiguousarray(arr)
        view = self.view(arr.tobytes(), target)
        a = {'bufferView': view, 'componentType': ctype, 'count': int(arr.shape[0]), 'type': atype}
        if minmax:
            a['min'] = arr.min(axis=0).tolist() if arr.ndim > 1 else [float(arr.min())]
            a['max'] = arr.max(axis=0).tolist() if arr.ndim > 1 else [float(arr.max())]
        self.g['accessors'].append(a)
        return len(self.g['accessors']) - 1

    def image(self, data, mime='image/png'):
        view = self.view(data)
        self.g.setdefault('images', []).append({'bufferView': view, 'mimeType': mime})
        self.g.setdefault('samplers', [{'magFilter': 9729, 'minFilter': 9987}])
        self.g.setdefault('textures', []).append({'source': len(self.g['images']) - 1, 'sampler': 0})
        return len(self.g['textures']) - 1

    def save(self, path):
        self.g['buffers'] = [{'byteLength': len(self.bin)}]
        js = json.dumps(self.g, separators=(',', ':')).encode()
        js += b' ' * (-len(js) % 4)
        while len(self.bin) % 4:
            self.bin.append(0)
        total = 12 + 8 + len(js) + 8 + len(self.bin)
        with open(path, 'wb') as f:
            f.write(struct.pack('<3I', 0x46546C67, 2, total))
            f.write(struct.pack('<2I', len(js), 0x4E4F534A) + js)
            f.write(struct.pack('<2I', len(self.bin), 0x004E4942) + bytes(self.bin))


def merge_psk(paths):
    """Several skeletal parts sharing one skeleton (a character's face, hair, body...) -> one mesh.
    The skeleton and bind pose are the upper body's; every other part is moved to that bind pose (`retarget`), since
    the parts are exported with different bind poses. Bip01 bones are shared by name; a part's own bones (Bone01,
    ponytails) are kept apart per part. Material indices: part k's materials follow the parts before it."""
    loaded = [read_psk(path) for path in paths]
    first = next((i for i in range(len(loaded)) if os.path.basename(paths[i]).lower().endswith('_u.psk')),
                 max(range(len(loaded)), key=lambda i: len(loaded[i]['bones'])))
    base_bones = [dict(b) for b in loaded[first]['bones']]
    index = {b['name'].lower(): k for k, b in enumerate(base_bones)}
    fallback = next((index[n] for n in ('bip01_head', 'bip01 head') if n in index), 0)
    maps = [map_bones(p, index, fallback) for p in loaded]
    remaps = [m[0] for m in maps]
    for i, p in enumerate(loaded):
        if i != first:
            retarget(p, base_bones, maps[i][0], maps[i][1])
            remaps[i] = head_rigid(p, remaps[i], index)
    base = {'points': np.zeros((0, 3)), 'wedges': [], 'faces': [], 'weights': [], 'materials': [], 'bones': base_bones,
            'mat_counts': []}
    for p, remap in zip(loaded, remaps):
        point_off = len(base['points'])
        wedge_off = len(base['wedges'])
        mat_off = sum(base['mat_counts'])
        base['points'] = np.concatenate([base['points'], p['points']])
        base['wedges'] += [(pt + point_off, u, v, m + mat_off) for pt, u, v, m in p['wedges']]
        base['faces'] += [((a + wedge_off, b + wedge_off, c + wedge_off), m + mat_off) for (a, b, c), m in p['faces']]
        base['weights'] += [(pt + point_off, remap[bone], w) for pt, bone, w in p['weights']]
        base['mat_counts'].append(max([m for _, m in p['faces']], default=0) + 1)
    return base


def build(psk_path, psa_path, textures, out_path, alpha_textures=(), keep_anims=None, material_names=None, part_names=None, root=None):
    """textures: list of PNG paths (or None) by material index. psk_path may be a merged psk dict."""
    psk = psk_path if isinstance(psk_path, dict) else read_psk(psk_path)
    static = not psk['bones']
    conj_root, conj_child = (False, True) if static else pick_convention(psk)
    bones = psk['bones']
    locals_ = bone_locals(bones, conj_root, conj_child)
    worlds = world_matrices(bones, locals_)
    pts = conv_pos(psk['points']).astype(np.float32)

    # Up to 4 strongest weights per point.
    per_point = [[] for _ in range(len(pts))]
    for point, bone, w in psk['weights']:
        per_point[point].append((w, bone))
    joints = np.zeros((len(pts), 4), dtype=np.uint16)
    wts = np.zeros((len(pts), 4), dtype=np.float32)
    for i, lst in enumerate(per_point):
        lst.sort(reverse=True)
        lst = lst[:4] or [(1.0, 0)]
        s = sum(w for w, _ in lst) or 1.0
        for j, (w, b) in enumerate(lst):
            joints[i, j] = b
            wts[i, j] = w / s

    wedges = psk['wedges']
    pos = np.array([pts[w[0]] for w in wedges], dtype=np.float32)
    uv = np.array([(w[1], w[2]) for w in wedges], dtype=np.float32)
    jn = np.array([joints[w[0]] for w in wedges], dtype=np.uint16)
    wt = np.array([wts[w[0]] for w in wedges], dtype=np.float32)

    # Normals per wedge from faces (the mirror flips winding, so faces are emitted reversed).
    normals = np.zeros_like(pos)
    by_mat = {}
    for (a, b, c), mat in psk['faces']:
        tri = (a, c, b)
        n = np.cross(pos[tri[1]] - pos[tri[0]], pos[tri[2]] - pos[tri[0]])
        for k in tri:
            normals[k] += n
        by_mat.setdefault(mat, []).extend(tri)
    nl = np.linalg.norm(normals, axis=1, keepdims=True)
    normals = (normals / np.where(nl == 0, 1, nl)).astype(np.float32)

    g = Glb()
    acc_pos = g.accessor(pos, 5126, 'VEC3', 34962, minmax=True)
    acc_nrm = g.accessor(normals, 5126, 'VEC3', 34962)
    acc_uv = g.accessor(uv, 5126, 'VEC2', 34962)
    attrs = {'POSITION': acc_pos, 'NORMAL': acc_nrm, 'TEXCOORD_0': acc_uv}
    if not static:
        attrs['JOINTS_0'] = g.accessor(jn, 5123, 'VEC4', 34962)
        attrs['WEIGHTS_0'] = g.accessor(wt, 5126, 'VEC4', 34962)
    materials = []
    prims = []
    for mat in sorted(by_mat):
        idx = np.array(by_mat[mat], dtype=np.uint32)
        m = {'name': material_names[mat] if material_names and mat < len(material_names) else f'mat{mat}', 'pbrMetallicRoughness': {'metallicFactor': 0.0, 'roughnessFactor': 1.0},
             'doubleSided': True}
        tex = textures[mat] if mat < len(textures) else None
        if tex:
            mime = 'image/jpeg' if tex.lower().endswith('.jpg') else 'image/png'
            m['pbrMetallicRoughness']['baseColorTexture'] = {'index': g.image(open(tex, 'rb').read(), mime)}
            if tex in alpha_textures:
                m['alphaMode'] = 'MASK'
                m['alphaCutoff'] = 0.5
        materials.append(m)
        prims.append({'attributes': dict(attrs),
                      'indices': g.accessor(idx, 5125, 'SCALAR', 34963), 'material': len(materials) - 1})
    g.g['materials'] = materials
    mesh_nodes = []
    if part_names and not static:
        # one mesh per part (material ranges of merge_psk), so the client can hide a part and put armor in its place
        ranges, start = [], 0
        for count in psk['mat_counts']:
            ranges.append(range(start, start + count))
            start += count
        mats_sorted = sorted(by_mat)
        for name, rng in zip(part_names, ranges):
            part_prims = [prims[i] for i, m in enumerate(mats_sorted) if m in rng]
            if part_prims:
                g.g['meshes'].append({'name': name, 'primitives': part_prims})
                mesh_nodes.append(name)
    else:
        g.g['meshes'].append({'name': 'mesh', 'primitives': prims})
        mesh_nodes.append('mesh')

    nodes = g.g['nodes']
    if static:
        nodes.append({'name': 'model', 'mesh': 0})
        g.g['scenes'][0]['nodes'] = [0]
        g.save(out_path)
        return {'static': True, 'materials': len(by_mat)}
    # Nodes: 0 = root, 1..k = skinned meshes, then the bones (first bone = skeleton root).
    k = len(mesh_nodes)
    bone0 = 1 + k
    model_node = {'name': 'model', 'children': list(range(1, k + 1)) + [bone0]}
    if root:
        model_node.update(root)     # the mesh's MeshScale and RotOrigin (meshinfo.py)
    nodes.append(model_node)
    for i, name in enumerate(mesh_nodes):
        nodes.append({'name': name, 'mesh': i, 'skin': 0})
    for i, b in enumerate(bones):
        t, q = locals_[i]
        nodes.append({'name': b['name'], 'translation': t.tolist(), 'rotation': q.tolist()})
    for i, b in enumerate(bones):
        if b['parent'] >= 0:
            nodes[bone0 + b['parent']].setdefault('children', []).append(bone0 + i)
    inv = np.array([np.linalg.inv(m).T.reshape(-1) for m in worlds], dtype=np.float32)
    g.g['skins'] = [{'joints': [bone0 + i for i in range(len(bones))], 'skeleton': bone0,
                     'inverseBindMatrices': g.accessor(inv, 5126, 'MAT4')}]
    g.g['scenes'][0]['nodes'] = [0]

    if psa_path:
        names, anims = read_psa(psa_path)
        index = {b['name'].lower(): i for i, b in enumerate(bones)}
        out = []
        for a in anims:
            if keep_anims and not keep_anims(a['name']):
                continue
            k = a['keys']
            frames = k.shape[0]
            times = (np.arange(frames, dtype=np.float32) / a['rate']).astype(np.float32)
            acc_t = g.accessor(times, 5126, 'SCALAR', minmax=True)
            acc_t1 = None
            samplers, channels = [], []

            def track(values, path, node, quat):
                nonlocal acc_t1
                const = np.abs(values - values[0]).max() < (1e-4 if quat else 1e-3)
                if const:
                    values = values[:1]
                    if acc_t1 is None:
                        acc_t1 = g.accessor(np.zeros(1, dtype=np.float32), 5126, 'SCALAR', minmax=True)
                if quat:
                    out = g.accessor(np.round(np.clip(values, -1, 1) * 32767).astype(np.int16), 5122, 'VEC4')
                    g.g['accessors'][out]['normalized'] = True
                else:
                    out = g.accessor(values.astype(np.float32), 5126, 'VEC3')
                samplers.append({'input': acc_t1 if const else acc_t, 'output': out, 'interpolation': 'LINEAR'})
                channels.append({'sampler': len(samplers) - 1, 'target': {'node': node, 'path': path}})

            for bi, name in enumerate(names):
                node = index.get(name.lower())
                if node is None:
                    continue
                conj = conj_root if node == 0 else conj_child
                tr = conv_pos(k[:, bi, 0:3])
                rq = conv_quat(k[:, bi, 3:7], conj)
                for f in range(1, len(rq)):  # neighbouring keys in the same hemisphere: interpolate the short way
                    if np.dot(rq[f], rq[f - 1]) < 0:
                        rq[f] = -rq[f]
                track(tr, 'translation', bone0 + node, False)
                track(rq, 'rotation', bone0 + node, True)
            out.append({'name': a['name'], 'samplers': samplers, 'channels': channels})
        g.g['animations'] = out
    g.save(out_path)
    return {'convention': (conj_root, conj_child), 'bones': len(bones), 'materials': len(by_mat),
            'animations': [a['name'] for a in g.g.get('animations', [])]}


if __name__ == '__main__':
    import sys
    print(build(sys.argv[1], sys.argv[2] if len(sys.argv) > 2 and sys.argv[2] != '-' else None,
                sys.argv[4:], sys.argv[3]))


def build_part(base_bones, psk_path, texture, out_path, alpha=False, fallback_bones=('bip01_spine2', 'bip01 spine2', 'bip01_spine1', 'bip01_spine'), ref_psk=None):
    """One armor part on the skeleton of a base body (same bones, same order), so the client can attach its mesh to the
    body's Skeleton3D. Weights are remapped by bone name."""
    part = read_psk(psk_path)
    index = {b['name'].lower(): i for i, b in enumerate(base_bones)}
    # bones of the part that the body lacks (cloak: mantle_pin, mantle_up) hang on the upper back
    fallback = next((index[n] for n in fallback_bones if n in index), 0)
    remap, anchor = map_bones(part, index, fallback)
    head = next((index[n] for n in ('bip01_head', 'bip01 head') if n in index), None)
    ref_bip = ref_psk and any(b['name'].lower().startswith('bip01') for b in read_psk(ref_psk)['bones'])
    if head is not None and ref_bip and not any(b['name'].lower().startswith('bip01') for b in part['bones']):
        # a mesh on its own small skeleton (the accessory back hair m008 / m009: Hair01..) is modelled in the same
        # space as the race's other hair: move it as the reference hair part (its skeleton, all points on its root)
        ref = read_psk(ref_psk)
        # the bone carrying most of the reference hair (the root for most races, the head for some)
        counts = {}
        for _, bone, w in ref['weights']:
            counts[bone] = counts.get(bone, 0) + w
        root = max(counts, key=counts.get) if counts else 0
        own = part
        part = dict(ref)
        part['points'] = own['points']
        part['wedges'], part['faces'] = own['wedges'], own['faces']
        part['weights'] = [(i, root, 1.0) for i in range(len(own['points']))]
        remap, anchor = map_bones(part, index, fallback)
        retarget(part, base_bones, remap, anchor)
        remap = head_rigid(part, remap, index)
    elif head is not None and not any(b['name'].lower().startswith('bip01') for b in part['bones']):
        remap = [head] * len(part['bones'])
    else:
        retarget(part, base_bones, remap, anchor)
        remap = head_rigid(part, remap, index)
    part['weights'] = [(pt, remap[bone], w) for pt, bone, w in part['weights']]
    part['bones'] = [dict(b) for b in base_bones]
    mats = max([m for _, m in part['faces']], default=0) + 1
    build(part, None, [texture] * mats, out_path, [texture] if alpha and texture else ())


def build_static_from_psk(psk_path, textures, out_path, alpha_textures=()):
    """A skinned mesh (a weapon) frozen in its bind pose as a static mesh."""
    p = read_psk(psk_path)
    p['bones'], p['weights'] = [], []
    build(p, None, textures, out_path, alpha_textures)


def build_head_static(psk_path, textures, out_path, alpha_textures=(), bone='bip01_head'):
    """A hair style or face as a static mesh in the head bone's space (its own skeleton's bind pose), to be attached
    to the head bone: its own small bones (ponytails, braids) never mix with the body's."""
    p = read_psk(psk_path)
    conj_root, conj_child = pick_convention(p)
    mats = world_matrices(p['bones'], bone_locals(p['bones'], conj_root, conj_child))
    names = [b['name'].lower().replace(' ', '_') for b in p['bones']]
    hi = names.index(bone) if bone in names else 0
    inv = np.linalg.inv(mats[hi])
    pts = conv_pos(p['points'])
    pts = (inv[:3, :3] @ pts.T).T + inv[:3, 3]
    # back to ActorX space for build(): conv_pos is (x, z, y) / 16
    raw = np.stack([pts[:, 0], pts[:, 2], pts[:, 1]], axis=1) * 16
    p['points'] = raw
    p['bones'], p['weights'] = [], []
    build(p, None, textures, out_path, alpha_textures)


def head_rigid(part, remap, index):
    """Faces and hair of the client are not skinned: every vertex is on the root bone and the engine carries the
    mesh with the head. After the retarget (positions in the body's bind pose) bind such a part to the head bone, so
    it follows the head's animation (bows, looks)."""
    bones = {b for _, b, w in part['weights'] if w > 0}
    head = next((index[n] for n in ('bip01_head', 'bip01 head') if n in index), None)
    if head is None or len(bones) != 1 or part['bones'][next(iter(bones))]['name'].lower() != 'bip01':
        return remap
    root = next(iter(bones))
    return [head if i == root else r for i, r in enumerate(remap)]


def map_bones(part, index, fallback):
    """remap: part bone -> base bone; anchor: part bone whose pose carries it (itself for Bip01 bones, else the
    nearest Bip01 ancestor in the part, so a part's own bones ride rigidly on it)."""
    remap, anchor = [], []
    for i, b in enumerate(part['bones']):
        j, seen = i, 0
        while j >= 0 and seen < 64:
            name = part['bones'][j]['name'].lower()
            if name.startswith('bip01') and name in index:
                break
            j = part['bones'][j]['parent'] if j > 0 else -1
            seen += 1
        if j >= 0 and seen < 64:
            remap.append(index[part['bones'][j]['name'].lower()])
            anchor.append(j)
        else:
            remap.append(fallback)
            fb = next((k for k, x in enumerate(part['bones']) if x['name'].lower() in index and index[x['name'].lower()] == fallback), None)
            anchor.append(fb if fb is not None else i)
    return remap, anchor


def retarget(part, base_bones, remap, anchor=None):
    """Moves a part's vertices from its own bind pose to the bind pose of base_bones (linear blend skinning with the
    part's weights; a bone without its own place in base_bones rides on its anchor bone)."""
    anchor = anchor or list(range(len(part['bones'])))
    cr, cc = pick_convention(part)
    mp = world_matrices(part['bones'], bone_locals(part['bones'], cr, cc))
    mb = world_matrices(base_bones, bone_locals(base_bones, cr, cc))
    xf = [mb[remap[i]] @ np.linalg.inv(mp[anchor[i]]) for i in range(len(part['bones']))]
    pts = conv_pos(part['points'])
    hom = np.concatenate([pts, np.ones((len(pts), 1))], axis=1)
    out = np.zeros_like(pts)
    total = np.zeros(len(pts))
    for point, bone, w in part['weights']:
        out[point] += w * (xf[bone] @ hom[point])[:3]
        total[point] += w
    keep = total > 1e-6
    out[keep] /= total[keep, None]
    out[~keep] = pts[~keep]
    part['points'] = np.stack([out[:, 0], out[:, 2], out[:, 1]], axis=1) * 16
