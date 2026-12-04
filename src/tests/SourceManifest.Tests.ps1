param([Parameter(Mandatory=$true)][string]$ScratchRoot)
$ErrorActionPreference='Stop'
$fixture=[IO.Path]::GetFullPath($ScratchRoot)
if(Test-Path -LiteralPath $fixture){throw 'FRESH_FIXTURE_REQUIRED'}
foreach($dir in 'tools','src/app','src/.work'){
 [IO.Directory]::CreateDirectory((Join-Path $fixture $dir))|Out-Null
}
$writer=Join-Path $fixture 'tools/Write-SourceManifest.ps1'
[IO.File]::Copy((Join-Path $PSScriptRoot '../../tools/Write-SourceManifest.ps1'),$writer,$false)
[IO.File]::WriteAllText((Join-Path $fixture 'global.json'),'{"sdk":{"version":"10.0.402","rollForward":"latestPatch"}}')
[IO.File]::WriteAllText((Join-Path $fixture 'README.md'),'original documentation input')
[IO.File]::WriteAllText((Join-Path $fixture 'src/app/input.cs'),'source input')
[IO.File]::WriteAllText((Join-Path $fixture 'src/.work/generated.cs'),'excluded generated input')
$before=Join-Path $fixture 'before.json';$after=Join-Path $fixture 'after.json'
& $writer -Destination $before | Out-Null
$first=Get-Content -LiteralPath $before -Raw|ConvertFrom-Json
$readme=@($first.Files|Where-Object Path -eq 'README.md')
if($readme.Count -ne 1 -or $readme[0].SHA256 -ne (Get-FileHash (Join-Path $fixture 'README.md')).Hash){throw 'README_IDENTITY_MISSING'}
if(@($first.Files|Where-Object Path -match '\.work').Count){throw 'GENERATED_INPUT_INCLUDED'}
[IO.File]::WriteAllText((Join-Path $fixture 'README.md'),'changed documentation input')
& $writer -Destination $after | Out-Null
$second=Get-Content -LiteralPath $after -Raw|ConvertFrom-Json
if((Get-FileHash $before).Hash -eq (Get-FileHash $after).Hash -or @($second.Files|Where-Object {$_.Path -eq 'README.md' -and $_.SHA256 -ne $readme[0].SHA256}).Count -ne 1){throw 'README_DRIFT_NOT_DETECTED'}
'SOURCE_MANIFEST_PASS README-present README-drift-detected generated-excluded'
