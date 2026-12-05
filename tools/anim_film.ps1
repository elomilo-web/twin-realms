# One swing filmed on the hero without disturbing the person at the computer (visible but unfocusable window, so the user can watch; the mouse is never taken):
#   powershell -File tools/anim_film.ps1 -Id slashA [-Tag before] [-Bake] [-Build]
# -> bot_out/animetool/loop/<id>_<tag>.png (16 poses from the side, 16 from the front three-quarter) and the blade scan line.
# -Bake first re-imports and re-bakes the clip library (after a new export from Blender). Two-handed ids (th*) are filmed with a greatsword.
param([string]$Id, [string]$Tag = "now", [switch]$Bake, [switch]$Build)
$ErrorActionPreference = "Continue"
Set-Location (Join-Path $PSScriptRoot "..")
$godot = $env:GODOT
if (-not $godot -and (Test-Path .devloop/godot_path.txt)) { $godot = (Get-Content .devloop/godot_path.txt -Raw).Trim() }
if ($Build) { $b = dotnet build 2>&1 | Out-String; if ($LASTEXITCODE -ne 0) { $b -split "`n" | Select-String " error " | Select-Object -First 20; "BUILD_FAIL"; exit 1 } }
if ($Bake) {
  & $godot --headless --path . --import 2>&1 | Select-String "ERROR" | Select-Object -First 3
  & $godot --headless --path . -- --bake-anims 2>&1 | Select-String "baked|ERROR" | Select-Object -First 3
}
# the kit is forced, so the pictures do not depend on what the saved hero has equipped
$extra = @(); if ($Id -cmatch "^th[A-Z]") { $extra += "--animetool-weapon=greatsword" } elseif ($Id -in "jab", "bash") { $extra += "--animetool-weapon=unarmed"; $extra += "--animetool-noshield" } else { $extra += "--animetool-weapon=sword"; $extra += "--animetool-shield" }
[IO.File]::WriteAllText((Join-Path (Get-Location) "override.cfg"), "[display]`n`nwindow/size/no_focus=true`nwindow/size/initial_position_type=0`nwindow/size/initial_position=Vector2i(60, 60)`n")
try { & $godot --path . -- --animetool "--animetool-clips=atk_$Id" @extra 2>&1 | ForEach-Object { "$_" } | Out-File -Encoding utf8 animetool_log.txt } finally { Remove-Item override.cfg -ErrorAction SilentlyContinue }
Get-Content animetool_log.txt | Select-String "SCRIPT ERROR|Unhandled|Exception|no clip" | Select-Object -First 5
Get-Content animetool_log.txt | Select-String "ANIMETOOL\] scan" | ForEach-Object { "$_" }
New-Item -ItemType Directory -Force bot_out/animetool/loop | Out-Null
$src = "bot_out/animetool/clip_atk_$Id.png"; if (Test-Path $src) { Copy-Item $src "bot_out/animetool/loop/${Id}_$Tag.png" -Force; "sheet: bot_out/animetool/loop/${Id}_$Tag.png" } else { "NO SHEET" }