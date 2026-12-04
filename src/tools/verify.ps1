param([string]$Tag='run',[switch]$NoBuild,[switch]$Publish,[switch]$NoPublish,[string]$OutDir='',[string]$ExeOverride='',[string]$Dotnet='',
 [string]$DisposableProfileSid='',[string]$OwnerProfileSid='')
# Build, offline tests (self-test, E2E, Engine PowerShell suites), UI checks and standalone EXE verification.
# Logs: src\.work\logs\<Tag>. release\ and the shortcut are updated ONLY with -Publish, after all checks pass.
# -NoPublish is accepted as a no-op for older commands; it cannot be combined with -Publish.
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'SafeGateEnvironment.ps1')
Assert-DisposableGate -DisposableProfileSid $DisposableProfileSid -OwnerProfileSid $OwnerProfileSid
if($Tag -notmatch '^[A-Za-z0-9][A-Za-z0-9_.-]{0,95}$'){throw 'INVALID_LOG_TAG'}
. (Join-Path $PSScriptRoot 'BoundedProcess.ps1')
if($Publish -and $NoPublish){throw 'CONFLICT: -Publish and -NoPublish are mutually exclusive; nothing was built, tested or published'}
if($Publish -and ($NoBuild -or $ExeOverride)){throw 'PUBLISH_SOURCE_UNPROVEN: use a fresh gate build before publishing'}
$root=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Set-Location $root
$work=Join-Path $root '.work'
# SDK selection: -Dotnet, AGDNS_DOTNET, then PATH.
$dn=if($Dotnet){$Dotnet}elseif($env:AGDNS_DOTNET){$env:AGDNS_DOTNET}else{'dotnet'}
$log=Join-Path $work "logs\$Tag"
if(Test-Path -LiteralPath $log){throw 'LOG_TAG_ALREADY_EXISTS: choose a fresh -Tag to preserve evidence'}
New-Item -ItemType Directory $log|Out-Null
if(Test-Path -LiteralPath 'HKCU:\Software\AgDnsTest'){throw 'PREEXISTING_TEST_REGISTRY: preserve HKCU\Software\AgDnsTest before verification'}
. (Join-Path $PSScriptRoot 'GateEvidence.ps1')
$manifestTool=Join-Path $root '..\tools\Write-SourceManifest.ps1'
$sourceBefore=Join-Path $log 'source-before.json';$sourceAfter=Join-Path $log 'source-after.json'
$leases=New-Object 'System.Collections.Generic.List[object]'
$processResults=New-Object 'System.Collections.Generic.List[object]'
$allOk=$false;$sourceStable=$false;$artifactsStable=$false;$pub=0;$gateError=$null
$freshBuild=(-not $NoBuild -and -not $ExeOverride)
$standEnvironment=@{};foreach($name in 'AGDNS_EXE','AGDNS_TEST_EXE','AGDNS_TEST_EXE_SHA256','AGDNS_TEST_EXE_BYTES','AGDNS_TEST_DLL_SHA256','AGDNS_TEST_DLL_BYTES','AGDNS_SELFTEST_LOG','AGDNS_UI_SMOKE_PLAIN_DIR','AGDNS_UI_SMOKE_PLAIN_LOG','AGDNS_UI_SMOKE_STATES_DIR','AGDNS_UI_SMOKE_STATES_LOG','AGDNS_UI_SMOKE_EN_LOG','AGDNS_UI_STRESS_LOG','AGDNS_SKIP_UI_STRESS'){$standEnvironment[$name]=[Environment]::GetEnvironmentVariable($name,'Process')}
try {
& $manifestTool -Destination $sourceBefore | Out-Null
$ui=Join-Path $log 'ui'
$staging=Join-Path $log 'staging'
New-Item -ItemType Directory -Force (Join-Path $ui 'states'),(Join-Path $ui 'states-dpi')|Out-Null
$outFull=if($OutDir){if([IO.Path]::IsPathRooted($OutDir)){$OutDir}else{Join-Path $root $OutDir}}elseif($NoBuild){Join-Path $root '.work\build'}else{Join-Path $log 'release'}
$exeP=if($ExeOverride){$ExeOverride}else{Join-Path $outFull 'AntigravityGeminiDns.exe'}
$env:AGDNS_EXE=$exeP
function RunP($file,$argl,$out,$to){
 $isPS=([IO.Path]::GetFileName($file) -ieq 'powershell.exe')
 if($isPS){$file=Get-WindowsPowerShellPath}
 # Substitute only this child's environment, restoring the caller even when process creation throws.
 $r=Invoke-WithTestStaging -Root $staging -Action {
  Invoke-BoundedProcess -FilePath $file -Arguments $argl -WorkingDirectory $root -TimeoutMilliseconds ($to*1000) -WindowsPowerShell:$isPS
 }
 Set-Content -Encoding UTF8 -LiteralPath $out ($r.Stdout+$r.Stderr+$r.Error)
 $r | ConvertTo-Json -Depth 5 | Set-Content -Encoding UTF8 -LiteralPath ($out+'.process.json')
 $processResults.Add([ordered]@{Log=[IO.Path]::GetFileName($out);ExitCode=$r.ExitCode})
 return $r.ExitCode
}
if(-not $NoBuild){
 $b=RunP 'powershell.exe' "-NoProfile -File `"$root\app\Build.ps1`" -Dotnet `"$dn`" -OutputDirectory `"$outFull`"" (Join-Path $log 'build.txt') 600
 "BUILD exit=$b"
 if($b -ne 0){exit 1}
}
# Lease the private fresh release immediately, before the potentially long test build.
$leases.Add((Open-GateArtifactLease -Path $exeP))
# S5: the test stand lives in the test build. The shipped exe is proven to be free of it below (type scan + named refusal).
$tb=RunP 'powershell.exe' "-NoProfile -File `"$root\tests\Build-Tests.ps1`" -Dotnet `"$dn`" -OutputDirectory `"$log\tests`"" (Join-Path $log 'build_tests.txt') 900
"BUILD_TESTS exit=$tb"
if($tb -ne 0){exit 1}
$testExe=Join-Path $log 'tests\AntigravityGeminiDns.exe'
$env:AGDNS_TEST_EXE=$testExe
# Hold the exact tested bytes against writes/replacement until every check and optional copy finishes.
$standLease=Open-GateArtifactLease -Path $testExe;$leases.Add($standLease)
$env:AGDNS_TEST_EXE_SHA256=$standLease.SHA256;$env:AGDNS_TEST_EXE_BYTES=[string]$standLease.Bytes
Remove-Item Env:AGDNS_TEST_DLL_SHA256,Env:AGDNS_TEST_DLL_BYTES -ErrorAction SilentlyContinue
# The release assembly (plain metadata, not the compressed bundle) must not carry the stand.
$scanDir=Join-Path $log 'release-dll'
$sb=RunP $dn "build `"$root\app\AntigravityGeminiDns.csproj`" -c Release -r win-x64 --nologo `"-p:BaseOutputPath=$scanDir/bin/`" `"-p:BaseIntermediateOutputPath=$scanDir/obj/`"" (Join-Path $log 'release_dll_build.txt') 600
$relDll=Join-Path $scanDir 'bin\Release\net10.0-windows\win-x64\AntigravityGeminiDns.dll'
$standMarkers=@('OfflineTests','SyntheticScenarios','UiSurfaceCheck','SyntheticTransport','BrokerProtocol','BrokerNative','MemoryBrowserEnv','FakeBrowserUiServices','BrowserSmokeMessage','FakeReadOnlyUiServices','FakeDiagnosticUiServices')
$found=@()
if(Test-Path -LiteralPath $relDll){$t=[Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($relDll));$found=@($standMarkers|Where-Object{$t.Contains($_)} )}
$standBad=if($sb -ne 0 -or -not (Test-Path -LiteralPath $relDll) -or $found.Count -gt 0){1}else{0}
"NO_TEST_STAND exit=$sb scanned=$relDll markers_found=$(if($found.Count){$found -join ','}else{'none'})"
$allContracts=RunP $testExe "--all-contract-tests `"$relDll`"" (Join-Path $log 'all_contracts_boundary.txt') 300
"ALL_CONTRACTS_BOUNDARY exit=$allContracts"
$registryStand=RunP 'powershell.exe' "-NoProfile -File `"$root\tests\RegistryStand.Contracts.Tests.ps1`" -StandPath `"$testExe`" -ProductPath `"$exeP`" -ProductAssemblyPath `"$relDll`" -DebugProductPath `"$exeP`" -ScratchRoot `"$log\registry-stand-fixture`"" (Join-Path $log 'registry_stand_helper.txt') 180
"REGISTRY_STAND_HELPER exit=$registryStand"
# Contract fixtures create AgDnsTest\<isoKey> children and remove only the child; without the standalone self-test the empty parent remains and the offline suite aborts. Remove an empty test root only; non-empty is preserved and still fails preflight.
if(Test-Path -LiteralPath 'HKCU:\Software\AgDnsTest'){ $testRoot=Get-Item -LiteralPath 'HKCU:\Software\AgDnsTest'; if($testRoot.SubKeyCount -eq 0 -and $testRoot.ValueCount -eq 0){ Remove-Item -LiteralPath 'HKCU:\Software\AgDnsTest' -Force } }
# the exe alone in an empty folder: nothing next to it is needed (runs first so E2E reuses stand self-test receipt without duplicate spawns)
$empty=Join-Path ([IO.Path]::GetTempPath()) ('agdns-empty-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $empty|Out-Null
$emptyBad=0
try{
 # under the name it is published with (release\AntigravityGeminiDns.exe): nothing in the program depends on its file name
 $lone=Join-Path $empty 'AntigravityGeminiDns.exe'
 Copy-Item -LiteralPath $exeP -Destination $lone
 $csv=[regex]::Match((Get-Content -LiteralPath (Join-Path $root 'app\AntigravityGeminiDns.csproj') -Raw),'<Version>([^<]+)</Version>').Groups[1].Value
 $r1=RunP $lone '--version' (Join-Path $log 'empty_version.txt') 60
 $ver=((Get-Content -LiteralPath (Join-Path $log 'empty_version.txt') -Raw) -replace '\s','')
 if($r1 -ne 0 -or $ver -ne $csv){$emptyBad++}
 # S5: the shipped exe names the test commands instead of running them (the stand is not in the release).
 $r2=RunP $lone '--self-test' (Join-Path $log 'empty_selftest_refusal.txt') 120
 $refusal=(Get-Content -LiteralPath (Join-Path $log 'empty_selftest_refusal.txt') -Raw)
 if($r2 -ne 3 -or $refusal -notmatch 'TEST_STAND_NOT_IN_RELEASE'){$emptyBad++}
 $r3=RunP $lone '--verify-scripts' (Join-Path $log 'empty_verify_scripts.txt') 120
 if($r3 -ne 0 -or -not ((Get-Content -LiteralPath (Join-Path $log 'empty_verify_scripts.txt') -Raw) -match '"Verified": true')){$emptyBad++}
 # One full self-test also proves that the test stand needs no adjacent files.
 $standDir=Join-Path $empty 'stand';New-Item -ItemType Directory -Force $standDir|Out-Null
 $standExe=Join-Path $standDir 'AntigravityGeminiDns.exe';Copy-Item -LiteralPath $testExe -Destination $standExe
 $r4=RunP $standExe '--self-test' (Join-Path $log 'empty_selftest_stand.txt') 600
 $standOut=(Get-Content -LiteralPath (Join-Path $log 'empty_selftest_stand.txt') -Raw)
 $sm=[regex]::Match($standOut,'OFFLINE_WIRE_PASS (\d+)')
 if($r4 -ne 0 -or -not $sm.Success -or [int]$sm.Groups[1].Value -lt 2938){$emptyBad++}
 else{$env:AGDNS_SELFTEST_LOG=(Join-Path $log 'empty_selftest_stand.txt')}
 "EMPTYDIR version=$ver (csproj $csv) refusal=$r2 stand=$r4 checks=$(if($sm.Success){$sm.Groups[1].Value}else{'none'}) failures=$emptyBad"
}finally{
 $tempRoot=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')+'\'
 $resolvedEmpty=[IO.Path]::GetFullPath($empty)
 if(-not $resolvedEmpty.StartsWith($tempRoot,[StringComparison]::OrdinalIgnoreCase) -or (Split-Path -Leaf $resolvedEmpty) -notmatch '^agdns-empty-[a-f0-9]{32}$'){throw 'Unsafe standalone cleanup path'}
 if((Get-Item -LiteralPath $resolvedEmpty).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Standalone cleanup refuses reparse points'}
 Remove-Item -LiteralPath $resolvedEmpty -Recurse -Force -ErrorAction SilentlyContinue
}
$u=RunP $testExe "--ui-smoke `"$ui\smoke.png`"" (Join-Path $log 'ui.txt') 300
"UISMOKE exit=$u"
if($u -eq 0){$env:AGDNS_UI_SMOKE_PLAIN_DIR=$ui;$env:AGDNS_UI_SMOKE_PLAIN_LOG=(Join-Path $log 'ui.txt')}
$u2=RunP $testExe "--ui-smoke `"$ui\states\smoke.png`" --states" (Join-Path $log 'ui_states.txt') 300
"UISMOKE_STATES exit=$u2"
if($u2 -eq 0){$env:AGDNS_UI_SMOKE_STATES_DIR=(Join-Path $ui 'states');$env:AGDNS_UI_SMOKE_STATES_LOG=(Join-Path $log 'ui_states.txt')}
$u3=RunP $testExe '--ui-stress' (Join-Path $log 'ui_stress.txt') 240
"UISTRESS exit=$u3"
if($u3 -eq 0){$env:AGDNS_UI_STRESS_LOG=(Join-Path $log 'ui_stress.txt')}
$u4=RunP $testExe '--ui-surfaces' (Join-Path $log 'ui_surfaces.txt') 120
"UISURFACES exit=$u4"
# The main page at 100 / 125 / 150 / 200 % in both languages, each in a fresh process, isolated under this tag.
$scaleBad=0
foreach($d in 96,120,144,168,192){foreach($en in '','--en'){
 $r=RunP $testExe "--ui-smoke `"$ui\states-dpi\s$d$en.png`" --states --dpi $d $en" (Join-Path $log "ui_scale_$d$en.txt") 300
 if($r -ne 0){$scaleBad++}
 elseif($d -eq 96 -and $en -eq '--en'){$env:AGDNS_UI_SMOKE_EN_LOG=(Join-Path $log "ui_scale_$d$en.txt")}
}}
"UISCALE failures=$scaleBad"
$e=RunP 'powershell.exe' "-NoProfile -ExecutionPolicy Bypass -File `"$root\tests\run_offline_e2e_tests.ps1`" -ReceiptPath `"$log\offline_e2e_receipt.json`"" (Join-Path $log 'e2e.txt') 1500
"E2E exit=$e"
# Engine PowerShell suites: the real Engine.ps1 with every Windows mutation cmdlet mocked, under a tripwire for unmocked calls.
$g=RunP 'powershell.exe' "-NoProfile -ExecutionPolicy Bypass -File `"$root\tests\run_engine_ps_tests.ps1`" -ScratchRoot `"$log\engine-ps`" -ReceiptPath `"$log\engine_ps_receipt.json`"" (Join-Path $log 'engine_ps.txt') 600
"ENGINE_PS exit=$g"

# Drift is a failed gate even when every child returned zero.
& $manifestTool -Destination $sourceAfter | Out-Null
Assert-GateSourceStable -Before $sourceBefore -After $sourceAfter
$sourceStable=$true
foreach($lease in $leases){Assert-GateArtifactStable -Lease $lease}
$artifactsStable=$true
# Update the release and shortcut only after all checks pass.
$allOk=($allContracts -eq 0 -and $registryStand -eq 0 -and $e -eq 0 -and $g -eq 0 -and $u -eq 0 -and $u2 -eq 0 -and $u3 -eq 0 -and $u4 -eq 0 -and $scaleBad -eq 0 -and $emptyBad -eq 0 -and $standBad -eq 0)
$pub=0
if($allOk -and $Publish){
 & (Get-WindowsPowerShellPath) -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'tools\package-release.ps1') -ExePath $exeP *>&1 | Tee-Object -FilePath (Join-Path $log 'publish.txt')
 $pub=$LASTEXITCODE
 "PUBLISH exit=$pub"
}else{"PUBLISH skipped ("+$(if(-not $Publish){'no -Publish: release\ and shortcut untouched'}else{'a check was red'})+")"}
# The E2E runner owns its one generated scratch path and attempts its own cleanup.
# Protected leftovers stay available for diagnosis; this wrapper never changes ACLs or removes other runs.
if(-not $allOk -or $pub -ne 0){exit 1}
}catch{
 $gateError=$_.Exception.Message
 throw
}finally{
 $identities=@($leases|ForEach-Object{[ordered]@{Path=$_.Path;Bytes=$_.Bytes;SHA256=$_.SHA256}})
 foreach($lease in $leases){$lease.Stream.Dispose()}
 foreach($name in $standEnvironment.Keys){[Environment]::SetEnvironmentVariable($name,$standEnvironment[$name],'Process')}
 $status=if($gateError -or -not $allOk -or $pub -ne 0 -or -not $sourceStable -or -not $artifactsStable){'FAIL'}elseif($freshBuild){'PASS'}else{'TESTS_PASS_SOURCE_UNPROVEN'}
 $sourceHash=if(Test-Path -LiteralPath $sourceBefore){(Get-FileHash -LiteralPath $sourceBefore -Algorithm SHA256).Hash}else{$null}
 Write-GateResult -Path (Join-Path $log 'gate-result.json') -Result ([ordered]@{
  Schema=1;Status=$status;Tag=$Tag;FreshBuild=$freshBuild;SourceManifestSHA256=$sourceHash;
  SourceStable=$sourceStable;ArtifactsStable=$artifactsStable;Artifacts=$identities;Checks=@($processResults.ToArray());Error=$gateError;
  PublishRequested=[bool]$Publish;PublishExitCode=$pub
 })
 "GATE_RESULT status=$status receipt=$(Join-Path $log 'gate-result.json')"
}
