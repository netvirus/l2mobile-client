# Copies the server geodata (GeoData\*_conv.dat, about 1.1 GB) to the phone, where the client reads the ground from.
# Usage: powershell -File D:\L2-MOBILE-CLIENT\tools\push-geo.ps1
$ErrorActionPreference = 'Stop'
$adb = 'D:\L2-MOBILE-CLIENT\tools\android-sdk\platform-tools\adb.exe'
$target = '/sdcard/Android/data/org.l2mobile.client/files/geo'
if (-not (& $adb devices | Select-String "`tdevice$")) { throw 'No phone: connect it by USB and allow USB debugging' }
& $adb shell mkdir -p $target
$files = Get-ChildItem 'C:\Games\L2OFF_HF_GOD_PTS_SERVER\GeoData' -Filter '*_conv.dat'
$present = @{}
& $adb shell "ls -l $target" | ForEach-Object { $p = ($_ -split '\s+'); if ($p.Count -ge 8) { $present[$p[-1]] = [long]$p[4] } }
$i = 0
foreach ($f in $files) {
    $i++
    if ($present[$f.Name] -eq $f.Length) { continue }
    & $adb push -q $f.FullName "$target/$($f.Name)" | Out-Null
    if ($i % 20 -eq 0) { "$i / $($files.Count)" }
}
# folders made by adb (owner shell, drwxrws---) are closed to the app: open them
& $adb shell chmod -R a+rwX $target
"geodata on the phone: " + (& $adb shell "ls $target | wc -l") + " files"
