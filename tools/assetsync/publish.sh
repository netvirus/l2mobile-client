#!/bin/bash
# Uploads the game files and their list to the file server. Run from WSL:
#   bash /mnt/d/L2-MOBILE-CLIENT/tools/assetsync/publish.sh <set version> <user@host> [ssh key] [ssh port]
#   e.g. publish.sh god-2026-11-15 root@files.example.org ~/.ssh/id_ed25519 22
# 1. manifest.gz and the stage folder publish/files from D:\L2-MOBILE-CLIENT\assets (make_manifest.py --phone --stage:
#    no stex pictures that have a stex_etc .e2, compressible files as <path>.gz; hashes and packs only new and changed
#    files)
# 2. rsync of publish/files into /srv/l2assets/files (changed ones only; --delay-updates: each file appears complete)
# 3. manifest.gz last: clients see the new set only when all its files are there; then files the set dropped go.
# Touches only /srv/l2assets on the host. Production: run only after the owner's go-ahead.
# Set PUBLISH_DRY=1 to see what rsync would send without changing the host (rsync -n; mkdir is skipped too).
set -euo pipefail
version=${1:?set version, e.g. god-2026-11-15}
host=${2:?user@host}
key=${3:-$HOME/.ssh/id_ed25519}
port=${4:-22}
src=/mnt/d/L2-MOBILE-CLIENT/assets
out=/mnt/d/L2-MOBILE-CLIENT/publish
ssh_cmd="ssh -F none -o BatchMode=yes -o IdentitiesOnly=yes -i $key -p $port"
dry=()
[ "${PUBLISH_DRY:-}" = 1 ] && dry=(-n)

python3 -I "$(dirname "$0")/make_manifest.py" --phone --stage "$src" "$out" "$version"
[ ${#dry[@]} -eq 0 ] && $ssh_cmd "$host" 'mkdir -p /srv/l2assets/files'
rsync "${dry[@]}" -rt --info=stats1 --delay-updates --exclude='.*' -e "$ssh_cmd" "$out/files/" "$host:/srv/l2assets/files/"
if [ ${#dry[@]} -gt 0 ]; then echo "dry run: nothing changed on $host"; exit 0; fi
rsync -t -e "$ssh_cmd" "$out/manifest.gz" "$host:/srv/l2assets/manifest.gz.new"
$ssh_cmd "$host" 'mv /srv/l2assets/manifest.gz.new /srv/l2assets/manifest.gz'
# files no longer in the set (clients that still sync the old list get them until they restart: remove after it)
rsync -rt --info=stats1 --delete --existing --ignore-existing --exclude='.*' -e "$ssh_cmd" "$out/files/" "$host:/srv/l2assets/files/"
$ssh_cmd "$host" 'du -sm /srv/l2assets; df -h /srv/l2assets | tail -1'
echo "published $version"
