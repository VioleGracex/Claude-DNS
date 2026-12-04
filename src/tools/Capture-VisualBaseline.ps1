<#
.SYNOPSIS
Reproducible offline UI baseline capture and before/after pixel comparison helper.
Reuses AntigravityGeminiDns.exe (TESTS stand) without modifying product binaries or host settings.
#>
param(
 [string]$TestExePath = '',
 [string]$OutputDir = '',
 [string]$CompareAgainstDir = '',
 [int[]]$DpiList = @(96, 120, 144),
 [switch]$IncludeEnglish,
 [switch]$SkipStates
)
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if (-not $OutputDir) {
 $OutputDir = Join-Path $repoRoot '.work\visual-baseline\current'
}
$OutputDir = [IO.Path]::GetFullPath($OutputDir)
[IO.Directory]::CreateDirectory($OutputDir) | Out-Null

if (-not $TestExePath) {
 $buildOut = Join-Path $OutputDir '_test-stand'
 & (Join-Path $repoRoot 'src\tests\Build-Tests.ps1') -OutputDirectory $buildOut | Out-Null
 $TestExePath = Join-Path $buildOut 'AntigravityGeminiDns.exe'
}
$TestExePath = [IO.Path]::GetFullPath($TestExePath)
if (-not (Test-Path -LiteralPath $TestExePath)) {
 throw "TEST_EXE_NOT_FOUND: $TestExePath"
}

function Invoke-Smoke {
 param([string[]]$SmokeArgs, [string]$Label)
 $out = & $TestExePath @SmokeArgs 2>&1
 $code = $LASTEXITCODE
 if ($code -ne 0) {
  throw "UI_SMOKE_FAIL ($Label, exit=$code): $($out -join [Environment]::NewLine)"
 }
 return ($out -join "`n")
}

$runs = @()

if (-not $SkipStates) {
 $statesDir = Join-Path $OutputDir 'states-ru-96'
 [IO.Directory]::CreateDirectory($statesDir) | Out-Null
 $msg = Invoke-Smoke -SmokeArgs @('--ui-smoke', (Join-Path $statesDir 'smoke.png'), '--states') -Label 'states-ru-96'
 $runs += [ordered]@{ Name = 'states-ru-96'; ExitCode = 0; Output = $msg }
}

foreach ($dpi in $DpiList) {
 $dpiDir = Join-Path $OutputDir "tabs-ru-$dpi"
 [IO.Directory]::CreateDirectory($dpiDir) | Out-Null
 $msg = Invoke-Smoke -SmokeArgs @('--ui-smoke', (Join-Path $dpiDir 'smoke.png'), '--dpi', "$dpi") -Label "tabs-ru-$dpi"
 $runs += [ordered]@{ Name = "tabs-ru-$dpi"; ExitCode = 0; Output = $msg }
}

if ($IncludeEnglish) {
 $enDir = Join-Path $OutputDir 'tabs-en-96'
 [IO.Directory]::CreateDirectory($enDir) | Out-Null
 $msg = Invoke-Smoke -SmokeArgs @('--ui-smoke', (Join-Path $enDir 'smoke.png'), '--en') -Label 'tabs-en-96'
 $runs += [ordered]@{ Name = 'tabs-en-96'; ExitCode = 0; Output = $msg }
}

$pngs = @(Get-ChildItem -LiteralPath $OutputDir -Recurse -Filter '*.png' | Where-Object { $_.FullName -notmatch '\\_test-stand\\' } | Sort-Object FullName)
$entries = @($pngs | ForEach-Object {
 $rel = $_.FullName.Substring($OutputDir.Length + 1).Replace('\', '/')
 [ordered]@{
  Path = $rel
  Bytes = $_.Length
  SHA256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
 }
})

$diffSummary = $null
if ($CompareAgainstDir) {
 $CompareAgainstDir = [IO.Path]::GetFullPath($CompareAgainstDir)
 if (-not (Test-Path -LiteralPath $CompareAgainstDir)) {
  throw "COMPARE_DIR_NOT_FOUND: $CompareAgainstDir"
 }
 Add-Type -AssemblyName System.Drawing
 $baseMap = @{}
 foreach ($b in (Get-ChildItem -LiteralPath $CompareAgainstDir -Recurse -Filter '*.png' | Sort-Object FullName)) {
  $rel = $b.FullName.Substring($CompareAgainstDir.Length + 1).Replace('\', '/')
  $baseMap[$rel] = [ordered]@{ FullName = $b.FullName; Hash = (Get-FileHash -LiteralPath $b.FullName -Algorithm SHA256).Hash }
 }

 $same = 0; $changed = @(); $added = @(); $missing = @()
 $currSet = @{}
 foreach ($e in $entries) {
  $currSet[$e.Path] = $true
  if (-not $baseMap.ContainsKey($e.Path)) {
   $added += $e.Path
   continue
  }
  $b = $baseMap[$e.Path]
  if ($b.Hash -eq $e.SHA256) {
   $same++
   continue
  }
  $bmpBase = New-Object System.Drawing.Bitmap($b.FullName)
  $bmpCurr = New-Object System.Drawing.Bitmap((Join-Path $OutputDir ($e.Path.Replace('/', '\'))))
  try {
   $dimMatch = ($bmpBase.Width -eq $bmpCurr.Width -and $bmpBase.Height -eq $bmpCurr.Height)
   $diffPx = -1
   if ($dimMatch) {
    $diffPx = 0
    for ($y = 0; $y -lt $bmpCurr.Height; $y++) {
     for ($x = 0; $x -lt $bmpCurr.Width; $x++) {
      if ($bmpBase.GetPixel($x, $y).ToArgb() -ne $bmpCurr.GetPixel($x, $y).ToArgb()) {
       $diffPx++
      }
     }
    }
   }
   $changed += [ordered]@{
    Path = $e.Path
    BaseSize = "$($bmpBase.Width)x$($bmpBase.Height)"
    CurrSize = "$($bmpCurr.Width)x$($bmpCurr.Height)"
    ChangedPixels = $diffPx
   }
  } finally {
   $bmpBase.Dispose()
   $bmpCurr.Dispose()
  }
 }
 foreach ($k in ($baseMap.Keys | Sort-Object)) {
  if (-not $currSet.ContainsKey($k)) { $missing += $k }
 }
 $diffSummary = [ordered]@{
  BaselineDir = $CompareAgainstDir
  ExactHashMatches = $same
  ChangedCount = $changed.Count
  AddedCount = $added.Count
  MissingCount = $missing.Count
  Changed = $changed
  Added = $added
  Missing = $missing
 }
}

$manifest = [ordered]@{
 Schema = 1
 GeneratedUtc = (Get-Date).ToUniversalTime().ToString('o')
 TestExePath = $TestExePath
 TestExeSHA256 = (Get-FileHash -LiteralPath $TestExePath -Algorithm SHA256).Hash
 Runs = $runs
 PngCount = $entries.Count
 Files = $entries
 Diff = $diffSummary
}
$manifestPath = Join-Path $OutputDir 'manifest.json'
$json = $manifest | ConvertTo-Json -Depth 6
[IO.File]::WriteAllText($manifestPath, $json, (New-Object Text.UTF8Encoding($false)))

Write-Output "VISUAL_BASELINE_PASS pngs=$($entries.Count) manifest=$manifestPath"
if ($diffSummary) {
 Write-Output "VISUAL_DIFF exact=$($diffSummary.ExactHashMatches) changed=$($diffSummary.ChangedCount) added=$($diffSummary.AddedCount) missing=$($diffSummary.MissingCount)"
}
