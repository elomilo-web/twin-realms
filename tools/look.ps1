# Photographs the hero's model in AnimeTool without disturbing the person at the computer:
#   powershell -File tools/look.ps1            -> bot_out/animetool/look_<pose>.png (front, three-quarter, side, back, face x 2)
# The game window is opened on-screen (the user watches) but unfocusable (a temporary override.cfg, removed afterwards), and this mode never captures
# the mouse (AnimeTool.Quiet). Godot cannot take pictures with --headless: that mode has no renderer.
#   powershell -File tools/look.ps1 -Race beastkin   -> the same for another race (tails, ears, horns)
param([switch]$NoBuild, [string]$Race = "")
$ErrorActionPreference = "Continue"
Set-Location (Join-Path $PSScriptRoot "..")
$godot = $env:GODOT
if (-not $godot -and (Test-Path .devloop/godot_path.txt)) { $godot = (Get-Content .devloop/godot_path.txt -Raw).Trim() }
if (-not $NoBuild) { $b = dotnet build 2>&1 | Out-String; if ($LASTEXITCODE -ne 0) { $b -split "`n" | Select-String " error " | Select-Object -First 20; "BUILD_FAIL"; exit 1 } }
$cfg = "[display]`n`nwindow/size/always_on_top=true`nwindow/size/initial_position_type=0`nwindow/size/initial_position=Vector2i(60, 60)`n"
[IO.File]::WriteAllText((Join-Path (Get-Location) "override.cfg"), $cfg)
try {
  & $godot --headless --path . --import 2>&1 | Select-String "ERROR" | Select-Object -First 5
  $extra = @(); if ($Race -ne "") { $extra += "--animetool-race=$Race" }
  & $godot --path . -- --animetool --animetool-look @extra 2>&1 | ForEach-Object { "$_" } | Out-File -Encoding utf8 animetool_log.txt
} finally { Remove-Item override.cfg -ErrorAction SilentlyContinue }
Get-Content animetool_log.txt | Select-String "SCRIPT ERROR|Unhandled|Exception" | Select-Object -First 5
# cut each sheet into the body views and the two face views (smaller pictures to look at)
Add-Type -AssemblyName System.Drawing
Get-ChildItem bot_out/animetool/look_*.png | Where-Object { $_.BaseName -notmatch '_(body|face)$' } | ForEach-Object {
  $src = [System.Drawing.Image]::FromFile($_.FullName); $w = [int]($src.Width / 6)
  foreach ($part in @(@{ n = "body"; k = 0, 1, 2, 3 }, @{ n = "face"; k = 4, 5 })) {
    $dst = New-Object System.Drawing.Bitmap ($w * $part.k.Count), $src.Height; $g = [System.Drawing.Graphics]::FromImage($dst); $i = 0
    foreach ($k in $part.k) { $g.DrawImage($src, (New-Object System.Drawing.Rectangle ($i * $w), 0, $w, $src.Height), (New-Object System.Drawing.Rectangle ($k * $w), 0, $w, $src.Height), [System.Drawing.GraphicsUnit]::Pixel); $i++ }
    $g.Dispose(); $dst.Save((Join-Path $_.DirectoryName ($_.BaseName + "_" + $part.n + ".png"))); $dst.Dispose()
  }
  $src.Dispose()
}
"LOOK: $((Get-ChildItem bot_out/animetool/look_*.png).Count) pictures in bot_out/animetool/"
