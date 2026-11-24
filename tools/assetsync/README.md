# Game files from the server (asset sync)

The players' APK carries only the code (`tools\build-apk.ps1`, ~100 MB). At every start, before anything reads the
game folder, `app\scripts\AssetSync.cs` brings `Assets.Root` up to the set on the file server:

1. `GET <url>/manifest.gz` (60 s). No answer: if a sync was ever complete (`.assetsync.ok`) the game starts with what
   it has; else an error screen with "Повторить".
2. Each listed file is checked by size (+ mtime against `.assetsync.idx`). A file with the right size but not in the
   index (old full-APK unpack, adb push) is hashed once (SHA-1) instead of downloaded again.
3. Missing and different files: `GET <url>/files/<path>`, 6 connections, into `<path>.part`, checked by size and
   SHA-1, then moved into place; 5 tries per file. The server may send a file gzip-encoded (it keeps compressible
   files as `<path>.gz`, nginx `gzip_static always`); the client unpacks it on the fly (APKs from 2026-11-15.2 on). Progress bar with MB, files, speed and time left. Every finished
   file is appended to `.assetsync.idx`: an interrupted sync goes on where it stopped.
4. After a complete pass: files not in the set are deleted (dot files kept), the index is rewritten, `.assetsync.ok`
   gets the manifest hash. Unchanged set at the next start: only the size check (no hashing, no download).

URL: env `L2_ASSET_URL` > `user://settings.cfg` `[assets] url` > project setting `l2/assets_url` (empty in the repo:
debug builds with files pushed by adb behave as before). On the PC it runs only with `L2_ASSET_URL` (then `L2_ASSETS`
names the folder to fill).

Manifest: `L2AM1 <set version> <total bytes> <files>`, then `<sha1>\t<size>\t<path>` sorted by path.

## Publishing (production host: only after the owner's go-ahead)

- `make_manifest.py [--phone] [--stage] <assets> <out> <version>`: writes `manifest.gz`, keeps `hash-cache.tsv`
  (re-hashes only changed files). `--phone` leaves out the `stex` pictures that have a `stex_etc/*.e2` (the phone reads
  only those). `--stage` fills `<out>/files` with what the server keeps: `<path>.gz` when gzip saves over 10 %, else the
  file itself (hard link). 2026-11-15: 6407 MB / 89 008 files in the set, 4472 MB on the server (39 047 packed).
- `publish.sh <version> <user@host> [key] [port]` (WSL): manifest and stage, rsync of `publish/files` to
  `/srv/l2assets/files`, manifest last, then removes the files the set dropped. `PUBLISH_DRY=1`: rsync -n only.
- `nginx-l2assets.conf`: nginx in its own container, read-only volume, port 8090, `limit_rate 2m` per connection,
  `gzip_static always` for `/files/` (see the comment in the file).

## Checked on the PC (2026-11-15, local HTTP server, 14 797 files / 411 MB of sys, ui, lobby)

empty folder -> full download (18 s, keep-alive), login screen drawn from the downloaded files; resume after a failed
file; changed / new / removed file on the server and a corrupted and an extra file locally -> 3 downloaded, 1 hashed,
2 deleted; second start -> nothing downloaded or hashed; files without index -> all hashed, none downloaded; server
down -> starts with a complete set, error screen with an empty folder. Not checked yet: the phone, real nginx.
A server that closes every connection (HTTP/1.0) makes ~0.5 % of requests fail once; the retries cover it.

Gzip check (2026-11-15): a local server that answers like `gzip_static always` (14 797 files, 328 of them `.gz`) ->
all downloaded, byte-identical to the originals, login screen drawn. 400 random files of the full stage unpack to
the manifest's size and SHA-1. Not checked yet: the real nginx.
