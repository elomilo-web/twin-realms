# Photographs the overworld at 8 times of day from 6 fixed viewpoints, to judge and tune the light (data/lighting.json):
#   powershell -File tools/scenery.ps1 [-NoBuild]
#   -> bot_out/scenery/<time>_<view>.png, sheet_<time>.png (one contact sheet per time), report.txt (luminance, contrast, saturation, sky/ground colour)
# The game window is opened on-screen (the user watches) but unfocusable (a temporary override.cfg, removed afterwards), and the run never
# captures the mouse (SceneryShots.cs). Godot cannot take pictures with --headless: that mode has no renderer. Takes about 2-3 minutes.
param([switch]$NoBuild)
$ErrorActionPreference = "Continue"
Set-Location (Join-Path $PSScriptRoot "..")
$godot = $env:GODOT
if (-not $godot -and (Test-Path .devloop/godot_path.txt)) { $godot = (Get-Content .devloop/godot_path.txt -Raw).Trim() }
if (-not $NoBuild) { $b = dotnet build 2>&1 | Out-String; if ($LASTEXITCODE -ne 0) { $b -split "`n" | Select-String " error " | Select-Object -First 20; "BUILD_FAIL"; exit 1 } }
$cfg = "[display]`n`nwindow/size/no_focus=true`nwindow/size/initial_position_type=0`nwindow/size/initial_position=Vector2i(60, 60)`n"
[IO.File]::WriteAllText((Join-Path (Get-Location) "override.cfg"), $cfg)
try {
  & $godot --headless --path . --import 2>&1 | Select-String "ERROR" | Select-Object -First 5
  & $godot --path . -- --scenery-shots 2>&1 | ForEach-Object { "$_" } | Out-File -Encoding utf8 scenery_log.txt
} finally { Remove-Item override.cfg -ErrorAction SilentlyContinue }
Get-Content scenery_log.txt | Select-String "SCRIPT ERROR|Unhandled|Exception|\[SCENERY\] .*(views|threw|no player)" | Select-Object -First 8
if (Test-Path bot_out/scenery/report.txt) { Get-Content bot_out/scenery/report.txt }
"SCENERY: $((Get-ChildItem bot_out/scenery/*.png -ErrorAction SilentlyContinue).Count) pictures in bot_out/scenery/"
