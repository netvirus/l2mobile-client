# Builds a Godot .NET project to a debug APK, installs it on the connected phone and starts it.
# Usage: powershell -File D:\L2-MOBILE-CLIENT\tools\phone.ps1 [-Project D:\L2-MOBILE-CLIENT\app] [-Package org.l2mobile.client] [-NoBuild]
# The probe: -Project D:\L2-MOBILE-CLIENT\tools\probe -Package org.l2mobile.probe
param(
    [string]$Project = 'D:\L2-MOBILE-CLIENT\app',
    [string]$Package = 'org.l2mobile.client',
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'
$tools = 'D:\L2-MOBILE-CLIENT\tools'
$env:DOTNET_ROOT = "$tools\dotnet"
$env:Path = "$tools\dotnet;$env:Path"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$godot = "$tools\godot\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64_console.exe"
$adb = "$tools\android-sdk\platform-tools\adb.exe"
$apk = Join-Path $Project 'build.apk'

if (-not $NoBuild) {
    $started = Get-Date
    # Godot 4.7 often does not exit after a headless Android export, so wait for "[ DONE ]" in its log and stop it.
    $log = Join-Path $env:TEMP 'l2mobile-export.log'
    $p = Start-Process -FilePath $godot -ArgumentList '--headless', '--path', $Project, '--export-debug', 'Android', $apk `
        -RedirectStandardOutput $log -RedirectStandardError "$log.err" -PassThru -WindowStyle Hidden
    while (-not $p.HasExited -and -not (Select-String -Path $log -Pattern '\[ DONE \].*\bexport\b' -Quiet -ErrorAction SilentlyContinue)) {
        if (((Get-Date) - $started).TotalMinutes -gt 20) { break }
        Start-Sleep -Seconds 2
    }
    Start-Sleep -Seconds 2
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force }
    Select-String -Path $log -Pattern 'ERROR' | Where-Object { $_.Line -notmatch 'shutdown_adb|include_filter|exclude_filter|project icon' } | ForEach-Object Line
    if (-not (Test-Path $apk) -or (Get-Item $apk).LastWriteTime -lt $started) { throw "Export failed: $apk was not written (log: $log)" }
    "Built {0:N0} MB in {1:N0} s" -f ((Get-Item $apk).Length / 1MB), ((Get-Date) - $started).TotalSeconds
}

if (-not (& $adb devices | Select-String "`tdevice$")) { throw 'No phone: connect it by USB and allow USB debugging' }
& $adb install -r -d $apk | Select-Object -Last 1
& $adb logcat -c
& $adb shell monkey -p $Package -c android.intent.category.LAUNCHER 1 | Out-Null
Start-Sleep -Seconds 6
& $adb logcat -d -s godot:* | Select-Object -Last 20
& $adb logcat -d -b crash | Select-Object -First 5
