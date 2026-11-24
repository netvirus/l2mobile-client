"""Music, sounds and voices of the HF client -> assets/music, assets/sound (and the tables that place them).

- music/*.ogg: Ogg Vorbis whose first page capture pattern "OggS" is replaced by "L2SD": restored -> assets/music.
- Sounds/*.uax, Voice/*.uax: Sound objects (after the properties: FileType name, lazy array skip position, compact
  size, the RIFF WAVE data) -> Ogg Vorbis assets/sound/<package>/<name>.ogg (names lower case; groups dropped, as the
  client's "Package.Name" references do). Voice/*.ogg are copied to assets/sound/voice.
- Tables in assets/sound:
  musicinfo.tsv  id, tracks (musicinfo.dat)
  musicareas.tsv id, min x/y/z, max x/y/z, force, loop (MusicVolume actors of MAPS/*.unr: Location + brush bounds -
                 PrePivot)
  ambient/<map>.tsv x, y, z, sound, radius, volume, type, random (AmbientSoundObject actors)
  skills.tsv     skill, cast sounds, shot sounds, explosion sounds, then per body sub voice and throw voice
                 (SkillSoundgrp.dat, level 1 rows)
  npc.tsv        npc id, damage sounds, attack sounds, defence sounds, deaths, greetings (Npcdialog) (Npcgrp.dat records, by name)
  weapons.tsv    item id, sounds (Weapongrp.dat item_sound)

Usage: python export_audio.py [sounds|music|tables] (all by default)
"""
import io
import clients
from clients import SYS
import os
import re
import shutil
import struct
import sys
from concurrent.futures import ProcessPoolExecutor

import l2dec
import ue2

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
CLIENT = clients.CLIENT
OUT = os.path.join(ROOT, 'assets', 'sound')
MUSIC = os.path.join(ROOT, 'assets', 'music')
TAB, NL = chr(9), chr(10)


# ---------------------------------------------------------------- sounds
def read_wav(raw):
    """PCM WAVE bytes -> (float32 frames x channels, rate), with the standard library (8 / 16 bit)."""
    import wave
    import numpy as np
    with wave.open(io.BytesIO(raw)) as w:
        ch, width, rate, frames = w.getnchannels(), w.getsampwidth(), w.getframerate(), w.getnframes()
        pcm = w.readframes(frames)
    if width == 2:
        data = np.frombuffer(pcm[:len(pcm) // 2 * 2], dtype='<i2').astype('float32') / 32768
    else:
        data = (np.frombuffer(pcm, dtype='u1').astype('float32') - 128) / 128
    return data[:len(data) // ch * ch].reshape(-1, ch), rate


def export_package(path):
    import soundfile as sf
    pkg = os.path.splitext(os.path.basename(path))[0].lower()
    out_dir = os.path.join(OUT, pkg)
    os.makedirs(out_dir, exist_ok=True)
    p = ue2.Package(path)
    done = failed = 0
    for e in p.exports:
        if p.class_name(e) != 'Sound' or e.size <= 0:
            continue
        out = os.path.join(out_dir, e.name.lower() + '.ogg')
        if os.path.exists(out):
            done += 1
            continue
        blob = p.d[e.offset:e.offset + e.size]
        i = blob.find(b'RIFF')
        j = blob.find(b'OggS')
        try:
            if j >= 0 and (i < 0 or j < i):
                open(out, 'wb').write(blob[j:])
            elif i >= 0:
                n = struct.unpack_from('<I', blob, i + 4)[0]
                data, rate = read_wav(blob[i:i + 8 + n])
                # written in blocks: one huge write overflows the Vorbis encoder's stack in libsndfile
                with sf.SoundFile(out, 'w', samplerate=rate, channels=data.shape[1], format='OGG', subtype='VORBIS') as f:
                    for k in range(0, len(data), 16384):
                        f.write(data[k:k + 16384])
            else:
                failed += 1
                continue
            done += 1
        except Exception:
            failed += 1
    return pkg, done, failed


def sounds():
    files = [os.path.join(CLIENT, 'Sounds', f) for f in os.listdir(os.path.join(CLIENT, 'Sounds')) if f.lower().endswith('.uax')]
    files += [os.path.join(CLIENT, 'Voice', f) for f in os.listdir(os.path.join(CLIENT, 'Voice')) if f.lower().endswith('.uax')]
    # one process per package: a sound the decoder chokes on must not take the others down
    import subprocess
    procs = []
    for f in files:
        procs.append((f, subprocess.Popen([sys.executable, __file__, 'package', f])))
        while sum(1 for _, pr in procs if pr.poll() is None) >= max(2, (os.cpu_count() or 4) - 2):
            import time
            time.sleep(0.5)
    for f, pr in procs:
        if pr.wait() != 0:
            print('  failed package', os.path.basename(f), pr.returncode, flush=True)
    voice = os.path.join(OUT, 'voice')
    os.makedirs(voice, exist_ok=True)
    for f in os.listdir(os.path.join(CLIENT, 'Voice')):
        if f.lower().endswith('.ogg'):
            shutil.copyfile(os.path.join(CLIENT, 'Voice', f), os.path.join(voice, f.lower()))


def music():
    os.makedirs(MUSIC, exist_ok=True)
    n = 0
    for f in os.listdir(os.path.join(CLIENT, 'music')):
        if not f.lower().endswith('.ogg'):
            continue
        d = bytearray(open(os.path.join(CLIENT, 'music', f), 'rb').read())
        if d[:4] == b'L2SD':
            d[:4] = b'OggS'
        open(os.path.join(MUSIC, f.lower()), 'wb').write(d)
        n += 1
    print('music', n)


# ---------------------------------------------------------------- tables
def musicinfo():
    d = l2dec.decrypt(f'{SYS}/musicinfo.dat')
    n = struct.unpack_from('<i', d, 0)[0]
    o, rows = 4, []
    for _ in range(n):
        i, c = struct.unpack_from('<ii', d, o)
        o += 8
        tracks = []
        for _ in range(c):
            ln = struct.unpack_from('<i', d, o)[0]
            tracks.append(d[o + 4:o + 4 + ln].decode('utf-16le').lower())
            o += 4 + ln
        rows.append(f'{i}{TAB}{",".join(tracks)}{NL}')
    open(os.path.join(OUT, 'musicinfo.tsv'), 'w', encoding='utf-8', newline=NL).writelines(rows)
    print('musicinfo', len(rows))


def map_actors(path):
    """MusicVolume boxes and AmbientSoundObject points of one map."""
    name = os.path.splitext(os.path.basename(path))[0]
    try:
        p = ue2.Package(path)
    except Exception:
        return name, [], []
    exports = {e.name: e for e in p.exports}
    areas, ambient = [], []
    for e in p.exports:
        cls = p.class_name(e)
        if cls not in ('MusicVolume', 'AmbientSoundObject'):
            continue
        try:
            pr, _ = p.props(e)
        except Exception:
            continue
        loc = pr.get('Location') or (0, 0, 0)
        if cls == 'MusicVolume':
            brush = (pr.get('Brush') or '').split('.')[-1]
            piv = pr.get('PrePivot') or (0, 0, 0)
            m = exports.get(brush)
            if not m or 'nMusicID' not in pr:
                continue
            _, r = p.props(m)
            b = struct.unpack('<6f', r.take(24))
            lo = [loc[k] + b[k] - piv[k] for k in range(3)]
            hi = [loc[k] + b[k + 3] - piv[k] for k in range(3)]
            areas.append(TAB.join([str(pr['nMusicID'])] + [f'{v:.0f}' for v in lo + hi] +
                                  [str(int(bool(pr.get('bForcePlayMusic')))), str(int(bool(pr.get('bLoopMusic'))))]) + NL)
        else:
            snd = pr.get('AmbientSound') or ''
            if not snd:
                continue
            parts = snd.split('.')
            ref = f'{parts[0]}.{parts[-1]}'.lower()
            ambient.append(TAB.join([f'{loc[0]:.0f}', f'{loc[1]:.0f}', f'{loc[2]:.0f}', ref, f"{pr.get('SoundRadius', 64)}",
                                     str(pr.get('SoundVolume', 128)), str(pr.get('AmbientSoundType', 0)), str(pr.get('AmbientRandom', 0))]) + NL)
    return name, areas, ambient


def maps():
    files = [os.path.join(CLIENT, 'MAPS', f) for f in os.listdir(os.path.join(CLIENT, 'MAPS')) if f.lower().endswith('.unr')]
    os.makedirs(os.path.join(OUT, 'ambient'), exist_ok=True)
    areas = []
    with ProcessPoolExecutor(max(2, (os.cpu_count() or 4) - 2)) as pool:
        for name, a, amb in pool.map(map_actors, files):
            areas += a
            if amb:
                open(os.path.join(OUT, 'ambient', name.lower() + '.tsv'), 'w', encoding='utf-8', newline=NL).writelines(amb)
    open(os.path.join(OUT, 'musicareas.tsv'), 'w', encoding='utf-8', newline=NL).writelines(areas)
    print('music areas', len(areas))


def ref(s):
    """'SkillSound4.fatal_strike_cast' -> 'skillsound4.fatal_strike_cast' (package and name; groups dropped)."""
    parts = s.split('.')
    return f'{parts[0]}.{parts[-1]}'.lower() if len(parts) >= 2 else ''


def skills():
    d = l2dec.decrypt(f'{SYS}/SkillSoundgrp.dat')
    n = struct.unpack_from('<i', d, 0)[0]
    o, best = 4, {}

    def u():
        nonlocal o
        ln = struct.unpack_from('<i', d, o)[0]
        s = d[o + 4:o + 4 + ln].decode('utf-16le', 'replace')
        o += 4 + ln
        return s

    for _ in range(n):
        sid, lvl = struct.unpack_from('<ii', d, o)
        o += 8
        groups = []
        for _ in range(3):            # spell (cast), shot, explosion: 3 sounds then 6 floats
            names = [u() for _ in range(3)]
            o += 36 if clients.IS_GOD else 24   # GoD: 9 floats per group (found by parsing the whole file exactly)
            groups.append([ref(x) for x in names if x])
        bodies = [u() for _ in range(34)]   # 16 sub voices, 16 throw voices, 2 extra
        o += 8
        if sid not in best or lvl < best[sid][0]:
            best[sid] = (lvl, groups, [ref(x) if x else '' for x in bodies])
    rows = [TAB.join([str(sid), ','.join(g[0]), ','.join(g[1]), ','.join(g[2])] + b) + NL for sid, (_, g, b) in sorted(best.items())]
    open(os.path.join(OUT, 'skills.tsv'), 'w', encoding='utf-8', newline=NL).writelines(rows)
    print('skills', len(rows))


SOUND_RE = re.compile(r'^(?:[A-Za-z]+Sound\w*|voice\w*)\.[\w.]+$', re.I)


def npcs():
    import export_npcgrp as eg
    d = l2dec.decrypt(eg.SRC)
    _, recs = eg.records(d)
    starts = []
    p = 4
    # positions of the record starts (id + class) found again quickly
    ids = {r[0] for r in recs}
    for npc_id, cls, *_ in recs:
        key = struct.pack('<I', npc_id) + struct.pack('<I', len(cls) * 2) + cls.encode('utf-16le')
        pos = d.find(key, p if starts else 4)
        if pos < 0:
            pos = d.find(key)
        starts.append((pos, npc_id))
    starts.sort()
    rows = []
    for k, (a, npc_id) in enumerate(starts):
        b = starts[k + 1][0] if k + 1 < len(starts) else len(d)
        names = [s for s in re.findall(rb'(?:[\x20-\x7e]\x00){6,}', d[a:b])]
        snd = [ref(x.decode('utf-16le')) for x in names if SOUND_RE.match(x.decode('utf-16le'))]
        dmg = [s for s in snd if '_dmg' in s or s.startswith('monsound.hit_')]
        atk = [s for s in snd if '_atk' in s or '_attack' in s or (s.startswith('itemsound.') and not s.startswith('itemsound.armor'))]
        dfn = [s for s in snd if s.startswith('itemsound.armor')]
        death = [s for s in snd if '_death' in s or '_dead' in s or '_die' in s]
        # the NPC's greeting voices (Npcdialog package; short ASCII strings): played when its dialog opens
        # GoD: full references 'NpcdialogN.human_F_normal_greeting_07' (packages Npcdialog1..8_ru come from the RUOFF client)
        greet = [x for x in (m.group(1).decode().lower() for m in re.finditer(rb'((?:Npcdialog|npcdialog)\w*\.[A-Za-z0-9_]+)\x00', d[a:b])) if 'farewell' not in x]
        rows.append(TAB.join([str(npc_id), ','.join(dict.fromkeys(dmg)), ','.join(dict.fromkeys(atk)), ','.join(dict.fromkeys(dfn)), ','.join(dict.fromkeys(death)), ','.join(dict.fromkeys(greet))]) + NL)
    open(os.path.join(OUT, 'npc.tsv'), 'w', encoding='utf-8', newline=NL).writelines(rows)
    print('npcs', len(rows), 'of', len(ids))


def weapons():
    import build_equipment as be
    d = l2dec.decrypt(f'{SYS}/Weapongrp.dat')
    starts = be.record_starts(d)
    rows = []
    for k, (a, item) in enumerate(starts):
        b = starts[k + 1][0] if k + 1 < len(starts) else len(d)
        snd = [ref(s) for s in be.record_strings(d, a, b) if SOUND_RE.match(s) and 'drop' not in s.lower()]
        if snd:
            rows.append(f'{item}{TAB}{",".join(dict.fromkeys(snd))}{NL}')
    open(os.path.join(OUT, 'weapons.tsv'), 'w', encoding='utf-8', newline=NL).writelines(rows)
    print('weapons', len(rows))


def tables():
    os.makedirs(OUT, exist_ok=True)
    musicinfo()
    skills()
    npcs()
    weapons()
    maps()


if __name__ == '__main__':
    if sys.argv[1:2] == ['package']:
        pkg, done, failed = export_package(sys.argv[2])
        print(f'  {pkg}: {done} sounds' + (f', {failed} failed' if failed else ''), flush=True)
        sys.exit(0)
    what = sys.argv[1:] or ['tables', 'music', 'sounds']
    if 'tables' in what:
        tables()
    if 'music' in what:
        music()
    if 'sounds' in what:
        sounds()
