# Builds the APK for players: code only (~100 MB); the game files come from the file server at the first start
# (app\scripts\AssetSync.cs, list published by tools\assetsync\publish.sh). Version <variant>-<yyyy.MM.dd>.<N> as the
# full builds (N: the day's build number, from the files in releases); versionName and the login screen show it.
# The APK goes to releases\l2mobile-<version>.apk with a line under "GoD" in releases\README.md.
# Usage: powershell -File D:\L2-MOBILE-CLIENT\tools\build-apk.ps1 -AssetsUrl http://<host>:<port> [-DryRun]
# project.godot and export_presets.cfg get the version and the URL only for the export and are put back after it.
# Does not touch the phone.
param(
    [Parameter(Mandatory = $true)][string]$AssetsUrl,
    [string]$Variant = 'god',
    [string]$Project = 'D:\L2-MOBILE-CLIENT\app',
    [switch]$DryRun
)
$started = Get-Date
$ErrorActionPreference = 'Stop'
$releases = 'D:\L2-MOBILE-CLIENT\releases'
$tools = 'D:\L2-MOBILE-CLIENT\tools'

$day = $started.ToString('yyyy.MM.dd')
$used = @(Get-ChildItem $releases -Recurse -Filter "l2mobile-$Variant-$day.*.apk" |
    ForEach-Object { if ($_.Name -match '\.(\d+)\.apk$') { [int]$Matches[1] } })
$n = if ($used.Count) { ($used | Measure-Object -Maximum).Maximum + 1 } else { 1 }
if ($n -gt 99) { throw "too many builds today: $n" }
$Version = "$Variant-$day.$n"
$code = [int]($started.ToString('yyMMdd') + $n.ToString('00'))
$Out = "$releases\l2mobile-$Version.apk"
"version $Version (versionCode $code), files from $AssetsUrl -> $Out"
if ($DryRun) { return }

$env:DOTNET_ROOT = "$tools\dotnet"
$env:Path = "$tools\dotnet;$env:Path"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:JAVA_HOME = "$tools\jdk17"
$godot = "$tools\godot\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64_console.exe"
$bt = "$tools\android-sdk\build-tools\35.0.1"
$apk = Join-Path $Project 'build.apk'
$utf8 = New-Object System.Text.UTF8Encoding $false
$presets = "$Project\export_presets.cfg"
$settings = "$Project\project.godot"
$keepPresets = [IO.File]::ReadAllText($presets)
$keepSettings = [IO.File]::ReadAllText($settings)
try {
    $text = $keepPresets -replace '(?m)^version/code=.*$', "version/code=$code" -replace '(?m)^version/name=.*$', "version/name=`"$Version`""
    [IO.File]::WriteAllText($presets, $text, $utf8)
    $text = $keepSettings
    if ($text -match '(?m)^config/version=') { $text = $text -replace '(?m)^config/version=.*$', "config/version=`"$Version`"" }
    else { $text = $text -replace '(?m)^(config/name=.*)$', "`$1`nconfig/version=`"$Version`"" }
    if ($text -match '(?m)^assets_url=') { $text = $text -replace '(?m)^assets_url=.*$', "assets_url=`"$AssetsUrl`"" }
    else { $text = $text.TrimEnd("`n") + "`n`n[l2]`n`nassets_url=`"$AssetsUrl`"`n" }
    [IO.File]::WriteAllText($settings, $text, $utf8)
    # Godot 4.7 may not exit after a headless Android export: wait for "[ DONE ] export" in its log
    $log = Join-Path $env:TEMP 'l2mobile-release-export.log'
    $p = Start-Process -FilePath $godot -ArgumentList '--headless', '--path', $Project, '--export-debug', 'Android', $apk `
        -RedirectStandardOutput $log -RedirectStandardError "$log.err" -PassThru -WindowStyle Hidden
    while (-not $p.HasExited -and -not (Select-String -Path $log -Pattern '\[ DONE \].*export' -Quiet -ErrorAction SilentlyContinue)) {
        if (((Get-Date) - $p.StartTime).TotalMinutes -gt 20) { break }
        Start-Sleep -Seconds 2
    }
    Start-Sleep -Seconds 2
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force }
}
finally {
    [IO.File]::WriteAllText($presets, $keepPresets, $utf8)
    [IO.File]::WriteAllText($settings, $keepSettings, $utf8)
}
Select-String -Path $log -Pattern 'ERROR' | Where-Object { $_.Line -notmatch 'shutdown_adb|include_filter|exclude_filter|project icon' } | ForEach-Object Line
if (-not (Test-Path $apk) -or (Get-Item $apk).LastWriteTime -lt $started) { throw "Export failed: $apk was not written (log: $log)" }

# the same debug key as every earlier build: install -r over them works
Copy-Item $apk $Out
& "$bt\apksigner.bat" sign --ks "$tools\android-debug.keystore" --ks-pass pass:android --ks-key-alias androiddebugkey --v4-signing-enabled false $Out
if ($LASTEXITCODE) { throw 'apksigner sign failed' }
& "$bt\apksigner.bat" verify $Out
if ($LASTEXITCODE) { throw 'apksigner verify failed' }

$mb = (Get-Item $Out).Length / 1MB
$entry = "- ``l2mobile-$Version.apk`` (versionCode $code, {0:N0} МБ, собрана {1:yyyy-MM-dd HH:mm}) — только код; игровые файлы " +
         "скачиваются при первом запуске с ``$AssetsUrl``. Установка: ``tools\android-sdk\platform-tools\adb.exe install -r releases\l2mobile-$Version.apk``.`n"
$entry = $entry -f $mb, $started
$readme = [IO.File]::ReadAllText("$releases\README.md")
$at = $readme.IndexOf("## GoD")
if ($at -ge 0) { $at = $readme.IndexOf("`n`n", $at) + 2; $readme = $readme.Insert($at, $entry) }
else { $readme = $readme.TrimEnd("`n") + "`n`n" + $entry }
[IO.File]::WriteAllText("$releases\README.md", $readme, $utf8)
"APK {0:N0} MB in {1:N0} s: {2}" -f $mb, ((Get-Date) - $started).TotalSeconds, $Out
