# The gate: can Claude ever reach Anthropic from a bad place? Runs the engine's block steps and the decision matrix.
# Offline: every firewall command is a stand-in, every address is on this PC. Nothing is sent to Anthropic, no account is used,
# no setting of this PC changes. Exit 0 = safe to ship. Build.ps1 refuses to publish otherwise.
param([string]$Dotnet='',[string]$OutputDirectory='',[string]$BuildRoot='')
$ErrorActionPreference='Stop'
if(!$Dotnet){$u=Join-Path $env:USERPROFILE '.dotnet\dotnet.exe';$Dotnet=if(Test-Path -LiteralPath $u){$u}else{'dotnet'}}
$own=!$BuildRoot;if($own){$BuildRoot=Join-Path ([IO.Path]::GetTempPath()) ('AiDnsBlockTest-'+[guid]::NewGuid().ToString('N'))}
if(!$OutputDirectory){$OutputDirectory=$BuildRoot}
New-Item -ItemType Directory -Force -Path $BuildRoot,$OutputDirectory | Out-Null
$engineLog=Join-Path $OutputDirectory 'block-engine.txt';$matrixLog=Join-Path $OutputDirectory 'block-matrix.txt'
$bad=@()
try{
 $ps=Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
 $job=Start-Process $ps -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File',('"'+(Join-Path $PSScriptRoot 'Engine.KillSwitch.Tests.ps1')+'"') -RedirectStandardOutput $engineLog -NoNewWindow -PassThru
 [void]$job.Handle
 $o=Join-Path $BuildRoot 'test'
 $build=& $Dotnet build (Join-Path $PSScriptRoot 'AntigravityGeminiDns.Tests.csproj') -c Release -o $o "-p:BaseOutputPath=$BuildRoot/tbin/" "-p:BaseIntermediateOutputPath=$BuildRoot/tobj/" --nologo -v q 2>&1
 if($LASTEXITCODE -ne 0){$build | Select-Object -Last 15 | Out-Host;$bad+='the test program does not compile'}
 else{
  & (Join-Path $o 'AntigravityGeminiDns.exe') --block-test | Out-File -LiteralPath $matrixLog -Encoding utf8
  if($LASTEXITCODE -ne 0 -or !(Select-String -LiteralPath $matrixLog -Pattern '^BLOCK_TESTS_PASS' -Quiet)){$bad+='decision matrix'}
 }
 if(!$job.WaitForExit(120000)){$job.Kill();$bad+='engine steps (timeout)'}
 elseif($job.ExitCode -ne 0 -or !(Select-String -LiteralPath $engineLog -Pattern '^ENGINE_BLOCK pass=\d+ fail=0' -Quiet)){$bad+='engine steps'}
 foreach($f in $engineLog,$matrixLog){if(Test-Path -LiteralPath $f){Select-String -LiteralPath $f -Pattern '^FAIL|^ENGINE_BLOCK|^BLOCK_TESTS|^PASS block matrix' | ForEach-Object {Write-Output $_.Line}}}
}finally{if($own -and (Split-Path -Leaf $BuildRoot) -like 'AiDnsBlockTest-*'){try{[IO.Directory]::Delete($BuildRoot,$true)}catch{}}}
if($bad.Count){Write-Output ('CLAUDE_BLOCK_GATE FAIL: '+($bad -join '; '));exit 1}
Write-Output 'CLAUDE_BLOCK_GATE PASS';exit 0
