# Frame-time bench: six fixed segments (town, flight over open land, forest, a 25-monster fight with spells, a dungeon floor, the town at night),
# each warmed up then measured (data/perf.json bench), with FPS, 1% / 0.1% lows, frame time percentiles, Godot monitors, GC and the per-system
# script times of the frame profiler (scripts/Prof.cs):
#   powershell -File tools/perf.ps1 [-Tag before] [-NoBuild] [-Size 1920x1080] [-Quality -1] [-Scale 1] [-Only town,fight]
#   -> bot_out/perf/<tag>.txt (tables) and <tag>.json (for comparing runs)
# -Quality -1 = Auto (the game's own pick for the window size), 0..3 = Low..Ultra; -Scale = 3D render scale with a fixed quality.
# The game window is opened on-screen at (60, 60) but unfocusable (a temporary override.cfg, removed afterwards), and the run never captures
# the mouse (PerfBench.cs). Never --headless: that mode has no renderer. VSync and the frame cap are off for the run. About 2-3 minutes.
param([string]$Tag = "run", [switch]$NoBuild, [string]$Size = "1920x1080", [int]$Quality = -1, [double]$Scale = 1.0, [string]$Only = "")
$ErrorActionPreference = "Continue"
Set-Location (Join-Path $PSScriptRoot "..")
$godot = $env:GODOT
if (-not $godot -and (Test-Path .devloop/godot_path.txt)) { $godot = (Get-Content .devloop/godot_path.txt -Raw).Trim() }
if (-not $NoBuild) { $b = dotnet build 2>&1 | Out-String; if ($LASTEXITCODE -ne 0) { $b -split "`n" | Select-String " error " | Select-Object -First 20; "BUILD_FAIL"; exit 1 } }
$cfg = "[display]`n`nwindow/size/no_focus=true`nwindow/size/initial_position_type=0`nwindow/size/initial_position=Vector2i(60, 60)`n"
[IO.File]::WriteAllText((Join-Path (Get-Location) "override.cfg"), $cfg)
$args2 = @("--path", ".", "--", "--perf-bench", "--perf-tag=$Tag", "--perf-size=$Size", "--perf-quality=$Quality", ("--perf-scale=" + $Scale.ToString([Globalization.CultureInfo]::InvariantCulture)))
if ($Only) { $args2 += "--perf-only=$Only" }
try {
  & $godot --headless --path . --import 2>&1 | Select-String "ERROR" | Select-Object -First 5
  & $godot @args2 2>&1 | ForEach-Object { "$_" } | Out-File -Encoding utf8 perf_log.txt
} finally { Remove-Item override.cfg -ErrorAction SilentlyContinue }
Get-Content perf_log.txt | Select-String "SCRIPT ERROR|Unhandled|Exception|\[PERF\]" | Select-Object -First 30
if (Test-Path "bot_out/perf/$Tag.txt") { Get-Content "bot_out/perf/$Tag.txt" } else { "PERF: no report (see perf_log.txt)" }
