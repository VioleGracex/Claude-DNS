# t10_speed.ps1 - Tier 10: speed of the connect / disconnect / diagnose paths, offline only.
# One request answers every Windows-resolver question of a check (batch), a restore brings its own status, and the window's waits overlap.
# The engine runs on mock cmdlets; the resolver answers come from a stub engine service, so no DNS query leaves the machine and nothing touches NRPT/DoH/adapters/state.json.
# This file is saved with a BOM: Windows PowerShell 5.1 mangles non-ASCII text in a script without one.

param(
    [string]$ScratchPath,
    [switch]$EscalateKnownDefects
)

$ErrorActionPreference = 'Stop'
$global:CurrentTier = "Tier 10: speed paths"
$script:CurrentTier = $global:CurrentTier

$sourceRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\app')).Path
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

. (Join-Path $sourceRoot 'Engine.ps1') -LibraryOnly
$script:RealGetSystemAnswers = ${function:Get-SystemAnswers}
$script:RunPath = 'HKCU:\Software\AgDnsTest\Run'
. (Join-Path $PSScriptRoot 'helpers\TestHarness.ps1')
. (Join-Path $PSScriptRoot 'helpers\SyntheticWire.ps1')
. (Join-Path $PSScriptRoot 'helpers\MockCmdlets.ps1')

Write-Host "--- Executing Tier 10: speed path Tests ---" -ForegroundColor Cyan

$sourceExe = if ($env:AGDNS_EXE) { $env:AGDNS_EXE } else { Join-Path $projectRoot '..\release\AntigravityGeminiDns.exe' }
$haveExe = Test-Path -LiteralPath $sourceExe
$clean = Join-Path $ScratchPath 'clean_exe'
[IO.Directory]::CreateDirectory($clean) | Out-Null
if ($haveExe) { Copy-Item -LiteralPath $sourceExe -Destination $clean }
$exe = Join-Path $clean (Split-Path -Leaf $sourceExe)
function Invoke-Exe([string[]]$Arguments, [int]$TimeoutSec = 60) {
    # S5: the test stand lives in the test build; product behaviour stays on the shipped exe.
    $tool = if ($env:AGDNS_TEST_EXE -and $Arguments.Count -gt 0 -and @('--self-test','--ui-smoke','--ui-stress','--ui-surfaces','--benchmark-synthetic','--bootstrap-synthetic','--alternative-synthetic','--health-synthetic','--connect-synthetic') -contains $Arguments[0]) { $env:AGDNS_TEST_EXE } else { $exe }
    $psi = New-Object Diagnostics.ProcessStartInfo $tool
    $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
    $psi.Arguments = (@($Arguments | ForEach-Object { if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ } }) -join ' ')
    $p = [Diagnostics.Process]::Start($psi)
    $so = $p.StandardOutput.ReadToEndAsync(); $se = $p.StandardError.ReadToEndAsync()
    if (-not $p.WaitForExit($TimeoutSec * 1000)) { try { $p.Kill() } catch {}; return [pscustomobject]@{ Exit = -1; Out = 'TIMEOUT'; Err = '' } }
    $p.WaitForExit()
    [pscustomobject]@{ Exit = $p.ExitCode; Out = $so.Result; Err = $se.Result }
}
function Get-Src([string]$Name) { Get-Content -LiteralPath (Join-Path $sourceRoot $Name) -Raw -Encoding UTF8 }

# A stub engine service: records every request and answers the batch/single resolver question with host-specific
# addresses. No process and no network: the engine asks the program that started it (S2), never a second exe.
$script:EngineService = $true
$script:SvcRequests = New-Object 'System.Collections.Generic.List[string]'
$script:SvcMode = ''
$script:EngineServiceTransport = {
    param($Line)
    $script:SvcRequests.Add($Line)
    $req = $Line | ConvertFrom-Json
    if ($req.Op -eq 'system-batch') {
        if ($script:SvcMode -eq 'nobatch') { return ('{"Svc":1,"Id":' + $req.Id + ',"Ok":false,"Error":"refused"}') }
        $hosts = @($req.Hosts); $types = @($req.Types)
        $rows = @(for ($i = 0; $i -lt $hosts.Count; $i++) {
            foreach ($t in $types) {
                $addr = '10.0.' + ($i + 1) + '.' + $(if ($t -eq 28) { 6 } else { 4 })
                [pscustomobject]@{ Host = $hosts[$i]; Type = $t; Code = 'DNS_OK'; Addresses = @($addr) }
            }
        })
        return ([pscustomobject]@{ Svc = 1; Id = $req.Id; Ok = $true; Result = @($rows) } | ConvertTo-Json -Depth 6 -Compress)
    }
    if ($req.Op -eq 'system') { return ([pscustomobject]@{ Svc = 1; Id = $req.Id; Ok = $true; Result = [pscustomobject]@{ Host = $req.Host; Type = $req.Type; Code = 'DNS_OK'; Addresses = @('10.9.9.9') } } | ConvertTo-Json -Depth 6 -Compress) }
    return ('{"Svc":1,"Id":' + $req.Id + ',"Ok":false,"Error":"unknown operation"}')
}
function Get-SvcRequests { @($script:SvcRequests) }
function Clear-SvcRequests { $script:SvcRequests.Clear() }

$core = @($script:CoreHosts)
$script:Targets = $core

# ==============================================================================
# S01-S04: one request answers the whole check; entries are used once; a refused batch still gets the single query
# ==============================================================================
$script:SvcMode = ''
Clear-SvcRequests; Reset-SystemAnswers
$a1 = @(& $script:RealGetSystemAnswers $core[0]); $a2 = @(& $script:RealGetSystemAnswers $core[1])
$requests = @(Get-SvcRequests)
$r0 = if ($requests.Count -gt 0) { $requests[0] | ConvertFrom-Json } else { $null }
Assert-Condition ($requests.Count -eq 1 -and $r0.Op -eq 'system-batch' -and @($r0.Hosts) -contains $core[0] -and @($r0.Hosts) -contains $core[1] -and $a1.Count -eq 1 -and $a1[0] -eq '10.0.1.4' -and $a2.Count -eq 1 -and $a2[0] -eq '10.0.2.4') 'T10_S01' 'The answers of the Windows resolver for every host of a check come from one request to the starting program, each to its own host' 'R-SPEED' -FailureMessage ($requests -join ' || ')

$a3 = @(& $script:RealGetSystemAnswers $core[0])
$requests = @(Get-SvcRequests)
Assert-Condition ($requests.Count -eq 2 -and $a3[0] -eq '10.0.1.4') 'T10_S02' 'A cached answer is used once: asking again asks Windows again (a later re-check never sees an old answer)' 'R-SPEED'

Clear-SvcRequests; Reset-SystemAnswers @('A', 'AAAA') @('www.microsoft.com')
$d1 = @(& $script:RealGetSystemAnswers $core[0] 'A'); $d2 = @(& $script:RealGetSystemAnswers $core[0] 'AAAA'); $d3 = @(& $script:RealGetSystemAnswers $core[1] 'AAAA'); $d4 = @(& $script:RealGetSystemAnswers 'www.microsoft.com' 'A')
$requests = @(Get-SvcRequests)
$r1 = if ($requests.Count -gt 0) { $requests[0] | ConvertFrom-Json } else { $null }
Assert-Condition ($requests.Count -eq 1 -and @($r1.Hosts) -contains 'www.microsoft.com' -and (Same-Set @($r1.Types) @(1, 28)) -and $d2[0] -eq '10.0.1.6' -and $d3[0] -eq '10.0.2.6' -and $d4[0] -eq '10.0.3.4' -and $d1[0] -eq '10.0.1.4') 'T10_S03' 'Diagnose: A and AAAA for every host plus the control host in a single request' 'R-SPEED' -FailureMessage ($requests -join ' || ')

$script:SvcMode = 'nobatch'
Clear-SvcRequests; Reset-SystemAnswers
$f1 = @(& $script:RealGetSystemAnswers $core[0])
$requests = @(Get-SvcRequests)
$rq0 = if ($requests.Count -gt 0) { $requests[0] | ConvertFrom-Json } else { $null }
$rq1 = if ($requests.Count -gt 1) { $requests[1] | ConvertFrom-Json } else { $null }
Assert-Condition ($requests.Count -eq 2 -and $rq0.Op -eq 'system-batch' -and $rq1.Op -eq 'system' -and $f1[0] -eq '10.9.9.9') 'T10_S04' 'A refused batch still gets the single query (nothing is lost, only speed)' 'R-SPEED'
$script:SvcMode = ''
$script:EngineServiceTransport = $null
$script:EngineService = $false

# the engine resets the cache right before each check
$eng = Get-Src 'Engine.ps1'
Assert-Condition ($eng -match 'Reset-SystemAnswers\s*\r?\n\s*(?:\$answerEntries=@\()?foreach\(\$t in (?:\(Get-Hosts \)?\$s\.Targets|\$verifyHosts)\)\{' -and $eng -match "Reset-SystemAnswers @\('A','AAAA'\) @\('www\.microsoft\.com'\)") 'T10_S05' 'Apply-State resets the answer cache right before its resolver check; Diagnose asks for A, AAAA and the control host in one go' 'R-SPEED'

# ==============================================================================
# S06: a restore brings its own status
# ==============================================================================
$P1s = @('179.254.166.171', '164.5.224.81'); $P1t = 'https://dns.malw.link/dns-query'
Reset-MockEnvironment (Join-Path $ScratchPath 't10_s06')
$script:Repair = $false; $script:Servers = $P1s; $script:Template = $P1t; $script:ProfileName = 'dns.malw.link'; $script:Targets = $core
$null = Enable-State $true $false
$o = Invoke-Restore
$hasStatus = [bool]$o.PSObject.Properties['Status']
Assert-Condition ($o.Code -eq 'ROLLED_BACK' -and $hasStatus -and $o.Status.State -eq 'Not configured' -and $o.Status.JournalPhase -eq 'Restored' -and $script:MockRules.Count -eq 0) 'T10_S06' 'A restore answers with the status after it (Status: not configured, journal Restored), so the window needs no second engine start' 'R-SPEED'
$engSwitch = $eng -match "'restore'\{Invoke-Restore\}"
Assert-Condition $engSwitch 'T10_S06b' 'The engine action restore goes through Invoke-Restore' 'R-SPEED'

# ==============================================================================
# S07: the batch keeps the host limits of --system-dns (no DNS query is made for a refused call)
# ==============================================================================
if ($haveExe) {
    $b1 = Invoke-Exe @('--system-dns-batch', 'evil.example', 'A')
    $b2 = Invoke-Exe @('--system-dns-batch', $core[0], 'MX')
    $b3 = Invoke-Exe @('--system-dns-batch', $core[0])
    Assert-Condition ($b1.Exit -ne 0 -and $b2.Exit -ne 0 -and $b3.Exit -ne 0) 'T10_S07' 'The batch refuses a host outside the bridge set, an unknown record type and a missing argument (exit != 0)' 'R-SPEED'
}

# ==============================================================================
# S08: native preparation is revision-bound; the UI renders only current verified snapshots.
# ==============================================================================
$assistedMain = Get-Src 'MainForm.Assisted.cs'
$assistedNative = Get-Src 'AssistedNative.cs'
$coordinator = Get-Src 'AssistedCoordinator.cs'
$captureMatch=[regex]::Match($coordinator,'var before=(?:recoveryAdmission\?\?)?await backend\.Capture\(')
$iCapture=if($captureMatch.Success){$captureMatch.Index}else{-1}
$iPrepare=$coordinator.IndexOf('prepared=await backend.Prepare(')
$iTrust=$coordinator.IndexOf('!await trust(prepared,token)')
$iReady=$coordinator.IndexOf('var ready=await backend.Capture(')
$iApply=$coordinator.IndexOf('started=true;var applied=await backend.Apply(')
Assert-Condition ($iCapture -ge 0 -and $iPrepare -gt $iCapture -and $iTrust -gt $iPrepare -and $iReady -gt $iTrust -and $iApply -gt $iReady -and $assistedNative.Contains('AddressResolver.ResolveAsync(') -and $assistedNative.Contains('budget.CancelAfter(TimeSpan.FromSeconds(10))') -and $assistedNative.Contains('AddressPlan=await AwaitPreparedAddresses(task,budget.Token)') -and $assistedNative.Contains('var plan=await task;token.ThrowIfCancellationRequested();return plan;') -and -not $assistedNative.Contains('task.WaitAsync(budget.Token)')) 'T10_S08a' 'Connect binds preparation and explicit trust to a fresh native revision before UAC; resolver deadline retains terminal ownership' 'R-SPEED'
Assert-Condition ($assistedMain.Contains('bool verified=outcome.Outcome==AssistedOutcome.NativeVerified||outcome.Outcome==AssistedOutcome.DisabledVerified;') -and $assistedMain.Contains('if(verified&&assistedBackend.LastSnapshot!=null)') -and $assistedMain.Contains('JsonDocument.Parse(assistedBackend.LastSnapshot.Output)') -and $assistedNative.Contains('LastSnapshot=')) 'T10_S08b' 'The window renders the current verified native snapshot after successful operation' 'R-SPEED'
