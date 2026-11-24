# Builds the full GODCLIENT APK: code (Godot export of app\) + the GoD game files (D:\L2-MOBILE-CLIENT\assets) inside it.
# The game unpacks them into its folder on the phone at the first start (app\scripts\AssetUnpack.cs).
# Every build gets a version <variant>-<yyyy.MM.dd>.<N> (N: the day's build number, from the files in releases):
# versionName and the login screen show it, versionCode = yyMMddNN (higher = newer). The APK goes to
# D:\L2-MOBILE-CLIENT\releases\l2mobile-<version>.apk with a line in releases\README.md.
# Usage: powershell -File D:\L2-MOBILE-CLIENT-GODCLIENT\tools\build-full.ps1 [-Repack] [-DryRun]
#   -Repack: pack the game files again (else the paks in pack-br are reused; their set version is god-<yyyy-MM-dd>
#            of the day they were packed: the phone unpacks the files again only when that changes)
#   -AssetsVersion: the packed set's version (with -Repack), e.g. god-2026-11-12b for a second set of the day
#   -DryRun: print the version the build would get and stop
# Does not touch the phone.
param(
    [string]$Variant = 'god',
    [switch]$Repack,
    [switch]$DryRun,
    [string]$AssetsVersion = ""   # the set version for -Repack (default god-<yyyy-MM-dd>); a new one makes the phone unpack again
)
$started = Get-Date
$ErrorActionPreference = 'Stop'
$releases = 'D:\L2-MOBILE-CLIENT\releases'

# 0. version: the day's next number
$day = $started.ToString('yyyy.MM.dd')
$used = @(Get-ChildItem $releases -Recurse -Filter "l2mobile-$Variant-$day.*.apk" |
    ForEach-Object { if ($_.Name -match '\.(\d+)\.apk$') { [int]$Matches[1] } })
# the first GoD build of 2026-11-12 was named before this scheme (= god-2026.11.12.1)
if (Test-Path "$releases\l2mobile-${Variant}client-$($started.ToString('yyyy-MM-dd')).apk") { $used += 1 }
$n = if ($used.Count) { ($used | Measure-Object -Maximum).Maximum + 1 } else { 1 }
if ($n -gt 99) { throw "too many builds today: $n" }
$Version = "$Variant-$day.$n"
$code = [int]($started.ToString('yyMMdd') + $n.ToString('00'))
$Out = "$releases\l2mobile-$Version.apk"
"version $Version (versionCode $code) -> $Out"
if ($DryRun) { return }
$root = 'D:\L2-MOBILE-CLIENT-GODCLIENT'
$tools = 'D:\L2-MOBILE-CLIENT\tools'
$Project = "$root\app"
$env:DOTNET_ROOT = "$tools\dotnet"
$env:Path = "$tools\dotnet;$env:Path"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:JAVA_HOME = "$tools\jdk17"
$godot = "$tools\godot\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64_console.exe"
$bt = "$tools\android-sdk\build-tools\35.0.1"
$apk = Join-Path $Project 'build.apk'
$assets = 'D:\L2-MOBILE-CLIENT\assets'
$pack = "$root\pack-br"

# 1. game files -> paks (once; -Repack to redo). Brotli, solid per pak (tools\packer): deflate per file
#    (tools\pack_hf.py, as in the HF build) leaves the GoD set over the 4 GB zip limit.
if ($Repack -or -not (Test-Path "$pack\hfpack\manifest.txt")) {
    if ($Repack -and (Test-Path "$pack\hfpack")) { Remove-Item "$pack\hfpack" -Recurse -Force }
    if (-not $AssetsVersion) { $AssetsVersion = "$Variant-$($started.ToString('yyyy-MM-dd'))" }
    & dotnet run -c Release --project "$root\tools\packer" -- pack $assets $pack $AssetsVersion
    if ($LASTEXITCODE) { throw 'pack failed' }
}
$assetsVersion = (Get-Content "$pack\hfpack\manifest.txt" -TotalCount 1).Split(' ')[0]

# 2. code: the version into the APK (versionCode/versionName) and the game (login screen), then the Godot export
#    (as tools\phone.ps1: Godot 4.7 may not exit after a headless Android export)
$utf8 = New-Object System.Text.UTF8Encoding $false
$presets = "$Project\export_presets.cfg"
$text = [IO.File]::ReadAllText($presets) -replace '(?m)^version/code=.*$', "version/code=$code" -replace '(?m)^version/name=.*$', "version/name=`"$Version`""
[IO.File]::WriteAllText($presets, $text, $utf8)
$settings = "$Project\project.godot"
$text = [IO.File]::ReadAllText($settings)
if ($text -match '(?m)^config/version=') { $text = $text -replace '(?m)^config/version=.*$', "config/version=`"$Version`"" }
else { $text = $text -replace '(?m)^(config/name=.*)$', "`$1`nconfig/version=`"$Version`"" }
[IO.File]::WriteAllText($settings, $text, $utf8)
$log =Join-Path $env:TEMP 'l2mobile-godclient-export.log'
$p = Start-Process -FilePath $godot -ArgumentList '--headless', '--path', $Project, '--export-debug', 'Android', $apk `
    -RedirectStandardOutput $log -RedirectStandardError "$log.err" -PassThru -WindowStyle Hidden
while (-not $p.HasExited -and -not (Select-String -Path $log -Pattern '\[ DONE \].*\bexport\b' -Quiet -ErrorAction SilentlyContinue)) {
    if (((Get-Date) - $p.StartTime).TotalMinutes -gt 20) { break }   # from the export's start (packing may take 20+ min)
    Start-Sleep -Seconds 2
}
Start-Sleep -Seconds 2
if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force }
Select-String -Path $log -Pattern 'ERROR' | Where-Object { $_.Line -notmatch 'shutdown_adb|include_filter|exclude_filter|project icon' } | ForEach-Object Line
if (-not (Test-Path $apk) -or (Get-Item $apk).LastWriteTime -lt $started) { throw "Export failed: $apk was not written (log: $log)" }
"code APK {0:N0} MB" -f ((Get-Item $apk).Length / 1MB)

# 3. paks into the APK, align, sign with the same debug key as the other builds (install -r over them works)
$raw = "$root\full-unsigned.apk"
& python -I "$root\tools\inject.py" $apk $pack $raw
if ($LASTEXITCODE) { throw 'inject failed' }
# apksigner aligns the stored entries itself (zipalign.exe is not trusted past 2 GB); no v4 (.idsig) file
$signed = "$root\l2mobile-build.apk"
Move-Item $raw $signed -Force
& "$bt\apksigner.bat" sign --ks "$tools\android-debug.keystore" --ks-pass pass:android --ks-key-alias androiddebugkey --v4-signing-enabled false $signed
if ($LASTEXITCODE) { throw 'apksigner sign failed' }
& "$bt\apksigner.bat" verify --verbose $signed | Select-Object -First 6
# every file in the APK's paks equals the source folder
& dotnet run -c Release --project "$root\tools\packer" -- verify $signed $assets
if ($LASTEXITCODE) { throw 'verify failed' }

# 4. into releases (same disk: a move) with a line in its README
Move-Item $signed $Out
$mb = (Get-Item $Out).Length / 1MB
$line = "`n- ``l2mobile-$Version.apk`` (versionCode $code, {0:N1} ГБ, собрана {1:yyyy-MM-dd HH:mm}) — GoD одним файлом, " +
        "ресурсы ``$assetsVersion`` внутри. Установка: ``tools\android-sdk\platform-tools\adb.exe install -r releases\l2mobile-$Version.apk``.`n"
# newest first, under the GoD heading (at the end if there is none)
$readme = [IO.File]::ReadAllText("$releases\README.md")
$entry = ($line -f ($mb / 1024), $started).Trim("`n") + "`n"
$at = $readme.IndexOf("## GoD")
if ($at -ge 0) { $at = $readme.IndexOf("`n`n", $at) + 2; $readme = $readme.Insert($at, $entry) }
else { $readme = $readme.TrimEnd("`n") + "`n`n" + $entry }
[IO.File]::WriteAllText("$releases\README.md", $readme, $utf8)
"full APK {0:N0} MB in {1:N0} s: {2}" -f $mb, ((Get-Date) - $started).TotalSeconds, $Out
