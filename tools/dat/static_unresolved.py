"""Which material names of the used static meshes do not resolve to a picture (they are drawn white): prints
package.mesh -> material list, and a summary of the names. Usage: python static_unresolved.py [package-substring ...]"""
import collections, glob, os, sys
import actorx, build_static, build_npcs

want = [a.lower() for a in sys.argv[1:]]
meshes = set()
for tsv in glob.glob(os.path.join(build_static.ASSETS, 'objects', '*.tsv')):
    for line in open(tsv, encoding='utf-8'):
        meshes.add(line.split('\t', 1)[0])
names = collections.Counter(); where = collections.defaultdict(set)
files = build_static.files()
for mesh in sorted(meshes):
    parts = mesh.split('.'); pkg, name = parts[0], parts[-1]
    if want and not any(w in pkg.lower() for w in want):
        continue
    path = build_npcs.pick(files['pskx'].get(name.lower()), pkg)
    if not path:
        continue
    try:
        mats = actorx.read_psk(path)['materials']
    except Exception:
        continue
    for m in mats:
        d, _, _ = build_npcs.resolve(m, pkg, files)
        if not d:
            names[(pkg.lower(), m)] += 1; where[(pkg.lower(), m)].add(name)
for (pkg, m), n in names.most_common(80):
    print(pkg, m, n, sorted(where[(pkg, m)])[:2])
print('unresolved distinct', len(names))
