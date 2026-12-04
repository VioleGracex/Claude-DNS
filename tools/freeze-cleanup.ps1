<#
.SYNOPSIS
  Подготовка репозитория к заморозке: копирует ключевые отчёты в docs\evidence\ и удаляет локальный мусор.

.DESCRIPTION
  По умолчанию НИЧЕГО не удаляет: печатает, что будет удалено, и сколько места это освободит (dry-run).
  С -Apply сохраняет четыре отчёта без перезаписи и удаляет только перечисленные build-каталоги.
  .work, src\.work, release, deliverables и _local сохраняются: там есть raw evidence и кандидаты.

  Удаляется только внутри корня репозитория и только по списку ниже; символические ссылки и reparse points
  пропускаются. Права администратора не нужны.

.PARAMETER Apply
  Выполнить удаление. Без него — только показать план.

.PARAMETER IncludeOwnerAssets
  Дополнительно удалить личные материалы владельца: vault\, donors\, archive\ (по умолчанию сохраняются).

.EXAMPLE
  tools\freeze-cleanup.ps1                 # посмотреть план
  tools\freeze-cleanup.ps1 -Apply          # выполнить
#>
param([switch]$Apply,[switch]$IncludeOwnerAssets)
$ErrorActionPreference='Stop'
$root=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$evidence=Join-Path $root 'docs\evidence'

function Get-Size([string]$path){
 if(-not (Test-Path -LiteralPath $path)){return 0}
 $item=Get-Item -LiteralPath $path -Force
 if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){return 0}
 if($item.PSIsContainer){return [int64]((Get-ChildItem -LiteralPath $path -Recurse -File -Force -ErrorAction SilentlyContinue | Measure-Object -Property Length -Sum).Sum)}
 return [int64]$item.Length
}

# Evidence is additive. Raw logs, screenshots, preimages and candidates are never cleanup targets.
$keep=@(
 @{From='.work\v1.2.0\build\S4\S4_MEASUREMENT_RECEIPT.md';To='S4_MEASUREMENT_RECEIPT.md'},
 @{From='.work\v1.2.0\build\S9\S9_RECEIPT.md';To='S9_RECEIPT.md'},
 @{From='.work\v1.2.0\build\S5\S5_RECEIPT.md';To='S5_RECEIPT.md'},
 @{From='.work\v1.2.0\build\HANDOFF_20261110.md';To='HANDOFF_20261110.md'}
)

$targets=@(
 'src\app\obj',
 'src\app\bin',
 'src\tests\obj',
 'src\tests\bin',
 'src\tools\obj',
 'src\tools\bin'
)
if($IncludeOwnerAssets){$targets+=@('vault','donors','archive')}

"Repository: $root"
"Mode      : $(if($Apply){'APPLY'}else{'DRY-RUN (nothing is deleted)'})"
''
'Evidence to copy:'
foreach($k in $keep){
 $src=Join-Path $root $k.From;$dst=Join-Path $evidence $k.To
 "  {0,-46} -> docs\evidence\{1}  {2}" -f $k.From,$k.To,$(if(Test-Path -LiteralPath $src){'exists'}else{'MISSING'})
}
''
'To remove:'
$total=0
foreach($t in ($targets|Select-Object -Unique)){
 $p=Join-Path $root $t
 if(-not (Test-Path -LiteralPath $p)){continue}
 $size=Get-Size $p;$total+=$size
 $item=Get-Item -LiteralPath $p -Force
 if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){ "  SKIP (reparse) $t";continue }
 "  {0,-46} {1,10:N1} MB" -f $t,($size/1MB)
}
''
"Total to free: {0:N1} MB" -f ($total/1MB)
''
if(-not $Apply){ 'Dry-run only. Re-run with -Apply to copy the evidence and delete the list above.'; exit 0 }

New-Item -ItemType Directory -Force -Path $evidence | Out-Null
# Preflight every receipt before any deletion; a missing input or differing destination is not success.
foreach($k in $keep){
 $src=Join-Path $root $k.From;$dst=Join-Path $evidence $k.To
 if(-not (Test-Path -LiteralPath $src) -and -not (Test-Path -LiteralPath $dst)){throw "MISSING_REQUIRED_EVIDENCE: $($k.From)"}
 if((Test-Path -LiteralPath $src) -and (Test-Path -LiteralPath $dst) -and
    (Get-FileHash -LiteralPath $src -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $dst -Algorithm SHA256).Hash){throw "EVIDENCE_DESTINATION_CONFLICT: $dst"}
}
foreach($k in $keep){
 $src=Join-Path $root $k.From;$dst=Join-Path $evidence $k.To
 if(-not (Test-Path -LiteralPath $dst)){[IO.File]::Copy($src,$dst,$false);"copied  $($k.From)"}
}
foreach($t in ($targets|Select-Object -Unique)){
 $p=[IO.Path]::GetFullPath((Join-Path $root $t))
 if(-not $p.StartsWith($root.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)){throw "OUTSIDE_WORKSPACE: $p"}
 if(-not (Test-Path -LiteralPath $p)){continue}
 $item=Get-Item -LiteralPath $p -Force
 if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){continue}
 if($item.PSIsContainer -and @(Get-ChildItem -LiteralPath $p -Recurse -Force -Attributes ReparsePoint -ErrorAction Stop).Count){throw "NESTED_REPARSE_POINT: $p"}
 try{Remove-Item -LiteralPath $p -Recurse -Force -ErrorAction Stop;"removed $t"}catch{Write-Warning "could not remove $t : $($_.Exception.Message)"}
}
''
'Done. Next: verify release gate and docs\RELEASING.md checklist before tagging.'
