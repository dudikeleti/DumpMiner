# Aggregate <WorkDir>\results.csv and every summary.md into <WorkDir>\results.md
param([string]$WorkDir = (Join-Path $env:USERPROFILE 'modx-bench\corpus'))
$rows = Import-Csv "$WorkDir\results.csv" | Sort-Object case, kind
$sb = [Text.StringBuilder]::new()
function L([string]$s = '') { [void]$sb.AppendLine($s) }
L '# Module extraction corpus results'
L
L 'Cells: produced / metadata valid / metadata identical to truth / IL identical to truth, out of N managed modules.'
L 'Truth = the original file with the same TimeDateStamp + SizeOfImage. Dump kinds: see README.md.'
L
L '| case | dump | MB | CLR | arch | N | dyn | new | legacy | sos | new ms | legacy ms (exit, peak MB) | sos ms |'
L '|---|---|---|---|---|---|---|---|---|---|---|---|---|'
foreach ($r in $rows) {
  $cell = { param($e) "{0}/{1}/{2}/{3}" -f $r."${e}_prod", $r."${e}_valid", $r."${e}_md", $r."${e}_il" }
  L "| $($r.case) | $($r.kind) | $($r.dumpMB) | $($r.clr) | $($r.arch) | $($r.managed) | $($r.dynamic) | $(& $cell 'new') | $(& $cell 'legacy') | $(& $cell 'sos') | $($r.new_ms) | $($r.legacy_ms) ($($r.legacy_exit), $($r.legacy_peak_mb)) | $($r.sos_ms) |"
}
$warn = @($rows | Where-Object { $_.warnings })
if ($warn.Count) { L; L '## modx warnings'; L; foreach ($r in $warn) { L "- $($r.case) / $($r.kind): $($r.warnings)" } }
if (Test-Path "$WorkDir\errors.csv") {
  L; L '## Errors'; L
  foreach ($e in Import-Csv "$WorkDir\errors.csv") { L "- $($e.case) / $($e.kind): $($e.error)" }
}
L; L '## Disagreement rows per dump'; L
foreach ($r in $rows) {
  $md = "$WorkDir\out\$($r.case)__$($r.kind)\summary.md"
  if (-not (Test-Path $md)) { continue }
  $lines = Get-Content $md
  $i = [Array]::FindIndex($lines, [Predicate[string]]{ param($l) $l -like '## Per-module*' })
  if ($i -lt 0) { continue }
  $body = @($lines[($i + 4)..($lines.Count - 1)] | Where-Object { $_ -like '|*' })
  L "### $($r.case) / $($r.kind) ($($body.Count) rows)"
  if ($body.Count) { L; L $lines[$i + 2]; L $lines[$i + 3]; $body | ForEach-Object { L $_ } }
  L
}
Set-Content "$WorkDir\results.md" $sb.ToString()
"wrote $WorkDir\results.md ($($rows.Count) dumps)"
