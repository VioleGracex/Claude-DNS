param([Parameter(Mandatory=$true)][string]$ScratchRoot)
$ErrorActionPreference='Stop'
$fixture=[IO.Path]::GetFullPath($ScratchRoot)
if(Test-Path -LiteralPath $fixture){throw 'FRESH_FIXTURE_REQUIRED'}
[IO.Directory]::CreateDirectory((Join-Path $fixture 'tools'))|Out-Null
[IO.File]::Copy((Join-Path $PSScriptRoot '..\..\tools\freeze-cleanup.ps1'),(Join-Path $fixture 'tools\freeze-cleanup.ps1'),$false)
$paths=@('.work\v1.2.0\build\S4\S4_MEASUREMENT_RECEIPT.md','.work\v1.2.0\build\S9\S9_RECEIPT.md',
 '.work\v1.2.0\build\S5\S5_RECEIPT.md','.work\v1.2.0\build\HANDOFF_20261110.md',
 '.work\raw.json','src\.work\raw.png','release\candidate.exe','src\app\obj\generated.txt','src\app\bin\generated.txt')
foreach($p in $paths){$file=Join-Path $fixture $p;[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file))|Out-Null;[IO.File]::WriteAllText($file,'fixture')}
& (Join-Path $fixture 'tools\freeze-cleanup.ps1') -Apply | Out-Null
foreach($p in $paths[0..6]){if(-not (Test-Path -LiteralPath (Join-Path $fixture $p))){throw "RAW_EVIDENCE_LOST: $p"}}
if((Test-Path -LiteralPath (Join-Path $fixture 'src\app\obj')) -or (Test-Path -LiteralPath (Join-Path $fixture 'src\app\bin'))){throw 'BUILD_CLEANUP_FAILED'}
foreach($p in $paths[0..3]){if(-not (Test-Path -LiteralPath (Join-Path $fixture ('docs\evidence\'+[IO.Path]::GetFileName($p))))){throw "RECEIPT_NOT_PRESERVED: $p"}}
$obj=Join-Path $fixture 'src\app\obj';[IO.Directory]::CreateDirectory($obj)|Out-Null
[IO.File]::WriteAllText((Join-Path $fixture 'docs\evidence\S9_RECEIPT.md'),'conflicting receipt')
$refused=$false
try{& (Join-Path $fixture 'tools\freeze-cleanup.ps1') -Apply | Out-Null}catch{if($_.Exception.Message -notlike 'EVIDENCE_DESTINATION_CONFLICT:*'){throw};$refused=$true}
if(-not $refused -or -not (Test-Path -LiteralPath $obj)){throw 'CONFLICT_DID_NOT_STOP_BEFORE_DELETION'}
'FREEZE_CLEANUP_PASS raw-preserved receipts-additive conflict-fails-before-delete'
