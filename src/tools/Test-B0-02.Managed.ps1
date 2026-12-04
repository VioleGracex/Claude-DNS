param([string]$CandidateSrc=(Split-Path $PSScriptRoot -Parent))
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'SafeGateEnvironment.ps1')
$count=0
function Check([bool]$Condition,[string]$Name){if(-not $Condition){throw ('FAIL '+$Name)};$script:count++;'PASS '+$Name}
foreach($path in @('tools/verify.ps1','tools/SafeGateEnvironment.ps1','tools/Test-B0-02.ps1','tools/Test-B0-02.Managed.ps1')){
 $tokens=$null;$parseErrors=$null
 $null=[Management.Automation.Language.Parser]::ParseFile((Join-Path $CandidateSrc $path),[ref]$tokens,[ref]$parseErrors)
 Check ($parseErrors.Count -eq 0) ('PS parse '+$path)
}
$sid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
foreach($pair in @(@('',''),@($sid,$sid),@('S-1-5-21-1-2-3-555',$sid))){
 $refused=$false
 try{Assert-DisposableGate -DisposableProfileSid $pair[0] -OwnerProfileSid $pair[1]}catch{$refused=$_.Exception.Message -match 'DISPOSABLE_PROFILE_REQUIRED|ELEVATED_GATE_FORBIDDEN'}
 Check $refused ('admission refuses absent/same/wrong disposable SID '+($pair -join '/'))
}
$prior=[Environment]::GetEnvironmentVariable('AGDNS_TEST_STAGING_ROOT','Process')
$testRoot=Join-Path $CandidateSrc '.work/managed-environment-no-io'
try{
 [Environment]::SetEnvironmentVariable('AGDNS_TEST_STAGING_ROOT','previous-value','Process')
 $childValue=Invoke-WithTestStaging -Root $testRoot -Action {
  $child=[Diagnostics.ProcessStartInfo]::new('not-started');$child.UseShellExecute=$false
  $child.EnvironmentVariables['AGDNS_TEST_STAGING_ROOT']
 }
 Check ($childValue -eq $testRoot) 'child environment receives exact staging root (no process launched)'
 # Regression: the callback resolves the caller's source $root, not a staging helper parameter.
 $root=$CandidateSrc
 $observed=Invoke-WithTestStaging -Root $testRoot -Action { $root }
 Check ($observed -ceq $CandidateSrc) 'staging callback preserves caller source-root binding'
 $observed=Invoke-WithTestStaging -TestStagingRoot $testRoot -Action { $root }
 Check ($observed -ceq $CandidateSrc) 'explicit staging parameter and Root alias preserve caller binding'
 $caught=$false
 try{Invoke-WithTestStaging -Root $testRoot -Action {if($root -cne $CandidateSrc){throw 'wrong-source-root'};throw 'expected-callback-failure'}}catch{$caught=$_.Exception.Message -eq 'expected-callback-failure'}
 Check ($caught -and $root -ceq $CandidateSrc -and $env:AGDNS_TEST_STAGING_ROOT -eq 'previous-value') 'throwing staging callback preserves source binding and restores environment'

 Check ($env:AGDNS_TEST_STAGING_ROOT -eq 'previous-value') 'parent environment restored after success'
 $caught=$false
 try{Invoke-WithTestStaging -Root $testRoot -Action {throw 'injected-child-start-failure'}}catch{$caught=$_.Exception.Message -eq 'injected-child-start-failure'}
 Check ($caught -and $env:AGDNS_TEST_STAGING_ROOT -eq 'previous-value') 'parent environment restored after process-start failure'
 [Environment]::SetEnvironmentVariable('AGDNS_TEST_STAGING_ROOT',$null,'Process')
 $null=Invoke-WithTestStaging -Root $testRoot -Action {'ok'}
 Check ($null -eq [Environment]::GetEnvironmentVariable('AGDNS_TEST_STAGING_ROOT','Process')) 'absent parent environment restored'
 $refused=$false
 try{Invoke-WithTestStaging -Root 'relative' -Action {throw 'must not run'}}catch{$refused=$_.Exception.Message -eq 'TEST_ROOT_MUST_BE_ABSOLUTE'}
 Check $refused 'relative staging root refused before child action'
 Check (-not (Test-Path -LiteralPath $testRoot)) 'environment checks created no staging files'
}finally{[Environment]::SetEnvironmentVariable('AGDNS_TEST_STAGING_ROOT',$prior,'Process')}
$verify=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'verify.ps1') -Raw
Check ($verify.IndexOf('Assert-DisposableGate') -lt $verify.IndexOf("'BoundedProcess.ps1'") -and $verify.IndexOf('Assert-DisposableGate') -lt $verify.IndexOf('New-Item')) 'gate admission precedes build/load/output writes'
'MANAGED_TOOLING_PASS count='+$count+' proof=PARSE_AND_PROCESS_ENVIRONMENT_ONLY'
