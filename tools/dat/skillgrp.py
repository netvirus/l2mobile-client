"""Skillgrp.dat (HF; GoD in rows_god): skill id, level, oper type, mp, cast range?, ?, ?, cast style, hit time, is magic, animation code
(ani_char: S/M/L... the client's cast animation), desc, icon, icon2, ... -> rows."""
import struct
import clients
from clients import SYS
import l2dec


def U(d, o):
    n = struct.unpack_from('<i', d, o)[0]
    return d[o + 4:o + 4 + n].decode('utf-16-le', 'replace'), o + 4 + n


def A(d, o):
    # compact index length (ASCII); negative = UTF-16
    b0 = d[o]; o += 1
    n = b0 & 0x3F; neg = b0 & 0x80; sh = 6
    if b0 & 0x40:
        while True:
            b = d[o]; o += 1
            n |= (b & 0x7F) << sh; sh += 7
            if not b & 0x80:
                break
    if neg:
        return d[o:o + n * 2].decode('utf-16-le', 'replace'), o + n * 2
    return d[o:o + n].decode('latin-1').rstrip('\0'), o + n


def rows_god(d):
    """GoD Skillgrp: id, level, kind (2 buff, 3 debuff), ?, ?, mp, range, cast style; hit, cool, reuse (float);
    is magic + 5 ints; ani, desc, icon, icon2; 16 bytes; A string; 16 bytes; A string."""
    count = struct.unpack_from('<i', d, 0)[0]
    o = 4
    for _ in range(count):
        ints = struct.unpack_from('<8i', d, o); o += 32
        hit = struct.unpack_from('<3f', d, o)[0]; o += 12
        magic = struct.unpack_from('<6i', d, o)[0]; o += 24
        ani, o = U(d, o)
        desc, o = U(d, o)
        icon, o = U(d, o)
        icon2, o = U(d, o)
        o += 16
        _, o = A(d, o)
        o += 16
        _, o = A(d, o)
        # "desc" is the skill's visual effect: the class LineageSkillEffect.l2_<desc>_skill (1127 Servitor Heal -> 1011)
        yield dict(id=ints[0], level=ints[1], oper=ints[2], kind=ints[2], cast_style=ints[7], hit=hit, magic=magic, ani=ani, icon=icon, effect=desc)


def rows(path=SYS + '/Skillgrp.dat'):
    d = l2dec.decrypt(path)
    if clients.IS_GOD:
        yield from rows_god(d)
        return
    count = struct.unpack_from('<i', d, 0)[0]
    o = 4
    for _ in range(count):
        ints = struct.unpack_from('<7i', d, o); o += 28
        hit = struct.unpack_from('<f', d, o)[0]; o += 4
        magic = struct.unpack_from('<i', d, o)[0]; o += 4
        ani, o = U(d, o)
        desc, o = U(d, o)
        icon, o = U(d, o)
        icon2, o = U(d, o)
        o += 12
        _, o = A(d, o)
        o += 16
        _, o = A(d, o)
        yield dict(id=ints[0], level=ints[1], oper=ints[2], kind=ints[2], cast_style=ints[6], hit=hit, magic=magic, ani=ani, icon=icon)


def main():
    """assets/icons/skillanims.tsv: skill, is magic, cast style, hit time (s), animation code, kind (2 buff, 3 debuff;
    level 1 row)."""
    import os
    out = os.path.join(os.path.dirname(__file__), '..', '..', 'assets', 'icons', 'skillanims.tsv')
    best = {}
    for r in rows():
        if r['id'] not in best or r['level'] < best[r['id']]['level']:
            best[r['id']] = r
    with open(out, 'w', encoding='utf-8', newline='\n') as f:
        for i in sorted(best):
            r = best[i]
            f.write(f"{i}\t{r['magic']}\t{r['cast_style']}\t{r['hit']:.2f}\t{r['ani']}\t{r['kind']}\n")
    print(len(best), 'skills')


if __name__ == '__main__':
    main()
