# AUTOPLAY bot: plays the game like a person through every phase and reports bugs, glitches and improvements (docs/AUTOPLAY.md):
#   powershell -File tools/autoplay.ps1 [-NoBuild] [-Minutes 25] [-Only create,melee,...] [-Seed 1234]
#   -> bot_out/autoplay/<run>/report.txt, issues.json, timeline.txt, shots/*.png   (copied to bot_out/autoplay/latest/)
# Phases: create move camera melee skills build menus loot mount updraft town sleep death dungeon lair travel (all by default).
# The game window opens on-screen at (60, 60) (the user watches) but unfocusable (a temporary override.cfg, removed afterwards), and the
# run never captures the mouse (AutoPlay.cs). Never --headless: that mode has no renderer. A run that overstays its time by 6 minutes is
# killed from here; issues.json and timeline.txt are written as it goes, so even then the findings so far are kept.
param([switch]$NoBuild, [double]$Minutes = 25, [string]$Only = "", [int]$Seed = -1)
$ErrorActionPreference = "Continue"
Set-Location (Join-Path $PSScriptRoot "..")
$godot = $env:GODOT
if (-not $godot -and (Test-Path .devloop/godot_path.txt)) { $godot = (Get-Content .devloop/godot_path.txt -Raw).Trim() }
if (-not $godot) { "GODOT path unknown: set `$env:GODOT or .devloop/godot_path.txt"; exit 1 }
if (-not $NoBuild) { $b = dotnet build 2>&1 | Out-String; if ($LASTEXITCODE -ne 0) { $b -split "`n" | Select-String " error " | Select-Object -First 20; "BUILD_FAIL"; exit 1 } }
if ($Seed -lt 0) { $Seed = Get-Random -Minimum 1 -Maximum 99999 }
$inv = [Globalization.CultureInfo]::InvariantCulture
$gameArgs = @("--path", ".", "--", "--autoplay=$Seed", ("--autoplay-minutes=" + $Minutes.ToString($inv)))
if ($Only -ne "") { $gameArgs += "--autoplay-only=$($Only -replace '\s', '')" }
$cfg = "[display]`n`nwindow/size/always_on_top=true`nwindow/size/initial_position_type=0`nwindow/size/initial_position=Vector2i(60, 60)`n"
[IO.File]::WriteAllText((Join-Path (Get-Location) "override.cfg"), $cfg)
$killed = $false
try {
  & $godot --headless --path . --import 2>&1 | Select-String "ERROR" | Select-Object -First 5
  "AUTOPLAY: seed $Seed, $Minutes min$(if ($Only) { ", only $Only" })"
  $p = Start-Process -FilePath $godot -ArgumentList $gameArgs -NoNewWindow -PassThru -RedirectStandardOutput autoplay_log.txt -RedirectStandardError autoplay_err.txt
  $limitMs = [int](($Minutes + 6) * 60000)
  if (-not $p.WaitForExit($limitMs)) { $killed = $true; try { $p.Kill() } catch { }; "AUTOPLAY: the game overstayed $([int]($Minutes + 6)) min and was killed (the findings so far are in its run folder)" }
} finally { Remove-Item override.cfg -ErrorAction SilentlyContinue }
Get-Content autoplay_log.txt, autoplay_err.txt -ErrorAction SilentlyContinue | Select-String "Unhandled|\[AUTOPLAY\] (done|ISSUE \[critical\]|phase .*fps)" | Select-Object -First 40 | ForEach-Object { $_.Line }
$latest = "bot_out/autoplay/latest"
if ($killed) {
  $run = Get-ChildItem bot_out/autoplay -Directory | Where-Object { $_.Name -ne "latest" } | Sort-Object LastWriteTime -Descending | Select-Object -First 1
  if ($run) { "AUTOPLAY: partial results in $($run.FullName) (issues.json, timeline.txt)" }
} elseif (Test-Path "$latest/report.txt") {
  Get-Content "$latest/report.txt" | Select-Object -First 80
  "AUTOPLAY: full report $latest/report.txt, $((Get-ChildItem "$latest/shots/*.png" -ErrorAction SilentlyContinue).Count) shots"
} else { "AUTOPLAY: no report written (see autoplay_log.txt)" }
