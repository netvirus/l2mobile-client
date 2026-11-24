#!/bin/sh
# Bulk export of the NPC model and texture packages with UModel (psk/psa and png) into tools/umodel-test/raw.
cd /d/L2-MOBILE-CLIENT/tools/umodel
# the source client: GoD by default (the server world), L2_CLIENT=C:/Games/Lineage2_HF for HF
CLIENT=${L2_CLIENT:-C:/Games/Lineage_II_GoD_Awakening}
case "$CLIENT" in *GoD*) RAWSUF=god_ ;; *) RAWSUF= ;; esac
OUT=../umodel-test/${RAWSUF}raw
mkdir -p $OUT
# every NPC / monster / decoration / vehicle package of the client (GoD has LineageMonsters7..99, LineageNPCs3, PChair)
for p in $(cd $CLIENT/Animations && ls LineageDecos*.ukx LineageMonsters*.ukx LineageNpcs*.ukx LineageNPCs*.ukx LineagePChair*.ukx LineageVehicles*.ukx DropItems.ukx branch*.ukx Branch*.ukx 2>/dev/null | sed 's/\.ukx$//' | sort -u); do
  [ -d "$OUT/$p" ] && continue
  s=$(date +%s); ./umodel_64.exe -game=l2 -path=$CLIENT -export -notex -nooverwrite -out=$OUT $p.ukx > $OUT/$p.log 2>&1; echo "$p $(( $(date +%s)-s ))s"
done
for p in $(cd $CLIENT/SysTextures && ls DropItemsTex.utx Lineage*Tex*.utx LineageEffectsTextures*.utx BranchSys*.utx branchSys*.utx Mantle.utx 2>/dev/null | sed 's/\.utx$//' | sort -u); do
  [ -d "$OUT/$p" ] && continue
  s=$(date +%s); ./umodel_64.exe -game=l2 -path=$CLIENT -export -png -nooverwrite -out=$OUT $p.utx > $OUT/$p.log 2>&1; echo "$p $(( $(date +%s)-s ))s"
done
echo done
