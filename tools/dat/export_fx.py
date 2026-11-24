"""Particle effects of the HF client (LineageEffect.u: Emitter classes with SpriteEmitter / MeshEmitter) to
assets/fx/<class>.json for the mobile client's FxPlayer, plus their meshes (assets/static/<Package>/<Name>.glb).

Usage: python export_fx.py [class ...]   (default: abnormal states, shots, potions, scroll of escape)
Units stay Unreal units; the client divides by 16.
"""
import json
import clients
from clients import SYS
import os
import subprocess
import sys

import build_npcs
import build_static
import ue2

ROOT = build_npcs.ROOT
OUT = os.path.join(ROOT, 'assets', 'fx')
CLIENT = clients.CLIENT

FIELDS = ['Name', 'Texture', 'StaticMesh', 'MaxParticles', 'RespawnDeadParticles', 'InitialParticlesPerSecond',
          'ParticlesPerSecond', 'AutomaticInitialSpawning', 'LifetimeRange', 'InitialDelayRange', 'StartLocationOffset',
          'StartLocationRange', 'StartLocationShape', 'SphereRadiusRange', 'StartLocationPolarRange',
          'StartVelocityRange', 'StartVelocityRadialRange', 'Acceleration', 'VelocityLossRange', 'StartSizeRange',
          'UniformSize', 'UseSizeScale', 'UseRegularSizeScale', 'SizeScale', 'SizeScaleRepeats', 'UseColorScale',
          'ColorScale', 'ColorScaleRepeats', 'ColorMultiplierRange', 'Opacity', 'FadeOut', 'FadeOutStartTime', 'FadeIn',
          'FadeInEndTime', 'DrawStyle', 'TextureUSubdivisions', 'TextureVSubdivisions', 'SubdivisionStart',
          'SubdivisionEnd', 'UseRandomSubdivision', 'UseSubdivisionScale', 'SpinParticles', 'SpinsPerSecondRange',
          'StartSpinRange', 'UseDirectionAs', 'CoordinateSystem', 'RenderTwoSided', 'UseMeshBlendMode', 'Disabled',
          'AutoDestroy', 'AutoReset', 'AutoResetTimeRange', 'MeshSpawningStaticMesh', 'ProjectionNormal']


def clean(p, v):
    if isinstance(v, (bytes, bytearray)):
        return ue2.struct_array(p, v)
    if isinstance(v, dict):
        return {k: clean(p, x) for k, x in v.items()}
    if isinstance(v, tuple):
        return list(v)
    return v


def emitters(p, cls):
    idx = {e.index + 1: e for e in p.exports}
    out = []
    for e in p.exports:
        if not p.class_name(e).endswith('Emitter') or p.class_name(e) == 'Emitter':
            continue
        o, top = e.outer, None
        while o > 0:
            top = idx[o].name
            o = idx[o].outer
        if top != cls:
            continue
        props, _ = p.props(e)
        em = {'Type': p.class_name(e)}
        # every property of the emitter object (the player decides what it can show)
        for k, v in props.items():
            try:
                em[k] = clean(p, v)
            except Exception:
                continue
        out.append(em)
    return out


def texture_file(path):
    """LineageEffectsTextures.Particles.fx_m_t0006 -> sys/LineageEffectsTextures/fx_m_t0006.png if exported."""
    if not path:
        return None
    pkg, name = path.split('.')[0], path.split('.')[-1]
    rel = f'sys/{pkg}/{name}.png'
    if os.path.exists(os.path.join(ROOT, 'assets', rel)):
        return rel
    for d in os.listdir(os.path.join(ROOT, 'assets', 'sys')):
        if os.path.exists(os.path.join(ROOT, 'assets', 'sys', d, name + '.png')):
            return f'sys/{d}/{name}.png'
    return None


def skill_effects():
    """LineageSkillEffect.u: class l2_<skill>_skill holds L2EffectEmitter objects (EffectClass in LineageEffect,
    bSpawnOnTarget, bOnMultiTarget, offset, ScaleSize). Writes assets/fx/skills.tsv: skill, effect, on (caster/target),
    scale, offset z."""
    q = ue2.Package(f'{SYS}/LineageSkillEffect.u')
    idx = {e.index + 1: e for e in q.exports}
    rows, classes = [], set()
    for e in q.exports:
        if q.class_name(e) != 'L2EffectEmitter' or e.outer not in idx:
            continue
        owner = idx[e.outer].name
        if not (owner.startswith('l2_') and owner.endswith('_skill')):
            continue
        try:
            skill = int(owner[3:-6])
        except ValueError:
            continue
        pr, _ = q.props(e)
        eff = (pr.get('EffectClass') or '').split('.')[-1]
        if not eff:
            continue
        on_target = bool(pr.get('bSpawnOnTarget')) or bool(pr.get('bOnMultiTarget')) or eff.lower().endswith(('_ta', '_ta_a', '_ta_b'))
        off = pr.get('offset') or (0, 0, 0)
        TAB, NL = chr(9), chr(10)
        rows.append(TAB.join([str(skill), eff, 'target' if on_target else 'caster', f"{pr.get('ScaleSize', 1.0):.3f}", f'{off[2]:.1f}']) + NL)
        classes.add(eff)
    # The client draws a skill with the effect its Skillgrp names (GoD: the "desc" field, l2_<effect>_skill), not
    # always its own id: 1127 Servitor Heal and 1126 Recharge use 1011 (heal), summons 1111, 1139 uses 1073,
    # 824 uses 1059. Rows per effect id, then one set per skill id from Skillgrp.
    if clients.IS_GOD:
        import skillgrp
        by_effect = {}
        for r in rows:
            by_effect.setdefault(r.split(chr(9), 1)[0], []).append(r.split(chr(9), 1)[1])
        mapped = set()
        for g in skillgrp.rows():
            eff = (g.get('effect') or '').strip()
            sid = str(g['id'])
            if (sid, eff) in mapped or not eff.isdigit() or eff not in by_effect:
                continue
            mapped.add((sid, eff))
            rows.extend(sid + chr(9) + tail for tail in by_effect[eff])
    os.makedirs(OUT, exist_ok=True)
    with open(os.path.join(OUT, 'skills.tsv'), 'w', encoding='utf-8', newline=chr(10)) as f:
        f.writelines(sorted(set(rows)))
    return classes


def main():
    p = ue2.Package(f'{SYS}/LineageEffect.u')
    extra = skill_effects() if not sys.argv[1:] else set()
    classes = sys.argv[1:] or sorted(extra | {
        e.name for e in p.exports if p.class_name(e) == 'Class' and
        (e.name.lower().startswith(('a_u0', 'it_', 'etc_levelup', 'z_level', 'e_u540_levelup')) or e.name.lower() in ('m_u202_abno_invincibility', 'enchant_radiance'))})
    os.makedirs(OUT, exist_ok=True)
    meshes = set()
    for cls in classes:
        ems = emitters(p, cls)
        for em in ems:
            em['TextureFile'] = texture_file(em.get('Texture'))
            if em.get('StaticMesh'):
                meshes.add(em['StaticMesh'])
                parts = em['StaticMesh'].split('.')
                em['MeshFile'] = f'static/{parts[0]}/{parts[-1]}.glb'
        json.dump({'class': cls, 'emitters': ems}, open(os.path.join(OUT, cls + '.json'), 'w'), indent=1, default=str)
    print(len(classes), 'effects,', len(meshes), 'meshes')
    missing = set()
    for cls in classes:
        for em in json.load(open(os.path.join(OUT, cls + '.json')))['emitters']:
            if em.get('Texture') and not em.get('TextureFile'):
                missing.add(em['Texture'].split('.')[0])
    umodel0 = os.path.join(ROOT, 'tools', 'umodel', 'umodel_64.exe')
    for pkg in sorted(missing):
        tmp = os.path.join(ROOT, 'tools', 'umodel-test', 'fxtmp')
        subprocess.run(['cmd', '/c', 'rmdir', '/s', '/q', tmp], capture_output=True)
        subprocess.run([umodel0, '-game=l2', f'-path={CLIENT}', '-export', '-png', f'-out={tmp}', pkg + '.utx'], capture_output=True, timeout=900)
        dst = os.path.join(ROOT, 'assets', 'sys', pkg)
        os.makedirs(dst, exist_ok=True)
        for dirpath, _, names in os.walk(tmp):
            for n in names:
                if n.endswith('.png'):
                    os.replace(os.path.join(dirpath, n), os.path.join(dst, n))
        print('  textures', pkg, len(os.listdir(dst)))
    for cls in classes:     # second pass: texture files now exist
        path = os.path.join(OUT, cls + '.json')
        d = json.load(open(path))
        for em in d['emitters']:
            em['TextureFile'] = texture_file(em.get('Texture'))
        json.dump(d, open(path, 'w'), indent=1, default=str)
    # effect meshes: export the packages with UModel, convert with the static mesh pipeline
    umodel = os.path.join(ROOT, 'tools', 'umodel', 'umodel_64.exe')
    for pkg in sorted({m.split('.')[0] for m in meshes}):
        if not os.path.isdir(os.path.join(build_static.SM, pkg)):
            subprocess.run([umodel, '-game=l2', f'-path={CLIENT}', '-export', '-png', '-nooverwrite',
                            f'-out={build_static.SM}', pkg + '.usx'], capture_output=True, timeout=900)
    build_static._files = None
    ok = 0
    for m in sorted(meshes):
        mesh, good, err = build_static.job(m)
        ok += good
        if not good:
            print('  mesh', m, err)
    print('meshes built', ok)


if __name__ == '__main__':
    main()
