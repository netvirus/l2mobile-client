"""Static meshes whose materials have no picture: name 'none' or a stex file that does not exist. Usage: python static_audit.py"""
import json, struct, glob, os, collections
A = 'D:/L2-MOBILE-CLIENT/assets'
bad = collections.defaultdict(list)
cnt = collections.Counter()
for f in glob.glob(A + '/static/*/*.glb'):
    b = open(f, 'rb').read(); n = struct.unpack_from('<I', b, 12)[0]
    j = json.loads(b[20:20 + n])
    for m in j.get('materials', []):
        nm = m.get('name', '')
        if nm in ('none', '') or (nm.startswith('stex/') and not os.path.exists(A + '/' + nm)):
            bad[os.path.basename(os.path.dirname(f))].append(os.path.basename(f) + ':' + nm)
            cnt[nm] += 1
print('materials without picture:', sum(cnt.values()), 'in', sum(len(v) for v in bad.values()), 'meshes;', len(bad), 'packages')
for k, v in sorted(bad.items(), key=lambda kv: -len(kv[1]))[:40]:
    print(k, len(v), v[:3])
print(cnt.most_common(5))
