param(
 [Parameter(Mandatory=$true)][string]$Exe,
 [Parameter(Mandatory=$true)][string]$OutputDirectory,
 [Parameter(Mandatory=$true)][string]$DisposableProfileSid,
 [int]$Runs=3,
 [switch]$Instrumentation
)
$ErrorActionPreference='Stop'
# Explicit disposable identity is required before app launch. No attachment to an owner's tray.
$identity=[Security.Principal.WindowsIdentity]::GetCurrent()
if($identity.User.Value -ne $DisposableProfileSid -or $env:USERNAME -ne 'WDAGUtilityAccount'){
 throw 'MEASURE_REQUIRES_RECORDED_SANDBOX_PROFILE; native VM needs its separately reviewed runner'
}
if($Runs -lt 1 -or $Runs -gt 100){throw 'Runs must be 1..100'}
$Exe=[IO.Path]::GetFullPath($Exe);$OutputDirectory=[IO.Path]::GetFullPath($OutputDirectory)
if(Test-Path $OutputDirectory){throw 'Fresh output directory required; preserve previous samples'}
[IO.Directory]::CreateDirectory($OutputDirectory)|Out-Null
if(-not ('B4Collector' -as [type])){Add-Type -Path (Join-Path $PSScriptRoot 'MeasureUiCollector.cs')}
$artifact=(Get-FileHash -LiteralPath $Exe -Algorithm SHA256).Hash
foreach($round in 1..$Runs){
 $png=Join-Path $OutputDirectory "render-$round.png"
 $perf=if($Instrumentation){Join-Path $OutputDirectory "phases-$round.tsv"}else{$null}
 $result=[B4Collector]::Run($Exe,$png,$perf)
 $result | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $OutputDirectory "sample-$round.json") -Encoding UTF8
 if($result.Exit -ne 0 -or -not $result.OutputComplete -or $result.Output -notmatch 'UI_SMOKE_PASS'){throw 'Synthetic smoke failed; sample retained'}
}
[ordered]@{SHA256=$artifact;Bytes=(Get-Item $Exe).Length;Runs=$Runs;Instrumentation=[bool]$Instrumentation;ProfileSid=$identity.User.Value;Method='10ms sampled synthetic warm/uncontrolled render; window and PNG proxies, NOT first usable/reboot/native admission. IO counters include non-storage IO; no native acceptance.'} | ConvertTo-Json | Set-Content (Join-Path $OutputDirectory 'manifest.json') -Encoding UTF8
'B4_SYNTHETIC_MEASURE_COMPLETE'
