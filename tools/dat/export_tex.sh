#!/bin/sh
# All map texture packages (Textures/*.utx) into the static mesh export dir, so that BSP surfaces and terrain layers
# find their textures too (tools/umodel-test/god_sm for GoD, sm for HF).
cd /d/L2-MOBILE-CLIENT/tools/umodel
CLIENT=${L2_CLIENT:-C:/Games/Lineage_II_GoD_Awakening}
case "$CLIENT" in *GoD*) RAWSUF=god_ ;; *) RAWSUF= ;; esac
OUT=../umodel-test/${RAWSUF}sm
mkdir -p $OUT/texlogs
for f in $CLIENT/Textures/*.utx; do
  p=$(basename "$f" .utx)
  [ -f "$OUT/texlogs/$p.log" ] && continue
  ./umodel_64.exe -game=l2 -path=$CLIENT -export -png -nooverwrite -out=$OUT "$p.utx" > "$OUT/texlogs/$p.log" 2>&1
done
echo done
