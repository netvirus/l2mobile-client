"""Writes the list of game files the client downloads (app/scripts/AssetSync.cs).

Usage: python -I make_manifest.py [--phone] [--stage] <assets dir> <out dir> <set version>
  <out dir>/manifest.gz: "L2AM1 <set version> <total bytes> <files>", then "<sha1>\t<size>\t<path>" per file (sorted,
  '/' separators; size and sha1 of the real file). Served next to <url>/files/<path>.
  <out dir>/hash-cache.tsv: sha1 by (path, size, mtime) so the next run hashes only new and changed files.
  --phone: leaves out the world textures stex/<name>.<ext> that have stex_etc/<name>.e2 (the phone reads only the .e2,
    Assets.LoadImage); stex/opaque.txt and textures without .e2 stay.
  --stage: <out dir>/files = what the server keeps under files/: <path>.gz (gzip, header mtime 0) when it is under
    90 % of the file, else the file itself (hard link, copy if links fail). nginx sends a .gz with Content-Encoding
    gzip (gzip_static always), the client unpacks it. Only new and changed files are packed again; files that left
    the set are removed from the stage folder. <out dir>/stage.tsv: sha1, raw|gz, path.
Skipped: files and folders starting with '.', *.part, *.tmp.
"""
import gzip
import hashlib
import os
import shutil
import sys
import time
from concurrent.futures import ThreadPoolExecutor


def stage_one(src, files, rel, size, sha, before):
    """Puts one file into the stage folder; returns (kind, stored bytes). Kept as it is when its sha1 did not change."""
    raw_target = os.path.join(files, rel)
    gz_target = raw_target + '.gz'
    if before and before[0] == sha:
        target = gz_target if before[1] == 'gz' else raw_target
        if os.path.exists(target):
            return before[1], os.path.getsize(target)
    full = os.path.join(src, rel)
    os.makedirs(os.path.dirname(raw_target), exist_ok=True)
    with open(full, 'rb') as f:
        data = f.read()
    packed = gzip.compress(data, compresslevel=6, mtime=0)
    for stale in (raw_target, gz_target):
        if os.path.lexists(stale):
            os.remove(stale)
    st = os.stat(full)
    if len(packed) < size * 0.9:
        with open(gz_target + '.tmp', 'wb') as f:
            f.write(packed)
        os.utime(gz_target + '.tmp', ns=(st.st_atime_ns, st.st_mtime_ns))
        os.replace(gz_target + '.tmp', gz_target)
        return 'gz', len(packed)
    try:
        os.link(full, raw_target)
    except OSError:
        shutil.copy2(full, raw_target)
    return 'raw', size


def stage(src, out, rows):
    files = os.path.join(out, 'files')
    os.makedirs(files, exist_ok=True)
    list_path = os.path.join(out, 'stage.tsv')
    before = {}
    if os.path.exists(list_path):
        with open(list_path, encoding='utf-8') as f:
            for line in f:
                p = line.rstrip('\n').split('\t')
                if len(p) == 3:
                    before[p[2]] = (p[0], p[1])
    with ThreadPoolExecutor(max(2, (os.cpu_count() or 4) - 2)) as pool:
        done = list(pool.map(lambda r: stage_one(src, files, r[0], r[1], r[2], before.get(r[0])), rows))
    keep = set()
    with open(list_path + '.tmp', 'w', encoding='utf-8', newline='\n') as f:
        for (rel, _, sha), (kind, _) in zip(rows, done):
            f.write(f'{sha}\t{kind}\t{rel}\n')
            keep.add(rel + ('.gz' if kind == 'gz' else ''))
    os.replace(list_path + '.tmp', list_path)
    removed = 0
    for dirpath, dirs, names in os.walk(files, topdown=False):
        for name in names:
            rel = os.path.relpath(os.path.join(dirpath, name), files).replace('\\', '/')
            if rel not in keep:
                os.remove(os.path.join(dirpath, name))
                removed += 1
        if dirpath != files and not os.listdir(dirpath):
            os.rmdir(dirpath)
    stored = sum(n for _, n in done)
    packed = sum(1 for k, _ in done if k == 'gz')
    print(f'stage: {stored / 1048576:,.0f} MB in {files} ({packed} packed, {len(done) - packed} as is, {removed} removed)')


def main():
    args = sys.argv[1:]
    phone = '--phone' in args
    staged = '--stage' in args
    args = [a for a in args if a not in ('--phone', '--stage')]
    if len(args) != 3:
        sys.exit(__doc__)
    src, out, version = args
    if ' ' in version or not version:
        sys.exit('set version: no spaces')
    os.makedirs(out, exist_ok=True)
    cache_path = os.path.join(out, 'hash-cache.tsv')
    cache = {}
    if os.path.exists(cache_path):
        with open(cache_path, encoding='utf-8') as f:
            for line in f:
                p = line.rstrip('\n').split('\t')
                if len(p) == 4:
                    cache[p[3]] = (int(p[1]), int(p[2]), p[0])
    started = time.time()
    rows, hashed, total, left_out = [], 0, 0, 0
    for dirpath, dirs, files in os.walk(src):
        dirs[:] = [d for d in dirs if not d.startswith('.')]
        for name in files:
            if name.startswith('.') or name.endswith(('.part', '.tmp')):
                continue
            full = os.path.join(dirpath, name)
            rel = os.path.relpath(full, src).replace('\\', '/')
            if '\t' in rel or '\n' in rel:
                sys.exit('bad file name: ' + rel)
            if phone and rel.startswith('stex/') and rel.count('/') == 1 and \
                    os.path.exists(os.path.join(src, 'stex_etc', os.path.splitext(name)[0] + '.e2')):
                left_out += 1
                continue
            st = os.stat(full)
            known = cache.get(rel)
            if known and known[0] == st.st_size and known[1] == st.st_mtime_ns:
                sha = known[2]
            else:
                h = hashlib.sha1()
                with open(full, 'rb') as f:
                    for block in iter(lambda: f.read(1 << 20), b''):
                        h.update(block)
                sha = h.hexdigest()
                hashed += 1
            cache[rel] = (st.st_size, st.st_mtime_ns, sha)
            rows.append((rel, st.st_size, sha))
            total += st.st_size
    rows.sort(key=lambda r: r[0].encode('utf-8'))   # ordinal, as the client sorts
    body = f'L2AM1 {version} {total} {len(rows)}\n' + ''.join(f'{sha}\t{size}\t{rel}\n' for rel, size, sha in rows)
    tmp = os.path.join(out, 'manifest.gz.tmp')
    with gzip.open(tmp, 'wb', compresslevel=9) as f:
        f.write(body.encode('utf-8'))
    os.replace(tmp, os.path.join(out, 'manifest.gz'))
    live = {r[0] for r in rows}
    with open(cache_path + '.tmp', 'w', encoding='utf-8', newline='\n') as f:
        for rel, (size, mtime, sha) in sorted(cache.items()):
            if rel in live:
                f.write(f'{sha}\t{size}\t{mtime}\t{rel}\n')
    os.replace(cache_path + '.tmp', cache_path)
    if staged:
        stage(src, out, rows)
    print(f'{version}: {len(rows)} files, {total / 1048576:,.0f} MB, hashed {hashed} in {time.time() - started:.0f} s, '
          f'manifest {os.path.getsize(os.path.join(out, "manifest.gz")) / 1024:,.0f} KB'
          + (f', left out {left_out} stex with .e2' if phone else ''))


if __name__ == '__main__':
    main()
