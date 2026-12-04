#requires -Version 5.1
<#
.SYNOPSIS
  Read-only Level 3 Compact 3-Boot Native Windows 11 Campaign readiness validator and checklist emitter.
  NEVER creates, boots, modifies, clones, or deletes any VM, image, snapshot, overlay, or existing .work artifact.
#>
[CmdletBinding()]
param(
  [string]$ExePath = '',
  [string]$OutputJson = '',
  [switch]$OwnerApprovedVmStand
)
$ErrorActionPreference = 'Stop'

$toolsDir = $PSScriptRoot
$srcRoot = (Resolve-Path (Join-Path $toolsDir '..')).Path
$repoRoot = (Resolve-Path (Join-Path $srcRoot '..')).Path
if (-not $ExePath) { $ExePath = Join-Path $srcRoot '.work\build\AntigravityGeminiDns.exe' }

$qemuDir = Join-Path $repoRoot '.work\v1.2.0\build\S8-QEMU-STABLE-20261114\runtime\ucrt64\bin\qemu-system-x86_64.exe'
$ovmfCode = Join-Path $repoRoot '.work\v1.2.0\build\S8-QEMU-STABLE-20261114\runtime\ucrt64\share\qemu\edk2-x86_64-code.fd'
$goldenCandidates = @(
  (Join-Path $repoRoot '.work\v1.2.0\build\NATIVE-RC-20261125-r8\guest-overlay.qcow2'),
  (Join-Path $repoRoot '.work\v1.2.0\build\S8-PROVISION-20261114c\guest-overlay.qcow2')
) | Where-Object { Test-Path -LiteralPath $_ }

$exePresent = Test-Path -LiteralPath $ExePath
$exeSha = if ($exePresent) { (Get-FileHash -LiteralPath $ExePath -Algorithm SHA256).Hash } else { $null }
$versionProbeOk = $false
if ($exePresent) {
  . (Join-Path $toolsDir 'BoundedProcess.ps1')
  $vp = Invoke-BoundedProcess -FilePath $ExePath -Arguments '--version' -TimeoutMilliseconds 15000
  $vr = Invoke-BoundedProcess -FilePath $ExePath -Arguments '--self-test' -TimeoutMilliseconds 15000
  $versionProbeOk = ($vp.ExitCode -eq 0 -and $vr.ExitCode -eq 3 -and ($vr.Stdout + $vr.Stderr) -match 'TEST_STAND_NOT_IN_RELEASE')
}

$blockers = New-Object 'System.Collections.Generic.List[string]'
if (-not $OwnerApprovedVmStand) { $blockers.Add('OWNER_APPROVAL_REQUIRED_BY_AGENTS_MD') }
if (-not $exePresent) { $blockers.Add("MISSING_RELEASE_EXE: $ExePath") }
elseif (-not $versionProbeOk) { $blockers.Add('EXE_RELEASE_IDENTITY_OR_STAND_REFUSAL_FAILED') }
if (-not (Test-Path -LiteralPath $qemuDir)) { $blockers.Add("QEMU_BINARY_NOT_FOUND: $qemuDir") }
if (-not (Test-Path -LiteralPath $ovmfCode)) { $blockers.Add("OVMF_FIRMWARE_NOT_FOUND: $ovmfCode") }
if (@($goldenCandidates).Count -eq 0) { $blockers.Add('NO_EXISTING_GOLDEN_QCOW2_FOUND') }

$campaignPlan = @(
  [ordered]@{
    Boot = 1
    Name = 'CoreNative_Lifecycle_And_Safety'
    Scope = @('B2-02', 'B3-02', 'B4-01A/B', 'B4-02', 'S8-NATIVE core')
    Checks = @(
      'Non-admin launch + tray autostart opt-in/disable cycle',
      'Core + Gemini + Browser live DoH/NRPT enable, DNS verification, fallback block checks',
      'Clean restore, EmergencyRestore.ps1 verification, protected ProgramData ACL & reparse refusal checks',
      'Host DNS & state clean teardown verified before clean guest shutdown'
    )
  },
  [ordered]@{
    Boot = 2
    Name = 'UAC_Recovery_And_Patcher_Native'
    Scope = @('B6-02', 'S02-T01/T05 UAC', 'P2 CAS', 'Patcher native')
    Checks = @(
      'Live UAC consent approval, cancel (1223 -> UAC_CANCELLED), expiry (--not-after-ms), stale launcher rejection',
      'Real Win11 patcher scan / dry-run / fixture-target apply + cache clear + restore + fail-closed check',
      'Post-operation journal CAS recovery + single-instance window handoff'
    )
  },
  [ordered]@{
    Boot = 3
    Name = 'Adversarial_DPI_Network_And_RealDPI'
    Scope = @('S7-R', 'S8-DPI', 'S11 native rendering')
    Checks = @(
      'Fail-closed captive/offline DoH probe & TLS policy rejection under simulated interference',
      'Native Win11 DWM rendering across 100%, 150%, 200% DPI + RU/EN live language toggle',
      'Zero orphaned processes, tasks, or residual registry/hosts/NRPT artifacts'
    )
  }
)

$status = if ($blockers.Count -eq 0) { 'NATIVE_CAMPAIGN_READY' } else { 'NATIVE_CAMPAIGN_BLOCKED' }
$report = [ordered]@{
  Schema = 1
  Status = $status
  TimestampUtc = [DateTime]::UtcNow.ToString('o')
  ReadOnly = $true
  VmMutated = $false
  CandidateExe = $ExePath
  CandidateSha256 = $exeSha
  ReleaseStandRefusalVerified = $versionProbeOk
  QemuBinaryPresent = (Test-Path -LiteralPath $qemuDir)
  OvmfPresent = (Test-Path -LiteralPath $ovmfCode)
  ExistingGuestImages = @($goldenCandidates)
  Blockers = @($blockers.ToArray())
  Consolidated3BootPlan = $campaignPlan
}

$json = $report | ConvertTo-Json -Depth 8
if ($OutputJson) {
  $outFull = [IO.Path]::GetFullPath($OutputJson)
  [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($outFull)) | Out-Null
  [IO.File]::WriteAllText($outFull, $json, [Text.Encoding]::UTF8)
}
Write-Output $json
exit 0
