#!/bin/sh
# Bulk export of all static mesh packages (pskx + materials + png textures) into tools/umodel-test/sm.
cd /d/L2-MOBILE-CLIENT/tools/umodel
# the source client: GoD by default (the server world), L2_CLIENT=C:/Games/Lineage2_HF for HF
CLIENT=${L2_CLIENT:-C:/Games/Lineage_II_GoD_Awakening}
case "$CLIENT" in *GoD*) RAWSUF=god_ ;; *) RAWSUF= ;; esac
OUT=../umodel-test/${RAWSUF}sm
mkdir -p $OUT/logs
for f in $CLIENT/StaticMeshes/*.usx; do
  p=$(basename "$f" .usx)
  [ -f "$OUT/logs/$p.log" ] && continue
  ./umodel_64.exe -game=l2 -path=$CLIENT -export -png -nooverwrite -out=$OUT "$p.usx" > "$OUT/logs/$p.log" 2>&1
done
echo done
