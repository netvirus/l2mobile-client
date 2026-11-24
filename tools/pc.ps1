# Runs the mobile client on the PC in a window (1600x720, like the phone), with keyboard and mouse:
# W A S D run, Q/E turn the camera, mouse drag turns it, wheel zooms, click = tap, 1..0 and F1..F12 shortcuts,
# Shift+1..0 the second bar row, Tab next target, Space attack, F pick up, Esc cancel target, Enter chat,
# Alt+T status, Alt+V inventory, Alt+K skills, Alt+C actions, Alt+U quests, Alt+N clan, Alt+M map.
# The screen is saved every 4 s to tools\umodel-test\watch.png (to be looked at while playing).
# Several clients at once: -Variant god (game files in assets, the default) or hf (assets_hf), or -Assets <folder>.
# Build once, then start the others with -NoBuild (the first window keeps the dlls locked). Each variant other than
# god writes its own watch-<variant>.png.
# Usage: powershell -File D:\L2-MOBILE-CLIENT\tools\pc.ps1 [-Variant god|hf] [-Assets <folder>] [-NoBuild] [-NoWatch]
param([switch]$NoWatch, [switch]$NoBuild, [string]$Variant = 'god', [string]$Assets = '')
$tools = 'D:\L2-MOBILE-CLIENT\tools'
$env:DOTNET_ROOT = "$tools\dotnet"
$env:Path = "$tools\dotnet;$env:Path"
foreach ($v in 'L2_REPLAY', 'L2_REPLAY_SKIP', 'L2_SHOT', 'L2_QUIT', 'L2_CAM', 'L2_POS', 'L2_OPEN', 'L2_MODEL') { Remove-Item "Env:$v" -ErrorAction SilentlyContinue }
if (-not $Assets) { $Assets = if ($Variant -eq 'hf') { 'D:\L2-MOBILE-CLIENT\assets_hf' } else { 'D:\L2-MOBILE-CLIENT\assets' } }
if (-not (Test-Path $Assets)) { throw "No game files: $Assets" }
$env:L2_ASSETS = $Assets
if (-not $NoWatch) { $env:L2_WATCH = if ($Variant -eq 'god') { "$tools\umodel-test\watch.png" } else { "$tools\umodel-test\watch-$Variant.png" } }
if (-not $NoBuild) { & "$tools\dotnet\dotnet.exe" build D:\L2-MOBILE-CLIENT\app\L2Mobile.csproj -c Debug -v q | Select-String ' error ' }
Start-Process "$tools\godot\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64.exe" -ArgumentList '--path', 'D:\L2-MOBILE-CLIENT\app', '--resolution', '1600x720'
