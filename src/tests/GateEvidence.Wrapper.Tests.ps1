param([Parameter(Mandatory=$true)][string]$ScratchRoot)
$ErrorActionPreference='Stop'
$scratch=[IO.Path]::GetFullPath($ScratchRoot)
if(Test-Path -LiteralPath $scratch){throw 'FRESH_FIXTURE_REQUIRED'}
[IO.Directory]::CreateDirectory($scratch)|Out-Null
# Only copied wrappers under this fresh fixture see fake admission/build/process/manifest helpers.
# The real SafeGateEnvironment.ps1 and native/product entry points are never invoked or changed.
$fakeProcess=@'
function Get-WindowsPowerShellPath {'powershell.exe'}
function Invoke-BoundedProcess {
 param($FilePath,$Arguments,$WorkingDirectory,$TimeoutMilliseconds,[switch]$WindowsPowerShell)
 $repo=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
 $mode=[IO.File]::ReadAllText((Join-Path $repo 'mode.txt'))
 $log=Join-Path $repo 'src\.work\logs\fixture'
 $code=0;$stdout='fixture'
 if($Arguments -like '*\app\Build.ps1*' -and $mode -eq 'build-fail'){$code=7}
 if($Arguments -like '*\app\Build.ps1*' -and $code -eq 0){
  $out=[regex]::Match($Arguments,'-OutputDirectory "([^"]+)"').Groups[1].Value
  [IO.Directory]::CreateDirectory($out)|Out-Null
  [IO.File]::WriteAllText((Join-Path $out 'AntigravityGeminiDns.exe'),'fresh release fixture bytes')
 }
 if($Arguments -like '*Build-Tests.ps1*'){
  $release=Join-Path $log 'release\AntigravityGeminiDns.exe'
  if(Test-Path -LiteralPath $release){
   $blocked=$false;try{[IO.File]::WriteAllText($release,'substituted bytes')}catch [IO.IOException]{$blocked=$true}
   if(-not $blocked){throw 'RELEASE_NOT_LEASED_BEFORE_TEST_BUILD'}
  }
  [IO.Directory]::CreateDirectory((Join-Path $log 'tests'))|Out-Null
  [IO.File]::WriteAllText((Join-Path $log 'tests\AntigravityGeminiDns.exe'),'test fixture bytes')
 }
 if($Arguments -like 'build *'){
  $dir=Join-Path $log 'release-dll\bin\Release\net10.0-windows\win-x64'
  [IO.Directory]::CreateDirectory($dir)|Out-Null
  [IO.File]::WriteAllText((Join-Path $dir 'AntigravityGeminiDns.dll'),'plain fixture metadata')
 }
 if($Arguments -eq '--version'){$stdout='1.1.0'}
 if($Arguments -eq '--self-test'){
  if($FilePath -match '[\\/]stand[\\/]'){
   $stdout=if($mode -eq 'bad-stand'){'self-test exited without a PASS marker'}else{'OFFLINE_WIRE_PASS 9999'}
  }elseif($FilePath -match '[\\/]tests[\\/]'){throw 'DUPLICATE_SELFTEST_OUTSIDE_EMPTY_FOLDER'}
  else{$code=3;$stdout='TEST_STAND_NOT_IN_RELEASE'}
 }
 if($Arguments -eq '--verify-scripts'){$stdout='{"Verified": true}'}
 if($Arguments -eq '--ui-stress' -and $mode -eq 'source-drift'){[IO.File]::WriteAllText((Join-Path $repo 'source.txt'),'changed')}
 [pscustomobject]@{ExitCode=$code;Stdout=$stdout;Stderr='';Error=''}
}
'@
$fakeAdmission=@'
function Assert-DisposableGate {param($DisposableProfileSid,$OwnerProfileSid)}
# Only the copied synthetic wrapper ignores the owner's pre-existing test root; no real process/native operation runs.
function Test-Path {
 [CmdletBinding()]param([Parameter(Position=0)][string[]]$Path,[string[]]$LiteralPath,[ValidateSet('Any','Container','Leaf')][string]$PathType='Any')
 if(@($Path)+@($LiteralPath) -contains 'HKCU:\Software\AgDnsTest'){return $false}
 Microsoft.PowerShell.Management\Test-Path @PSBoundParameters
}
function Invoke-WithTestStaging {param($Root,$Action);& $Action}
'@
$fakeManifest=@'
param([string]$Destination)
$repo=Split-Path $PSScriptRoot -Parent
[IO.File]::WriteAllText($Destination,[IO.File]::ReadAllText((Join-Path $repo 'source.txt')))
'@
foreach($mode in 'pass','build-fail','source-drift','existing','bad-stand'){
 $repo=Join-Path $scratch $mode;$toolDir=Join-Path $repo 'src\tools'
 foreach($dir in @($toolDir,(Join-Path $repo 'tools'),(Join-Path $repo 'src\app'),(Join-Path $repo 'src\.work\build'))){[IO.Directory]::CreateDirectory($dir)|Out-Null}
 foreach($name in 'verify.ps1','GateEvidence.ps1'){[IO.File]::Copy((Join-Path $PSScriptRoot ('..\tools\'+$name)),(Join-Path $toolDir $name),$false)}
 [IO.File]::WriteAllText((Join-Path $toolDir 'SafeGateEnvironment.ps1'),$fakeAdmission)
 [IO.File]::WriteAllText((Join-Path $toolDir 'BoundedProcess.ps1'),$fakeProcess)
 [IO.File]::WriteAllText((Join-Path $repo 'tools\Write-SourceManifest.ps1'),$fakeManifest)
 [IO.File]::WriteAllText((Join-Path $repo 'src\app\AntigravityGeminiDns.csproj'),'<Project><Version>1.1.0</Version></Project>')
 [IO.File]::WriteAllText((Join-Path $repo 'src\.work\build\AntigravityGeminiDns.exe'),'release fixture bytes')
 [IO.File]::WriteAllText((Join-Path $repo 'mode.txt'),$mode)
 [IO.File]::WriteAllText((Join-Path $repo 'source.txt'),'stable')
 $options=@();if($mode -eq 'existing'){$options+='-NoBuild'}
 $shell=Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
 $wrapper=Join-Path $toolDir 'verify.ps1'
 $arguments=@('-NoProfile','-File',('"{0}"' -f $wrapper),'-Tag','fixture')+$options
 $process=Start-Process -FilePath $shell -ArgumentList $arguments -NoNewWindow -Wait -PassThru -RedirectStandardOutput (Join-Path $repo 'wrapper.log') -RedirectStandardError (Join-Path $repo 'wrapper.stderr.log')
 $exitCode=$process.ExitCode
 $result=Get-Content -LiteralPath (Join-Path $repo 'src\.work\logs\fixture\gate-result.json') -Raw|ConvertFrom-Json
 $expected=if($mode -eq 'pass'){'PASS'}elseif($mode -eq 'existing'){'TESTS_PASS_SOURCE_UNPROVEN'}else{'FAIL'}
 if($result.Status -ne $expected -or (($mode -in @('pass','existing')) -ne ($exitCode -eq 0))){throw "WRAPPER_FIXTURE_FAIL $mode exit=$exitCode status=$($result.Status)"}
 if($mode -eq 'source-drift' -and $result.Error -ne 'GATE_SOURCE_CHANGED'){throw 'DRIFT_NOT_REPORTED'}
 $standChecks=@($result.Checks | Where-Object Log -eq 'empty_selftest_stand.txt')
 if($mode -in @('pass','existing','bad-stand') -and ($standChecks.Count -ne 1 -or $standChecks[0].ExitCode -ne 0)){throw 'EXPECTED_ONE_EMPTY_FOLDER_SELFTEST'}
 if($mode -in @('pass','existing') -and (@($result.Artifacts).Count -ne 2 -or -not $result.ArtifactsStable -or -not $result.SourceStable)){throw 'INCOMPLETE_IDENTITIES'}
 # The wrapper must release handles even on exit/throw; only synthetic bytes are written here.
 $released=if(@($result.Artifacts).Count){$result.Artifacts[0].Path}else{Join-Path $repo 'src\.work\build\AntigravityGeminiDns.exe'}
 [IO.File]::WriteAllText($released,'after wrapper exit')
 "PASS wrapper $mode exit=$exitCode status=$($result.Status)"
}
'GATE_EVIDENCE_WRAPPER_PASS 5 synthetic orchestration only'
