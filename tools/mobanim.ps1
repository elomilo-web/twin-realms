# Monster walk check: every enemy type walks back and forth (wander speed, then chase speed), as a local body and as an online puppet:
#   powershell -File tools/mobanim.ps1 [-NoBuild]
#   -> bot_out/mobanim/report.txt (per type: clip while moving, rate, ground speed, whether bones really moved), <type>_<n>.png, sheet_N.png
# The game window is opened on-screen at (60, 60) (the user watches) but unfocusable (a temporary override.cfg, removed afterwards), and the
# run never captures the mouse (MobAnimCheck.cs). Never --headless for the run: that mode has no renderer. Takes about 5-7 minutes.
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
  & $godot --path . -- --anim-mobs 2>&1 | ForEach-Object { "$_" } | Out-File -Encoding utf8 mobanim_log.txt
} finally { Remove-Item override.cfg -ErrorAction SilentlyContinue }
Get-Content mobanim_log.txt | Select-String "SCRIPT ERROR|Unhandled|Exception|\[MOBANIM\] .*(types at|threw|no player)" | Select-Object -First 12
if (Test-Path bot_out/mobanim/report.txt) { Get-Content bot_out/mobanim/report.txt | Select-Object -First 40 }
"MOBANIM: $((Get-ChildItem bot_out/mobanim/sheet_*.png -ErrorAction SilentlyContinue).Count) sheets, $((Get-ChildItem bot_out/mobanim/*.png -ErrorAction SilentlyContinue).Count) pictures in bot_out/mobanim/"
