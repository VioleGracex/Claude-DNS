param([Parameter(Mandatory=$true)][string]$ScratchPath,[string]$AppPath='')
# S3-A (v1.2.0): one observation per engine run. Status, a repeated connect and diagnose used to read the same
# CIM/DnsClient rows twice (Get-Rules / Get-Effective / Get-Doh are the seconds of a status), and an apply read the
# status and the revision from two separate snapshots. These checks pin the count, not the wall time: everything here
# runs in-process on the shared mock boundary, no exe, no socket, no Windows cmdlet, no journal outside the scratch.
$ErrorActionPreference='Stop'
if(!$AppPath){$AppPath=Join-Path $PSScriptRoot '..\app'};$AppPath=(Resolve-Path $AppPath).Path
. (Join-Path $AppPath 'Engine.ps1') -LibraryOnly
$harness=Get-Content -LiteralPath (Join-Path $AppPath 'Engine.Tests.ps1') -Raw -Encoding UTF8
$boundary=[regex]::Match($harness,'(?m)^Reset-Mocks\r?$');if(!$boundary.Success){throw 'Engine.Tests.ps1 mock boundary missing'}
$script:S3AppPath=$AppPath
. ([scriptblock]::Create($harness.Substring(0,$boundary.Index).Replace('$PSScriptRoot','$script:S3AppPath'))) -ScratchPath $ScratchPath

function Reset-Reads { $script:RuleReads=0;$script:EffectiveReads=0;$script:DohReads=0 }
function Reads { 'rules=' + $script:RuleReads + ' effective=' + $script:EffectiveReads + ' doh=' + $script:DohReads }
# The three observation counters of the mock boundary must be the only source of the numbers below: a suite that
# measured nothing would otherwise pass with 0 <= 1.
$script:ObservationCounters=$true
foreach($name in 'RuleReads','EffectiveReads','DohReads'){if($null -eq (Get-Variable -Name $name -Scope Script -ErrorAction SilentlyContinue)){$script:ObservationCounters=$false}}
Check $script:ObservationCounters 'S3: the mock boundary counts every rules/effective/DoH read'

# ==============================================================================
# R01: a status is one observation
# ==============================================================================
Reset-Mocks;Reset-Reads
$status=Get-Status
Check ($status.State -eq 'Not configured' -and $status.Code -eq 'NOT_CONFIGURED') 'S3: status still reports an unconfigured system'
Check ($script:RuleReads -eq 1 -and $script:EffectiveReads -eq 1 -and $script:DohReads -eq 0) ('S3: status reads the rules and the effective policy once (' + (Reads) + ')')

# ==============================================================================
# R02: connect answers with one status and one revision from the snapshot it verified
# ==============================================================================
Reset-Mocks;Reset-Reads
$applied=Enable-State $true $false
Check (@($applied).Count -eq 1 -and $applied.State -eq 'DNS active') 'S3: connect returns exactly one status object'
Check ($applied.ContextRevision -match '^[A-F0-9]{64}$') 'S3: connect returns the revision of its own verified snapshot'
Check ($applied.ContextRevision -eq (Get-AssistedContext).Revision) 'S3: that revision is the independent assisted revision'
Check ($script:FakeRules.Count -eq 2 -and $script:FakeDoh.Count -eq 2) 'S3: the bridge itself is unchanged (two rules, two DoH registrations)'

# ==============================================================================
# R03: a repeated connect (same profile, prepared window) costs one observation
# ==============================================================================
$script:ExpectedRevision=(Get-AssistedContext).Revision
$script:ExpectedUntilMs=[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()+60000
Reset-Reads
$again=Enable-State $true $false
Check ($again.State -eq 'DNS active' -and $again.Code -eq 'DNS_CONFIGURED_APPLICATION_NOT_TESTED') 'S3: a repeated connect reports the working bridge'
Check ($script:RuleReads -eq 1 -and $script:EffectiveReads -eq 1 -and $script:DohReads -eq 1) ('S3: a repeated connect reads rules, effective policy and DoH once (' + (Reads) + ')')
$script:ExpectedRevision='';$script:ExpectedUntilMs=0

# ==============================================================================
# R04: diagnose observes once and uses the same snapshot for the answer check
# ==============================================================================
Reset-Mocks;$null=Enable-State $true $false
Reset-Reads
$diagnose=Diagnose
Check ($null -ne $diagnose.Status -and $null -ne $diagnose.Network) 'S3: diagnose still returns status, network and answers'
Check ($script:RuleReads -eq 1 -and $script:EffectiveReads -eq 1) ('S3: diagnose reads rules and effective policy once (' + (Reads) + ')')

# ==============================================================================
# R05: restore answers with the status after it, so the window needs no second engine start
# ==============================================================================
Reset-Mocks;$null=Enable-State $true $false
$script:ExpectedRevision=(Get-AssistedContext).Revision
$script:ExpectedUntilMs=[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()+60000
$restored=Invoke-Restore
$script:ExpectedRevision='';$script:ExpectedUntilMs=0
Check ($restored.Code -eq 'ROLLED_BACK') 'S3: restore reports its own result'
Check ($restored.PSObject.Properties['Status'] -and $restored.Status.State -eq 'Not configured') 'S3: restore carries the status after it (the window does not ask again)'
Check (@($script:FakeRules | Where-Object {$_.Comment -like 'AgDns:*'}).Count -eq 0) 'S3: restore left no owned rule behind'

Write-Output ('ENGINE_S3_PASS '+$script:Tests)
