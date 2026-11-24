"""assets/fx/ss_hit.json: the hit of a soulshot on the target, built from the client's own effects (run after
export_fx.py it_soul_shot_d_ca p_u002_a): a short bright white flash (it_soul_shot_d_ca's flash sprite, larger, white),
the shot's sparks (its MeshEmitter0) and a shower of glittering hit sparks - the "pollen" (p_u002_a's Spark, more of
them, white-gold) with the hit's small wave (p_u002_a's Wave2). No soft glow and no smoke: they read as fog."""
import copy
import json
import os

FX = os.path.join(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))), 'assets', 'fx')
WHITE = [{'RelativeTime': 0.0, 'Color': [255, 255, 255, 255]}, {'RelativeTime': 1.0, 'Color': [255, 255, 255, 255]}]

shot = json.load(open(os.path.join(FX, 'it_soul_shot_d_ca.json')))
hit = json.load(open(os.path.join(FX, 'p_u002_a.json')))
out = []
for e in shot['emitters']:
    e = copy.deepcopy(e)
    if e['Name'] == 'SpriteEmitter0':          # the flash
        e['LifetimeRange'] = {'Min': 0.26, 'Max': 0.26}
        e['Opacity'] = 1.0
        e['StartSizeRange'] = {k: {'Min': 18.0, 'Max': 18.0} for k in 'XYZ'}
        e['ColorScale'] = WHITE
        out.append(e)
        twice = copy.deepcopy(e)                # a second flash on top: additive, so twice as bright
        twice['Name'] = 'SpriteEmitter0b'
        out.append(twice)
    elif e['Name'] == 'MeshEmitter0':          # the shot's sparks
        out.append(e)
for e in hit['emitters']:
    e = copy.deepcopy(e)
    if e['Name'] == 'Spark':                   # glittering sparks flying off ("pollen")
        e['MaxParticles'] = 44
        e['LifetimeRange'] = {'Min': 0.35, 'Max': 0.6}
        e['Opacity'] = 1.0
        e['ColorScale'] = [{'RelativeTime': 0.0, 'Color': [255, 255, 255, 255]},
                           {'RelativeTime': 0.5, 'Color': [255, 240, 190, 255]},
                           {'RelativeTime': 1.0, 'Color': [255, 220, 150, 255]}]
        out.append(e)
    elif e['Name'] == 'Wave2':
        out.append(e)
json.dump({'class': 'ss_hit', 'emitters': out}, open(os.path.join(FX, 'ss_hit.json'), 'w'), indent=1)
print([e['Name'] for e in out])
