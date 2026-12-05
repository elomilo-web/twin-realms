# Measures real attack timings (hero light chains + heavy per weapon class, monster blows) without disturbing the person at the computer:
#   powershell -File tools/timing.ps1 [-Weapons sword,dagger] [-Mobs orcWarrior,wolf] [-NoBuild]   -> bot_out/animetool/timing.txt
# The game window is opened on-screen (the user watches) but unfocusable (a temporary override.cfg, removed afterwards); the run never captures the mouse
# (AnimeTool --animetool-timing presses the game's actions by code through Player.BotKeys).
param([string]$Weapons = "", [string]$Mobs = "", [switch]$NoBuild)
$ErrorActionPreference = "Continue"
Set-Location (Join-Path $PSScriptRoot "..")
$godot = $env:GODOT
if (-not $godot -and (Test-Path .devloop/godot_path.txt)) { $godot = (Get-Content .devloop/godot_path.txt -Raw).Trim() }
if (-not $NoBuild) { $b = dotnet build 2>&1 | Out-String; if ($LASTEXITCODE -ne 0) { $b -split "`n" | Select-String " error " | Select-Object -First 20; "BUILD_FAIL"; exit 1 } }
$cfg = "[display]`n`nwindow/size/no_focus=true`nwindow/size/initial_position_type=0`nwindow/size/initial_position=Vector2i(60, 60)`n"
[IO.File]::WriteAllText((Join-Path (Get-Location) "override.cfg"), $cfg)
$a = @("--animetool", $(if ($Weapons) { "--animetool-timing=$Weapons" } else { "--animetool-timing" }))
if ($Mobs) { $a += "--animetool-mobs=$Mobs" }
try {
  & $godot --path . -- @a 2>&1 | ForEach-Object { "$_" } | Out-File -Encoding utf8 animetool_log.txt
} finally { Remove-Item override.cfg -ErrorAction SilentlyContinue }
Get-Content animetool_log.txt | Select-String "SCRIPT ERROR|Unhandled|Exception" | Select-Object -First 5
if (Test-Path bot_out/animetool/timing.txt) { Get-Content bot_out/animetool/timing.txt } else { "no timing.txt" }
