param([string]$Out='.work\build-dev',[string]$Src='app')
# Quick loop: build the product and the test stand, then run the self-test from the test build (S5).
$root=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$dn=if($env:AGDNS_DOTNET){$env:AGDNS_DOTNET}else{'dotnet'}
& powershell.exe -NoProfile -File (Join-Path $root "$Src\Build.ps1") -Dotnet $dn -OutputDirectory (Join-Path $root $Out)
if($LASTEXITCODE -ne 0){exit 1}
& powershell.exe -NoProfile -File (Join-Path $root 'tests\Build-Tests.ps1') -Dotnet $dn -OutputDirectory (Join-Path $root "$Out\tests")
if($LASTEXITCODE -ne 0){exit 1}
& (Join-Path $root "$Out\tests\AntigravityGeminiDns.exe") --self-test | Select-Object -Last 3
exit $LASTEXITCODE
