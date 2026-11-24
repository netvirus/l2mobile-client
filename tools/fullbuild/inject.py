"""Copies an APK and adds the paks as stored (uncompressed) entries assets/hfpack/*, refusing ZIP64
(Android's APK signature check and the installer need a plain zip under 4 GB).
Usage: python -I inject.py <in.apk> <pack dir with hfpack/> <out.apk>"""
import os, shutil, sys, zipfile

# zip32 fields are unsigned 32-bit; Python stops at 2 GB without ZIP64, the format itself at 4 GB
zipfile.ZIP64_LIMIT = (1 << 32) - 1

src, pack, out = sys.argv[1:4]
shutil.copyfile(src, out)
with zipfile.ZipFile(out, 'a', allowZip64=False) as z:
    for name in sorted(os.listdir(os.path.join(pack, 'hfpack'))):
        z.write(os.path.join(pack, 'hfpack', name), 'assets/hfpack/' + name, compress_type=zipfile.ZIP_STORED)
size = os.path.getsize(out)
print('%s: %.0f MB' % (out, size / 2**20))
if size >= 2**32: sys.exit('APK over 4 GB')
