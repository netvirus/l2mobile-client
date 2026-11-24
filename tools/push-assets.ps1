# Copies the graphics converted from the HF client (D:\L2-MOBILE-CLIENT\assets, about 2 GB) to the phone.
# Only new and changed files are sent (adb push --sync), so repeated runs are quick.
# Usage: powershell -File D:\L2-MOBILE-CLIENT\tools\push-assets.ps1
$ErrorActionPreference = 'Stop'
$adb = 'D:\L2-MOBILE-CLIENT\tools\android-sdk\platform-tools\adb.exe'
$target = '/sdcard/Android/data/org.l2mobile.client/files/assets'
if (-not (& $adb devices | Select-String "`tdevice$")) { throw 'No phone: connect it by USB and allow USB debugging' }
& $adb shell mkdir -p $target
$started = Get-Date
foreach ($dir in Get-ChildItem 'D:\L2-MOBILE-CLIENT\assets' -Directory) {
    $t = Get-Date
    & $adb push --sync $dir.FullName "$target/" | Select-Object -Last 1
    "{0}: {1:N0} s" -f $dir.Name, ((Get-Date) - $t).TotalSeconds
}
# folders made by adb (owner shell, drwxrws---) are closed to the app: open them
& $adb shell chmod -R a+rwX $target
"done in {0:N0} s" -f ((Get-Date) - $started).TotalSeconds
