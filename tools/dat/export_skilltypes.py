"""The server's script/skilldata.txt -> assets/icons/skilltypes.tsv: skill id, operate type (A1 A2 active, T toggle,
P passive...), target type (self, target, ...), affect scope (single, party, party_pledge...), affect object
(friend, not_friend...) - from the first level of each skill. The client's shortcut bar uses it: toggles glow
while on, friendly buffs on the bar can be put on automatic re-buffing."""
import os

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SRC = os.environ.get('L2_SKILLDATA', 'C:/Games/L2OFF_HF_GOD_PTS_SERVER/script/skilldata.txt')

if __name__ == '__main__':
    raw = open(SRC, 'rb').read()
    text = raw.decode('utf-16' if raw[:2] in (b'\xff\xfe', b'\xfe\xff') else 'utf-8', errors='ignore')
    rows = {}
    for line in text.splitlines():
        if not line.startswith('skill_begin'):
            continue
        f = dict(p.split('=', 1) for p in line.split('\t') if '=' in p)
        try:
            sid = int(f.get('skill_id', ''))
        except ValueError:
            continue
        if sid in rows:
            continue
        rows[sid] = (f.get('operate_type', ''), f.get('target_type', ''), f.get('affect_scope', ''), f.get('affect_object', ''))
    with open(os.path.join(ROOT, 'assets', 'icons', 'skilltypes.tsv'), 'w', encoding='utf-8', newline='\n') as out:
        out.writelines(f'{k}\t' + '\t'.join(v) + '\n' for k, v in sorted(rows.items()))
    print('skills', len(rows), 'toggles', sum(1 for v in rows.values() if v[0] == 'T'))
