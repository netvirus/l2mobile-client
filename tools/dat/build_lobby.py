"""Pictures and placements of the lobby scenes of the GoD client for the character screens.

- assets/lobby/sign_<race>.png, ring.png, glow.png: the creation stage's race emblems (aHuman_Sign ...), the floor ring
  (aBase) and the glow under the character (aCha_Glow) of L2_Lobby_T (Lobby02.unr's emitters use them);
- assets/lobby/hall.tsv: the placements of the character selection hall (Lobby01.unr around the fountain: the static
  meshes below z -8000; the level BSP there is only the default-texture boxes of the editor, not drawn) in the format of assets/objects/*.tsv.
Needs scan_objects.py and bsp_lobby.py first (assets/objects/Lobby01.tsv).
"""
import os

from PIL import Image

import build_npcs

ROOT = build_npcs.ROOT
SM = os.path.join(ROOT, 'tools', 'umodel-test', 'god_sm', 'L2_Lobby_T', 'Texture')
OUT = os.path.join(ROOT, 'assets', 'lobby')
RACES = ['Human', 'Elf', 'DarkElf', 'Orc', 'Dwarf', 'Kamael']


def main():
    os.makedirs(OUT, exist_ok=True)
    for i, r in enumerate(RACES):
        Image.open(os.path.join(SM, f'a{r}_Sign.png')).convert('RGB').save(os.path.join(OUT, f'sign_{i}.png'), optimize=True)
    for src, dst in (('aBase', 'ring'), ('aCha_Glow', 'glow')):
        Image.open(os.path.join(SM, src + '.png')).convert('RGB').save(os.path.join(OUT, dst + '.png'), optimize=True)
    rows = []
    for line in open(os.path.join(ROOT, 'assets', 'objects', 'Lobby01.tsv'), encoding='utf-8'):
        p = line.rstrip('\n').split('\t')
        if len(p) >= 10 and float(p[3]) < -8000:
            rows.append(line)
    with open(os.path.join(OUT, 'hall.tsv'), 'w', encoding='utf-8', newline='\n') as f:
        f.writelines(rows)
    print(len(rows), 'hall placements')


if __name__ == '__main__':
    main()
