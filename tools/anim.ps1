# Films hero moves in AnimeTool without disturbing the person at the computer (visible but unfocusable window, so the user can watch; keys pressed by code,
# the mouse is never captured):
#   powershell -File tools/anim.ps1 -Moves sidestep,backhop -Weapon sword [-Every 0.08] [-NoBuild] [-NoImport] [-Extra "--animetool-close"]
# -> bot_out/animetool/<move>_side.png, <move>_front.png (contact sheets) + report.txt (per-sample numbers)
param([string]$Moves = "all", [string]$Weapon = "", [double]$Every = 0.08, [switch]$NoBuild, [switch]$NoImport, [string]$Extra = "")
$ErrorActionPreference = "Continue"
Set-Location (Join-Path $PSScriptRoot "..")
$godot = $env:GODOT
if (-not $godot -and (Test-Path .devloop/godot_path.txt)) { $godot = (Get-Content .devloop/godot_path.txt -Raw).Trim() }
if (-not $NoBuild) { $b = dotnet build 2>&1 | Out-String; if ($LASTEXITCODE -ne 0) { $b -split "`n" | Select-String " error " | Select-Object -First 20; "BUILD_FAIL"; exit 1 } }
$cfg = "[display]`n`nwindow/size/no_focus=true`nwindow/size/initial_position_type=0`nwindow/size/initial_position=Vector2i(60, 60)`n"
[IO.File]::WriteAllText((Join-Path (Get-Location) "override.cfg"), $cfg)
$args2 = @("--path", ".", "--", "--animetool", "--animetool-shots=$Moves", "--animetool-every=$Every")
if ($Weapon) { $args2 += "--animetool-weapon=$Weapon" }
if ($Extra) { $args2 += ($Extra -split ' ') }
try {
  if (-not $NoImport) { & $godot --headless --path . --import 2>&1 | Select-String "ERROR" | Select-Object -First 5 }
  & $godot @args2 2>&1 | ForEach-Object { "$_" } | Out-File -Encoding utf8 animetool_log.txt
} finally { Remove-Item override.cfg -ErrorAction SilentlyContinue }
Get-Content animetool_log.txt | Select-String "SCRIPT ERROR|Unhandled|Exception|\[ANIMETOOL\]" | Select-Object -First 30
