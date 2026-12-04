param([Parameter(Mandatory=$true)][string]$StandPath,[Parameter(Mandatory=$true)][string]$ProductPath,[Parameter(Mandatory=$true)][string]$ProductAssemblyPath,
      [Parameter(Mandatory=$true)][string]$DebugProductPath,[Parameter(Mandatory=$true)][string]$ScratchRoot)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath($ScratchRoot);if(Test-Path -LiteralPath $root){throw 'FRESH_FIXTURE_REQUIRED'}
[IO.Directory]::CreateDirectory($root)|Out-Null
. (Join-Path $PSScriptRoot 'helpers/RegistryStand.ps1')
$script:checks=0;$script:launches=0
function Check($condition,$name){if(-not $condition){throw "FAIL $name"};$script:checks++;"PASS $name"}
function Identity($path){@{StandPath=$path;ExpectedSha256=(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash;ExpectedBytes=(Get-Item -LiteralPath $path).Length}}
function Run-Fingerprint {
 $key=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Microsoft\Windows\CurrentVersion\Run',$false)
 try{if($key -and $key.GetValueNames() -contains 'AntigravityDnsUnlocker'){@{Kind=[string]$key.GetValueKind('AntigravityDnsUnlocker');Value=$key.GetValue('AntigravityDnsUnlocker',$null,[Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)}|ConvertTo-Json -Compress}else{'ABSENT'}}finally{if($key){$key.Dispose()}}
}
$before=Run-Fingerprint
$saved=@{};foreach($name in 'AGDNS_TEST_RUN_KEY','AGDNS_TEST_EXE','AGDNS_TEST_EXE_SHA256','AGDNS_TEST_EXE_BYTES','AGDNS_TEST_DLL_SHA256','AGDNS_TEST_DLL_BYTES'){$saved[$name]=[Environment]::GetEnvironmentVariable($name,'Process')}
$invoker=(Get-Command Invoke-RegistryStandProcess).ScriptBlock
try {
 $env:AGDNS_TEST_RUN_KEY='preserve-'+[guid]::NewGuid().ToString('N');$sentinel=$env:AGDNS_TEST_RUN_KEY
 $identity=Identity $StandPath
 $assembly=Join-Path (Split-Path -Parent $StandPath) 'AntigravityGeminiDns.dll'
 if(Test-Path -LiteralPath $assembly){$identity.ExpectedDllSha256=(Get-FileHash -LiteralPath $assembly -Algorithm SHA256).Hash;$identity.ExpectedDllBytes=(Get-Item -LiteralPath $assembly).Length}
 function Invoke-RegistryStandProcess {param($FilePath,$Arguments);$script:launches++;throw 'NO_PROCESS_EXPECTED'}
 $cases=@(@{StandPath='';ExpectedSha256='';ExpectedBytes=0},@{StandPath=(Join-Path $root 'missing.exe');ExpectedSha256=('0'*64);ExpectedBytes=1})
 $wrongHash=$identity.Clone();$wrongHash.ExpectedSha256='0'*64;$cases+=,$wrongHash
 $wrongSize=$identity.Clone();$wrongSize.ExpectedBytes++;$cases+=,$wrongSize
 $cases+=,(Identity $ProductPath);$cases+=,(Identity $DebugProductPath)
 $renamed=Join-Path $root 'renamed-stand.exe';Copy-Item -LiteralPath $ProductPath -Destination $renamed;$cases+=,(Identity $renamed)
 $swapped=Join-Path $root 'swapped';[IO.Directory]::CreateDirectory($swapped)|Out-Null
 Copy-Item -LiteralPath $StandPath -Destination (Join-Path $swapped 'AntigravityGeminiDns.exe')
 $productDll=[IO.Path]::GetFullPath($ProductAssemblyPath);Copy-Item -LiteralPath $productDll -Destination (Join-Path $swapped 'AntigravityGeminiDns.dll')
 $swapIdentity=Identity (Join-Path $swapped 'AntigravityGeminiDns.exe');$swapIdentity.ExpectedDllSha256=(Get-FileHash -LiteralPath $productDll -Algorithm SHA256).Hash;$swapIdentity.ExpectedDllBytes=(Get-Item -LiteralPath $productDll).Length;$cases+=,$swapIdentity
 if(Test-Path -LiteralPath $assembly){$missingDll=$identity.Clone();$missingDll.Remove('ExpectedDllSha256');$missingDll.Remove('ExpectedDllBytes');$cases+=,$missingDll}
 $i=0
 foreach($case in $cases){$i++;$refused=$false;try{Invoke-AutostartStandFixture @case|Out-Null}catch{$refused=$_.Exception.Message -ne 'NO_PROCESS_EXPECTED'};Check ($refused -and $script:launches -eq 0) "registry stand rejects missing/wrong/product/renamed/swapped candidate before launch $i"}
 # Probe only leases owned by this helper. The protected wrapper legitimately retains its own
 # read-only lease on the original stand throughout this contract suite.
 $leaseCopy=Join-Path $root 'lease-probe';[IO.Directory]::CreateDirectory($leaseCopy)|Out-Null
 $leaseExe=Join-Path $leaseCopy 'AntigravityGeminiDns.exe';Copy-Item -LiteralPath $StandPath -Destination $leaseExe
 $leaseIdentity=$identity.Clone();$leaseIdentity.StandPath=$leaseExe
 if(Test-Path -LiteralPath $assembly){Copy-Item -LiteralPath $assembly -Destination (Join-Path $leaseCopy 'AntigravityGeminiDns.dll')}
 $script:leaseBlocked=$false
 function Invoke-RegistryStandProcess {
  param($FilePath,$Arguments)
  $script:launches++;$blocked=$false;try{$stream=[IO.File]::Open($FilePath,[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None);$stream.Dispose()}catch [IO.IOException]{$blocked=$true};$script:leaseBlocked=$blocked
  $nonce=($Arguments -split ' ')[1]
  [pscustomobject]@{ExitCode=0;OutputComplete=$true;Stderr='';Error='';Stdout=(@{Contract='AUTOSTART_REGISTRY_FIXTURE_V1';Nonce=$nonce;RegistryKey=('HKCU\Software\AgDnsTest\RegistryRouting-'+$nonce);CleanupVerified=$true;Enable=@{Success=$true};AfterEnable=@{Enabled=$true};Disable=@{Success=$true};AfterDisable=@{Enabled=$false}}|ConvertTo-Json -Depth 6 -Compress)}
 }
 $answer=Invoke-AutostartStandFixture @leaseIdentity
 Check ($script:leaseBlocked -and $script:launches -eq 1) 'registry stand lease blocks executable replacement through invocation'
 Check ($env:AGDNS_TEST_RUN_KEY -ceq $sentinel) 'registry stand success preserves caller environment'
 function Invoke-RegistryStandProcess {param($FilePath,$Arguments);throw 'Injected process failure'}
 $failed=$false;try{Invoke-AutostartStandFixture @leaseIdentity|Out-Null}catch{$failed=$_.Exception.Message -eq 'Injected process failure'}
 $stream=[IO.File]::Open($leaseExe,[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None);$stream.Dispose()
 Check ($failed -and $env:AGDNS_TEST_RUN_KEY -ceq $sentinel) 'registry stand failure releases leases and preserves caller environment'
 function Invoke-RegistryStandProcess {
  param($FilePath,$Arguments);$nonce=($Arguments -split ' ')[1]
  [pscustomobject]@{ExitCode=0;OutputComplete=$true;Stderr='';Error='';Stdout=(@{Contract='AUTOSTART_REGISTRY_FIXTURE_V1';Nonce=$nonce;RegistryKey=('HKCU\Software\AgDnsTest\RegistryRouting-'+$nonce);CleanupVerified='true';Enable=@{Success=$true};AfterEnable=@{Enabled=$true};Disable=@{Success=$true};AfterDisable=@{Enabled=$false}}|ConvertTo-Json -Depth 6 -Compress)}
 }
 $refused=$false;try{Invoke-AutostartStandFixture @identity|Out-Null}catch{$refused=$_.Exception.Message -eq 'TEST_STAND_FIXTURE_RECEIPT_TYPES'}
 Check $refused 'registry stand rejects malformed boolean receipt instead of coercing a success'
 Set-Item -LiteralPath Function:Invoke-RegistryStandProcess -Value $invoker
 $answer=Invoke-AutostartStandFixture @identity
 Check ($answer.CleanupVerified -and -not (Test-Path -LiteralPath ('Registry::HKEY_CURRENT_USER\'+$answer.RegistryKey.Substring(5)))) 'actual stand fixture completes lifecycle and removes only its GUID key'
 Check ($env:AGDNS_TEST_RUN_KEY -ceq $sentinel) 'actual stand fixture never rewrites parent environment'
 # Execute only the two changed caller blocks, never legacy tiers/runner/shared-root cleanup.
 $env:AGDNS_TEST_EXE=$StandPath;$env:AGDNS_TEST_EXE_SHA256=$identity.ExpectedSha256;$env:AGDNS_TEST_EXE_BYTES=[string]$identity.ExpectedBytes
 if($identity.ExpectedDllSha256){$env:AGDNS_TEST_DLL_SHA256=$identity.ExpectedDllSha256;$env:AGDNS_TEST_DLL_BYTES=[string]$identity.ExpectedDllBytes}else{Remove-Item Env:AGDNS_TEST_DLL_SHA256,Env:AGDNS_TEST_DLL_BYTES -ErrorAction SilentlyContinue}
 function Assert-Condition($Condition,$TestId,$Description,$FeatureId){Check $Condition ('actual changed tier predicate '+$TestId)}
 $tier1=Get-Content -LiteralPath (Join-Path $PSScriptRoot 't1_feature_coverage.ps1') -Raw
 $start=$tier1.IndexOf('# T1_S6_05:');$end=$tier1.IndexOf('# Invariant safety check',$start);if($start -lt 0 -or $end -lt $start){throw 'Tier1 block missing'}
 & ([scriptblock]::Create($tier1.Substring($start,$end-$start)))
 $tier5=Get-Content -LiteralPath (Join-Path $PSScriptRoot 't5_release_1_3.ps1') -Raw
 $tokens=$null;$errors=$null;$ast=[Management.Automation.Language.Parser]::ParseInput($tier5,[ref]$tokens,[ref]$errors);if($errors.Count){throw 'Tier5 parse failure'}
 $definition=$ast.Find({param($node)$node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Invoke-Exe'},$true)
 . ([scriptblock]::Create($definition.Extent.Text));$exe=$ProductPath
 $start=$tier5.IndexOf('    # Product status ignores');$end=$tier5.IndexOf("`n}",$start);if($start -lt 0 -or $end -lt $start){throw 'Tier5 block missing'}
 & ([scriptblock]::Create($tier5.Substring($start,$end-$start)))
 Check ($env:AGDNS_TEST_RUN_KEY -ceq $sentinel) 'changed t5 restores preexisting redirect environment after success'
 $oldFixture=(Get-Command Invoke-AutostartStandFixture).ScriptBlock
 function Invoke-AutostartStandFixture {throw 'Injected missing stand'}
 $failed=$false;try{& ([scriptblock]::Create($tier5.Substring($start,$end-$start)))}catch{$failed=$_.Exception.Message -eq 'Injected missing stand'}
 Check ($failed -and $env:AGDNS_TEST_RUN_KEY -ceq $sentinel) 'changed t5 restores preexisting environment when stand admission fails'
 Set-Item -LiteralPath Function:Invoke-AutostartStandFixture -Value $oldFixture
 foreach($product in @(@($ProductPath,$DebugProductPath)|Select-Object -Unique)){
  $exe=$product
  foreach($key in @('Software\Microsoft\Windows\CurrentVersion\Run',('Software\AgDnsTest\RegistryRouting-'+[guid]::NewGuid().ToString('N')))){
   $env:AGDNS_TEST_RUN_KEY=$key;$reply=Invoke-Exe @('--autostart-status');$status=$reply.Out|ConvertFrom-Json
   Check ($reply.Exit -eq 0 -and $status.RegistryKey -ceq 'HKCU\Software\Microsoft\Windows\CurrentVersion\Run') 'actual selected product ignores test redirect on read-only status'
  }
 }
 Check ((Run-Fingerprint) -ceq $before) 'owner Run value/type unchanged after all isolated fixtures and product status reads'
 "REGISTRY_STAND_CONTRACT_PASS $script:checks"
}finally{
 foreach($name in $saved.Keys){[Environment]::SetEnvironmentVariable($name,$saved[$name],'Process')}
 Set-Item -LiteralPath Function:Invoke-RegistryStandProcess -Value $invoker
}
