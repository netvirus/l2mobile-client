#!/bin/sh
# Rebuilds the world of the mobile client from the chosen client (GoD by default; L2_CLIENT for HF):
# placements, level BSP, static meshes with shared textures, terrain, texture alpha flags, NPC models.
# Needs export_sm.sh, export_tex.sh and export_raw.sh first. Old outputs are removed (keep a copy of assets first).
set -e
cd /d/L2-MOBILE-CLIENT/tools/dat
A=../../assets
rm -rf $A/objects $A/static $A/stex $A/terrain $A/textures $A/npc
mkdir -p $A/objects $A/static $A/stex $A/terrain $A/textures $A/npc
export PYTHONIOENCODING=utf-8
t() { echo "== $1 $(date +%H:%M:%S)"; }
t scan_objects; python scan_objects.py all > ../umodel-test/god_objects.log 2>&1
t bsp;          python bsp.py all > ../umodel-test/god_bsp.log 2>&1
t build_static; python build_static.py > ../umodel-test/god_static.log 2>&1
t terrain;      python extract_terrain.py all > ../umodel-test/god_terrain.log 2>&1
t flags;        python texture_flags.py > ../umodel-test/god_flags.log 2>&1
t opaque;       python fix_opaque.py > ../umodel-test/god_opaque.log 2>&1
t npcs;         python build_npcs.py > ../umodel-test/god_npcs.log 2>&1
t done
