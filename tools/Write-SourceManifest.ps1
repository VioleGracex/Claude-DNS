#requires -Version 5.1
param([Parameter(Mandatory=$true)][string]$Destination)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..')).TrimEnd('\')
$out=[IO.Path]::GetFullPath($Destination)
if(Test-Path -LiteralPath $out){throw 'MANIFEST_ALREADY_EXISTS: preserve the previous snapshot'}
# Only source/test/tool inputs; generated trees and personal archives are never build inputs.
# README is an E2E assertion input (t1/t3), so it must travel with the source and be drift-checked.
$files=@(Get-Item -LiteralPath (Join-Path $root 'global.json'),(Join-Path $root 'README.md'))
foreach($base in 'src','tools'){
 $files+=@(Get-ChildItem -LiteralPath (Join-Path $root $base) -Recurse -File -Force | Where-Object {
  $relative=$_.FullName.Substring($root.Length+1)
  $relative -notmatch '(^|[\\/])(\.[^\\/]*|bin|obj|node_modules)([\\/]|$)'
 })
}
$entries=@($files|Sort-Object FullName|ForEach-Object {
 [ordered]@{Path=$_.FullName.Substring($root.Length+1).Replace('\','/');Bytes=$_.Length;SHA256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash}
})
$manifest=[ordered]@{Schema=1;Algorithm='SHA256';SDKPin=(Get-Content -LiteralPath (Join-Path $root 'global.json') -Raw|ConvertFrom-Json).sdk;Files=$entries}
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($out))|Out-Null
$json=$manifest|ConvertTo-Json -Depth 6
[IO.File]::WriteAllText($out,$json,(New-Object Text.UTF8Encoding($false)))
'SOURCE_MANIFEST files='+$entries.Count+' SHA256='+(Get-FileHash -LiteralPath $out -Algorithm SHA256).Hash
