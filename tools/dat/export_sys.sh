#!/bin/sh
# All interface and effect textures of the HF client as PNG: assets/sys/<Package>/<Name>.png (originals, by client name).
cd /d/L2-MOBILE-CLIENT/tools/umodel
# the source client: GoD by default (the server world), L2_CLIENT=C:/Games/Lineage2_HF for HF
CLIENT=${L2_CLIENT:-C:/Games/Lineage_II_GoD_Awakening}
case "$CLIENT" in *GoD*) RAWSUF=god_ ;; *) RAWSUF= ;; esac
OUT=../../assets/sys
TMP=../umodel-test/${RAWSUF}sysraw
mkdir -p $OUT
for f in $CLIENT/SysTextures/L2UI*.utx $CLIENT/SysTextures/[Ii]con*.utx $CLIENT/SysTextures/EvoIcons.utx $CLIENT/SysTextures/new_icon*.utx $CLIENT/SysTextures/buffer_icons.utx $CLIENT/SysTextures/LineageEffectsTextures.utx $CLIENT/Textures/FX_E_T.utx; do
  p=$(basename "$f" .utx)
  [ -d "$OUT/$p" ] && continue
  rm -rf $TMP; ./umodel_64.exe -game=l2 -path=$CLIENT -export -png -out=$TMP "$p.utx" > /dev/null 2>&1
  mkdir -p "$OUT/$p"
  find $TMP -name '*.png' -exec cp {} "$OUT/$p/" \;
  echo "$p $(ls $OUT/$p | wc -l)"
done
du -sh $OUT
