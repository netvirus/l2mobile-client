#!/bin/sh
# Character, weapon and accessory models (race .ukx, LineageWeapons, LineageAccessory) and the race textures
# (SysTextures/<Body>.utx) into the raw export dir (god_raw for GoD), for build_players / build_look / build_equipment.
cd /d/L2-MOBILE-CLIENT/tools/umodel
CLIENT=${L2_CLIENT:-C:/Games/Lineage_II_GoD_Awakening}
case "$CLIENT" in *GoD*) RAWSUF=god_ ;; *) RAWSUF= ;; esac
OUT=../umodel-test/${RAWSUF}raw
mkdir -p $OUT
for p in Fighter Magic DarkElf Elf Dwarf Orc Shaman Kamael LineageAccessory LineageAccessory2 LineageWeapons LineageWeapons2 weapon_effectmesh LineageEffectMeshes LineageEffectMeshes2; do
  [ -f "$CLIENT/Animations/$p.ukx" ] || continue
  [ -f "$OUT/$p.ukx.log" ] && continue
  ./umodel_64.exe -game=l2 -path=$CLIENT -export -notex -nooverwrite -out=$OUT $p.ukx > $OUT/$p.ukx.log 2>&1; echo "$p"
done
for p in MFighter FFighter MMagic FMagic MDarkElf FDarkElf MElf FElf MDwarf FDwarf MOrc FOrc MShaman FShaman MKamael FKamael LineageWeaponsTex; do
  [ -f "$CLIENT/SysTextures/$p.utx" ] || continue
  [ -f "$OUT/$p.tex.log" ] && continue
  ./umodel_64.exe -game=l2 -path=$CLIENT -export -png -nooverwrite -out=$OUT $p.utx > $OUT/$p.tex.log 2>&1; echo "$p tex"
done
echo done
