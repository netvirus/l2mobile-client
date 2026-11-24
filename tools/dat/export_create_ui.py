"""The character creation window of the GoD client (Scaleform GFx, SysTextures/ui1.ugx CharacterCreateMenuWnd) cut into
pictures for the mobile client: assets/ui/create/.

- race<i>_up/over/sel.png        race buttons (0 human, 1 elf, 2 dark elf, 3 orc, 4 dwarf, 5 kamael), 52x65;
- face_<RJS>_<state>.png, hair_<RJS>_<state>.png, color_<RJS>_<state>.png: strips of 52x65 cells (the face types,
  hair styles, hair colours of a race R (Hu El Da Or Dw Ka), job J (W fighter, M mystic), sex S (M, F)), states up /
  over / sel; counts in strips.tsv;
- sub_<id>.png                   every other picture of the window (glyphs, bars, arrows, logos) by its GFx image id;
- layout.tsv                     placements of the window's named parts, taken from the SWF (x, y; right parts are
                                 relative to the right edge, bottom parts to the bottom centre).
"""
import os
import re
import sys

from PIL import Image

import build_npcs
import gfx_swf

OUT = os.path.join(build_npcs.ROOT, 'assets', 'ui', 'create')
CELL = (52, 65)


def strip(swf, name, n):
    """States of a toggle button symbol with n options: 8 states x n frames (up, over, down, disabled, then the same
    selected); returns {state: strip image}."""
    out = {}
    for state, first in (('up', 0), ('over', n), ('sel', 4 * n)):
        S = Image.new('RGBA', (CELL[0] * n, CELL[1]), (0, 0, 0, 0))
        for i in range(n):
            im = swf.frame_image(name, first + i)
            if im:
                S.alpha_composite(im.crop((0, 0, min(im.width, CELL[0]), min(im.height, CELL[1]))), (i * CELL[0], 0))
        out[state] = S
    return out


def main():
    os.makedirs(OUT, exist_ok=True)
    swf = gfx_swf.Swf()
    for i in range(6):
        for state, fr in (('up', 0), ('over', 10), ('sel', 20)):
            swf.frame_image(f'RaceType0{i}', fr).save(os.path.join(OUT, f'race{i}_{state}.png'))
    rows = []
    for cid, name in sorted(swf.names.items(), key=lambda kv: kv[1]):
        m = re.match(r'^(faceType|hairType|HairColor)_(\w\w)([WM])([MF])$', name)
        if not m:
            continue
        n = swf.frame_count(name) // 8
        kind = {'faceType': 'face', 'hairType': 'hair', 'HairColor': 'color'}[m.group(1)]
        for state, im in strip(swf, name, n).items():
            im.save(os.path.join(OUT, f'{kind}_{m.group(2)}{m.group(3)}{m.group(4)}_{state}.png'))
        rows.append((kind, m.group(2) + m.group(3) + m.group(4), n))
    with open(os.path.join(OUT, 'strips.tsv'), 'w', encoding='utf-8', newline='\n') as f:
        f.writelines(f'{k}\t{r}\t{n}\n' for k, r, n in rows)
    # everything else by image id (not the thumbnails)
    skip = set()
    for cid, name in swf.names.items():
        if re.match(r'^(faceType|hairType|HairColor)_', name) or name.startswith('RaceType'):
            for fr in range(swf.frame_count(name)):
                for bid, _, _ in swf.render(cid, fr):
                    skip.add(bid)
    sizes = []
    for bid in sorted(swf.sub):
        if bid in skip:
            continue
        im = swf.crop(bid)
        im.save(os.path.join(OUT, f'sub_{bid}.png'))
        sizes.append(f'{bid}\t{im.width}\t{im.height}\n')
    with open(os.path.join(OUT, 'sub_sizes.tsv'), 'w', encoding='utf-8', newline='\n') as f:
        f.writelines(sizes)
    print(len(rows), 'strips,', len(sizes), 'pictures ->', OUT)


if __name__ == '__main__':
    sys.exit(main())
