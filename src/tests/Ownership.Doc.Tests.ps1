param([Parameter(Mandatory=$true)][string]$ScratchPath,[string]$AppPath='')
# src\OWNERSHIP.md stays complete: every outcome code of Messages.cs maps to exactly one bridge state, no unknown code is listed,
# and every test file an invariant names exists. Static text check; nothing is executed.
$ErrorActionPreference='Stop'
$src=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if(!$AppPath){$AppPath=Join-Path $src 'app'}
$script:Tests=0
function Check($Value,$Label){if(!$Value){throw ('FAIL '+$Label)};$script:Tests++;Write-Output ('PASS '+$Label)}
$codes=@([regex]::Matches((Get-Content -LiteralPath (Join-Path $AppPath 'Messages.cs') -Raw -Encoding UTF8),'\bI\("([A-Z0-9_]+)"') | ForEach-Object {$_.Groups[1].Value})
$doc=Get-Content -LiteralPath (Join-Path $src 'OWNERSHIP.md') -Raw -Encoding UTF8
$states=$doc.Substring($doc.IndexOf('## Bridge states'))
$rows=@($states -split "`n" | Where-Object {$_ -match '^\|' -and $_ -notmatch '^\|\s*-'} | Select-Object -Skip 1)
$listed=@(foreach($r in $rows){$cells=$r.Split('|');[regex]::Matches($cells[$cells.Length-2],'`([A-Z][A-Z0-9_]+)`') | ForEach-Object {$_.Groups[1].Value}})
Check ($codes.Count -gt 50) ('Messages.cs codes parsed: '+$codes.Count)
$missing=@($codes | Where-Object {$_ -notin $listed})
Check ($missing.Count -eq 0) ('every Messages.cs code has a bridge state'+$(if($missing){': missing '+($missing -join ',')}))
$dupes=@($listed | Group-Object | Where-Object {$_.Count -gt 1} | ForEach-Object {$_.Name})
Check ($dupes.Count -eq 0) ('no code is in two states'+$(if($dupes){': '+($dupes -join ',')}))
$unknown=@($listed | Where-Object {$_ -notin $codes})
Check ($unknown.Count -eq 0) ('the table names no code that Messages.cs lacks'+$(if($unknown){': '+($unknown -join ',')}))
$inv=$doc.Substring(0,$doc.IndexOf('## Bridge states'))
$named=@([regex]::Matches($inv,'`([A-Za-z0-9.]+\.(?:ps1|cs))`') | ForEach-Object {$_.Groups[1].Value} | Sort-Object -Unique)
$absent=@($named | Where-Object {!(Test-Path -LiteralPath (Join-Path $AppPath $_)) -and !(Test-Path -LiteralPath (Join-Path $src ('tests\'+$_)))})
Check ($absent.Count -eq 0) ('every test file an invariant names exists'+$(if($absent){': '+($absent -join ',')}))
Check (([regex]::Matches($inv,'(?m)^\| INV-\d\d \|')).Count -ge 12) 'twelve or more invariants are listed'
Write-Output ('OWNERSHIP_DOC_PASS '+$script:Tests)
