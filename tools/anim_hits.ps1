# Writes the hit moments from tools/blender_anim/attack_table.json into data/avatar.json attackAnims (after a rebuild in Blender).
Set-Location (Join-Path $PSScriptRoot "..")
$f = Join-Path (Get-Location) "data\avatar.json"; $t = [IO.File]::ReadAllText($f); $n = 0
$tbl = Get-Content tools\blender_anim\attack_table.json -Raw | ConvertFrom-Json
foreach ($p in $tbl.PSObject.Properties) {
  $hit = ([double]$p.Value[1]).ToString('0.###', [Globalization.CultureInfo]::InvariantCulture)
  $rx = [regex]('"' + [regex]::Escape($p.Name) + '":\s*\{[^}]*\}'); $val = '"' + $p.Name + '": { "clip": "' + $p.Value[0] + '", "hit": ' + $hit + ' }'
  $m = $rx.Match($t); if ($m.Success -and $m.Value -ne $val) { $t = $rx.Replace($t, $val, 1); $n++ }
}
if ($n) { [IO.File]::WriteAllText($f, $t) }
"hits updated: $n"
