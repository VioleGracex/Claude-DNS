param([Parameter(Mandatory=$true)][string]$ScratchRoot)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '..\tools\GateEvidence.ps1')
$scratch=[IO.Path]::GetFullPath($ScratchRoot)
if(Test-Path -LiteralPath $scratch){throw 'FRESH_FIXTURE_REQUIRED'}
[IO.Directory]::CreateDirectory($scratch)|Out-Null
$checks=0
function Check([bool]$ok,[string]$name){if(-not $ok){throw "FIXTURE_FAIL $name"};$script:checks++;"PASS $name"}
$artifact=Join-Path $scratch 'candidate.exe';[IO.File]::WriteAllText($artifact,'first candidate')
$lease=Open-GateArtifactLease -Path $artifact
try {
 Check ($lease.SHA256 -eq (Get-FileHash -LiteralPath $artifact).Hash) 'lease hashes the held bytes'
 $refused=$false;try{[IO.File]::WriteAllText($artifact,'replacement')}catch [IO.IOException]{$refused=$true}
 Check $refused 'lease blocks artifact writes'
 $refused=$false;try{[IO.File]::Move($artifact,(Join-Path $scratch 'moved.exe'))}catch [IO.IOException]{$refused=$true}
 Check $refused 'lease blocks replacement by rename'
 Assert-GateArtifactStable -Lease $lease
 Check $true 'unchanged held artifact verifies'
}finally{$lease.Stream.Dispose()}
[IO.File]::WriteAllText($artifact,'after release')
$refused=$false;try{Assert-GateArtifactStable -Lease $lease}catch{if($_.Exception.Message -ne 'GATE_ARTIFACT_CHANGED'){throw};$refused=$true}
Check $refused 'changed artifact cannot inherit earlier verdict'
$before=Join-Path $scratch 'before.json';$after=Join-Path $scratch 'after.json'
[IO.File]::WriteAllText($before,'same source');[IO.File]::WriteAllText($after,'same source')
Assert-GateSourceStable -Before $before -After $after
Check $true 'unchanged source snapshot verifies'
[IO.File]::WriteAllText($after,'changed source')
$refused=$false;try{Assert-GateSourceStable -Before $before -After $after}catch{if($_.Exception.Message -ne 'GATE_SOURCE_CHANGED'){throw};$refused=$true}
Check $refused 'source drift fails the evidence guard'
$receipt=Join-Path $scratch 'gate-result.json';Write-GateResult -Path $receipt -Result @{Status='FAIL';Error='fixture'}
Check ((Get-Content -LiteralPath $receipt -Raw|ConvertFrom-Json).Status -eq 'FAIL') 'failure receipt is inspectable'
$original=(Get-FileHash -LiteralPath $receipt).Hash
$refused=$false;try{Write-GateResult -Path $receipt -Result @{Status='PASS'}}catch [IO.IOException]{$refused=$true}
Check ($refused -and (Get-FileHash -LiteralPath $receipt).Hash -eq $original) 'receipt overwrite is refused'
"GATE_EVIDENCE_PASS $checks"
