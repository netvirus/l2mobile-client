"""Builds assets/npc/*.glb for every NPC of spec/npcmesh.tsv from the UModel export in tools/umodel-test/raw.

Writes assets/npc/index.tsv: npc id -> glb file. Run tools/dat/export_raw.sh first.
"""
import hashlib
import clients
import os
import re
import sys
from concurrent.futures import ProcessPoolExecutor

from PIL import Image

import actorx

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
RAW = os.path.join(ROOT, 'tools', 'umodel-test', ('god_' if clients.IS_GOD else '') + 'raw')
OUT = os.path.join(ROOT, 'assets', 'npc')


def index_files():
    files = {'psk': {}, 'psa': {}, 'png': {}, 'mat': {}}
    for dirpath, _, names in os.walk(RAW):
        pkg = os.path.relpath(dirpath, RAW).split(os.sep)[0].lower()
        for n in names:
            stem, ext = os.path.splitext(n)
            ext = ext[1:].lower()
            if ext in files:
                files[ext].setdefault(stem.lower(), []).append((pkg, os.path.join(dirpath, n)))
    return files


def pick(entries, pkg):
    if not entries:
        return None
    for p, path in entries:
        if p == pkg.lower():
            return path
    return entries[0][1]


_bones_cache = {}


def bone_set(path):
    """Lower-case bone names of a psk (REFSKELT) or psa (BONENAMES)."""
    if path not in _bones_cache:
        c = actorx.chunks(path)
        raw, size, count = c.get('REFSKELT') or c.get('BONENAMES') or (b'', 0, 0)
        _bones_cache[path] = frozenset(raw[i * size:i * size + 64].split(b'\0')[0].decode('latin-1').strip().lower() for i in range(count))
    return _bones_cache[path]


def anim_by_skeleton(mesh, psk, files):
    """Many NPCs share an animation set with another name: take the set with the same skeleton whose name is
    closest to the mesh name."""
    bones = bone_set(psk)
    if not bones:
        return None
    base = re.sub(r'_m\d+.*$', '', mesh.lower())
    best, best_score = None, -1.0
    for name, entries in files['psa'].items():
        for _pkg, path in entries:
            other = bone_set(path)
            if not other:
                continue
            overlap = len(bones & other) / max(len(bones), 1)
            if overlap < 0.95:
                continue
            common = len(os.path.commonprefix([base, name]))
            tokens = len(set(base.split('_')) & set(name.replace('_anim', '').split('_')))
            score = overlap * 10 + tokens * 3 + common * 0.1
            if score > best_score:
                best, best_score = path, score
    return best


def anim_for(mesh, pkg, files):
    base = re.sub(r'_m\d+$', '', mesh.lower())
    for name in (base + '_anim', base + '_ani', base):
        path = pick(files['psa'].get(name), pkg)
        if path:
            return path
    # e.g. a_traderA_MHuman_m00_ev -> a_traderA_MHuman_anim
    base2 = re.sub(r'_m\d+.*$', '', mesh.lower())
    return pick(files['psa'].get(base2 + '_anim'), pkg)


KEEP = re.compile(r'^(wait|run|walk|atk0|atkwait|death|deathwait|sit|sitwait|stand|spatk|cast|magic|picitem|social|rebirth|dash|spwait)', re.I)
TEXCACHE = os.path.join(ROOT, 'tools', 'umodel-test', 'npctex')


_UTX_MATS = None


def utx_mats():
    """Shaders, combiners and the like read straight from the client's texture packages (name -> properties): the UModel export
    of some of them failed (rune_stone_fin, Godard_vertex_F, ...), and their surfaces were drawn white. Cached as JSON."""
    global _UTX_MATS
    if _UTX_MATS is None:
        cache = os.path.join(ROOT, 'tools', 'umodel-test', ('god_' if clients.IS_GOD else '') + 'utx_mats.json')
        if os.path.exists(cache):
            import json
            _UTX_MATS = json.load(open(cache, encoding='utf-8'))
        else:
            import json
            import ue2
            _UTX_MATS = {}
            d = clients.CLIENT + '/Textures'
            for f in sorted(os.listdir(d)):
                if not f.lower().endswith('.utx'):
                    continue
                try:
                    p = ue2.Package(d + '/' + f)
                    for e in p.exports:
                        if p.class_name(e) not in ('Texture', 'Palette', 'Package', 'Class', 'Function', 'Struct', 'Enum', 'Const', 'State', 'TextBuffer', 'Field'):
                            pr, _ = p.props(e)
                            pr = {k: v for k, v in pr.items() if isinstance(v, str)}
                            _UTX_MATS.setdefault(e.name.lower(), pr)
                except Exception:
                    continue
            json.dump(_UTX_MATS, open(cache, 'w', encoding='utf-8'))
    return _UTX_MATS


def resolve(name, pkg, files, depth=0):
    """Texture or material name -> (diffuse png, opacity png or None, alpha is a specular mask);
    follows UModel .mat material files."""
    key = name.lower()
    png = pick(files['png'].get(key), pkg)
    if png:
        return png, None, key.endswith('_sp')
    mat = pick(files['mat'].get(key), pkg)
    if not mat and depth == 0:
        # Npcgrp names a texture the package keeps under a variant: the shader / the original (dark_horror_t00 ->
        # _ori.png, _000.mat, _op.mat), a lettered part (agathion_happy_t00 -> t00a), an "_tr" naming
        # (e_traderB_FDwarf_tr_m00_t00_b00 -> e_traderB_FDwarf_m00_t00_b00), without the first word
        # (agathion_tow_t00 -> tow_t00)
        for alt in alternates(key, files):
            r = resolve(alt, pkg, files, 1)
            if r[0]:
                return r
    if not mat and depth <= 8:
        # not exported by UModel: the shader / combiner chain of the package itself
        props = utx_mats().get(key)
        if props:
            for k in ('Diffuse', 'Material', 'Texture', 'Material1', 'Material2', 'Specular'):
                ref = props.get(k)
                if ref:
                    r = resolve(ref.split('.')[-1], pkg, files, depth + 1)
                    if r[0]:
                        opacity = None
                        if props.get('Opacity'):
                            opacity = resolve(props['Opacity'].split('.')[-1], pkg, files, depth + 1)[0]
                        return r[0], opacity or r[1], r[2] and not opacity
        return None, None, False
    if not mat or depth > 4:
        return None, None, False
    fields = {}
    for line in open(mat, encoding='latin-1'):
        if '=' in line:
            k, v = line.strip().split('=', 1)
            fields[k.strip()] = v.strip()
    diffuse, spec = None, False
    for k in ('Diffuse', 'Material', 'Texture', 'Material1', 'Specular'):
        if fields.get(k):
            diffuse, _, spec = resolve(fields[k], pkg, files, depth + 1)
            if diffuse:
                break
    # A shader whose specular (mask) is the diffuse texture keeps the specular strength in the alpha channel.
    for k in ('Specular', 'SpecularityMask'):
        if fields.get(k) and fields.get(k) in (fields.get('Diffuse'), ):
            spec = True
    opacity = None
    if fields.get('Opacity'):
        opacity, _, _ = resolve(fields['Opacity'], pkg, files, depth + 1)
        spec = False
    return diffuse, opacity, spec


_SUFFIXES = ('_ori', '', '_000', '_sh', '_op', 'a', 'aa', '_d', '_sp', '_mk', '_ssq')


def alternates(key, files):
    keys = [key]
    if '_tr_' in key:
        keys.append(key.replace('_tr_', '_'))
    if '_' in key:
        keys.append(key.split('_', 1)[1])
    for k in keys:
        for suf in _SUFFIXES:
            c = k + suf
            if c != key and (c in files['png'] or c in files['mat']):
                yield c


def prepare(diffuse, opacity, spec_alpha=False):
    """Final texture for the glb: at most 512 px, JPEG without alpha or PNG with an alpha mask."""
    os.makedirs(TEXCACHE, exist_ok=True)
    tag = hashlib.md5(f'{diffuse}|{opacity}|{spec_alpha}'.encode()).hexdigest()[:12]
    im = Image.open(diffuse).convert('RGBA')
    if spec_alpha:
        im.putalpha(255)
    if opacity:
        op = Image.open(opacity)
        a = op.split()[3] if op.mode == 'RGBA' and op.split()[3].getextrema()[0] < 255 else op.convert('L')
        im.putalpha(a.resize(im.size))
    if max(im.size) > 512:
        f = 512 / max(im.size)
        im = im.resize((max(1, int(im.width * f)), max(1, int(im.height * f))), Image.LANCZOS)
    alpha = im.split()[3].getextrema()[0] < 128
    if alpha:
        path = os.path.join(TEXCACHE, tag + '.png')
        if not os.path.exists(path):
            im.save(path, optimize=True)
    else:
        path = os.path.join(TEXCACHE, tag + '.jpg')
        if not os.path.exists(path):
            im.convert('RGB').save(path, quality=85)
    return path, alpha


_slot_cache = {}


def fill_slots(psk, mesh, texs, tex_paths, files, extra=()):
    """Npcgrp names fewer textures than the mesh has materials (skeleton_knight: t00 for two slots), or names one that
    is not there: the empty slots get the psk material's own texture, else the next texture of the named one
    (t00 -> t01), else the texture after the mesh's name (x_m00 -> x_t0N)."""
    import actorx
    if psk not in _slot_cache:
        try:
            _slot_cache[psk] = actorx.read_psk(psk)['materials']
        except Exception:
            _slot_cache[psk] = []
    mats = _slot_cache[psk]
    out = list(tex_paths) + [None] * max(0, len(mats) - len(tex_paths))
    pkgs = [t.split('.', 1)[0] for t in texs if '.' in t] or ['']
    for i in range(len(out)):
        if out[i] and out[i][0]:
            continue
        cands = []
        # the second texture list of the record (br_aga_dancingchild: luckyboy, then luckygirl)
        j = i - len(texs)
        if 0 <= j < len(extra):
            cands.append(extra[j].split('.')[-1])
        # an NPC made of two (a_oldman_child: the old man's four textures, then the child's)
        if texs and '_old_people_' in texs[0].lower() and 'child' in mesh.lower() and i >= len(texs):
            cands.append(texs[i % len(texs)].split('.')[-1].replace('_old_people_', '_child_people_'))
        if i < len(mats) and not re.match(r'^material_\d+$', mats[i], re.I):
            cands.append(mats[i])
        if texs:
            base = texs[0].split('.')[-1]
            m = re.search(r't(\d\d)(?!.*t\d\d)', base)
            if m:
                cands.append(base[:m.start()] + f't{int(m.group(1)) + i:02d}' + base[m.end():])
        m = re.search(r'_m(\d\d)', mesh)
        if m:
            cands.append(mesh[:m.start()] + f'_t{i:02d}' + mesh[m.end():])
            cands.append(mesh[:m.start()] + f'_t{int(m.group(1)) + i:02d}' + mesh[m.end():])
        for c in cands:
            r = resolve(c, pkgs[0], files)
            if r[0]:
                out[i] = r
                break
    # a texture the client does not have (orb_of_kaizer_t00, ice_sculpture_c_t01): the model's nearest texture rather
    # than a white part
    found = [o for o in out if o and o[0]]
    if found:
        for i in range(len(out)):
            if not (out[i] and out[i][0]):
                prev = [o for o in out[:i] if o and o[0]]
                out[i] = prev[-1] if prev else found[0]
    return out


def job(args):
    key, psk, psa, textures, out = args
    if os.path.exists(out) and not os.environ.get('L2_FORCE'):
        return key, out, None
    try:
        final, alpha = [], []
        for t in textures:
            if t and t[0]:
                path, has_alpha = prepare(*t)
                final.append(path)
                if has_alpha:
                    alpha.append(path)
            else:
                final.append(None)
        import math
        import meshinfo
        root = meshinfo.root_transform(psk) or {'rotation': [0.0, -math.sqrt(0.5), 0.0, math.sqrt(0.5)]}
        actorx.build(psk, psa, final, out, alpha, keep_anims=KEEP.match, root=root)
        return key, out, None
    except Exception as e:  # report and continue
        return key, None, f'{e.__class__.__name__}: {e}'


def main():
    files = index_files()
    os.makedirs(OUT, exist_ok=True)
    rows = [l.rstrip('\n').split('\t') for l in open(os.path.join(ROOT, 'spec', 'npcmesh.tsv'), encoding='utf-8')]
    jobs, npc_key, missing = {}, {}, 0
    for npc_id, _cls, mesh, tex1, tex2 in rows:
        if not mesh:
            continue
        pkg, name = mesh.split('.', 1)
        psk = pick(files['psk'].get(name.lower()), pkg)
        if not psk:
            missing += 1
            continue
        texs = [t for t in (tex1 or tex2).split(',') if t]
        extra = [t for t in tex2.split(',') if t] if tex1 else []
        tex_paths = []
        for t in texs:
            tp, tn = t.split('.', 1) if '.' in t else ('', t)
            tex_paths.append(resolve(tn.split('.')[-1], tp, files))
        tex_paths = fill_slots(psk, name, texs, tex_paths, files, extra)
        psa = anim_for(name, pkg, files) or anim_by_skeleton(name, psk, files)
        digest = hashlib.md5(('|'.join([psk, psa or ''] + [str(p) for p in tex_paths])).encode()).hexdigest()[:8]
        key = f'{name}_{digest}'
        jobs[key] = (key, psk, psa, tex_paths, os.path.join(OUT, key + '.glb'))
        npc_key[npc_id] = key
    print(f'{len(npc_key)} npcs, {len(jobs)} models, {missing} without a mesh file')
    done, errors = {}, 0
    workers = int(sys.argv[1]) if len(sys.argv) > 1 else max(2, (os.cpu_count() or 4) - 2)
    with ProcessPoolExecutor(workers) as pool:
        for i, (key, out, err) in enumerate(pool.map(job, jobs.values(), chunksize=4)):
            if out:
                done[key] = os.path.basename(out)
            else:
                errors += 1
                print('  fail', key, err)
            if i % 200 == 0:
                print(f'  {i}/{len(jobs)}', flush=True)
    with open(os.path.join(OUT, 'index.tsv'), 'w', encoding='utf-8', newline='\n') as f:
        for npc_id, key in sorted(npc_key.items(), key=lambda kv: int(kv[0])):
            if key in done:
                f.write(f'{npc_id}\t{done[key]}\n')
    print(f'built {len(done)} models, {errors} errors')


if __name__ == '__main__':
    main()
