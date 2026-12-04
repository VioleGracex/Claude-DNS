#requires -Version 5.1
<#
  Project clean-up: move historical material into archive/ and (optionally) purge known junk.
  Dry run by default. Nothing is deleted unless -Purge is given, and the protected list below is
  never moved or removed.
#>
[CmdletBinding()]
param(
  [switch]$Apply,
  [switch]$Purge
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not (Test-Path (Join-Path $root 'AGENTS.md'))) { throw "Run from inside the project: $root" }
$archive = Join-Path $root 'archive'

# Never touched, whatever the switches say.
$protected = @(
  'src\app', 'src\tests', 'src\tools', 'docs\EVIDENCE.md',
  'docs\planning\v1.2.0\V1_2_0_ROADMAP.md',
  'docs\planning\v1.2.0\CURRENT_STATE.md',
  'docs\planning\v1.2.0\EXECUTION_HANDOFF.md',
  'docs\planning\v1.2.0\S11_EVIDENCE_MATRIX_1_2_0_RC.md',
  'docs\planning\v1.2.0\P2_DECISIONS_RC.md',
  'docs\planning\v1.2.0\FINAL_EXPANSION_STAGE_A.md',
  '.work\v1.2.0', '.work\build', 'donors',
  'global.json', 'LICENSE', 'README.md', 'CHANGELOG.md', 'SECURITY.md', 'AGENTS.md', '.git', '.agents', '.opencode'
)

# source (relative to the project) -> destination (relative to archive/)
$move = [ordered]@{
  'deliverables'                                                        = 'deliverables'
  'release'                                                             = 'release'
  '_local'                                                              = '_local'
  'vault'                                                               = 'vault'
  'vault-brainstorm-20261031.zip'                                       = 'vault-brainstorm-20261031.zip'
  'src\.work\snapshots'                                                 = 'src-backups\snapshots'
  'src\.work\stage01-benchmark-harness'                                 = 'src-backups\stage01-benchmark-harness'
  'docs\planning\v1.2.0\V1_2_0_MASTER_ROADMAP.md'                       = 'planning\V1_2_0_MASTER_ROADMAP.md'
  'docs\planning\v1.2.0\V1_2_0_BUILD_MASTER_ROADMAP.md'                 = 'planning\V1_2_0_BUILD_MASTER_ROADMAP.md'
  'docs\planning\v1.2.0\V1_2_0_EXECUTION_PROMPTS.md'                    = 'planning\V1_2_0_EXECUTION_PROMPTS.md'
  'docs\planning\v1.2.0\V1_2_0_AUDIT_2026_11_02.md'                     = 'planning\V1_2_0_AUDIT_2026_11_02.md'
  'docs\planning\v1.2.0\V1_2_0_AUDIT_2026_11_02_FINDINGS.md'            = 'planning\V1_2_0_AUDIT_2026_11_02_FINDINGS.md'
  'docs\planning\v1.2.0\V1_2_0_FINAL_REPORT.md'                         = 'planning\V1_2_0_FINAL_REPORT.md'
  'docs\planning\v1.2.0\V1_2_0_WEB_DISCUSSION_REPORT.md'                = 'planning\V1_2_0_WEB_DISCUSSION_REPORT.md'
  'docs\planning\v1.2.0\V1_2_0_EVIDENCE_LEDGER.md'                      = 'planning\V1_2_0_EVIDENCE_LEDGER.md'
  'docs\planning\v1.2.0\V1_2_0_ARCHITECTURE_PERFORMANCE_REVIEW.md'      = 'planning\V1_2_0_ARCHITECTURE_PERFORMANCE_REVIEW.md'
  'docs\planning\v1.2.0\V1_2_0_REFERENCE_MECHANISMS_MATRIX.md'          = 'planning\V1_2_0_REFERENCE_MECHANISMS_MATRIX.md'
  'docs\planning\v1.2.0\V1_2_0_NEXT_EXECUTION_HANDOFF.md'               = 'planning\V1_2_0_NEXT_EXECUTION_HANDOFF.md'
  'docs\planning\v1.2.0\V1_2_0_AGENT_TASKS.md'                          = 'planning\V1_2_0_AGENT_TASKS.md'
}

function Assert-Safe([string]$relative) {
  $full = [IO.Path]::GetFullPath((Join-Path $root $relative))
  if (-not $full.StartsWith([IO.Path]::GetFullPath($root), [StringComparison]::OrdinalIgnoreCase)) { throw "Outside the project: $relative" }
  foreach ($p in $protected) {
    $pf = [IO.Path]::GetFullPath((Join-Path $root $p))
    if ($full -eq $pf -or $full.StartsWith($pf + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
      throw "Refusing to touch a protected path: $relative"
    }
  }
  return $full
}

Write-Host ("Antigravity-Gemini DNS clean-up  [{0}]" -f $(if ($Apply) { 'APPLY' } else { 'DRY RUN' })) -ForegroundColor Cyan
$planned = 0
foreach ($source in $move.Keys) {
  $src = Assert-Safe $source
  if (-not (Test-Path -LiteralPath $src)) { Write-Host ("  skip (absent)  {0}" -f $source) -ForegroundColor DarkGray; continue }
  $dst = Join-Path $archive $move[$source]
  $planned++
  if (-not $Apply) { Write-Host ("  move  {0}  ->  archive\{1}" -f $source, $move[$source]); continue }
  New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dst) | Out-Null
  if (Test-Path -LiteralPath $dst) { $dst = $dst + '-' + (Get-Date -Format 'yyyyMMddHHmmss') }
  Move-Item -LiteralPath $src -Destination $dst
  Write-Host ("  moved {0}  ->  archive\{1}" -f $source, $move[$source]) -ForegroundColor Green
}

if ($Purge) {
  # Only leftovers that are worthless once the archive exists. Never a source, never a receipt.
  $junk = @('src\.work\snapshots', 'src\.work\stage01-benchmark-harness', 'vault-brainstorm-20261031.zip', '_local')
  Write-Host 'PURGE (only if still present):' -ForegroundColor Yellow
  foreach ($j in $junk) {
    $p = Assert-Safe $j
    if (Test-Path -LiteralPath $p) {
      if ($Apply) { Remove-Item -LiteralPath $p -Recurse -Force; Write-Host ("  removed {0}" -f $j) -ForegroundColor Yellow }
      else { Write-Host ("  would remove {0}" -f $j) }
    }
  }
}

Write-Host ''
Write-Host ("Planned moves: {0}" -f $planned)
if (-not $Apply) { Write-Host 'Dry run only. Re-run with -Apply to move, then with -Apply -Purge to delete the known junk.' -ForegroundColor Cyan }
Write-Host 'Protected: src\app, src\tests, src\tools, .work\v1.2.0, donors, ROADMAP_FINAL, SOURCES_AND_CREDITS.'
