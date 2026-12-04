# Pure admission first: never infer a stand from AGDNS_EXE, a filename, ProductName or a directory.
. (Join-Path $PSScriptRoot '../../tools/GateEvidence.ps1')
function Open-VerifiedRegistryStand {
 param([string]$StandPath=$env:AGDNS_TEST_EXE,[string]$ExpectedSha256=$env:AGDNS_TEST_EXE_SHA256,[long]$ExpectedBytes=$env:AGDNS_TEST_EXE_BYTES,
       [string]$ExpectedDllSha256=$env:AGDNS_TEST_DLL_SHA256,[long]$ExpectedDllBytes=$env:AGDNS_TEST_DLL_BYTES)
 if(-not $StandPath -or $ExpectedSha256 -notmatch '^[a-fA-F0-9]{64}$' -or $ExpectedBytes -le 0){throw 'VERIFIED_TEST_STAND_REQUIRED'}
 $leases=New-Object 'Collections.Generic.List[object]'
 try {
  $exe=Open-GateArtifactLease -Path $StandPath;$leases.Add($exe)
  if($exe.SHA256 -ne $ExpectedSha256 -or $exe.Bytes -ne $ExpectedBytes){throw 'TEST_STAND_IDENTITY_MISMATCH'}
  $marker='DNS bridge for Antigravity, Gemini and Google services on Windows (test build)'
  if([Diagnostics.FileVersionInfo]::GetVersionInfo($exe.Path).Comments -cne $marker){throw 'TEST_STAND_BUILD_FLAVOR_REQUIRED'}
  # Folder builds bind a separate main assembly; published single-file stands have none beside them.
  $dllPath=Join-Path (Split-Path -Parent $exe.Path) 'AntigravityGeminiDns.dll'
  if(Test-Path -LiteralPath $dllPath){
   if($ExpectedDllSha256 -notmatch '^[a-fA-F0-9]{64}$' -or $ExpectedDllBytes -le 0){throw 'TEST_STAND_ASSEMBLY_IDENTITY_REQUIRED'}
   $dll=Open-GateArtifactLease -Path $dllPath;$leases.Add($dll)
   if($dll.SHA256 -ne $ExpectedDllSha256 -or $dll.Bytes -ne $ExpectedDllBytes -or [Diagnostics.FileVersionInfo]::GetVersionInfo($dll.Path).Comments -cne $marker){throw 'TEST_STAND_ASSEMBLY_MISMATCH'}
  }elseif($ExpectedDllSha256 -or $ExpectedDllBytes){throw 'TEST_STAND_ASSEMBLY_MISSING'}
  return [pscustomobject]@{Path=$exe.Path;SHA256=$exe.SHA256;Bytes=$exe.Bytes;Leases=$leases}
 }catch{foreach($lease in $leases){$lease.Stream.Dispose()};throw}
}
function Invoke-RegistryStandProcess {
 param([string]$FilePath,[string]$Arguments)
 . (Join-Path $PSScriptRoot '../../tools/BoundedProcess.ps1')
 Invoke-BoundedProcess -FilePath $FilePath -Arguments $Arguments -WorkingDirectory (Split-Path -Parent $FilePath) -TimeoutMilliseconds 30000
}
function Invoke-AutostartStandFixture {
 param([string]$StandPath=$env:AGDNS_TEST_EXE,[string]$ExpectedSha256=$env:AGDNS_TEST_EXE_SHA256,[long]$ExpectedBytes=$env:AGDNS_TEST_EXE_BYTES,
       [string]$ExpectedDllSha256=$env:AGDNS_TEST_DLL_SHA256,[long]$ExpectedDllBytes=$env:AGDNS_TEST_DLL_BYTES)
 $stand=Open-VerifiedRegistryStand @PSBoundParameters
 try {
  $nonce=[guid]::NewGuid().ToString('N')
  # This TESTS-only command owns its GUID registry fixture. A product refuses it even if misrouted.
  $result=Invoke-RegistryStandProcess -FilePath $stand.Path -Arguments ('--autostart-registry-fixture '+$nonce)
  if($result.ExitCode -ne 0 -or -not $result.OutputComplete){throw ('TEST_STAND_FIXTURE_FAILED: '+$result.ExitCode+' '+$result.Stderr+' '+$result.Error)}
  $answer=$result.Stdout|ConvertFrom-Json -ErrorAction Stop
  $flags=@($answer.CleanupVerified,$answer.Enable.Success,$answer.AfterEnable.Enabled,$answer.Disable.Success,$answer.AfterDisable.Enabled)
  if(@($flags|Where-Object {$_ -isnot [bool]}).Count){throw 'TEST_STAND_FIXTURE_RECEIPT_TYPES'}
  if($answer.Contract -cne 'AUTOSTART_REGISTRY_FIXTURE_V1' -or $answer.Nonce -cne $nonce -or $answer.RegistryKey -cne ('HKCU\Software\AgDnsTest\RegistryRouting-'+$nonce) -or
     $answer.CleanupVerified -ne $true -or $answer.Enable.Success -ne $true -or $answer.AfterEnable.Enabled -ne $true -or $answer.Disable.Success -ne $true -or $answer.AfterDisable.Enabled -ne $false){throw 'TEST_STAND_FIXTURE_RECEIPT_MISMATCH'}
  foreach($lease in $stand.Leases){Assert-GateArtifactStable -Lease $lease}
  return $answer
 }finally{foreach($lease in $stand.Leases){$lease.Stream.Dispose()}}
}
