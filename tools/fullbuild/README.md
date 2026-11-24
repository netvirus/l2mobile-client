# Full APK (game files inside)

The working copy of the build lives in `D:\L2-MOBILE-CLIENT-GODCLIENT` (the scripts use that path); this folder is the
versioned copy of everything that is not in the main project.

- `build-full.ps1` - the whole build: packs `assets` (packer), Godot export of `GODCLIENT\app`, inserts the paks into
  the APK (`inject.py`), signs with `tools\android-debug.keystore` (apksigner, v2+v3), checks every file byte for byte
  (`packer verify`), moves the APK to `releases\l2mobile-<version>.apk` and adds a line under "GoD" in
  `releases\README.md`. Version `<set>-<yyyy.MM.dd>.<N>`, versionCode `yyMMddNN`, N counted from `releases`.
  Run: `powershell -File D:\L2-MOBILE-CLIENT-GODCLIENT\tools\build-full.ps1 -Repack -AssetsVersion god-<yyyy-MM-dd>`
  (`-DryRun` prints the version). About 35 min with `-Repack` (packing ~21 min), ~14 min without.
- `packer/` - `pack <assets> <out> <set version>`: Brotli (quality 6, window 24), one solid stream per pak of
  <= 768 MB raw, format `L2HP2`; `verify <apk> <assets>`.
- `inject.py` - appends the paks as stored zip entries; keeps the APK zip32 (APK signing rejects ZIP64), fails at 4 GB.
- `app-patch/` - what the full build adds to the main app: `AssetUnpack.cs` (unpacks `res://hfpack` into
  `/sdcard/Android/data/org.l2mobile.client/files/assets` on the first start, or when the set version changes) and
  `patch.py` (`Main._Ready` -> unpack then `Start()`, version label on the login screen, `Assets.AndroidRoot()` with a
  fallback to the private folder). After `patch.py`, `CrashReport.Install()` is moved to the top of `_Ready`.

Refresh before a build: mirror `app` (without `.godot`, `build.apk*`, `AssetUnpack.cs`), `src`, `spec` into GODCLIENT,
copy `AssetUnpack.cs`, run `patch.py`. Limits: APK < 4 GiB (2026-11-14: 3927 MB, ~170 MB left), each pak < 2 GB.
A new set version (`-AssetsVersion`) makes phones unpack again; reuse the old paks only when `assets` did not change.

2026-11-15: the assets no longer fit (4482 MB of paks + 100 MB code > 4 GiB). Replaced by the asset sync
(`tools\assetsync`, `tools\build-apk.ps1`); `app-patch\patch.py` does not apply to the Main.cs with AssetSync.
